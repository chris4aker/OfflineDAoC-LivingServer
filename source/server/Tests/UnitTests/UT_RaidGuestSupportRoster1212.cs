using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.Database;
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
    [NonParallelizable]
    public class UT_RaidGuestSupportRoster1212
    {
        private const BindingFlags Hidden = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        private sealed class Member : GameBot
        {
            private Member() : base((OfflineWorldBotRecord)null) { }
        }

        // ---- The pure roster helper.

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

        // ---- The guest filter.

        [Test]
        public void GuestCountsOnlyWhileStillInTheirParty()
        {
            using var server = new EpicTestServerScope();
            Member bot = NewBot(1), other = NewBot(2);
            Group party = new(bot), elsewhere = new(other);
            GamePlayer stays = NewPlayer(), moved = NewPlayer();
            stays.Group = party;
            moved.Group = elsewhere;

            Assert.That(AutonomousRealmRaid.IsSeatedGuest(party, stays), Is.True);
            Assert.That(AutonomousRealmRaid.IsSeatedGuest(party, moved), Is.False, "a guest whose group changed");
            Assert.That(AutonomousRealmRaid.IsSeatedGuest(party, null), Is.False, "no guest");
            Assert.That(AutonomousRealmRaid.IsSeatedGuest(null, stays), Is.False);
            Assert.That(AutonomousRealmRaid.GuestsOf([(party, stays), (party, moved), (elsewhere, null)]),
                Is.EqualTo(new[] { stays }));
        }

        // ---- The wiring: SeatPlayer -> SupportMembers -> OnPlayerLeftParty on a real raid entry.

        [Test]
        public void SeatedPlayerIsInTheRaidRosterUntilTheyLeave()
        {
            using var server = new EpicTestServerScope();
            Type manager = typeof(AutonomousRealmRaid);
            object raid = Activator.CreateInstance(manager.GetNestedType("Raid", BindingFlags.NonPublic), true);
            Member[] ownParty = [NewBot(10), NewBot(11), NewBot(12)];
            Member[] otherParty = [NewBot(20), NewBot(21)];
            Group own = PartyGroup(ownParty), other = PartyGroup(otherParty);
            var parties = (IDictionary)raid.GetType().GetField("Parties").GetValue(raid);
            parties.Add(own, NewParty(ownParty));
            parties.Add(other, NewParty(otherParty));
            GameLiving[] support = ownParty.Concat(otherParty).Cast<GameLiving>().ToArray();
            raid.GetType().GetField("Support").SetValue(raid, support);
            var membership = (IDictionary)manager.GetField("Membership", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            membership.Add(own, raid);
            membership.Add(other, raid);
            GamePlayer player = NewPlayer();
            try
            {
                Assert.That(AutonomousRealmRaid.SupportMembers(ownParty[0]), Is.SameAs(support), "no guest: the bots-only roster");

                Assert.That(Seat(own, player), Is.True);
                player.Group = own;
                GameLiving[] withPlayer = AutonomousRealmRaid.SupportMembers(ownParty[0]);
                Assert.That(withPlayer, Does.Contain(player), "a buffer of the player's own party sees them");
                Assert.That(AutonomousRealmRaid.SupportMembers(otherParty[0]), Does.Contain(player),
                    "a buffer of another party of the raid sees them");
                Assert.That(AutonomousRealmRaid.SupportMembers(otherParty[1]), Is.SameAs(withPlayer),
                    "the roster is cached while nothing changes (the pet cache is keyed on it)");
                Assert.That(raid.GetType().GetField("Support").GetValue(raid), Is.SameAs(support),
                    "the raid's own roster stays bots-only");

                player.Group = null;
                Assert.That(AutonomousRealmRaid.SupportMembers(ownParty[0]), Is.SameAs(support),
                    "a guest who left the party drops out");

                player.Group = own;
                Assert.That(AutonomousRealmRaid.SupportMembers(ownParty[0]), Does.Contain(player));
                LeftParty(own);
                Assert.That(AutonomousRealmRaid.SupportMembers(ownParty[0]), Is.SameAs(support),
                    "the seat given back clears the guest");
            }
            finally
            {
                LeftParty(own);
                membership.Remove(own);
                membership.Remove(other);
            }
        }

        // SeatPlayer and OnPlayerLeftParty are internal to the server.
        private static bool Seat(Group group, GamePlayer player) => (bool)typeof(AutonomousRealmRaid)
            .GetMethod("SeatPlayer", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, [group, null, player]);

        private static void LeftParty(Group group) => typeof(AutonomousRealmRaid)
            .GetMethod("OnPlayerLeftParty", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, [group]);

        private static Member NewBot(int id)
        {
            var bot = (Member)RuntimeHelpers.GetUninitializedObject(typeof(Member));
            bot.DatabaseID = 912120 + id;
            typeof(GameNPC).GetField("m_brains", Hidden).SetValue(bot, new ArrayList());
            return bot;
        }

        private static GamePlayer NewPlayer() => (GamePlayer)RuntimeHelpers.GetUninitializedObject(typeof(GamePlayer));

        private static Group PartyGroup(Member[] bots)
        {
            var group = new Group(bots[0]);
            typeof(Group).GetField("_groupMembers", Hidden).SetValue(group, bots.Cast<GameLiving>().ToList());
            foreach (Member bot in bots)
                bot.Group = group;
            return group;
        }

        private static object NewParty(Member[] bots)
        {
            object party = Activator.CreateInstance(typeof(AutonomousRealmRaid).GetNestedType("Party", BindingFlags.NonPublic), true);
            party.GetType().GetField("Members").SetValue(party, bots.Cast<GameBot>().ToArray());
            party.GetType().GetField("Target").SetValue(party, 8);
            return party;
        }
    }
}
