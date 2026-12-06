using System;
using System.IO;
using NUnit.Framework;
using F = DOL.GS.AutonomousFrontierTransport;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #1003 parts 2 and 3 (rc.5, e3e9016). Part 2: 27 RVR_FRONTIER_WAIT_LONG from Krondon (region 61),
    /// <c>declined:outside-the-frontiers-or-relic porter=none</c>, waiting 300 s and more for a porter that never comes to a
    /// dungeon. Part 3: <c>heldForWarband=11010s</c> (Ogg): the hold's stamp went only with a departure.
    /// </summary>
    [TestFixture]
    public sealed class UT_FrontierDungeonAndHold1003
    {
        [Test]
        public void ABotInADungeonLeavesItInsteadOfWaitingForAPorter()
        {
            Assert.That(F.LeavesDungeonFirst(61, true), Is.True, "Krondon");
            Assert.That(F.LeavesDungeonFirst(160, true), Is.True, "Tuscaran Glacier");
            Assert.That(F.LeavesDungeonFirst(61, false), Is.False, "not a dungeon zone: unchanged");
            Assert.That(F.LeavesDungeonFirst(10, false), Is.False, "Camelot: it waits as before");
            foreach (ushort frontier in new ushort[] { 1, 100, 200 })
                Assert.That(F.LeavesDungeonFirst(frontier, true), Is.False, $"frontier region {frontier}: its porters are there");
        }

        [Test]
        public void AWarbandHoldIsOneHoldOnlyWhileItIsRenewed()
        {
            Assert.That(F.WarbandHoldGap(120), Is.EqualTo(180_000), "of_teleport_interval's default 120 s: 180 s");
            Assert.That(F.WarbandHoldGap(300), Is.EqualTo(450_000), "a longer interval: a longer gap");
            Assert.That(F.WarbandHoldGap(0), Is.EqualTo(1_500), "never 0");
            long gap = F.WarbandHoldGap(120);
            Assert.That(F.HoldSince(0, 0, 50_000, gap), Is.EqualTo(50_000), "the first hold starts now");
            Assert.That(F.HoldSince(50_000, 120_000, 122_000, gap), Is.EqualTo(50_000), "renewed: the same hold");
            Assert.That(F.HoldSince(50_000, 120_000, 120_000 + gap, gap), Is.EqualTo(50_000), "at the gap: still the same");
            Assert.That(F.HoldSince(50_000, 120_000, 120_001 + gap, gap), Is.EqualTo(120_001 + gap), "past the gap: a new hold");
            Assert.That(F.HoldSince(1_000, 2_000, 11_011_000, gap), Is.EqualTo(11_011_000), "rc.5's Ogg: a hold from hours ago is over");
            Assert.That(F.HoldSince(50_000, 0, 60_000, gap), Is.EqualTo(60_000), "no renewal time: a new hold");
            Assert.That(F.PartialDepartureDue(F.HoldSince(1_000, 2_000, 11_011_000, gap), 11_011_000), Is.False,
                "a new hold waits its minute for the warband again");
        }

        [Test]
        public void ALongTeleportIntervalStillReachesThePartialDeparture()
        {
            // of_teleport_interval 300: the held bot is seen again only at the next ceremony, 300 s on. With a fixed 180-s gap the
            // hold would restart there every time and the warband's 60-s partial departure would never come.
            long gap = F.WarbandHoldGap(300);
            long since = F.HoldSince(0, 0, 10_000, gap);
            long next = F.HoldSince(since, 10_000, 310_000, gap);
            Assert.That(next, Is.EqualTo(10_000), "renewed at the next ceremony");
            Assert.That(F.PartialDepartureDue(next, 310_000), Is.True, "so the ready members leave");
            Assert.That(F.HoldSince(since, 10_000, 310_000, 180_000), Is.EqualTo(310_000), "a fixed 180 s would have restarted it");
        }

        [Test]
        public void TheHeldSecondsReadZeroForAStaleHold()
        {
            long gap = F.WarbandHoldGap(120);
            Assert.That(F.HeldSeconds(0, 0, 100_000, gap), Is.Zero, "no hold");
            Assert.That(F.HeldSeconds(40_000, 95_000, 100_000, gap), Is.EqualTo(60), "a live hold of 60 s");
            Assert.That(F.HeldSeconds(40_000, 95_000, 95_000 + gap, gap), Is.EqualTo((95_000 + gap - 40_000) / 1000));
            Assert.That(F.HeldSeconds(1_000, 2_000, 11_011_000, gap), Is.Zero, "rc.5's 11,010 s: not renewed, so no hold");
            Assert.That(F.HeldSeconds(40_000, 0, 100_000, gap), Is.Zero);
        }

        private static string Read(string rel)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, rel))) dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "repository root");
            return File.ReadAllText(Path.Combine(dir, rel)).Replace("\r\n", "\n");
        }

        private static string Between(string text, string from, string to)
        {
            int a = text.IndexOf(from, StringComparison.Ordinal);
            Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
            int b = text.IndexOf(to, a, StringComparison.Ordinal);
            Assert.That(b, Is.GreaterThan(a), to);
            return text.Substring(a, b - a);
        }

        [Test]
        public void TheBoardingSliceRenewsTheHoldAndADepartureClearsIt()
        {
            string src = Read("source/server/GameServer/bots/autonomous/AutonomousFrontierTransport.cs");
            string slice = Between(src, "private static int ProcessBatchLocked(", "public static bool WakeBoardingPorter(");
            Assert.Multiple(() =>
            {
                Assert.That(slice, Does.Contain("long since = HoldSince(bot.TempProperties.GetProperty<long>(BlockedSinceKey, 0L),"));
                Assert.That(slice, Does.Contain("bot.TempProperties.GetProperty<long>(BlockedLastKey, 0L), now, WarbandHoldGapMilliseconds);"),
                    "the server's interval sets the gap");
                Assert.That(slice, Does.Contain("bot.TempProperties.SetProperty(BlockedSinceKey, since);"));
                Assert.That(slice, Does.Contain("bot.TempProperties.SetProperty(BlockedLastKey, now);"), "the hold is renewed");
                Assert.That(slice, Does.Contain("member.TempProperties.RemoveProperty(BlockedLastKey);"), "a departure ends it");
                Assert.That(slice, Does.Contain("member.TempProperties.RemoveProperty(BlockedSinceKey);"));
            });
            string held = Between(src, "public static long SecondsHeldForWarband(", "public static bool CanBoardForObjective(");
            Assert.That(held, Does.Contain("return HeldSeconds(bot.TempProperties.GetProperty<long>(BlockedSinceKey, 0L),"));
            Assert.That(held, Does.Contain("GameLoop.GameLoopTime, WarbandHoldGapMilliseconds);"));
            Assert.That(src, Does.Contain("public static long WarbandHoldGapMilliseconds => WarbandHoldGap(ServerProperties.Properties.OF_REPORT_INTERVAL);"),
                "of_teleport_interval (the property is OF_REPORT_INTERVAL in code)");
        }

        [Test]
        public void TheTeleporterWaitIsNotUsedInADungeon()
        {
            string src = Read("source/server/GameServer/bots/autonomous/AutonomousWorldBotController.cs");
            string travel = Between(src, "private bool TravelRvrObjective(", "private bool TryResolveKeepTravelApproach(");
            int leave = travel.IndexOf("if (AutonomousFrontierTransport.LeavesDungeonFirst(bot.CurrentRegionID, bot.CurrentZone?.IsDungeon == true))",
                StringComparison.Ordinal);
            int wait = travel.IndexOf("SetRvrStatus(bot, \"Waiting for a frontier teleporter\"", StringComparison.Ordinal);
            int home = travel.IndexOf("if (HomeFrontierLeg(bot, destination) is { } leg)", StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(home, Is.GreaterThanOrEqualTo(0));
                Assert.That(leave, Is.GreaterThan(home), "its own frontier's walk is still tried first");
                Assert.That(wait, Is.GreaterThan(leave), "a dungeon leaves before the teleporter wait");
                Assert.That(travel, Does.Contain("return LeaveDungeonForFrontier(bot, destination);"));
            });
            string egress = Between(src, "private bool LeaveDungeonForFrontier(", "private bool LeaveDungeonForGroupMatchmaking(");
            Assert.That(egress, Does.Contain("try { handled = TravelAcrossRegions(bot); }"), "the dungeon's real exit, and its recovery");
            Assert.That(egress, Does.Contain("finally { _camp = previous; }"), "the RvR goal stays the bot's camp");
        }
    }
}
