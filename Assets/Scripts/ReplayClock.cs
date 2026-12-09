using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>
/// The replay clock of the live stream (LiveFlights): which day of the cloud replay, which second of that day, the speed
/// and whether it is paused. By default the feed's own clock runs (nothing is sent but the address); with UnityClock
/// Unity owns the clock and sends the second with every request (?t=). Plain C#, no Unity types, so it can be tested alone.
/// Also builds the request addresses (?day=, ?t=, ?track=, ?days) and formats the feed's moment for display.
/// </summary>
public class ReplayClock
{
    public const int DaySeconds = 86400;
    /// <summary>Replay seconds per real second, for the speed buttons.</summary>
    public static readonly int[] Speeds = { 1, 10, 60, 300 };

    private static readonly Regex DayPattern = new Regex(@"^\d{4}-\d{2}-\d{2}$");
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>False: the feed's own clock (no t is sent). True: this clock decides the second.</summary>
    public bool UnityClock;
    public bool Paused;
    public int SpeedIndex;
    /// <summary>YYYY-MM-DD, or null for the feed's default day.</summary>
    public string Day;
    /// <summary>Second of the day, 0 up to (not including) 86400; only meaningful with UnityClock.</summary>
    public double Seconds;

    public int Speed => Speeds[Math.Max(0, Math.Min(SpeedIndex, Speeds.Length - 1))];
    /// <summary>The whole second sent as ?t=.</summary>
    public int Second => (int)Math.Max(0, Math.Min(DaySeconds - 1, Math.Floor(Seconds)));

    public void Reset()
    {
        UnityClock = false;
        Paused = false;
        SpeedIndex = 0;
        Day = null;
        Seconds = 0;
    }

    /// <summary>Runs the clock; true when it passed 24:00 and started the same day again at 00:00.</summary>
    public bool Advance(float realSeconds)
    {
        if (!UnityClock || Paused) return false;
        Seconds += realSeconds * Speed;
        if (Seconds < DaySeconds) return false;
        Seconds = 0;
        return true;
    }

    /// <summary>Moves the clock by delta seconds: not below 00:00; past 24:00 it starts the day again.</summary>
    public void Move(double delta)
    {
        Seconds += delta;
        if (Seconds < 0) Seconds = 0;
        else if (Seconds >= DaySeconds) Seconds %= DaySeconds;
    }

    // ---------------------------------------------------------------- addresses

    public static bool IsDay(string day) => day != null && DayPattern.IsMatch(day);

    /// <summary>A day that exists in the calendar (2025-02-30 does not; the feed answers 400 to it).</summary>
    public static bool IsRealDay(string day) =>
        IsDay(day) && DateTime.TryParseExact(day, "yyyy-MM-dd", Inv, DateTimeStyles.None, out _);

    /// <summary>The day before / after (direction -1 / +1) as YYYY-MM-DD; null if `day` is not a real day.</summary>
    public static string AddDays(string day, int direction)
    {
        return IsRealDay(day) && DateTime.TryParseExact(day, "yyyy-MM-dd", Inv, DateTimeStyles.None, out DateTime d)
            ? d.AddDays(direction).ToString("yyyy-MM-dd", Inv)
            : null;
    }

    /// <summary>
    /// The feed address with the replay parameters added: day, t (the second), track (a flight id), or "days" (the list of
    /// built days). The stored address may already carry a query: its other parts stay, a part with the same name is replaced.
    /// Values are URL-encoded. A malformed day is not sent. Not to be logged (see LiveFlights.Redact).
    /// </summary>
    public static string Address(string url, string day = null, int? second = null, string track = null, bool days = false)
    {
        var added = new List<string>();
        if (days) added.Add("days");
        if (IsDay(day)) added.Add("day=" + Uri.EscapeDataString(day));
        if (second.HasValue) added.Add("t=" + Math.Max(0, Math.Min(DaySeconds - 1, second.Value)).ToString(Inv));
        if (!string.IsNullOrEmpty(track)) added.Add("track=" + Uri.EscapeDataString(track));

        var address = new UriBuilder(url);
        var parts = new List<string>();
        foreach (string part in address.Query.TrimStart('?').Split('&'))
        {
            if (part.Length == 0) continue;
            string key = part.Split('=')[0];
            bool replaced = false;
            foreach (string a in added) if (a.Split('=')[0] == key) replaced = true;
            if (!replaced) parts.Add(part);
        }
        parts.AddRange(added);
        address.Query = string.Join("&", parts);
        return address.Uri.AbsoluteUri;
    }

    /// <summary>The list of days from a ?days answer: only well-formed days, sorted, once each.</summary>
    public static List<string> CleanDays(IEnumerable<string> days)
    {
        var result = new List<string>();
        if (days == null) return result;
        foreach (string day in days) if (IsDay(day) && !result.Contains(day)) result.Add(day);
        result.Sort(string.CompareOrdinal);
        return result;
    }

    // ---------------------------------------------------------------- display

    private const DateTimeStyles Utc = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;

    /// <summary>The feed's moment (ISO time) as date and HH:MM UTC; the text as sent if it is not a date.</summary>
    public static string Label(string isoTime)
    {
        return isoTime != null && DateTime.TryParse(isoTime, Inv, Utc, out DateTime t)
            ? t.ToString("yyyy-MM-dd  HH:mm", Inv) + " UTC"
            : isoTime;
    }

    /// <summary>A day and second of the day as date and HH:MM UTC.</summary>
    public static string Label(string day, int second)
    {
        int s = Math.Max(0, Math.Min(DaySeconds, second));
        return (day ?? "--") + "  " + Clock(s) + " UTC";
    }

    /// <summary>HH:MM (24:00 for the end of the day).</summary>
    public static string Clock(int second)
    {
        int minutes = Math.Max(0, Math.Min(DaySeconds, second)) / 60;
        return (minutes / 60).ToString("00", Inv) + ":" + (minutes % 60).ToString("00", Inv);
    }

    /// <summary>YYYY-MM-DD of the feed's moment, or null.</summary>
    public static string DayOf(string isoTime)
    {
        return isoTime != null && DateTime.TryParse(isoTime, Inv, Utc, out DateTime t) ? t.ToString("yyyy-MM-dd", Inv) : null;
    }

    /// <summary>The second of the day of the feed's moment, or null.</summary>
    public static int? SecondOf(string isoTime)
    {
        return isoTime != null && DateTime.TryParse(isoTime, Inv, Utc, out DateTime t) ? (int)t.TimeOfDay.TotalSeconds : (int?)null;
    }

    /// <summary>Year and month of a YYYY-MM-DD day; false if it is not one.</summary>
    public static bool TryYearMonth(string day, out int year, out int month)
    {
        year = month = 0;
        return IsDay(day) && int.TryParse(day.Substring(0, 4), NumberStyles.None, Inv, out year) &&
               int.TryParse(day.Substring(5, 2), NumberStyles.None, Inv, out month);
    }
}
