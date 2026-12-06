using NUnit.Framework;
using DAoCLivingServer.Launcher;

/// <summary>
/// #1127 (owner, 2026-12-05: A and A): no launcher or server text points at a tab that is gone or a switch that is hidden;
/// lean server memory is shown again under Advanced and saves the same key and format as before #1084.
/// </summary>
[TestFixture]
public sealed class LauncherText1127Tests
{
    [Test]
    public void LeanServerMemoryIsShownUnderAdvancedWithItsOldKey()
    {
        Assert.That(LauncherSettingsCatalog.HiddenKeys, Does.Not.Contain(LeanServerMemory.OptionKey));
        Assert.That(LauncherSettingsCatalog.HiddenKeys, Does.Contain("economy_ledger_enabled"), "the ledger stays hidden");
        SettingInfo lean = LauncherSettingsCatalog.Items.Single(item => item.Key == LeanServerMemory.OptionKey);
        Assert.That((lean.Section, lean.Shown, lean.Hidden, lean.Store), Is.EqualTo(("adv", true, false, SettingStore.LocalOptions)));
        Assert.That(lean.Label, Is.EqualTo("Lean server memory"));
        Assert.That(LauncherSettingsCatalog.WrittenKeys(), Does.Contain((SettingStore.LocalOptions, "LeanServerMemory")));
    }

    [Test]
    public void TextsNameTheSettingsTabAndDescribeAllOffAsItIs()
    {
        SettingSection advanced = LauncherSettingsCatalog.Sections.Single(section => section.Id == "adv");
        Assert.That(advanced.Note, Does.Not.Contain("exactly like the normal release"));
        Assert.That(advanced.Note, Does.Contain("core living world stays on"));

        string? dir = TestContext.CurrentContext.TestDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "source/server/GameServer/serverproperty/LivingServerSettingsUpgrade.cs")))
            dir = Path.GetDirectoryName(dir);
        Assert.That(dir, Is.Not.Null, "the sources are next to the tests (CI runs them from the repository)");
        foreach (string file in new[] { "source/server/GameServer/serverproperty/LivingServerSettingsUpgrade.cs",
                     "source/tools/DAoCLivingServer.Launcher/SocialExpansionSettings.cs", "source/tools/DAoCLivingServer.Launcher/EconomyPage.cs",
                     "source/server/GameServer/serverproperty/ServerProperties.cs" })
        {
            string text = File.ReadAllText(Path.Combine(dir!, file));
            // ServerProperties.cs also has older comments; the descriptions players read are the [ServerProperty(...)] lines.
            if (file.EndsWith("ServerProperties.cs", StringComparison.Ordinal))
                text = string.Join("\n", text.Split('\n').Where(line => line.Contains("[ServerProperty(", StringComparison.Ordinal)));
            Assert.That(text, Does.Not.Contain("launcher's Living Server tab").And.Not.Contain("Bot Goals Setting tab"), file);
        }
    }
}
