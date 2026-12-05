using System.Reflection;
using NUnit.Framework;
using DAoCLivingServer.Launcher;

/// <summary>
/// #1119 / #1121 review: the header (MainForm.LayoutTitle) and the Settings rows (with the Bot goals table) lay themselves out
/// in scaled pixels and fonts, so they must not run before UiScale.Apply, or Apply would scale them a second time (a header
/// of 132·f² px, a title of 28·f² pt). The launcher is built with a larger text size (UiScale.TextFactor set through its
/// private setter; Apply then caps it to what this machine's screen allows, so the factor in effect is reported) and laid
/// out wide: the header keeps 132·f px and a 28·f pt title, and every Settings row and the goals table fit the page.
/// </summary>
[TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
public sealed class LauncherScaleOrderTests
{
    private static readonly Assembly Launcher = Assembly.Load("DAoCLivingServer");
    private static readonly BindingFlags HiddenInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly PropertyInfo TextFactor =
        typeof(UiScale).GetProperty("TextFactor", BindingFlags.Static | BindingFlags.NonPublic)!;

    [TestCase(1.25f)]
    [TestCase(1.5f)]
    public void NothingIsScaledTwice(float requested)
    {
        float before = UiScale.TextFactor;
        try
        {
            TextFactor.SetValue(null, requested);
            Type type = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
            using var form = (Form)Activator.CreateInstance(type)!;
            float factor = UiScale.TextFactor; // after Apply's cap to this screen
            Assume.That(factor, Is.GreaterThan(1.01f), $"this screen caps the text size to {factor}: nothing is scaled here");
            string where = $"text size {requested} (in effect {factor:0.###})";

            using var host = new Form
            {
                ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20_000, -20_000),
                ClientSize = new Size(200, 200), FormBorderStyle = FormBorderStyle.None,
            };
            var root = new Panel
            {
                Location = Point.Empty, Size = new Size((int)(1920 * factor), (int)(1040 * factor)), Padding = form.Padding, BackColor = form.BackColor,
            };
            host.Controls.Add(root);
            Control[] controls = form.Controls.Cast<Control>().ToArray();
            root.SuspendLayout();
            root.Controls.AddRange(controls);
            root.ResumeLayout(true);
            host.Show();
            LayoutAll(root);
            LayoutAll(root);

            var row = (RowStyle)type.GetField("_headerRow", HiddenInstance)!.GetValue(form)!;
            var title = (Label)type.GetField("_titleLabel", HiddenInstance)!.GetValue(form)!;
            Assert.That(row.Height, Is.EqualTo((float)UiScale.Px(title, 132)).Within(1f), $"the header row is 132 px scaled once at {where}");
            Assert.That(title.Font.Size, Is.EqualTo(28f * factor).Within(0.01f), $"the title is 28 pt scaled once at {where}");

            var settings = (SettingsControl)type.GetField("_settings", HiddenInstance)!.GetValue(form)!;
            for (Control? c = settings; c != null; c = c.Parent)
                if (c is TabPage page && page.Parent is TabControl tabs) tabs.SelectedTab = page;
            settings.ShowSection("pop");
            LayoutAll(root);
            int width = settings.Page.ClientSize.Width;
            foreach (Control shown in settings.ShownRows)
                Assert.That(shown.Right, Is.LessThanOrEqualTo(width), $"'{shown.AccessibleName}' fits the page at {where}");
            TableLayoutPanel table = settings.Goals.Table;
            float columns = table.ColumnStyles.Cast<ColumnStyle>().Sum(column => column.Width);
            Assert.That(columns, Is.LessThanOrEqualTo(settings.Goals.FittedWidth), $"the goals columns fit their row at {where}");
            Assert.That(settings.Goals.FittedWidth, Is.LessThanOrEqualTo(width), $"the goals table fits the page at {where}");
        }
        finally { TextFactor.SetValue(null, before); }
    }

    private static void LayoutAll(Control root)
    {
        root.PerformLayout();
        foreach (Control child in root.Controls)
            LayoutAll(child);
    }
}
