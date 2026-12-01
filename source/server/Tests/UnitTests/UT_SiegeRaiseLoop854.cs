using System;
using System.Collections.Generic;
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
    [TestCase(false, false, 60_000L, false, true, TestName = "Out of the fight, nothing on the healer: starts")]
    [TestCase(true, false, 6_000L, false, true, TestName = "In the fight, 6 s quiet, not targeted: starts")]
    [TestCase(true, false, 4_000L, false, false, TestName = "In the fight, hit 4 s ago: waits")]
    [TestCase(true, false, 60_000L, true, false, TestName = "Targeted by a living attacker, not hit: waits (the loop)")]
    [TestCase(false, false, 60_000L, true, false, TestName = "Out of the fight but targeted: waits")]
    [TestCase(true, true, 60_000L, false, false, TestName = "Being interrupted: waits")]
    [TestCase(false, false, 1_000L, false, false, TestName = "Hit 1 s ago: waits")]
    public void TheStartRule(bool fighting, bool interrupted, long sinceHit, bool targeted, bool starts) =>
        Assert.That(AutonomousSiegeResurrection.MayStartRaise(fighting, interrupted, sinceHit, targeted), Is.EqualTo(starts));

    [Test]
    public void ARaiseIsNeverStartedThatTheContinueRuleWouldCancel()
    {
        foreach (bool fighting in new[] { false, true })
        foreach (bool interrupted in new[] { false, true })
        foreach (bool targeted in new[] { false, true })
        foreach (long sinceHit in new[] { 0L, 2_999L, 3_000L, 4_999L, 5_000L, 60_000L })
            if (AutonomousSiegeResurrection.MayStartRaise(fighting, interrupted, sinceHit, targeted))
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
        var (oldRate, oldRows, _) = Simulate(fixedRule: false);
        var (newRate, newRows, newRaised) = Simulate(fixedRule: true);
        TestContext.Out.WriteLine($"old: {oldRows} rows, {oldRate:P0} repeats; new: {newRows} rows, {newRate:P0} repeats, {newRaised} raised");
        Assert.Multiple(() =>
        {
            Assert.That(oldRate, Is.GreaterThan(0.5), "the rc.3 rule loops (57% in the log)");
            Assert.That(newRate, Is.LessThan(0.10), "#854 acceptance: under 10%");
            Assert.That(newRaised, Is.GreaterThan(0), "raises still land between the enemy's attentions");
        });
    }

    /// <summary>
    /// One healer, three corpses, one hour in 1 s thinks. An enemy has the healer targeted 60% of the time and hits it on
    /// 10% of those seconds. A raise takes 3 s, the healer scans every 3 s, the continue rule is ContinueResurrection's,
    /// and a raised bot dies again 60 s later. The repeat rate is the share of raise rows whose previous row by this healer
    /// on that corpse came within 10 s (how the log was counted).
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
        string casting = null;
        int rows = 0, repeats = 0, raised = 0;
        for (long now = 0; now < 3_600_000; now += 1_000)
        {
            foreach (string c in corpses)
                if (deadUntilAlive[c] > 0 && now >= deadUntilAlive[c]) deadUntilAlive[c] = 0;
            bool targeted = random.NextDouble() < 0.6;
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
                ? AutonomousSiegeResurrection.MayStartRaise(true, false, now - lastHit, targeted)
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
