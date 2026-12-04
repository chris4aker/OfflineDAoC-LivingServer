using System.Collections.Generic;
using System.Linq;
using DOL.GS.ServerProperties;
using NUnit.Framework;
using Upgrade = DOL.GS.ServerProperties.LivingServerSettingsUpgrade;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1096 (owner 2026-12-04, 1A/2A): the core living world is always on. A world where a player had turned one of these
    /// off gets it back on once, whoever wrote the row; the server defaults stay on. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_LivingWorldLocked1096
    {
        private static readonly string[] Expected =
        [
            "bot_voices_enabled", "bot_living_memory", "bot_living_grats", "bot_living_firsts", "bot_living_death", "bot_living_deeds",
            "bot_living_rumours", "bot_living_nemesis", "bot_living_alarms", "bot_personalities_enabled", "bot_skill_profiles",
            "bot_place_knowledge", "bot_movement_habits", "bot_living_milestones", "bot_living_body_language", "bot_era_class_shares",
            "bot_era_builds", "bot_nolifer_buffbot_era_conc_range", "bot_guild_social", "bot_guild_recruit_player", "bot_guild_claims_keeps",
            "bot_guild_economy", "bot_guild_alliances", "bot_player_guild_economy", "bot_crafters", "bot_craft_orders", "realm_commissions",
            "bot_death_animation",
        ];

        [Test]
        public void The_issues_list_is_locked_and_nothing_else()
        {
            Assert.That(Upgrade.LockedOn, Is.EquivalentTo(Expected));
            Assert.That(Upgrade.LockedOn, Does.Not.Contain("bot_guilds_enabled"), "the Bot guilds switch stays (1A)");
            Assert.That(Upgrade.Locks.Single(l => l.Key == "realm_commissions").Value, Is.EqualTo("doubled"));
            Assert.That(Upgrade.Locks.Where(l => l.Key != "realm_commissions").Select(l => l.Value).Distinct(), Is.EqualTo(new[] { "True" }));
        }

        [Test]
        public void Each_server_default_is_the_locked_value()
        {
            var defaults = typeof(Properties).Assembly.GetTypes()
                .SelectMany(type => type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                                                   System.Reflection.BindingFlags.Static))
                .Select(field => System.Reflection.CustomAttributeExtensions.GetCustomAttribute<ServerPropertyAttribute>(field))
                .Where(attribute => attribute != null)
                .GroupBy(attribute => attribute.Key).ToDictionary(group => group.Key, group => group.First().DefaultValue);
            foreach (Upgrade.Lock entry in Upgrade.Locks)
            {
                Assert.That(defaults.ContainsKey(entry.Key), Is.True, entry.Key + " is a server setting");
                Assert.That(Upgrade.SameStoredValue(System.Convert.ToString(defaults[entry.Key], System.Globalization.CultureInfo.InvariantCulture),
                    entry.Value), Is.True, entry.Key + " defaults on");
            }
        }

        [Test]
        public void A_world_with_one_off_gets_it_back_on_once_whoever_wrote_it()
        {
            var rows = new Dictionary<string, (string Value, string DefaultValue)>
            {
                ["bot_living_memory"] = ("False", ""),            // the player switched it off in the launcher
                ["bot_crafters"] = ("False", "False"),            // the server wrote it off, untouched
                ["realm_commissions"] = ("off", ""),
                ["bot_living_grats"] = ("True", ""),              // already on
                ["bot_guilds_enabled"] = ("False", ""),           // not locked: the player's choice stays
            };
            Assert.That(Upgrade.PlanLocks("1.2.3.1", rows).Select(l => l.Key),
                Is.EquivalentTo(new[] { "bot_living_memory", "bot_crafters", "realm_commissions" }));
            Assert.That(Upgrade.PlanLocks("", rows), Has.Length.EqualTo(3), "a world that never recorded a build");
            Assert.That(Upgrade.PlanLocks("1.2.3.2", rows), Is.Empty, "once only");
            Assert.That(Upgrade.PlanLocks("1.2.3.1", new Dictionary<string, (string, string)>()), Is.Empty, "no row: the on default");
            Assert.That(Upgrade.Plan("1.2.3.1", rows), Is.Empty, "the ordinary changes don't touch them");
        }

        [TestCase("off", true, TestName = "Realm_commissions_off_comes_back_on_at_doubled")]
        [TestCase("OFF", true, TestName = "Realm_commissions_off_in_any_case_comes_back_on")]
        [TestCase("classic", false, TestName = "Realm_commissions_classic_is_the_players_choice_and_stays")]
        [TestCase("doubled", false, TestName = "Realm_commissions_doubled_stays")]
        public void Realm_commissions_move_only_from_off(string stored, bool moves)
        {
            // Owner 2A (review of #1101): only what was turned off comes back on. Classic and Doubled are both on.
            var rows = new Dictionary<string, (string Value, string DefaultValue)> { ["realm_commissions"] = (stored, "") };
            Upgrade.Lock[] planned = Upgrade.PlanLocks("1.2.3.1", rows);
            Assert.That(planned.Select(l => l.Key), moves ? Is.EqualTo(new[] { "realm_commissions" }) : Is.Empty, stored);
            if (moves)
                Assert.That(planned.Single().Value, Is.EqualTo("doubled"), "to the default");
        }
    }
}
