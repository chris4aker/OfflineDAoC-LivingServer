using System.IO;
using System.Linq;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #879 item 1 ("red" buffs) and item 3 (a Runemaster's bladeturn chant, spec point blank spells): a companion's
    /// specialization spell lines reach the points it trained in the line, as a player's do, not 75% of its level whatever
    /// it trained. Owner 91A (2026-12-01): companions only (/spawn and /raid helpers, /bot and hired companions);
    /// autonomous gamebots keep the 75% estimate until it is tuned with raid reruns. Tests only until seen in a PC log.
    /// </summary>
    [TestFixture]
    public class UT_BotSpecSpells879
    {
        private static int Line(int trained, int level) => Specialization.BotSpecLineLevel(trained, level);

        [Test]
        public void ASpecLineReachesTheTrainedPoints() => Assert.Multiple(() =>
        {
            // Shaman Augmentation Spec: Shadow's Enlightenment (dex/qui) is level 47, Shadow's Wisdom 37.
            Assert.That(Line(50, 50), Is.EqualTo(50), "Augmentation 50 at level 50: every rank, Shadow's Enlightenment too");
            Assert.That(Line(50, 50), Is.GreaterThanOrEqualTo(47));
            // Runes of Suppression: Runic Guard (the first bladeturn chant) is level 26, Runic Wall 44.
            Assert.That(Line(30, 30), Is.GreaterThanOrEqualTo(26), "Suppression 30 at level 30 has the chant (75% of 30 was 22)");
            Assert.That(Line(50, 50), Is.GreaterThanOrEqualTo(44), "Suppression 50: Runic Wall (75% of 50 was 37)");
        });

        [Test]
        public void AnUntrainedLineGivesOnlyItsFirstSpells() => Assert.Multiple(() =>
        {
            Assert.That(Line(1, 50), Is.EqualTo(1), "a level 50 Runemaster with no Suppression: no spec bladeturn");
            Assert.That(Line(26, 50), Is.EqualTo(26), "a Darkness Runemaster with 26 Suppression: Runic Guard, not Runic Barrier (34)");
            Assert.That(Line(0, 50), Is.EqualTo(1), "never below 1");
        });

        [Test]
        public void NeverAboveTheBotsLevel() => Assert.Multiple(() =>
        {
            Assert.That(Line(60, 50), Is.EqualTo(50));
            Assert.That(Line(5, 0), Is.EqualTo(1));
        });

        [Test]
        public void CompanionsUseTheirTrainingGamebotsKeepTheEstimate() => Assert.Multiple(() =>
        {
            Assert.That(Specialization.UsesTrainedSpecLines(autonomousWorldBot: false, hiredCompanion: false), Is.True,
                "a /spawn helper or /bot companion");
            Assert.That(Specialization.UsesTrainedSpecLines(autonomousWorldBot: true, hiredCompanion: true), Is.True, "a hired companion");
            Assert.That(Specialization.UsesTrainedSpecLines(autonomousWorldBot: true, hiredCompanion: false), Is.False,
                "an autonomous gamebot (Epic Special Forces and buffbots included)");
            Assert.That(Specialization.BotSpecLineLevel(50, 50, companion: true), Is.EqualTo(50), "a companion: Suppression 50, Runic Wall");
            Assert.That(Specialization.BotSpecLineLevel(1, 50, companion: true), Is.EqualTo(1));
            Assert.That(Specialization.BotSpecLineLevel(50, 50, companion: false), Is.EqualTo(38), "a gamebot: 75% of 50, as before");
            Assert.That(Specialization.BotSpecLineLevel(1, 50, companion: false), Is.EqualTo(38), "a gamebot: training aside, as before");
            Assert.That(Specialization.BotSpecLineLevel(30, 1, companion: false), Is.EqualTo(1));
        });

        [Test]
        public void EveryBotUsesTheRule()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "GameServer", "gameutils", "Specialization.cs")))
                dir = Path.GetDirectoryName(dir);
            Assume.That(dir, Is.Not.Null, "the sources are next to the tests");
            string source = File.ReadAllText(Path.Combine(dir, "GameServer", "gameutils", "Specialization.cs")).Replace("\r\n", "\n");
            int bot = source.IndexOf("living is GameBot bot", System.StringComparison.Ordinal);
            int next = source.IndexOf("// default - not a player", bot, System.StringComparison.Ordinal);
            Assert.That(bot, Is.GreaterThan(0));
            string branch = source[bot..next];
            Assert.That(branch, Does.Contain("int spellSpecLevel = BotSpecLineLevel(level, living.Level,\n" +
                "\t\t\t\t\tUsesTrainedSpecLines(bot.IsAutonomousWorldBot, bot.IsAutonomousWorldBot && bot.IsHiredCompanion));"));
            Assert.That(branch, Does.Not.Contain("living.Level >> 2"), "the estimate lives in BotSpecLineLevel only");
            Assert.That(branch, Does.Not.Contain("eCharacterClass.Bonedancer"), "one rule for every class");
        }
    }
}
