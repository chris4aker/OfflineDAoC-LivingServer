using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DOL.GS;
using NUnit.Framework;
using D = DOL.GS.BotFightDanger;
using R = DOL.GS.BotFightDangerReason;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1192 (owner, 2026-12-09, on #1070): Speed of Sound on a charge, Mastery of Concentration and Bunker of Faith wait for a
    /// dangerous fight on top of their own triggers; True Sight, Vanish and Speed of Sound on a retreat, and Perfect Recovery,
    /// keep their own. A new danger line, RvR only: enemy-realm players and bots (yellow or higher, no pets, no monsters) at
    /// least as many as the bot's side.
    ///
    /// The values these tests type in are ones the game makes: level 50 against level 50 is yellow (the con table, pinned in
    /// UT_ThreatScaledCooldowns1070), a group's side is its living members within 2,000, and an enemy player or bot carries
    /// its own realm (GameLiving.Realm), where a monster or a guard is not a player or a bot.
    /// </summary>
    [TestFixture]
    public class UT_RealmActivesDangerous1192
    {
        private const eRealm Mine = eRealm.Albion, Theirs = eRealm.Midgard;

        /// <summary>An enemy head as the danger read builds one: a player or bot of <paramref name="realm"/>, or a monster (no realm, not a player or bot).</summary>
        private static RvrCombatant Foe(int level, eRealm realm = Theirs, bool playerOrBot = true, bool pet = false, int health = 100) =>
            new() { Level = level, Realm = realm, IsPlayerOrBot = playerOrBot && !pet, IsPet = pet, HealthPercent = health };

        private static List<RvrCombatant> Foes(int count, int level, eRealm realm = Theirs, bool playerOrBot = true) =>
            Enumerable.Range(0, count).Select(_ => Foe(level, realm, playerOrBot)).ToList();

        private static List<RvrCombatant> Mates(int count, int health = 100) =>
            Enumerable.Range(0, count).Select(_ => new RvrCombatant { Level = 50, Realm = Mine, IsPlayerOrBot = true, HealthPercent = health }).ToList();

        private static BotFightFacts Facts(int side, IEnumerable<RvrCombatant> enemies) => new()
        {
            BotLevel = 50,
            BotRealm = Mine,
            Side = Mates(side),
            Enemies = enemies.ToList(),
        };

        private static BotFightDangerRead Read(BotFightFacts facts) => D.Read(facts);

        // ---- rule A: the new danger line ------------------------------------------------------------------------------

        [Test]
        public void AnEnemyRealmGroupAsBigAsTheBotsSideIsDangerousAndOneFewerIsNot() => Assert.Multiple(() =>
        {
            Assert.That(Read(Facts(2, Foes(2, 50))).Reason, Is.EqualTo(R.EnemyRealmGroup), "equal numbers: 2 on 2");
            Assert.That(Read(Facts(8, Foes(8, 50))).Reason, Is.EqualTo(R.EnemyRealmGroup), "an even eight on eight");
            Assert.That(Read(Facts(1, Foes(1, 50))).Reason, Is.EqualTo(R.EnemyRealmGroup), "a solo bot against one enemy player");
            Assert.That(Read(Facts(8, Foes(9, 50))).Reason, Is.EqualTo(R.EnemyRealmGroup), "9 on 8 is more than equal, and under 2:1");
            Assert.That(Read(Facts(2, Foes(1, 50))).Dangerous, Is.False, "one fewer: 1 on 2");
            Assert.That(Read(Facts(8, Foes(7, 50))).Dangerous, Is.False, "one fewer: 7 on 8");
            BotFightDangerRead even = Read(Facts(8, Foes(8, 50)));
            Assert.That((even.Enemies, even.Side), Is.EqualTo((8, 8)), "the row's numbers are the counted heads and the side");
        });

        [Test]
        public void MonstersAndGuardsDoNotCountAndAPveFightNeverTripsTheLine() => Assert.Multiple(() =>
        {
            // a monster has no realm and is not a player or bot; a realm guard has a realm but is not one either
            Assert.That(Read(Facts(2, Foes(2, 50, eRealm.None, playerOrBot: false))).Dangerous, Is.False, "two yellow monsters on two");
            Assert.That(Read(Facts(2, Foes(3, 50, Theirs, playerOrBot: false))).Dangerous, Is.False, "three enemy-realm guards on two");
            Assert.That(Read(Facts(8, Foes(12, 50, eRealm.None, playerOrBot: false))).Dangerous, Is.False, "twelve monsters on eight: under 2:1");
            Assert.That(Read(Facts(1, Foes(1, 50, eRealm.None, playerOrBot: false))).Dangerous, Is.False, "one monster on a solo bot");
            Assert.That(Read(Facts(2, Foes(1, 50).Concat(Foes(2, 50, eRealm.None, playerOrBot: false)))).Dangerous, Is.False,
                "one enemy player among two monsters: 1 enemy-realm head on 2, and 3 counted heads are under 2:1");
            Assert.That(Read(Facts(2, Foes(1, 50).Concat(Foes(1, 50, eRealm.None, playerOrBot: false)))).Dangerous, Is.False,
                "monsters fill no gap: 1 enemy-realm head and 1 monster on 2");
        });

        [Test]
        public void PetsAndGreyGreenAndBlueHeadsDoNotCount() => Assert.Multiple(() =>
        {
            Assert.That(Read(Facts(2, Foes(1, 50).Append(Foe(50, pet: true)))).Dangerous, Is.False, "a pet is not a head: 1 on 2");
            Assert.That(Read(Facts(2, Foes(1, 50).Concat(Enumerable.Repeat(Foe(50, pet: true), 4)))).Dangerous, Is.False, "four pets");
            Assert.That(Read(Facts(2, Foes(1, 50).Append(Foe(45)))).Dangerous, Is.False, "a blue enemy player is not counted");
            Assert.That(Read(Facts(2, Foes(1, 50).Append(Foe(40)))).Dangerous, Is.False, "a green one");
            Assert.That(Read(Facts(2, Foes(1, 50).Append(Foe(30)))).Dangerous, Is.False, "a grey one");
            Assert.That(Read(Facts(8, Foes(8, 45))).Dangerous, Is.False, "eight blue enemy players on eight");
            Assert.That(Read(Facts(8, Foes(8, 40))).Dangerous, Is.False, "eight green");
            Assert.That(Read(Facts(8, Foes(8, 30))).Dangerous, Is.False, "eight grey");
            Assert.That(Read(Facts(2, Foes(1, 50).Append(Foe(46)))).Reason, Is.EqualTo(R.EnemyRealmGroup), "a yellow one at the bottom of yellow counts");
        });

        [Test]
        public void TheLineNeedsTheBotsRealmAndOnlyCountsAnotherRealm() => Assert.Multiple(() =>
        {
            Assert.That(Read(Facts(2, Foes(2, 50, Mine))).Dangerous, Is.False, "players of the bot's own realm are not enemies");
            Assert.That(Read(Facts(2, Foes(2, 50)) with { BotRealm = eRealm.None }).Dangerous, Is.False, "no realm known: the line is off");
            Assert.That(Read(Facts(2, Foes(2, 50, eRealm.None))).Dangerous, Is.False, "an enemy with no realm is not an enemy realm's");
            Assert.That(Read(Facts(2, Foes(1, 50).Append(Foe(50, Mine)))).Dangerous, Is.False, "one of each realm: 1 on 2");
            Assert.That(Read(Facts(2, Foes(1, 50).Append(Foe(50, eRealm.Hibernia)))).Reason, Is.EqualTo(R.EnemyRealmGroup),
                "the other two realms both count as enemies");
        });

        [Test]
        public void ThePureRuleTakesARaidsSideAsTheRaidAroundItAsForOutnumbered() => Assert.Multiple(() =>
        {
            BotFightFacts raid = Facts(8, Foes(8, 50)) with { InRaid = true, Raiders = Mates(30) };
            Assert.That(Read(raid).Dangerous, Is.False, "8 enemy players against a raid of 30: the side is 30");
            Assert.That(Read(raid with { Enemies = Foes(30, 50) }).Reason, Is.EqualTo(R.EnemyRealmGroup), "30 on 30");
            Assert.That(Read(raid with { Enemies = Foes(29, 50) }).Dangerous, Is.False, "29 on 30");
        });

        /// <summary>The decision that owns "take the raid read": a side-size line's first read can still change, any other cannot.</summary>
        [Test]
        public void OnlyASideSizeFirstReadOrACalmOneTakesTheRaidRead() => Assert.Multiple(() =>
        {
            BotFightDangerRead Of(BotFightFacts f) => Read(f);
            Assert.That(D.RaidReadMayChange(Of(Facts(2, Foes(1, 50)))), Is.True, "not dangerous yet: the raid may make it so");
            Assert.That(D.RaidReadMayChange(Of(Facts(2, Foes(2, 50)))), Is.True, "EnemyRealmGroup: the side may be the raid");
            Assert.That(D.RaidReadMayChange(Of(Facts(1, Foes(2, 50)))), Is.True, "Outnumbered: the side may be the raid");
            Assert.That(D.RaidReadMayChange(Of(Facts(1, [Foe(61)]))), Is.False, "StrongEnemy does not depend on the side");
            Assert.That(D.RaidReadMayChange(Of(Facts(2, Foes(1, 50)) with { SinceGroupDeath = 1_000 })), Is.False, "GroupDeath");
            Assert.That(D.RaidReadMayChange(Of(Facts(2, Foes(1, 50)) with { Side = Mates(2, 40) })), Is.False, "GroupHurt");
            Assert.That(D.RaidReadMayChange(Of(Facts(2, Foes(1, 50)) with { Companion = true, SincePlayerLongCooldown = 1_000 })), Is.False, "PlayerCooldown");
            Assert.That(D.RaidReadMayChange(Of(Facts(2, Foes(1, 50)) with { Enabled = false })), Is.False, "the switch off");
        });

        [Test]
        public void GatherAsksTheDecisionBeforeTheCostlyRaidCheck()
        {
            string world = Find(Path.Combine("GameServer", "bots", "BotFightDanger.World.cs"));
            Assert.That(world, Does.Contain("if (!RaidReadMayChange(read) || !InRaid(bot, player))"),
                "the decision comes first, so a strong enemy, a death or a hurt group never walks the raid (a source pin: Gather needs a live bot)");
        }

        // ---- the order of the reasons ---------------------------------------------------------------------------------

        /// <summary>
        /// Which pairs of lines can match together with the new one: every line can (the new line needs only enemies of
        /// another realm at the bot's side's size). The earlier lines of the order (the switch, a strong enemy, outnumbered
        /// 2:1) win over it; every later line (a group death, a hurt group, a raider's death, a hurt raid, a companion's
        /// player's cooldown) loses to it. Each pair is built from facts the game produces.
        /// </summary>
        [Test]
        public void TheNewLineComesAfterOutnumberedAndBeforeTheDeathAndHurtLines() => Assert.Multiple(() =>
        {
            BotFightFacts even = Facts(2, Foes(2, 50));
            Assert.That(Read(even).Reason, Is.EqualTo(R.EnemyRealmGroup), "alone it is the reason");
            Assert.That(R.Outnumbered, Is.LessThan(R.EnemyRealmGroup));
            Assert.That(R.EnemyRealmGroup, Is.LessThan(R.GroupDeath));

            Assert.That(Read(even with { Enabled = false }).Reason, Is.EqualTo(R.SwitchOff), "with the switch: the switch off wins");
            // a purple enemy player: strong, and one head on a solo bot
            Assert.That(Read(Facts(1, [Foe(61)])).Reason, Is.EqualTo(R.StrongEnemy), "with a strong enemy: strong wins");
            Assert.That(Read(Facts(1, Foes(2, 50))).Reason, Is.EqualTo(R.Outnumbered), "with 2:1: outnumbered wins (both match)");
            Assert.That(Read(even with { SinceGroupDeath = 5_000 }).Reason, Is.EqualTo(R.EnemyRealmGroup), "with a group death: the new line wins");
            Assert.That(Read(even with { Side = Mates(2, 40) }).Reason, Is.EqualTo(R.EnemyRealmGroup), "with a hurt group: the new line wins");

            BotFightFacts raid = Facts(8, Foes(30, 50)) with { InRaid = true, Raiders = Mates(30) };
            Assert.That(Read(raid with { SinceRaidDeath = 5_000 }).Reason, Is.EqualTo(R.EnemyRealmGroup), "with a raider's death: the new line wins");
            Assert.That(Read(raid with { Raiders = Mates(20).Concat(Mates(10, 40)).ToList() }).Reason, Is.EqualTo(R.EnemyRealmGroup),
                "with a hurt raid: the new line wins");
            Assert.That(Read(even with { Companion = true, SincePlayerLongCooldown = 5_000 }).Reason, Is.EqualTo(R.EnemyRealmGroup),
                "with a companion's player's long cooldown: the new line wins");

            // and with none of the earlier lines the later ones still report themselves
            BotFightFacts fewer = Facts(2, Foes(1, 50));
            Assert.That(Read(fewer with { SinceGroupDeath = 5_000 }).Reason, Is.EqualTo(R.GroupDeath));
            Assert.That(Read(fewer with { Side = Mates(2, 40) }).Reason, Is.EqualTo(R.GroupHurt));
        });

        [Test]
        public void TheDecisionIsDeterministicAndTheRowNamesTheNewReason()
        {
            BotFightFacts facts = Facts(2, Foes(2, 50));
            BotFightDangerRead a = Read(facts), b = Read(facts);
            Assert.That(a, Is.EqualTo(b));
            string row = D.Row(false, "gamebot", 12, 50, "SpeedOfSound", 0, 1_800_000, a, 1);
            Assert.That(row, Does.Contain("action=held").And.Contain("reason=EnemyRealmGroup").And.Contain("ability=SpeedOfSound"));
            Assert.That(D.Row(true, "gamebot", 12, 50, "BunkerOfFaith", 0, 1_800_000, a, 1), Does.Contain("action=released").And.Contain("reason=EnemyRealmGroup"));
        }

        // ---- rules B and C: which actives wait ----------------------------------------------------------------------------

        /// <summary>The call site's decision (UseActives): the active's own trigger fired, then the danger read lets it go or holds it.</summary>
        private static bool Starts(string key, bool ownTriggerFires, BotFightDangerRead read, long reuseMilliseconds = 1_800_000) =>
            ownTriggerFires && D.Allows(reuseMilliseconds, D.KeepsOwnTrigger(key), read);

        [Test]
        public void TheThreeGatedActivesStartOnlyWhenTheirOwnTriggerFiresAndTheFightIsDangerous() => Assert.Multiple(() =>
        {
            BotFightDangerRead calm = Read(Facts(8, Foes(7, 50)));
            BotFightDangerRead hot = Read(Facts(8, Foes(8, 50)));
            Assert.That(calm.Dangerous, Is.False);
            Assert.That(hot.Reason, Is.EqualTo(R.EnemyRealmGroup));

            // each active's own trigger, from the pure rule the live code calls
            bool charge = RvrRealmActives.SpeedOfSoundWanted(RvrStance.Engage, true, 1_500, 3);
            bool moc = RvrRealmActives.MasteryOfConcentrationWanted(true, 2, true, true);
            bool bunker = RvrRealmActives.BunkerOfFaithWanted(true, 1, 3);
            Assert.That(charge && moc && bunker, Is.True, "the three own triggers fire");

            foreach ((string key, bool trigger) in new[]
                     { (RvrRealmActives.SpeedOfSound, charge), (RvrRealmActives.MasteryOfConcentration, moc), (RvrRealmActives.BunkerOfFaith, bunker) })
            {
                Assert.That(Starts(key, trigger, calm), Is.False, key + " held in a fight that is not dangerous");
                Assert.That(Starts(key, trigger, hot), Is.True, key + " released when the fight is dangerous");
                Assert.That(Starts(key, false, hot), Is.False, key + " still needs its own trigger");
                Assert.That(Starts(key, trigger, hot with { Reason = R.StrongEnemy }), Is.True, key + " released by any danger line");
            }
        });

        [Test]
        public void TrueSightVanishPerfectRecoveryAndTheRetreatSpeedOfSoundAreNeverHeld() => Assert.Multiple(() =>
        {
            BotFightDangerRead calm = Read(Facts(8, Foes(7, 50)));
            Assert.That(calm.Dangerous, Is.False);
            // True Sight (71A): one enemy assassin on a duo
            bool trueSight = RvrRealmActives.TrueSightWanted(1, false);
            // Perfect Recovery: a mate lies dead, in sight, in a fight
            bool recovery = RvrRealmActives.PerfectRecoveryWanted(true, false, [new RvrRealmActives.Fallen(RvrRole.Melee, 500, true, false)]);
            // Vanish on a retreat (#531), and Speed of Sound on a retreat
            bool vanish = RvrRealmActives.VanishWanted(true, 1_000, false);
            bool run = RvrRealmActives.SpeedOfSoundOnRunWanted(true, 1_000, false);
            Assert.That(trueSight && recovery && vanish && run, Is.True, "the four own triggers fire");

            Assert.That(Starts(RvrRealmActives.TrueSight, trueSight, calm), Is.True, "True Sight");
            Assert.That(Starts(RvrRealmActives.PerfectRecovery, recovery, calm), Is.True, "Perfect Recovery");
            Assert.That(Starts(RvrRealmActives.Vanish, vanish, calm), Is.True, "Vanish");
            // Speed of Sound on a retreat never reaches the danger read at all: the key is gated only on the charge, in UseActives
            string actives = Find(Path.Combine("GameServer", "bots", "autonomous", "RvrRealmActives.cs"));
            foreach (string name in new[] { "public static bool TryVanishOnRetreat(GameBot bot)", "public static bool TrySpeedOfSoundOnRetreat(GameBot bot)" })
            {
                string method = Between(actives, name, "return true;");
                Assert.That(method, Does.Not.Contain("BotFightDanger"), name + " is not asked of the danger read");
                Assert.That(method, Does.Contain("Execute(bot,"), name + " executes directly");
            }
            string use = Between(Find(Path.Combine("GameServer", "bots", "autonomous", "AutonomousBotRealmAbilities.cs")),
                "public static void UseActives(GameBot bot)", "internal static string ShortName(");
            Assert.That(use, Does.Contain("BotFightDanger.Holds(bot, ShortName(ability), reuse, ownTrigger)"), "the one place the gated three are decided");
            // the gated three are executed as effects on the bot, not cast as spells, so the cast pass is not involved
            string execute = Between(actives, "public static bool Execute(GameBot bot, TimedRealmAbility ability)", "/// <summary>The Perfect Recovery rez");
            string gatedCases = Between(execute, "case SpeedOfSound:", "case PerfectRecovery:");
            Assert.That(gatedCases, Does.Not.Contain("CastSpell"), "Speed of Sound, Mastery of Concentration and Bunker of Faith start no spell");
            Assert.That(Between(execute, "case PerfectRecovery:", "case TrueSight:"), Does.Contain("bot.CastSpell(rez, GlobalSpellsLines.RealmSpellsSpellLine, handler, false)"),
                "Perfect Recovery is the one fight-plan active cast as a spell, with its handler");
        });

        [Test]
        public void PerfectRecoverysCastStillKeepsItsOwnTriggerAtTheSpellGateAndNeedsNoPass() => Assert.Multiple(() =>
        {
            Spell rez = RvrRealmActives.PerfectRecoverySpell(50, 1800);
            Assert.That(D.KeepsOwnTrigger(RvrRealmActives.PerfectRecovery), Is.True);
            Assert.That(D.SpellKeepsOwnTrigger(rez, true, false), Is.True, "the cast carries the ability's handler");
            Assert.That(D.SpellKeepsOwnTrigger(rez, false, false), Is.True, "and is a resurrection by itself");
            Assert.That(D.NeedsCastPass(true, rez, true, false), Is.False, "a resurrection is exempt by the spell alone: no pass is needed at the cast start");
        });

        [Test]
        public void WithTheSwitchOffNothingIsHeld() => Assert.Multiple(() =>
        {
            BotFightDangerRead off = Read(Facts(8, Foes(1, 50)) with { Enabled = false });
            Assert.That((off.Dangerous, off.Reason), Is.EqualTo((true, R.SwitchOff)));
            foreach (string key in RvrRealmActives.Keys)
                Assert.That(Starts(key, true, off), Is.True, key + " is not held with the switch off");
        });

        [Test]
        public void TheSwitchIsTheExistingOneAndNoSettingOrUpgradeWasAdded()
        {
            Assert.That(D.PropertyKey, Is.EqualTo("bot_long_cooldowns_dangerous_only"));
            string world = Find(Path.Combine("GameServer", "bots", "BotFightDanger.World.cs"));
            Assert.That(world, Does.Contain("BotRealm = bot.Realm"), "the read gives the pure rule the bot's realm");
            Assert.That(world, Does.Contain("IsPlayerOrBot = living is GamePlayer or GameBot"), "and tells a player or bot from a monster");
        }

        // ---- source pins ---------------------------------------------------------------------------------------------------

        private static string Find(string relative)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, relative)))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, relative + " found");
            return File.ReadAllText(Path.Combine(dir!, relative)).Replace("\r\n", "\n");
        }

        private static string Between(string text, string from, string to)
        {
            int start = text.IndexOf(from, StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), from);
            int end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
            Assert.That(end, Is.GreaterThan(start), to);
            return text.Substring(start, end - start);
        }
    }

    /// <summary>The live check: a gated active through the real path, on real gamebots and the rehearsal world's clock.</summary>
    [TestFixture, NonParallelizable, Category("Rehearsal")]
    public sealed class UT_RealmActivesDangerous1192Live
    {
        [Test]
        public void BunkerOfFaithDoesNotStartAgainstASmallerEnemyGroup()
        {
            var r = DOL.GS.Tests.Rehearsal.RvrFightRehearsal.BunkerOfFaithAgainst(520, 1);
            TestContext.Progress.WriteLine(r.Row);
            Assert.Multiple(() =>
            {
                Assert.That(r.Wanted, Is.True, "its own trigger fires (a mate lies dead, the group is in contact): " + r.Row);
                Assert.That(r.Dangerous, Is.False, "one enemy against a side of two is not dangerous: " + r.Row);
                Assert.That(r.EffectOnBot, Is.False, "the held active did not start: " + r.Row);
                Assert.That(r.TimerMs, Is.Zero, "and its reuse timer did not run: " + r.Row);
            });
        }

        [Test]
        public void BunkerOfFaithStartsAgainstAnEqualEnemyGroupAndItsEffectAndTimerRun()
        {
            var r = DOL.GS.Tests.Rehearsal.RvrFightRehearsal.BunkerOfFaithAgainst(520, 2);
            TestContext.Progress.WriteLine(r.Row);
            Assert.Multiple(() =>
            {
                Assert.That(r.Wanted, Is.True, r.Row);
                Assert.That(r.Dangerous, Is.True, r.Row);
                Assert.That(r.Reason, Is.EqualTo(BotFightDangerReason.EnemyRealmGroup), "the new line released it: " + r.Row);
                Assert.That((r.Enemies, r.Side), Is.EqualTo((2, 2)), r.Row);
                Assert.That(r.EffectOnBot, Is.True, "the effect is on the Cleric: " + r.Row);
                Assert.That(r.TimerMs, Is.GreaterThan(29 * 60_000L), "and its 30-minute timer runs: " + r.Row);
            });
        }

        [Test]
        public void AGroupInsideALargerRaidIsNotMetByAnEqualEnemyGroupButTheSameGroupAloneIs()
        {
            var alone = DOL.GS.Tests.Rehearsal.RvrFightRehearsal.RaidSideRead(520, 3, inRaid: false);
            var raid = DOL.GS.Tests.Rehearsal.RvrFightRehearsal.RaidSideRead(520, 3, inRaid: true);
            TestContext.Progress.WriteLine(alone.Row + "\n" + raid.Row);
            Assert.Multiple(() =>
            {
                Assert.That(alone.Read.Reason, Is.EqualTo(BotFightDangerReason.EnemyRealmGroup), "control, no raid: 3 on 3: " + alone.Row);
                Assert.That(raid.Read.Dangerous, Is.False, "in a raid of eight, 3 enemies are not the size of the side: " + raid.Row);
                Assert.That(raid.Read.Raiders, Is.GreaterThanOrEqualTo(8), "the raid read ran and found the raiders: " + raid.Row);
            });
        }

        [Test]
        public void AGroupInsideALargerRaidIsNotOutnumberedByTwiceItsSizeButTheSameGroupAloneIs()
        {
            var alone = DOL.GS.Tests.Rehearsal.RvrFightRehearsal.RaidSideRead(520, 6, inRaid: false);
            var raid = DOL.GS.Tests.Rehearsal.RvrFightRehearsal.RaidSideRead(520, 6, inRaid: true);
            TestContext.Progress.WriteLine(alone.Row + "\n" + raid.Row);
            Assert.Multiple(() =>
            {
                Assert.That(alone.Read.Reason, Is.EqualTo(BotFightDangerReason.Outnumbered), "control, no raid: 6 on 3: " + alone.Row);
                Assert.That(raid.Read.Dangerous, Is.False, "in a raid of eight, 6 enemies are neither twice nor the size of the side: " + raid.Row);
            });
        }
    }
}
