using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.Database;
using DOL.GS.Keeps;
using NUnit.Framework;
using GuildKeeps = DOL.GS.AutonomousBotGuildKeeps;

namespace DOL.GS.Tests
{
    [TestFixture, NonParallelizable]
    public class UT_AutonomousBotGuildKeeps
    {
        // Keeps, doors and guards are game objects: their static set-up reads the database, so the fixture loads an empty one.
        private static readonly IObjectDatabase Empty = DispatchProxy.Create<IObjectDatabase, DOL.UnitTests.UT_UnobservedConcentration.EmptyReads>();
        private sealed class Server : GameServer { protected override IObjectDatabase DataBaseImpl => Empty; }
        private GameServer _previous;
        [SetUp] public void LoadServerDouble() { _previous = GameServer.Instance; GameServer.LoadTestDouble((Server)RuntimeHelpers.GetUninitializedObject(typeof(Server))); }
        [TearDown] public void RestoreServer() => GameServer.LoadTestDouble(_previous);

        private static GuildKeeps.ClaimCheck Ready() => new(SameRealm: true, AlreadyClaimed: false, InCombat: false, ClaimableType: true,
            PlayerPresent: false, GuildClaims: 0, ClaimLimit: 1, MembersPresent: 8, Needed: 8);

        [Test]
        public void CanClaim_WhenEveryRuleHolds()
        {
            Assert.That(GuildKeeps.CanClaim(Ready()), Is.True);
        }

        [Test]
        public void CanClaim_EachRuleBlocks()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuildKeeps.CanClaim(Ready() with { SameRealm = false }), Is.False, "other realm's keep");
                Assert.That(GuildKeeps.CanClaim(Ready() with { AlreadyClaimed = true }), Is.False, "already claimed");
                Assert.That(GuildKeeps.CanClaim(Ready() with { InCombat = true }), Is.False, "under attack");
                Assert.That(GuildKeeps.CanClaim(Ready() with { ClaimableType = false }), Is.False, "relic, portal or battleground keep");
                Assert.That(GuildKeeps.CanClaim(Ready() with { PlayerPresent = true }), Is.False, "a real player gets the first chance");
                Assert.That(GuildKeeps.CanClaim(Ready() with { GuildClaims = 1 }), Is.False, "guild at the claim limit");
                Assert.That(GuildKeeps.CanClaim(Ready() with { ClaimLimit = 0 }), Is.False, "claiming disabled");
                Assert.That(GuildKeeps.CanClaim(Ready() with { MembersPresent = 7 }), Is.False, "not enough members inside");
            });
            Assert.That(GuildKeeps.CanClaim(Ready() with { GuildClaims = 2, ClaimLimit = 3 }), Is.True);
        }

        [TestCase(8, false, 8)]
        [TestCase(8, true, 4)]
        [TestCase(1, false, 2)]
        [TestCase(0, true, 2)]
        public void NeededMembers_HalfForTowers_NeverBelowTwo(int claimNum, bool tower, int expected)
        {
            Assert.That(GuildKeeps.NeededMembers(claimNum, tower), Is.EqualTo(expected));
        }

        [Test]
        public void ChooseClaimant_MostPresentThenRvrThenId()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuildKeeps.ChooseClaimant([new("b", BotGuildCharter.Social, 5), new("a", BotGuildCharter.Rvr, 4)]), Is.EqualTo("b"));
                Assert.That(GuildKeeps.ChooseClaimant([new("b", BotGuildCharter.Social, 4), new("c", BotGuildCharter.Rvr, 4)]), Is.EqualTo("c"));
                Assert.That(GuildKeeps.ChooseClaimant([new("b", BotGuildCharter.Leveling, 4), new("a", BotGuildCharter.Social, 4)]), Is.EqualTo("a"));
                Assert.That(GuildKeeps.ChooseClaimant([new("a", BotGuildCharter.Rvr, 0)]), Is.Null);
                Assert.That(GuildKeeps.ChooseClaimant([]), Is.Null);
                Assert.That(GuildKeeps.ChooseClaimant(null), Is.Null);
            });
        }

        [Test]
        public void ChooseClaimant_AGuildAtItsClaimLimitDoesNotBlockTheNext()
        {
            // 1.2 play-check prep: the realm's biggest RvR guild already held its one keep, was chosen for every new capture
            // and failed the limit, so no other guild ever claimed.
            Assert.Multiple(() =>
            {
                Assert.That(GuildKeeps.ChooseClaimant([new("big", BotGuildCharter.Rvr, 12, AtClaimLimit: true), new("raid", BotGuildCharter.Raiding, 8)]),
                    Is.EqualTo("raid"));
                Assert.That(GuildKeeps.ChooseClaimant([new("big", BotGuildCharter.Rvr, 12, AtClaimLimit: true)]), Is.Null);
                Assert.That(GuildKeeps.ChooseClaimant([new("big", BotGuildCharter.Rvr, 12), new("raid", BotGuildCharter.Raiding, 8)]),
                    Is.EqualTo("big"), "under the limit the most present still claims");
            });
        }

        [Test]
        public void ClaimDefenseRank_HalfTheForceFromTheClaimingGuild()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuildKeeps.ClaimDefenseRank(true, "g", ["g", "g", "x", null]), Is.Zero);
                Assert.That(GuildKeeps.ClaimDefenseRank(true, "g", ["g", "x", "x", null]), Is.EqualTo(1));
                Assert.That(GuildKeeps.ClaimDefenseRank(true, null, ["g", "g"]), Is.EqualTo(1), "unclaimed keep");
                Assert.That(GuildKeeps.ClaimDefenseRank(false, "g", ["g", "g"]), Is.EqualTo(1), "off keeps today's order");
                Assert.That(GuildKeeps.ClaimDefenseRank(true, "g", []), Is.EqualTo(1));
            });
        }

        // #523, rc.3 (1226c04e6f56): 6 captures gave 0 claim rows and 0 skipped rows. The 1.65 frontier keeps have no
        // components (upstream's keepcomponent table is empty), and the KeepTaken handler returned when it found none.
        private static GameKeep FrontierKeep() => new() { DBKeep = new DbKeep { KeepID = 52, Name = "Caer Benowyc", Realm = 1, BaseLevel = 50 } };

        [Test]
        public void ClaimTimerOwner_ComponentThenDoorThenGuardThenNone()
        {
            GameKeep bare = FrontierKeep();
            Assert.That(GuildKeeps.ClaimTimerOwner(bare), Is.Null, "a keep with nothing still has no owner");
            Assert.That(GuildKeeps.ClaimTimerOwner(null), Is.Null);

            GameKeep guarded = FrontierKeep();
            var guard = (GameKeepGuard)RuntimeHelpers.GetUninitializedObject(typeof(GuardFighter));
            guarded.Guards["g1"] = guard;
            Assert.That(GuildKeeps.ClaimTimerOwner(guarded), Is.SameAs(guard), "only a guard");

            GameKeep withDoor = FrontierKeep();
            var door = new GameKeepDoor { Component = new GameKeepComponent { Keep = withDoor } };
            withDoor.Doors["1"] = door;
            withDoor.Guards["g1"] = guard;
            Assert.That(GuildKeeps.ClaimTimerOwner(withDoor), Is.SameAs(door), "a door before a guard");

            var component = new GameKeepComponent { Keep = withDoor };
            withDoor.KeepComponents.Add(component);
            Assert.That(GuildKeeps.ClaimTimerOwner(withDoor), Is.SameAs(component), "a component, when there is one, as before");
        }

        [Test]
        public void ACapturedKeepWithNoComponentsStillGetsItsClaimTries()
        {
            foreach (GameKeep keep in new[] { FrontierKeep(), WithDoor(FrontierKeep()) })
            {
                Assert.That(keep.KeepComponents, Is.Empty, "a 1.65 frontier keep");
                ECSGameTimer tries = GuildKeeps.BeginClaimTries(keep);
                try
                {
                    Assert.That(tries, Is.Not.Null, "the claim tries start");
                    Assert.That(tries.IsAlive, Is.True);
                    Assert.That(tries.Interval, Is.EqualTo(GuildKeeps.AttemptIntervalMs));
                }
                finally { tries?.Stop(); }
            }
            Assert.That(GuildKeeps.BeginClaimTries(null), Is.Null);
        }

        private static GameKeep WithDoor(GameKeep keep)
        {
            keep.Doors["1"] = new GameKeepDoor { Component = new GameKeepComponent { Keep = keep } };
            return keep;
        }
    }
}
