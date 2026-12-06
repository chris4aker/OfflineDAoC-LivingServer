#nullable enable
using System.Reflection;
using NUnit.Framework;
using DAoCLivingServer.Launcher;

namespace DAoCLivingServer.Launcher.Tests;

/// <summary>
/// #1126: About, Join Friend and Host for Friends are scaled by UiScale like the other windows (a Dpi auto-scale without
/// AutoScaleDimensions scaled nothing, so the text clipped at 150% and more); START SERVER waits for a passport job; a typed
/// NumericUpDown value commits at once; the passport's failure line promises nothing.
/// </summary>
[TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
public sealed class LauncherDialogs1126Tests
{
    private static readonly Assembly Launcher = Assembly.Load("DAoCLivingServer");
    private static readonly BindingFlags HiddenInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly PropertyInfo TextFactor =
        typeof(UiScale).GetProperty("TextFactor", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (Control nested in Descendants(child))
                yield return nested;
        }
    }

    private static Form Make(string name, string runtime) => name switch
    {
        "About" => new AboutForm(),
        "Join" => (Form)Activator.CreateInstance(Launcher.GetType("DAoCLivingServer.Launcher.JoinFriendForm")!, runtime)!,
        _ => (Form)Activator.CreateInstance(Launcher.GetType("DAoCLivingServer.Launcher.HostForFriendsForm")!, runtime,
            (Func<bool>)(() => false), (Action)(() => { }), (Func<Task>)(() => Task.CompletedTask))!,
    };

    [TestCase("About")]
    [TestCase("Join")]
    [TestCase("Host")]
    public void TheDialogIsBuiltInBasePixelsAndScaledByUiScale(string dialog)
    {
        string runtime = Path.Combine(Path.GetTempPath(), "odc-dialog1126-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runtime);
        float before = UiScale.TextFactor;
        try
        {
            using (Form plain = Make(dialog, runtime))
                Assert.That(plain.AutoScaleMode, Is.EqualTo(AutoScaleMode.None), "scaled by UiScale, not by an unconfigured Dpi mode");

            TextFactor.SetValue(null, 1.5f);
            using Form form = Make(dialog, runtime);
            float factor = UiScale.TextFactor; // after Apply's cap to this screen
            // No Assume: when the screen caps the text size to 1 the same checks hold with factor 1, so they always run.

            Label heading = Descendants(form).OfType<Label>().Where(label => label.Font.Bold).OrderByDescending(label => label.Font.Size).First();
            float baseSize = dialog == "About" ? 12f : 18f;
            Assert.That(heading.Font.Size, Is.EqualTo(baseSize * factor).Within(0.01f), "the heading's font is scaled once");

            var layout = Descendants(form).OfType<TableLayoutPanel>().First();
            RowStyle firstAbsolute = layout.RowStyles.Cast<RowStyle>().First(row => row.SizeType == SizeType.Absolute || row.SizeType == SizeType.AutoSize);
            if (firstAbsolute.SizeType == SizeType.Absolute)
                Assert.That(firstAbsolute.Height, Is.EqualTo((dialog == "About" ? 0f : 38f) * UiScale.Factor(form)).Within(1.5f), "absolute rows are scaled once");
        }
        finally
        {
            TextFactor.SetValue(null, before);
            Directory.Delete(runtime, true);
        }
    }

    [Test]
    public void AStartedPassportJobIsSeenByTheMainWindow()
    {
        Type type = Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!;
        using var main = (Form)Activator.CreateInstance(type)!;
        PropertyInfo running = type.GetProperty("PassportJobRunning", HiddenInstance)!;
        Assert.That((bool)running.GetValue(main)!, Is.False, "no passport window");

        using var passport = new PassportForm(Path.GetTempPath(), "account", () => false);
        type.GetField("_passportForm", HiddenInstance)!.SetValue(main, passport);
        Assert.That((bool)running.GetValue(main)!, Is.False, "an idle passport window does not block START SERVER");
        typeof(PassportForm).GetField("_jobs", HiddenInstance)!.SetValue(passport, 1);
        Assert.That(passport.JobRunning, Is.True);
        Assert.That((bool)running.GetValue(main)!, Is.True, "a running transfer makes START SERVER wait");
    }

    [Test]
    public void ThePassportFailureLinePromisesNothingAboutTheData()
    {
        string line = PassportForm.UnexpectedFailure(new IOException("disk is full"));
        Assert.That(line, Does.Contain("disk is full"));
        Assert.That(line, Does.Not.Contain("nothing was lost").IgnoreCase);
    }

    [Test]
    public void AClientThatCannotStartIsExplainedInPlainWords()
    {
        string text = MainFormClientText(new UnauthorizedAccessException("Access to the path 'user.dat' is denied."));
        Assert.That(text, Does.Contain("user.dat").And.Contain("account.txt"));
    }

    private static string MainFormClientText(Exception ex) =>
        (string)Launcher.GetType("DAoCLivingServer.Launcher.MainForm")!
            .GetMethod("ClientStartFailureText", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [ex])!;

    [TestCase("42", 0, 0, 100, true)]
    [TestCase("", 0, 0, 100, false)]
    [TestCase("-", 0, 0, 100, false)]
    [TestCase("101", 0, 0, 100, false)]
    [TestCase("5.5", 0, 0, 100, false)]
    [TestCase("0.25", 2, 0, 100, true)]
    public void OnlyACompleteInRangeNumberCountsAsTyped(string text, int places, int min, int max, bool expected)
    {
        using var box = new NumericUpDown { DecimalPlaces = places, Minimum = min, Maximum = max };
        Assert.That(DaocTheme.TryTypedValue(text, box, out _), Is.EqualTo(expected));
    }

    [Test]
    public void ATypedNumberRaisesValueChangedBeforeTheFocusLeaves()
    {
        using var box = new NumericUpDown { Minimum = 0, Maximum = 100 };
        DaocTheme.StyleNumber(box);
        DaocTheme.StyleNumber(box); // wired once
        int changes = 0;
        box.ValueChanged += (_, _) => changes++;

        box.Controls.OfType<TextBox>().First().Text = "42";

        Assert.That(box.Value, Is.EqualTo(42m));
        Assert.That(changes, Is.EqualTo(1));
    }

    [Test]
    public void ADecimalBoxCanBeTypedDigitByDigit()
    {
        using var box = new NumericUpDown { Minimum = 0, Maximum = 10, DecimalPlaces = 2, Value = 2m };
        DaocTheme.StyleNumber(box);
        TextBox edit = box.Controls.OfType<TextBox>().First();

        edit.Text = "1";
        Assert.That(edit.Text, Is.EqualTo("1"), "the typed text is left alone, so the next key still lands where it should");
        edit.Text = "1.";
        Assert.That(edit.Text, Is.EqualTo("1."));
        edit.Text = "1.5";
        Assert.That(edit.Text, Is.EqualTo("1.5"));

        Assert.That(DaocTheme.TryTypedValue(edit.Text, box, out decimal typed) && typed == 1.5m, Is.True, "the screen reads 1.5 from the text");
    }
}
