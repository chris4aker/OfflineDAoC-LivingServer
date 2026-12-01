using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DAoCLivingServer.Shared;
using NUnit.Framework;
using W = DOL.GS.BotWeaponSetPolicy;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #879 item 2: a tank specced for weapon and shield took the two-hander, because the trained-set rule compared only
    /// the two weapon lines. A shield in the left hand trained to half the bot's level now counts. Every melee bot type
    /// (gamebots, /spawn, /bot and hired companions; a hired companion's readied set still comes first). Tests only until
    /// seen in a PC log.
    /// </summary>
    [TestFixture]
    public class UT_WeaponSetShields879
    {
        private static bool? Set(int twoHand, int oneHand, int shields, int level = 50, bool shield = true, bool dualWield = false,
            bool build = false, bool companion = false) =>
            W.TrainedSet(twoHand, oneHand, dualWield, shield, shields, level, build, companion);

        [Test]
        public void ASwordAndShieldSpecTakesTheShield() => Assert.Multiple(() =>
        {
            Assert.That(Set(50, 50, 42), Is.False, "Midgard Warrior: Sword 50 for both sets, Shields 42");
            Assert.That(Set(50, 50, 50), Is.False, "Midgard Warrior: Sword 50, Shields 50 (the build's Is2H no longer decides)");
            Assert.That(Set(44, 39, 50), Is.False, "Armsman respecced: Polearm 44, Slash 39, Shields 50");
            Assert.That(Set(39, 50, 42), Is.False, "Armsman one-hand hybrid: Slash 50, Polearm 39, Shields 42");
            Assert.That(Set(0, 50, 50), Is.False, "Armsman sword and board");
        });

        [Test]
        public void ATwoHandSpecKeepsTheTwoHander() => Assert.Multiple(() =>
        {
            Assert.That(Set(50, 39, 42), Is.True, "Armsman two-hand hybrid: Polearm 50, Slash 39, Shields 42");
            Assert.That(Set(44, 39, 42), Is.True, "Hero: Large Weapons 44, Blades 39, Shields 42");
            Assert.That(Set(50, 50, 1), Is.Null, "Midgard two-hand Warrior (Parry, no Shields): the build decides, as before");
            Assert.That(Set(50, 50, 42, build: true), Is.True, "a two-handed build on one Midgard line with Shields close: the build");
            Assert.That(Set(50, 34, 20), Is.True, "Shields 20 at level 50 is not a shield spec: the weapon lines decide");
        });

        [Test]
        public void WithoutAShieldTheWeaponLinesDecideAsBefore() => Assert.Multiple(() =>
        {
            Assert.That(Set(50, 39, 50, shield: false), Is.True);
            Assert.That(Set(39, 50, 50, shield: false), Is.False);
            Assert.That(Set(50, 50, 50, shield: false), Is.Null);
            Assert.That(Set(50, 30, 50, shield: false, dualWield: true), Is.Null, "a dual-wield set: no opinion");
        });

        [Test]
        public void TheShieldCountsFromHalfTheLevel() => Assert.Multiple(() =>
        {
            Assert.That(Set(20, 20, 10, level: 20), Is.False, "Shields 10 at level 20");
            Assert.That(Set(20, 20, 9, level: 20), Is.Null, "Shields 9 at level 20: not yet");
        });

        [Test]
        public void ATwoHandedBuildKeepsItsTwoHanderWhereTheLinesAreClose() => Assert.Multiple(() =>
        {
            // Review of #904: era build paladin-chants-shld-2h ("Two-handed hybrid", 10% of Paladin gamebots).
            Assert.That(Set(39, 31, 42, build: true), Is.True, "paladin-chants-shld-2h: Two Handed 39, Slash 31, Shields 42");
            Assert.That(Set(37, 33, 42, build: true), Is.True, "with its jitter: 2 points from Two Handed to Slash");
            Assert.That(Set(39, 31, 44, build: true), Is.True, "with its jitter: 2 points to Shields");
            Assert.That(Set(16, 12, 17, level: 20, build: true), Is.True, "on its way to 50 (level 20)");
            Assert.That(Set(8, 6, 9, level: 10, build: true), Is.True, "level 10, rounding");
            Assert.That(Set(39, 31, 42, build: false), Is.False, "the same points without the declared build: the shield");
            Assert.That(Set(30, 29, 50, build: true), Is.False, "Shields far above the two-hander: the shield even so");
            Assert.That(Set(31, 39, 42, build: true), Is.False, "the one-hand line above the two-hand line: the shield");
            Assert.That(W.ShieldCloseToTwoHand(42, 39), Is.True);
            Assert.That(W.ShieldCloseToTwoHand(50, 30), Is.False);
        });

        /// <summary>
        /// Owner 92A (2026-12-01): a companion (/spawn, /raid, /bot or hired) follows what it trained. With Shields close to
        /// its two-hand line or above it, the shield, whatever its template declares; only Shields clearly below the
        /// two-hand line leaves it the two-hander.
        /// </summary>
        [Test]
        public void ACompanionFollowsWhatItTrained() => Assert.Multiple(() =>
        {
            Assert.That(Set(44, 39, 50, build: true, companion: true), Is.False, "Shields 50 against Two Handed 44: the shield");
            Assert.That(Set(44, 39, 50, build: false, companion: true), Is.False);
            Assert.That(Set(39, 31, 42, build: true, companion: true), Is.False,
                "a companion trained like paladin-chants-shld-2h: the shield (a gamebot keeps the two-hander)");
            Assert.That(Set(44, 39, 42, build: true, companion: true), Is.False, "Shields 42 close to Large Weapons 44: the shield");
            Assert.That(Set(50, 50, 50, build: true, companion: true), Is.False,
                "a respecced Midgard companion (one Sword line, Shields 50): the shield, not the template's two-hander");
            Assert.That(Set(50, 39, 42, build: true, companion: true), Is.True, "Polearm 50 well above Shields 42: the polearm");
            Assert.That(Set(50, 34, 20, companion: true), Is.True, "Shields not trained to half its level: the weapon lines");
            Assert.That(Set(30, 40, 10, companion: true), Is.False);
            Assert.That(W.ShieldClearlyBelowTwoHand(42, 50), Is.True);
            Assert.That(W.ShieldClearlyBelowTwoHand(42, 44), Is.False);
            Assert.That(W.ShieldClearlyBelowTwoHand(50, 44), Is.False);
        });

        [Test]
        public void TheSameTrainingAGamebotKeepsItsBuild() => Assert.Multiple(() =>
        {
            Assert.That(Set(39, 31, 42, build: true, companion: false), Is.True, "gamebot paladin-chants-shld-2h: the two-hander");
            Assert.That(Set(44, 39, 42, build: true, companion: false), Is.True);
            Assert.That(Set(44, 39, 50, build: true, companion: false), Is.True, "close enough for its declared build");
            Assert.That(Set(44, 39, 50, build: false, companion: false), Is.False, "no two-handed build: the shield");
        });

        [Test]
        public void AHiredCompanionsReadiedSetStillWins() => Assert.Multiple(() =>
        {
            Assert.That(W.Choose(eActiveWeaponSlot.TwoHanded, false, Set(44, 39, 50, companion: true), false), Is.True);
            Assert.That(W.Choose(eActiveWeaponSlot.Standard, false, Set(50, 39, 20, companion: true), true), Is.False);
        });

        /// <summary>
        /// Every era build that trains a shield to half its level keeps the set its family declares, at 50 and with the
        /// catalog's jitter: the two-handed families (Armsman, Hero, Paladin two-hand hybrids) their two-hander, every
        /// other family its shield.
        /// </summary>
        [Test]
        public void EveryEraBuildKeepsItsDeclaredSet()
        {
            EraBuildCatalog catalog = EraBuildCatalog.Default;
            Assume.That(catalog.IsLoaded, Is.True);
            int checkedBuilds = 0;
            bool sawPaladin = false;
            foreach (EraBuild build in catalog.Classes.SelectMany(c => c.Builds))
            {
                var cls = (eCharacterClass)catalog.GetClass(build.ClassName).ClassId;
                if (build.Family.Contains("DualWield"))
                    continue;
                for (ulong seed = 0; seed < 40; seed++)
                {
                    IReadOnlyList<KeyValuePair<string, int>> specs = seed == 0 ? build.Specs : catalog.Jitter(build, seed, out _);
                    BotSpec plan = BotSpec.FromEraBuild(cls, build, specs, 5000 + (long)seed);
                    if (plan == null || plan.WeaponTwoType == 0 || plan.WeaponOneType == 0)
                        break;
                    int Spec(string line) => Math.Max(1, specs.Where(e => e.Key == line).Select(e => e.Value).DefaultIfEmpty(1).Max());
                    string twoLine = SkillBase.ObjectTypeToSpec(plan.WeaponTwoType), oneLine = SkillBase.ObjectTypeToSpec(plan.WeaponOneType);
                    if (twoLine == null || oneLine == null || twoLine == oneLine || !W.ShieldTrainedForGuard(Spec(Specs.Shields), 50))
                        break;
                    bool twoHanded = W.Choose(null, false,
                        W.TrainedSet(Spec(twoLine), Spec(oneLine), false, true, Spec(Specs.Shields), 50, plan.Is2H), plan.Is2H);
                    Assert.That(twoHanded, Is.EqualTo(plan.Is2H),
                        $"{build.Id} seed {seed}: {twoLine} {Spec(twoLine)}, {oneLine} {Spec(oneLine)}, Shields {Spec(Specs.Shields)}");
                    checkedBuilds++;
                    sawPaladin |= build.Id == "paladin-chants-shld-2h";
                }
            }
            Assert.That(checkedBuilds, Is.GreaterThan(0));
            Assert.That(sawPaladin, Is.True, "paladin-chants-shld-2h is checked");
        }

        /// <summary>
        /// The live wiring: the bot's choice reads the shield and its Shields points and passes the declared build on. This
        /// fails if TrainedSet(GameBot) goes back to the weapon lines alone, or PreferTwoHanded stops passing the build.
        /// </summary>
        [Test]
        public void TheBotsChoiceIsWiredToTheShieldAndTheBuild()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "GameServer", "bots", "BotWeaponSetPolicy.cs")))
                dir = Path.GetDirectoryName(dir);
            Assume.That(dir, Is.Not.Null, "the sources are next to the tests");
            string source = File.ReadAllText(Path.Combine(dir, "GameServer", "bots", "BotWeaponSetPolicy.cs")).Replace("\r\n", "\n");
            int start = source.IndexOf("public static bool? TrainedSet(GameBot bot, bool twoHandedBuild)", System.StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThan(0), "TrainedSet(GameBot) takes the build");
            string body = source[start..source.IndexOf("public static bool? TrainedSet(int", start, System.StringComparison.Ordinal)];
            Assert.That(body, Does.Contain("bool shield = leftHand != null && leftHand.Object_Type == (int)eObjectType.Shield;"));
            Assert.That(body, Does.Contain(
                "return TrainedSet(TrainedSpec(bot, twoHand), TrainedSpec(bot, rightHand), leftHand != null && !shield,\n" +
                "                shield, shield ? bot.GetBaseSpecLevel(Specs.Shields) : 0, bot.Level, twoHandedBuild, IsCompanion(bot));"));
            Assert.That(source, Does.Contain(
                "public static bool IsCompanion(GameBot bot) => bot != null && (!bot.IsAutonomousWorldBot || bot.IsHiredCompanion);"));
            Assert.That(source, Does.Contain("GuardDuty(bot), TrainedSet(bot, twoHandedBuild), twoHandedBuild)"));
        }

        [Test]
        public void ThePlayersReadiedSetStillComesFirst() =>
            Assert.That(W.Choose(eActiveWeaponSlot.TwoHanded, false, Set(44, 39, 50), false), Is.True);
    }
}
