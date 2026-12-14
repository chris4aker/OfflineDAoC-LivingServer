using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1212: a player seated in a bot raid by the raid leader's invite joins the raid's support roster, so the raid's
    /// buffers give them single-target buffs (and its curers, power healers and resurrectors see them), not only their
    /// party's group buffs.
    /// </summary>
    [TestFixture]
    public class UT_RaidGuestSupportRoster1212
    {
        [Test]
        public void NoGuestKeepsTheSameRoster()
        {
            object[] roster = [new object(), new object()];
            Assert.That(AutonomousRealmRaid.WithGuests(roster, []), Is.SameAs(roster));
            Assert.That(AutonomousRealmRaid.WithGuests(roster, null), Is.SameAs(roster));
        }

        [Test]
        public void SeatedPlayerIsAddedAfterTheBots()
        {
            object botA = new(), botB = new(), player = new();
            object[] roster = [botA, botB];
            Assert.That(AutonomousRealmRaid.WithGuests(roster, [player]), Is.EqualTo(new[] { botA, botB, player }));
            Assert.That(roster, Has.Length.EqualTo(2), "the bots-only roster is not changed");
        }

        [Test]
        public void GuestIsNeverListedTwice()
        {
            object bot = new(), player = new();
            object[] roster = [bot];
            Assert.That(AutonomousRealmRaid.WithGuests(roster, [player, player]), Is.EqualTo(new[] { bot, player }));
            Assert.That(AutonomousRealmRaid.WithGuests(roster, [bot]), Is.SameAs(roster));
        }
    }
}
