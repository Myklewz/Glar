using System.Text.Json;
using System.Text.Json.Serialization;

namespace Glar;

/// <summary>
/// The optics of the glass, stored as %APPDATA%\Glar\glass.json and reloaded
/// live whenever the file changes. preview/index.html has sliders for the same keys.
/// Sizes ending in "Dip" are in device-independent pixels (1 dip = 1 px at 100 % scaling).
/// </summary>
internal sealed record GlassLook
{
    /// <summary>Bumped when the defaults change a lot; older files are reset to the new look.</summary>
    public int LookVersion { get; init; }
    public const int CurrentVersion = 2;

    /// <summary>Width of the rounded edge. -1 makes the whole shape one rounded lens.</summary>
    public double BevelDip { get; init; } = -1;
    /// <summary>How thick the glass is. Thicker glass bends more.</summary>
    public double ThicknessDip { get; init; } = 58;
    /// <summary>Index of refraction. 1.5 is ordinary glass, 1.33 water, 2.4 diamond.</summary>
    public double Ior { get; init; } = 1.5;
    /// <summary>Multiplier on the physical refraction, for taste.</summary>
    public double Refraction { get; init; } = 1.8;
    public double Dispersion { get; init; } = 0.45;
    public double Saturation { get; init; } = 1.12;
    public double Reflection { get; init; } = 1.0;
    public double Specular { get; init; } = 1.0;
    public double ShadowAlpha { get; init; } = 0.22;
    public double ShadowRadiusDip { get; init; } = 18;
    public double LightAngleDeg { get; init; } = 250;

    /// <summary>Blur of the dock glass (0 = crystal clear).</summary>
    public double DockFrost { get; init; } = 0.4;
    public double DockTint { get; init; } = 0.02;
    /// <summary>Blur of big panels (launcher, menus, flyouts), so text on them stays readable.</summary>
    public double PanelFrost { get; init; } = 2.6;
    public double PanelTint { get; init; } = 0.06;
    /// <summary>The colour the tint leans toward, as #RRGGBB. White is milky glass, near black is smoked.</summary>
    public string TintColor { get; init; } = "#FFFFFF";
    /// <summary>Soft gloss across the top of the glass (0 = none).</summary>
    public double Sheen { get; init; }
    /// <summary>Bright line traced just inside the edge (0 = none).</summary>
    public double RimLight { get; init; }

    [JsonIgnore]
    public System.Numerics.Vector3 TintRgb
    {
        get
        {
            string h = (TintColor ?? "").Trim().TrimStart('#');
            if (h.Length == 6 && int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out int v))
                return new((v >> 16 & 255) / 255f, (v >> 8 & 255) / 255f, (v & 255) / 255f);
            return System.Numerics.Vector3.One;
        }
    }

    public static string FilePath => Path.Combine(AppPaths.Folder, "glass.json");

    public static GlassLook LoadOrCreate(GlassLook? fallback = null)
    {
        var look = Json.LoadOrCreate(FilePath, fallback ?? new GlassLook { LookVersion = CurrentVersion }, Sanitize);
        if (look.LookVersion < CurrentVersion)
        {
            // An older look (e.g. the thin first version): start from the new defaults,
            // keeping only the frost the user picked in Settings.
            look = new GlassLook { LookVersion = CurrentVersion, DockFrost = look.DockFrost };
            Json.Save(FilePath, look);
        }
        return look;
    }

    private static GlassLook Sanitize(GlassLook l) => l with
        {
            ThicknessDip = Math.Clamp(l.ThicknessDip, 0, 200),
            Ior = Math.Clamp(l.Ior, 1.0, 3.0),
            Refraction = Math.Clamp(l.Refraction, 0, 5),
            Dispersion = Math.Clamp(l.Dispersion, 0, 1),
            Saturation = Math.Clamp(l.Saturation, 0, 3),
            ShadowAlpha = Math.Clamp(l.ShadowAlpha, 0, 1),
            DockFrost = Math.Clamp(l.DockFrost, 0, 6),
            PanelFrost = Math.Clamp(l.PanelFrost, 0, 6),
            DockTint = Math.Clamp(l.DockTint, 0, 1),
            PanelTint = Math.Clamp(l.PanelTint, 0, 1),
            Sheen = Math.Clamp(l.Sheen, 0, 3),
            RimLight = Math.Clamp(l.RimLight, 0, 3),
            TintColor = string.IsNullOrWhiteSpace(l.TintColor) ? "#FFFFFF" : l.TintColor,
        };
}

/// <summary>Behaviour settings, stored as %APPDATA%\Glar\settings.json and changed from the settings panel.</summary>
internal sealed class AppSettings
{
    /// <summary>"auto", "en", "fr", "es", "pt" or "de".</summary>
    public string Language { get; set; } = "auto";
    public bool StartWithWindows { get; set; } = true;
    /// <summary>Hide the Windows taskbar and let windows use the whole screen.</summary>
    public bool ReplaceTaskbar { get; set; } = true;
    /// <summary>The Windows key opens the Glar launcher instead of Start.</summary>
    public bool WinKeyOpensLauncher { get; set; } = true;
    /// <summary>Collect the notification-area icons into the background apps panel.</summary>
    public bool HostTrayIcons { get; set; } = true;
    /// <summary>
    /// What the glass bends: "screen" (live; the dock is then hidden from recordings and streams),
    /// "wallpaper" or "color" (both visible there).
    /// </summary>
    public string GlassShows { get; set; } = "";
    /// <summary>The colour behind the glass when it shows one colour.</summary>
    public string GlassColor { get; set; } = "#0B0B0D";
    /// <summary>Until 1.2: true was what "wallpaper" is now.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? VisibleInCapture { get; set; }
    /// <summary>The dock is in screenshots taken with Print Screen or Win+Shift+S, even while its glass is live.</summary>
    public bool InScreenshots { get; set; } = true;
    public double IconSizeDip { get; set; } = 39;
    /// <summary>How much icons grow under the mouse, in percent (0 = off; at most 36 so they stay inside the glass).</summary>
    public double MagnifyPercent { get; set; } = 11;
    /// <summary>When the dock slides away: "never", "maximized" (over maximised windows) or "always".</summary>
    public string AutoHide { get; set; } = "maximized";
    public double BottomMarginDip { get; set; } = 10;
    /// <summary>App ids (AppsFolder parsing names, or "exe:" + path) pinned to the dock, in order.</summary>
    public List<string> Pinned { get; set; } = [];
    public bool PinsInitialized { get; set; }
    /// <summary>Minimised windows pour into their dock icon (Windows' own minimise animation is off meanwhile).</summary>
    public bool GenieMinimize { get; set; } = true;
    /// <summary>The Recycle Bin sits at the end of the apps, behind a divider.</summary>
    /// <summary>Off unless turned on (a new name, so earlier saved settings start off too).</summary>
    public bool RecycleBinOnDock { get; set; }
    /// <summary>Windows shatter, files get shredded and so on. <see cref="EffectsOff"/> lists the ones switched off.</summary>
    public bool Effects { get; set; } = true;
    public List<string> EffectsOff { get; set; } = [];
    /// <summary>Which defaults <see cref="EffectsOff"/> started from. Before 2 (Glar 1.2) every effect was on.</summary>
    public int EffectsVersion { get; set; }
    /// <summary>Start elevated at sign-in, so windows running as administrator can be restored.</summary>
    public bool RunAsAdmin { get; set; }
    /// <summary>Apps last opened from the launcher, newest first.</summary>
    public List<string> RecentApps { get; set; } = [];
    /// <summary>"follow": push the mouse to the bottom of another monitor and the dock moves there. "primary": main monitor only. "all": a dock on every monitor.</summary>
    public string DockMonitor { get; set; } = "follow";
    /// <summary>The glass reacts: a lens and light under the mouse, ripples on click, icon colours in the glass.</summary>
    public bool LivingGlass { get; set; } = true;
    /// <summary>The edge of the screen the dock is at: "bottom", "top", "left" or "right".</summary>
    public string DockEdge { get; set; } = "bottom";

    // The extras. What changes how Windows behaves, or shows something new, is off until asked for.
    /// <summary>Alt+Tab opens Glar's own switcher.</summary>
    public bool AltTab { get; set; }
    /// <summary>Remembers what was copied, and Win+V opens the list.</summary>
    public bool ClipboardHistory { get; set; }
    /// <summary>The notch at the top of the main screen (a running timer shows there either way).</summary>
    public bool Notch { get; set; }
    /// <summary>New notifications show in the notch too.</summary>
    public bool NotchToasts { get; set; }
    /// <summary>The dock takes the colours of the album cover and moves with the music.</summary>
    public bool AlbumColors { get; set; }
    /// <summary>The music player looks up synced lyrics (sends title and artist to lrclib.net).</summary>
    public bool Lyrics { get; set; }
    public bool ClockSeconds { get; set; }
    /// <summary>Apps whose windows are all minimised are paler.</summary>
    public bool DimMinimized { get; set; }
    /// <summary>An app that wants attention hops.</summary>
    public bool AttentionBounce { get; set; } = true;
    /// <summary>The music player was open, and where (screen pixels) and how large.</summary>
    public bool PlayerOpen { get; set; }
    public int PlayerX { get; set; } = int.MinValue;
    public int PlayerY { get; set; }
    public double PlayerZoom { get; set; } = 1;
    /// <summary>Own pictures: an app id, or "launcher", and the file in the pictures folder.</summary>
    public Dictionary<string, string> Pictures { get; set; } = [];
    public List<Mode>? Modes { get; set; }
    public string ActiveMode { get; set; } = "";
    /// <summary>How things were before the mode that is on, to go back to.</summary>
    public Mode? BeforeMode { get; set; }

    /// <summary>Just installed: the page with everything Glar does opens once.</summary>
    public bool TourPending { get; set; }

    /// <summary>The first-run welcome has been seen.</summary>
    public bool WelcomeShown { get; set; }

    public static string FilePath => Path.Combine(AppPaths.Folder, "settings.json");

    [System.Text.Json.Serialization.JsonIgnore]
    public Vortice.Mathematics.Color4 GlassColour
    {
        get
        {
            uint.TryParse(GlassColor.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, null, out uint c);
            return new((c >> 16 & 255) / 255f, (c >> 8 & 255) / 255f, (c & 255) / 255f, 1);
        }
    }

    public static AppSettings Load()
    {
        var s = Read();
        bool changed = false;
        if (s.GlassShows is not ("screen" or "wallpaper" or "color"))
        {
            s.GlassShows = s.VisibleInCapture == true ? "wallpaper" : "screen";
            changed = true;
        }
        if (s.VisibleInCapture is not null) { s.VisibleInCapture = null; changed = true; }
        if (s.EffectsVersion < 2)
        {
            s.EffectsVersion = 2;
            s.EffectsOff = App.EffectList.Select(e => e.Key).Except(App.EffectsAtFirst).ToList();
            changed = true;
        }
        if (changed) s.Save();
        return s;
    }

    private static AppSettings Read() => Json.LoadOrCreate(FilePath, new AppSettings(), s =>
    {
        s.IconSizeDip = Math.Clamp(s.IconSizeDip, 28, 80);
        s.BottomMarginDip = Math.Clamp(s.BottomMarginDip, 0, 200);
        s.Pinned ??= [];
        s.EffectsOff ??= [];
        s.GlassColor ??= "#0B0B0D";
        s.Pictures ??= [];
        s.DockEdge ??= "bottom";
        s.PlayerZoom = Math.Clamp(s.PlayerZoom, 0.7, 1.8);
        return s;
    });

    public void Save() => Json.Save(FilePath, this);
}

internal static class AppPaths
{
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Glar");
}

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static T LoadOrCreate<T>(string path, T fallback, Func<T, T> sanitize) where T : class
    {
        try
        {
            if (!File.Exists(path))
            {
                Save(path, fallback);
                return fallback;
            }
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var value = JsonSerializer.Deserialize<T>(stream, Options);
            return value is null ? fallback : sanitize(value);
        }
        catch (Exception ex)
        {
            Log.Write($"Could not read {path}: {ex.Message}");
            return fallback;
        }
    }

    public static void Save<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Write($"Could not save {path}: {ex.Message}");
        }
    }

    public static DateTime Stamp(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); } catch { return default; }
    }
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.Folder);
                string path = Path.Combine(AppPaths.Folder, "log.txt");
                if (File.Exists(path) && new FileInfo(path).Length > 2_000_000)
                {
                    File.Move(path, path + ".old", overwrite: true);
                }
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never take the app down.
        }
    }
}
