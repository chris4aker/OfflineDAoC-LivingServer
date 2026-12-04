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
            Assert.That(W.StrongEnoughCount(gatheredAverageLevel: 26, guardLevel: 28), Is.Zero, "no strength asked");
            Assert.That(W.StrongEnoughCount(25, 28), Is.Zero, "exactly the margin below");
            Assert.That(W.StrongEnough(8, 26, 28), Is.True);
            // Review of #1103: the patience wave (half the realm, at least four; build 3d67b6f) still goes near the guards' level.
            Assert.That(W.WaveGoes(W.PatienceWaveSize(12), 12, W.GatherPatienceMilliseconds), Is.True);
            Assert.That(W.StrongEnough(W.PatienceWaveSize(12), 26, 28), Is.True, "six of twelve, after the patience time");
            Assert.That(W.StrongEnough(W.MinimumPatienceWave, 25, 28), Is.True);
        }

        [Test]
        public void At_Thidranki_a_realm_that_can_never_be_strong_enough_fights_in_the_field()
        {
            // Review of #1103: guards 28, the bracket tops out at 24. A realm of 8-17 bots averaging 22 needs 14 together.
            int guards = W.GuardLevelOf(Thidranki);
            Assert.That(guards, Is.EqualTo(28));
            Assert.That(W.StrongEnoughCount(22, guards), Is.EqualTo(14));
            for (int inside = 8; inside <= 17; inside++)
            {
                bool field = inside < 14;
                Assert.That(W.FightsInTheField(inside, 22, guards), Is.EqualTo(field), $"{inside} inside at 22");
                Assert.That(W.CanReachStrength(inside, 22, guards), Is.EqualTo(!field), $"{inside} inside at 22");
            }
            Assert.That(W.FightsInTheField(9, 24, guards), Is.True, "nine at the bracket top: ten needed");
            Assert.That(W.FightsInTheField(10, 24, guards), Is.False, "ten at the bracket top can gather");
            Assert.That(W.FightsInTheField(W.MinimumWave - 1, 30, guards), Is.True, "too few for any wave, as before");
            Assert.That(W.FightsInTheField(8, 30, 0), Is.False, "no known guard level: today's rule");
        }

        [Test]
        public void A_realm_that_can_reach_strength_still_gathers_and_its_patience_wave_goes_once_strong()
        {
            // Seventeen at 22 can reach fourteen: they gather; after the patience time the wave goes once fourteen stand together.
            Assert.That(W.FightsInTheField(17, 22, 28), Is.False);
            Assert.That(W.WaveGoes(14, 17, W.GatherPatienceMilliseconds) && W.StrongEnough(14, 22, 28), Is.True);
            Assert.That(W.WaveGoes(9, 17, W.GatherPatienceMilliseconds) && W.StrongEnough(9, 22, 28), Is.False, "nine is a patience wave, not a strong one");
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
            Assert.That(wave, Does.Contain("return FightsInTheField(wave.Total, wave.InsideLevel, GuardLevelOf(bracket));"),
                "the field branch asks it");
        }
    }
}
