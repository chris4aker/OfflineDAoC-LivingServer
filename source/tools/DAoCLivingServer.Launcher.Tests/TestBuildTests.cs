#nullable enable
using System.Data.SQLite;
using System.Net;
using System.Net.Sockets;
using NUnit.Framework;
using DAoCLivingServer.Updates;

namespace DAoCLivingServer.Launcher.Tests;

// Test builds (issue #637): release candidates published as GitHub pre-releases (v1.2.3-rc.1), the launcher's
// "Offer test builds (pre-releases)" channel, and "Install into a new test folder". No test touches the network.
[TestFixture]
public class TestBuildVersionTests
{
    [TestCase("1.2.2", "1.2.3-rc.1")]
    [TestCase("1.2.3-beta", "1.2.3-rc.1")]
    [TestCase("1.2.3-beta.4", "1.2.3-rc.1")]
    [TestCase("1.2.3-rc.1", "1.2.3-rc.2")]
    [TestCase("1.2.3-rc.2", "1.2.3-rc.10")]
    [TestCase("1.2.3-rc.9", "1.2.3")]
    [TestCase("v1.2.3-rc.1", "v1.2.3")]
    [TestCase("1.2.3", "1.2.4-rc.1")]
    [TestCase("1.2.3-rc.5", "1.2.4-rc.1")]
    [TestCase("1.2.3-rc.1", "1.3")]
    public void CandidatesComeAfterTheBetasAndBeforeTheFinal(string older, string newer)
    {
        BuildVersion a = BuildVersion.Parse(older)!, b = BuildVersion.Parse(newer)!;
        Assert.That(b.IsNewerThan(a), Is.True, $"{newer} > {older}");
        Assert.That(a.IsNewerThan(b), Is.False, $"{older} < {newer}");
    }

    [Test]
    public void ACandidatesPackageIsItsFinalBuild()
    {
        BuildVersion rc = BuildVersion.Parse("v1.2.3-rc.2")!;
        Assert.That(rc.IsCandidate, Is.True);
        Assert.That(rc.Candidate, Is.EqualTo(2));
        Assert.That(rc.Name, Is.EqualTo("1.2.3-rc.2"));
        Assert.That(rc.Tag, Is.EqualTo("v1.2.3-rc.2"));
        Assert.That(rc.DisplayName, Is.EqualTo("1.2.3 test build 2"));
        Assert.That(rc.PackageBuild.Name, Is.EqualTo("1.2.3"));
        Assert.That(rc.PackageBuild.IsCandidate, Is.False);
        Assert.That(rc.SameBuildAs(BuildVersion.Parse("1.2.3")), Is.False);
        BuildVersion final = BuildVersion.Parse("1.2.3")!;
        Assert.That(final.PackageBuild, Is.SameAs(final));
        Assert.That(ReleaseInfo.PackageName(rc), Is.EqualTo("DAoC-LivingServer-1.2.3-rc.2.zip"));
    }

    [TestCase("1.2.3-rc.0")]
    [TestCase("1.2.3-rc1")]
    [TestCase("1.2.3-rc")]
    [TestCase("1.2.3-beta-rc.1")]
    [TestCase("1.2.3-rc.1-beta")]
    public void MalformedCandidateTagsAreNotBuilds(string tag) => Assert.That(BuildVersion.Parse(tag), Is.Null);
}

[TestFixture]
public class TestBuildChannelTests
{
    private string _game = "";

    [SetUp]
    public void SetUp() => _game = UpdateFixtures.TempFolder();

    [TearDown]
    public void TearDown() => Directory.Delete(_game, true);

    private static string Releases(params string[] releases) => "[" + string.Join(",", releases) + "]";

    private static string Rc(string tag, byte[]? package = null) => UpdateFixtures.ReleaseJson(tag, package ?? [1], prerelease: true);

    [Test]
    public void ThePreReleaseChannelIsOffByDefault()
    {
        Assert.That(new UpdateSettings().OfferTestBuilds, Is.False);
        Assert.That(UpdateSettings.Load(_game).OfferTestBuilds, Is.False, "no settings file");
    }

    [Test]
    public void APreReleaseIsIgnoredWithTheSwitchOff()
    {
        var web = new FakeReleaseWeb { Json = UpdateFixtures.ReleaseJson("v1.2.2", [1]), ReleasesJson = Releases(Rc("v1.2.3-rc.1")) };
        var updater = new LauncherUpdater(_game, web);
        Assert.That(updater.Check(BuildVersion.Parse("1.2.2"), true, DateTime.UtcNow, out _), Is.Null);
        Assert.That(web.ReleasesCalls, Is.EqualTo(0), "the list of releases isn't even asked for");
        ReleaseInfo rc = ReleaseInfo.Parse(Rc("v1.2.3-rc.1"))!;
        Assert.That(UpdatePolicy.ShouldOfferTest(rc, BuildVersion.Parse("1.2.2"), new UpdateSettings(), asked: true), Is.False);
        Assert.That(UpdatePolicy.ShouldOffer(rc, BuildVersion.Parse("1.2.2"), new UpdateSettings { OfferTestBuilds = true }, asked: true), Is.False,
            "the normal channel never offers a pre-release");
    }

    [Test]
    public void APreReleaseIsOfferedWithTheSwitchOn()
    {
        var web = new FakeReleaseWeb
        {
            Json = UpdateFixtures.ReleaseJson("v1.2.2", [1]),
            ReleasesJson = Releases(Rc("v1.2.3-rc.2"), Rc("v1.2.3-rc.1"), UpdateFixtures.ReleaseJson("v1.2.2", [1])),
        };
        var updater = new LauncherUpdater(_game, web);
        updater.Settings.OfferTestBuilds = true;
        ReleaseInfo? offered = updater.Check(BuildVersion.Parse("1.2.2"), true, DateTime.UtcNow, out string? problem);
        Assert.That(problem, Is.Null);
        Assert.That(offered?.TagName, Is.EqualTo("v1.2.3-rc.2"), "the newest test build");
        Assert.That(offered!.IsTestBuild, Is.True);
        Assert.That(web.ReleasesCalls, Is.EqualTo(1));
        Assert.That(File.ReadAllText(updater.Log.Path), Does.Contain("(test build)"));
    }

    [Test]
    public void TheFinalWinsOverItsCandidatesAndOlderCandidatesAreNotOffered()
    {
        var on = new UpdateSettings { OfferTestBuilds = true };
        ReleaseInfo final = ReleaseInfo.Parse(UpdateFixtures.ReleaseJson("v1.2.3", [1]))!;
        var list = new[] { ReleaseInfo.Parse(Rc("v1.2.3-rc.2"))!, ReleaseInfo.Parse(Rc("v1.2.3-rc.1"))! };
        Assert.That(UpdatePolicy.Choose(final, list, BuildVersion.Parse("1.2.3-rc.2"), on, false)?.TagName, Is.EqualTo("v1.2.3"),
            "a tester on rc.2 moves on to the final");
        Assert.That(UpdatePolicy.Choose(final, list, BuildVersion.Parse("1.2.2"), on, false)?.TagName, Is.EqualTo("v1.2.3"));
        Assert.That(UpdatePolicy.Choose(null, list, BuildVersion.Parse("1.2.3-rc.2"), on, true), Is.Null, "nothing newer than rc.2");
        Assert.That(UpdatePolicy.Choose(null, list, BuildVersion.Parse("1.2.3-rc.1"), on, true)?.TagName, Is.EqualTo("v1.2.3-rc.2"));
        Assert.That(UpdatePolicy.Choose(null, list, BuildVersion.Parse("1.2.3"), on, true), Is.Null, "the final is past its candidates");
        Assert.That(UpdatePolicy.Choose(null, list, BuildVersion.Parse("1.2.3-rc.1"), new UpdateSettings { OfferTestBuilds = true, SkippedVersion = "1.2.3-rc.2" }, false),
            Is.Null, "a skipped test build isn't offered again unless asked");
    }

    [Test]
    public void AMislabelledCandidateIsOfferedByNeitherChannel()
    {
        // An rc tag published as a full release, or a final tag published as a pre-release.
        ReleaseInfo rcAsFinal = ReleaseInfo.Parse(UpdateFixtures.ReleaseJson("v1.2.3-rc.1", [1]))!;
        ReleaseInfo finalAsPre = ReleaseInfo.Parse(UpdateFixtures.ReleaseJson("v1.2.3", [1], prerelease: true))!;
        var on = new UpdateSettings { OfferTestBuilds = true };
        BuildVersion installed = BuildVersion.Parse("1.2.2")!;
        Assert.That(UpdatePolicy.Choose(rcAsFinal, [rcAsFinal, finalAsPre], installed, on, true), Is.Null);
        Assert.That(() => ReleaseFeed.DownloadPackage(new FakeReleaseWeb(), rcAsFinal, _game, null, CancellationToken.None),
            Throws.TypeOf<PackageRefusedException>().With.Message.Contains("pre-release"));
    }

    [Test]
    public void AListThatIsntReleasesOffersNothing()
    {
        Assert.That(ReleaseInfo.ParseList("{\"message\":\"API rate limit exceeded\"}"), Is.Empty);
        Assert.That(ReleaseInfo.ParseList(""), Is.Empty);
        var web = new FakeReleaseWeb { GetFails = null, Json = "{\"message\":\"Not Found\"}", ReleasesJson = "{\"message\":\"API rate limit exceeded\"}" };
        Assert.That(ReleaseFeed.TryGetReleases(web, out string? problem), Is.Null);
        Assert.That(problem, Is.Not.Null);
    }

    [Test]
    public void ATestBuildIsDownloadedCheckedAndStagedAsItsFinalBuild()
    {
        byte[] package = UpdateFixtures.Package("1.2.3");
        ReleaseInfo release = ReleaseInfo.Parse(Rc("v1.2.3-rc.1", package))!;
        Assert.That(release.Package?.Name, Is.EqualTo("OfflineDAoC-LivingServer-1.2.3-rc.1.zip"));
        var updater = new LauncherUpdater(_game, new FakeReleaseWeb { File = package });
        PreparedUpdate prepared = updater.PrepareFromRelease(release, null, CancellationToken.None);
        Assert.That(prepared.Build.Name, Is.EqualTo("1.2.3"), "INSTALL.cmd is handed the package's build");
        Assert.That(prepared.ReleaseBuild.Name, Is.EqualTo("1.2.3-rc.1"));
        Assert.That(prepared.PackageFolder, Is.EqualTo(Path.Combine(_game, "LivingServer-1.2.3")));
        Assert.That(prepared.ZipPath, Is.EqualTo(Path.Combine(_game, "runtime", "updates", "DAoC-LivingServer-1.2.3-rc.1.zip")));
        Assert.That(prepared.GameServerSha256, Is.EqualTo(UpdateFixtures.Sha("a server build"u8.ToArray())));
    }

    [Test]
    public void ATestBuildThatDoesntMatchItsDigestIsRefused()
    {
        byte[] published = UpdateFixtures.Package("1.2.3");
        byte[] changed = UpdateFixtures.Package("1.2.3", files => files["README.txt"] = "changed"u8.ToArray());
        ReleaseInfo release = ReleaseInfo.Parse(Rc("v1.2.3-rc.1", published))!;
        var updater = new LauncherUpdater(_game, new FakeReleaseWeb { File = changed });
        Assert.That(() => updater.PrepareFromRelease(release, null, CancellationToken.None),
            Throws.TypeOf<PackageRefusedException>().With.Message.Contains("doesn't match the SHA-256"));
        Assert.That(Directory.Exists(Path.Combine(_game, "LivingServer-1.2.3")), Is.False);
        Assert.That(Directory.GetFiles(Path.Combine(_game, "runtime", "updates")), Has.None.Contains("LivingServer-"));
    }

    [Test]
    public void TheInstalledTestBuildIsKnownOnlyWhileItsServerIsInstalled()
    {
        byte[] package = UpdateFixtures.Package("1.2.3");
        var updater = new LauncherUpdater(_game, new FakeReleaseWeb { File = package });
        PreparedUpdate prepared = updater.PrepareFromRelease(ReleaseInfo.Parse(Rc("v1.2.3-rc.1", package))!, null, CancellationToken.None);
        BuildVersion launcher = BuildVersion.Parse("1.2.3")!;
        string dll = Path.Combine(_game, "runtime", "server", "GameServer.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
        updater.RecordTestBuild(prepared);
        Assert.That(updater.InstalledBuild(launcher), Is.SameAs(launcher), "no server installed yet");
        File.WriteAllBytes(dll, "a server build"u8.ToArray());
        Assert.That(updater.InstalledBuild(launcher)?.Name, Is.EqualTo("1.2.3-rc.1"));
        Assert.That(updater.InstalledBuild(BuildVersion.Parse("1.2.2"))?.Name, Is.EqualTo("1.2.2"), "another launcher build");
        File.WriteAllBytes(dll, "the final 1.2.3"u8.ToArray());
        Assert.That(updater.InstalledBuild(launcher)?.Name, Is.EqualTo("1.2.3"), "a later install makes the marker stale");
        updater.RecordTestBuild(new PreparedUpdate(launcher, "z", "p"));
        Assert.That(File.Exists(Path.Combine(updater.UpdatesFolder, LauncherUpdater.TestBuildMarker)), Is.False, "a final clears it");
    }
}

[TestFixture]
public class TestFolderInstallTests
{
    private string _root = "";
    private string _game = "";

    [SetUp]
    public void SetUp()
    {
        _root = UpdateFixtures.TempFolder();
        _game = Path.Combine(_root, "OfflineDAoC");
        Directory.CreateDirectory(_game);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_root, true);

    private void Put(string relative, string text = "x")
    {
        string path = Path.Combine(_game, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static readonly string[] Kept =
    [
        "runtime/OfflineDAoC.exe", "runtime/OfflineDAoC.dll", "runtime/server/GameServer.dll", "runtime/server/CoreServer.exe",
        "runtime/server/config/serverconfig.xml", "runtime/server/navmesh/roads.json", "runtime/client-opendaoc/app/game.dll",
        "tools/dotnet/dotnet.exe", "START OFFLINE DAOC.cmd", "new-client/godot/project.godot",
    ];

    private static readonly string[] Left =
    [
        "runtime/data/opendaoc.sqlite3.db", "runtime/data/opendaoc.sqlite3.db-wal", "runtime/data/realm-event-records.sqlite3",
        "runtime/account.txt", "runtime/logs/server-console.log", "runtime/logs/launcher-updates.log", "runtime/server/errorlog.txt",
        "runtime/server/bot-goals.json", "runtime/server/bot-world.json", "runtime/server/deployment-backups/fork-build-1/GameServer.dll",
        "runtime/backups/world.db", "runtime/progress-backups/a.db", "runtime/updates/OfflineDAoC-LivingServer-1.2.2.zip",
        "runtime/updates/update-settings.json", "runtime/server/chat.log", "runtime/server/old.bak", "runtime/server/memory-census.on", "runtime/server/gen2-collect.on",
        "runtime/client-opendaoc/app/d3d9.dll", "runtime/client-opendaoc/app/dxvk.conf", "LivingServer-1.2.2/INSTALL.cmd",
        "new-client/save/settings.cfg", "new-client/godot/dev_mode.txt", "runtime/host-for-friends.json",
        "runtime/server/before-1.2.2/GameServer.dll", "runtime/join-friend.json",
    ];

    [Test]
    public void TheCopyPlanLeavesOutThePlayedWorldAccountLogsBackupsAndRunState()
    {
        foreach (string f in Kept.Concat(Left))
            Put(f);
        List<string> plan = TestFolderInstall.CopyPlan(_game);
        Assert.That(plan, Is.EquivalentTo(Kept));
        foreach (string f in Left)
            Assert.That(TestFolderInstall.Include(f), Is.False, f);
        Assert.That(TestFolderInstall.Include(@"runtime\data\opendaoc.sqlite3.db"), Is.False, "either slash");
        Assert.That(TestFolderInstall.Include("RUNTIME/Account.txt"), Is.False, "any case");
    }

    [Test]
    public void TheTestFolderStaysBesideTheInstall()
    {
        Assert.That(TestFolderInstall.DefaultFolderName(_game), Is.EqualTo("OfflineDAoC-test"));
        Assert.That(TestFolderInstall.CheckTarget(_game, "OfflineDAoC-test", out string target), Is.Null);
        Assert.That(target, Is.EqualTo(Path.Combine(_root, "OfflineDAoC-test")));
        Assert.That(TestFolderInstall.CheckTarget(_game, Path.Combine(_root, "Other"), out _), Is.Null, "a full path in the same parent");
        Assert.That(TestFolderInstall.CheckTarget(_game, "OfflineDAoC", out _), Does.Contain("current install"));
        Assert.That(TestFolderInstall.CheckTarget(_game, "", out _), Is.Not.Null);
        Assert.That(TestFolderInstall.CheckTarget(_game, Path.Combine("..", "escape"), out _), Does.Contain("directly in"));
        Assert.That(TestFolderInstall.CheckTarget(_game, Path.Combine("OfflineDAoC", "inside"), out _), Does.Contain("directly in"));
        Assert.That(TestFolderInstall.CheckTarget(_game, Path.Combine(Path.GetTempPath(), "elsewhere-" + Guid.NewGuid().ToString("N")), out _),
            Does.Contain("directly in"));
        Directory.CreateDirectory(Path.Combine(_root, "Used"));
        File.WriteAllText(Path.Combine(_root, "Used", "a.txt"), "x");
        Assert.That(TestFolderInstall.CheckTarget(_game, "Used", out _), Does.Contain("already has files"));
        Directory.CreateDirectory(Path.Combine(_root, "Empty"));
        Assert.That(TestFolderInstall.CheckTarget(_game, "Empty", out _), Is.Null, "an empty folder may be used");
    }

    [Test]
    public void NothingIsMadeWhileAServerAnswersOnItsPort()
    {
        Assert.That(TestFolderInstall.RunningRefusal(() => true), Does.Contain("port 10300"));
        Assert.That(TestFolderInstall.RunningRefusal(() => false), Is.Null);
        Assert.That(TestFolderInstall.RunningRefusal(() => false, ["game.exe"]), Does.Contain("game.exe"));
        // The real probe against a real listener.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Assert.That(TestFolderInstall.RunningRefusal(() => ServerPortProbe.IsListening(port)), Is.Not.Null);
        }
        finally
        {
            listener.Stop();
        }
        Put("runtime/data/opendaoc.sqlite3.db");
        ReleaseInfo release = ReleaseInfo.Parse(UpdateFixtures.ReleaseJson("v1.2.3-rc.1", [1], prerelease: true))!;
        Assert.That(() => TestFolderInstall.Create(_game, "OfflineDAoC-test", release, new FakeReleaseWeb(), () => true, null, null, CancellationToken.None),
            Throws.TypeOf<PackageRefusedException>().With.Message.Contains("port 10300"));
        Assert.That(Directory.Exists(Path.Combine(_root, "OfflineDAoC-test")), Is.False);
    }

    private void MakeWorld(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var con = new SQLiteConnection($"Data Source={path};Version=3;Pooling=False");
        con.Open();
        foreach (string sql in new[]
                 {
                     "CREATE TABLE Account (Name TEXT)", "INSERT INTO Account VALUES ('chris')",
                     "CREATE TABLE DOLCharacters (Name TEXT)", "INSERT INTO DOLCharacters VALUES ('Hero')",
                     "CREATE TABLE Inventory (Item TEXT)", "INSERT INTO Inventory VALUES ('sword')",
                     "CREATE TABLE offline_world_bots (Name TEXT)", "INSERT INTO offline_world_bots VALUES ('Bot')",
                     "CREATE TABLE offline_bot_memory (Line TEXT)", "INSERT INTO offline_bot_memory VALUES ('remembers chris')",
                     "CREATE TABLE Guild (GuildID TEXT, RealmPoints INT, BountyPoints INT, Bank INT, MeritPoints INT, Webpage TEXT, Email TEXT, Motd TEXT, oMotd TEXT, HaveGuildHouse INT, GuildHouseNumber INT)",
                     "INSERT INTO Guild VALUES ('62d4d73a-bb6b-4c5d-9d5e-2664c3fe0284', 99, 1, 5, 1, 'w', 'e', 'm', 'o', 1, 3)",
                     "INSERT INTO Guild VALUES ('a-player-guild', 1, 1, 1, 1, '', '', '', '', 0, 0)",
                     "CREATE TABLE GuildRank (GuildID TEXT)", "INSERT INTO GuildRank VALUES ('a-player-guild')",
                     "CREATE TABLE ServerProperty (`Key` TEXT, Value TEXT, DefaultValue TEXT)",
                     "INSERT INTO ServerProperty VALUES ('xp_rate', '5', '1')",
                     "INSERT INTO ServerProperty VALUES ('allow_auto_account_creation', 'False', 'True')",
                     "CREATE TABLE offline_population_settings (Key TEXT, Value TEXT)",
                     "INSERT INTO offline_population_settings VALUES ('ActiveTarget', '400')",
                     "CREATE TABLE offline_local_options (Key TEXT PRIMARY KEY, Value TEXT)",
                     "INSERT INTO offline_local_options VALUES ('MakeMeGM', 'true')",
                     "CREATE TABLE Mob (Name TEXT)", "INSERT INTO Mob VALUES ('a world mob')",
                 })
        {
            using var cmd = new SQLiteCommand(sql, con);
            cmd.ExecuteNonQuery();
        }
    }

    private static object? One(string db, string sql)
    {
        using var con = new SQLiteConnection($"Data Source={db};Version=3;Pooling=False;Read Only=True");
        con.Open();
        using var cmd = new SQLiteCommand(sql, con);
        return cmd.ExecuteScalar();
    }

    [Test]
    public void TheCleanWorldKeepsTheWorldAndLosesEverySave()
    {
        string db = Path.Combine(_game, "w.db");
        MakeWorld(db);
        TestFolderInstall.CleanWorld(db);
        foreach (string table in new[] { "Account", "DOLCharacters", "Inventory", "offline_world_bots", "offline_bot_memory", "GuildRank" })
            Assert.That(One(db, $"SELECT COUNT(*) FROM {table}"), Is.EqualTo(0L), table);
        Assert.That(One(db, "SELECT COUNT(*) FROM Guild"), Is.EqualTo(1L), "only the starting guild");
        Assert.That(One(db, "SELECT RealmPoints FROM Guild"), Is.EqualTo(0L), "its earned state cleared");
        Assert.That(One(db, "SELECT COUNT(*) FROM Mob"), Is.EqualTo(1L), "world data stays");
        Assert.That(One(db, "SELECT Value FROM ServerProperty WHERE `Key`='xp_rate'"), Is.EqualTo("1"));
        Assert.That(One(db, "SELECT Value FROM ServerProperty WHERE `Key`='allow_auto_account_creation'"), Is.EqualTo("True"));
        Assert.That(One(db, "SELECT Value FROM offline_population_settings WHERE Key='ActiveTarget'"), Is.EqualTo("0"));
        Assert.That(One(db, "SELECT Value FROM offline_local_options WHERE Key='MakeMeGM'"), Is.EqualTo("false"));
    }

    [Test]
    public void ANewTestFolderIsAFreshInstallBesideTheCurrentOne()
    {
        foreach (string f in Kept.Concat(Left).Where(f => !f.EndsWith(".db") && !f.EndsWith(".db-wal")))
            Put(f);
        string world = Path.Combine(_game, "runtime", "data", "opendaoc.sqlite3.db");
        MakeWorld(world);
        string before = PackageDigest.FileSha256(world);
        byte[] package = UpdateFixtures.Package("1.2.3");
        ReleaseInfo release = ReleaseInfo.Parse(UpdateFixtures.ReleaseJson("v1.2.3-rc.1", package, prerelease: true))!;
        var (updater, prepared) = TestFolderInstall.Create(_game, "OfflineDAoC-test", release, new FakeReleaseWeb { File = package },
            () => false, null, null, CancellationToken.None);
        string test = Path.Combine(_root, "OfflineDAoC-test");
        Assert.That(updater.GameFolder, Is.EqualTo(test));
        foreach (string f in Kept)
            Assert.That(File.Exists(Path.Combine(test, f)), Is.True, f);
        // The test folder's own update log is new (it logs the test build's install); the rest is never there.
        foreach (string f in Left.Where(f => f != "runtime/data/opendaoc.sqlite3.db" && f != "runtime/logs/launcher-updates.log" && !f.StartsWith("runtime/updates/")))
            Assert.That(File.Exists(Path.Combine(test, f)), Is.False, f);
        Assert.That(File.ReadAllText(Path.Combine(test, "runtime", "logs", "launcher-updates.log")), Does.Not.StartWith("x"), "not the current log");
        Assert.That(File.Exists(Path.Combine(test, "runtime", "updates", "OfflineDAoC-LivingServer-1.2.2.zip")), Is.False);
        string testWorld = Path.Combine(test, "runtime", "data", "opendaoc.sqlite3.db");
        Assert.That(One(testWorld, "SELECT COUNT(*) FROM Account"), Is.EqualTo(0L));
        Assert.That(One(testWorld, "SELECT COUNT(*) FROM DOLCharacters"), Is.EqualTo(0L));
        Assert.That(One(world, "SELECT COUNT(*) FROM DOLCharacters"), Is.EqualTo(1L), "the current world is untouched");
        Assert.That(PackageDigest.FileSha256(world), Is.EqualTo(before));
        Assert.That(updater.Settings.OfferTestBuilds, Is.True);
        Assert.That(UpdateSettings.Load(Path.Combine(test, "runtime", "updates")).OfferTestBuilds, Is.True);
        Assert.That(prepared.PackageFolder, Is.EqualTo(Path.Combine(test, "LivingServer-1.2.3")));
        Assert.That(Directory.Exists(Path.Combine(_game, "LivingServer-1.2.3")), Is.False, "nothing staged in the current install");
    }

    // #1148: an updated install's server, libraries and launcher are a fork build that INSTALL.cmd knows only by its
    // install records (fork-build-common.ps1 Get-InstallRecords; install-server-build.ps1 step 4). The records written
    // here are shaped as install-server-build.ps1 writes them (ConvertTo-Json, UTF-8 with a byte order mark).
    private const string Rc5Record = "runtime/server/deployment-backups/fork-build-20261201-101500/install-record.json";
    private const string Rc6Record = "runtime/server/deployment-backups/fork-build-20261204-195000/install-record.json";

    private void PutForkBuildInstall()
    {
        foreach (string folder in new[] { "runtime/server", "runtime/server/lib", "runtime/server/win-x64" })
        {
            Put(folder + "/GameServer.dll", "rc.6 GameServer");
            Put(folder + "/CoreServer.dll", "rc.6 CoreServer");
        }
        Put("runtime/DAoCLivingServer.dll", "rc.6 launcher");
        Put("PACKAGE MANIFEST.sha256", "released manifest");
        string Hash(string text) => PackageDigest.FileSha256(WriteTemp(text));
        string Record(string build, string oldDll, string newDll, string oldCore, string newCore, string oldLauncher, string newLauncher) =>
            "\uFEFF" + System.Text.Json.JsonSerializer.Serialize(new
            {
                BuildName = build, BaseRelease = "0.37", Commit = "abc", Installed = "2026-12-04T19:50:00", GameFolder = @"C:\Games\LivingServer1.2.3-rc5",
                Folders = new[] { "runtime/server", "runtime/server/lib", "runtime/server/win-x64" }
                    .Select(f => new { Folder = f, OldDll = Hash(oldDll), NewDll = Hash(newDll), OldPdb = "", NewPdb = "" }).ToArray(),
                CoreFiles = new[] { "runtime/server", "runtime/server/lib", "runtime/server/win-x64" }
                    .Select(f => new { Folder = f, Name = "CoreServer.dll", OldHash = Hash(oldCore), NewHash = Hash(newCore), OldPdb = false }).ToArray(),
                LauncherFolders = new[] { new { Folder = "runtime", NewDll = Hash(newLauncher), Files = new[] { new { Name = "DAoCLivingServer.dll", OldHash = Hash(oldLauncher), NewHash = Hash(newLauncher) } } } },
                ContentFiles = Array.Empty<object>(),
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        Put(Rc5Record, Record("rc.5", "released GameServer", "rc.5 GameServer", "released CoreServer", "rc.5 CoreServer", "released launcher", "rc.5 launcher"));
        Put(Rc6Record, Record("rc.6", "rc.5 GameServer", "rc.6 GameServer", "rc.5 CoreServer", "rc.6 CoreServer", "rc.5 launcher", "rc.6 launcher"));
        // The backups the records describe, and the other things the deployment backups folder holds: never copied.
        Put("runtime/server/deployment-backups/fork-build-20261204-195000/runtime_server/GameServer.dll", "rc.5 GameServer");
        Put("runtime/server/deployment-backups/fork-build-20261204-195000/data/opendaoc.sqlite3.db", "a played world");
        Put("runtime/server/deployment-backups/fork-build-20261201-101500/" + TestFolderInstall.RolledBackMarker, "rolled back");
        Put("runtime/server/deployment-backups/fork-build-20261130-090000/runtime_server/GameServer.dll", "no record: a failed install");
        Put("runtime/server/deployment-backups/setup-before-update-20261130-080000/install-record.json", "{}");
    }

    private string WriteTemp(string text)
    {
        string path = Path.Combine(_root, "hash-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, text);
        return path;
    }

    // ConvertTo-Json writes a one-item list as the item itself.
    private static List<System.Text.Json.JsonElement> Items(System.Text.Json.JsonElement record, string name)
    {
        if (!record.TryGetProperty(name, out System.Text.Json.JsonElement v) || v.ValueKind == System.Text.Json.JsonValueKind.Null)
            return [];
        return v.ValueKind == System.Text.Json.JsonValueKind.Array ? v.EnumerateArray().ToList() : [v];
    }

    /// <summary>
    /// install-server-build.ps1's step 4 for a folder: every GameServer.dll, server library and launcher it would
    /// call "unknown" (neither this build, nor the released file, nor a fork build of an install record), so it would
    /// refuse and change nothing.
    /// </summary>
    private static List<string> UnknownToInstaller(string game)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string relative in TestFolderInstall.InstallRecordPlan(game))
        {
            string text = File.ReadAllText(Path.Combine(game, relative)).TrimStart('\uFEFF');
            using var record = System.Text.Json.JsonDocument.Parse(text);
            foreach (var e in Items(record.RootElement, "Folders")) known.Add(e.GetProperty("NewDll").GetString()!);
            foreach (var e in Items(record.RootElement, "CoreFiles")) known.Add(e.GetProperty("NewHash").GetString()!);
            foreach (var e in Items(record.RootElement, "LauncherFolders")) known.Add(e.GetProperty("NewDll").GetString()!);
        }
        var unknown = new List<string>();
        foreach (string file in new[]
                 {
                     "runtime/server/GameServer.dll", "runtime/server/lib/GameServer.dll", "runtime/server/win-x64/GameServer.dll",
                     "runtime/server/CoreServer.dll", "runtime/server/lib/CoreServer.dll", "runtime/server/win-x64/CoreServer.dll",
                     "runtime/DAoCLivingServer.dll",
                 })
        {
            string path = Path.Combine(game, file.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path) && !known.Contains(PackageDigest.FileSha256(path)))
                unknown.Add(file);
        }
        return unknown;
    }

    [Test]
    public void ATestFolderFromAnUpdatedInstallKeepsTheRecordsOfItsForkBuild()
    {
        PutForkBuildInstall();
        Assert.That(UnknownToInstaller(_game), Is.Empty, "the fixture: the current install knows its own fork build");
        Assert.That(TestFolderInstall.InstallRecordPlan(_game), Is.EqualTo(new[] { Rc5Record, Rc6Record }),
            "only fork-build-* folders' records, in name order");
        MakeWorld(Path.Combine(_game, "runtime", "data", "opendaoc.sqlite3.db"));
        byte[] package = UpdateFixtures.Package("1.2.3");
        ReleaseInfo release = ReleaseInfo.Parse(UpdateFixtures.ReleaseJson("v1.2.3-rc.7", package, prerelease: true))!;
        TestFolderInstall.Create(_game, "OfflineDAoC-test", release, new FakeReleaseWeb { File = package }, () => false, null, null, CancellationToken.None);
        string test = Path.Combine(_root, "OfflineDAoC-test");

        // The copied rc.6 files are a fork build INSTALL.cmd knows there, as in the current install.
        Assert.That(File.Exists(Path.Combine(test, "runtime", "server", "GameServer.dll")), Is.True);
        Assert.That(UnknownToInstaller(test), Is.Empty, "INSTALL.cmd would call these unknown and install nothing (#1148)");
        foreach (string record in new[] { Rc5Record, Rc6Record })
        {
            string carried = Path.Combine(test, record.Replace('/', Path.DirectorySeparatorChar));
            Assert.That(File.ReadAllBytes(carried), Is.EqualTo(File.ReadAllBytes(Path.Combine(_game, record.Replace('/', Path.DirectorySeparatorChar)))), record);
            // Marked rolled back: a rollback in the test folder never looks for the backups that stayed behind.
            Assert.That(File.ReadAllText(Path.Combine(Path.GetDirectoryName(carried)!, TestFolderInstall.RolledBackMarker)),
                Does.Contain("Carried from " + _game), record);
        }
        // Only the records: no backup, no played world, no other folder of the deployment backups.
        string[] carriedFiles = Directory.EnumerateFiles(Path.Combine(test, "runtime", "server", "deployment-backups"), "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(test, f).Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal).ToArray();
        Assert.That(carriedFiles, Is.EqualTo(new[]
        {
            Rc5Record, "runtime/server/deployment-backups/fork-build-20261201-101500/" + TestFolderInstall.RolledBackMarker,
            Rc6Record, "runtime/server/deployment-backups/fork-build-20261204-195000/" + TestFolderInstall.RolledBackMarker,
        }));
        Assert.That(File.ReadAllText(Path.Combine(_game, "runtime/server/deployment-backups/fork-build-20261201-101500/" + TestFolderInstall.RolledBackMarker)),
            Is.EqualTo("rolled back"), "the current install is only read");
        Assert.That(File.Exists(Path.Combine(_game, "runtime/server/deployment-backups/fork-build-20261204-195000/" + TestFolderInstall.RolledBackMarker)), Is.False);
    }

    [Test]
    public void AnInstallWithoutForkBuildRecordsCarriesNone()
    {
        Put("runtime/server/GameServer.dll", "released GameServer");
        Assert.That(TestFolderInstall.InstallRecordPlan(_game), Is.Empty);
        string target = Path.Combine(_root, "OfflineDAoC-test");
        Assert.That(TestFolderInstall.CarryInstallRecords(_game, target), Is.EqualTo(0));
        Assert.That(Directory.Exists(Path.Combine(target, "runtime", "server", "deployment-backups")), Is.False);
    }

    [Test]
    public void TheInstallScriptsReadTheCarriedRecordsAsRolledBackForkBuilds()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Ignore("Windows PowerShell runs only on Windows.");
        string? repo = TestContext.CurrentContext.TestDirectory;
        while (repo != null && !File.Exists(Path.Combine(repo, "tools", "fork-build", "fork-build-common.ps1")))
            repo = Path.GetDirectoryName(repo);
        if (repo == null)
            Assert.Ignore("Not run from the repository.");
        PutForkBuildInstall();
        string target = Path.Combine(_root, "OfflineDAoC-test");
        Assert.That(TestFolderInstall.CarryInstallRecords(_game, target), Is.EqualTo(2));
        string common = Path.Combine(repo, "tools", "fork-build", "fork-build-common.ps1");
        string script = $". '{common.Replace("'", "''")}'; Get-InstallRecords '{target.Replace("'", "''")}' | " +
                        "ForEach-Object { \"$($_.BuildName) rolledback=$($_.RolledBack) dll=$($_.Folders[0].NewDll)\" }";
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (string a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script })
            start.ArgumentList.Add(a);
        using var process = System.Diagnostics.Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        string errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.EqualTo(0), errors);
        string rc6 = PackageDigest.FileSha256(Path.Combine(_game, "runtime", "server", "GameServer.dll"));
        Assert.That(output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), Is.EqualTo(new[]
        {
            $"rc.5 rolledback=True dll={PackageDigest.FileSha256(WriteTemp("rc.5 GameServer"))}",
            $"rc.6 rolledback=True dll={rc6}",
        }), errors);
    }

    [Test]
    public void AFailedTestFolderIsDeleted()
    {
        Put("runtime/OfflineDAoC.exe");
        MakeWorld(Path.Combine(_game, "runtime", "data", "opendaoc.sqlite3.db"));
        byte[] package = UpdateFixtures.Package("1.2.3");
        ReleaseInfo release = ReleaseInfo.Parse(UpdateFixtures.ReleaseJson("v1.2.3-rc.1", package, prerelease: true))!;
        var web = new FakeReleaseWeb { File = UpdateFixtures.Package("1.2.3", f => f["README.txt"] = "changed"u8.ToArray()) };
        Assert.That(() => TestFolderInstall.Create(_game, "OfflineDAoC-test", release, web, () => false, null, null, CancellationToken.None),
            Throws.TypeOf<PackageRefusedException>());
        Assert.That(Directory.Exists(Path.Combine(_root, "OfflineDAoC-test")), Is.False);
    }
}
