// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Controls.Components;

/// <summary>
/// Shared card author header. Cards either fill the named label, info and
/// action slots, or pass a whole row through <see cref="Meta"/> when the card
/// needs its own arrangement.
/// </summary>
public sealed partial class CardMetaPanel : UserControl
{
    public static readonly DependencyProperty AvatarProperty = DependencyProperty.Register(
        nameof(Avatar), typeof(object), typeof(CardMetaPanel), new PropertyMetadata(null));

    public static readonly DependencyProperty AuthorProperty = DependencyProperty.Register(
        nameof(Author), typeof(object), typeof(CardMetaPanel), new PropertyMetadata(null));

    public static readonly DependencyProperty BadgesProperty = DependencyProperty.Register(
        nameof(Badges), typeof(object), typeof(CardMetaPanel), new PropertyMetadata(null));

    public static readonly DependencyProperty InfoProperty = DependencyProperty.Register(
        nameof(Info), typeof(object), typeof(CardMetaPanel), new PropertyMetadata(null));

    public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(
        nameof(Actions), typeof(object), typeof(CardMetaPanel), new PropertyMetadata(null));

    public static readonly DependencyProperty MetaProperty = DependencyProperty.Register(
        nameof(Meta), typeof(object), typeof(CardMetaPanel), new PropertyMetadata(null, OnMetaChanged));

    public static readonly DependencyProperty ShowAuthorProperty = DependencyProperty.Register(
        nameof(ShowAuthor), typeof(bool), typeof(CardMetaPanel), new PropertyMetadata(true, OnShowAuthorChanged));

    public static readonly DependencyProperty InlineMetaProperty = DependencyProperty.Register(
        nameof(InlineMeta), typeof(bool), typeof(CardMetaPanel), new PropertyMetadata(false, OnShowAuthorChanged));

    /// <summary>
    /// Initializes a new instance of the <see cref="CardMetaPanel"/> class.
    /// </summary>
    public CardMetaPanel()
    {
        InitializeComponent();
        UpdateMetaMode();
        UpdateAuthorVisibility();
    }

    /// <summary>
    /// Gets or sets the avatar slot.
    /// </summary>
    public object? Avatar
    {
        get => GetValue(AvatarProperty);
        set => SetValue(AvatarProperty, value);
    }

    /// <summary>
    /// Gets or sets the author slot.
    /// </summary>
    public object? Author
    {
        get => GetValue(AuthorProperty);
        set => SetValue(AuthorProperty, value);
    }

    /// <summary>
    /// Gets or sets the label slot used by the default row.
    /// </summary>
    public object? Badges
    {
        get => GetValue(BadgesProperty);
        set => SetValue(BadgesProperty, value);
    }

    /// <summary>
    /// Gets or sets the trailing info slot used by the default row.
    /// </summary>
    public object? Info
    {
        get => GetValue(InfoProperty);
        set => SetValue(InfoProperty, value);
    }

    /// <summary>
    /// Gets or sets the trailing action slot used by the default row.
    /// </summary>
    public object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    /// <summary>
    /// Gets or sets a free metadata row that replaces the default layout of
    /// <see cref="Badges"/>, <see cref="Info"/> and <see cref="Actions"/>.
    /// Use it when the card needs its own row arrangement.
    /// </summary>
    public object? Meta
    {
        get => GetValue(MetaProperty);
        set => SetValue(MetaProperty, value);
    }

    /// <summary>
    /// Gets or sets whether the avatar and author slots are shown. User-space
    /// lists belong to a single author, so the header row is redundant there.
    /// </summary>
    public bool ShowAuthor
    {
        get => (bool)GetValue(ShowAuthorProperty);
        set => SetValue(ShowAuthorProperty, value);
    }

    public bool InlineMeta
    {
        get => (bool)GetValue(InlineMetaProperty);
        set => SetValue(InlineMetaProperty, value);
    }

    private static void OnMetaChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((CardMetaPanel)d).UpdateMetaMode();

    private static void OnShowAuthorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((CardMetaPanel)d).UpdateAuthorVisibility();

    private void UpdateAuthorVisibility()
    {
        var inline = InlineMeta && ShowAuthor;
        var visibility = ShowAuthor ? Visibility.Visible : Visibility.Collapsed;
        AvatarPresenter.Visibility = visibility;
        AuthorPresenter.Visibility = visibility;
        AuthorRow.Height = new GridLength(ShowAuthor ? inline ? 22 : 20 : 0);
        MetaRow.Height = new GridLength(inline ? 0 : 22);
        MetaRoot.RowSpacing = ShowAuthor && !inline ? 4 : 0;
        Grid.SetRow(MetaRegion, inline ? 0 : 1);
        Grid.SetColumn(MetaRegion, inline ? 2 : 1);
        Grid.SetColumnSpan(MetaRegion, inline ? 1 : 2);
    }

    private void UpdateMetaMode()
    {
        var hasMeta = Meta is not null;
        MetaPresenter.Visibility = hasMeta ? Visibility.Visible : Visibility.Collapsed;
        DefaultMetaRow.Visibility = hasMeta ? Visibility.Collapsed : Visibility.Visible;
    }
}
