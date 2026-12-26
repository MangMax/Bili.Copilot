// Copyright (c) Bili Copilot. All rights reserved.

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliCopilot.UI.Toolkits;

public enum ListeningOrigin { Saved, Manual, File, Rule, AI }

internal sealed record ListeningMatch(ListeningTrack? Track, double Offset)
{
    public ListeningProgram? Program { get; init; }

    public ListeningOrigin Origin { get; init; }

    public string? AppliedRule { get; init; }

    public bool CanReuse(string pattern, string? extracted)
        => Origin switch
        {
            ListeningOrigin.Rule => AppliedRule == pattern && extracted is not null,
            ListeningOrigin.AI => extracted is null || AppliedRule == pattern,
            _ => Track is not null || extracted is null || AppliedRule == pattern,
        };
}

[JsonSerializable(typeof(ListeningMatch))]
internal sealed partial class ListeningMatchJson : JsonSerializerContext
{
}

internal sealed class ListeningMatchStore(string folder)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string FileName(string key)
        => Path.Combine(folder, Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key))) + ".json");

    public async Task<ListeningMatch?> ReadAsync(string key, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var file = FileName(key);
            if (!File.Exists(file))
            {
                return null;
            }

            await using var input = File.OpenRead(file);
            var item = await JsonSerializer.DeserializeAsync(input, ListeningMatchJson.Default.ListeningMatch, token).ConfigureAwait(false);
            if (!ValidTrack(item?.Track) || item?.Program is { Valid: false })
            {
                return null;
            }

            return item;
        }
        catch (JsonException)
        {
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    internal static bool ValidTrack(ListeningTrack? track) => track is null ||
        (!string.IsNullOrEmpty(track.Title) && track.Lines is { Count: > 0 }
        && track.Lines.All(l => l?.Text is not null && l.Words?.All(w => w?.Text is not null) == true));

    public async Task SaveAsync(string key, ListeningMatch item)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var file = FileName(key);
            var temp = file + ".tmp";
            Directory.CreateDirectory(folder);
            await using (var output = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(output, item, ListeningMatchJson.Default.ListeningMatch).ConfigureAwait(false);
            }

            File.Move(temp, file, true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public static ListeningTrack? SelectExact(IEnumerable<ListeningTrack> tracks, string query, double duration)
    {
        static string Normalize(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        var name = Normalize(query);
        if (name.Length == 0 || !double.IsFinite(duration) || duration <= 0)
        {
            return null;
        }

        // An album or a library ID identifies a release, not a different song.
        var candidates = new List<(ListeningTrack Track, string Title, string Artist, double Distance, bool FullName)>();
        foreach (var track in tracks)
        {
            var title = Normalize(track.Title);
            var artist = Normalize(track.Artist);
            var distance = Math.Abs(track.Duration - duration);
            var fullName = artist.Length > 0 && (name == title + artist || name == artist + title);
            if (title.Length == 0 || (!fullName && name != title) || !double.IsFinite(distance) || distance > (fullName ? 6 : 3))
            {
                continue;
            }

            candidates.Add((track, title, artist, distance, fullName));
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        // Prefer explicit artist matches over a title that happens to contain the query.
        var best = candidates.OrderByDescending(c => c.FullName).ThenBy(c => c.Distance).First();
        var close = candidates.Where(c => c.FullName == best.FullName && c.Distance - best.Distance < 1).ToList();
        if (close.Count > 1 && (best.Artist.Length == 0 || close.Any(c => c.Artist != best.Artist || c.Title != best.Title)))
        {
            return null;
        }

        return close.OrderByDescending(c => c.Track.Lines.Count(line => line.Words.Count > 0))
            .ThenBy(c => c.Distance)
            .ThenByDescending(c => c.Track.Lines.Count)
            .ThenBy(c => c.Track.LibraryId ?? long.MaxValue)
            .First().Track;
    }
}
