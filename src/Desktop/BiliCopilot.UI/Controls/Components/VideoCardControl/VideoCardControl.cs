// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Icons;
using BiliCopilot.UI.Models.Constants;
using Microsoft.Extensions.Logging;
using BiliCopilot.UI.ViewModels.Components;
using System.ComponentModel;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Items;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Richasy.BiliKernel.Models.Media;
using Richasy.WinUIKernel.Share.Base;
using Richasy.WinUIKernel.Share.Toolkits;

namespace BiliCopilot.UI.Controls.Components;

/// <summary>
/// 视频卡片控件.
/// </summary>
public partial class VideoCardControl : LayoutControlBase<VideoItemViewModel>
{
    public static readonly DependencyProperty ShowDescriptionProperty = DependencyProperty.Register(
        nameof(ShowDescription), typeof(bool), typeof(VideoCardControl), new PropertyMetadata(false));

    /// <summary>Shows the video introduction in comprehensive dynamics.</summary>
    public bool ShowDescription
    {
        get => (bool)GetValue(ShowDescriptionProperty);
        set => SetValue(ShowDescriptionProperty, value);
    }

    public static readonly DependencyProperty MinimumTitleHeightProperty = DependencyProperty.Register(
        nameof(MinimumTitleHeight), typeof(double), typeof(VideoCardControl), new PropertyMetadata(50d));

    /// <summary>Reserves title space when the video is arranged in a uniform grid.</summary>
    public double MinimumTitleHeight
    {
        get => (double)GetValue(MinimumTitleHeightProperty);
        set => SetValue(MinimumTitleHeightProperty, value);
    }

    public static readonly DependencyProperty ShowAuthorProperty = DependencyProperty.Register(
        nameof(ShowAuthor), typeof(bool), typeof(VideoCardControl), new PropertyMetadata(true));

    /// <summary>Shows the author row; user-space lists already belong to one author.</summary>
    public bool ShowAuthor
    {
        get => (bool)GetValue(ShowAuthorProperty);
        set => SetValue(ShowAuthorProperty, value);
    }

    public static readonly DependencyProperty ShowUserSpaceEntryProperty = DependencyProperty.Register(
        nameof(ShowUserSpaceEntry), typeof(bool), typeof(VideoCardControl), new PropertyMetadata(true));

    /// <summary>Shows「进入用户空间」in the card menu; hidden on user-space pages.</summary>
    public bool ShowUserSpaceEntry
    {
        get => (bool)GetValue(ShowUserSpaceEntryProperty);
        set => SetValue(ShowUserSpaceEntryProperty, value);
    }

    public static readonly DependencyProperty CardTitleProperty = DependencyProperty.Register(
        nameof(CardTitle), typeof(string), typeof(VideoCardControl), new PropertyMetadata(null));

    public static readonly DependencyProperty CardAuthorProperty = DependencyProperty.Register(
        nameof(CardAuthor), typeof(string), typeof(VideoCardControl), new PropertyMetadata(null));

    public static readonly DependencyProperty ArtworkProperty = DependencyProperty.Register(
        nameof(Artwork), typeof(FrameworkElement), typeof(VideoCardControl), new PropertyMetadata(null));

    public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(
        nameof(Footer), typeof(FrameworkElement), typeof(VideoCardControl), new PropertyMetadata(null));

    public static readonly DependencyProperty CardMenuProperty = DependencyProperty.Register(
        nameof(CardMenu), typeof(FlyoutBase), typeof(VideoCardControl), new PropertyMetadata(null));

    public static readonly DependencyProperty ShowMoreProperty = DependencyProperty.Register(
        nameof(ShowMore), typeof(bool), typeof(VideoCardControl), new PropertyMetadata(true));

    public static readonly DependencyProperty ShowMetadataProperty = DependencyProperty.Register(
        nameof(ShowMetadata), typeof(bool), typeof(VideoCardControl), new PropertyMetadata(true));

    public static readonly DependencyProperty TitleMaxLinesProperty = DependencyProperty.Register(
        nameof(TitleMaxLines), typeof(int), typeof(VideoCardControl), new PropertyMetadata(2));

    public int TitleMaxLines
    {
        get => (int)GetValue(TitleMaxLinesProperty);
        set => SetValue(TitleMaxLinesProperty, value);
    }

    public bool ShowMetadata
    {
        get => (bool)GetValue(ShowMetadataProperty);
        set => SetValue(ShowMetadataProperty, value);
    }

    public static readonly DependencyProperty CardSelectedProperty = DependencyProperty.Register(
        nameof(CardSelected), typeof(bool), typeof(VideoCardControl), new PropertyMetadata(false));

    public bool CardSelected
    {
        get => (bool)GetValue(CardSelectedProperty);
        set => SetValue(CardSelectedProperty, value);
    }

    public static readonly DependencyProperty CardCommandProperty = DependencyProperty.Register(
        nameof(CardCommand), typeof(System.Windows.Input.ICommand), typeof(VideoCardControl),
        new PropertyMetadata(null, (sender, _) =>
        {
            var card = (VideoCardControl)sender;
            card.ApplyViewModelCommands(card.ViewModel);
        }));

    public string? CardTitle
    {
        get => (string?)GetValue(CardTitleProperty);
        set => SetValue(CardTitleProperty, value);
    }

    public string? CardAuthor
    {
        get => (string?)GetValue(CardAuthorProperty);
        set => SetValue(CardAuthorProperty, value);
    }

    public FrameworkElement? Artwork
    {
        get => (FrameworkElement?)GetValue(ArtworkProperty);
        set => SetValue(ArtworkProperty, value);
    }

    public FrameworkElement? Footer
    {
        get => (FrameworkElement?)GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }

    public FlyoutBase? CardMenu
    {
        get => (FlyoutBase?)GetValue(CardMenuProperty);
        set => SetValue(CardMenuProperty, value);
    }

    public bool ShowMore
    {
        get => (bool)GetValue(ShowMoreProperty);
        set => SetValue(ShowMoreProperty, value);
    }

    public System.Windows.Input.ICommand? CardCommand
    {
        get => (System.Windows.Input.ICommand?)GetValue(CardCommandProperty);
        set => SetValue(CardCommandProperty, value);
    }

    public event RoutedEventHandler? CardClick;

    private ButtonBase _rootCard;
    private Button _userButton;
    private Button _authorButton;
    private Button? _moreButton;
    private RecommendationCoverImage? _avatarCover;
    private CancellationTokenSource? _authorRequest;
    private AccountViewModel? _account;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoCardControl"/> class.
    /// </summary>
    public VideoCardControl() : this(useOnlineMetadata: true)
    {
    }

    protected VideoCardControl(bool useOnlineMetadata)
    {
        DefaultStyleKey = typeof(VideoCardControl);
        if (useOnlineMetadata)
        {
            SetBinding(CardSelectedProperty, new Microsoft.UI.Xaml.Data.Binding
            {
                Source = this,
                Path = new PropertyPath("ViewModel.IsSelected"),
            });
            SetBinding(CardTitleProperty, new Microsoft.UI.Xaml.Data.Binding
            {
                Source = this,
                Path = new PropertyPath("ViewModel.Title"),
            });
            SetBinding(CardAuthorProperty, new Microsoft.UI.Xaml.Data.Binding
            {
                Source = this,
                Path = new PropertyPath("ViewModel.AuthorDisplayName"),
            });
        }
        // CardControl is a ButtonBase and marks pointer events as handled, so a
        // plain subscription on it never fires for the template's content.
        AddHandler(PointerEnteredEvent, new PointerEventHandler(OnPopularPointerEntered), true);
        AddHandler(PointerExitedEvent, new PointerEventHandler(OnPopularPointerExited), true);
        Loaded += OnCardLoaded;
        Unloaded += OnCardUnloaded;
    }

    /// <inheritdoc/>
    protected override void OnApplyTemplate()
    {
        if (_moreButton is not null) _moreButton.Click -= OnMoreClick;
        if (_userButton is not null) _userButton.Click -= OnUserSpaceClick;
        if (_authorButton is not null) _authorButton.Click -= OnUserSpaceClick;
        _moreButton = GetTemplateChild("MoreButton") as Button;
        if (_moreButton is not null) _moreButton.Click += OnMoreClick;
        if (_rootCard is not null) _rootCard.Click -= OnCardClick;
        _rootCard = GetTemplateChild("RootCard") as ButtonBase;
        if (_rootCard is not null) _rootCard.Click += OnCardClick;
        _userButton = GetTemplateChild("UserButton") as Button;
        _authorButton = GetTemplateChild("AuthorButton") as Button;
        _avatarCover = GetTemplateChild("AvatarCover") is RecommendationCoverImage avatar ? avatar : null;
        if (_userButton is not null) _userButton.Click += OnUserSpaceClick;
        if (_authorButton is not null) _authorButton.Click += OnUserSpaceClick;
        if (IsLoaded) RefreshPopularCardData();
        ApplyViewModelCommands(ViewModel);
    }

    private void OnCardClick(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(args.OriginalSource, _rootCard))
        {
            CardClick?.Invoke(this, args);
        }
    }

    private void OnUserSpaceClick(object sender, RoutedEventArgs args)
    {
        if (ViewModel is null || !ViewModel.CanOpenUserSpace)
        {
            return;
        }

        // 头像与作者名共用同一条动画路径；没有头像的模板只会取消旧请求并正常导航。
        UserSpaceNavigation.Open(_avatarCover, ViewModel.UserSpaceProfile, ViewModel.ShowUserSpaceCommand);
    }

    private void OnPopularPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        if (ViewModel?.Style != VideoCardStyle.Moment) SetPopularPointerState(true);
    }

    private void OnPopularPointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (ViewModel?.Style != VideoCardStyle.Moment) SetPopularPointerState(false);
    }

    private void SetPopularPointerState(bool hovered)
        => VisualStateManager.GoToState(this, hovered ? "PopularPointerOver" : "PopularNormal", false);

    private void ResetPopularCover()
        => VisualStateManager.GoToState(this, "PopularNormal", false);

    private void OnCardLoaded(object sender, RoutedEventArgs args)
    {
        ContextRequested -= OnContextRequested;
        ContextRequested += OnContextRequested;
        RefreshPopularCardData();
    }

    private void OnCardUnloaded(object sender, RoutedEventArgs args)
    {
        ResetPopularCover();
        ContextRequested -= OnContextRequested;
        if (_account is not null) _account.PropertyChanged -= OnAccountChanged;
        _account = null;
        _authorRequest?.Cancel();
        _authorRequest?.Dispose();
        _authorRequest = null;
        ContextFlyout?.Hide();
    }

    private void OnAccountChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(AccountViewModel.MyProfile) or null or "")
        {
            // Following is account-specific; the shared batcher invalidates old-account results.
            if (ViewModel is not null) ViewModel.IsAuthorFollowed = null;
            RefreshPopularCardData();
        }
    }

    private void RefreshPopularCardData()
    {
        _authorRequest?.Cancel();
        _authorRequest?.Dispose();
        _authorRequest = null;
        if (!IsLoaded || _moreButton is null || ViewModel is not { IsFeedCard: true } model)
        {
            if (_account is not null) _account.PropertyChanged -= OnAccountChanged;
            _account = null;
            return;
        }
        _account ??= this.Get<AccountViewModel>();
        _account.PropertyChanged -= OnAccountChanged;
        _account.PropertyChanged += OnAccountChanged;
        var request = new CancellationTokenSource();
        _authorRequest = request;
        _ = LoadPopularFollowingAsync(model, request.Token);
        _ = LoadPopularMetadataAsync(model, request.Token);
    }

    private async Task LoadPopularFollowingAsync(VideoItemViewModel model, CancellationToken token)
    {
        try
        {
            await model.LoadPopularFollowingAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // Relationship failure must not prevent the card's existing play/menu commands.
            this.Get<ILogger<VideoCardControl>>().LogWarning(ex, "Unable to complete popular-card following state.");
        }
    }

    private async Task LoadPopularMetadataAsync(VideoItemViewModel model, CancellationToken token)
    {
        try { await model.LoadPopularMetadataAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            this.Get<ILogger<VideoCardControl>>().LogWarning(ex, "Unable to complete popular-card video metadata.");
        }
    }

    /// <inheritdoc/>
    protected override void OnViewModelChanged(VideoItemViewModel? oldValue, VideoItemViewModel? newValue)
    {
        ResetPopularCover();
        ContextFlyout?.Hide();
        ContextFlyout = null;
        RefreshPopularCardData();
        ApplyViewModelCommands(newValue);
    }

    private void ApplyViewModelCommands(VideoItemViewModel? viewModel)
    {
        if (_rootCard is not null)
        {
            _rootCard.Command = CardCommand ?? viewModel?.PlayCommand;
        }

        // 作者入口改由 Click 处理：先准备头像串联再执行导航命令。
        // 右键菜单仍直接绑定 ShowUserSpaceCommand，不参与动画。
        if (_userButton is not null)
        {
            _userButton.Command = null;
            _userButton.IsEnabled = viewModel?.CanOpenUserSpace == true;
        }

        if (_authorButton is not null)
        {
            _authorButton.Command = null;
            var isOffline = Artwork is not null;
            _authorButton.IsEnabled = isOffline || viewModel?.CanOpenUserSpace == true;
            _authorButton.IsHitTestVisible = !isOffline;
            _authorButton.IsTabStop = !isOffline;
        }
    }

    private static MenuFlyoutItem CreatePrivatePlayItem()
    {
        return new MenuFlyoutItem()
        {
            Text = ResourceToolkit.GetLocalizedString(StringNames.PlayInPrivate),
            Icon = new FontIcon { FontFamily = IconGlyph.FontFamily, Glyph = IconGlyph.EyeOff },
            Tag = nameof(ViewModel.PlayInPrivateCommand),
        };
    }

    private static MenuFlyoutItem CreateUserSpaceItem()
    {
        return new MenuFlyoutItem()
        {
            Text = ResourceToolkit.GetLocalizedString(StringNames.EnterUserSpace),
            Icon = new FontIcon { FontFamily = IconGlyph.FontFamily, Glyph = IconGlyph.Person },
            Tag = nameof(ViewModel.ShowUserSpaceCommand),
        };
    }

    private static MenuFlyoutItem CreateAddViewLaterItem()
    {
        return new MenuFlyoutItem()
        {
            Text = ResourceToolkit.GetLocalizedString(StringNames.AddToViewLater),
            Icon = new FontIcon { FontFamily = IconGlyph.FontFamily, Glyph = IconGlyph.CalendarAdd },
            Tag = nameof(ViewModel.AddToViewLaterCommand),
        };
    }

    private MenuFlyoutItem CreateRemoveViewLaterItem()
    {
        return new MenuFlyoutItem()
        {
            Text = ResourceToolkit.GetLocalizedString(StringNames.Remove),
            Icon = new FontIcon { FontFamily = IconGlyph.FontFamily, Glyph = IconGlyph.Delete, Foreground = this.Get<IResourceToolkit>().GetThemeBrush("SystemFillColorCriticalBrush") },
            Tag = nameof(ViewModel.RemoveViewLaterCommand),
        };
    }

    private MenuFlyoutItem CreateRemoveHistoryItem()
    {
        return new MenuFlyoutItem()
        {
            Text = ResourceToolkit.GetLocalizedString(StringNames.Remove),
            Icon = new FontIcon { FontFamily = IconGlyph.FontFamily, Glyph = IconGlyph.Delete, Foreground = this.Get<IResourceToolkit>().GetThemeBrush("SystemFillColorCriticalBrush") },
            Tag = nameof(ViewModel.RemoveHistoryCommand),
        };
    }

    private MenuFlyoutItem CreateRemoveFavoriteItem()
    {
        return new MenuFlyoutItem() { Text = ResourceToolkit.GetLocalizedString(StringNames.Remove), Icon = new FontIcon { FontFamily = IconGlyph.FontFamily, Glyph = IconGlyph.Delete, Foreground = this.Get<IResourceToolkit>().GetThemeBrush("SystemFillColorCriticalBrush") }, Tag = nameof(ViewModel.RemoveFavoriteCommand) };
    }

    private static MenuFlyoutItem CreateOpenInBroswerItem()
    {
        return new MenuFlyoutItem()
        {
            Text = ResourceToolkit.GetLocalizedString(StringNames.OpenInBrowser),
            Icon = new FontIcon { FontFamily = IconGlyph.FontFamily, Glyph = IconGlyph.Globe },
            Tag = nameof(ViewModel.OpenInBroswerCommand),
        };
    }

    private static MenuFlyoutItem CreateCopyUriItem()
    {
        return new MenuFlyoutItem()
        {
            Text = ResourceToolkit.GetLocalizedString(StringNames.CopyVideoUrl),
            Icon = new FontIcon { FontFamily = IconGlyph.FontFamily, Glyph = IconGlyph.Copy },
            Tag = nameof(ViewModel.CopyUriCommand),
        };
    }

    private void OnMoreClick(object sender, RoutedEventArgs args)
    {
        if (CardMenu is { } menu)
        {
            menu.ShowAt((FrameworkElement)sender);
            return;
        }

        if (ViewModel is null) return;
        CreateContextFlyout();
        RelocateCommands();
        ContextFlyout.ShowAt((FrameworkElement)sender);
    }

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (ViewModel is null)
        {
            if (ShowMore && CardMenu is { } menu)
            {
                args.TryGetPosition(this, out var position);
                menu.ShowAt(this, new FlyoutShowOptions { Position = position });
                args.Handled = true;
            }

            return;
        }

        if (ContextFlyout is null)
        {
            CreateContextFlyout();
            args.TryGetPosition(this, out var point);
            ContextFlyout.ShowAt(this, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        }

        RelocateCommands();
        args.Handled = true;
    }

    private void CreateContextFlyout()
    {
        var menuFlyout = new MenuFlyout() { ShouldConstrainToRootBounds = false };
        menuFlyout.Items.Add(CreatePrivatePlayItem());
        if (ShowUserSpaceEntry && ViewModel.Style != VideoCardStyle.Moment && ViewModel.CanOpenUserSpace)
        {
            menuFlyout.Items.Add(CreateUserSpaceItem());
        }

        if (ViewModel.Style != VideoCardStyle.ViewLater)
        {
            menuFlyout.Items.Add(CreateAddViewLaterItem());
        }

        menuFlyout.Items.Add(CreateOpenInBroswerItem());
        menuFlyout.Items.Add(CreateCopyUriItem());
        if (ViewModel.Style == VideoCardStyle.ViewLater)
        {
            menuFlyout.Items.Add(CreateRemoveViewLaterItem());
        }
        else if (ViewModel.Style == VideoCardStyle.History)
        {
            menuFlyout.Items.Add(CreateRemoveHistoryItem());
        }
        else if (ViewModel.Style == VideoCardStyle.Favorite)
        {
            menuFlyout.Items.Add(CreateRemoveFavoriteItem());
        }

        var options = ViewModel.RecommendationFeedbackOptions;
        if (options.Count > 0)
        {
            menuFlyout.Items.Add(new MenuFlyoutSeparator());
            foreach (var reason in options)
            {
                var item = new MenuFlyoutItem
                {
                    Text = ResourceToolkit.GetLocalizedString(reason.Operation == RecommendationFeedbackOperation.AvoidPublisher
                        ? StringNames.AvoidPublisherRecommendation : StringNames.NotInterestedRecommendation),
                    Icon = new FontIcon { FontFamily = IconGlyph.FontFamily, Glyph = IconGlyph.EyeOff },
                    Tag = nameof(ViewModel.SubmitRecommendationFeedbackCommand),
                    CommandParameter = reason,
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, $"RecommendationFeedback{reason.Operation}");
                menuFlyout.Items.Add(item);
            }
        }

        ContextFlyout = menuFlyout;
    }

    private void RelocateCommands()
    {
        if (ContextFlyout is not MenuFlyout flyout)
        {
            return;
        }

        foreach (var item in flyout.Items.OfType<MenuFlyoutItem>())
        {
            switch (item.Tag.ToString())
            {
                case nameof(ViewModel.SubmitRecommendationFeedbackCommand):
                    item.Command = ViewModel.SubmitRecommendationFeedbackCommand;
                    break;
                case nameof(ViewModel.PlayInPrivateCommand):
                    item.Command = ViewModel.PlayInPrivateCommand;
                    break;
                case nameof(ViewModel.ShowUserSpaceCommand):
                    item.Command = ViewModel.ShowUserSpaceCommand;
                    break;
                case nameof(ViewModel.AddToViewLaterCommand):
                    item.Command = ViewModel.AddToViewLaterCommand;
                    break;
                case nameof(ViewModel.RemoveViewLaterCommand):
                    item.Command = ViewModel.RemoveViewLaterCommand;
                    break;
                case nameof(ViewModel.RemoveHistoryCommand):
                    item.Command = ViewModel.RemoveHistoryCommand;
                    break;
                case nameof(ViewModel.RemoveFavoriteCommand):
                    item.Command = ViewModel.RemoveFavoriteCommand;
                    break;
                case nameof(ViewModel.OpenInBroswerCommand):
                    item.Command = ViewModel.OpenInBroswerCommand;
                    break;
                case nameof(ViewModel.CopyUriCommand):
                    item.Command = ViewModel.CopyUriCommand;
                    break;
                default:
                    break;
            }
        }
    }
}
