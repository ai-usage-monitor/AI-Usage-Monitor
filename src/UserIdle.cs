using System.Runtime.InteropServices;

namespace UsageMonitor;

/// <summary>How long mouse and keyboard rest: only the time of the last use, never what was typed.</summary>
internal static class UserIdle
{
    /// <summary>Replaced in checks, which must not depend on who sits here.</summary>
    internal static Func<TimeSpan> Read = () => Time;
    internal static bool Gone => Read() >= TimeSpan.FromMinutes(5);

    private static TimeSpan Time
    {
        get
        {
            var last = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
            return GetLastInputInfo(ref last) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - last.Tick)) : TimeSpan.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { internal uint Size, Tick; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput last);
}
