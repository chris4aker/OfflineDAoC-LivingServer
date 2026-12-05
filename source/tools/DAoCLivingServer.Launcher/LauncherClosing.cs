namespace DAoCLivingServer.Launcher;

/// <summary>
/// #1122: what closing the launcher asks, and what it then does. Closing used to leave a running server behind with no
/// console (a reopened launcher could only force-close it) and drop unsaved Settings edits without a word. Now a running
/// server is stopped cleanly, left running on purpose, or the close is cancelled; unsaved Settings edits are saved,
/// discarded or the close is cancelled. Pure, so the decisions are tested without a window.
/// </summary>
public static class LauncherClosing
{
    public enum Question { RunningServer, UnsavedSettings, UnsavedSettingsServerRunning }

    public enum Answer { Yes, No, Cancel }

    /// <summary>What to do: close or not, and first stop the server and/or save the Settings edits (in that order: the
    /// settings can only be saved once the server has stopped).</summary>
    public sealed record Plan(bool Close, bool StopServer, bool SaveSettings);

    public static readonly Plan Stay = new(false, false, false);

    public enum Immediately { Ask, Close, CloseAskingServerToStop, Stay }

    /// <summary>
    /// Before any question: an already decided close closes; Windows shutting down (or Task Manager) closes at once, asking
    /// the server to stop cleanly, even while a stop-then-close is under way (the reason is checked before that); a second
    /// close while the launcher is stopping the server to close is ignored; otherwise ask.
    /// </summary>
    public static Immediately Immediate(CloseReason reason, bool closeConfirmed, bool closeInProgress)
    {
        if (closeConfirmed) return Immediately.Close;
        if (reason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing) return Immediately.CloseAskingServerToStop;
        return closeInProgress ? Immediately.Stay : Immediately.Ask;
    }

    /// <summary>
    /// The next question to ask, given what was answered so far, or null when everything is answered. The server comes
    /// first, because Settings can only be saved with the server stopped: with the server left running, unsaved edits can
    /// only be discarded (or the close cancelled).
    /// </summary>
    public static Question? Next(bool serverRunning, bool unsavedSettings, Answer? server, Answer? settings)
    {
        if (server == Answer.Cancel || settings == Answer.Cancel) return null;
        if (serverRunning && server is null) return Question.RunningServer;
        if (unsavedSettings && settings is null)
            return serverRunning && server == Answer.No ? Question.UnsavedSettingsServerRunning : Question.UnsavedSettings;
        return null;
    }

    /// <summary>The plan once every question is answered.</summary>
    public static Plan Decide(bool serverRunning, bool unsavedSettings, Answer? server, Answer? settings)
    {
        if (server == Answer.Cancel || settings == Answer.Cancel) return Stay;
        if (Next(serverRunning, unsavedSettings, server, settings) is not null) return Stay;
        bool stop = serverRunning && server == Answer.Yes;
        // "No" to the server-running settings question means discard (its only other choice is cancel).
        bool save = unsavedSettings && settings == Answer.Yes && (!serverRunning || stop);
        return new Plan(true, stop, save);
    }

    /// <summary>Each question's title, text and buttons (Yes / No / Cancel, or OK / Cancel for the discard-only question).</summary>
    public static (string Title, string Text, MessageBoxButtons Buttons) Prompt(Question question) => question switch
    {
        Question.RunningServer => ("The server is running",
            "The game server is still running.\n\nYes: stop the server (it saves the world and shuts down cleanly), then close.\n" +
            "No: leave the server running and close. Reopen the launcher to stop it later.\nCancel: keep the launcher open.",
            MessageBoxButtons.YesNoCancel),
        Question.UnsavedSettings => ("Unsaved settings",
            "You have Settings edits that are not saved.\n\nYes: save them, then close.\nNo: discard them and close.\nCancel: keep the launcher open.",
            MessageBoxButtons.YesNoCancel),
        _ => ("Unsaved settings",
            "You have Settings edits that are not saved, and they can only be saved while the server is stopped.\n\n" +
            "OK: discard them and close (the server keeps running).\nCancel: keep the launcher open.",
            MessageBoxButtons.OKCancel),
    };

    /// <summary>A dialog's result as an answer (OK, on the discard-only question, is "No": discard).</summary>
    public static Answer FromDialog(DialogResult result) => result switch
    {
        DialogResult.Yes => Answer.Yes,
        DialogResult.No or DialogResult.OK => Answer.No,
        _ => Answer.Cancel,
    };

    /// <summary>The update install closes the launcher: unsaved Settings edits are saved (Yes), discarded (No) or the install
    /// waits (Cancel). The server is already stopped there (the update refuses to install while it runs).</summary>
    public static (string Title, string Text) UpdatePrompt => ("Unsaved settings",
        "You have Settings edits that are not saved. The launcher closes to install the update.\n\n" +
        "Yes: save them, then install.\nNo: discard them and install.\nCancel: don't install now (the download is kept).");
}
