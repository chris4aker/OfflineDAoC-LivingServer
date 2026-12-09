using System.Data.SQLite;
using NUnit.Framework;

namespace DAoCLivingServer.Launcher.Tests;

/// <summary>
/// #1167 (owner, 2026-12-07, 1A): the "Lean server memory" option is gone. The Settings tab has no such switch, no save
/// writes its row, a world that saved it "on" loads and saves as any other with the row left as it was, and the launcher
/// sets neither of the garbage collector's variables when it starts the server.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class LeanServerMemoryRemoved1167Tests
{
    private const string OldKey = "LeanServerMemory";
    private string _database = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _database = Path.Combine(Path.GetTempPath(), "odc-lean-1167-" + Guid.NewGuid().ToString("N") + ".db");
        // A world whose player had switched the old option on (and nothing else).
        Exec("""
            CREATE TABLE ServerProperty (Category TEXT NOT NULL, `Key` TEXT NOT NULL PRIMARY KEY, Description TEXT NOT NULL,
                DefaultValue TEXT NOT NULL, Value TEXT NOT NULL, LastTimeRowUpdated TEXT, ServerProperty_ID TEXT NOT NULL UNIQUE);
            CREATE TABLE Account (Name TEXT PRIMARY KEY, PrivLevel INTEGER NOT NULL);
            CREATE TABLE offline_local_options (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);
            INSERT INTO offline_local_options VALUES ('LeanServerMemory', 'true');
            """);
    }

    [TearDown]
    public void TearDown()
    {
        SQLiteConnection.ClearAllPools();
        if (File.Exists(_database)) File.Delete(_database);
    }

    private void Exec(string sql)
    {
        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private string? SavedRow()
    {
        using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Pooling=False;Read Only=True");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM offline_local_options WHERE Key='LeanServerMemory'";
        return command.ExecuteScalar()?.ToString();
    }

    [Test]
    public void The_settings_tab_has_no_lean_server_memory_switch()
    {
        Assert.That(LauncherSettingsCatalog.Items.Where(item => item.Key == OldKey || item.Id == OldKey), Is.Empty);
        foreach (SettingInfo item in LauncherSettingsCatalog.Items)
            Assert.That(item.Label + " " + item.Summary + " " + item.Details, Does.Not.Contain("server memory").IgnoreCase, item.Id);
        Assert.That(LauncherSettingsCatalog.WrittenKeys(), Does.Not.Contain((SettingStore.LocalOptions, OldKey)));
        Assert.That(LauncherSettingsCatalog.HiddenKeys, Does.Not.Contain(OldKey), "removed, not hidden");
        SettingSection advanced = LauncherSettingsCatalog.Sections.Single(section => section.Id == "adv");
        Assert.That(advanced.Subtitle + " " + advanced.Note, Does.Not.Contain("test option").IgnoreCase, "the only test option is gone");
    }

    [Test]
    public void A_saved_on_is_ignored_without_error_and_its_row_is_left_alone()
    {
        LauncherOptions loaded = LauncherOptions.Load(_database);
        Assert.That(loaded, Is.EqualTo(LauncherOptions.Defaults), "the old row changes nothing the launcher reads");

        // A save of other options works, names no lean-memory part, and neither rewrites nor deletes the old row.
        var options = loaded with { PlayerXpRate = 2, ItemDropRate = 1.5 };
        Assert.That(options.ChangedParts(null), Is.EqualTo(new[] { LauncherOptions.XpRatesPart, LauncherOptions.AnnouncementsPart,
            LauncherOptions.MakeMeGmPart, LauncherOptions.LootRatesPart }), "every part of a save; lean server memory is not one");
        SettingsSaveResult result = LauncherSettingsSave.SaveDatabase(_database, SocialExpansionSettings.Defaults, SocialExpansionSettings.Defaults,
            null, options, loaded, () => "offline", () => true);
        Assert.That(result.Saved, Is.True, result.Message);
        Assert.That(result.SavedParts, Is.EqualTo(new[] { LauncherOptions.XpRatesPart, LauncherOptions.LootRatesPart }));
        Assert.That(SavedRow(), Is.EqualTo("true"), "the saved row is not touched");
        Assert.That(LauncherOptions.Load(_database), Is.EqualTo(options));
    }

    [Test]
    public void The_launcher_sets_no_garbage_collector_variable_for_the_server()
    {
        string? dir = TestContext.CurrentContext.TestDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "source/tools/DAoCLivingServer.Launcher/MainForm.cs")))
            dir = Path.GetDirectoryName(dir);
        Assert.That(dir, Is.Not.Null, "the sources are next to the tests (CI runs them from the repository)");
        string launcher = Path.Combine(dir!, "source/tools/DAoCLivingServer.Launcher");
        Assert.That(File.Exists(Path.Combine(launcher, "LeanServerMemory.cs")), Is.False);
        var sources = Directory.EnumerateFiles(launcher, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Replace('\\', '/').Contains("/bin/") && !file.Replace('\\', '/').Contains("/obj/")).ToList();
        Assert.That(sources, Has.Count.GreaterThan(20), "the launcher's sources were found");
        foreach (string file in sources)
        {
            string text = File.ReadAllText(file);
            Assert.That(text, Does.Not.Contain("DOTNET_GC").And.Not.Contain("GCHeapCount").And.Not.Contain("GCConserveMemory")
                .And.Not.Contain("LeanServerMemory"), file);
        }
    }
}
