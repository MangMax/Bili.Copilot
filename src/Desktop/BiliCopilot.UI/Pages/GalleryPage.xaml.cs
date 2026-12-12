// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.View;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Richasy.BiliKernel.Models.Appearance;
using Richasy.WinUIKernel.Share.Base;
using System.ComponentModel;

namespace BiliCopilot.UI.Pages;

/// <summary>
/// 图片库页面.
/// </summary>
public sealed partial class GalleryPage : GalleryPageBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GalleryPage"/> class.
    /// </summary>
    public GalleryPage()
    {
        InitializeComponent();
    }

    public static Uri? GetThumbnail(Uri uri) => CommentPictureMedia.BitmapUri(uri);

    public static Visibility ShowThumbnails(bool isGroup, bool isMenuHide)
        => isGroup && !isMenuHide ? Visibility.Visible : Visibility.Collapsed;

    private void OnEscapeInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Frame.Tag is Window window)
        {
            args.Handled = true;
            window.Close();
        }
    }

    /// <inheritdoc/>
    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is (BiliImage image, List<BiliImage> list))
        {
            ViewModel = new GalleryPageViewModel(image, list);
        }
    }

    /// <inheritdoc/>
    protected override void OnPageLoaded()
    {
        if (Frame.Tag is Window window)
        {
            window.Closed += OnWindowClosed;
        }

        ViewModel.PropertyChanged += OnGalleryChanged;
        ImageScrollView.SizeChanged += OnPreviewSizeChanged;
        ResizePreview(ImageScrollView.ActualWidth, ImageScrollView.ActualHeight);
        UpdatePreview();
        FactoryBlock.Text = ImageScrollView.ZoomFactor.ToString("p00");
        if (!ViewModel.IsGroup)
        {
            return;
        }

        var format = ResourceToolkit.GetLocalizedString(StringNames.GalleryThumbnailName);
        ImageView.ItemsSource = ViewModel.Images.Select((image, index) =>
            new GalleryThumbnail(index, image, string.Format(format, index + 1, ViewModel.Images.Count))).ToList();
        ImageView.ScrollView.VerticalScrollMode = ScrollingScrollMode.Disabled;
        ImageView.ScrollView.HorizontalScrollMode = ScrollingScrollMode.Auto;
        ImageView.ScrollView.HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Auto;
        var index = ViewModel.Images.ToList().IndexOf(ViewModel.SelectedImage);
        ImageView.SizeChanged += OnThumbnailStripSizeChanged;
        ImageView.Select(index);
        QueueRevealSelection();
    }

    protected override void OnPageUnloaded()
    {
        if (Frame?.Tag is Window window)
        {
            window.Closed -= OnWindowClosed;
        }

        ViewModel.PropertyChanged -= OnGalleryChanged;
        ImageScrollView.SizeChanged -= OnPreviewSizeChanged;
        MediaPreview.SetPicture(null);
        ImageView.SizeChanged -= OnThumbnailStripSizeChanged;
        ImageView.ItemsSource = default;
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
        => MediaPreview.SetPicture(null);

    private void OnGalleryChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ViewModel.SelectedImage))
        {
            UpdatePreview();
            if (ViewModel.IsGroup)
            {
                if ((ImageView.SelectedItem as GalleryThumbnail)?.Image != ViewModel.SelectedImage)
                {
                    ImageView.Select(ViewModel.Images.ToList().IndexOf(ViewModel.SelectedImage));
                }

                QueueRevealSelection();
            }
        }
    }

    private void OnThumbnailStripSizeChanged(object sender, SizeChangedEventArgs args)
        => QueueRevealSelection();

    private void QueueRevealSelection()
    {
        // Wait for the thumbnail viewport to settle before scrolling its items.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ImageView.IsLoaded && ImageView.SelectedItem is GalleryThumbnail thumbnail && ImageView.ActualWidth > 0)
            {
                ImageView.StartBringItemIntoView(thumbnail.Index, new BringIntoViewOptions { AnimationDesired = false });
            }
        });
    }

    private void OnPreviewSizeChanged(object sender, SizeChangedEventArgs args)
        => ResizePreview(args.NewSize.Width, args.NewSize.Height);

    private void ResizePreview(double width, double height)
    {
        // Constrain both axes before ScrollView applies the user's zoom and pan.
        PreviewSurface.Width = width;
        PreviewSurface.Height = height;
    }

    private void UpdatePreview()
    {
        var picture = ViewModel.SelectedImage;
        var isMedia = CommentPictureMedia.Classify(picture.SourceUri) != CommentPictureKind.Still;
        StillPreview.Source = !isMedia && ViewModel.ImageUri is { } uri ? new BitmapImage(uri) : null;
        MediaPreview.Visibility = isMedia ? Visibility.Visible : Visibility.Collapsed;
        MediaPreview.SetPicture(isMedia ? picture : null, gallery: true);
    }

    private void OnScrollViewTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        => ViewModel.IsMenuHide = !ViewModel.IsMenuHide;

    private void CheckButtonStatus()
    {
        ZoomOutButton.IsEnabled = ImageScrollView.ZoomFactor > ImageScrollView.MinZoomFactor;
        ZoomInButton.IsEnabled = ImageScrollView.ZoomFactor < ImageScrollView.MaxZoomFactor;
    }

    private void OnScrollViewChanged(ScrollView sender, object args)
    {
        FactoryBlock.Text = ImageScrollView.ZoomFactor.ToString("p00");
        CheckButtonStatus();
    }

    private void OnZoomInButtonClick(object sender, RoutedEventArgs e)
        => ImageScrollView.ZoomTo(ImageScrollView.ZoomFactor + 0.1f, default);

    private void OnZoomOutButtonClick(object sender, RoutedEventArgs e)
        => ImageScrollView.ZoomTo(ImageScrollView.ZoomFactor - 0.1f, default);

    private void OnSettingToBackgroundClickAsync(object sender, RoutedEventArgs e)
        => ViewModel.SetWallPaperOrLockScreenCommand.Execute(true);

    private void OnSettingToLockScreenClickAsync(object sender, RoutedEventArgs e)
        => ViewModel.SetWallPaperOrLockScreenCommand.Execute(false);

    private void OnImageSelectionChanged(ItemsView sender, ItemsViewSelectionChangedEventArgs args)
    {
        var image = (sender.SelectedItem as GalleryThumbnail)?.Image;
        ViewModel.ChangeImageCommand.Execute(image);
    }
}

public sealed record GalleryThumbnail(int Index, BiliImage Image, string Name);

/// <summary>
/// 图片库页面基类.
/// </summary>
public abstract class GalleryPageBase : LayoutPageBase<GalleryPageViewModel>
{
}
