using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;

namespace DOL.GS.Tests;

/// <summary>
/// #854: the siege resurrection re-cast loop. rc.3 PC log (build 1226c04e6f56): 8,628 AUTONOMOUS_SIEGE_RESURRECTION rows, 57%
/// the same healer on the same corpse within 10 s (Zharette on Chloe 61 times). A siege raise started once 5 s passed
/// without a hit, and BotGroupSupport.ContinueResurrection cancelled it on the next think while any living attacker had the
/// healer targeted. Tests only.
/// </summary>
[TestFixture]
public class UT_SiegeRaiseLoop854
{
    [TestCase(false, true, false, 60_000L, false, true, TestName = "Out of the fight, nothing on the healer: starts")]
    [TestCase(true, true, false, 6_000L, false, true, TestName = "In the fight, 6 s quiet, not targeted: starts")]
    [TestCase(true, true, false, 4_000L, false, false, TestName = "In the fight, hit 4 s ago: waits")]
    [TestCase(true, true, false, 60_000L, true, false, TestName = "Grouped, targeted by a living attacker, not hit: waits (the loop)")]
    [TestCase(false, true, false, 60_000L, true, false, TestName = "Grouped, out of the fight but targeted: waits")]
    [TestCase(true, true, true, 60_000L, false, false, TestName = "Grouped, being interrupted: waits")]
    [TestCase(false, true, false, 1_000L, false, false, TestName = "Grouped, hit 1 s ago: waits")]
    // No group: ContinueResurrection never runs, so nothing cancels the cast and the old start rule stays.
    [TestCase(true, false, false, 60_000L, true, true, TestName = "No group, targeted but quiet: starts as before")]
    [TestCase(true, false, true, 60_000L, false, true, TestName = "No group, interrupted but quiet: starts as before")]
    [TestCase(false, false, false, 1_000L, false, true, TestName = "No group, out of the fight: starts as before")]
    [TestCase(true, false, false, 4_000L, false, false, TestName = "No group, in the fight, hit 4 s ago: waits as before")]
    public void TheStartRule(bool fighting, bool grouped, bool interrupted, long sinceHit, bool targeted, bool starts) =>
        Assert.That(AutonomousSiegeResurrection.MayStartRaise(fighting, grouped, interrupted, sinceHit, targeted), Is.EqualTo(starts));

    [Test]
    public void ARaiseIsNeverStartedThatTheContinueRuleWouldCancel()
    {
        foreach (bool fighting in new[] { false, true })
        foreach (bool interrupted in new[] { false, true })
        foreach (bool targeted in new[] { false, true })
        foreach (long sinceHit in new[] { 0L, 2_999L, 3_000L, 4_999L, 5_000L, 60_000L })
            if (AutonomousSiegeResurrection.MayStartRaise(fighting, true, interrupted, sinceHit, targeted))
                Assert.That(BotGroupSupport.UnderAttack(interrupted, sinceHit, targeted), Is.False,
                    $"fighting={fighting} interrupted={interrupted} sinceHit={sinceHit} targeted={targeted}");
    }

    [Test]
    public void ARaiseThatDidNotLandBacksTheHealerOffThatCorpse()
    {
        var memory = new AutonomousSiegeResurrection.RaiseMemory<string>();
        memory.Cast("Chloe", 0);
        Assert.That(memory.Settle(true, _ => true, 1_000), Is.Null, "still casting: not settled");
        Assert.That(memory.Settle(false, _ => true, 3_000), Is.EqualTo("Chloe"), "free again, corpse still dead: missed");
        Assert.Multiple(() =>
        {
            Assert.That(memory.Skips("Chloe", 3_000 + AutonomousSiegeResurrection.BackoffMilliseconds - 1), Is.True);
            Assert.That(memory.Skips("Chloe", 3_000 + AutonomousSiegeResurrection.BackoffMilliseconds), Is.False);
            Assert.That(memory.Skips("Other", 3_000), Is.False);
            Assert.That(memory.Settle(false, _ => true, 4_000), Is.Null, "settled once only");
        });
    }

    [Test]
    public void ARaiseThatLandedIsNotBackedOff()
    {
        var memory = new AutonomousSiegeResurrection.RaiseMemory<string>();
        memory.Cast("Chloe", 0);
        Assert.That(memory.Settle(false, _ => false, 4_000), Is.Null);
        Assert.That(memory.Skips("Chloe", 4_000), Is.False);
    }

    [Test]
    public void TheRepeatRateUnderFireIsUnderTenPercent()
    {
        var (oldRate, oldRows, oldRaised) = Simulate(fixedRule: false);
        var (newRate, newRows, newRaised) = Simulate(fixedRule: true);
        TestContext.Out.WriteLine($"old: {oldRows} rows, {oldRate:P0} repeats, {oldRaised} raised; " +
                                  $"new: {newRows} rows, {newRate:P0} repeats, {newRaised} raised");
        Assert.Multiple(() =>
        {
            Assert.That(oldRate, Is.GreaterThan(0.5), "the rc.3 rule loops (57% in the log)");
            Assert.That(newRate, Is.LessThan(0.10), "#854 acceptance: under 10%");
            Assert.That(newRaised, Is.GreaterThanOrEqualTo(oldRaised * 0.8), "safe raises still land: at least 80% of the old rule's");
        });
    }

    // ---- The claim book and the siege/group split (review of #899) ----------------------------------------------------

    [Test]
    public void AGroupReservationIsSeenOnlyByOtherCasters()
    {
        var reservations = new CompanionRaidResurrectionReservations<object>();
        object healer = new(), other = new(), corpse = new(), unrelated = new();
        Assert.That(reservations.TryReserve(healer, corpse, 0, 3_000, true, false, 2, false), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(reservations.IsReservedByOther(corpse, healer, 1_000), Is.False, "its own caster");
            Assert.That(reservations.IsReservedByOther(corpse, other, 1_000), Is.True, "another caster");
            Assert.That(reservations.IsReservedByOther(unrelated, other, 1_000), Is.False, "another corpse");
            Assert.That(reservations.IsReservedByOther(corpse, other, 5_000), Is.False, "expired (3 s cast + 2 s)");
        });
        reservations.ReleaseCaster(healer);
        Assert.That(reservations.IsReservedByOther(corpse, other, 1_000), Is.False, "released");
    }

    [Test]
    public void AClaimBlocksOtherHealersUntilReleasedExpiredOrItsHealerDies()
    {
        var alive = new HashSet<string> { "Zharette", "Brisa" };
        var claims = new AutonomousSiegeResurrection.ClaimBook<string>(alive.Contains);
        claims.Claim("Chloe", "Zharette", 0);
        Assert.Multiple(() =>
        {
            Assert.That(claims.IsClaimedByOther("Chloe", "Brisa", 1_000), Is.True, "another healer is held off");
            Assert.That(claims.IsClaimedByOther("Chloe", "Zharette", 1_000), Is.False, "not by its own claim");
            Assert.That(claims.IsClaimedByOther("Chloe", "Brisa", AutonomousSiegeResurrection.ClaimMilliseconds), Is.False, "expired");
        });
        claims.Release("Chloe", "Brisa");
        Assert.That(claims.IsClaimedByOther("Chloe", "Brisa", 1_000), Is.True, "another healer cannot release it");
        claims.Release("Chloe", "Zharette");
        Assert.That(claims.IsClaimedByOther("Chloe", "Brisa", 1_000), Is.False, "a released claim is free");
        claims.Claim("Chloe", "Zharette", 0);
        alive.Remove("Zharette");
        Assert.That(claims.IsClaimedByOther("Chloe", "Brisa", 1_000), Is.False, "a dead healer's claim is free");
    }

    [TestCase(false, false, false, true, TestName = "A free corpse is claimed")]
    [TestCase(true, false, false, false, TestName = "Another healer's claim: skipped")]
    [TestCase(false, true, false, false, TestName = "This healer's missed raise: skipped")]
    [TestCase(false, false, true, false, TestName = "Reserved by another party's group healer: skipped")]
    public void TheSiegeClaimRule(bool claimed, bool backedOff, bool reserved, bool claims) =>
        Assert.That(AutonomousSiegeResurrection.MaySiegeClaim(claimed, backedOff, reserved), Is.EqualTo(claims));

    [Test]
    public void TheGroupReserveRule() => Assert.Multiple(() =>
    {
        Assert.That(AutonomousSiegeResurrection.MayGroupReserve(false), Is.True);
        Assert.That(AutonomousSiegeResurrection.MayGroupReserve(true), Is.False, "a siege healer of another party holds it");
    });

    /// <summary>The live call sites of the split, pinned in the source text: the rules above are only as good as their use.</summary>
    [Test]
    public void TheSplitIsWiredBothWays()
    {
        string siege = Source("source/server/GameServer/bots/autonomous/AutonomousSiegeResurrection.cs");
        string group = Source("source/server/GameServer/bots/BotGroupSupport.cs");
        string brain = Source("source/server/GameServer/bots/BotBrain.cs");
        Assert.Multiple(() =>
        {
            Assert.That(siege, Does.Contain("if (!MaySiegeClaim(Claims.IsClaimedByOther(dead, healer, now), skip?.Invoke(dead) == true, " +
                "BotGroupSupport.IsResurrectionReservedByOther(dead, healer))) continue;"));
            Assert.That(siege, Does.Contain("Claims.Claim(best, healer, now);"));
            Assert.That(siege, Does.Contain("public static void Release(GameBot corpse, GameBot healer) => Claims.Release(corpse, healer);"));
            Assert.That(group, Does.Contain("if (!AutonomousSiegeResurrection.MayGroupReserve(corpse is GameBot siegeCorpse && " +
                "AutonomousSiegeResurrection.IsClaimedByOther(siegeCorpse, bot))) continue;"));
            Assert.That(group, Does.Contain("state.Resurrection.IsReservedByOther(corpse, caster, GameLoop.GameLoopTime);"));
            Assert.That(brain, Does.Contain("AutonomousSiegeResurrection.Release(missed, BotBody);"));
            Assert.That(brain, Does.Contain("AutonomousSiegeResurrection.MayStartRaise(fighting, Body.Group != null, Body.IsBeingInterruptedByOther,"));
        });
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

    /// <summary>
    /// One healer, three corpses, one hour in 1 s thinks. An enemy's attention persists as in game: once it has the healer
    /// targeted it keeps it 93% of each second, and picks it up 10.5% of each second otherwise (about 60% of the time in
    /// all); it hits on 10% of the targeted seconds. A raise takes 3 s, the healer (in a group) scans every 3 s, the continue
    /// rule is ContinueResurrection's, and a raised bot dies again 60 s later. The repeat rate is the share of raise rows
    /// whose previous row by this healer on that corpse came within 10 s (how the log was counted).
    /// </summary>
    private static (double Rate, int Rows, int Raised) Simulate(bool fixedRule)
    {
        var random = new Random(854);
        var memory = new AutonomousSiegeResurrection.RaiseMemory<string>();
        string[] corpses = ["Chloe", "Lorn", "Brisa"];
        var deadUntilAlive = new Dictionary<string, long>(); // corpse -> 0 dead, else tick it dies again
        foreach (string c in corpses) deadUntilAlive[c] = 0;
        var lastRow = new Dictionary<string, long>();
        long lastHit = -60_000, nextScan = 0, castEnd = 0;
        bool targeted = false;
        string casting = null;
        int rows = 0, repeats = 0, raised = 0;
        for (long now = 0; now < 3_600_000; now += 1_000)
        {
            foreach (string c in corpses)
                if (deadUntilAlive[c] > 0 && now >= deadUntilAlive[c]) deadUntilAlive[c] = 0;
            targeted = targeted ? random.NextDouble() < 0.93 : random.NextDouble() < 0.105;
            if (targeted && random.NextDouble() < 0.1) lastHit = now;
            if (casting != null)
            {
                if (BotGroupSupport.UnderAttack(false, now - lastHit, targeted)) casting = null; // ContinueResurrection
                else if (now >= castEnd) { deadUntilAlive[casting] = now + 60_000; raised++; casting = null; }
                continue;
            }
            if (now < nextScan) continue;
            nextScan = now + 3_000;
            if (fixedRule) memory.Settle(false, c => deadUntilAlive[c] == 0, now);
            bool mayStart = fixedRule
                ? AutonomousSiegeResurrection.MayStartRaise(true, true, false, now - lastHit, targeted)
                : now - lastHit >= AutonomousSiegeResurrection.QuietMilliseconds;
            if (!mayStart) continue;
            string corpse = Array.Find(corpses, c => deadUntilAlive[c] == 0 && !(fixedRule && memory.Skips(c, now)));
            if (corpse == null) continue;
            casting = corpse;
            castEnd = now + 3_000;
            if (fixedRule) memory.Cast(corpse, now);
            rows++;
            if (lastRow.TryGetValue(corpse, out long previous) && now - previous <= 10_000) repeats++;
            lastRow[corpse] = now;
        }
        return (rows == 0 ? 0 : repeats / (double)rows, rows, raised);
    }
}
