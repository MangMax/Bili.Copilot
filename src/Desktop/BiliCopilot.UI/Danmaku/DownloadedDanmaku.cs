// Copyright (c) Bili Copilot. All rights reserved.

using Richasy.BiliKernel.Models.Danmaku;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace BiliCopilot.UI.Danmaku;

internal static class DownloadedDanmaku
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    });

    internal static async Task RefreshAsync(string mediaPath, string partId, Action<long, long?> reportProgress, string? existingPath = null)
    {
        var path = existingPath ?? GetPath(mediaPath);
        using var timeout = new CancellationTokenSource(Client.Timeout);
        using var response = await Client.GetAsync($"https://comment.bilibili.com/{Uri.EscapeDataString(partId)}.xml",
            HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength;
        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var content = new MemoryStream();
        var buffer = new byte[32 * 1024];
        int count;
        while ((count = await stream.ReadAsync(buffer, timeout.Token)) > 0)
        {
            await content.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
            reportProgress(content.Length, length);
        }

        content.Position = 0;
        ReadXml(content);

        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, content.ToArray(), timeout.Token);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    internal static IList<DanmakuInformation> Load(string mediaPath, string? explicitPath = null)
    {
        var path = explicitPath ?? GetPath(mediaPath);
        if (!File.Exists(path))
        {
            return Array.Empty<DanmakuInformation>();
        }

        using var content = File.OpenRead(path);
        var result = new List<DanmakuInformation>();
        foreach (var element in ReadXml(content).Elements("d"))
        {
            var fields = ((string?)element.Attribute("p"))?.Split(',');
            var culture = CultureInfo.InvariantCulture;
            if (fields is not { Length: >= 4 }
                || !double.TryParse(fields[0], NumberStyles.Float, culture, out var seconds)
                || !double.IsFinite(seconds) || seconds < 0
                || !int.TryParse(fields[1], NumberStyles.Integer, culture, out var mode)
                || !int.TryParse(fields[2], NumberStyles.Integer, culture, out var size)
                || !uint.TryParse(fields[3], NumberStyles.Integer, culture, out var color))
            {
                continue;
            }

            var id = fields.Length > 7 ? fields[7] : result.Count.ToString(culture);
            result.Add(new DanmakuInformation(id, element.Value, mode, seconds, color, size));
        }

        return result;
    }

    private static string GetPath(string mediaPath) => Path.ChangeExtension(mediaPath, ".xml");

    private static XElement ReadXml(Stream content)
    {
        using var reader = XmlReader.Create(content, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return XDocument.Load(reader).Root is { Name.LocalName: "i" } root
            ? root
            : throw new InvalidDataException("Invalid danmaku XML.");
    }
}
