// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Components;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Richasy.BiliKernel.Models.Media;
using Richasy.WinUIKernel.Share.Base;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial class PlayerViewModel
{
    private PlayerPlaylistItem[] _playlistSource = [];
    private readonly PlaybackOrder _playbackOrder = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlaylist), nameof(VisiblePlaylistItems), nameof(CurrentPlaylistCover))]
    public partial IReadOnlyList<PlayerPlaylistItem> PlaylistItems { get; private set; } = [];

    public bool HasPlaylist => PlaylistItems.Count > 0;

    [ObservableProperty]
    public partial bool CanSelectListeningMode { get; private set; }

    // A multi-video playlist owns its mode. Looping each video's parts would trap
    // playback in the first multi-part entry and make the rest unreachable.
    internal bool UseListeningPartOrder => IsAudioOnly && PlaylistItems.Count <= 1 && PlaylistModeIndex != PlaybackOrder.Sequential;

    public Uri? CurrentPlaylistCover => PlaylistItems.FirstOrDefault(item => item.IsCurrent)?.Cover;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisiblePlaylistItems))]
    public partial bool ShowPlaylistAudio { get; set; }

    public IReadOnlyList<PlayerPlaylistItem> VisiblePlaylistItems => PlaylistItems.Where(item => item.IsAudio == ShowPlaylistAudio).ToArray();

    [ObservableProperty]
    public partial int PlaylistModeIndex { get; set; }

    [ObservableProperty]
    public partial int PlaylistSortIndex { get; set; }

    partial void OnPlaylistModeIndexChanged(int value)
    {
        _playbackOrder.Reset();
        if (CanSelectListeningMode)
            UpdatePlaylistNavigation();
    }

    partial void OnPlaylistSortIndexChanged(int value)
    {
        if (HasPlaylist)
        {
            ApplyPlaylistSort();
            UpdatePlaylistNavigation();
        }
    }

    private void LoadPlaylist(MediaSnapshot snapshot)
    {
        IEnumerable<MediaSnapshot>? source = Connector switch
        {
            PgcConnectorViewModel pgc => pgc.Sections?.OfType<PgcPlayerEpisodeSectionDetailViewModel>()
                .FirstOrDefault()?.SelectedGroup?.Episodes.Select(item => new MediaSnapshot(snapshot.Season, item.Data)),
            VideoConnectorViewModel video => snapshot.Playlist ?? video._view?.Seasons?
                .FirstOrDefault(season => season.Videos.Any(item => item.Identifier.Id == snapshot.Video?.Identifier.Id))?
                .Videos.Select(item => new MediaSnapshot(item, snapshot.IsPrivate)),
            _ when snapshot.Type == BiliMediaType.Downloaded => snapshot.Playlist,
            _ => null,
        };
        var next = source?.Select(item => new PlayerPlaylistItem(GetPlaylistKey(item), GetPlaylistTitle(item), item,
            IsCurrentPlaylistItem(snapshot, item))).DistinctBy(item => item.Key, StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        _playlistSource = next;
        ShowPlaylistAudio = next.Any(item => item.IsCurrent && item.IsAudio);
        ApplyPlaylistSort();
        CanSelectListeningMode = HasPlaylist || Connector is VideoConnectorViewModel { HasMultipleParts: true };
        if (CanSelectListeningMode)
            UpdatePlaylistNavigation();
        else
        {
            _playbackOrder.Reset();
            if (snapshot.Type == BiliMediaType.Downloaded)
                OnConnectorPlaylistInitialized(null, new(false, false, null, null));
        }
    }

    private static string GetPlaylistKey(MediaSnapshot snapshot)
        => snapshot.LocalPath ?? snapshot.Episode?.Identifier.Id ?? snapshot.Video?.Identifier.Id ?? string.Empty;

    private static string GetPlaylistTitle(MediaSnapshot snapshot)
        => snapshot.LocalTitle ?? snapshot.Episode?.Identifier.Title ?? snapshot.Video?.Identifier.Title ?? string.Empty;

    private static bool IsCurrentPlaylistItem(MediaSnapshot current, MediaSnapshot item)
        => string.Equals(GetPlaylistKey(current), GetPlaylistKey(item), StringComparison.OrdinalIgnoreCase)
            || (current.LocalPath is { } path && item.LocalVersions?.Any(version =>
                string.Equals(version.Path, path, StringComparison.OrdinalIgnoreCase)) == true);

    private void ApplyPlaylistSort()
        => PlaylistItems = OrderPlaylistItems(_playlistSource, PlaylistSortIndex, item => item.Title);

    internal static IReadOnlyList<T> OrderPlaylistItems<T>(IReadOnlyList<T>? items, int sortIndex, Func<T, string> title)
        => (items, sortIndex) switch
        {
            (null, _) => [],
            (_, 1) => items.Reverse().ToArray(),
            (_, 2) => items.OrderBy(title, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            _ => items,
        };

    internal PlayerPlaylistItem? GetAdjacentPlaylistItem(int offset)
    {
        var current = PlaylistItems.FirstOrDefault(item => item.IsCurrent);
        if (current is null)
            return null;

        var items = PlaylistItems.Where(item => item.IsAudio == current.IsAudio).ToArray();
        return _playbackOrder.Adjacent(items, static item => item.Key, current.Key, offset, PlaylistModeIndex);
    }

    internal VideoPart? GetAdjacentListeningPart(IReadOnlyList<VideoPart> parts, string? current, int offset)
        => _playbackOrder.Adjacent(parts, static part => part.Identifier.Id, current, offset, PlaylistModeIndex);

    private void UpdatePlaylistNavigation()
    {
        if (Connector is VideoConnectorViewModel video)
        {
            OnConnectorPlaylistInitialized(video, video.GetPlaylistNavigation(useManagedPlaylist: HasPlaylist));
            return;
        }

        var previous = GetAdjacentPlaylistItem(-1);
        var next = GetAdjacentPlaylistItem(1);
        OnConnectorPlaylistInitialized(null, new(previous is not null, next is not null, previous?.Title, next?.Title));
    }

    [RelayCommand]
    private Task PlayPlaylistItemAsync(PlayerPlaylistItem? item)
        => PlayPlaylistItemAsync(item, keepMinimized: false);

    private Task PlayPlaylistItemAsync(PlayerPlaylistItem? item, bool keepMinimized)
    {
        if (item is null || IsConnecting)
            return Task.CompletedTask;

        if (item.Snapshot.LocalPath is { } path && !File.Exists(path))
        {
            Window?.ShowTip(ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing), InfoType.Warning);
            return Task.CompletedTask;
        }

        if (_snapshot.Type == BiliMediaType.Downloaded || _snapshot.Playlist is not null)
            item.Snapshot.Playlist = _snapshot.Playlist;

        return InitializePlaybackAsync(item.Snapshot, keepMinimized);
    }
}

public sealed record PlayerPlaylistItem(string Key, string Title, MediaSnapshot Snapshot, bool IsCurrent)
{
    public string? FileName => Path.GetFileName(Snapshot.LocalPath);

    public bool IsAudio => Snapshot.LocalPath is { } path && !Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase);

    public Uri? Cover => Snapshot.LocalCover ?? Snapshot.Episode?.Identifier.Cover?.Uri ?? Snapshot.Video?.Identifier.Cover?.Uri;

    public string PlaceholderGlyph => IsAudio ? Icons.IconGlyph.MusicNote2 : Icons.IconGlyph.FilmstripPlay;

    public override string ToString() => Title;
}
