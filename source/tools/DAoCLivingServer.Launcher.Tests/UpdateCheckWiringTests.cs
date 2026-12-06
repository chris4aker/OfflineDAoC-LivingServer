#nullable enable
using System.Reflection;
using NUnit.Framework;
using DAoCLivingServer.Updates;

namespace DAoCLivingServer.Launcher.Tests;

/// <summary>
/// Issue #795, review on #796: the launcher's own "Check for updates" path, not only the notice text. An asked check that
/// finds nothing opens the answer box (a recorder here, in place of the MessageBox); the automatic check at start-up
/// stays silent. Putting back the old status-line-only calls in MainForm.CheckForUpdatesAsync fails these tests.
/// GitHub is FakeReleaseWeb; nothing touches the network or the real game folder.
/// </summary>
[TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
public class UpdateCheckWiringTests
{
    private static readonly Type Main = Assembly.Load("DAoCLivingServer").GetType("DAoCLivingServer.Launcher.MainForm")!;
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    private string _game = "";
    private Form? _form;
    private readonly List<UpdateCheckNotice> _shown = [];

    [SetUp]
    public void SetUp()
    {
        if (LauncherBuild.Version == null)
            Assert.Ignore("This build has no Living Server name, so the launcher has no update check.");
        _shown.Clear(); // NUnit keeps one fixture instance for all its tests: a box from the last test isn't this one's
        _game = UpdateFixtures.TempFolder();
        _form = (Form)Activator.CreateInstance(Main)!;
        _ = _form.Handle; // the box opens only on a live window
        Main.GetField("_noticeBox", Hidden)!.SetValue(_form, (Action<IWin32Window, UpdateCheckNotice>)((_, notice) => _shown.Add(notice)));
    }

    [TearDown]
    public void TearDown()
    {
        _form?.Dispose();
        if (_game.Length > 0)
            Directory.Delete(_game, true);
    }

    private void UseGitHub(FakeReleaseWeb web) =>
        Main.GetField("_updater", Hidden)!.SetValue(_form, new LauncherUpdater(_game, web));

    private void Check(bool asked)
    {
        var task = (Task)Main.GetMethod("CheckForUpdatesAsync", Hidden)!.Invoke(_form, [asked])!;
        // The check awaits Task.Run; its continuation comes back through this thread's message queue.
        DateTime until = DateTime.UtcNow.AddSeconds(20);
        while (!task.IsCompleted && DateTime.UtcNow < until)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        Assert.That(task.IsCompleted, Is.True, "the update check finished");
        task.GetAwaiter().GetResult();
    }

    private string Status => ((Label)Main.GetField("_updateStatus", Hidden)!.GetValue(_form)!).Text;

    [Test]
    public void AnAskedCheckWithNothingNewerOpensTheAnswerBox()
    {
        UseGitHub(new FakeReleaseWeb { Json = UpdateFixtures.ReleaseJson("v1.0.0", [1]) });
        Check(asked: true);
        Assert.That(_shown, Has.Count.EqualTo(1), "clicking Check for updates answers with a box (#795)");
        Assert.That(_shown[0].IsProblem, Is.False);
        Assert.That(_shown[0].Text, Does.StartWith("No newer version was found"));
        Assert.That(Status, Is.EqualTo(_shown[0].StatusLine), "the status line says the same");
    }

    [Test]
    public void AnAskedCheckWithNoAnswerFromGitHubOpensAWarning()
    {
        UseGitHub(new FakeReleaseWeb { GetFails = new HttpRequestException("No such host is known.") });
        Check(asked: true);
        Assert.That(_shown, Has.Count.EqualTo(1), "a failed asked check answers with a box too");
        Assert.That(_shown[0].IsProblem, Is.True);
        Assert.That(_shown[0].Text, Does.StartWith("Couldn't get an answer from GitHub: No such host is known."));
    }

    [Test]
    public void TheAutomaticCheckAtStartUpStaysSilent()
    {
        var web = new FakeReleaseWeb { Json = UpdateFixtures.ReleaseJson("v1.0.0", [1]) };
        UseGitHub(web);
        Check(asked: false);
        Assert.That(web.GetCalls, Is.EqualTo(1), "the automatic check did ask GitHub");
        Assert.That(_shown, Is.Empty, "no box opens unless the player asked");
    }
}
