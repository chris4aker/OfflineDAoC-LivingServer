using DOL.GS.Commands;
using NUnit.Framework;

namespace DOL.GS.Tests;

/// <summary>#1044: "/assist name" finds a member of the player's own group, companion bots included. Tests only.</summary>
[TestFixture]
public sealed class UT_AssistGroupMember1044
{
    private static bool Member(bool isThePlayer = false, bool alive = true, bool nameMatches = true, bool sameRegion = true,
        bool inRange = true) =>
        AssistCommandHandler.IsAssistableGroupMember(isThePlayer, alive, nameMatches, sameRegion, inRange);

    [Test]
    public void AGroupmateOfThatNameNearbyIsFound() => Assert.That(Member(), Is.True);

    [Test]
    public void NotThePlayer() => Assert.That(Member(isThePlayer: true), Is.False);

    [Test]
    public void NotADeadMember() => Assert.That(Member(alive: false), Is.False);

    [Test]
    public void NotAnotherName() => Assert.That(Member(nameMatches: false), Is.False);

    [Test]
    public void NotInAnotherRegion() => Assert.That(Member(sameRegion: false), Is.False);

    [Test]
    public void NotOutOfRange() => Assert.That(Member(inRange: false), Is.False, "a player that far away isn't found either");

    [Test]
    public void TheRangeIsThePlayersSearchRange() => Assert.That(AssistCommandHandler.AssistRange, Is.EqualTo(2048));
}
