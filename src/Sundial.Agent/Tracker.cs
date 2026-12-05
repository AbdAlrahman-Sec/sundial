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
