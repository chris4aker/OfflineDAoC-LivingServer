using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DOL.GS;
using DOL.GS.SkillHandler;
using NUnit.Framework;
using D = DOL.GS.BotFightDanger;
using R = DOL.GS.BotFightDangerReason;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1070: a bot (companion or gamebot) uses a long cooldown, a reuse of 2 minutes or more, only in a dangerous fight.
    /// The decision is pure (<see cref="BotFightDanger.Read"/>): the same facts always give the same answer.
    /// </summary>
    [TestFixture]
    public class UT_ThreatScaledCooldowns1070
    {
        private const long Berserk = BerserkAbilityHandler.REUSE_TIMER, Stag = StagAbilityHandler.REUSE_TIMER;

        private static RvrCombatant Head(int level, int health = 100, bool pet = false) =>
            new() { Level = level, HealthPercent = health, IsPet = pet };

        private static List<RvrCombatant> Heads(int count, int level, int health = 100) =>
            Enumerable.Range(0, count).Select(_ => Head(level, health)).ToList();

        /// <summary>A bot of <paramref name="level"/> with <paramref name="side"/> on its side (itself included), all at full health.</summary>
        private static BotFightFacts Facts(int level, int side, IEnumerable<RvrCombatant> enemies) => new()
        {
            BotLevel = level,
            Side = Heads(side, level),
            Enemies = enemies.ToList(),
        };

        private static BotFightDangerRead Read(BotFightFacts facts) => D.Read(facts);

        // ---- the con table the rule stands on ---------------------------------------------------------------------------

        [Test]
        public void TheConTableIsThePlayersOwn() => Assert.Multiple(() =>
        {
            Assert.That(D.ConOf(50, 35), Is.EqualTo(ConColor.GREY));
            Assert.That(D.ConOf(50, 40), Is.EqualTo(ConColor.GREEN));
            Assert.That(D.ConOf(50, 45), Is.EqualTo(ConColor.BLUE));
            Assert.That(D.ConOf(50, 46), Is.EqualTo(ConColor.YELLOW));
            Assert.That(D.ConOf(50, 50), Is.EqualTo(ConColor.YELLOW));
            Assert.That(D.ConOf(50, 51), Is.EqualTo(ConColor.ORANGE));
            Assert.That(D.ConOf(50, 60), Is.EqualTo(ConColor.RED));
            Assert.That(D.ConOf(50, 61), Is.EqualTo(ConColor.PURPLE));
            Assert.That(D.ConOf(30, 36), Is.EqualTo(ConColor.RED), "the issue's level 36 example is still red to a level 30");
            Assert.That(D.ConOf(30, 37), Is.EqualTo(ConColor.PURPLE));
            Assert.That(D.Counts(ConColor.GREY) || D.Counts(ConColor.GREEN) || D.Counts(ConColor.BLUE), Is.False);
            Assert.That(D.Counts(ConColor.YELLOW) && D.Counts(ConColor.ORANGE) && D.Counts(ConColor.RED) && D.Counts(ConColor.PURPLE), Is.True);
        });

        // ---- what a long cooldown is ------------------------------------------------------------------------------------

        [Test]
        public void ALongCooldownIsAReuseOfTwoMinutesOrMore() => Assert.Multiple(() =>
        {
            Assert.That(D.LongCooldownMilliseconds, Is.EqualTo(120_000));
            Assert.That(D.IsLongCooldown(119_999), Is.False);
            Assert.That(D.IsLongCooldown(120_000), Is.True);
            Assert.That(D.IsLongCooldown(Berserk), Is.True, "Berserk: 7 minutes");
            Assert.That(D.IsLongCooldown(Stag), Is.True, "Stag: 15 minutes");
            Assert.That(D.IsLongCooldown(20_000), Is.False, "a 20 s spell recast is ordinary");
            Assert.That(D.IsLongCooldown(0), Is.False);
        });

        // ---- the issue's acceptance lines -------------------------------------------------------------------------------

        [Test]
        public void ABuffedEightManAgainstOneGreenAddIsNotDangerous()
        {
            BotFightDangerRead read = Read(Facts(50, 8, [Head(40)]));
            Assert.Multiple(() =>
            {
                Assert.That(read.Dangerous, Is.False);
                Assert.That(read.Reason, Is.EqualTo(R.NotDangerous));
                Assert.That(read.Enemies, Is.EqualTo(0), "the green add is not counted");
                Assert.That(read.HighestCon, Is.EqualTo(ConColor.GREEN), "but the log still says what it was");
                Assert.That(read.Side, Is.EqualTo(8));
                Assert.That(D.Allows(Berserk, false, read), Is.False, "no Berserk");
                Assert.That(D.Allows(Stag, false, read), Is.False, "no Stag");
                Assert.That(D.Allows(1_800_000, false, read), Is.False, "no realm active on a 30-minute reuse");
                Assert.That(D.Allows(240_000, false, read), Is.False, "no spell on a 4-minute recast");
                Assert.That(D.Allows(20_000, false, read), Is.True, "ordinary spells and styles are untouched");
            });
        }

        [Test]
        public void GreyGreenAndBlueEnemiesAreIgnoredInEveryCount() => Assert.Multiple(() =>
        {
            Assert.That(Read(Facts(50, 8, Heads(8, 45))).Dangerous, Is.False, "eight blue monsters on eight");
            Assert.That(Read(Facts(50, 8, Heads(40, 45))).Dangerous, Is.False, "forty blue monsters: still not counted");
            Assert.That(Read(Facts(50, 1, Heads(6, 40))).Dangerous, Is.False, "six greens on a solo bot");
            Assert.That(Read(Facts(50, 1, Heads(6, 20))).Dangerous, Is.False, "six greys on a solo bot");
            BotFightDangerRead mixed = Read(Facts(50, 1, Heads(5, 45).Append(Head(50))));
            Assert.That((mixed.Dangerous, mixed.Enemies), Is.EqualTo((false, 1)), "five blues and one yellow: one counted, 1:1");
            Assert.That(Read(Facts(50, 1, Heads(5, 45).Concat(Heads(2, 50)))).Reason, Is.EqualTo(R.Outnumbered),
                "the two yellows among them are 2:1 on a solo bot");
        });

        [Test]
        public void OutnumberedTwoToOneByYellowOrHigherIsDangerous() => Assert.Multiple(() =>
        {
            Assert.That(Read(Facts(50, 1, Heads(2, 50))).Reason, Is.EqualTo(R.Outnumbered), "a solo bot against two yellows");
            Assert.That(Read(Facts(50, 1, Heads(1, 50))).Dangerous, Is.False, "one yellow on a solo bot is an even fight");
            Assert.That(Read(Facts(50, 8, Heads(15, 50))).Dangerous, Is.False, "15 on 8 is under 2:1");
            Assert.That(Read(Facts(50, 8, Heads(16, 50))).Reason, Is.EqualTo(R.Outnumbered), "16 on 8");
            Assert.That(Read(Facts(50, 8, Heads(10, 50).Concat(Heads(6, 55)))).Reason, Is.EqualTo(R.Outnumbered), "yellow and orange together");
            Assert.That(Read(Facts(50, 8, Heads(15, 50).Append(Head(50, pet: true)))).Dangerous, Is.False, "an enemy's pet is not a head");
            Assert.That(Read(Facts(50, 8, Heads(8, 50))).Dangerous, Is.False, "an even eight on eight");
        });

        [Test]
        public void OneEnemyAtTwiceTheLevelOrPurpleIsDangerousAtEveryLevel() => Assert.Multiple(() =>
        {
            Assert.That(Read(Facts(20, 8, [Head(40)])).Reason, Is.EqualTo(R.StrongEnemy), "level 20 against 40: twice the level");
            Assert.That(Read(Facts(50, 8, [Head(75)])).Reason, Is.EqualTo(R.StrongEnemy), "level 50 against a level 75 dragon: purple, under 2x");
            Assert.That(Read(Facts(30, 8, [Head(37)])).Reason, Is.EqualTo(R.StrongEnemy), "level 30 against a purple 37");
            Assert.That(Read(Facts(50, 8, [Head(61)])).Reason, Is.EqualTo(R.StrongEnemy), "purple starts at 61 for a level 50");
            // 2x comes first only at the lowest levels: a level 2 bot's purple starts at 5, twice its level is 4 (red)
            Assert.That(D.ConOf(2, 4), Is.EqualTo(ConColor.RED));
            Assert.That(Read(Facts(2, 8, [Head(4)])).Reason, Is.EqualTo(R.StrongEnemy), "twice the level, before purple");
            Assert.That(Read(Facts(2, 8, [Head(3)])).Dangerous, Is.False, "orange and under 2x");
        });

        [Test]
        public void OneOrangeOrRedEnemyBelowTwiceTheLevelIsNotDangerousOnItsOwn() => Assert.Multiple(() =>
        {
            Assert.That(Read(Facts(50, 8, [Head(55)])).Dangerous, Is.False, "orange");
            Assert.That(Read(Facts(50, 8, [Head(60)])).Dangerous, Is.False, "red");
            Assert.That(Read(Facts(30, 8, [Head(36)])).Dangerous, Is.False, "red to a level 30");
            Assert.That(Read(Facts(50, 2, [Head(60)])).Dangerous, Is.False, "a duo on one red");
        });

        [Test]
        public void TheGroupTakingSevereDamageIsDangerous() => Assert.Multiple(() =>
        {
            BotFightFacts fine = Facts(50, 8, [Head(40)]);
            Assert.That(Read(fine with { Side = Heads(8, 50, 50) }).Dangerous, Is.False, "an average of exactly 50% is not under it");
            Assert.That(Read(fine with { Side = Heads(8, 50, 49) }).Reason, Is.EqualTo(R.GroupHurt));
            Assert.That(Read(fine with { Side = Heads(4, 50, 100).Concat(Heads(4, 50, 10)).ToList() }).Dangerous, Is.False, "four fine, four at 10%: 55%");
            Assert.That(Read(fine with { Side = Heads(3, 50, 100).Concat(Heads(5, 50, 10)).ToList() }).Reason, Is.EqualTo(R.GroupHurt), "43%");
            Assert.That(Read(fine with { Side = Heads(1, 50, 40) }).Reason, Is.EqualTo(R.GroupHurt), "a solo bot is its own group");
            Assert.That(Read(fine with { SinceGroupDeath = 0 }).Reason, Is.EqualTo(R.GroupDeath), "a member just died");
            Assert.That(Read(fine with { SinceGroupDeath = 30_000 }).Reason, Is.EqualTo(R.GroupDeath), "30 s ago");
            Assert.That(Read(fine with { SinceGroupDeath = 30_001 }).Dangerous, Is.False, "the death is older than 30 s");
            Assert.That(Read(fine with { SinceGroupDeath = -1 }).Dangerous, Is.False, "nobody died");
        });

        [Test]
        public void AFightThatTurnsDangerousReleasesTheCooldownOnThatLook()
        {
            // the same fight, looked at again: one green add on a full group, then the group drops under the line
            BotFightFacts start = Facts(50, 8, [Head(40)]);
            BotFightDangerRead first = Read(start);
            BotFightDangerRead still = Read(start with { Side = Heads(8, 50, 70) });
            BotFightDangerRead hurt = Read(start with { Side = Heads(8, 50, 45) });
            BotFightDangerRead healed = Read(start with { Side = Heads(8, 50, 90) });
            Assert.Multiple(() =>
            {
                Assert.That(D.Allows(Berserk, false, first), Is.False);
                Assert.That(D.Allows(Berserk, false, still), Is.False, "hurt, not severely");
                Assert.That(D.Allows(Berserk, false, hurt), Is.True, "Berserk fires on the look that sees the group under 50%");
                Assert.That(hurt.Reason, Is.EqualTo(R.GroupHurt));
                Assert.That(D.Allows(Berserk, false, healed), Is.False, "and is held again once the group is healed");
            });
        }

        [Test]
        public void ARaidThatIsHurtingIsDangerous()
        {
            BotFightFacts raid = Facts(50, 8, [Head(55)]) with { InRaid = true, Raiders = Heads(30, 50) };
            Assert.Multiple(() =>
            {
                Assert.That(Read(raid).Dangerous, Is.False, "thirty healthy raiders on one orange");
                Assert.That(Read(raid with { Raiders = Heads(21, 50).Concat(Heads(9, 50, 40)).ToList() }).Dangerous, Is.False, "9 of 30 under 50%");
                BotFightDangerRead third = Read(raid with { Raiders = Heads(20, 50).Concat(Heads(10, 50, 40)).ToList() });
                Assert.That((third.Reason, third.Raiders, third.RaidersHurt), Is.EqualTo((R.RaidHurt, 30, 10)), "a third of them");
                Assert.That(Read(raid with { Raiders = Heads(20, 50).Concat(Heads(10, 50, 50)).ToList() }).Dangerous, Is.False, "at 50%, not under");
                Assert.That(Read(raid with { SinceRaidDeath = 12_000 }).Reason, Is.EqualTo(R.RaidDeath), "a raider near died 12 s ago");
                Assert.That(Read(raid with { SinceRaidDeath = 30_001 }).Dangerous, Is.False);
                // outside a raid the raid lines never fire
                Assert.That(Read(raid with { InRaid = false, SinceRaidDeath = 1_000, Raiders = Heads(3, 50, 10) }).Dangerous, Is.False);
                // in a raid the bot's side is the raid around it: 16 yellows are 2:1 on a group of 8, not on 30 raiders
                Assert.That(Read(raid with { Enemies = Heads(16, 50) }).Dangerous, Is.False);
                Assert.That(Read(raid with { Enemies = Heads(60, 50) }).Reason, Is.EqualTo(R.Outnumbered));
                Assert.That(Read(raid with { InRaid = false, Enemies = Heads(16, 50) }).Reason, Is.EqualTo(R.Outnumbered));
            });
        }

        // ---- self-saves, companions, the switch -------------------------------------------------------------------------

        [Test]
        public void SelfSavesAndTheFightPlansActivesKeepTheirOwnTriggers()
        {
            BotFightDangerRead calm = Read(Facts(50, 8, [Head(40)]));
            Assert.Multiple(() =>
            {
                foreach (string key in new[] { AutonomousBotRealmAbilities.IgnorePain, AutonomousBotRealmAbilities.IgnorePainTank,
                             AutonomousBotRealmAbilities.SecondWind, AutonomousBotRealmAbilities.Purge, AutonomousBotRealmAbilities.PurgeReduced,
                             AutonomousBotRealmAbilities.FirstAid })
                {
                    Assert.That(D.KeepsOwnTrigger(key), Is.True, key);
                    Assert.That(D.Allows(1_800_000, D.KeepsOwnTrigger(key), calm), Is.True, key + " needs no dangerous fight");
                }
                // #1192 (owner, 2026-12-09, on #1070): of the open-field fight plan's six, True Sight, Vanish and Perfect
                // Recovery keep their own triggers; Speed of Sound on the charge, Mastery of Concentration and Bunker of Faith
                // also need a dangerous fight
                string[] gated = { RvrRealmActives.SpeedOfSound, RvrRealmActives.MasteryOfConcentration, RvrRealmActives.BunkerOfFaith };
                foreach (string key in RvrRealmActives.Keys)
                {
                    bool gate = gated.Contains(key);
                    Assert.That(D.KeepsOwnTrigger(key), Is.EqualTo(!gate), key);
                    Assert.That(D.Allows(900_000, D.KeepsOwnTrigger(key), calm), Is.EqualTo(!gate), key);
                }
                Assert.That(RvrRealmActives.Keys, Has.Length.EqualTo(6));
                // every active a bot can use today is accounted for; any other active on a long reuse waits
                foreach (string key in AutonomousBotRealmAbilities.UsableActives)
                    Assert.That(D.KeepsOwnTrigger(key), Is.EqualTo(!gated.Contains(key)), key);
                Assert.That(D.KeepsOwnTrigger("AtlasOF_RagingPower") || D.KeepsOwnTrigger("AtlasOF_SomeNewActive"), Is.False);
                Assert.That(D.Allows(900_000, D.KeepsOwnTrigger("AtlasOF_RagingPower"), calm), Is.False, "an active without a trigger of its own waits");
                Assert.That(D.KeepsOwnTrigger(Abilities.Berserk) || D.KeepsOwnTrigger(Abilities.Stag) || D.KeepsOwnTrigger(null), Is.False);
            });
        }

        [Test]
        public void ACompanionFollowsItsPlayersLongCooldown()
        {
            BotFightFacts calm = Facts(50, 8, [Head(40)]);
            Assert.Multiple(() =>
            {
                Assert.That(Read(calm with { Companion = true, SincePlayerLongCooldown = 0 }).Reason, Is.EqualTo(R.PlayerCooldown));
                Assert.That(Read(calm with { Companion = true, SincePlayerLongCooldown = D.PlayerCooldownWindowMilliseconds }).Reason,
                    Is.EqualTo(R.PlayerCooldown));
                Assert.That(Read(calm with { Companion = true, SincePlayerLongCooldown = D.PlayerCooldownWindowMilliseconds + 1 }).Dangerous,
                    Is.False, "the player's cooldown is old news");
                Assert.That(Read(calm with { Companion = true, SincePlayerLongCooldown = -1 }).Dangerous, Is.False, "the player used none");
                Assert.That(Read(calm with { Companion = false, SincePlayerLongCooldown = 0 }).Dangerous, Is.False,
                    "an autonomous gamebot does not follow a player's cooldown");
            });
        }

        [Test]
        public void TheSwitchOffGivesTodaysBehaviour()
        {
            BotFightDangerRead off = Read(Facts(50, 8, [Head(40)]) with { Enabled = false });
            Assert.Multiple(() =>
            {
                Assert.That((off.Dangerous, off.Reason), Is.EqualTo((true, R.SwitchOff)));
                Assert.That(D.Allows(Berserk, false, off), Is.True, "Berserk on a green add, as before #1070");
                Assert.That(D.Allows(Stag, false, off) && D.Allows(1_800_000, false, off), Is.True);
                Assert.That(Read(Facts(50, 1, []) with { Enabled = false }).Dangerous, Is.True, "with nothing in view too");
                Assert.That(Read(null).Reason, Is.EqualTo(R.ReadFailed), "a read that failed falls back to using the cooldowns");
                Assert.That(Read(null).Dangerous, Is.True);
            });
        }

        [Test]
        public void TheDecisionIsDeterministic()
        {
            BotFightFacts facts = Facts(47, 6, Heads(11, 48).Append(Head(40)));
            BotFightDangerRead first = Read(facts);
            for (int i = 0; i < 200; i++)
                Assert.That(Read(facts), Is.EqualTo(first));
            Assert.That(first.Dangerous, Is.False, "11 counted on 6");
            Assert.That(Read(Facts(47, 6, Heads(12, 48))).Reason, Is.EqualTo(R.Outnumbered));
        }

        [Test]
        public void EdgesNothingInViewAndAnEmptySide() => Assert.Multiple(() =>
        {
            BotFightDangerRead nothing = Read(new BotFightFacts { BotLevel = 50 });
            Assert.That((nothing.Dangerous, nothing.Enemies, nothing.Side, nothing.GroupHealth), Is.EqualTo((false, 0, 1, 100)),
                "the bot is always on its own side");
            Assert.That(nothing.HighestCon, Is.EqualTo(ConColor.UNKNOWN));
            Assert.That(Read(new BotFightFacts { BotLevel = 50, Enemies = null, Side = null, Raiders = null, InRaid = true }).Dangerous, Is.False);
            Assert.That(Read(new BotFightFacts { BotLevel = 50, Enemies = [Head(50), Head(50)] }).Reason, Is.EqualTo(R.Outnumbered));
            Assert.That(Read(Facts(50, 8, [Head(50)]) with { Side = Heads(7, 50).Append(Head(50, 100, pet: true)).ToList() }).Side,
                Is.EqualTo(7), "a pet is not a head on the bot's side either");
        });

        // ---- the log row ------------------------------------------------------------------------------------------------

        [Test]
        public void TheRowNamesTheReasonAndCarriesNoName()
        {
            BotFightDangerRead calm = Read(Facts(50, 8, [Head(40)]));
            string held = D.Row(false, "gamebot", 31, 50, "Berserk", 0, Berserk, calm, 100);
            Assert.That(held, Is.EqualTo("BOT_LONG_COOLDOWN action=held kind=gamebot classId=31 level=50 ability=Berserk spellId=0 " +
                "reuseSeconds=420 reason=NotDangerous enemies=0 highestCon=GREEN side=8 groupHealth=100 raiders=0 raidersHurt=0 region=100"));
            BotFightDangerRead many = Read(Facts(50, 1, Heads(2, 50)));
            string released = D.Row(true, "companion", 44, 50, "Spell", 1234, 600_000, many, 163);
            Assert.That(released, Is.EqualTo("BOT_LONG_COOLDOWN action=released kind=companion classId=44 level=50 ability=Spell spellId=1234 " +
                "reuseSeconds=600 reason=Outnumbered enemies=2 highestCon=YELLOW side=1 groupHealth=100 raiders=0 raidersHurt=0 region=163"));
            Assert.That(D.Row(false, "gamebot", 1, 50, "Stag", 0, Stag, Read(new BotFightFacts { BotLevel = 50 }), 1), Does.Contain(" highestCon=- "));
            Assert.That(D.RowMarker, Is.EqualTo("BOT_LONG_COOLDOWN"));
            Assert.That(held, Does.StartWith(D.RowMarker + " "));
        }

        [Test]
        public void AHeldCooldownIsLoggedOnceThenAtMostOnceAMinute() => Assert.Multiple(() =>
        {
            Assert.That(D.HeldLogDue(1_000_000, long.MinValue / 2, false), Is.True, "the first time");
            Assert.That(D.HeldLogDue(1_000_500, 1_000_000, true), Is.False, "not on every think");
            Assert.That(D.HeldLogDue(1_000_000 + D.HeldRelogMilliseconds - 1, 1_000_000, true), Is.False);
            Assert.That(D.HeldLogDue(1_000_000 + D.HeldRelogMilliseconds, 1_000_000, true), Is.True, "again after a minute");
            Assert.That(D.HeldLogDue(1_000_500, 1_000_000, false), Is.True, "another ability held is another row");
            Assert.That(D.RowsPerMinute, Is.EqualTo(30));
        });

        // ---- the call sites (source pins: the brain and the bot are not built in a unit test) --------------------------------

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

        [Test]
        public void BerserkAndStagAskBeforeTheyFire()
        {
            string brain = Find(Path.Combine("GameServer", "bots", "BotBrain.cs"));
            string berserk = Between(brain, "case Abilities.Berserk:", "case Abilities.Stag:");
            string stag = Between(brain, "case Abilities.Stag:", "#endregion");
            Assert.Multiple(() =>
            {
                Assert.That(berserk.IndexOf("if (BotFightDanger.Holds(BotBody, \"Berserk\", BerserkAbilityHandler.REUSE_TIMER))\n                                        break;", StringComparison.Ordinal),
                    Is.InRange(1, berserk.IndexOf("new BerserkECSGameEffect(", StringComparison.Ordinal)), "asked before the effect is built");
                Assert.That(berserk, Does.Contain("Body.DisableSkill(ab, BerserkAbilityHandler.REUSE_TIMER);"));
                Assert.That(stag.IndexOf("if (BotFightDanger.Holds(BotBody, \"Stag\", reuse))\n                                        break;", StringComparison.Ordinal),
                    Is.InRange(1, stag.IndexOf("new StagECSGameEffect(", StringComparison.Ordinal)), "asked before the effect is built");
                Assert.That(BerserkAbilityHandler.REUSE_TIMER, Is.EqualTo(420_000));
            });
        }

        [Test]
        public void TheRealmActivesAskAfterTheirOwnTrigger()
        {
            string actives = Find(Path.Combine("GameServer", "bots", "autonomous", "AutonomousBotRealmAbilities.cs"));
            string use = Between(actives, "public static void UseActives(GameBot bot)", "internal static string ShortName(");
            Assert.Multiple(() =>
            {
                int own = use.IndexOf("!Wanted(bot, ability.KeyName)) continue;", StringComparison.Ordinal);
                int danger = use.IndexOf("if (BotFightDanger.Holds(bot, ShortName(ability), reuse, ownTrigger)) continue;", StringComparison.Ordinal);
                int execute = use.IndexOf("ability.Execute(bot);", StringComparison.Ordinal);
                Assert.That(own, Is.GreaterThan(0));
                Assert.That(danger, Is.InRange(own, execute), "its own trigger first, then the danger check, then the use");
                Assert.That(use, Does.Contain("bool ownTrigger = BotFightDanger.KeepsOwnTrigger(ability.KeyName);"));
                Assert.That(use, Does.Contain("long reuse = ability.GetReUseDelay(ability.Level) * 1000L;"));
            });
        }

        [Test]
        public void SpellsAskAtTheCastBoundaryAndReadAsNotReadyToThePickers()
        {
            string bot = Find(Path.Combine("GameServer", "bots", "GameBot.cs"));
            string world = Find(Path.Combine("GameServer", "bots", "BotFightDanger.World.cs"));
            Assert.Multiple(() =>
            {
                Assert.That(bot, Does.Contain("if (BotFightDanger.HoldsSpell(this, spell, spellCastingAbilityHandler != null)) return false;"),
                    "a cast that carries a spell-casting ability handler is a realm ability's: not held");
                Assert.That(bot, Does.Contain("return left == 0 && skill is Spell held && BotFightDanger.HoldsSpell(this, held) ? BotFightDanger.HeldSpellMilliseconds : left;"));
                Assert.That(bot, Does.Contain("_castPass is { } pass && pass.Covers(spell, GameLoop.GameLoopTime)"), "the cast start reads the pass");
                Assert.That(bot, Does.Contain("_castPass = BotFightDanger.CastPass.For(spell, GameLoop.GameLoopTime);"), "CastSpell records it");
                Assert.That(world, Does.Contain("spell != null && IsLongCooldown(spell.RecastDelay) && Enabled && bot is { InCombat: true } &&"),
                    "only a long recast, only with the switch on, only in a fight");
                Assert.That(world, Does.Contain("if (bot == null || !Enabled || !IsLongCooldown(reuseMilliseconds) || keepsOwnTrigger)\n            return false;"),
                    "the switch off holds nothing");
            });
        }

        [Test]
        public void ThePlayersTimerIsOnlyNotedAndOnlyBotsAreGated()
        {
            string player = Find(Path.Combine("GameServer", "gameobjects", "GamePlayer.cs"));
            Assert.Multiple(() =>
            {
                Assert.That(player, Does.Contain("BotFightDanger.NotePlayerSkillTimer(this, duration);"));
                Assert.That(player.Split("BotFightDanger.").Length - 1, Is.EqualTo(1), "the player's own character is never gated");
                Assert.That(D.PropertyKey, Is.EqualTo("bot_long_cooldowns_dangerous_only"));
                Assert.That(DOL.GS.ServerProperties.Properties.BOT_LONG_COOLDOWNS_DANGEROUS_ONLY, Is.True, "on by default");
            });
        }

        // ---- the exemptions of the review of #1183 (owner decisions 1A and 2A, 2026-12-09) -----------------------------------

        private static Spell SpellOf(eSpellType type, int recastSeconds, eSpellTarget target = eSpellTarget.ENEMY) =>
            new(new DOL.Database.DbSpell { Name = type + " test", Type = type.ToString(), Target = target.ToString(), Range = 1500, RecastDelay = recastSeconds, Damage = 10 }, 50);

        [Test]
        public void ARealmAbilitysSpellCastIsNeverHeldBySpellGate() => Assert.Multiple(() =>
        {
            // a plain damage spell on a 30-minute recast isolates the realm-ability condition from the heal/resurrection one
            Spell plain = SpellOf(eSpellType.DirectDamage, 1800);
            Spell perfectRecovery = RvrRealmActives.PerfectRecoverySpell(50, 1800);
            Assert.That(D.SpellKeepsOwnTrigger(plain, true, false), Is.True, "a realm ability's cast keeps its own trigger");
            Assert.That(D.SpellKeepsOwnTrigger(perfectRecovery, true, false), Is.True, "Perfect Recovery's rez");
            Assert.That(D.SpellKeepsOwnTrigger(plain, false, false), Is.False, "control: the same spell without a realm ability is held");
            Assert.That(D.Allows(plain.RecastDelay, D.SpellKeepsOwnTrigger(plain, true, false), Read(Facts(50, 2, Heads(1, 50)))), Is.True);
            Assert.That(D.Allows(plain.RecastDelay, D.SpellKeepsOwnTrigger(plain, false, false), Read(Facts(50, 2, Heads(1, 50)))), Is.False);
        });

        [Test]
        public void ThreeYellowAddsReleaseTheInstantMezAndStunThroughTheAddControlPathOnly() => Assert.Multiple(() =>
        {
            // three yellow adds and the kill target against a group of eight: 4 against 8, a fight that is not dangerous
            BotFightDangerRead notDangerous = Read(Facts(50, 8, Heads(4, 50)));
            Assert.That(notDangerous.Dangerous, Is.False, "the fight is not dangerous");
            foreach (eSpellType type in new[] { eSpellType.Mesmerize, eSpellType.Stun })
            {
                Spell tenMinutes = SpellOf(type, 600);
                Assert.That(D.Allows(tenMinutes.RecastDelay, D.SpellKeepsOwnTrigger(tenMinutes, false, true), notDangerous), Is.True,
                    type + " through the add control path is released");
                Assert.That(D.Allows(tenMinutes.RecastDelay, D.SpellKeepsOwnTrigger(tenMinutes, false, false), notDangerous), Is.False,
                    type + " from another path is held");
            }
            Assert.That(D.SpellKeepsOwnTrigger(SpellOf(eSpellType.DirectDamage, 600), false, true), Is.False,
                "the add control path lets only a mesmerize or stun through");
            Assert.That(DOL.AI.Brain.BotBrain.IsAddControlSpell(SpellOf(eSpellType.Mesmerize, 600)), Is.True);
        });

        [Test]
        public void TheAddControlPathMarksTheBotWhileItChoosesAndCasts()
        {
            string brain = Find(Path.Combine("GameServer", "bots", "BotBrain.PveAddControl.cs"));
            Assert.Multiple(() =>
            {
                Assert.That(brain, Does.Contain("marked.PveAddControlCast = true;"));
                Assert.That(brain, Does.Contain("return TryPveAddControlCore();"));
                Assert.That(brain, Does.Contain("marked.PveAddControlCast = before;"), "put back in a finally");
                Assert.That(Find(Path.Combine("GameServer", "bots", "BotFightDanger.World.cs")),
                    Does.Contain("SpellKeepsOwnTrigger(spell, realmAbilityCast, bot.PveAddControlCast)"));
            });
        }

        [Test]
        public void HealsAndResurrectionsWithALongRecastAreNeverHeldButDamageIs() => Assert.Multiple(() =>
        {
            BotFightDangerRead notDangerous = Read(Facts(50, 2, Heads(1, 50)));
            foreach (eSpellType type in new[] { eSpellType.Heal, eSpellType.CombatHeal, eSpellType.HealOverTime, eSpellType.OmniHeal,
                         eSpellType.SpreadHeal, eSpellType.PBAoEHeal, eSpellType.MercHeal, eSpellType.Resurrect })
            {
                Spell spell = SpellOf(type, 300, eSpellTarget.REALM);
                Assert.That(D.IsHealOrResurrection(spell), Is.True, type.ToString());
                Assert.That(D.Allows(spell.RecastDelay, D.SpellKeepsOwnTrigger(spell, false, false), notDangerous), Is.True,
                    type + " with a 5-minute recast is not held");
            }
            foreach (eSpellType type in new[] { eSpellType.DirectDamage, eSpellType.Lifedrain, eSpellType.Bolt })
            {
                Spell spell = SpellOf(type, 300);
                Assert.That(D.Allows(spell.RecastDelay, D.SpellKeepsOwnTrigger(spell, false, false), notDangerous), Is.False,
                    type + " with a 5-minute recast is still held");
            }
        });

        [Test]
        public void CuresAndBuffsAreNotPartOfTheHealDecisionAndStayGated() => Assert.Multiple(() =>
        {
            foreach (eSpellType type in new[] { eSpellType.CureAll, eSpellType.CureDisease, eSpellType.CurePoison, eSpellType.CureMezz,
                         eSpellType.CureNearsight, eSpellType.HealthRegenBuff, eSpellType.DamageAdd })
                Assert.That(D.IsHealOrResurrection(SpellOf(type, 300, eSpellTarget.REALM)), Is.False, type.ToString());
        });

        [Test]
        public void TheHealDecisionUsesTheServersOwnClassification()
        {
            string danger = Find(Path.Combine("GameServer", "bots", "BotFightDanger.cs"));
            Assert.That(danger, Does.Contain("spell.IsHealing && !BotGroupSupport.IsCure(spell.SpellType)"));
        }
    }

    [TestFixture]
    public class UT_ThreatScaledCooldowns1070CastPass
    {
        private static Spell SpellOf(eSpellType type, int recastSeconds, int id) =>
            new(new DOL.Database.DbSpell { SpellID = id, Name = type + " test", Type = type.ToString(), Target = eSpellTarget.ENEMY.ToString(), Range = 1500, RecastDelay = recastSeconds, Damage = 10 }, 50);

        [Test]
        public void APassIsNeededOnlyForALongSpellExemptByItsCallContext() => Assert.Multiple(() =>
        {
            Spell damage = SpellOf(eSpellType.DirectDamage, 1800, 1), shortDamage = SpellOf(eSpellType.DirectDamage, 60, 2);
            Spell mez = SpellOf(eSpellType.Mesmerize, 600, 3), heal = SpellOf(eSpellType.Heal, 600, 4);
            Assert.That(D.NeedsCastPass(true, damage, true, false), Is.True, "a realm ability's long spell");
            Assert.That(D.NeedsCastPass(true, mez, false, true), Is.True, "the add control's mesmerize");
            Assert.That(D.NeedsCastPass(true, damage, false, true), Is.False, "the add control passes only a mesmerize or stun");
            Assert.That(D.NeedsCastPass(true, damage, false, false), Is.False, "no exemption: held, no pass");
            Assert.That(D.NeedsCastPass(false, damage, true, false), Is.False, "switch off: never a pass");
            Assert.That(D.NeedsCastPass(true, shortDamage, true, false), Is.False, "a short recast needs none");
            Assert.That(D.NeedsCastPass(true, heal, true, false), Is.False, "a heal is exempt by the spell alone");
            Assert.That(D.NeedsCastPass(true, null, true, true), Is.False);
        });

        [Test]
        public void APassCoversItsOwnSpellUntilItExpiresAndNothingElse() => Assert.Multiple(() =>
        {
            Spell a = SpellOf(eSpellType.Mesmerize, 600, 10), b = SpellOf(eSpellType.Mesmerize, 600, 11);
            Spell copyOfA = SpellOf(eSpellType.Mesmerize, 600, 10);
            D.CastPass pass = D.CastPass.For(a, 1_000);
            Assert.That(pass.Covers(a, 1_000), Is.True);
            Assert.That(pass.Covers(copyOfA, 2_000), Is.True, "the same spell id");
            Assert.That(pass.Covers(b, 1_000), Is.False, "a different spell is never covered");
            Assert.That(pass.Covers(a, 1_000 + D.CastPassMilliseconds - 1), Is.True);
            Assert.That(pass.Covers(a, 1_000 + D.CastPassMilliseconds), Is.False, "expired");
            Assert.That(pass.Covers(null, 1_000), Is.False);
            Spell noIdA = SpellOf(eSpellType.Mesmerize, 600, 0), noIdB = SpellOf(eSpellType.Mesmerize, 600, 0);
            D.CastPass noId = D.CastPass.For(noIdA, 0);
            Assert.That(noId.Covers(noIdA, 1), Is.True, "no id: the same object");
            Assert.That(noId.Covers(noIdB, 1), Is.False, "no id: another object is not covered");
            Assert.That(D.CastPassMilliseconds, Is.EqualTo(3_000));
        });
    }

    /// <summary>The live check of the realm-ability exemption: real gamebots on the rehearsal world's clock.</summary>
    [TestFixture, NonParallelizable, Category("Rehearsal")]
    public sealed class UT_ThreatScaledCooldowns1070Live
    {
        [Test]
        public void PerfectRecoveryStillRaisesAMateDeadOverThirtySecondsInAnEvenFight()
        {
            var result = DOL.GS.Tests.Rehearsal.RvrFightRehearsal.PerfectRecoveryOnAMateDeadOverThirtySeconds(520);
            TestContext.Progress.WriteLine(result.Row);
            Assert.Multiple(() =>
            {
                Assert.That(result.GroupDeathAgeMs, Is.GreaterThan(BotFightDanger.DeathWindowMilliseconds), "the death is past the 30 s window: " + result.Row);
                Assert.That(result.NotDangerous, Is.True, "the fight reads as not dangerous: " + result.Row);
                Assert.That(result.GateHoldsPlainSpell, Is.True, "control: the gate holds a plain 30-minute spell in this fight: " + result.Row);
                Assert.That(result.GateLetsRealmAbilityThrough, Is.True, "a realm ability's cast is not held: " + result.Row);
                Assert.That(result.GateLetsRezThrough, Is.True, result.Row);
                Assert.That(result.Raised, Is.True, "Perfect Recovery raised the mate: " + result.Row);
            });
        }

        [Test]
        public void AnAddControlMezThroughTheQueueIsNotHeldAtTheCastStart()
        {
            var r = DOL.GS.Tests.Rehearsal.RvrFightRehearsal.AddControlMezThroughTheQueue(520);
            TestContext.Progress.WriteLine(r.Row);
            Assert.Multiple(() =>
            {
                Assert.That(r.NotDangerous, Is.True, "the fight reads as not dangerous: " + r.Row);
                Assert.That(r.ControlCast, Is.False, "control: the same spell cast directly is held: " + r.Row);
                Assert.That(r.ControlTimerRunning, Is.False, r.Row);
                Assert.That(r.Cast, Is.True, "marked as the add control's cast it is accepted: " + r.Row);
                Assert.That(r.TimerMs, Is.GreaterThan(60_000), "the spell's own recast timer runs, so the cast started: " + r.Row);
                Assert.That(r.EnemyMezzed, Is.True, "the enemy is mezzed: " + r.Row);
                Assert.That(r.OtherSpellTimerMs, Is.Zero, "another spell is not let through by the pass: " + r.Row);
            });
        }

        [Test]
        public void ARealmAbilitysDamageSpellThroughTheQueueIsNotHeldAtTheCastStart()
        {
            var r = DOL.GS.Tests.Rehearsal.RvrFightRehearsal.RealmAbilityDamageSpellThroughTheQueue(520);
            TestContext.Progress.WriteLine(r.Row);
            Assert.Multiple(() =>
            {
                Assert.That(r.NotDangerous, Is.True, r.Row);
                Assert.That(r.IsHealOrResurrection, Is.False, "the spell is damage: fix 3 does not apply: " + r.Row);
                Assert.That(r.WithoutHandler, Is.False, "control: without the handler it is held: " + r.Row);
                Assert.That(r.Cast, Is.True, r.Row);
                Assert.That(r.AbilityTimerMs, Is.GreaterThan(60_000), "the cast started: the ability's timer runs: " + r.Row);
            });
        }
    }
}
