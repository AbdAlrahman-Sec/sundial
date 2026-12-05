namespace Sundial.Agent;

// Run with: Sundial.Agent.exe --selftest   (exit code 0 = all good)
internal static class SelfTest
{
    public static int Run()
    {
        var tmp = Directory.CreateTempSubdirectory("sundial-selftest-").FullName;
        try
        {
            var t0 = new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);
            DateTime At(int min) => t0.AddMinutes(min);

            var tr = new Tracker();
            tr.Focus("a", At(0));
            tr.Focus("b", At(10));
            var s = tr.Drain(At(15));
            Check(s.SequenceEqual([new Session("a", At(0), At(10)), new Session("b", At(10), At(15))]), "app switch");

            // Last input at 9:20, noticed at 9:25, back at 9:40: the 20 idle minutes are not counted.
            tr.GoAway(At(20), At(25));
            tr.Focus("c", At(30)); // switching while away is remembered but not counted
            tr.ComeBack(At(40));
            s = tr.Drain(At(45));
            Check(s.SequenceEqual([new Session("b", At(15), At(20)), new Session("c", At(40), At(45))]), "idle");

            tr.SetPaused(true, At(50));
            tr.Focus("d", At(55));
            s = tr.Drain(At(60));
            Check(s.SequenceEqual([new Session("c", At(45), At(50))]), "pause");

            using (var st = new Store(Path.Combine(tmp, "t.db"), p => (p, null)))
            {
                st.Save([new Session("a", At(0), At(1))]);
                st.Save([new Session("a", At(1), At(2)), new Session("b", At(2), At(3))]);
                Check(st.SessionCount() == 2, "store merges a session split across flushes");
            }

            var png = Png.Encode(1, 1, [255, 0, 0, 255]);
            Check(png.AsSpan(png.Length - 4).SequenceEqual(new byte[] { 0xAE, 0x42, 0x60, 0x82 }), "png crc");

            var (name, icon) = Icons.Describe(@"C:\Windows\System32\notepad.exe", tmp);
            Check(icon != null && File.ReadAllBytes(Path.Combine(tmp, icon)).AsSpan(1, 3).SequenceEqual("PNG"u8), "notepad icon");
            Check(name.Length > 0, "notepad name");

            Console.WriteLine($"selftest ok ({name}, {icon})");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("selftest FAILED: " + e.Message);
            return 1;
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(tmp, true); } catch (IOException) { }
        }
    }

    static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
    }
}
