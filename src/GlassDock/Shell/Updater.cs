using System.Net.Http;
using System.Text.Json;

namespace GlassDock;

/// <summary>
/// Keeps Glass Dock up to date from the project's GitHub releases. It checks a
/// minute after start and then every six hours, downloads a newer GlassDock.exe
/// in the background, checks it, and swaps it in on the next start (or right
/// away from Settings). Only the public releases API is contacted.
/// </summary>
internal static class Updater
{
    private const string LatestApi = "https://api.github.com/repos/Myklewz/glar/releases/latest";

    public enum UpdateState { Idle, Checking, UpToDate, Downloading, Ready, Failed }

    public static volatile UpdateState State = UpdateState.Idle;
    public static volatile string? ReadyVersion;
    private static int _busy;

    private static string PendingDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlassDock", "update");
    private static string PendingExe => Path.Combine(PendingDir, "GlassDock.exe");
    private static string PendingVersionFile => Path.Combine(PendingDir, "version.txt");

    private static Version Current => typeof(Updater).Assembly.GetName().Version ?? new Version(1, 0, 0, 0);

    /// <summary>Builds made from a branch (not a release) don't update themselves.</summary>
    public static bool IsDevBuild =>
        (typeof(Updater).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion.Contains("dev", StringComparison.OrdinalIgnoreCase) == true;

    public static void CheckAsync()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        State = UpdateState.Checking;
        Task.Run(async () =>
        {
            try
            {
                await CheckAndDownload();
            }
            catch (Exception ex)
            {
                Log.Write($"Update check failed: {ex.Message}");
                State = UpdateState.Failed;
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        });
    }

    private static async Task CheckAndDownload()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GlassDock-Updater");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await http.GetAsync(LatestApi);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) { State = UpdateState.UpToDate; return; } // no release yet
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest)) { State = UpdateState.UpToDate; return; }
        latest = Normalize(latest);
        if (latest <= Normalize(Current)) { State = UpdateState.UpToDate; return; }

        string? url = null;
        long size = 0;
        foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (string.Equals(asset.GetProperty("name").GetString(), "GlassDock.exe", StringComparison.OrdinalIgnoreCase))
            {
                url = asset.GetProperty("browser_download_url").GetString();
                size = asset.GetProperty("size").GetInt64();
            }
        }
        if (url is null) { State = UpdateState.UpToDate; return; }

        // Already downloaded?
        if (File.Exists(PendingExe) && File.Exists(PendingVersionFile) && File.ReadAllText(PendingVersionFile).Trim() == latest.ToString(3))
        {
            ReadyVersion = latest.ToString(3);
            State = UpdateState.Ready;
            return;
        }

        State = UpdateState.Downloading;
        Directory.CreateDirectory(PendingDir);
        string part = PendingExe + ".part";
        using (var stream = await http.GetStreamAsync(url))
        using (var file = File.Create(part))
        {
            await stream.CopyToAsync(file);
        }
        var info = new FileInfo(part);
        bool valid = info.Length == size && info.Length > 1_000_000;
        if (valid)
        {
            using var f = File.OpenRead(part);
            valid = f.ReadByte() == 'M' && f.ReadByte() == 'Z'; // a Windows program
        }
        if (!valid)
        {
            File.Delete(part);
            Log.Write("Downloaded update didn't check out; discarded");
            State = UpdateState.Failed;
            return;
        }
        File.Move(part, PendingExe, overwrite: true);
        File.WriteAllText(PendingVersionFile, latest.ToString(3));
        ReadyVersion = latest.ToString(3);
        State = UpdateState.Ready;
        Log.Write($"Update {ReadyVersion} downloaded");
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>
    /// Swaps in a downloaded update: the running exe is renamed (Windows allows that),
    /// the new one takes its place, and it's started to take over once we exit.
    /// Returns true if the caller should exit now.
    /// </summary>
    public static bool ApplyPending()
    {
        try
        {
            if (!File.Exists(PendingExe) || !File.Exists(PendingVersionFile)) return false;
            if (!Version.TryParse(File.ReadAllText(PendingVersionFile).Trim(), out var v) || Normalize(v) <= Normalize(Current))
            {
                Cleanup();
                return false;
            }
            var self = Environment.ProcessPath;
            if (self is null) return false;
            string old = self + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(self, old);
            try
            {
                File.Move(PendingExe, self);
            }
            catch
            {
                File.Move(old, self); // put it back
                throw;
            }
            File.Delete(PendingVersionFile);
            Log.Write($"Updated to {v.ToString(3)}");
            Installer.StartAfterExit(self);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Applying the update failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Removes the previous version left behind by an update.</summary>
    public static void Cleanup()
    {
        try
        {
            var self = Environment.ProcessPath;
            if (self is not null && File.Exists(self + ".old")) File.Delete(self + ".old");
            if (File.Exists(PendingVersionFile) && !File.Exists(PendingExe)) File.Delete(PendingVersionFile);
        }
        catch
        {
            // Still in use for a moment after the old process exits; next time.
        }
    }
}
