using NUnit.Framework;

namespace DOL.GS.Tests;

/// <summary>
/// #1227: on the owner's PC (1.2.3, under Wine, 2026-12-13 20:54) a /tele from Aegir to Hadrian's Wall left every mob and
/// gamebot invisible: the one world refresh ran 2.5 s after PlayerInit while the client was still loading Albion.
/// A region change's refresh now waits for the client's first position packet. Tests only.
/// </summary>
[TestFixture]
public class UT_WorldRefreshTiming
{
    private const long Since = 100_000;

    [Test]
    public void SameRegionJump_RefreshesAfterTwoAndAHalfSeconds_AsBefore()
    {
        Assert.That(WorldRefreshTiming.DueAt(Since, regionChange: false, firstPacket: 0), Is.EqualTo(Since + 2500));
        Assert.That(WorldRefreshTiming.DueAt(Since, regionChange: false, firstPacket: Since + 9000), Is.EqualTo(Since + 2500));
        Assert.That(GamePlayer.WorldRefreshDelays, Is.EqualTo(new[] { 2500 }), "one refresh only (owner 2026-10-29: no flicker)");
    }

    [Test]
    public void RegionChange_WaitsWhileTheClientSendsNoPosition()
    {
        // Still loading 2.5 s after PlayerInit (the PC case): not due yet.
        Assert.That(WorldRefreshTiming.DueAt(Since, regionChange: true, firstPacket: 0), Is.GreaterThan(Since + 2500));
        // A packet from before the region change doesn't count.
        Assert.That(WorldRefreshTiming.DueAt(Since, regionChange: true, firstPacket: Since - 50), Is.EqualTo(Since + 20000));
    }

    [Test]
    public void RegionChange_RefreshesTwoAndAHalfSecondsAfterTheFirstPosition()
    {
        Assert.That(WorldRefreshTiming.DueAt(Since, regionChange: true, firstPacket: Since + 300), Is.EqualTo(Since + 2800));
        Assert.That(WorldRefreshTiming.DueAt(Since, regionChange: true, firstPacket: Since + 7000), Is.EqualTo(Since + 9500));
    }

    [Test]
    public void RegionChange_NeverWaitsPastTwentySeconds()
    {
        Assert.That(WorldRefreshTiming.DueAt(Since, regionChange: true, firstPacket: 0), Is.EqualTo(Since + 20000));
        Assert.That(WorldRefreshTiming.DueAt(Since, regionChange: true, firstPacket: Since + 19000), Is.EqualTo(Since + 20000));
    }
}
