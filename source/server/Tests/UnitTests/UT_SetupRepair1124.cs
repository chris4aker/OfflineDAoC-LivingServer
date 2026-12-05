using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Upgrade = DOL.GS.ServerProperties.LivingServerSettingsUpgrade;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1124: Setup's recommended settings (1.2 to 1.2.3 rc) wrote every Living Server row with DefaultValue '', the
    /// player's-choice mark, so later default changes never reached an installer world. Once, the rows Setup wrote and nobody
    /// changed since get their DefaultValue back; a row the player changed is never touched. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_SetupRepair1124
    {
        private static readonly DateTime SetupTime = new(2026, 11, 20, 18, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime PlayerSave = SetupTime.AddDays(3);

        // A Setup write: 44 switches at their (on) default, plus the settings named in each test, all at one time.
        private static (Dictionary<string, Upgrade.StoredRow> Rows, Dictionary<string, string> Defaults) SetupWorld()
        {
            var rows = new Dictionary<string, Upgrade.StoredRow>(StringComparer.OrdinalIgnoreCase);
            var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < 44; i++)
            {
                rows["switch_" + i] = new Upgrade.StoredRow("True", "", SetupTime);
                defaults["switch_" + i] = "True";
            }
            defaults["bot_schedule_mode"] = "off";
            defaults["realm_raid_win_trim_percent"] = "5";
            defaults["bot_voices_chat_rate"] = "2";
            defaults["bot_guild_share"] = "0.7";
            defaults["xp_rate_by_level"] = "";
            // Rows the server wrote itself (Value and DefaultValue its default) and an empty-default setting are never Setup's.
            rows["motd"] = new Upgrade.StoredRow("Welcome", "Welcome", SetupTime.AddYears(-1));
            defaults["motd"] = "Welcome";
            rows["xp_rate_by_level"] = new Upgrade.StoredRow("1-19:3;20-34:5;35-50:12", "", SetupTime);
            return (rows, defaults);
        }

        [Test]
        public void An_untouched_Setup_row_moves_to_the_current_default_and_follows_later_changes()
        {
            var (rows, defaults) = SetupWorld();
            // A 1.2.2 Setup world: the raid win trim at 1.2.2's default (10), never changed; the bot schedule at 1.2's (clock).
            rows["realm_raid_win_trim_percent"] = new Upgrade.StoredRow("10", "", SetupTime);
            rows["bot_schedule_mode"] = new Upgrade.StoredRow("clock", "", SetupTime);
            rows["bot_voices_chat_rate"] = new Upgrade.StoredRow("2", "", SetupTime);

            // Before #1124 the upgrade left them alone: DefaultValue '' reads as the player's choice.
            var frozen = rows.ToDictionary(row => row.Key, row => (row.Value.Value, row.Value.DefaultValue));
            Assert.That(Upgrade.PlanChanges("1.2.2", frozen), Is.Empty, "the bug: a Setup world never moves");

            var repairs = Upgrade.PlanSetupRepair("1.2.2", rows, defaults, out string verdict).ToDictionary(r => r.Key);
            Assert.That(verdict, Does.StartWith("Setup write of"));
            Assert.That(repairs["realm_raid_win_trim_percent"], Is.EqualTo(new Upgrade.SetupRepair("realm_raid_win_trim_percent", "5", "5", "10")));
            Assert.That(repairs["bot_schedule_mode"], Is.EqualTo(new Upgrade.SetupRepair("bot_schedule_mode", "off", "off", "clock")));
            // At the current default: the value stays, and DefaultValue marks it untouched, so the next changed default reaches it.
            Assert.That(repairs["bot_voices_chat_rate"], Is.EqualTo(new Upgrade.SetupRepair("bot_voices_chat_rate", "2", "2", "2")));
            Assert.That(repairs["switch_0"].DefaultValue, Is.EqualTo("True"));
            Assert.That(repairs.Keys, Does.Not.Contain("motd").And.Not.Contain("xp_rate_by_level"),
                "server rows and the suggested XP ranges (a choice; their default is empty) are not touched");

            // Once repaired, the row is the server's untouched default: a later change of that default moves it
            // (PlanChanges' rule: Value and DefaultValue both the old default), here 1.2.3.1's 10 -> 5 on a (10, 10) row.
            Assert.That(Upgrade.PlanChanges("1.2.3", new Dictionary<string, (string Value, string DefaultValue)>
                { ["realm_raid_win_trim_percent"] = ("10", "10") }).Select(c => c.NewDefault), Is.EqualTo(new[] { "5" }));
        }

        [Test]
        public void A_row_the_player_changed_after_Setup_is_kept_whatever_its_value()
        {
            var (rows, defaults) = SetupWorld();
            // The player chose the clock schedule (1.2's old default) and a chat rate of 1 (1.1's old default) in the launcher.
            rows["bot_schedule_mode"] = new Upgrade.StoredRow("clock", "", PlayerSave);
            rows["bot_voices_chat_rate"] = new Upgrade.StoredRow("1", "", PlayerSave);
            // Still Setup's own row, at a value no build shipped as a default: also kept.
            rows["bot_guild_share"] = new Upgrade.StoredRow("0.4", "", SetupTime);

            var repairs = Upgrade.PlanSetupRepair("1.2.2", rows, defaults, out _).Select(r => r.Key).ToArray();
            Assert.That(repairs, Does.Not.Contain("bot_schedule_mode").And.Not.Contain("bot_voices_chat_rate").And.Not.Contain("bot_guild_share"));
            Assert.That(repairs, Has.Length.EqualTo(44), "only Setup's untouched rows");
        }

        [Test]
        public void A_world_without_a_Setup_write_is_left_alone()
        {
            var defaults = Enumerable.Range(0, 50).ToDictionary(i => "switch_" + i, _ => "True");
            defaults["bot_schedule_mode"] = "off";
            // A zip install: the player's launcher saves, a few rows at a time.
            var rows = new Dictionary<string, Upgrade.StoredRow>
            {
                ["bot_schedule_mode"] = new("clock", "", PlayerSave),
                ["switch_1"] = new("True", "", PlayerSave),
            };
            Assert.That(Upgrade.PlanSetupRepair("1.2.2", rows, defaults, out string verdict), Is.Empty);
            Assert.That(verdict, Is.EqualTo("no Setup write found"));

            // One launcher save turning 50 switches off at once is not a Setup write (Setup writes the defaults).
            rows = Enumerable.Range(0, 50).ToDictionary(i => "switch_" + i, _ => new Upgrade.StoredRow("False", "", PlayerSave));
            rows["bot_schedule_mode"] = new("clock", "", PlayerSave);
            Assert.That(Upgrade.PlanSetupRepair("1.2.2", rows, defaults, out verdict), Is.Empty);
            Assert.That(verdict, Does.StartWith("not a Setup write"));

            // The rows the server wrote are never Setup's (DefaultValue set).
            rows = Enumerable.Range(0, 50).ToDictionary(i => "switch_" + i, _ => new Upgrade.StoredRow("True", "True", SetupTime));
            Assert.That(Upgrade.PlanSetupRepair("", rows, defaults, out _), Is.Empty);
        }

        [Test]
        public void The_repair_runs_once()
        {
            var (rows, defaults) = SetupWorld();
            Assert.That(Upgrade.PlanSetupRepair("1.2.3.2", rows, defaults, out _), Is.Not.Empty, "a world that ran a 1.2.3 rc");
            Assert.That(Upgrade.PlanSetupRepair("", rows, defaults, out _), Is.Not.Empty, "a world that never recorded a build");
            Assert.That(Upgrade.PlanSetupRepair(Upgrade.SetupRepairSince, rows, defaults, out string verdict), Is.Empty);
            Assert.That(verdict, Is.EqualTo("already ran"));
            Assert.That(Upgrade.Version, Is.EqualTo(Upgrade.SetupRepairSince));
        }

        [Test]
        public void A_shipped_default_is_the_current_one_or_one_this_table_recorded()
        {
            Assert.That(Upgrade.IsShippedDefault("bot_schedule_mode", "clock", "off"), Is.True, "1.2's default");
            Assert.That(Upgrade.IsShippedDefault("bot_schedule_mode", "session", "off"), Is.False, "never a default");
            Assert.That(Upgrade.IsShippedDefault("bot_voices_chat_rate", "1.0", "2"), Is.True, "1.1's default, as a number");
            Assert.That(Upgrade.IsShippedDefault("bot_guild_share", "0.7", "0.7"), Is.True);
            Assert.That(Upgrade.IsShippedDefault("bot_guild_share", "0.4", "0.7"), Is.False);
        }
    }
}
