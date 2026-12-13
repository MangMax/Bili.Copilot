// Copyright (c) Bili Copilot. All rights reserved.

using HtmlAgilityPack;
using System.Net;
using System.Net.Sockets;

namespace BiliCopilot.UI.AI.Models;

internal sealed class ModelIconClient(HttpClient http)
{
    private static readonly IPNetwork[] Excluded =
    [
        IPNetwork.Parse("0.0.0.0/8"), IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("127.0.0.0/8"), IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.0.0.0/24"), IPNetwork.Parse("192.168.0.0/16"), IPNetwork.Parse("198.18.0.0/15"),
        IPNetwork.Parse("224.0.0.0/3"), IPNetwork.Parse("2001::/32"), IPNetwork.Parse("2002::/16"),
    ];

    internal static ModelIconClient Shared { get; } = new(new HttpClient(new SocketsHttpHandler
    {
        UseCookies = false,
        UseProxy = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = ConnectAsync,
        ConnectTimeout = TimeSpan.FromSeconds(5),
    }));

    internal async Task<string> FetchAsync(string input, bool website,
        Func<byte[], CancellationToken, Task<string>> normalize, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var value = input.Trim();
        if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "https://" + value;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || value.Any(char.IsControl) || value.Contains('\\')
            || uri.UserInfo.Length != 0 || uri.Host.Length == 0 || uri.Port == 0
            || (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            || (IPAddress.TryParse(uri.IdnHost, out var address) && !IPAddress.IsLoopback(address) && !IsPublic(address)))
        {
            throw new InvalidOperationException("请填写不含凭据的 HTTPS 地址。仅本机允许 HTTP。");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var ct = timeout.Token;
        try
        {
            var candidates = website ? await DiscoverAsync(new Uri(uri, "/"), ct).ConfigureAwait(false) : [uri];
            foreach (var candidate in candidates)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var (_, data) = await GetAsync(candidate, false, ct).ConfigureAwait(false);
                    var icon = await normalize(data, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    return icon;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException)
                {
                    // A broken link or unsupported image must not prevent the /favicon.ico fallback.
                }
            }

            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException(website ? "未找到可用的网站图标，请尝试图片链接或本地上传。" : "无法读取图片，请检查图片链接、格式和大小。");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("获取图标超时，请稍后重试。");
        }
    }

    internal static bool IsPublic(IPAddress address)
    {
        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return (ip.AddressFamily == AddressFamily.InterNetwork || (ip.GetAddressBytes()[0] & 0xe0) == 0x20)
            && !Excluded.Any(network => network.Contains(ip));
    }

    // Connect to the exact addresses checked here. A second DNS lookup could resolve to a private host.
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var endpoint = context.DnsEndPoint;
        var local = endpoint.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(endpoint.Host, out var literal) && IPAddress.IsLoopback(literal));
        var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, token).ConfigureAwait(false);
        var allowed = addresses.Where(ip => local ? IPAddress.IsLoopback(ip) : IsPublic(ip)).ToArray();
        if (allowed.Length == 0)
        {
            throw new HttpRequestException();
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, endpoint.Port, token).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task<Uri[]> DiscoverAsync(Uri site, CancellationToken token)
    {
        var fallback = new Uri(site, "/favicon.ico");
        try
        {
            var (page, data) = await GetAsync(site, true, token).ConfigureAwait(false);
            var document = new HtmlDocument { OptionMaxNestedChildNodes = 64, OptionStopperNodeName = "head" };
            document.LoadHtml(Encoding.UTF8.GetString(data));
            return document.DocumentNode.Descendants("link")
                .Where(link => link.GetAttributeValue("rel", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Any(rel => rel.ToLowerInvariant() is "icon" or "apple-touch-icon" or "apple-touch-icon-precomposed"))
                .Select(link => WebUtility.HtmlDecode(link.GetAttributeValue("href", "")).Trim())
                .Where(href => href.Length is > 0 and <= 4096 && !href.Any(char.IsControl))
                .Select(href => Uri.TryCreate(page, href, out var icon) ? icon : null)
                .OfType<Uri>()
                .Where(icon => SameOrigin(page, icon))
                .Distinct().Take(4).Append(fallback).Distinct().ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [fallback];
        }
    }

    private static bool SameOrigin(Uri origin, Uri target)
        => target.Scheme == origin.Scheme && target.IdnHost == origin.IdnHost && target.Port == origin.Port && target.UserInfo.Length == 0;

    private async Task<(Uri Uri, byte[] Data)> GetAsync(Uri uri, bool page, CancellationToken token)
    {
        for (var redirects = 0; ; redirects++)
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (redirects < 3 && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308
                && response.Headers.Location is { } location && Uri.TryCreate(uri, location, out var next) && SameOrigin(uri, next))
            {
                uri = next;
                continue;
            }

            response.EnsureSuccessStatusCode();
            if (page)
            {
                // Never download a full website just to inspect the link tags in its head.
                using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                var head = new byte[128 * 1024];
                var length = await source.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, token).ConfigureAwait(false);
                return (uri, head[..length]);
            }

            await response.Content.LoadIntoBufferAsync(ModelIcon.MaxBytes, token).ConfigureAwait(false);
            return (uri, await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        }
    }
}
