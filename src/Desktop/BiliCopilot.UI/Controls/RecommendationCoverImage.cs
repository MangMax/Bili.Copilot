// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Extensions;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.Models.Constants;
using Microsoft.UI.Xaml.Automation;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Richasy.WinUIKernel.Share.Base;
using Windows.UI;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;

namespace BiliCopilot.UI.Controls;

/// <summary>Decodes recommendation covers at their displayed physical size.</summary>
public sealed partial class RecommendationCoverImage : UserControl
{
    // Reuse the existing disk-cache naming, expiry and clear-cache contract.
    // This helper never enters the visual tree or starts a Win2D image load.
    private static readonly BasicCoverImage Cache = new();
    private static readonly SemaphoreSlim Downloads = new(8);
    // The CDN may negotiate WebP even when the requested suffix is AVIF.
    private static readonly bool SupportsModernPreviews = new[] { ".avif", ".webp" }.All(extension =>
        BitmapDecoder.GetDecoderInformationEnumerator().Any(codec => codec.FileExtensions.Contains(extension)));
    // Cached/off-screen realized covers share this budget too. A resize must not
    // enqueue a native decode and a UI surface upload for every cached card at once.
    private static readonly SemaphoreSlim Decodes = new(2);
    private static readonly Dictionary<string, Task<byte[]>> Pending = new();
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
    private readonly Grid _root = new();
    private readonly Button _retry = new() { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private Shimmer? _loading;

    public event EventHandler? ImageOpened;

    /// <summary>
    /// 当前已经显示的图片（可能是别处解码好的同源图片）.
    /// </summary>
    public ImageSource? DisplayedImage => _image.Source;

    /// <summary>
    /// 先用一张现成的图片占位，自己的解码结果稍后替换.
    /// </summary>
    /// <remarks>
    /// 头像串联时目标头像需要按自己的尺寸重新解码，慢网络下会空白一段时间；
    /// 用源头像已经解码好的图片先顶上，串联落地时就不会出现空位.
    /// </remarks>
    /// <param name="image">现成的图片.</param>
    public void PrimeImage(ImageSource? image)
    {
        if (image is null || _image.Source is not null)
        {
            return;
        }

        _image.Source = image;
        _placeholderPending = true;
        HideLoading();
        _retry.Visibility = Visibility.Collapsed;
    }

    // 头像可能先于 x:Bind 就绪。只为同一个 URI 保留占位，切换用户立即失效。
    internal void PrimeAvatar(Uri uri, ImageSource image)
    {
        if (Source == uri && _image.Source is not null)
        {
            return;
        }

        _image.Source = null;
        _avatarPlaceholder = uri;
        PrimeImage(image);
    }

    private Uri? _avatarPlaceholder;

    // 点击头像时由外层按钮负责导航，下载失败时不嵌入不可交互的重试按钮。
    public bool ShowRetryButton { get; set; } = true;

    public uint SourcePixelWidth { get; private set; }

    public uint SourcePixelHeight { get; private set; }
    private CancellationTokenSource? _request;
    private XamlRoot? _observedRoot;
    private long? _cornerRadiusToken;
    private (Uri? Source, int Width, int Height) _requested;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _resizeTimer;
    private (int Width, int Height) _pendingSize;
    private bool _placeholderPending;
    private bool _wantLoading;
    private long? _visibilityToken;

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(Uri), typeof(RecommendationCoverImage), new PropertyMetadata(null, OnSourceChanged));

    public Uri? Source
    {
        get => (Uri?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public static readonly DependencyProperty StretchProperty = DependencyProperty.Register(
        nameof(Stretch), typeof(Stretch), typeof(RecommendationCoverImage),
        new PropertyMetadata(Stretch.UniformToFill, OnStretchChanged));

    /// <summary>
    /// Tint painted into the bottom of the decoded artwork. It is part of the
    /// bitmap on purpose: a separate shade element is clipped and rasterized on
    /// its own, so while the card moves between device pixels its last row can
    /// trail the artwork and leave a bright seam along the cover's bottom edge.
    /// Baked pixels can never separate from the artwork they cover.
    /// </summary>
    public static readonly DependencyProperty ShadeColorProperty = DependencyProperty.Register(
        nameof(ShadeColor), typeof(Color), typeof(RecommendationCoverImage),
        new PropertyMetadata(Color.FromArgb(0, 0, 0, 0), OnShadeColorChanged));

    public Stretch Stretch
    {
        get => (Stretch)GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    public Color ShadeColor
    {
        get => (Color)GetValue(ShadeColorProperty);
        set => SetValue(ShadeColorProperty, value);
    }

    private static void OnStretchChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var cover = (RecommendationCoverImage)sender;
        cover._image.Stretch = (Stretch)args.NewValue;
        cover._requested = default;
        cover.Reload();
    }

    public RecommendationCoverImage()
    {
        _root.Children.Add(_image);
        _retry.Content = ResourceToolkit.GetLocalizedString(StringNames.Retry);
        AutomationProperties.SetName(_retry, ResourceToolkit.GetLocalizedString(StringNames.Retry));
        AutomationProperties.SetAutomationId(_retry, "RetryImage");
        _retry.Click += (_, _) => { _requested = default; Reload(); };
        _root.Children.Add(_retry);
        Content = _root;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
    }

    /// <summary>
    /// 按需创建占位动画：绝大多数封面命中缓存或解码很快，构造时创建 Shimmer
    /// 会让每张卡在视觉树上常驻一套渐变合成资源；只有真正开始下载时才实例化.
    /// </summary>
    private Shimmer EnsureLoading()
    {
        if (_loading is null)
        {
            _loading = new Shimmer { Visibility = Visibility.Collapsed };
            _root.Children.Insert(1, _loading);
        }

        return _loading;
    }

    private void HideLoading()
    {
        _wantLoading = false;
        if (_loading is null)
        {
            return;
        }

        _loading.IsActive = false;
        _loading.Visibility = Visibility.Collapsed;
    }

    private void SyncLoadingActivity()
    {
        // 内核 Shimmer 只在 IsActive=false 或卸载时停止合成动画；控件被隐藏但仍已加载时
        // 动画会继续跑，因此可见性也纳入门槛.
        if (_loading is not null)
        {
            _loading.IsActive = _wantLoading && IsLoaded && Visibility == Visibility.Visible;
        }
    }

    private void OnVisibilityChanged(DependencyObject sender, DependencyProperty property)
        => SyncLoadingActivity();

    private static void OnSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var cover = (RecommendationCoverImage)sender;
        cover._resizeTimer?.Stop();

        // 叠层页会复用用户空间页面：控件在收起或零尺寸时更换 Source 也必须立即
        // 丢弃上一位用户的位图并复位已请求状态，否则重新显示时旧图会被当成新图已就绪.
        cover._request?.Cancel();
        cover._request = null;
        cover._requested = default;

        // 头像串联会先用源头像占位；占位图一直保留到自己的解码结果落地，
        // 中途的图源变化（包括先清空）都不能把它抹掉，否则串联后会先空一段时间.
        if (cover._avatarPlaceholder is { } avatar && avatar != cover.Source)
        {
            cover._placeholderPending = false;
            cover._avatarPlaceholder = null;
        }

        if (!cover._placeholderPending)
        {
            cover._image.Source = null;
        }

        cover._retry.Visibility = Visibility.Collapsed;
        cover.HideLoading();
        cover.Reload();
    }

    private static void OnShadeColorChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var cover = (RecommendationCoverImage)sender;
        cover._requested = default;
        cover.Reload();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_cornerRadiusToken is null)
        {
            // Track later changes too: a one-off copy in Loaded goes stale when a
            // template or style updates the corner radius after first layout.
            _cornerRadiusToken = RegisterPropertyChangedCallback(
                CornerRadiusProperty, OnCornerRadiusChanged);
        }

        if (_visibilityToken is null)
        {
            _visibilityToken = RegisterPropertyChangedCallback(VisibilityProperty, OnVisibilityChanged);
        }

        _root.CornerRadius = CornerRadius;
        if (_observedRoot is not null)
        {
            _observedRoot.Changed -= OnRootChanged;
        }

        _observedRoot = XamlRoot;
        if (_observedRoot is not null)
        {
            _observedRoot.Changed += OnRootChanged;
        }

        SyncLoadingActivity();
        Reload();
    }

    private void OnCornerRadiusChanged(DependencyObject sender, DependencyProperty property)
        => _root.CornerRadius = CornerRadius;

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        // 快速挂回时，上一轮的 Unloaded 可能晚于新的 Loaded，不能清掉当前图片和请求。
        if (IsLoaded)
        {
            return;
        }

        _resizeTimer?.Stop();
        _pendingSize = default;
        if (_cornerRadiusToken is not null)
        {
            UnregisterPropertyChangedCallback(CornerRadiusProperty, _cornerRadiusToken.Value);
            _cornerRadiusToken = null;
        }

        if (_observedRoot is not null)
        {
            _observedRoot.Changed -= OnRootChanged;
            _observedRoot = null;
        }

        if (_visibilityToken is not null)
        {
            UnregisterPropertyChangedCallback(VisibilityProperty, _visibilityToken.Value);
            _visibilityToken = null;
        }

        _request?.Cancel();
        _request = null;
        _requested = default;
        _placeholderPending = false;
        _avatarPlaceholder = null;
        _image.Source = null;
        _retry.Visibility = Visibility.Collapsed;
        HideLoading();
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => ScheduleResize();

    private void OnSizeChanged(object sender, SizeChangedEventArgs args) => ScheduleResize();

    private void ScheduleResize()
    {
        if (!IsLoaded || ActualWidth <= 0 || ActualHeight <= 0 || XamlRoot is null)
        {
            return;
        }

        var size = ((int)Math.Ceiling(ActualWidth * XamlRoot.RasterizationScale),
            (int)Math.Ceiling(ActualHeight * XamlRoot.RasterizationScale));

        // Source 在收起或零尺寸时已经变化：尺寸恢复后立即加载新图，
        // 不再等待 200ms 的尺寸去抖，否则复用页会继续显示旧头像.
        if (_requested.Source != Source)
        {
            _resizeTimer?.Stop();
            Reload();
            return;
        }

        if (size == (_requested.Width, _requested.Height))
        {
            _resizeTimer?.Stop();
            return;
        }

        // XamlRoot.Changed also fires without a change in physical image size.
        // Do not postpone the pending decode for those notifications.
        if (_resizeTimer?.IsRunning == true && _pendingSize == size)
        {
            return;
        }

        _pendingSize = size;
        if (_resizeTimer is null)
        {
            _resizeTimer = DispatcherQueue.CreateTimer();
            _resizeTimer.IsRepeating = false;
            _resizeTimer.Interval = TimeSpan.FromMilliseconds(200);
            _resizeTimer.Tick += (_, _) => Reload();
        }

        // Keep the current surface while layout stretches it. Starting WIC on
        // every pixel of a resize creates work that cannot safely be cancelled.
        // Decode at the final physical size after the resize settles, including
        // DPI-only changes, without delaying layout or source changes.
        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    private async void Reload()
    {
        if (!IsLoaded || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var scale = XamlRoot.RasterizationScale;
        var key = (Source, (int)Math.Ceiling(ActualWidth * scale), (int)Math.Ceiling(ActualHeight * scale));
        if (_requested == key)
        {
            return;
        }

        var sourceChanged = _requested.Source != Source;
        _requested = key;
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        var token = request.Token;
        if (sourceChanged && (_avatarPlaceholder is null || _avatarPlaceholder != Source))
        {
            _image.Source = null;
        }

        _retry.Visibility = Visibility.Collapsed;
        var shouldShowLoading = Source is not null && _image.Source is null;
        if (shouldShowLoading)
        {
            _wantLoading = true;
            var shimmer = EnsureLoading();
            shimmer.Visibility = Visibility.Visible;
            SyncLoadingActivity();
        }
        else
        {
            HideLoading();
        }
        try
        {
            if (key.Source is null)
            {
                return;
            }

            var preview = BiliImagePreview.Create(key.Source, key.Item2, key.Item3,
                Stretch == Stretch.UniformToFill, SupportsModernPreviews);
            using var stream = await OpenAsync(preview, token);
            using var random = stream.AsRandomAccessStream();
            await Decodes.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                // Canceling the WinRT wrapper can complete before WIC stops using the
                // adapted stream (native AV on rapid unload/remount). Keep the stream
                // alive until native decoding completes, then reject stale results.
                var decoder = await BitmapDecoder.CreateAsync(random).AsTask();
                token.ThrowIfCancellationRequested();
                // Never enlarge the source; UniformToFill needs enough pixels on BOTH axes.
                var (outputWidth, outputHeight) = CoverDecodeSize.Calculate(
                    decoder.OrientedPixelWidth, decoder.OrientedPixelHeight, key.Item2, key.Item3, 1);
                var width = decoder.PixelWidth == decoder.OrientedPixelWidth ? outputWidth : outputHeight;
                var height = decoder.PixelHeight == decoder.OrientedPixelHeight ? outputHeight : outputWidth;
                var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    new BitmapTransform { ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant },
                    ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask();
                token.ThrowIfCancellationRequested();
                var result = new WriteableBitmap((int)outputWidth, (int)outputHeight);
                var data = pixels.DetachPixelData();
                ApplyShade(data, (int)outputWidth, (int)outputHeight, ShadeColor);
                using (var buffer = result.PixelBuffer.AsStream())
                {
                    await buffer.WriteAsync(data, token);
                }
                result.Invalidate();
                token.ThrowIfCancellationRequested();
                if (ReferenceEquals(_request, request) && IsLoaded)
                {
                    _placeholderPending = false;
                    _avatarPlaceholder = null;
                    _image.Source = result;
                    SourcePixelWidth = decoder.OrientedPixelWidth;
                    SourcePixelHeight = decoder.OrientedPixelHeight;
                    ImageOpened?.Invoke(this, EventArgs.Empty);
                }
            }
            finally
            {
                Decodes.Release();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            this.Get<ILogger<RecommendationCoverImage>>().LogWarning(ex, "Unable to load recommendation cover");
            if (ReferenceEquals(_request, request))
            {
                _requested = default;
                _retry.Visibility = ShowRetryButton && _image.Source is null && IsLoaded ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
                HideLoading();
            }
        }
    }

    private static async Task<Stream> OpenAsync(Uri uri, CancellationToken token)
    {
        if (uri.IsFile)
        {
            return File.OpenRead(uri.LocalPath);
        }

        var cached = await Cache.GetCacheFilePathAsync(uri.ToString());
        token.ThrowIfCancellationRequested();
        if (cached is not null)
        {
            return File.OpenRead(cached);
        }

        Task<byte[]> pending;
        lock (Pending)
        {
            if (!Pending.TryGetValue(uri.ToString(), out pending!))
            {
                var completion = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                pending = completion.Task;
                Pending.Add(uri.ToString(), pending);
                _ = DownloadAsync(uri, completion);
            }
        }

        return new MemoryStream(await pending.WaitAsync(token), writable: false);
    }

    // The shade fades from clear at 54% of the cover height to 51% of the
    // requested alpha at 80%, then to the requested alpha at the bottom edge.
    private static readonly (double Offset, double Alpha)[] ShadeStops = [(0.54, 0), (0.8, 0.512), (1, 1)];

    private static void ApplyShade(byte[] pixels, int width, int height, Color color)
    {
        var maxAlpha = color.A / 255d;
        if (maxAlpha <= 0 || width <= 0 || height <= 0)
        {
            return;
        }

        for (var y = 0; y < height; y++)
        {
            var alpha = maxAlpha * InterpolateShade((y + 0.5) / height);
            if (alpha <= 0)
            {
                continue;
            }

            var shade = (B: color.B * alpha, G: color.G * alpha, R: color.R * alpha);
            var remain = 1 - alpha;
            var offset = y * width * 4;
            for (var i = offset; i < offset + width * 4; i += 4)
            {
                pixels[i] = (byte)((pixels[i] * remain) + shade.B + 0.5);
                pixels[i + 1] = (byte)((pixels[i + 1] * remain) + shade.G + 0.5);
                pixels[i + 2] = (byte)((pixels[i + 2] * remain) + shade.R + 0.5);
                pixels[i + 3] = (byte)((pixels[i + 3] * remain) + (alpha * 255) + 0.5);
            }
        }
    }

    private static double InterpolateShade(double position)
    {
        if (position <= ShadeStops[0].Offset)
        {
            return ShadeStops[0].Alpha;
        }

        for (var i = 1; i < ShadeStops.Length; i++)
        {
            if (position <= ShadeStops[i].Offset)
            {
                var previous = ShadeStops[i - 1];
                var progress = (position - previous.Offset) / (ShadeStops[i].Offset - previous.Offset);
                return previous.Alpha + ((ShadeStops[i].Alpha - previous.Alpha) * progress);
            }
        }

        return ShadeStops[^1].Alpha;
    }

    private static async Task DownloadAsync(Uri uri, TaskCompletionSource<byte[]> completion)
    {
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await Downloads.WaitAsync(deadline.Token);
            try
            {
                var bytes = await InternalHttpExtensions.ImageClient.GetByteArrayAsync(uri, deadline.Token);
                // A recycled consumer must not cancel another consumer or leave
                // a partially written cache entry behind.
                await Cache.WriteCacheAsync(uri.ToString(), bytes);
                completion.TrySetResult(bytes);
            }
            finally
            {
                Downloads.Release();
            }
        }
        catch (OperationCanceledException ex)
        {
            completion.TrySetException(new TimeoutException("Image download exceeded its deadline.", ex));
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
        finally
        {
            lock (Pending)
            {
                Pending.Remove(uri.ToString());
            }
        }
    }
}
