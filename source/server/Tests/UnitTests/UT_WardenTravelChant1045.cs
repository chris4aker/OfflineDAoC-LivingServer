using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>#1045: an autonomous Warden keeps its travel chant through short stops; a fight still wins. Tests only.</summary>
    [TestFixture]
    public class UT_WardenTravelChant1045
    {
        private const long Start = 1_000_000;

        [Test]
        public void TravellingWhileMovingOrHeadingSomewhere()
        {
            long idle = Start - 5;
            Assert.That(BotSongTwistPolicy.KeepWardenTravelAnchor(true, Start, wasTraveling: false, ref idle), Is.True);
            Assert.That(idle, Is.Zero, "moving again forgets the stop");
        }

        [Test]
        public void AnIdleTurnDoesNotStartTravel()
        {
            long idle = 0;
            Assert.That(BotSongTwistPolicy.KeepWardenTravelAnchor(false, Start, wasTraveling: false, ref idle), Is.False);
        }

        [Test]
        public void AShortStopKeepsTheTravelChant()
        {
            long idle = 0;
            Assert.That(BotSongTwistPolicy.KeepWardenTravelAnchor(false, Start, true, ref idle), Is.True, "first idle turn");
            Assert.That(idle, Is.EqualTo(Start), "timed from the first idle turn");
            bool traveling = BotSongTwistPolicy.KeepWardenTravelAnchor(false, Start + 11_999, true, ref idle);
            Assert.Multiple(() =>
            {
                Assert.That(traveling, Is.True, "a cast or a route pause under 12 s");
                Assert.That(BotSongTwistPolicy.WardenAnchor(traveling, combat: false, grouped: true, hasBladeturn: true),
                    Is.EqualTo(eSpellType.SpeedEnhancement));
                Assert.That(BotSongTwistPolicy.WardenAnchor(traveling, combat: true, grouped: true, hasBladeturn: true),
                    Is.EqualTo(eSpellType.Bladeturn), "a fight still switches at once");
            });
        }

        [Test]
        public void TheStopEndsTravelTwelveSecondsAfterTheFirstIdleTurn()
        {
            long idle = 0;
            BotSongTwistPolicy.KeepWardenTravelAnchor(false, Start, true, ref idle);
            Assert.That(BotSongTwistPolicy.KeepWardenTravelAnchor(false, Start + BotSongTwistPolicy.WardenTravelIdleMilliseconds, true, ref idle),
                Is.False);
            Assert.That(BotSongTwistPolicy.WardenTravelIdleMilliseconds, Is.EqualTo(12_000));
        }

        [Test]
        public void ALaterIdleTurnDoesNotRestartTheClock()
        {
            long idle = 0;
            BotSongTwistPolicy.KeepWardenTravelAnchor(false, Start, true, ref idle);
            BotSongTwistPolicy.KeepWardenTravelAnchor(false, Start + 6_000, true, ref idle);
            Assert.That(idle, Is.EqualTo(Start));
            Assert.That(BotSongTwistPolicy.KeepWardenTravelAnchor(false, Start + 12_500, true, ref idle), Is.False);
        }
    }
}
