using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using NUnit.Framework;

/// <summary>
/// #1115 and #1117 (rc.6, 2026-12-04): the launcher hosted at the window sizes players use, as in LauncherWindowSizeTests.
/// - #1115: every shown column of Active Population, Active RvR, Battlegrounds and the Exchange is at least its heading's
///   measured width (plus room for the sort arrow on a sortable column), and each grid fits without a sideways scroll; a
///   refresh keeps the selected row of Active RvR and the Exchange; Active RvR's Zone, Formation, Phase and Task left widen
///   with the window.
/// - #1117: Active Groups builds no cards while hidden, builds them when shown, reuses unchanged cards, keeps its scroll
///   position and its window-handle count across refreshes; rvr-world.json is not read while no tab shows it.
/// These use reflection on the launcher's private fields, so they also run (and fail) against the code before the fix.
/// </summary>
[TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
public sealed class LauncherGridsLayoutTests
{
    private static readonly Assembly Launcher = Assembly.Load("DAoCLivingServer");
    private static readonly Type Main = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
    private static readonly BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>The sort arrow's least room beside a heading (WinForms draws a 9 px arrow with margins).</summary>
    private const int SortArrow = 16;

    private static object Field(Form form, string name) => Main.GetField(name, Hidden)!.GetValue(form)!;
    private static void Call(Form form, string method) => Main.GetMethod(method, Hidden, Type.EmptyTypes)!.Invoke(form, null);

    private static DataGridView Grid(Form form, string name) => name == "battlegrounds"
        ? (DataGridView)Field(form, "_battlegroundsPanel").GetType().GetField("_grid", Hidden)!.GetValue(Field(form, "_battlegroundsPanel"))!
        : (DataGridView)Field(form, name);

    [TestCaseSource(typeof(LauncherSizes), nameof(LauncherSizes.Small))]
    [TestCase(1920, 1040)]
    public void EveryShownColumnIsAtLeastItsHeadingAndTheGridsFit(int width, int height)
    {
        WithLauncher(width, height, (root, form) =>
        {
            foreach (string name in new[] { "_grid", "_rvrGrid", "battlegrounds", "_auctionGrid" })
            {
                DataGridView grid = Grid(form, name);
                ShowTabOf(grid, root);
                string where = $"{name} at {width}x{height}";
                Assert.That(grid.Visible, Is.True, $"{where} is shown");
                DataGridViewColumn[] shown = grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).ToArray();
                Assert.That(shown, Is.Not.Empty, where);
                foreach (DataGridViewColumn column in shown)
                {
                    Font font = column.HeaderCell.Style.Font ?? grid.ColumnHeadersDefaultCellStyle.Font ?? grid.Font;
                    int heading = TextRenderer.MeasureText(column.HeaderText, font).Width
                        + (column.SortMode == DataGridViewColumnSortMode.NotSortable ? 0 : SortArrow);
                    Assert.That(column.Width, Is.GreaterThanOrEqualTo(heading),
                        $"{where}: '{column.HeaderText}' is {column.Width} px, its heading needs {heading} px");
                }
                int total = shown.Sum(c => c.Width);
                Assert.That(total, Is.LessThanOrEqualTo(grid.ClientSize.Width),
                    $"{where}: the shown columns ({total} px) fit the grid ({grid.ClientSize.Width} px) without a sideways scroll");
                Assert.That(grid.Controls.OfType<HScrollBar>().Any(bar => bar.Visible), Is.False, $"{where} has no sideways scroll bar; " +
                    string.Join(", ", grid.Columns.Cast<DataGridViewColumn>().Select(c => $"{c.HeaderText}={(c.Visible ? c.Width : 0)}/{c.MinimumWidth}")) +
                    $"; client {grid.ClientSize.Width}, display {grid.DisplayRectangle.Width}");
            }
            DataGridView exchange = Grid(form, "_auctionGrid");
            Assert.That(exchange.Columns["ItemName"]?.Width ?? exchange.Columns.Cast<DataGridViewColumn>().First(c => c.DataPropertyName == "ItemName").Width,
                Is.GreaterThanOrEqualTo(180), "the Exchange's Item column has room for a name");
            if (width >= 1920)
            {
                // The four columns that were fixed at 85-100 px widen with a maximized window.
                DataGridView rvr = Grid(form, "_rvrGrid");
                int Width(string property) => rvr.Columns.Cast<DataGridViewColumn>().First(c => c.DataPropertyName == property).Width;
                Assert.That(Width("ZoneName"), Is.GreaterThan(100));
                Assert.That(Width("RvrFormation"), Is.GreaterThan(100));
                Assert.That(Width("ObjectivePhase"), Is.GreaterThan(85));
                Assert.That(Width("TaskRemaining"), Is.GreaterThan(90));
            }
        });
    }

    [Test]
    public void ActiveRvrKeepsTheSelectedBotAcrossARefresh()
    {
        WithLauncher(LauncherSizes.Default.Width, LauncherSizes.Default.Height, (root, form) =>
        {
            var grid = (DataGridView)Field(form, "_rvrGrid");
            ShowTabOf(grid, root);
            SetBots(form, Enumerable.Range(1, 40).Select(i => Bot(i, $"Rider{i:00}")));
            Call(form, "RenderActiveRvr");
            grid.CurrentCell = grid.Rows[25].Cells[0];
            string chosen = BotName(grid.CurrentRow!.DataBoundItem!);
            // The next snapshot: new row objects, and a bot that sorts first.
            SetBots(form, Enumerable.Range(1, 40).Select(i => Bot(i, $"Rider{i:00}")).Append(Bot(99, "Aaron")));
            Call(form, "RenderActiveRvr");
            Assert.That(BotName(grid.CurrentRow!.DataBoundItem!), Is.EqualTo(chosen), "the selected bot stays selected");
        });
    }

    [Test]
    public void TheExchangeKeepsTheSelectedListingHidesExpiredOnesAndSaysHowMany()
    {
        WithLauncher(LauncherSizes.Default.Width, LauncherSizes.Default.Height, (root, form) =>
        {
            var grid = (DataGridView)Field(form, "_auctionGrid");
            ShowTabOf(grid, root);
            var auctions = (IList)Field(form, "_auctions");
            void Load(int extra)
            {
                auctions.Clear();
                for (int i = 0; i < extra; i++) auctions.Add(Auction($"Aardvark hide {i}", "A", expired: false));
                for (int i = 1; i <= 30; i++) auctions.Add(Auction($"Sword {i:00}", "Smith", expired: false));
                for (int i = 1; i <= 7; i++) auctions.Add(Auction($"Old cloak {i}", "Tailor", expired: true));
            }
            Load(0);
            Call(form, "ApplyAuctionFilter");
            Assert.That(grid.Rows.Count, Is.EqualTo(30), "expired listings are hidden");
            Assert.That(DescendantTexts(root).Any(text => text.Contains("7 expired listings hidden")), Is.True, "the note says how many");
            grid.CurrentCell = grid.Rows[20].Cells[0];
            object chosen = grid.CurrentRow!.DataBoundItem!;
            Load(3);
            Call(form, "ApplyAuctionFilter");
            Assert.That(Prop(grid.CurrentRow!.DataBoundItem!, "ItemName"), Is.EqualTo(Prop(chosen, "ItemName")), "the selected listing stays selected");
        });
    }

    [Test]
    public void ActiveGroupsBuildsNothingWhileHiddenAndReusesItsCards()
    {
        WithLauncher(LauncherSizes.Default.Width, LauncherSizes.Default.Height, (root, form) =>
        {
            var panel = (FlowLayoutPanel)Field(form, "_groupsPanel");
            Assert.That(panel.Visible, Is.False, "Active Population is the first tab: Active Groups is hidden");
            SetGroups(form, 30);
            Call(form, "RenderActiveGroups");
            Assert.That(panel.Controls.Count, Is.Zero, "no group card is built while the tab is hidden");

            ShowTabOf(panel, root);
            Call(form, "RenderActiveGroups");
            Assert.That(panel.Controls.Count, Is.EqualTo(30), "showing the tab builds the cards");
            Control first = panel.Controls[0], last = panel.Controls[29];

            panel.AutoScrollPosition = new Point(0, 2000);
            int scrolled = -panel.AutoScrollPosition.Y;
            Assert.That(scrolled, Is.GreaterThan(0), "the panel scrolls");
            int handles = UserObjects();
            for (int refresh = 0; refresh < 5; refresh++)
            {
                SetGroups(form, 30);
                Call(form, "RenderActiveGroups");
            }
            Assert.That(panel.Controls[0], Is.SameAs(first), "an unchanged group keeps its card");
            Assert.That(panel.Controls[29], Is.SameAs(last), "an unchanged group keeps its card");
            Assert.That(-panel.AutoScrollPosition.Y, Is.EqualTo(scrolled), "a refresh keeps the scroll position");
            Assert.That(UserObjects(), Is.LessThanOrEqualTo(handles + 5), "refreshes don't add window handles");

            // A changed group of the same shape keeps its card, and the card shows the new text.
            SetGroups(form, 30, status: "Riding to the Frontier");
            Call(form, "RenderActiveGroups");
            Assert.That(panel.Controls[0], Is.SameAs(first), "a group with a new status keeps its card");
            Assert.That(DescendantTexts(panel.Controls[0]).Any(text => text.Contains("Riding to the Frontier")), Is.True,
                "the reused card shows the group's new status");
            Assert.That(DescendantTexts(panel.Controls[0]).Any(text => text.Contains("\nFighting")), Is.False, "the old status is gone");
        });
    }

    [Test]
    public void TheRvrSnapshotIsNotReadWhileNoTabShowsIt()
    {
        WithLauncher(LauncherSizes.Default.Width, LauncherSizes.Default.Height, (root, form) =>
        {
            FieldInfo next = Main.GetField("_nextRvrSnapshotRefreshUtc", Hidden)!;
            next.SetValue(form, DateTime.MinValue);
            Call(form, "RefreshRvrSnapshotIfDue");
            Assert.That(next.GetValue(form), Is.EqualTo(DateTime.MinValue), "Active Population is shown: rvr-world.json is not read");
            ShowTabOf((Control)Field(form, "_rvrGrid"), root);
            Call(form, "RefreshRvrSnapshotIfDue");
            Assert.That((DateTime)next.GetValue(form)!, Is.GreaterThan(DateTime.UtcNow), "Active RvR is shown: the read is scheduled");
        });
    }

    // ---- helpers ----

    private static object Bot(long id, string name)
    {
        Type type = Main.GetNestedType("BotRow", BindingFlags.NonPublic)!;
        ConstructorInfo ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        object?[] args = ctor.GetParameters().Select(p => p.Name switch
        {
            "BotId" => (object?)id,
            "Name" => name,
            "Realm" => "Albion",
            "Level" => 50,
            "IsOnline" => true,
            "ObjectiveKind" => "RvR",
            _ => p.ParameterType == typeof(string) ? "" : p.ParameterType == typeof(bool) ? false
                : p.ParameterType == typeof(int) ? 0 : p.ParameterType.IsValueType && Nullable.GetUnderlyingType(p.ParameterType) == null
                    ? Activator.CreateInstance(p.ParameterType) : null,
        }).ToArray();
        return ctor.Invoke(args);
    }

    private static object Member(string group, int i)
    {
        object bot = Bot(1000 + i, $"{group}-member{i}");
        return bot;
    }

    private static void SetBots(Form form, IEnumerable<object> bots)
    {
        var list = (IList)Field(form, "_bots");
        list.Clear();
        foreach (object bot in bots) list.Add(bot);
    }

    private static void SetGroups(Form form, int count, string status = "Fighting")
    {
        Type groupType = Main.GetNestedType("GroupRow", BindingFlags.NonPublic)!;
        Type botType = Main.GetNestedType("BotRow", BindingFlags.NonPublic)!;
        var list = (IList)Field(form, "_groups");
        list.Clear();
        for (int g = 0; g < count; g++)
        {
            var members = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(botType))!;
            for (int m = 0; m < 4; m++) members.Add(Member($"g{g:00}", m));
            list.Add(Activator.CreateInstance(groupType, $"group-{g:00}", "Albion", "Hunting", "Camp", status,
                $"g{g:00}-member0", "Cotswold", $"g{g:00}-member1", members)!);
        }
    }

    private static object Auction(string item, string seller, bool expired)
    {
        Type type = Main.GetNestedType("AuctionRow", BindingFlags.NonPublic)!;
        ConstructorInfo ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        object?[] values = [item, seller, 10, 1, "Fixed price", "1s", 100L, expired ? "Expired - removing" : "23h 00m", "Albion", expired];
        return ctor.Invoke(values.Take(ctor.GetParameters().Length).ToArray());
    }

    private static string BotName(object row) => (string)Prop(row, "Name");
    private static object Prop(object row, string name) => row.GetType().GetProperty(name)!.GetValue(row)!;

    private static IEnumerable<string> DescendantTexts(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child.Text ?? "";
            foreach (string text in DescendantTexts(child)) yield return text;
        }
    }

    /// <summary>Selects every tab page that holds <paramref name="control"/>, then lays the launcher out again.</summary>
    private static void ShowTabOf(Control control, Control root)
    {
        for (Control? parent = control; parent != null; parent = parent.Parent)
            if (parent is TabPage page && page.Parent is TabControl tabs)
                tabs.SelectedTab = page;
        LayoutAll(root);
    }

    [DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr process, int flags);

    private static int UserObjects() => GetGuiResources(System.Diagnostics.Process.GetCurrentProcess().Handle, 1);

    private static void WithLauncher(int width, int height, Action<Control, Form> check)
    {
        // As LauncherWindowSizeTests: the launcher's controls on a plain panel of the size under test (Windows caps a form at
        // the screen size); the message loop is never pumped, so the Shown handler (database reads, timers) never runs.
        using var host = new Form
        {
            ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20_000, -20_000),
            ClientSize = new Size(200, 200), FormBorderStyle = FormBorderStyle.None,
        };
        using var form = (Form)Activator.CreateInstance(Main)!;
        var root = new Panel { Location = Point.Empty, Size = new Size(width, height), Padding = form.Padding, BackColor = form.BackColor };
        host.Controls.Add(root);
        Control[] controls = form.Controls.Cast<Control>().ToArray();
        root.SuspendLayout();
        root.Controls.AddRange(controls);
        root.ResumeLayout(true);
        host.Show();
        LayoutAll(root);
        check(root, form);
    }

    private static void LayoutAll(Control root)
    {
        root.PerformLayout();
        foreach (Control child in root.Controls)
            LayoutAll(child);
    }
}
