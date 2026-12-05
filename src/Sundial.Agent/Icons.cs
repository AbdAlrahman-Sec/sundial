using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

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

        var (packageName, logo) = FromPackage(exePath);
        if (packageName != null) name = packageName;

        string? icon = null;
        try
        {
            var png = ExtractPng(exePath) ?? (logo != null ? File.ReadAllBytes(logo) : null);
            if (png != null)
            {
                icon = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(exePath.ToLowerInvariant())))[..16] + ".png";
                File.WriteAllBytes(Path.Combine(iconDir, icon), png);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { icon = null; } // no icon is fine; the UI falls back to letters
        return (name, icon);
    }

    // Packaged apps (Store apps like WhatsApp, Windows' own SystemApps like SearchHost): the exe often has no
    // description or icon; the package manifest, in the exe's folder or a few levels up, has both.
    static (string? Name, string? Logo) FromPackage(string exePath)
    {
        var root = Path.GetDirectoryName(exePath);
        for (int up = 0; root != null && up < 4 && !File.Exists(Path.Combine(root, "AppxManifest.xml")); up++)
            root = Path.GetDirectoryName(root);
        if (root == null || !File.Exists(Path.Combine(root, "AppxManifest.xml"))) return (null, null);
        try
        {
            var doc = XDocument.Load(Path.Combine(root, "AppxManifest.xml"));
            XElement? First(XContainer c, string local) => c.Descendants().FirstOrDefault(e => e.Name.LocalName == local);
            var rel = Path.GetRelativePath(root, exePath);
            var apps = doc.Descendants().Where(e => e.Name.LocalName == "Application").ToList();
            var app = apps.FirstOrDefault(a => string.Equals((string?)a.Attribute("Executable"), rel, StringComparison.OrdinalIgnoreCase)) ?? apps.FirstOrDefault();
            var visual = app == null ? null : First(app, "VisualElements");
            var props = First(doc, "Properties");
            // The full package name (Name_Version_Arch__PublisherId) is needed to look up ms-resource strings.
            // SystemApps folders are named Name_PublisherId only, so build it from the manifest.
            var identity = First(doc, "Identity");
            var id = (string?)identity?.Attribute("Name");
            var package = $"{id}_{(string?)identity?.Attribute("Version")}_{(string?)identity?.Attribute("ProcessorArchitecture") ?? "neutral"}__{Path.GetFileName(root).Split('_')[^1]}";

            var name = Text((string?)visual?.Attribute("DisplayName"), package, id) ?? Text(props == null ? null : First(props, "DisplayName")?.Value, package, id);
            var logoRel = (string?)visual?.Attribute("Square44x44Logo") ?? (props == null ? null : First(props, "Logo")?.Value);
            return (name, logoRel == null ? null : BestLogo(Path.Combine(root, logoRel)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException) { return (null, null); }
    }

    // Plain text, or an "ms-resource:" reference looked up in the package's resources.
    static string? Text(string? value, string package, string? id)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return value;
        var key = value["ms-resource:".Length..].TrimStart('/');
        var buf = stackalloc char[512];
        foreach (var uri in new[] { $"ms-resource://{id}/resources/{key}", $"ms-resource://{id}/{key}", value })
            if (Native.SHLoadIndirectString($"@{{{package}?{uri}}}", buf, 512, 0) == 0)
                return new string(buf);
        return null;
    }

    // A manifest names "Assets\AppList.png"; the files on disk are variants like AppList.targetsize-64_altform-unplated.png.
    static string? BestLogo(string logoPath)
    {
        var dir = Path.GetDirectoryName(logoPath);
        if (dir == null || !Directory.Exists(dir)) return null;
        var pick = PickLogo(Directory.GetFiles(dir, "*.png").Select(Path.GetFileName)!, Path.GetFileNameWithoutExtension(logoPath));
        return pick == null ? null : Path.Combine(dir, pick);
    }

    // Prefers the plain (unplated) logo closest to 64 px; skips high-contrast and light-theme variants.
    public static string? PickLogo(IEnumerable<string> files, string baseName) => files
        .Where(f => f.Equals(baseName + ".png", StringComparison.OrdinalIgnoreCase) || f.StartsWith(baseName + ".", StringComparison.OrdinalIgnoreCase))
        .Where(f => !f.Contains("contrast", StringComparison.OrdinalIgnoreCase) && !f.Contains("lightunplated", StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(f =>
        {
            var m = System.Text.RegularExpressions.Regex.Match(f, @"(targetsize|scale)-(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            double size = !m.Success ? 44 : m.Groups[1].Value.Equals("scale", StringComparison.OrdinalIgnoreCase) ? 44 * int.Parse(m.Groups[2].Value) / 100.0 : int.Parse(m.Groups[2].Value);
            return (f.Contains("unplated", StringComparison.OrdinalIgnoreCase) ? 1000 : 0) - Math.Abs(size - 64);
        })
        .FirstOrDefault();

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
