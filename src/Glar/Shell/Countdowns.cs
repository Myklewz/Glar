using System.Text.RegularExpressions;

namespace Glar;

/// <summary>A countdown.</summary>
internal sealed class Countdown
{
    public required int Length; // seconds
    public long EndsAt;         // TickCount64
    public long Left;           // ms, while paused
    public bool Paused;
    public bool Done;

    public double Seconds => Paused ? Left / 1000.0 : Math.Max(0, (EndsAt - Environment.TickCount64) / 1000.0);
    public string Text => Format((int)Math.Ceiling(Seconds));

    public static string Format(int s) => s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
}

internal static class Countdowns
{
    /// <summary>Only used on the UI thread.</summary>
    public static readonly List<Countdown> All = new();
    public static readonly int[] Usual = [5, 10, 25, 45];

    public static void Start(int seconds)
    {
        if (All.Count >= 4) All.RemoveAt(0);
        All.Add(new Countdown { Length = seconds, EndsAt = Environment.TickCount64 + seconds * 1000L });
        Log.Write($"Timer: {seconds} s");
    }

    public static void Pause(Countdown c)
    {
        if (c.Paused) c.EndsAt = Environment.TickCount64 + c.Left;
        else c.Left = Math.Max(0, c.EndsAt - Environment.TickCount64);
        c.Paused = !c.Paused;
    }

    /// <summary>Called on every pass: true when one has just run out.</summary>
    public static bool Tick()
    {
        bool any = false;
        foreach (var c in All)
            if (!c.Done && !c.Paused && Environment.TickCount64 >= c.EndsAt) any = c.Done = true;
        return any;
    }

    private static readonly Regex Parts = new(@"(\d+(?:[.,]\d+)?)\s*(hours?|heures?|horas?|stunden?|std|h|minutes?|minutos?|minuten|mins?|m|seconds?|secondes?|segundos?|sekunden?|secs?|segs?|sek|s)?(?=\s|\d|$)", RegexOptions.IgnoreCase);
    private static readonly Regex Word = new(@"^(timer|countdown|minuteur|minuterie|temporizador|cron[oó]metro|wecker)\b", RegexOptions.IgnoreCase);

    /// <summary>"timer 10", "25 min", "1h 30m": the seconds meant, or 0 if it isn't a timer.</summary>
    public static int Parse(string text)
    {
        text = text.Trim();
        bool named = Word.IsMatch(text);
        string rest = Word.Replace(text, "").Trim();
        if (rest.Length == 0) return 0;
        double total = 0;
        int end = 0;
        foreach (Match m in Parts.Matches(rest))
        {
            if (rest[end..m.Index].Trim().Length > 0) return 0;
            end = m.Index + m.Length;
            string unit = m.Groups[2].Value.ToLowerInvariant();
            if (unit.Length == 0 && !named) return 0; // a plain number is just a number
            double n = double.Parse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
            total += n * (unit.StartsWith('h') || unit.StartsWith("st") ? 3600 : unit.StartsWith('s') ? 1 : 60);
        }
        if (rest[end..].Trim().Length > 0) return 0;
        return total is >= 1 and <= 24 * 3600 ? (int)total : 0;
    }
}
