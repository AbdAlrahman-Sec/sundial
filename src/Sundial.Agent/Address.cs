namespace Sundial;

public static class Address
{
    // An IPv4 or IPv6 address that is on the internet: not this PC, not the home network, not a broadcast to it.
    public static bool IsOutside(ReadOnlySpan<byte> a)
    {
        if (a.Length == 16)
        {
            if (!a[..10].ContainsAnyExcept((byte)0) && a[10] == 255 && a[11] == 255) return IsOutside(a[12..]); // IPv4 inside IPv6
            return a[..15].ContainsAnyExcept((byte)0) && a[0] != 0xFF && (a[0] & 0xFE) != 0xFC && !(a[0] == 0xFE && (a[1] & 0xC0) == 0x80);
        }
        return !(a[0] is 0 or 10 or 127 or >= 224 || a[0] == 192 && a[1] == 168 || a[0] == 172 && a[1] is >= 16 and <= 31 || a[0] == 169 && a[1] == 254);
    }
}
