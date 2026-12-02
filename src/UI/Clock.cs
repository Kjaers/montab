using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Globalization;

namespace Montab.UI;

/// <summary>
/// The panel's clock, shown in the empty strip an auto-hide taskbar leaves at the bottom.
/// Formatted by Windows with the user's regional settings (12/24-hour, date order) —
/// InvariantGlobalization means .NET's own culture data isn't available here.
/// </summary>
internal static unsafe class Clock
{
    /// <summary>Current local time ("14:32" / "2:32 PM") and date ("Wed 2026-12-02").</summary>
    public static (string Time, string Date) Now()
    {
        Span<char> buffer = stackalloc char[80];
        string time, weekday, date;
        fixed (char* p = buffer)
        {
            // null locale = the user's default; null time = now
            int n = PInvoke.GetTimeFormatEx(default, TIME_FORMAT_FLAGS.TIME_NOSECONDS, null, default, p, buffer.Length);
            time = n > 1 ? new string(p, 0, n - 1) : "";
            fixed (char* format = "ddd")
                n = PInvoke.GetDateFormatEx(default, 0, null, format, p, buffer.Length, default);
            weekday = n > 1 ? new string(p, 0, n - 1) : "";
            n = PInvoke.GetDateFormatEx(default, ENUM_DATE_FORMATS_FLAGS.DATE_SHORTDATE, null, default, p, buffer.Length, default);
            date = n > 1 ? new string(p, 0, n - 1) : "";
        }
        return (time, weekday.Length > 0 ? weekday + " " + date : date);
    }

    /// <summary>Milliseconds until the next minute begins (plus a little slack), for the repaint timer.</summary>
    public static uint MillisecondsToNextMinute()
    {
        PInvoke.GetLocalTime(out SYSTEMTIME now);
        int elapsed = now.wSecond * 1000 + now.wMilliseconds;
        return (uint)(60_000 - elapsed + 50);
    }
}
