using System.IO;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;
using W = DOL.GS.RealmRaidReturnWave;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1002 (rc.5 PC log, build e3e9016370dd, 2026-12-03, Krondon forced raid): after Krevo Ricik's wipe the final muster stood at
    /// <c>mustered=0-1 needed=45 living=64</c> from 07:56 to 08:06 while return wave 1 (30 raiders) walked a 34-step,
    /// 43,000-unit route and fought respawned thrawn ogres (24 kills in 16 minutes, steps 24-27); the pull came at 20.7 minutes
    /// (<c>FINAL_ENGAGE mustered=27 needed=26</c>), once the wave arrived. While the raid musters for the wave, a monster off
    /// the walk now holds it only when it attacks the wave; one on the walk still holds it until it is dead (owner, 2026-11-17:
    /// "Return waves clear together"). Tests only: not yet seen on the owner's PC.
    /// </summary>
    [TestFixture]
    public class UT_RaidMusterWave1002
    {
        private const int OgreAggro = 500;

        [Test]
        public void OffTheWalkInReachHoldsTheWaveOnlyOutsideAMuster()
        {
            // Off the walk, 600 from the wave (within 500 + 300), not attacking, stood there when the wave arrived, no kills yet.
            Assert.That(W.StillBlocks(false, false, 0, false, 600, OgreAggro), Is.True, "outside a muster: as before");
            Assert.That(W.StillBlocks(false, false, 0, false, 600, OgreAggro, raidWaits: false), Is.True, "explicit false: as before");
            Assert.That(W.StillBlocks(false, false, 0, false, 600, OgreAggro, raidWaits: true), Is.False,
                "the raid musters for the wave: it walks past what stands off its walk");
        }

        [Test]
        public void OnTheWalkStillHoldsTheWaveDuringAMuster()
        {
            Assert.That(W.StillBlocks(false, false, 0, true, 300, OgreAggro, raidWaits: true), Is.True, "on the walk: cleared first");
            Assert.That(W.StillBlocks(false, false, W.StepKillCap + 5, true, 300, OgreAggro, raidWaits: true), Is.True,
                "the kill cap never lets an original blocker on the walk go");
        }

        [Test]
        public void WhatAttacksTheWaveIsAlwaysFought()
        {
            Assert.That(W.StillBlocks(true, false, 0, false, 1_100, OgreAggro, raidWaits: true), Is.True);
            Assert.That(W.StillBlocks(true, true, W.StepKillCap, false, 1_100, OgreAggro, raidWaits: true), Is.True);
        }

        [Test]
        public void CameBackAtTheStepNeverHoldsIt()
        {
            Assert.That(W.StillBlocks(false, true, 0, true, 300, OgreAggro, raidWaits: true), Is.False);
            Assert.That(W.StillBlocks(false, true, 0, true, 300, OgreAggro, raidWaits: false), Is.False);
        }

        [Test]
        public void TheWaveAsksWhetherTheRaidMustersForIt()
        {
            // Review of #1013: the flag comes from the route's muster and reaches StillBlocks.
            string walk = Source("source/server/GameServer/bots/autonomous/AutonomousRealmRaid.ReturnWalk.cs");
            Assert.That(walk, Does.Contain("bool raidWaits = route.Mustering; GameNPC ahead = InTheWay(raid, walk, middle, region, raidWaits, out bool aheadOnWalk);"));
            Assert.That(walk, Does.Contain("walk.StepKills, onWalk, distance, aggro, raidWaits)) continue;"));
        }

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        [Test]
        public void TheMusterNeedIsUnchanged()
        {
            // The need still counts the whole raid, wave included (70%; 40% after 20 minutes): the Krondon figures.
            Assert.That(RealmRaidDungeonRoute.RegroupNeeded(64, 15 * 60_000), Is.EqualTo(45));
            Assert.That(RealmRaidDungeonRoute.RegroupNeeded(64, 21 * 60_000), Is.EqualTo(26));
        }
    }
}
