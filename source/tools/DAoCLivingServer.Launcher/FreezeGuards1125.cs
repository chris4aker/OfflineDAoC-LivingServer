using System.Data.SQLite;

namespace DAoCLivingServer.Launcher;

/// <summary>
/// #1125: helpers that keep slow work (deletes, the roster's standing read) off the UI thread and keep a button snapshot
/// from overwriting changes made while it was open.
/// </summary>
internal static class OffUiThread
{
    /// <summary>Runs <paramref name="work"/> on a thread-pool thread, never on the caller's (UI) thread.</summary>
    public static Task<T> RunAsync<T>(Func<T> work) => Task.Run(work);
}

/// <summary>Only the newest read counts: starting one cancels the one before it (a stale standing read is dropped).</summary>
internal sealed class LatestRead
{
    private CancellationTokenSource? _current;

    public CancellationToken Begin()
    {
        var next = new CancellationTokenSource();
        Retire(Interlocked.Exchange(ref _current, next));
        return next.Token;
    }

    public void Cancel() => Retire(Interlocked.Exchange(ref _current, null));

    private static void Retire(CancellationTokenSource? source)
    {
        if (source == null) return;
        source.Cancel();
        source.Dispose(); // a token already handed out stays cancelled and readable
    }
}

/// <summary>The roster detail panel's read-only friends and nemesis read (BotStanding), on a worker thread.</summary>
internal static class BotStandingReader
{
    public static Task<BotStanding.Result?> ReadAsync(string database, long botId, CancellationToken cancel) =>
        Task.Run(() => Read(database, botId, cancel), cancel);

    internal static BotStanding.Result? Read(string database, long botId, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested || !File.Exists(database)) return null;
        try
        {
            using var connection = new SQLiteConnection($"Data Source={database};Version=3;Read Only=True;Pooling=False;Default Timeout=2");
            connection.Open();
            return cancel.IsCancellationRequested ? null : BotStanding.Read(connection, botId);
        }
        catch (SQLiteException)
        {
            return null; // a busy database: friends and nemesis show "—" until the next click
        }
    }
}

/// <summary>
/// Disables a few buttons while a dashboard read runs and puts them back afterwards, except a button whose Enabled changed
/// meanwhile (something else enabled it): that one keeps its new state.
/// </summary>
internal sealed class ButtonSnapshot
{
    private readonly Dictionary<Button, bool> _before = new();
    private readonly HashSet<Button> _changedMeanwhile = new();
    private bool _restored;

    public static ButtonSnapshot CaptureAndDisable(IEnumerable<Button?> buttons)
    {
        var snapshot = new ButtonSnapshot();
        foreach (Button? button in buttons)
        {
            if (button == null || snapshot._before.ContainsKey(button)) continue;
            snapshot._before[button] = button.Enabled;
            button.Enabled = false;
            button.EnabledChanged += snapshot.OnEnabledChanged;
        }
        return snapshot;
    }

    private void OnEnabledChanged(object? sender, EventArgs e)
    {
        if (!_restored && sender is Button button) _changedMeanwhile.Add(button);
    }

    public void Restore()
    {
        _restored = true;
        foreach ((Button button, bool enabled) in _before)
        {
            button.EnabledChanged -= OnEnabledChanged;
            if (!button.IsDisposed && !_changedMeanwhile.Contains(button)) button.Enabled = enabled;
        }
    }
}
