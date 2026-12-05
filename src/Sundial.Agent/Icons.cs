using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Sundial.Agent;

// Gives each app a display name and its real icon, saved once as a PNG in the icon cache.
public static unsafe class Icons
{
    const int Size = 64;

    public static (string Name, string? Icon) Describe(string exePath, string iconDir)
    {
        string name = Path.GetFileNameWithoutExtension(exePath);
        try
        {
            var desc = FileVersionInfo.GetVersionInfo(exePath).FileDescription?.Trim();
            if (!string.IsNullOrEmpty(desc)) name = desc;
        }
        catch (Exception e) when (e is FileNotFoundException or UnauthorizedAccessException) { }

        string? icon = null;
        try
        {
            var png = ExtractPng(exePath);
            if (png != null)
            {
                icon = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(exePath.ToLowerInvariant())))[..16] + ".png";
                File.WriteAllBytes(Path.Combine(iconDir, icon), png);
            }
        }
        catch (IOException) { icon = null; } // no icon is fine; the UI falls back to a letter
        return (name, icon);
    }

    // shortcut: Store (UWP) apps report ApplicationFrameHost/their package exe with no embedded icon; read the package logo later.
    static byte[]? ExtractPng(string exePath)
    {
        nint hIcon;
        uint id;
        if (Native.PrivateExtractIconsW(exePath, 0, Size, Size, &hIcon, &id, 1, 0) != 1 || hIcon == 0) return null;
        try { return IconToPng(hIcon); }
        finally { Native.DestroyIcon(hIcon); }
    }

    static byte[]? IconToPng(nint hIcon)
    {
        Native.ICONINFO ii;
        if (Native.GetIconInfo(hIcon, &ii) == 0) return null;
        try
        {
            if (ii.hbmColor == 0) return null; // monochrome icon, rare
            Native.BITMAP bm;
            Native.GetObjectW(ii.hbmColor, sizeof(Native.BITMAP), &bm);
            int w = bm.bmWidth, h = bm.bmHeight;
            var bgra = ReadBits(ii.hbmColor, w, h);
            if (bgra == null) return null;

            bool hasAlpha = false;
            for (int i = 3; i < bgra.Length; i += 4) if (bgra[i] != 0) { hasAlpha = true; break; }
            if (!hasAlpha)
            {
                // Old-style icon: transparency lives in the AND mask (white = transparent).
                var mask = ReadBits(ii.hbmMask, w, h);
                for (int i = 0; i < bgra.Length; i += 4)
                    bgra[i + 3] = mask != null && mask[i] != 0 ? (byte)0 : (byte)255;
            }

            for (int i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]); // BGRA -> RGBA
            return Png.Encode(w, h, bgra);
        }
        finally
        {
            if (ii.hbmColor != 0) Native.DeleteObject(ii.hbmColor);
            if (ii.hbmMask != 0) Native.DeleteObject(ii.hbmMask);
        }
    }

    static byte[]? ReadBits(nint bmp, int w, int h)
    {
        var px = new byte[w * h * 4];
        var bi = new Native.BITMAPINFO { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var dc = Native.GetDC(0);
        try
        {
            fixed (byte* p = px)
                return Native.GetDIBits(dc, bmp, 0, (uint)h, p, &bi, 0) == h ? px : null;
        }
        finally { Native.ReleaseDC(0, dc); }
    }
}

// Minimal RGBA PNG writer, so we need neither System.Drawing nor an image library.
public static class Png
{
    static readonly uint[] Crc = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    public static byte[] Encode(int w, int h, byte[] rgba)
    {
        using var ms = new MemoryStream();
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        var ihdr = new byte[13];
        BE(ihdr, 0, (uint)w); BE(ihdr, 4, (uint)h);
        ihdr[8] = 8; ihdr[9] = 6; // 8-bit RGBA
        Chunk(ms, "IHDR", ihdr);

        using var data = new MemoryStream();
        using (var z = new ZLibStream(data, CompressionLevel.SmallestSize, leaveOpen: true))
            for (int y = 0; y < h; y++)
            {
                z.WriteByte(0); // filter: none
                z.Write(rgba, y * w * 4, w * 4);
            }
        Chunk(ms, "IDAT", data.ToArray());
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    static void Chunk(Stream s, string type, byte[] body)
    {
        var head = new byte[8];
        BE(head, 0, (uint)body.Length);
        Encoding.ASCII.GetBytes(type, 0, 4, head, 4);
        s.Write(head);
        s.Write(body);
        uint c = 0xFFFFFFFF;
        for (int i = 4; i < 8; i++) c = Crc[(c ^ head[i]) & 0xFF] ^ (c >> 8);
        foreach (var b in body) c = Crc[(c ^ b) & 0xFF] ^ (c >> 8);
        var crc = new byte[4];
        BE(crc, 0, ~c);
        s.Write(crc);
    }

    static void BE(byte[] b, int at, uint v) { b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v; }
}
