using System.Reflection;
using NUnit.Framework;

/// <summary>
/// #1119 (seen in rc.6; owner decision B, 2026-12-04: keep the header's look, fix only the clipping). At 960 wide the title
/// column was about 618 px while the subtitle needed about 760 and the update strip ended near 840, so "Offer test builds" was
/// cut and the update status had no width at all (hiding "Updated to..." and "Couldn't reach GitHub..."). These tests lay
/// the real launcher out as LauncherWindowSizeTests does and check that the title, the subtitle, the version and every part
/// of the update strip lie wholly inside every control that holds them, with the status always given room.
/// </summary>
[TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
public sealed class LauncherHeaderFitTests
{
    private static readonly Assembly Launcher = Assembly.Load("DAoCLivingServer");
    private static readonly BindingFlags HiddenInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly string[] HeaderParts =
        ["_titleLabel", "_subtitleLabel", "_versionLabel", "_checkUpdatesLink", "_autoUpdateCheck", "_testBuildsCheck", "_updateStatus"];

    // The minimum window, the normal one, the minimum capped by a 1080p screen at 125%, and maximized on a 1080p screen.
    [TestCaseSource(typeof(LauncherSizes), nameof(LauncherSizes.Small))]
    [TestCase(1920, 1040)]
    public void TitleSubtitleAndUpdateStripFitTheHeader(int width, int height)
    {
        WithLauncher(width, height, (root, form, type) =>
        {
            string size = $"{width}x{height}";
            foreach (string field in HeaderParts)
            {
                var control = (Control)type.GetField(field, HiddenInstance)!.GetValue(form)!;
                Assert.That(control.Parent, Is.Not.Null, $"{field} is in the header at {size}");
                Assert.That(control.Visible, Is.True, $"{field} is shown at {size}");
                Assert.That(control.Width, Is.GreaterThan(0), $"{field} has a width at {size}");
                Assert.That(control.Height, Is.GreaterThan(0), $"{field} has a height at {size}");
                if (control.AutoSize)
                    Assert.That(control.Size, Is.EqualTo(control.GetPreferredSize(Size.Empty)), $"{field} is shown whole at {size}");
                AssertInsideEveryParent(root, control, field, size);
            }
            var status = (Control)type.GetField("_updateStatus", HiddenInstance)!.GetValue(form)!;
            Assert.That(status.Width, Is.GreaterThanOrEqualTo(260), $"the update status has room for its message at {size}");

            // No two parts overlap.
            var parts = HeaderParts.Select(field => (Control)type.GetField(field, HiddenInstance)!.GetValue(form)!).ToList();
            for (int i = 0; i < parts.Count; i++)
                for (int j = i + 1; j < parts.Count; j++)
                    Assert.That(OnScreen(parts[i]).IntersectsWith(OnScreen(parts[j])), Is.False,
                        $"At {size} {Describe(parts[i])} overlaps {Describe(parts[j])}");
        });
    }

    /// <summary>Where the window is wide the header keeps its look: its normal height, the strip beside the version.</summary>
    [Test]
    public void AWideWindowKeepsTheHeaderAsItWas()
    {
        WithLauncher(1920, 1040, (_, form, type) =>
        {
            var row = (RowStyle)type.GetField("_headerRow", HiddenInstance)!.GetValue(form)!;
            var version = (Control)type.GetField("_versionLabel", HiddenInstance)!.GetValue(form)!;
            var title = (Control)type.GetField("_titleLabel", HiddenInstance)!.GetValue(form)!;
            Assert.That(row.Height, Is.EqualTo(132f), $"the header row keeps its height (title {Describe(title)}, version {Describe(version)}, panel {version.Parent!.ClientSize})");
            Assert.That(title.Font.Size, Is.EqualTo(28f), "the title keeps its size");
            foreach (string field in new[] { "_checkUpdatesLink", "_autoUpdateCheck", "_testBuildsCheck", "_updateStatus" })
            {
                var part = (Control)type.GetField(field, HiddenInstance)!.GetValue(form)!;
                Point inPanel = version.Parent!.PointToClient(part.PointToScreen(Point.Empty));
                Assert.That(inPanel.X, Is.GreaterThan(version.Right), field + " is beside the version");
                Assert.That(inPanel.Y, Is.LessThan(version.Bottom), field + " is on the version's line");
            }
        });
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
        var root = new Panel { Location = Point.Empty, Size = new Size(width, height), Padding = form.Padding, BackColor = form.BackColor };
        host.Controls.Add(root);
        Control[] controls = form.Controls.Cast<Control>().ToArray();
        root.SuspendLayout();
        root.Controls.AddRange(controls);
        root.ResumeLayout(true);
        host.Show();
        LayoutAll(root);
        LayoutAll(root);
        Assert.That(root.ClientSize, Is.EqualTo(new Size(width, height)), "the launcher's client area has the size under test");
        check(root, form, type);
    }

    private static void AssertInsideEveryParent(Control root, Control control, string name, string size)
    {
        Rectangle screen = control.RectangleToScreen(control.ClientRectangle);
        for (Control parent = control.Parent; parent != null && parent != root.Parent; parent = parent.Parent)
        {
            Rectangle inParent = parent.RectangleToClient(screen);
            Assert.That(parent.ClientRectangle.Contains(inParent), Is.True,
                $"At {size} {name} ({inParent}) is cut off by {Describe(parent)} ({parent.ClientRectangle})");
        }
    }

    private static Rectangle OnScreen(Control control) => control.RectangleToScreen(control.ClientRectangle);

    private static string Describe(Control control) =>
        $"{control.GetType().Name}{(string.IsNullOrEmpty(control.Text) ? "" : $" '{control.Text}'")} at {control.Bounds}";

    private static void LayoutAll(Control root)
    {
        root.PerformLayout();
        foreach (Control child in root.Controls)
            LayoutAll(child);
    }
}
