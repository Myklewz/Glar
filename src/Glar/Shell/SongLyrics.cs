using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace Glar;

/// <summary>
/// Synced lyrics from lrclib.net, a free public collection. Only asked while the lyrics are
/// switched on, with the song's title, artist and length; nothing else is sent.
/// </summary>
internal static class SongLyrics
{
    public readonly record struct Line(double At, string Text);

    /// <summary>The lines with their times, or none when the song isn't there (or has no times).</summary>
    public sealed record Song(IReadOnlyList<Line> Lines)
    {
        /// <summary>The line being sung at this second, -1 before the first.</summary>
        public int At(double seconds)
        {
            int lo = 0, hi = Lines.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (Lines[mid].At <= seconds) lo = mid + 1; else hi = mid;
            }
            return lo - 1;
        }
    }

    private static readonly ConcurrentDictionary<string, Song?> _known = new();
    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12), BaseAddress = new Uri("https://lrclib.net/") };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Glar");
        return c;
    });

    /// <summary>The song's lyrics: false while they are still being looked up.</summary>
    public static bool TryGet(SystemStatus.MediaInfo m, out Song? song)
    {
        string key = $"{m.Artist}\u0001{m.Title}";
        if (_known.TryGetValue(key, out song)) return !ReferenceEquals(song, Pending);
        if (_known.Count > 200) _known.Clear();
        _known[key] = Pending;
        string title = m.Title, artist = m.Artist;
        double length = m.Duration;
        Task.Run(async () =>
        {
            Song? found = null;
            try { found = await FindAsync(title, artist, length); }
            catch (Exception ex) { Log.Write($"Lyrics: {ex.Message}"); }
            _known[key] = found;
        });
        return false;
    }

    private static readonly Song Pending = new([]);

    /// <summary>For tools/try.ps1.</summary>
    public static void Pretend(SystemStatus.MediaInfo m, List<Line> lines) => _known[$"{m.Artist}\u0001{m.Title}"] = new Song(lines);

    private static async Task<Song?> FindAsync(string title, string artist, double length)
    {
        if (title.Length == 0) return null;
        string q = "track_name=" + Uri.EscapeDataString(Plain(title)) + (artist.Length > 0 ? "&artist_name=" + Uri.EscapeDataString(artist.Split(',', ';')[0].Trim()) : "");
        using var doc = JsonDocument.Parse(await Http.Value.GetStringAsync("api/search?" + q));
        // Several recordings of a song: the one as long as what is playing.
        string? best = null;
        double off = double.MaxValue;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (!e.TryGetProperty("syncedLyrics", out var l) || l.ValueKind != JsonValueKind.String) continue;
            double d = e.TryGetProperty("duration", out var dur) && dur.ValueKind == JsonValueKind.Number ? dur.GetDouble() : 0;
            double o = length > 1 ? Math.Abs(d - length) : 0;
            if (o >= off) continue;
            off = o;
            best = l.GetString();
        }
        if (best is null || off > 12) return null;
        var lines = Parse(best);
        return lines.Count > 0 ? new Song(lines) : null;
    }

    /// <summary>A title without what video sites and stores add to it: "Song (Official Video)", "Song - Remastered 2011".</summary>
    internal static string Plain(string title)
    {
        string t = System.Text.RegularExpressions.Regex.Replace(title, @"\s*[\(\[][^\)\]]*(official|video|audio|lyric|remaster|feat|ft\.|visuali[sz]er|hd|4k)[^\)\]]*[\)\]]", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+-\s+[^-]*(remaster|version|edit|mix)[^-]*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return t.Trim().Length > 0 ? t.Trim() : title;
    }

    /// <summary>Reads "[01:23.45] words" lines; a line may carry several times.</summary>
    internal static List<Line> Parse(string lrc)
    {
        var list = new List<Line>();
        foreach (var raw in lrc.Split('\n'))
        {
            string s = raw.Trim();
            var times = new List<double>();
            while (s.StartsWith('[') && s.IndexOf(']') is > 0 and var end)
            {
                var p = s[1..end].Split(':');
                if (p.Length == 2 && int.TryParse(p[0], out int min) && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec)) times.Add(min * 60 + sec);
                s = s[(end + 1)..].TrimStart();
            }
            foreach (double t in times) list.Add(new Line(t, s));
        }
        list.Sort((a, b) => a.At.CompareTo(b.At));
        return list;
    }
}
