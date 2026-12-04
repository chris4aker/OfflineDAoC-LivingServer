using System.IO;
using DOL.GS;
using DOL.GS.Keeps;
using NUnit.Framework;
using W = DOL.GS.AutonomousBattlegroundWave;

namespace DOL.UnitTests
{
    /// <summary>
    /// #530 44A (owner 2026-11-27, restated 2026-12-04): a realm's battleground wave goes into the keep only when it is strong
    /// enough for the keep's guards. Guards and lords are unchanged. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_BattlegroundWaveStrength530
    {
        private static BattlegroundBrackets.Bracket Thidranki => new("Thidranki", "Thidranki Faste", 252, 20, 24);

        [Test]
        public void Near_the_guards_level_the_usual_wave_is_enough()
        {
            Assert.That(W.StrongEnoughCount(gatheredAverageLevel: 26, guardLevel: 28), Is.EqualTo(W.MinimumWave));
            Assert.That(W.StrongEnoughCount(25, 28), Is.EqualTo(W.MinimumWave), "exactly the margin below");
            Assert.That(W.StrongEnough(8, 26, 28), Is.True);
            Assert.That(W.StrongEnough(7, 26, 28), Is.False, "never fewer than a group");
        }

        [Test]
        public void Each_level_further_below_needs_two_more_up_to_three_groups()
        {
            Assert.That(W.StrongEnoughCount(24, 28), Is.EqualTo(10), "one level past the margin");
            Assert.That(W.StrongEnoughCount(22, 28), Is.EqualTo(14));
            Assert.That(W.StrongEnoughCount(21.5, 28), Is.EqualTo(16), "a part level counts as a level");
            Assert.That(W.StrongEnoughCount(10, 28), Is.EqualTo(W.StrongWaveCap), "never more than three full groups");
            Assert.That(W.StrongWaveCap, Is.EqualTo(24));
        }

        [Test]
        public void The_PC_loss_at_Thidranki_would_not_have_gone()
        {
            // Build ea882e6, Thidranki 2026-11-15: a Hibernian wave of 15 lost 16 to the keep's guards in two minutes.
            int guards = W.GuardLevelOf(Thidranki);
            Assert.That(guards, Is.EqualTo(BattlegroundKeepLevels.Cap(Thidranki, lord: false)));
            Assert.That(W.StrongEnough(15, 20.5, guards), Is.False, "a low-level wave of 15");
            Assert.That(W.StrongEnough(15, 24, guards), Is.True, "the same count at the bracket top");
        }

        [Test]
        public void No_known_guard_level_keeps_todays_rule()
        {
            Assert.That(W.StrongEnough(1, 10, 0), Is.True);
            Assert.That(W.GuardLevelOf(null), Is.EqualTo(0));
        }

        [Test]
        public void The_wave_asks_it_before_going()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "GameServer", "bots", "autonomous", "AutonomousBattlegroundWave.cs")))
                dir = Path.GetDirectoryName(dir);
            Assume.That(dir, Is.Not.Null, "the sources are next to the tests");
            string wave = File.ReadAllText(Path.Combine(dir!, "GameServer", "bots", "autonomous", "AutonomousBattlegroundWave.cs"));
            Assert.That(wave, Does.Contain("StrongEnough(wave.Gathered, wave.GatheredLevel, guardLevel))"));
        }
    }
}
