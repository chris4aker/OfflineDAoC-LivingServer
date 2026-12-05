using System.Reflection;
using NUnit.Framework;
using DAoCLivingServer.Launcher;

/// <summary>
/// #1119 (owner, 2026-12-04, after a windowed check showed tab bodies of about 150 px: Realm Events one row per grid, Settings
/// two settings): at the launcher's minimum size every tab body shows about ten grid rows (the roster, Active RvR, the
/// Exchange), at least five in each of Realm Events' two grids, and at least four settings. Laid out as
/// LauncherWindowSizeTests does, each tab opened as a click would, the rows counted from each grid's own height.
/// </summary>
[TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
public sealed class LauncherMinimumSizeTests
{
    private static readonly Assembly Launcher = Assembly.Load("DAoCLivingServer");
    private static readonly BindingFlags HiddenInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static readonly (string Field, string Name, int Rows)[] Grids =
    [
        ("_grid", "the roster", 10),
        ("_rvrGrid", "Active RvR", 10),
        ("_auctionGrid", "the Exchange", 10),
        ("_rvrObjectivesGrid", "Realm Events (events)", 5),
        ("_eventMembers", "Realm Events (members)", 5),
    ];

    [Test]
    public void EveryTabShowsEnoughRowsAtTheMinimumSize()
    {
        Size minimum = MainForm.MinimumWindowSize;
        Assert.That(MainForm.DefaultWindowSize.Height, Is.GreaterThanOrEqualTo(minimum.Height), "the normal window is no smaller");
        Assert.That(MainForm.DefaultWindowSize.Width, Is.GreaterThanOrEqualTo(minimum.Width));
        WithLauncher(minimum.Width, minimum.Height, (root, form, type) =>
        {
            var shown = new List<string>();
            var short_ = new List<string>();
            foreach (var (field, name, rows) in Grids)
            {
                var grid = (DataGridView)type.GetField(field, HiddenInstance)!.GetValue(form)!;
                Open(grid);
                LayoutAll(root);
                Assert.That(grid.Visible, Is.True, name + " is shown");
                int header = grid.ColumnHeadersVisible ? grid.ColumnHeadersHeight : 0;
                int visible = Math.Max(0, grid.DisplayRectangle.Height - header) / Math.Max(1, grid.RowTemplate.Height);
                shown.Add($"{name}: {visible} rows ({grid.Height} px)");
                if (visible < rows) short_.Add($"{name} shows {visible} rows, wants {rows}");
            }

            var settings = (SettingsControl)type.GetField("_settings", HiddenInstance)!.GetValue(form)!;
            Open(settings);
            // The first section with its more settings open, so it has more rows than the page can show.
            settings.ShowSection(LauncherSettingsCatalog.Sections[0].Id);
            settings.ShowMore(true);
            LayoutAll(root);
            Rectangle page = settings.Page.ClientRectangle;
            int whole = settings.ShownRows.Count(row => row.Top >= page.Top && row.Bottom <= page.Bottom);
            shown.Add($"Settings: {whole} rows ({page.Height} px; row heights {string.Join(",", settings.ShownRows.Select(row => row.Height))})");
            if (whole < 4) short_.Add($"Settings shows {whole} whole settings, wants 4");

            Assert.That(short_, Is.Empty, $"At the minimum size {minimum.Width}x{minimum.Height}: " + string.Join("; ", shown));
        });
    }

    /// <summary>Opens the tab (and every tab around it) that holds the control, as a click on each would.</summary>
    private static void Open(Control control)
    {
        var pages = new List<TabPage>();
        for (Control? c = control; c != null; c = c.Parent)
            if (c is TabPage page) pages.Add(page);
        pages.Reverse();
        foreach (TabPage page in pages)
            if (page.Parent is TabControl tabs) tabs.SelectedTab = page;
    }

    private static void WithLauncher(int width, int height, Action<Control, Form, Type> check)
    {
        Type type = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        // As LauncherWindowSizeTests: the launcher's controls are moved onto a plain panel of the size under test (a Form is
        // capped at the machine's screen size); the message loop is never pumped.
        using var host = new Form
        {
            ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20_000, -20_000),
            ClientSize = new Size(200, 200), FormBorderStyle = FormBorderStyle.None,
        };
        using var form = (Form)Activator.CreateInstance(type)!;
        // The window's client area at that window size (less the frame and title bar).
        Size client = new(width - (form.Width - form.ClientSize.Width), height - (form.Height - form.ClientSize.Height));
        var root = new Panel { Location = Point.Empty, Size = client, Padding = form.Padding, BackColor = form.BackColor };
        host.Controls.Add(root);
        Control[] controls = form.Controls.Cast<Control>().ToArray();
        root.SuspendLayout();
        root.Controls.AddRange(controls);
        root.ResumeLayout(true);
        host.Show();
        LayoutAll(root);
        LayoutAll(root);
        check(root, form, type);
    }

    private static void LayoutAll(Control root)
    {
        root.PerformLayout();
        foreach (Control child in root.Controls)
            LayoutAll(child);
    }
}
