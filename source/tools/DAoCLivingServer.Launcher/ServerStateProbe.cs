namespace DAoCLivingServer.Launcher;

/// <summary>
/// #1117 (rc.6): whether this game's server is fully stopped took a loopback connect (up to 150 ms,
/// <see cref="ServerPortProbe"/>) and a process list, and Settings and its bot-goals panel each ran it on the UI thread every
/// 2 s. One shared probe now runs the check on a worker thread: callers that only show state read <see cref="Cached"/>
/// (the last answer, refreshed in the background when it is older than they allow); an action that needs a fresh answer
/// awaits <see cref="RefreshAsync"/>. Concurrent refreshes share one check.
/// </summary>
internal sealed class ServerStateProbe
{
    private readonly Func<bool> _stopped;
    private readonly Func<DateTime> _utcNow;
    private readonly object _gate = new();
    private Task<bool>? _running;
    private bool? _lastStopped;
    private DateTime _lastUtc;

    /// <param name="stopped">The slow check (port and process list): true when the server is fully stopped. Runs on a worker
    /// thread; an exception counts as "not stopped".</param>
    public ServerStateProbe(Func<bool> stopped, Func<DateTime>? utcNow = null)
    {
        _stopped = stopped;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>The launcher's probe (set by the main window), for controls that show whether the server is stopped.</summary>
    public static ServerStateProbe? Shared { get; set; }

    /// <summary>How many checks ran (tests).</summary>
    public int Checks { get; private set; }

    /// <summary>The last answer (null before the first check) and when it was taken.</summary>
    public (bool? Stopped, DateTime Utc) Last
    {
        get { lock (_gate) return (_lastStopped, _lastUtc); }
    }

    /// <summary>Runs the check on a worker thread, or joins the one already running.</summary>
    public Task<bool> RefreshAsync()
    {
        lock (_gate)
        {
            if (_running is { IsCompleted: false }) return _running;
            return _running = Task.Run(() =>
            {
                bool stopped;
                try { stopped = _stopped(); }
                catch (Exception) { stopped = false; }
                lock (_gate)
                {
                    Checks++;
                    _lastStopped = stopped;
                    _lastUtc = _utcNow();
                }
                return stopped;
            });
        }
    }

    /// <summary>
    /// The last answer without waiting; when it is older than <paramref name="maxAge"/> (or there is none yet) a fresh check
    /// starts in the background for the next call. Null before the first check finishes.
    /// </summary>
    public bool? Cached(TimeSpan maxAge)
    {
        (bool? stopped, DateTime utc) = Last;
        if (stopped == null || _utcNow() - utc > maxAge) _ = RefreshAsync();
        return stopped;
    }
}
