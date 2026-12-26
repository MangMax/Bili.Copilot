// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Accounts;
using BiliCopilot.UI.Forms;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Services;
using BiliCopilot.UI.Services.AI;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Microsoft.UI.Windowing;
using Richasy.BiliKernel.Bili.Media;
using Richasy.WinUIKernel.Share.Toolkits;
using System.ComponentModel;
using Richasy.MpvKernel.Player;
using System.Runtime.CompilerServices;
using WinUIEx;

namespace BiliCopilot.UI.Controls.Core;

internal enum ListeningMode { Album, Lyrics, Stage }

/// <summary>Presentation state shared by views of the same player, never by two accounts or windows playing different videos.</summary>
internal sealed class ListeningSession
{
    private static readonly ConditionalWeakTable<PlayerViewModel, ListeningSession> Sessions = new();
    private readonly PlayerViewModel _player;
    private readonly ListeningSongConsent? _consent;
    private ListeningTrack? _track;
    private CancellationTokenSource? _loading;
    private Task _captionRead = Task.CompletedTask;
    private double _offset;
    private ListeningMode _mode;
    private string? _key;

    public ListeningTrack? Subtitles { get; private set; }

    public string? SubtitleVersion { get; private set; }

    private static ListeningPreferences Pref => ListeningPreferences.Current;

    public ListeningTrack? LyricsTrack => Track ?? (Pref.CaptionFallback ? Subtitles : null);
    private static ListeningMode InitialMode => Pref.StartView == 3
        ? SettingsToolkit.ReadLocalSetting(SettingNames.ListeningLastView, ListeningMode.Album)
        : (ListeningMode)Pref.StartView;

    private ListeningSession(PlayerViewModel player)
    {
        _player = player;
        _consent = AccountSession.Find(player)?.ListeningSongConsent;
        _mode = InitialMode;
        _key = MediaKey();
        RefreshRule();
        player.PropertyChanged += OnPlayerChanged;
        AttachPlayback();
        LoadCaptions();
        _ = RestoreMatchAsync();
    }

    public event EventHandler? Changed;

    public int Revision { get; private set; }

    public ListeningTrack? Track
    {
        get => _track;
        private set
        {
            if (ReferenceEquals(_track, value))
            {
                return;
            }

            _track = value;
            _offset = 0;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public ListeningMode Mode
    {
        get => _mode;
        set
        {
            if (_mode != value)
            {
                _mode = value;
                SettingsToolkit.WriteLocalSetting(SettingNames.ListeningLastView, value);
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public double Offset
    {
        get => _offset;
        set
        {
            var seconds = double.IsFinite(value) ? Math.Clamp(value, -30, 30) : 0;
            if (_offset != seconds)
            {
                _offset = seconds;
                SaveSegment();
                if (_track is not null)
                {
                    _ = RememberAsync();
                }

                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public static ListeningSession For(PlayerViewModel player)
        => Sessions.GetValue(player, static p => new ListeningSession(p));

    public static async Task ShowPlayerAsync(PlayerViewModel player)
    {
        if (player.Window is not { IsClosed: false } window)
        {
            return;
        }

        if (window.GetWindow().Presenter.Kind == AppWindowPresenterKind.CompactOverlay)
        {
            await player.BackToDefaultModeCommand.ExecuteAsync(null);
        }

        if (!window.IsClosed)
        {
            ShowWindow(player, window);
        }
    }

    public static async Task ShowFloatingAsync(PlayerViewModel player)
    {
        if (player is not { IsAudioOnly: true, Window: { IsClosed: false } window })
        {
            return;
        }

        player.IsListeningQueueOpen = false;
        ShowWindow(player, window);
        if (window.GetWindow().Presenter.Kind != AppWindowPresenterKind.CompactOverlay)
        {
            await player.ToggleCompactOverlayCommand.ExecuteAsync(null);
        }
    }

    private static void ShowWindow(PlayerViewModel player, PlayerWindow window)
    {
        window.Show(restorePosition: false);
        if (!window.GetWindow().IsVisible)
        {
            return;
        }

        For(player).FollowPosition();
        player.IsListeningCollapsed = false;
        if (SettingsToolkit.ReadLocalSetting(SettingNames.HideMainWindowOnPlay, true))
        {
            player.Get<AppViewModel>().Windows.OfType<MainWindow>().FirstOrDefault()?.Hide();
        }
    }

    public static async Task CollapseAsync(PlayerViewModel player)
    {
        if (player is not { IsAudioOnly: true, Window: { IsClosed: false } window })
        {
            return;
        }

        if (window.GetWindow().Presenter is not OverlappedPresenter)
        {
            await player.BackToDefaultModeCommand.ExecuteAsync(null);
        }

        if (!window.IsClosed && player.IsAudioOnly && window.GetWindow().Presenter is OverlappedPresenter presenter)
        {
            var app = player.Get<AppViewModel>();
            if (!app.OwnsListeningSession(player))
            {
                return;
            }

            player.IsListeningQueueOpen = false;
            if (!app.IsClosed && app.Windows.OfType<MainWindow>().FirstOrDefault() is { } main)
            {
                main.Show();
                main.Activate();
                // An integrated player from a previous session has no mini bar in this account.
                if (!ReferenceEquals(app.FindListeningPlayer(GlobalDependencies.Accounts.Current), player))
                {
                    presenter.Minimize();
                    return;
                }

                player.IsListeningCollapsed = true;
                window.GetWindow().Hide();
            }
        }
    }

    public ListeningOrigin Origin { get; private set; }

    public StringNames? MatchStatus { get; private set; }

    public IReadOnlyList<ListeningTrack> Candidates { get; private set; } = [];

    public bool Matching => _recognition is not null;

    public bool AutoIdentify => _consent?.Enabled == true;

    public string? RuleScope { get; private set; }

    public string? RuleTitle { get; private set; }

    public string? SongQuery { get; private set; }

    public string Pattern { get; private set; } = string.Empty;

    public IEnumerable<string> CollectionTitles { get; private set; } = [];

    public void SaveRule(string pattern)
    {
        if (RuleScope is not null)
        {
            StopRecognition();
            _player.Get<ISettingsToolkit>().WriteLocalSetting(RuleScope, pattern);
            RefreshRule();
            if (SongQuery is not null)
            {
                _ = RestoreMatchAsync(forceRule: true);
            }
            else if (pattern.Length > 0)
            {
                MatchStatus = StringNames.ListeningRuleNone;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RefreshRule()
    {
        RuleScope = RuleTitle = SongQuery = null;
        CollectionTitles = [];
        Pattern = string.Empty;
        if (_player.Connector is not VideoConnectorViewModel video || video.AvId is not { Length: > 0 } id)
        {
            return;
        }

        if (video._view?.Parts is { Count: > 1 } parts && video._part is { } part)
        {
            RuleScope = $"ListeningParts_{id}";
            RuleTitle = part.Identifier.Title;
            CollectionTitles = parts.Select(p => p.Identifier.Title ?? string.Empty);
        }
        else if (video._view?.Seasons?.FirstOrDefault(s => s.Videos.Any(v => v.Identifier.Id == id)) is { Id.Length: > 0 } season)
        {
            RuleScope = $"ListeningSeason_{season.Id}";
            RuleTitle = season.Videos.First(v => v.Identifier.Id == id).Identifier.Title;
            CollectionTitles = season.Videos.Select(v => v.Identifier.Title ?? string.Empty);
        }

        if (RuleScope is not null)
        {
            Pattern = _player.Get<ISettingsToolkit>().ReadLocalSetting(RuleScope, string.Empty);
            SongQuery = ListeningSongRule.TryExtract(Pattern, RuleTitle ?? string.Empty);
        }
    }

    private string? MediaKey() => _player.Connector switch
    {
        VideoConnectorViewModel { CurrentPartId: { Length: > 0 } part } video => $"video:{video.AvId}:{part}",
        PgcConnectorViewModel { EpisodeId: { Length: > 0 } episode } => $"episode:{episode}",
        _ => _player.PlaylistItems.FirstOrDefault(item => item.IsCurrent)?.Key ?? _player.Title,
    };

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerViewModel.Player))
        {
            AttachPlayback();
        }

        if (e.PropertyName is nameof(PlayerViewModel.ListeningSubtitleKey) or nameof(PlayerViewModel.IsAudioOnly))
        {
            LoadCaptions();
        }

        if (e.PropertyName == nameof(PlayerViewModel.IsAudioOnly) && _player.IsAudioOnly)
        {
            _mode = InitialMode;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        if (e.PropertyName == nameof(PlayerViewModel.IsAudioOnly) && !_player.IsAudioOnly)
        {
            StopRecognition();
            _attempted = false;
        }

        if (e.PropertyName is nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.ListeningPartTitle)
            or nameof(PlayerViewModel.Connector) or nameof(PlayerViewModel.PlaylistItems)
            or nameof(PlayerViewModel.IsPlaybackLoading))
        {
            RefreshMedia();
        }

        if (e.PropertyName is nameof(PlayerViewModel.IsAudioOnly) or nameof(PlayerViewModel.IsConnecting) or nameof(PlayerViewModel.ListeningSubtitleKey))
        {
            _ = RestoreMatchAsync();
        }
    }

    public void RefreshMedia()
    {
        var key = MediaKey();
        if (_key != key)
        {
            StopRecognition();
            _attempted = false;
            _key = key;
            RefreshRule();
            Revision++;
            Program = null;
            SongIndex = -1;
            _track = null;
            Subtitles = null;
            SubtitleVersion = null;
            LoadCaptions();
            _offset = 0;
            Changed?.Invoke(this, EventArgs.Empty);
            _ = RestoreMatchAsync();
        }
    }

    private static readonly Lazy<ListeningMatchStore> Store = new(() => new(Path.Combine(
        Microsoft.Windows.Storage.ApplicationData.GetDefault().LocalFolder.Path, "ListeningMatches")));
    private CancellationTokenSource? _recognition;
    private bool _attempted;

    private MpvPlayer? _playback;
    public ListeningProgram? Program { get; private set; }
    public int SongIndex { get; private set; } = -1;
    public ListeningSegment? Segment => SongIndex >= 0 ? Program?.Songs[SongIndex] : null;
    public double LyricStart => Track is null ? 0 : Segment?.Start ?? 0;
    public string? ProgressText { get; private set; }

    public static string MatchCountLabel(ListeningProgram program)
        => string.Format(ResourceToolkit.GetLocalizedString(StringNames.ListeningMatchedCount),
            program.Songs.Count(s => s.Track is not null), program.Songs.Length);

    private void AttachPlayback()
    {
        _playback?.PropertyChanged -= OnPlaybackChanged;
        _playback = _player.Player;
        _playback?.PropertyChanged += OnPlaybackChanged;
        FollowPosition();
    }

    private void OnPlaybackChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MpvPlayer.Position) && Program is not null)
        {
            FollowPosition();
        }
    }

    private void FollowPosition(bool force = false)
    {
        if (Program is null || _playback is null)
        {
            return;
        }

        var index = Program.IndexAt(_playback.Position);
        if (!force && index == SongIndex)
        {
            return;
        }

        SongIndex = index;
        var song = Segment;
        Origin = song?.Origin ?? ListeningOrigin.AI;
        _track = song?.Track;
        _offset = song?.Offset ?? 0;
        SongQuery = song?.Query;
        Revision++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void SaveSegment()
    {
        if (Program is { } album && Segment is { } song)
        {
            var copy = album.Songs.ToArray();
            copy[SongIndex] = song with { Track = Track, Offset = Offset, Origin = Origin };
            Program = album with { Songs = copy };
        }
    }

    private ListeningRecognition Recognition(double duration)
    {
        static string Clip(string? text, int limit = 200) => text is null ? string.Empty : text[..Math.Min(text.Length, limit)];
        var description = Pref.UseDescription ? Clip((_player.Connector as VideoConnectorViewModel)?.Description, 5000) : string.Empty;
        var chapters = Pref.UseChapters ? _player.Chapters.Where(c => c.Position >= 0 && c.Position < duration)
            .OrderBy(c => c.Position).DistinctBy(c => c.Position)
            .Select(c => new ListeningCue(c.Title ?? string.Empty, c.Position)).ToArray() : [];
        if (chapters.Length < 2)
        {
            chapters = ListeningRecognition.ReadTimestamps(description, duration);
        }

        var metadata = string.Join("\n", Clip(_player.Title), Clip(RuleTitle ?? _player.ListeningPartTitle),
            Clip(_player.ListeningAuthor), description);
        return new(metadata, duration, chapters, Pref.UseCaptions ? Subtitles?.Lines ?? [] : []);
    }

    private void StopRecognition()
    {
        var previous = _recognition;
        _recognition = null;
        previous?.Cancel();
        ProgressText = null;
        Candidates = [];
        MatchStatus = null;
    }

    public void CancelMatch()
    {
        StopRecognition();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Identify()
    {
        StopRecognition();
        _ = RestoreMatchAsync(forceAI: true);
    }

    public void SetMatch(ListeningTrack? track, ListeningOrigin origin)
    {
        StopRecognition();
        _attempted = true;
        if (Program is not null && Segment is null)
        {
            return;
        }

        Origin = origin;
        Track = track;
        SaveSegment();
        Changed?.Invoke(this, EventArgs.Empty);
        _ = RememberAsync();
    }

    private async Task RememberAsync()
    {
        if (StableKey() is not { } key)
        {
            return;
        }

        try
        {
            var item = Program is null
                ? new ListeningMatch(Track, Offset) { Origin = Origin, AppliedRule = Pattern }
                : new ListeningMatch(null, 0) { Origin = ListeningOrigin.AI, Program = Program, AppliedRule = Pattern };
            await Store.Value.SaveAsync(key, item);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Listening match save failed: {ex.GetType().Name}");
        }
    }

    private string? StableKey() => _player.Connector switch
    {
        VideoConnectorViewModel { AvId.Length: > 0, CurrentPartId.Length: > 0 } => _key,
        PgcConnectorViewModel { EpisodeId.Length: > 0 } => _key,
        _ => null,
    };

    private async Task RestoreMatchAsync(bool forceRule = false, bool forceAI = false)
    {
        var explicitRequest = forceRule || forceAI;
        if ((_attempted && !explicitRequest) || !_player.IsAudioOnly || _player.IsConnecting || StableKey() is not { } key || key != MediaKey())
        {
            return;
        }

        _attempted = true;
        var originalQuery = SongQuery;
        RefreshRule();
        var query = forceAI ? null : SongQuery;
        if (forceAI)
        {
            SongQuery = originalQuery;
        }

        using var request = new CancellationTokenSource(TimeSpan.FromMinutes(Pref.Timeout));
        _recognition = request;
        var token = request.Token;
        bool Active() => _recognition == request && !token.IsCancellationRequested && _player.IsAudioOnly
            && _player.Window is { IsClosed: false } && key == MediaKey();
        bool CanIdentify() => forceAI || AutoIdentify;
        try
        {
            if (!explicitRequest)
            {
                var saved = await Store.Value.ReadAsync(key, token);
                if (!Active())
                {
                    return;
                }

                if (saved?.CanReuse(Pattern, query) == true)
                {
                    Program = saved.Program;
                    if (Program is not null)
                    {
                        FollowPosition(force: true);
                        return;
                    }

                    SongIndex = -1;
                    Origin = saved.Origin;
                    _track = saved.Track;
                    _offset = Math.Clamp(saved.Offset, -30, 30);
                    return;
                }

                if (query is null && !CanIdentify())
                {
                    MatchStatus = Pattern.Length > 0 ? StringNames.ListeningRuleNone : null;
                    return;
                }
            }

            MatchStatus = query is null ? StringNames.ListeningIdentifying : StringNames.ListeningFinding;
            Changed?.Invoke(this, EventArgs.Empty);
            if (query is null && !explicitRequest)
            {
                // Avoid billing automatic recognition for tracks skipped in quick succession.
                await Task.Delay(TimeSpan.FromSeconds(Pref.IdentifyDelay), token);
                if (!Active())
                {
                    return;
                }

                if (!AutoIdentify)
                {
                    MatchStatus = null;
                    return;
                }
            }

            if (query is null)
            {
                var route = await _player.Get<VideoTaskService>().GetRouteAsync(token);
                if (!Active())
                {
                    return;
                }

                if (route is null)
                {
                    MatchStatus = StringNames.ListeningAIConfig;
                    return;
                }

                var client = _player.Get<WorkspaceChatClient>();
                var config = await client.ReadAsync(route, token);
                if (!Active())
                {
                    return;
                }

                if (Pref.UseCaptions)
                {
                    await _captionRead.WaitAsync(token);
                }

                if (!Active())
                {
                    return;
                }

                if (!CanIdentify())
                {
                    MatchStatus = null;
                    return;
                }

                var length = _player.Player?.Duration ?? 0;
                var recognition = Recognition(length > 0 ? length : _player.ListeningPartDuration);
                IProgress<(int Done, int Total, StringNames State)> progress = new Progress<(int Done, int Total, StringNames State)>(p =>
                {
                    if (Active())
                    {
                        MatchStatus = p.State;
                        ProgressText = $"{p.Done} / {p.Total}";
                        Changed?.Invoke(this, EventArgs.Empty);
                    }
                });
                var result = await recognition.MatchAsync((prompt, ct) => client.CompleteAsync(config, prompt, null, CanIdentify, ct),
                    ListeningLyricsSource.SearchAsync, (done, total) => progress.Report((done, total, StringNames.ListeningFinding)),
                    token, (batch, total) => progress.Report((batch, total, StringNames.ListeningRanking)));
                if (!Active())
                {
                    return;
                }

                if (result.Songs.Length == 0)
                {
                    MatchStatus = StringNames.ListeningAINone;
                    return;
                }

                MatchStatus = null;
                if (result.Songs.Length > 1 && result.Songs.All(s => s.Track is null) && (Track is not null || Program is not null))
                {
                    MatchStatus = StringNames.ListeningMatchNone;
                    return;
                }

                if (result.Songs.Length > 1)
                {
                    // A retry can fill gaps without discarding the user's corrections to other songs.
                    if (Program is { } previous)
                    {
                        for (var i = 0; i < result.Songs.Length; i++)
                        {
                            var song = result.Songs[i];
                            var old = previous.Songs.FirstOrDefault(s => Math.Abs(s.Start - song.Start) < 0.5
                                && Math.Abs(s.End - song.End) < 0.5);
                            if (old?.Track is not null && (song.Track is null || old.Origin is ListeningOrigin.Manual or ListeningOrigin.File))
                            {
                                result.Songs[i] = old;
                            }
                        }
                    }

                    Program = new(result.Songs, result.Estimated);
                    FollowPosition(force: true);
                    if (result.Songs.Any(s => s.Track is not null))
                    {
                        _ = RememberAsync();
                    }
                    else
                    {
                        MatchStatus = StringNames.ListeningMatchNone;
                    }
                }
                else
                {
                    var song = result.Songs[0];
                    SongQuery = song.Query;
                    if (song.Track is null)
                    {
                        Candidates = result.Candidates;
                        MatchStatus = Candidates.Count > 0 ? StringNames.ListeningMatchResults : StringNames.ListeningMatchNone;
                    }
                    else
                    {
                        Program = null;
                        SongIndex = -1;
                        Origin = ListeningOrigin.AI;
                        _track = song.Track;
                        _offset = song.Offset;
                        _ = RememberAsync();
                    }
                }

                return;
            }

            var tracks = await ListeningLyricsSource.SearchAsync(query, _player.ListeningPartDuration, token);
            if (!Active())
            {
                return;
            }

            var duration = _player.Player?.Duration ?? 0;
            if (ListeningMatchStore.SelectExact(tracks, query, duration > 0 ? duration : _player.ListeningPartDuration) is { } match)
            {
                MatchStatus = null;
                Program = null;
                SongIndex = -1;
                Origin = ListeningOrigin.Rule;
                Track = match;
                _ = RememberAsync();
            }
            else
            {
                Candidates = tracks;
                MatchStatus = tracks.Count > 0 ? StringNames.ListeningMatchResults : StringNames.ListeningMatchNone;
            }
        }
        catch (Exception ex)
        {
            if (_recognition == request)
            {
                if (query is null && !CanIdentify())
                {
                    MatchStatus = null;
                    return;
                }

                MatchStatus = query is null ? StringNames.ListeningAIError : StringNames.ListeningMatchError;
                System.Diagnostics.Debug.WriteLine($"Listening match unavailable: {ex.GetType().Name}");
            }
        }
        finally
        {
            if (_recognition == request)
            {
                _recognition = null;
                ProgressText = null;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void LoadCaptions()
    {
        _loading?.Cancel();
        _loading = null;
        _captionRead = Task.CompletedTask;
        if (!_player.IsAudioOnly || _key is null || _key != _player.ListeningSubtitleKey
            || Subtitles is not null || _player.Subtitles.Count == 0)
        {
            return;
        }

        var items = _player.Subtitles;
        var index = SubtitlePreference.SelectPreferredIndex(items, t => t.Name, t => t.IsAI);
        var meta = (items.FirstOrDefault(t => t.IsSelected) ?? items[index]).Data;
        _loading = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _captionRead = ReadAsync(_loading);

        async Task ReadAsync(CancellationTokenSource request)
        {
            try
            {
                var cues = await _player.Get<ISubtitleService>().GetSubtitleDetailAsync(meta, request.Token);
                if (_loading != request || request.IsCancellationRequested || cues is null || MediaKey() != _key)
                {
                    return;
                }

                var lines = cues.Where(t => !string.IsNullOrWhiteSpace(t.Content) && t.StartPosition >= 0 && t.EndPosition > t.StartPosition)
                    .OrderBy(t => t.StartPosition)
                    .Select(t => new ListeningLine(t.StartPosition, t.EndPosition, t.Content.Trim(), []))
                    .ToArray();
                if (lines.Length > 0)
                {
                    SubtitleVersion = $"{(meta.IsAI ? "AI" : "Bilibili")} #{meta.Id}";
                    Subtitles = new(_player.Title ?? string.Empty, _player.ListeningAuthor ?? string.Empty, meta.LanguageName, lines[^1].End, lines);
                    Changed?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Listening subtitle unavailable: {ex.GetType().Name}");
            }
            finally
            {
                if (_loading == request)
                {
                    _loading = null;
                }

                request.Dispose();
            }
        }
    }
}
