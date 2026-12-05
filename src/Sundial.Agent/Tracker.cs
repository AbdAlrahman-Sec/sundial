namespace Sundial.Agent;

public readonly record struct Session(string App, DateTime Start, DateTime End);

// Pure session logic, no Win32: turns "app X came to front", "user went idle", "pause" into time ranges.
public sealed class Tracker
{
    static readonly TimeSpan MinSession = TimeSpan.FromSeconds(1);

    readonly List<Session> _done = new();
    string? _app;
    DateTime _start;
    bool _paused, _away;

    public string? CurrentApp => _app;
    public bool Paused => _paused;
    public bool Away => _away;

    public void Focus(string? app, DateTime now)
    {
        if (app == _app) return;
        Close(now);
        _app = app;
    }

    // since = when input actually stopped, so the idle stretch itself is not counted.
    public void GoAway(DateTime since, DateTime now)
    {
        if (_away) return;
        Close(since < _start ? _start : since);
        _away = true;
        _start = now;
    }

    public void ComeBack(DateTime now)
    {
        if (!_away) return;
        _away = false;
        _start = now;
    }

    public void SetPaused(bool paused, DateTime now)
    {
        if (paused == _paused) return;
        Close(now);
        _paused = paused;
    }

    // Time for `app` not yet handed out by Drain: finished sessions plus the one running now.
    public TimeSpan UnsavedFor(string app, DateTime now)
    {
        var t = TimeSpan.Zero;
        foreach (var s in _done) if (string.Equals(s.App, app, StringComparison.OrdinalIgnoreCase)) t += s.End - s.Start;
        if (string.Equals(_app, app, StringComparison.OrdinalIgnoreCase) && !_paused && !_away && now > _start) t += now - _start;
        return t;
    }

    // Closes the running session at `now` (it restarts immediately) and hands back everything finished.
    public List<Session> Drain(DateTime now)
    {
        Close(now);
        var result = new List<Session>(_done);
        _done.Clear();
        return result;
    }

    void Close(DateTime end)
    {
        if (_app != null && !_paused && !_away && end - _start >= MinSession)
            _done.Add(new Session(_app, _start, end));
        _start = end;
    }
}
