using System.Runtime.InteropServices;

namespace Sundial;

// The laptop battery as Windows reports it. Shared by the agent, which saves the charge as it changes, and the dashboard.
public static partial class Battery
{
    public readonly record struct Now(int Percent, bool Plugged, TimeSpan? Left, bool Saver);

    // null: this PC has no battery, or its charge is unknown.
    public static Now? Read()
    {
        const byte None = 128, Unknown = 255;
        if (GetSystemPowerStatus(out var s) == 0 || s.Flag == Unknown || (s.Flag & None) != 0 || s.Percent > 100) return null;
        return new(s.Percent, s.Ac == 1, s.Ac != 1 && s.Left > 0 ? TimeSpan.FromSeconds(s.Left) : null, s.Saver == 1);
    }

    [StructLayout(LayoutKind.Sequential)] struct PowerStatus { public byte Ac, Flag, Percent, Saver; public int Left, Full; }
    [LibraryImport("kernel32.dll")] private static partial int GetSystemPowerStatus(out PowerStatus s);
}
