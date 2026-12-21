using Windows.ApplicationModel.Appointments;

namespace Glar;

/// <summary>
/// The next few appointments from the calendars Windows knows (Outlook, Google and others
/// added to the Calendar app). Some Windows versions keep these from apps that aren't
/// installed from the Store: then the list simply stays empty.
/// </summary>
internal sealed class Agenda
{
    public sealed record Event(string Title, DateTimeOffset Start, TimeSpan Duration, bool AllDay);

    public List<Event> Upcoming { get; private set; } = new();
    public int Version { get; private set; }
    private bool _unavailable;
    private long _next;

    public async Task RefreshAsync(bool force = false)
    {
        if (_unavailable || (!force && Environment.TickCount64 < _next)) return;
        _next = Environment.TickCount64 + 5 * 60_000;
        try
        {
            var store = await AppointmentManager.RequestStoreAsync(AppointmentStoreAccessType.AllCalendarsReadOnly);
            if (store is null) { _unavailable = true; return; }
            var opts = new FindAppointmentsOptions { MaxCount = 8 };
            foreach (var p in new[] { AppointmentProperties.Subject, AppointmentProperties.StartTime, AppointmentProperties.Duration, AppointmentProperties.AllDay })
                opts.FetchProperties.Add(p);
            var now = DateTimeOffset.Now;
            var found = await store.FindAppointmentsAsync(now.Date, TimeSpan.FromDays(7), opts);
            Upcoming = found
                .Where(a => a.StartTime + a.Duration > now)
                .OrderBy(a => a.StartTime)
                .Take(3)
                .Select(a => new Event(string.IsNullOrWhiteSpace(a.Subject) ? "—" : a.Subject, a.StartTime, a.Duration, a.AllDay))
                .ToList();
            Version++;
        }
        catch (Exception ex)
        {
            _unavailable = true;
            Log.Write($"Calendar events unavailable: {ex.Message}");
        }
    }
}
