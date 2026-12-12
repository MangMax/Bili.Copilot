// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Forms;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media.Imaging;
using Richasy.BiliKernel.Models.Appearance;
using Richasy.WinUIKernel.Share.Base;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Input;

namespace BiliCopilot.UI.Controls.Components;

/// <summary>
/// 表情富文本.
/// </summary>
public sealed partial class EmoteTextBlock : LayoutUserControlBase
{
    private bool _expanded;
    private bool _hasRenderedText;
    private string? _lastRenderedText;
    private IReadOnlyDictionary<string, BiliImage>? _lastRenderedEmotes;
    private IReadOnlyList<TextLink>? _lastRenderedLinks;

    public static readonly DependencyProperty ExpandInlineProperty =
        DependencyProperty.Register(nameof(ExpandInline), typeof(bool), typeof(EmoteTextBlock), new PropertyMetadata(false));

    /// <summary>Expand long dynamic text in place instead of opening the comment overflow flyout.</summary>
    public bool ExpandInline
    {
        get => (bool)GetValue(ExpandInlineProperty);
        set => SetValue(ExpandInlineProperty, value);
    }

    /// <summary>Optional fixed inline-image height; NaN preserves the intrinsic image layout.</summary>
    public static readonly DependencyProperty EmoteHeightProperty =
        DependencyProperty.Register(nameof(EmoteHeight), typeof(double), typeof(EmoteTextBlock), new PropertyMetadata(double.NaN));

    /// <summary>Gets or sets a reserved inline-image height.</summary>
    public double EmoteHeight
    {
        get => (double)GetValue(EmoteHeightProperty);
        set => SetValue(EmoteHeightProperty, value);
    }

    /// <summary>
    /// <see cref="MaxLines"/> 的依赖属性.
    /// </summary>
    public static readonly DependencyProperty MaxLinesProperty =
        DependencyProperty.Register(nameof(MaxLines), typeof(int), typeof(EmoteTextBlock), new PropertyMetadata(4));

    /// <summary>
    /// <see cref="Text"/> 的依赖属性.
    /// </summary>
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(EmoteText), typeof(EmoteTextBlock), new PropertyMetadata(default, new PropertyChangedCallback(OnTextChanged)));

    /// <summary>
    /// <see cref="SeekCommand"/> 的依赖属性.
    /// </summary>
    /// <remarks>
    /// 用于把正文里的 <c>mm:ss</c> 时间戳渲染成可点击链接，参数为跳转秒数.
    /// </remarks>
    public static readonly DependencyProperty SeekCommandProperty =
        DependencyProperty.Register(nameof(SeekCommand), typeof(ICommand), typeof(EmoteTextBlock), new PropertyMetadata(default));

    /// <summary>
    /// Initializes a new instance of the <see cref="EmoteTextBlock"/> class.
    /// </summary>
    public EmoteTextBlock() => InitializeComponent();

    /// <summary>
    /// 最大行数.
    /// </summary>
    public int MaxLines
    {
        get => (int)GetValue(MaxLinesProperty);
        set => SetValue(MaxLinesProperty, value);
    }

    /// <summary>
    /// 输入的文本.
    /// </summary>
    public EmoteText Text
    {
        get => (EmoteText)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>
    /// 时间戳点击后执行跳转的命令，参数为秒数.
    /// </summary>
    public ICommand? SeekCommand
    {
        get => (ICommand?)GetValue(SeekCommandProperty);
        set => SetValue(SeekCommandProperty, value);
    }

    /// <summary>Supplies a context menu for both the inline and expanded selectable text.</summary>
    public void SetTextContextFlyout(MenuFlyout flyout)
    {
        RichBlock.ContextFlyout = flyout;
        FlyoutRichBlock.ContextFlyout = flyout;
        RichBlock.SelectionFlyout = null;
        FlyoutRichBlock.SelectionFlyout = null;
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var instance = d as EmoteTextBlock;
        instance._expanded = false;
        if (instance.RichBlock is not null) instance.RichBlock.MaxLines = instance.MaxLines;
        instance.InitializeContent();

        instance.FlyoutRichBlock?.Blocks?.Clear();
    }

    private static bool AreEmotesEquivalent(IReadOnlyDictionary<string, BiliImage>? left, IReadOnlyDictionary<string, BiliImage>? right)
        => ReferenceEquals(left, right) || (left is not { Count: > 0 } && right is not { Count: > 0 });

    private static bool AreLinksEquivalent(IReadOnlyList<TextLink>? left, IReadOnlyList<TextLink>? right)
        => ReferenceEquals(left, right) || (left is not { Count: > 0 } && right is not { Count: > 0 });

    private bool IsSameRenderedText(EmoteText text)
        => _hasRenderedText
            && string.Equals(_lastRenderedText, text.Text, StringComparison.Ordinal)
            && AreEmotesEquivalent(_lastRenderedEmotes, text.Emotes)
            && AreLinksEquivalent(_lastRenderedLinks, text.Links);

    private void InitializeContent()
    {
        if (RichBlock != null)
        {
            if (Text is null || !IsSameRenderedText(Text))
            {
                RichBlock.Blocks.Clear();
                Paragraph para = null;
                if (Text != null)
                {
                    _hasRenderedText = true;
                    _lastRenderedText = Text.Text;
                    _lastRenderedEmotes = Text.Emotes;
                    _lastRenderedLinks = Text.Links;
                    para = ParseText();
                }
                else
                {
                    _hasRenderedText = false;
                    _lastRenderedText = null;
                    _lastRenderedEmotes = null;
                    _lastRenderedLinks = null;
                }

                if (para != null)
                {
                    RichBlock.Visibility = Visibility.Visible;
                    RichBlock.Blocks.Add(para);
                }
                else
                {
                    RichBlock.Visibility = Visibility.Collapsed;
                }

                CheckTextTrim();
            }
        }

        if (Text?.Pictures?.Count > 0)
        {
            var gallery = FindName("Gallery") as ItemsRepeater;
            if (gallery is not null)
            {
                if (!ReferenceEquals(gallery.ItemsSource, Text.Pictures))
                {
                    if (MultiPictureSize < 120 && Text.Pictures.Count > 1 && gallery.Layout is not UniformGridLayout)
                    {
                        gallery.Layout = new UniformGridLayout
                        {
                            MaximumRowsOrColumns = 3,
                            MinColumnSpacing = 4,
                            MinRowSpacing = 4,
                        };
                    }

                    gallery.ItemsSource = Text.Pictures;
                }

                gallery.Visibility = Visibility.Visible;
            }
        }
        else if (Gallery is not null)
        {
            Gallery.ItemsSource = default;
            Gallery.Visibility = Visibility.Collapsed;
        }
    }

    private void OnTextTrimChanged(RichTextBlock sender, IsTextTrimmedChangedEventArgs args)
        => CheckTextTrim();

    private Paragraph? ParseText()
    {
        if (Text.Links is not null)
        {
            return ParseLinkedText();
        }

        return ParseLegacyText();
    }

    // 没有链接信息（动态、聊天消息）时保持原有渲染：只挑出表情，时间戳仍然可点击.
    private Paragraph? ParseLegacyText()
    {
        if (string.IsNullOrEmpty(Text.Text))
        {
            return default;
        }

        var text = Text.Text;
        var emotes = Text.Emotes;
        var para = new Paragraph();

        if (emotes != null && emotes.Count > 0)
        {
            // 有表情存在，进行处理.
            var emojiRegex = new Regex(@"(\[.*?\])");
            var splitContents = emojiRegex.Split(text).Where(p => p.Length > 0).ToArray();
            foreach (var content in splitContents)
            {
                if (emojiRegex.IsMatch(content))
                {
                    _ = emotes.TryGetValue(content, out var emoji);
                    if (emoji != null && emoji.Uri is not null)
                    {
                        var inlineCon = new InlineUIContainer();
                        // Reserve the inline box before decoding; image arrival must not change line height.
                        var width = !double.IsNaN(EmoteHeight) && emoji.Width > 0 && emoji.Height > 0
                            ? Math.Clamp(EmoteHeight * emoji.Width / emoji.Height, 16d, 96d)
                            : 20d;
                        var img = new Image
                        {
                            Width = width,
                            Height = EmoteHeight,
                            Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(2, 0, 2, -4),
                        };
                        var bitmap = new BitmapImage(emoji.Uri) { DecodePixelWidth = 40 };
                        img.Source = bitmap;
                        inlineCon.Child = img;
                        para.Inlines.Add(inlineCon);
                    }
                    else
                    {
                        AppendInlineText(para, content);
                    }
                }
                else
                {
                    AppendInlineText(para, content);
                }
            }
        }
        else
        {
            AppendInlineText(para, text);
        }

        return para;
    }

    // 评论等带链接信息的文本按服务端描述切分：提及、话题、站内链接与短链可点击.
    private Paragraph? ParseLinkedText()
    {
        if (string.IsNullOrEmpty(Text.Text) && Text.Links is not { Count: > 0 })
        {
            return default;
        }

        var segments = TextLinkParser.Parse(Text.Text, Text.Emotes, Text.Links);
        if (segments.Count == 0)
        {
            return default;
        }

        var para = new Paragraph();
        foreach (var segment in segments)
        {
            switch (segment.Kind)
            {
                case TextSegmentKind.Emote:
                    if (Text.Emotes?.TryGetValue(segment.Text, out var image) == true && image?.Uri is not null)
                    {
                        para.Inlines.Add(CreateEmoteInline(image));
                    }
                    else
                    {
                        TimestampTextPresenter.AppendLines(para, segment.Text, SeekCommand);
                    }

                    break;
                case TextSegmentKind.Link:
                    AddLink(para, segment);
                    break;
                default:
                    TimestampTextPresenter.AppendLines(para, segment.Text, SeekCommand);
                    break;
            }
        }

        return para;
    }

    // 在解码前预留内联空间，图片到达不得改变行高.
    private InlineUIContainer CreateEmoteInline(BiliImage emoji)
    {
        var width = !double.IsNaN(EmoteHeight) && emoji.Width > 0 && emoji.Height > 0
            ? Math.Clamp(EmoteHeight * emoji.Width / emoji.Height, 16d, 96d)
            : 20d;
        return new InlineUIContainer
        {
            Child = new Image
            {
                Width = width,
                Height = EmoteHeight,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 2, -4),
                Source = new BitmapImage(emoji.Uri) { DecodePixelWidth = 40 },
            },
        };
    }

    // 服务端随链接下发的小图标。旁边的链接本身已经说明了一切.
    private static InlineUIContainer CreateLinkIcon(Uri uri)
    {
        var icon = new InlineUIContainer
        {
            Child = new Image
            {
                Width = 16,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 3, -3),
                Source = new BitmapImage(uri) { DecodePixelWidth = 32 },
            },
        };
        AutomationProperties.SetAccessibilityView(icon.Child, AccessibilityView.Raw);
        return icon;
    }

    private InlineUIContainer CreateInlineMark(string templateKey)
        => new() { Child = (UIElement)((DataTemplate)Resources[templateKey]).LoadContent() };

    private static string DescribeDestination(TextSegment segment)
    {
        var destination = segment.Destination!;
        if (destination.IsShortLink)
        {
            // 去向只有在打开时才知道：说它是什么，而不是猜测.
            return ResourceToolkit.GetLocalizedString(StringNames.TextLinkShortLink);
        }

        if (destination.IsExternal)
        {
            // 说明浏览器将显示哪个网站：链接的文字不一定与去向一致.
            var template = segment.Link?.Kind == TextLinkKind.Goods ? StringNames.TextLinkGoodsTemplate : StringNames.TextLinkBrowserTemplate;
            return string.Format(CultureInfo.CurrentCulture, ResourceToolkit.GetLocalizedString(template), destination.WebUri!.IdnHost);
        }

        return ResourceToolkit.GetLocalizedString(destination.Kind switch
        {
            TextLinkDestinationKind.User => StringNames.TextLinkUser,
            TextLinkDestinationKind.Search => segment.Link?.Kind == TextLinkKind.Topic ? StringNames.TextLinkTopic : StringNames.TextLinkSearch,
            TextLinkDestinationKind.Video => StringNames.TextLinkVideo,
            TextLinkDestinationKind.Live => StringNames.TextLinkLive,
            TextLinkDestinationKind.Article => StringNames.TextLinkArticle,
            _ => StringNames.TextLinkPgc,
        });
    }

    // 链接是句子的一段：随周围文字换行的强调文本。系统 Hyperlink 带来悬停与按下颜色、
    // 手形指针、制表位与 Enter/Space 触发。字重是无下划线时的第二重区分，与时间戳链接一致.
    private void AddLink(Paragraph para, TextSegment segment)
    {
        var destination = segment.Destination!;
        var isNote = segment.IsAttached;
        var isGoods = segment.Link?.Kind == TextLinkKind.Goods;
        var shown = isNote ? ResourceToolkit.GetLocalizedString(StringNames.TextLinkNote) : TextLinkParser.GetDisplayText(segment);
        var full = isNote ? null : TextLinkParser.GetFullText(segment);
        var action = DescribeDestination(segment);

        if (isNote && para.Inlines.Count > 0)
        {
            para.Inlines.Add(new LineBreak());
        }

        // 图片不能放在 Hyperlink 里，所以紧挨着放.
        var icon = isGoods
            ? CreateInlineMark("GoodsLinkMark")
            : segment.Link?.Icon?.Uri is { } iconUri ? CreateLinkIcon(iconUri) : null;
        var isIconTrailing = !isGoods && segment.Link?.IsIconTrailing == true;
        if (icon is not null && !isIconTrailing)
        {
            para.Inlines.Add(icon);
        }

        var link = new Hyperlink
        {
            UnderlineStyle = UnderlineStyle.None,
            FontWeight = FontWeights.SemiBold,
        };
        link.Inlines.Add(new Run { Text = shown });
        AutomationProperties.SetName(link, string.Format(
            CultureInfo.CurrentCulture,
            ResourceToolkit.GetLocalizedString(StringNames.TextLinkNameTemplate),
            full ?? shown,
            action));
        ToolTipService.SetToolTip(link, full is null ? action : action + "\n" + TextLinkParser.Shorten(full, 200));

        // 用户空间或专栏在自己的数据到达前使用的名称.
        var name = segment.Link?.Kind == TextLinkKind.Mention ? segment.Text.TrimStart('@') : segment.Link?.Title;
        var isAsking = false;
        link.Click += async (_, _) =>
        {
            // 链接可能在“展开全部”浮层里，否则它会一直盖在新页面上.
            OverflowButton.Flyout?.Hide();
            if (!destination.IsShortLink)
            {
                await TextLinkNavigator.OpenAsync(this, destination, name);
                return;
            }

            // 短链需要片刻查明去向。期间链接变暗，再次按下不起作用，
            // 且只有这段文本仍然显示时才采用答案.
            if (isAsking)
            {
                return;
            }

            isAsking = true;
            var text = Text;
            link.Foreground = PendingLinkTone.Foreground;
            try
            {
                await TextLinkNavigator.OpenAsync(this, destination, name, link, () => IsLoaded && ReferenceEquals(Text, text));
            }
            finally
            {
                link.ClearValue(TextElement.ForegroundProperty);
                isAsking = false;
            }
        };
        para.Inlines.Add(link);

        if (icon is not null && isIconTrailing)
        {
            para.Inlines.Add(icon);
        }

        if (destination.IsExternal)
        {
            // 标记每个离开应用的链接，使它们读起来不像提及或视频.
            para.Inlines.Add(CreateInlineMark("ExternalLinkMark"));
        }
    }

    /// <summary>
    /// 把一段纯文本写入段落，其中的时间戳由共享呈现器渲染为可点击链接.
    /// </summary>
    /// <param name="para">目标段落.</param>
    /// <param name="content">文本内容.</param>
    private void AppendInlineText(Paragraph para, string content)
    {
        if (!ExpandInline)
        {
            TimestampTextPresenter.Append(para, content, SeekCommand);
            return;
        }

        var position = 0;
        foreach (Match match in MomentLinkRegex().Matches(content))
        {
            TimestampTextPresenter.AppendLines(para, content[position..match.Index], SeekCommand);
            var keyword = match.Value.Trim('#', '@');
            var scope = match.Value[0] == '@' ? "upuser" : "all";
            var link = new Hyperlink { NavigateUri = new Uri($"https://search.bilibili.com/{scope}?keyword={Uri.EscapeDataString(keyword)}") };
            link.Inlines.Add(new Run { Text = match.Value });
            para.Inlines.Add(link);
            position = match.Index + match.Length;
        }
        TimestampTextPresenter.AppendLines(para, content[position..], SeekCommand);
    }

    [GeneratedRegex(@"#[^#\r\n]+#|@[\p{L}\p{N}_-]+")]
    private static partial Regex MomentLinkRegex();

    private void CheckTextTrim()
    {
        if (ExpandInline)
        {
            OverflowButton.Flyout = null;
            var label = ResourceToolkit.GetLocalizedString(_expanded ? StringNames.CollapseMomentText : StringNames.ExpandMomentText);
            OverflowButton.Content = label;
            AutomationProperties.SetName(OverflowButton, label);
        }
        OverflowButton.Visibility = RichBlock.IsTextTrimmed || (ExpandInline && _expanded) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnOverflowClick(object sender, RoutedEventArgs args)
    {
        if (!ExpandInline) return;
        _expanded = !_expanded;
        RichBlock.MaxLines = _expanded ? 0 : MaxLines;
        CheckTextTrim();
    }

    /// <summary>Thumbnail size for multi-image posts, set before the first layout.</summary>
    public double MultiPictureSize { get; set; } = 120;

    private void OnPicturePrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        var picture = (CommentPicture)args.Element;
        picture.Width = picture.Height = sender.ItemsSourceView.Count > 1 ? MultiPictureSize : 120;
        picture.SetPicture(sender.ItemsSourceView.GetAt(args.Index) as BiliImage);
    }

    private void OnPictureClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
        => ((CommentPicture)args.Element).SetPicture(null);

    private void OnImageTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (sender is CommentPicture { Picture: { } image } && Text?.Pictures is { } pictures)
        {
            new GalleryWindow(image, [.. pictures]).Activate();
        }
    }

    private void OnOverflowFlyoutOpened(object sender, object e)
    {
        if (FlyoutRichBlock.Blocks.Count > 0)
        {
            return;
        }

        var para = ParseText();
        if (para != null)
        {
            FlyoutRichBlock.Blocks.Add(para);
        }
    }
}
