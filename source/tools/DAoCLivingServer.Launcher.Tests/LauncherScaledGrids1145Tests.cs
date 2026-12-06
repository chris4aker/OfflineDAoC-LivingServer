using System.Reflection;
using NUnit.Framework;
using DAoCLivingServer.Launcher;

/// <summary>
/// #1145 (rc.7, owner's PC, Windows display scaling above 100%, 2026-12-05): the roster's Activity column showed as a
/// few-pixel sliver between Task left and State, no column was hidden, Gender and Personality had cut headings and Guild ran
/// off the right edge behind a sideways scroll bar. LauncherWindowSizeTests run at a scale of 1 (CI's 96 DPI), where the fit
/// holds. These build the real launcher at a layout scale of 1.5 and 2 (UiScale.TextFactor through its private setter; CI's
/// small screen would cap it, so UiScale.TestWorkingArea stands in a 4K work area) and host it as LauncherWindowSizeTests
/// does, at the launcher's minimum and normal sizes at that scale and maximized on a 4K screen: the roster shows Activity at
/// or above its scaled minimum, and every launcher grid's shown columns fit the grid without a sideways scroll.
/// </summary>
[TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
public sealed class LauncherScaledGrids1145Tests
{
    private static readonly Assembly Launcher = Assembly.Load("DAoCLivingServer");
    private static readonly Type Main = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
    private static readonly BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly PropertyInfo TextFactor =
        typeof(UiScale).GetProperty("TextFactor", BindingFlags.Static | BindingFlags.NonPublic)!;

    /// <summary>Each scale at the launcher's minimum and normal window (scaled), and maximized on a 4K screen.</summary>
    public static IEnumerable<object[]> Cases()
    {
        foreach (float scale in new[] { 1.5f, 2f })
        {
            yield return [scale, "minimum", (int)(LauncherSizes.Minimum.Width * scale), (int)(LauncherSizes.Minimum.Height * scale)];
            yield return [scale, "normal", (int)(LauncherSizes.Default.Width * scale), (int)(LauncherSizes.Default.Height * scale)];
            yield return [scale, "maximized 4K", 3840, 2100];
        }
    }

    [TestCaseSource(nameof(Cases))]
    public void RosterShowsActivityAndFitsTheGridWhenScaled(float scale, string window, int width, int height)
    {
        WithScaledLauncher(scale, width, height, (root, form, factor) =>
        {
            var grid = (DataGridView)Main.GetField("_grid", Hidden)!.GetValue(form)!;
            ShowTabOf(grid, root);
            string where = $"the roster, {window} window {width}x{height} at scale {factor:0.##}";
            DataGridViewColumn activity = grid.Columns["Activity"]!;
            Assert.That(activity.Visible, Is.True, $"{where}: Activity is shown; {Describe(grid)}");
            Assert.That(activity.MinimumWidth, Is.GreaterThanOrEqualTo((int)Math.Round(220 * factor)),
                $"{where}: Activity's minimum is 220 px scaled; {Describe(grid)}");
            Assert.That(activity.Width, Is.GreaterThanOrEqualTo(activity.MinimumWidth), $"{where}: Activity keeps its minimum; {Describe(grid)}");
            foreach (string column in new[] { "Name", "ClassName", "Level", "TaskRemaining" })
                Assert.That(grid.Columns[column]!.Visible, Is.True, $"{where}: {column} is shown");
            AssertFits(grid, where);
        });
    }

    [TestCaseSource(nameof(Cases))]
    public void EveryOtherGridFitsWhenScaled(float scale, string window, int width, int height)
    {
        WithScaledLauncher(scale, width, height, (root, form, factor) =>
        {
            foreach (string name in new[] { "_rvrGrid", "battlegrounds", "_auctionGrid" })
            {
                DataGridView grid = Grid(form, name);
                ShowTabOf(grid, root);
                string where = $"{name}, {window} window {width}x{height} at scale {factor:0.##}";
                Assert.That(grid.Visible, Is.True, $"{where} is shown");
                foreach (DataGridViewColumn column in grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible))
                {
                    Font font = column.HeaderCell.Style.Font ?? grid.ColumnHeadersDefaultCellStyle.Font ?? grid.Font;
                    int heading = TextRenderer.MeasureText(column.HeaderText, font).Width;
                    Assert.That(column.Width, Is.GreaterThanOrEqualTo(heading), $"{where}: '{column.HeaderText}' shows its heading; {Describe(grid)}");
                }
                AssertFits(grid, where);
            }
        });
    }

    // TEMPORARY diagnostic (#1145): the real form, shown, its grid's state at each step.
    [TestCase(1.5f, false)]
    [TestCase(2f, false)]
    [TestCase(1.5f, true)]
    public void Diag1145RealForm(float scale, bool rows)
    {
        float before = UiScale.TextFactor;
        var log = new System.Text.StringBuilder();
        try
        {
            UiScale.TestWorkingArea = new Rectangle(0, 0, 3840, 2160);
            TextFactor.SetValue(null, scale);
            using var form = (Form)Activator.CreateInstance(Main)!;
            var grid = (DataGridView)Main.GetField("_grid", Hidden)!.GetValue(form)!;
            void Note(string step) => log.AppendLine($"[{step}] form {form.Size} grid {grid.Size} handle {grid.IsHandleCreated} vis {grid.Visible}: {Describe(grid)}");
            Note("ctor");
            grid.Resize += (_, _) => Note("resize");
            grid.ColumnWidthChanged += (_, e) => { if (e.Column.Name == "Activity") log.AppendLine($"  activity width -> {e.Column.Width} (min {e.Column.MinimumWidth})"); };
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-20_000, -20_000);
            form.ShowInTaskbar = false;
            form.Show();
            Note("shown");
            if (rows)
            {
                var list = (System.Collections.IList)Main.GetField("_bots", Hidden)!.GetValue(form)!;
                Type type = Main.GetNestedType("BotRow", BindingFlags.NonPublic)!;
                ConstructorInfo ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
                for (int i = 0; i < 60; i++)
                    list.Add(ctor.Invoke(ctor.GetParameters().Select(p => p.Name switch
                    {
                        "BotId" => (object?)(long)i, "Name" => $"Bot{i:00}", "Realm" => "Albion", "Level" => 50, "IsOnline" => true,
                        _ => p.ParameterType == typeof(string) ? "some long activity text here" : p.ParameterType == typeof(bool) ? false
                            : p.ParameterType == typeof(int) ? 0 : p.ParameterType.IsValueType && Nullable.GetUnderlyingType(p.ParameterType) == null
                                ? Activator.CreateInstance(p.ParameterType) : null,
                    }).ToArray()));
                Main.GetMethod("ApplyFilter", Hidden, Type.EmptyTypes)!.Invoke(form, null);
                Note("rows");
            }
            form.PerformLayout();
            Note("layout");
            TestContext.Out.WriteLine(log.ToString());
            DataGridViewColumn activity = grid.Columns["Activity"]!;
            int total = grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).Sum(c => c.Width);
            Assert.That(activity.Visible && activity.Width >= (int)Math.Round(220 * scale) && total <= grid.ClientSize.Width
                && !grid.Controls.OfType<HScrollBar>().Any(b => b.Visible), Is.True, log.ToString());
            Assert.Fail("DIAG PASS " + log);
        }
        finally
        {
            TextFactor.SetValue(null, before);
            UiScale.TestWorkingArea = null;
        }
    }

    private static void AssertFits(DataGridView grid, string where)
    {
        int total = grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).Sum(c => c.Width);
        Assert.That(total, Is.LessThanOrEqualTo(grid.ClientSize.Width),
            $"{where}: the shown columns ({total} px) fit the grid ({grid.ClientSize.Width} px); {Describe(grid)}");
        Assert.That(grid.Controls.OfType<HScrollBar>().Any(bar => bar.Visible), Is.False, $"{where}: no sideways scroll bar; {Describe(grid)}");
    }

    private static string Describe(DataGridView grid) =>
        string.Join(", ", grid.Columns.Cast<DataGridViewColumn>().Select(c =>
            $"{c.HeaderText}={(c.Visible ? c.Width.ToString() : "hidden")}/{c.MinimumWidth}{(c.AutoSizeMode == DataGridViewAutoSizeColumnMode.Fill ? " fill" : "")}"))
        + $"; client {grid.ClientSize.Width}";

    private static DataGridView Grid(Form form, string name)
    {
        if (name != "battlegrounds")
            return (DataGridView)Main.GetField(name, Hidden)!.GetValue(form)!;
        object panel = Main.GetField("_battlegroundsPanel", Hidden)!.GetValue(form)!;
        return (DataGridView)panel.GetType().GetField("_grid", Hidden)!.GetValue(panel)!;
    }

    private static void ShowTabOf(Control control, Control root)
    {
        for (Control? parent = control; parent != null; parent = parent.Parent)
            if (parent is TabPage page && page.Parent is TabControl tabs)
                tabs.SelectedTab = page;
        LayoutAll(root);
    }

    /// <summary>
    /// The launcher built at <paramref name="scale"/> (UiScale.Apply runs in its constructor) and its controls hosted on a
    /// panel of the size under test, as LauncherWindowSizeTests.WithLauncher does. The check gets the factor in effect.
    /// </summary>
    private static void WithScaledLauncher(float scale, int width, int height, Action<Control, Form, float> check)
    {
        float before = UiScale.TextFactor;
        try
        {
            UiScale.TestWorkingArea = new Rectangle(0, 0, 3840, 2160);
            TextFactor.SetValue(null, scale);
            using var host = new Form
            {
                ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20_000, -20_000),
                ClientSize = new Size(200, 200), FormBorderStyle = FormBorderStyle.None,
            };
            using var form = (Form)Activator.CreateInstance(Main)!;
            float factor = UiScale.Factor(form);
            Assert.That(factor, Is.EqualTo(scale).Within(0.01f), "the launcher is built at the scale under test");
            var root = new Panel { Location = Point.Empty, Size = new Size(width, height), Padding = form.Padding, BackColor = form.BackColor };
            host.Controls.Add(root);
            Control[] controls = form.Controls.Cast<Control>().ToArray();
            root.SuspendLayout();
            root.Controls.AddRange(controls);
            root.ResumeLayout(true);
            host.Show();
            LayoutAll(root);
            Assert.That(root.ClientSize, Is.EqualTo(new Size(width, height)), "the launcher's client area has the size under test");
            check(root, form, factor);
        }
        finally
        {
            TextFactor.SetValue(null, before);
            UiScale.TestWorkingArea = null;
        }
    }

    private static void LayoutAll(Control root)
    {
        root.PerformLayout();
        foreach (Control child in root.Controls)
            LayoutAll(child);
    }
}
