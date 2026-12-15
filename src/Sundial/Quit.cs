using System.ComponentModel;
using System.Diagnostics;

namespace Sundial.App;

// Quitting a program from Sundial: first ask its windows to close, as if you clicked their X, so it can save or ask.
// Only when asked to does Sundial force it, which ends it outright.
public static class Quit
{
    public enum Result { Gone, StillRunning, NoWindow, Denied }

    static int Session => Process.GetCurrentProcess().SessionId;

    // Its processes in this sign-in session: services and other users' programs are left alone.
    public static Process[] Instances(string exe) =>
        Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Where(p => p.SessionId == Session && !Ended(p)).ToArray();

    // Windows can go on listing a program for a moment after it has ended, so being listed isn't proof that it runs.
    static bool Ended(Process p)
    {
        try { return p.HasExited; }
        catch (InvalidOperationException) { return true; }
        catch (Win32Exception) { return false; } // runs as administrator: can't tell, so it counts as running
    }

    // Process names running in this session, to know which programs can be quit right now.
    public static HashSet<string> Running()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int session = Session;
        foreach (var p in Process.GetProcesses())
            using (p) if (p.SessionId == session) names.Add(p.ProcessName);
        return names;
    }

    public static async Task<Result> AskAsync(string exe, TimeSpan wait)
    {
        var procs = Instances(exe);
        if (procs.Length == 0) return Result.Gone;
        bool asked = false;
        foreach (var p in procs) try { asked |= p.CloseMainWindow(); } catch (InvalidOperationException) { } // already gone
        if (!asked) return Result.NoWindow;
        return await Exited(procs, wait) ? Result.Gone : Result.StillRunning;
    }

    public static async Task<Result> ForceAsync(string exe)
    {
        var procs = Instances(exe);
        foreach (var p in procs)
            try { p.Kill(); }
            catch (InvalidOperationException) { } // already gone
            catch (Win32Exception) { return Result.Denied; } // runs as administrator
        return await Exited(procs, TimeSpan.FromSeconds(3)) ? Result.Gone : Result.StillRunning;
    }

    static async Task<bool> Exited(Process[] procs, TimeSpan within)
    {
        var until = DateTime.UtcNow + within;
        while (true)
        {
            if (procs.All(p => { try { return p.HasExited; } catch (Exception) { return true; } })) return true;
            if (DateTime.UtcNow >= until) return false;
            await Task.Delay(250);
        }
    }

    // Self-check on a throwaway copy of ping (no window, its own name): asking finds no window, forcing ends it.
    public static bool Check()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sundial-quit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, "SundialQuitTest.exe");
        try
        {
            File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe);
            using var p = Process.Start(new ProcessStartInfo(exe, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
            Thread.Sleep(500);
            bool ok = AskAsync(exe, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult() == Result.NoWindow
                      && ForceAsync(exe).GetAwaiter().GetResult() == Result.Gone && p.HasExited
                      && AskAsync(exe, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult() == Result.Gone;
            if (!p.HasExited) p.Kill();
            return ok;
        }
        finally
        {
            for (int i = 0; i < 10; i++) try { Directory.Delete(dir, true); break; } catch (IOException) { Thread.Sleep(200); } catch (UnauthorizedAccessException) { Thread.Sleep(200); }
        }
    }
}
