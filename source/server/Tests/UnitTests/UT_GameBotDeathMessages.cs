using DOL.GS;
using DOL.GS.PacketHandler;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #528 (owner decision 98A, 2026-12-01): a gamebot or companion killed by an enemy realm gets the classic
    /// realm-coloured "X was just killed by Y" line, to the player death audience, under a per-region rate cap.
    /// The rules only; no packets are sent here. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_GameBotDeathMessages
    {
        [SetUp]
        public void Reset() => GameBotDeathMessages.ResetRateCap();

        [TestCase(eRealm.Hibernia, eRealm.Albion, eChatType.CT_KilledByAlb)]
        [TestCase(eRealm.Midgard, eRealm.Albion, eChatType.CT_KilledByAlb)]
        [TestCase(eRealm.Albion, eRealm.Midgard, eChatType.CT_KilledByMid)]
        [TestCase(eRealm.Hibernia, eRealm.Midgard, eChatType.CT_KilledByMid)]
        [TestCase(eRealm.Midgard, eRealm.Hibernia, eChatType.CT_KilledByHib)]
        [TestCase(eRealm.Albion, eRealm.Hibernia, eChatType.CT_KilledByHib)]
        public void TheKillersRealmPicksTheChannel(eRealm victim, eRealm killer, eChatType expected) =>
            Assert.That(GameBotDeathMessages.RvrChannel(victim, killer, rvrKiller: true), Is.EqualTo(expected));

        [TestCase(eRealm.Hibernia, eRealm.Hibernia, true, TestName = "same realm")]
        [TestCase(eRealm.Hibernia, eRealm.None, true, TestName = "monster killer (no realm)")]
        [TestCase(eRealm.None, eRealm.Hibernia, true, TestName = "realmless victim")]
        [TestCase(eRealm.Hibernia, eRealm.Albion, false, TestName = "realm NPC that is neither player-like nor a keep guard")]
        public void PveAndSameRealmDeathsGetNoClassicLine(eRealm victim, eRealm killer, bool rvrKiller) =>
            Assert.That(GameBotDeathMessages.RvrChannel(victim, killer, rvrKiller), Is.Null);

        // Victim Hibernia, killer Albion.
        [TestCase(eRealm.Hibernia, true, false, true, TestName = "victim's realm reads it")]
        [TestCase(eRealm.Albion, true, false, true, TestName = "player-like killer's realm reads it")]
        [TestCase(eRealm.Midgard, true, false, false, TestName = "third realm does not")]
        [TestCase(eRealm.Midgard, true, true, true, TestName = "third realm does with all realms on")]
        [TestCase(eRealm.Hibernia, false, false, true, TestName = "guard kill: victim's realm reads it")]
        [TestCase(eRealm.Albion, false, false, false, TestName = "guard kill: guard's realm does not")]
        [TestCase(eRealm.Albion, false, true, true, TestName = "guard kill: guard's realm does with all realms on")]
        public void ThePlayerDeathAudience(eRealm viewer, bool playerLikeKiller, bool allRealms, bool expected) =>
            Assert.That(GameBotDeathMessages.IsAudience(viewer, eRealm.Hibernia, eRealm.Albion, playerLikeKiller, allRealms),
                Is.EqualTo(expected));

        // #1169 (owner decision A, 2026-12-07): only a viewer in an RvR zone, or one who took part, reads the line.
        [TestCase(true, false, true, TestName = "in a frontier zone: reads it")]
        [TestCase(false, true, true, TestName = "took part outside one: reads it")]
        [TestCase(true, true, true, TestName = "both: reads it")]
        [TestCase(false, false, false, TestName = "levelling in a home zone of the same region: does not")]
        public void OnlyThoseNearTheWarReadIt(bool inRvr, bool tookPart, bool expected) =>
            Assert.That(GameBotDeathMessages.IsNearTheWar(inRvr, tookPart), Is.EqualTo(expected));

        [Test]
        public void NoViewerIsNotInRvrAndTookNoPart()
        {
            Assert.That(GameBotDeathMessages.IsInRvr(null), Is.False);
            Assert.That(GameBotDeathMessages.TookPart(null, null, null), Is.False);
        }

        [Test]
        public void TheRegionCapAllowsABurstThenOneLinePerRefill()
        {
            const ushort region = 163;
            long now = 1_000_000;
            for (int i = 0; i < GameBotDeathMessages.RegionBurst; i++)
                Assert.That(GameBotDeathMessages.TryTakeLine(region, now, playerKill: false), Is.True, $"burst line {i}");
            Assert.That(GameBotDeathMessages.TryTakeLine(region, now, playerKill: false), Is.False, "over the burst");
            Assert.That(GameBotDeathMessages.TryTakeLine(region, now + GameBotDeathMessages.RegionRefillMs - 1, false), Is.False);
            Assert.That(GameBotDeathMessages.TryTakeLine(region, now + GameBotDeathMessages.RegionRefillMs, false), Is.True,
                "one line after one refill");
            Assert.That(GameBotDeathMessages.TryTakeLine(region, now + GameBotDeathMessages.RegionRefillMs, false), Is.False);
        }

        [Test]
        public void TheCapIsPerRegion()
        {
            long now = 5_000;
            for (int i = 0; i < GameBotDeathMessages.RegionBurst; i++)
                GameBotDeathMessages.TryTakeLine(163, now, false);
            Assert.That(GameBotDeathMessages.TryTakeLine(163, now, false), Is.False);
            Assert.That(GameBotDeathMessages.TryTakeLine(1, now, false), Is.True, "another region has its own bucket");
        }

        [Test]
        public void ThePlayersOwnKillAlwaysGetsItsLine()
        {
            long now = 5_000;
            for (int i = 0; i < GameBotDeathMessages.RegionBurst; i++)
                GameBotDeathMessages.TryTakeLine(163, now, false);
            Assert.That(GameBotDeathMessages.TryTakeLine(163, now, playerKill: true), Is.True);
        }

        [Test]
        public void TheBucketRefillsToTheBurstAndNoFurther()
        {
            long now = 5_000;
            for (int i = 0; i < GameBotDeathMessages.RegionBurst; i++)
                GameBotDeathMessages.TryTakeLine(163, now, false);
            long later = now + GameBotDeathMessages.RegionRefillMs * 100;
            int sent = 0;
            while (GameBotDeathMessages.TryTakeLine(163, later, false))
                sent++;
            Assert.That(sent, Is.EqualTo(GameBotDeathMessages.RegionBurst));
        }
    }
}
