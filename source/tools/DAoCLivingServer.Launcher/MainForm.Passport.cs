// Character passport (docs/CHARACTER-PASSPORT.md): the launcher's entry to the passport window. Kept apart from
// MainForm.cs so the hosting work can change that file without touching this one.
namespace DAoCLivingServer.Launcher;

internal sealed partial class MainForm
{
    private PassportForm? _passportForm;

    /// <summary>#1126: a passport transfer is running, so START SERVER waits (the server and a transfer must not write one database).</summary>
    private bool PassportJobRunning => _passportForm is { IsDisposed: false, JobRunning: true };

    private Button PassportButton()
    {
        Button button = ActionButton("CHARACTER PASSPORT…", DaocTheme.Gold);
        button.Dock = DockStyle.Fill;
        button.Margin = new Padding(0);
        SetTip(button, "Take one of your characters to a friend's world and bring it home again.");
        button.Click += (_, _) =>
        {
            if (_passportForm == null || _passportForm.IsDisposed)
            {
                _passportForm = new PassportForm(_root, PortableCredentials.ReadOrCreate(_root).Account,
                    () => IsServerRunning() || ServerProcessPresent());
                _passportForm.Show(this);
            }
            else
            {
                _passportForm.WindowState = FormWindowState.Normal;
                _passportForm.Activate();
            }
        };
        return button;
    }
}
