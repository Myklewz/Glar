using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace Glar;

/// <summary>A set of things to change with one click. What is null stays as it is.</summary>
internal sealed class Mode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Glyph { get; set; } = "\uE734";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Dark { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Quiet { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Night { get; set; }
    /// <summary>True starts the music, false pauses it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Music { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Volume { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Brightness { get; set; }
    /// <summary>Apps to open.</summary>
    public List<string> Apps { get; set; } = [];

    /// <summary>What a new installation starts with.</summary>
    public static List<Mode> Presets() =>
    [
        new() { Id = "focus", Name = L.T("mode.focus"), Glyph = "\uE7B3", Quiet = true },
        new() { Id = "movie", Name = L.T("mode.movie"), Glyph = "\uE8B2", Quiet = true, Dark = true, Night = false, Volume = 70 },
        new() { Id = "game", Name = L.T("mode.game"), Glyph = "\uE7FC", Quiet = true, Music = false, Night = false },
        new() { Id = "night", Name = L.T("mode.night"), Glyph = "\uE708", Dark = true, Night = true, Volume = 20, Brightness = 35 },
    ];
}

/// <summary>Turns modes on, and puts everything back when they end.</summary>
internal static class ModeSwitch
{
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static List<Mode> All => App.Settings.Modes ??= Mode.Presets();
    public static Mode? Active => App.Settings.ActiveMode.Length == 0 ? null : All.Find(m => m.Id == App.Settings.ActiveMode);

    /// <summary>Turns a mode on; the one that is on already ends.</summary>
    public static void Toggle(Mode mode)
    {
        var s = App.Settings;
        bool end = s.ActiveMode == mode.Id;
        // The first mode notes how things were; going from one mode to another keeps that note.
        var before = s.BeforeMode;
        if (before is not null) Apply(before, open: false);
        if (end)
        {
            s.ActiveMode = "";
            s.BeforeMode = null;
        }
        else
        {
            s.BeforeMode = Now(mode, before);
            s.ActiveMode = mode.Id;
            Apply(mode, open: true);
        }
        App.SaveSettings();
        Log.Write(end ? "Mode ended" : "Mode on");
        Osd.Show(mode.Glyph, mode.Name, L.T(end ? "off" : "on"), !end);
        foreach (var p in new[] { App.ControlPopup }) p.Dirty = true;
    }

    /// <summary>The current state of everything this mode is going to change.</summary>
    private static Mode Now(Mode m, Mode? before)
    {
        var st = App.Status;
        return new Mode
        {
            Id = "", Name = "",
            Dark = m.Dark is null ? null : before?.Dark ?? IsDark,
            Quiet = m.Quiet is null ? null : before?.Quiet ?? st.DoNotDisturb,
            Night = m.Night is null || !st.HasNightLight ? null : before?.Night ?? st.NightLight,
            Music = m.Music is null ? null : before?.Music ?? st.Media?.Playing,
            Volume = m.Volume is null ? null : before?.Volume ?? (int)Math.Round(st.Volume * 100),
            Brightness = m.Brightness is null || !st.Screen.Available ? null : before?.Brightness ?? st.Screen.Value,
        };
    }

    private static void Apply(Mode m, bool open)
    {
        var st = App.Status;
        if (m.Dark is { } dark && dark != IsDark) SetDark(dark);
        if (m.Quiet is { } quiet && quiet != st.DoNotDisturb) st.ToggleDoNotDisturb();
        if (m.Night is { } night && st.HasNightLight && night != st.NightLight) st.ToggleNightLight();
        if (m.Volume is { } v) st.SetVolume(v / 100f);
        if (m.Brightness is { } b && st.Screen.Available) st.Screen.Set(b);
        if (m.Music is { } play && st.Media is { } media && media.Playing != play) st.MediaCommand("play");
        if (!open) return;
        foreach (var id in m.Apps)
        {
            if (App.Catalog.FindById(id) is not { } app || App.Windows.WindowsOf(app).Any()) continue;
            app.Launch();
        }
    }

    public static bool IsDark
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(Personalize);
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
    }

    private static void SetDark(bool dark)
    {
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Personalize))
            {
                k.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
                k.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            }
            // Off the UI thread: a program that hangs would hold it up.
            Task.Run(() => SystemStatus.TellEveryone("ImmersiveColorSet"));
        }
        catch (Exception ex) { Log.Write($"Dark mode: {ex.Message}"); }
    }
}
