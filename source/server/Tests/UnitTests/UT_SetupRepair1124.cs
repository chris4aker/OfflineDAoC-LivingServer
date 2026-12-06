using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Upgrade = DOL.GS.ServerProperties.LivingServerSettingsUpgrade;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1124 (owner decision A, 2026-12-05): Setup's recommended settings (1.2 to 1.2.3 rc) wrote every Living Server row with
    /// DefaultValue '', the player's-choice mark, so later default changes never reached an installer world. Once, the rows of
    /// Setup's own write, strictly identified (the earliest group only, locked keys left out, both XP ranges required), get
    /// their DefaultValue back; any doubt leaves the world alone. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_SetupRepair1124
    {
        private static readonly DateTime ShippedTime = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime SetupTime = new(2026, 11, 20, 18, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime PlayerSave = SetupTime.AddDays(3);

        // Earlier defaults from the upgrade table's history, as a 1.2.2 player could have chosen them in the launcher.
        private static readonly (string Key, string OldDefault, string Current)[] EarlierDefaults =
        [
            ("bot_guilds_enabled", "False", "True"), ("bot_upkeep", "False", "True"), ("bot_luxury_spending", "False", "True"),
            ("bot_siege_supply", "False", "True"), ("bot_crafter_commerce", "False", "True"), ("bot_crafting_social", "False", "True"),
            ("bot_living_breaks", "False", "True"), ("bot_schedule_mode", "clock", "off"), ("epic_earthmender_mutual_heal", "True", "False"),
            ("mana_regen_amount_halved_below_50_percent", "True", "False"), ("realm_raid_win_trim_percent", "10", "5"),
            ("bot_voices_chat_rate", "1", "2"),
        ];

        private static Dictionary<string, string> Defaults()
        {
            var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < 26; i++) defaults["switch_" + i] = "True";
            foreach (var (key, _, current) in EarlierDefaults) defaults[key] = current;
            foreach (string key in Upgrade.LockedOn) defaults[key] = key == "realm_commissions" ? "doubled" : "True";
            defaults["bot_guild_share"] = "0.7";
            // #1144: the code default of both ranges is now Setup's own suggested ranges.
            defaults["xp_rate_by_level"] = Upgrade.SetupPlayerXp;
            defaults["bot_xp_rate_by_level"] = Upgrade.SetupBotXp;
            defaults["living_server_settings_version"] = "";
            defaults["motd"] = "Welcome";
            return defaults;
        }

        /// <summary>A 1.2.2 Setup write: 68 rows at one time (26 switches, the 12 settings above at 1.2.2's defaults, the 28
        /// locked keys and both XP ranges), over a shipped world whose server rows have their DefaultValue set.</summary>
        private static Dictionary<string, Upgrade.StoredRow> SetupWorld()
        {
            var rows = new Dictionary<string, Upgrade.StoredRow>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < 26; i++) rows["switch_" + i] = new("True", "", SetupTime);
            foreach (var (key, old, current) in EarlierDefaults)
                // 1.2.2's defaults: the raid trim was 10; the rest were already today's.
                rows[key] = new(key == "realm_raid_win_trim_percent" ? old : current, "", SetupTime);
            foreach (string key in Upgrade.LockedOn) rows[key] = new(key == "realm_commissions" ? "doubled" : "True", "", SetupTime);
            rows["xp_rate_by_level"] = new(Upgrade.SetupPlayerXp, "", SetupTime);
            rows["bot_xp_rate_by_level"] = new(Upgrade.SetupBotXp, "", SetupTime);
            rows["motd"] = new("Welcome", "Welcome", ShippedTime);
            rows["living_server_settings_version"] = new("1.2.2", "", ShippedTime); // an empty default, written before Setup
            Assert.That(rows.Count(row => row.Value.Updated == SetupTime), Is.EqualTo(68), "Setup's 1.2.2 batch");
            return rows;
        }

        // An rc.6+ launcher save (#1096): the 28 locked rows rewritten, plus the rows the player changed, at a later time.
        private static void PlayerSaves(Dictionary<string, Upgrade.StoredRow> rows, IEnumerable<(string Key, string Value)> changed)
        {
            foreach (string key in Upgrade.LockedOn) rows[key] = new(key == "realm_commissions" ? "doubled" : "True", "", PlayerSave);
            foreach (var (key, value) in changed) rows[key] = new(value, "", PlayerSave);
        }

        private static (string Key, string Value)[] Choices => EarlierDefaults.Select(entry => (entry.Key, entry.OldDefault)).ToArray();

        [Test]
        public void A_Setup_world_saved_later_with_an_rc6_launcher_is_repaired()
        {
            var rows = SetupWorld();
            rows["bot_schedule_mode"] = new("clock", "", SetupTime); // a 1.2 Setup's schedule, never changed
            PlayerSaves(rows, [("bot_upkeep", "False")]);           // the player turned upkeep off (its pre-1.2 default)

            // Before #1124 the upgrade left them alone: DefaultValue '' reads as the player's choice.
            var frozen = rows.ToDictionary(row => row.Key, row => (row.Value.Value, row.Value.DefaultValue));
            Assert.That(Upgrade.PlanChanges("1.2.2", frozen), Is.Empty, "the bug: a Setup world never moves");

            var repairs = Upgrade.PlanSetupRepair("1.2.2", rows, Defaults(), out string verdict).ToDictionary(r => r.Key);
            Assert.That(verdict, Is.EqualTo("Setup write of 37 counted rows, 37 at a shipped default"),
                "the locked rows rewritten later don't take Setup's group under the minimum");
            Assert.That(repairs["realm_raid_win_trim_percent"], Is.EqualTo(new Upgrade.SetupRepair("realm_raid_win_trim_percent", "5", "5", "10")));
            Assert.That(repairs["bot_schedule_mode"], Is.EqualTo(new Upgrade.SetupRepair("bot_schedule_mode", "off", "off", "clock")));
            // At the current default: the value stays and DefaultValue marks it untouched, so the next changed default reaches it.
            Assert.That(repairs["bot_voices_chat_rate"], Is.EqualTo(new Upgrade.SetupRepair("bot_voices_chat_rate", "2", "2", "2")));
            Assert.That(repairs.Keys, Has.Count.EqualTo(37));
            Assert.That(repairs.Keys, Does.Not.Contain("bot_upkeep"), "the player's later choice is kept");
            Assert.That(repairs.Keys, Does.Not.Contain("xp_rate_by_level").And.Not.Contain("bot_xp_rate_by_level")
                .And.Not.Contain("motd").And.Not.Contain("living_server_settings_version"));
            Assert.That(repairs.Keys.Intersect(Upgrade.LockedOn, StringComparer.OrdinalIgnoreCase), Is.Empty, "the locked keys are the lock pass's");

            // Once repaired, the row is the server's untouched default: a later change of that default moves it
            // (PlanChanges' rule: Value and DefaultValue both the old default), here 1.2.3.1's 10 -> 5 on a (10, 10) row.
            Assert.That(Upgrade.PlanChanges("1.2.3", new Dictionary<string, (string Value, string DefaultValue)>
                { ["realm_raid_win_trim_percent"] = ("10", "10") }).Select(c => c.NewDefault), Is.EqualTo(new[] { "5" }));
        }

        [Test]
        public void A_later_player_save_at_earlier_defaults_is_never_chosen_and_its_values_are_kept()
        {
            Assert.That(Choices, Has.Length.EqualTo(12));
            var defaults = Defaults();

            // A zip install: the shipped XP rows (empty, DefaultValue '') are the earliest group; the player's later save of the
            // 28 locked rows and 12 settings at earlier defaults is not looked at.
            var rows = new Dictionary<string, Upgrade.StoredRow>(StringComparer.OrdinalIgnoreCase)
            {
                ["xp_rate_by_level"] = new("", "", ShippedTime),
                ["bot_xp_rate_by_level"] = new("", "", ShippedTime),
            };
            PlayerSaves(rows, Choices);
            Assert.That(Upgrade.PlanSetupRepair("1.2.2", rows, defaults, out string verdict), Is.Empty);
            Assert.That(verdict, Is.EqualTo("left alone: the earliest group (2 rows) lacks Setup's two XP ranges"));

            // Even a later save that looks like Setup's (both suggested XP ranges, 26 switches on, the 12 earlier defaults: 38
            // counted rows, all at a shipped default) is never taken while an earlier row marked as a choice exists (here an
            // older launcher save of the guild share): only the earliest group is ever a candidate.
            var later = new Dictionary<string, Upgrade.StoredRow>(StringComparer.OrdinalIgnoreCase)
            {
                ["bot_guild_share"] = new("0.4", "", ShippedTime),
                ["xp_rate_by_level"] = new(Upgrade.SetupPlayerXp, "", PlayerSave),
                ["bot_xp_rate_by_level"] = new(Upgrade.SetupBotXp, "", PlayerSave),
            };
            for (int i = 0; i < 26; i++) later["switch_" + i] = new("True", "", PlayerSave);
            PlayerSaves(later, Choices);
            Assert.That(Upgrade.PlanSetupRepair("1.2.2", later, defaults, out verdict), Is.Empty, "the player's 12 choices are kept");
            Assert.That(verdict, Is.EqualTo("left alone: the earliest group (1 rows) lacks Setup's two XP ranges"));

            // The same save on a world with no XP rows before it: the earliest group is the player's save, lacking the XP ranges.
            rows = new Dictionary<string, Upgrade.StoredRow>(StringComparer.OrdinalIgnoreCase);
            PlayerSaves(rows, Choices);
            Assert.That(Upgrade.PlanSetupRepair("1.2.2", rows, defaults, out verdict), Is.Empty);
            Assert.That(verdict, Is.EqualTo("left alone: the earliest group (12 rows) lacks Setup's two XP ranges"));

            // With both suggested XP ranges in that save, its 12 counted rows are under the minimum: left alone.
            rows["xp_rate_by_level"] = new(Upgrade.SetupPlayerXp, "", PlayerSave);
            rows["bot_xp_rate_by_level"] = new(Upgrade.SetupBotXp, "", PlayerSave);
            Assert.That(Upgrade.PlanSetupRepair("1.2.2", rows, defaults, out verdict), Is.Empty);
            Assert.That(verdict, Does.StartWith("left alone: the earliest group has 12 counted rows, 12 at a shipped default"));

            // On a Setup world, a later save of the locked rows and four earlier-default choices: Setup's group is repaired
            // and the four choices are kept.
            rows = SetupWorld();
            PlayerSaves(rows, Choices.Take(4));
            var repairs = Upgrade.PlanSetupRepair("1.2.2", rows, defaults, out verdict).Select(r => r.Key).ToArray();
            Assert.That(verdict, Is.EqualTo("Setup write of 34 counted rows, 34 at a shipped default"));
            Assert.That(repairs, Has.Length.EqualTo(34));
            Assert.That(repairs.Intersect(Choices.Take(4).Select(c => c.Key)), Is.Empty, "the player's choices are kept");

            // All 12 changed: Setup's group keeps 26 counted rows, under the minimum, so the world is left alone (any doubt).
            rows = SetupWorld();
            PlayerSaves(rows, Choices);
            Assert.That(Upgrade.PlanSetupRepair("1.2.2", rows, defaults, out verdict), Is.Empty);
            Assert.That(verdict, Does.StartWith("left alone: the earliest group has 26 counted rows"));
        }

        [Test]
        public void A_world_without_both_XP_ranges_in_its_first_group_is_left_alone()
        {
            var defaults = Defaults();
            foreach (string missing in new[] { "xp_rate_by_level", "bot_xp_rate_by_level" })
            {
                var rows = SetupWorld();
                rows.Remove(missing);
                Assert.That(Upgrade.PlanSetupRepair("1.2.2", rows, defaults, out string verdict), Is.Empty, missing);
                Assert.That(verdict, Is.EqualTo("left alone: the earliest group (39 rows) lacks Setup's two XP ranges"));
            }
            // The player later changed an XP range: its row left Setup's group, so the group no longer proves itself.
            var changed = SetupWorld();
            changed["xp_rate_by_level"] = new("1-50:2", "", PlayerSave);
            Assert.That(Upgrade.PlanSetupRepair("1.2.2", changed, defaults, out _), Is.Empty);
            // An XP range at another value in the first group: not Setup's.
            changed = SetupWorld();
            changed["bot_xp_rate_by_level"] = new("1-50:2", "", SetupTime);
            Assert.That(Upgrade.PlanSetupRepair("1.2.2", changed, defaults, out _), Is.Empty);
            // A first group of many switches turned off (a launcher ALL OFF) fails the share even with the XP ranges.
            var off = SetupWorld();
            for (int i = 0; i < 26; i++) off["switch_" + i] = new("False", "", SetupTime);
            Assert.That(Upgrade.PlanSetupRepair("1.2.2", off, defaults, out string why), Is.Empty);
            Assert.That(why, Does.StartWith("left alone: the earliest group has 38 counted rows, 12 at a shipped default"));
            // No row marked as the player's choice at all (a fresh world).
            var fresh = new Dictionary<string, Upgrade.StoredRow> { ["switch_0"] = new("True", "True", SetupTime) };
            Assert.That(Upgrade.PlanSetupRepair("", fresh, defaults, out why), Is.Empty);
            Assert.That(why, Is.EqualTo("left alone: no rows marked as the player's choice"));
        }

        [Test]
        public void The_repair_runs_once()
        {
            var rows = SetupWorld();
            Assert.That(Upgrade.PlanSetupRepair("1.2.3.2", rows, Defaults(), out _), Is.Not.Empty, "a world that ran a 1.2.3 rc");
            Assert.That(Upgrade.PlanSetupRepair("", rows, Defaults(), out _), Is.Not.Empty, "a world that never recorded a build");
            Assert.That(Upgrade.PlanSetupRepair(Upgrade.SetupRepairSince, rows, Defaults(), out string verdict), Is.Empty);
            Assert.That(verdict, Is.EqualTo("already ran"));
            Assert.That(System.Version.Parse(Upgrade.Version), Is.GreaterThanOrEqualTo(System.Version.Parse(Upgrade.SetupRepairSince)));
        }

        [Test]
        public void A_shipped_default_is_the_current_one_or_one_this_table_recorded()
        {
            Assert.That(Upgrade.IsShippedDefault("bot_schedule_mode", "clock", "off"), Is.True, "1.2's default");
            Assert.That(Upgrade.IsShippedDefault("bot_schedule_mode", "session", "off"), Is.False, "never a default");
            Assert.That(Upgrade.IsShippedDefault("bot_voices_chat_rate", "1.0", "2"), Is.True, "1.1's default, as a number");
            Assert.That(Upgrade.IsShippedDefault("bot_guild_share", "0.7", "0.7"), Is.True);
            Assert.That(Upgrade.IsShippedDefault("bot_guild_share", "0.4", "0.7"), Is.False);
            foreach (var (key, old, current) in EarlierDefaults)
                Assert.That(Upgrade.IsShippedDefault(key, old, current), Is.True, key + " " + old + " is in the upgrade table's history");
            Assert.That(Upgrade.LockedOn, Has.Length.EqualTo(28));
            Assert.That(EarlierDefaults.Select(e => e.Key).Intersect(Upgrade.LockedOn), Is.Empty, "the fixture's counted keys aren't locked");
        }
    }
}
