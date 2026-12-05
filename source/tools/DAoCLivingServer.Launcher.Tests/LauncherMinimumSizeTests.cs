using System.Reflection;
using NUnit.Framework;
using DAoCLivingServer.Launcher;

/// <summary>
/// #1119 (owner, 2026-12-04, after a windowed check showed tab bodies of about 150 px: Realm Events one row per grid, Settings
/// two settings): at the launcher's minimum size every tab body shows about ten grid rows (the roster, Active RvR, the
/// Exchange, Realm Events' events list, and its bots view when opened) and at least four settings (owner, #1119 A). Laid out as
/// LauncherWindowSizeTests does, each tab opened as a click would, the rows counted from each grid's own height.
/// </summary>
[TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
public sealed class LauncherMinimumSizeTests
{
    private static readonly Assembly Launcher = Assembly.Load("DAoCLivingServer");
    private static readonly BindingFlags HiddenInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    // The grid, its name, the rows it shows at the minimum size and at the screen-capped size (owner, #1119 A, 2026-12-05).
    private static readonly (string Field, string Name, int AtMinimum, int AtCapped)[] Grids =
    [
        ("_grid", "the roster", 10, 5),
        ("_rvrGrid", "Active RvR", 10, 5),
        ("_auctionGrid", "the Exchange", 10, 5),
        ("_rvrObjectivesGrid", "Realm Events (events)", 10, 6),
        ("_eventMembers", "Realm Events (bots in the event, opened)", 10, 5),
    ];

    [Test]
    public void EveryTabShowsEnoughRowsAtTheMinimumSize()
    {
        Size minimum = MainForm.MinimumWindowSize;
        Assert.That(MainForm.DefaultWindowSize.Height, Is.GreaterThanOrEqualTo(minimum.Height), "the normal window is no smaller");
        Assert.That(MainForm.DefaultWindowSize.Width, Is.GreaterThanOrEqualTo(minimum.Width));
        CountRows(minimum, capped: false, settingsRows: 4);
    }

    /// <summary>
    /// A screen smaller than the minimum (a 1080p screen at 125%: UiScale.Apply caps the window to 960x826 logical pixels):
    /// every grid still shows rows, Realm Events' events list at least six, and Settings still shows whole settings.
    /// </summary>
    [Test]
    public void EveryTabStillShowsRowsWhenTheScreenCapsTheWindow()
    {
        CountRows(LauncherSizes.Capped1080At125, capped: true, settingsRows: 2);
    }

    /// <summary>The Realm Events bots view opens in place of the events list and goes back, and every column of both stays.</summary>
    [Test]
    public void RealmEventsBotsViewOpensInPlaceAndGoesBack()
    {
        Size minimum = MainForm.MinimumWindowSize;
        WithLauncher(minimum.Width, minimum.Height, (root, form, type) =>
        {
            var main = (MainForm)form;
            var events = (DataGridView)type.GetField("_rvrObjectivesGrid", HiddenInstance)!.GetValue(form)!;
            var members = (DataGridView)type.GetField("_eventMembers", HiddenInstance)!.GetValue(form)!;
            Open(events);
            LayoutAll(root);
            Assert.That((events.Visible, members.Visible, main.EventMembersShown), Is.EqualTo((true, false, false)));
            int eventColumns = events.Columns.Count, memberColumns = members.Columns.Count;
            main.ShowEventMembers(true);
            LayoutAll(root);
            Assert.That((events.Visible, members.Visible, main.EventMembersShown), Is.EqualTo((false, true, true)), "the bots view replaces the list");
            Assert.That(members.Height, Is.EqualTo(events.Parent!.ClientSize.Height), "the bots view has the list's full height");
            var toggle = (Button)type.GetField("_eventBotsButton", HiddenInstance)!.GetValue(form)!;
            Assert.That(toggle.Text, Does.Contain("BACK TO EVENTS"), "a clear way back");
            foreach (string field in new[] { "_eventStart", "_eventReset", "_eventStop", "_eventBotsButton" })
                Assert.That(((Control)type.GetField(field, HiddenInstance)!.GetValue(form)!).Visible, Is.True, field + " is in reach with the bots open");
            main.ShowEventMembers(false);
            LayoutAll(root);
            Assert.That((events.Visible, members.Visible), Is.EqualTo((true, false)), "back to the events");
            Assert.That((events.Columns.Count, members.Columns.Count), Is.EqualTo((eventColumns, memberColumns)), "no column removed");
            Assert.That(memberColumns, Is.EqualTo(8), "Name, Realm, Group, Zone, X, Y, Z and Current activity");
        });
    }

    /// <summary>Esc, Enter, a double-click and the button open and close the bots view, and its hint follows the selected event (#1121 review).</summary>
    [Test]
    public void RealmEventsBotsViewKeysClicksAndHintWork()
    {
        Size minimum = MainForm.MinimumWindowSize;
        WithLauncher(minimum.Width, minimum.Height, (root, form, type) =>
        {
            var main = (MainForm)form;
            var events = (DataGridView)type.GetField("_rvrObjectivesGrid", HiddenInstance)!.GetValue(form)!;
            var hint = (Label)type.GetField("_eventHint", HiddenInstance)!.GetValue(form)!;
            var toggle = (Button)type.GetField("_eventBotsButton", HiddenInstance)!.GetValue(form)!;
            Type objective = type.GetNestedType("RvrObjective", BindingFlags.NonPublic)!;
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(objective))!;
            foreach (string name in new[] { "Alpha keep", "Beta keep" })
                list.Add(Activator.CreateInstance(objective, "Keep", name, "Albion", "Held", "Somewhere", "", "", name[..1], 0L, false, 0L, "")!);
            events.DataSource = list;
            Open(events);
            LayoutAll(root);
            events.CurrentCell = events.Rows[0].Cells[0];
            Assert.That(main.EventMembersShown, Is.False);

            void Send(Control control, Keys key) =>
                typeof(Control).GetMethod("OnKeyDown", HiddenInstance)!.Invoke(control, new object[] { new KeyEventArgs(key) });
            bool Escape() => (bool)typeof(Form).GetMethod("ProcessCmdKey", HiddenInstance)!.Invoke(form, new object?[] { null, Keys.Escape })!;

            toggle.PerformClick();
            Assert.That(main.EventMembersShown, Is.True, "the button opens the bots");
            Assert.That(hint.Text, Does.StartWith("Bots in Alpha keep"));
            toggle.PerformClick();
            Assert.That(main.EventMembersShown, Is.False, "the same button goes back");

            Send(events, Keys.Enter);
            Assert.That(main.EventMembersShown, Is.True, "Enter opens the bots");
            Assert.That(Escape(), Is.True);
            Assert.That(main.EventMembersShown, Is.False, "Esc goes back wherever the focus is");

            typeof(DataGridView).GetMethod("OnCellDoubleClick", HiddenInstance)!.Invoke(events, new object[] { new DataGridViewCellEventArgs(0, 0) });
            Assert.That(main.EventMembersShown, Is.True, "a double-click opens the bots");
            events.CurrentCell = events.Rows[1].Cells[0];
            Assert.That(hint.Text, Does.StartWith("Bots in Beta keep"), "the hint follows the selected event while the bots are shown");
            Assert.That(Escape(), Is.True);
            Assert.That(Escape(), Is.False, "Esc is left alone on the events list");
        });
    }

    private static void CountRows(Size size, bool capped, int settingsRows)
    {
        WithLauncher(size.Width, size.Height, (root, form, type) =>
        {
            var main = (MainForm)form;
            var shown = new List<string>();
            var short_ = new List<string>();
            int morePixels = 0;
            foreach (var (field, name, atMinimum, atCapped) in Grids)
            {
                int rows = capped ? atCapped : atMinimum;
                var grid = (DataGridView)type.GetField(field, HiddenInstance)!.GetValue(form)!;
                Open(grid);
                main.ShowEventMembers(field == "_eventMembers");
                LayoutAll(root);
                Assert.That(grid.Visible, Is.True, name + " is shown");
                int header = grid.ColumnHeadersVisible ? grid.ColumnHeadersHeight : 0;
                int row = Math.Max(1, grid.RowTemplate.Height);
                int visible = Math.Max(0, grid.DisplayRectangle.Height - header) / row;
                shown.Add($"{name}: {visible} rows ({grid.Height} px)");
                if (visible < rows)
                {
                    int need = header + rows * row - grid.DisplayRectangle.Height;
                    morePixels = Math.Max(morePixels, need);
                    short_.Add($"{name} shows {visible} rows, wants {rows} ({need} px more)");
                }
            }
            main.ShowEventMembers(false);

            var settings = (SettingsControl)type.GetField("_settings", HiddenInstance)!.GetValue(form)!;
            Open(settings);
            // Settings: a section of ordinary settings (one-line switches; Bot behaviour) with its more settings open, so it has
            // more rows than the page shows. Pace and progress is reported too (its XP-range rows are taller at 960 wide).
            foreach (string section in new[] { "behave", "pace" })
            {
                settings.ShowSection(section);
                settings.ShowMore(true);
                LayoutAll(root);
                Rectangle page = settings.Page.ClientRectangle;
                var rows = settings.ShownRows.OrderBy(r => r.Top).ToList();
                int whole = rows.Count(r => r.Top >= page.Top && r.Bottom <= page.Bottom);
                shown.Add($"Settings {section}: {whole} rows ({page.Height} px; row heights {string.Join(",", rows.Select(r => r.Height))})");
                if (section == "behave" && whole < settingsRows)
                {
                    int need = rows.Count >= settingsRows ? rows[settingsRows - 1].Bottom + rows[settingsRows - 1].Margin.Bottom - page.Bottom : 0;
                    morePixels = Math.Max(morePixels, need);
                    short_.Add($"Settings shows {whole} whole settings, wants {settingsRows} ({need} px more)");
                }
            }

            Assert.That(short_, Is.Empty,
                $"At {size.Width}x{size.Height} (needs about {morePixels} px more height): " + string.Join("; ", short_) + " | " + string.Join("; ", shown));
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
