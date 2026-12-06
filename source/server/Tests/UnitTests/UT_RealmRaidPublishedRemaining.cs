using System;
using NUnit.Framework;

namespace DOL.GS.Tests;

/// <summary>
/// #1114 (rc.6): a started raid's deadline is <c>long.MaxValue</c> (AutonomousRealmRaid's battle start), and the snapshot
/// published <c>Deadline - now</c>, so the launcher's Realm Events showed "Battle 15372286...". The snapshot now publishes -1
/// (the launcher's "no time limit") for a raid with no deadline, as it did for a forced expedition.
/// </summary>
[TestFixture]
public sealed class UT_RealmRaidPublishedRemaining
{
    [Test]
    public void AStartedRaidWithNoDeadlinePublishesNoTimeLimit()
    {
        Assert.That(AutonomousRealmRaid.PublishedRemaining(forced: false, long.MaxValue, 123_456_789), Is.EqualTo(-1));
        Assert.That(AutonomousRealmRaid.PublishedRemaining(forced: false, long.MaxValue, 0), Is.EqualTo(-1));
    }

    [Test]
    public void AForcedExpeditionPublishesNoTimeLimit() =>
        Assert.That(AutonomousRealmRaid.PublishedRemaining(forced: true, 600_000, 0), Is.EqualTo(-1));

    [Test]
    public void AStagingClockPublishesItsTimeLeftNeverBelowZero()
    {
        Assert.That(AutonomousRealmRaid.PublishedRemaining(forced: false, 1_000_000, 400_000), Is.EqualTo(600_000));
        Assert.That(AutonomousRealmRaid.PublishedRemaining(forced: false, 1_000_000, 1_500_000), Is.Zero);
    }
}
