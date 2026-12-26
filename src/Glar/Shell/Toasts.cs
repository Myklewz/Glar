using System.Collections.Concurrent;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace Glar;

/// <summary>
/// New notifications, for the notch. Windows asks once whether they may be read, and tells
/// programs outside the Store nothing about new ones, so it looks every second or so.
/// </summary>
internal static class Toasts
{
    public sealed record Note(uint Id, string App, string AppId, string Title, string Body);

    public static readonly ConcurrentQueue<Note> New = new();
    /// <summary>Windows said no.</summary>
    public static volatile bool Refused;
    private static HashSet<uint>? _seen;
    private static long _next;
    private static int _busy;

    /// <summary>Called on every pass of the loop while they are wanted.</summary>
    public static void Watch(long t)
    {
        if (t < _next || Interlocked.Exchange(ref _busy, 1) == 1) return;
        _next = t + (Refused ? 30_000 : 1200);
        Task.Run(async () =>
        {
            try { await LookAsync(); }
            catch (Exception ex)
            {
                if (!Refused) Log.Write($"Notifications: {ex.Message}");
                Refused = true;
            }
            finally { _busy = 0; }
        });
    }

    public static void Forget() => _seen = null;
    public static void Retry() { Refused = false; _next = 0; }

    private static async Task LookAsync()
    {
        var l = UserNotificationListener.Current;
        var access = l.GetAccessStatus();
        if (access == UserNotificationListenerAccessStatus.Unspecified) access = await l.RequestAccessAsync();
        if (access != UserNotificationListenerAccessStatus.Allowed)
        {
            if (!Refused) Log.Write($"Notifications: Windows doesn't let them be read ({access})");
            Refused = true;
            return;
        }
        Refused = false;
        var all = await l.GetNotificationsAsync(NotificationKinds.Toast);
        var ids = all.Select(n => n.Id).ToHashSet();
        if (_seen is { } seen)
            foreach (var n in all.Where(n => !seen.Contains(n.Id)).TakeLast(3))
                if (Read(n) is { } note) New.Enqueue(note);
        _seen = ids;
    }

    private static Note? Read(UserNotification n)
    {
        string title = "", body = "";
        try
        {
            var texts = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements().Select(t => t.Text?.Trim() ?? "").Where(t => t.Length > 0).ToList() ?? [];
            if (texts.Count > 0) title = texts[0];
            body = string.Join("  ", texts.Skip(1));
        }
        catch { /* one without words */ }
        string app = "", id = "";
        try { app = n.AppInfo.DisplayInfo.DisplayName; id = n.AppInfo.AppUserModelId; } catch { /* some programs give no name */ }
        return title.Length == 0 && app.Length == 0 ? null : new Note(n.Id, app, id, title.Length > 0 ? title : app, body);
    }

    /// <summary>Takes it out of Windows' notification list too.</summary>
    public static void Dismiss(Note n)
    {
        Task.Run(() =>
        {
            try { UserNotificationListener.Current.RemoveNotification(n.Id); }
            catch (Exception ex) { Log.Write($"Notification: {ex.Message}"); }
        });
    }
}
