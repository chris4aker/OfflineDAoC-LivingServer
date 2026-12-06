using DOL.GS;
using NUnit.Framework;

namespace DOL.GS.Tests;

/// <summary>
/// #1043: a monster on its way home that has no path there is put back at its spawn point, unless it was charmed in the
/// last minute; bots never are. Tests only.
/// </summary>
[TestFixture]
public sealed class UT_ReturnHomeWithoutPath1043
{
    [Test]
    public void AMonsterGoingHomeWithNoPathIsPutBack() =>
        Assert.That(NpcMovementComponent.PutBackAtSpawnWithoutPath(isBot: false, returningToSpawn: true, recentlyCharmed: false), Is.True);

    [Test]
    public void ABotIsNeverPutBack() =>
        Assert.That(NpcMovementComponent.PutBackAtSpawnWithoutPath(isBot: true, returningToSpawn: true, recentlyCharmed: false), Is.False,
            "gamebots and companions keep their own pause handling");

    [Test]
    public void OnlyOnItsWayHome() =>
        Assert.That(NpcMovementComponent.PutBackAtSpawnWithoutPath(isBot: false, returningToSpawn: false, recentlyCharmed: false), Is.False,
            "a monster chasing someone is not sent home");

    [Test]
    public void NotWhenCharmedInTheLastMinute() =>
        Assert.That(NpcMovementComponent.PutBackAtSpawnWithoutPath(isBot: false, returningToSpawn: true, recentlyCharmed: true), Is.False,
            "a released charm pet is not sent home out of its fight");

    [Test]
    public void TheCharmWindowIsOneMinute()
    {
        Assert.Multiple(() =>
        {
            Assert.That(GameNPC.WasCharmedWithin(0, 5_000), Is.False, "never charmed");
            Assert.That(GameNPC.WasCharmedWithin(10_000, 10_000), Is.True);
            Assert.That(GameNPC.WasCharmedWithin(10_000, 69_999), Is.True);
            Assert.That(GameNPC.WasCharmedWithin(10_000, 70_000), Is.False, "60 s after the charm");
        });
    }
}
