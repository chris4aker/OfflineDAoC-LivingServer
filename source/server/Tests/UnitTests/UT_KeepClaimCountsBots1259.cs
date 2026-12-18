using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.Database;
using DOL.GS.Keeps;
using DOL.GS.PacketHandler;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #1259 (owner, 2026-12-18: hired companions and grouped bots inside the keep area count toward the claim number): the
    /// real <c>CheckForClaim</c> of a keep and of a tower, called for a stand-in player (a real GamePlayer in the guild with
    /// the claim rank) whose group is bots, or humans, standing in or out of the keep's area. The claim number is 8 and a
    /// tower needs half, as the server's defaults; neither is changed. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_KeepClaimCountsBots1259
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort RegionId = 1259;
        private const int X = 30_000, Y = 30_000;

        /// <summary>A packet library that keeps the system messages the player is sent.</summary>
        public class Capture : DispatchProxy
        {
            public readonly List<string> Messages = new();

            protected override object Invoke(MethodInfo method, object[] args)
            {
                if (method.Name == "SendMessage" && args.Length > 0 && args[0] is string text)
                    Messages.Add(text);
                Type type = method.ReturnType;
                return type == typeof(void) ? null : type.IsValueType ? Activator.CreateInstance(type) : null;
            }
        }

        private int _claimNum, _claimLimit;

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        [SetUp]
        public void ServerDefaults()
        {
            _claimNum = ServerProperties.Properties.CLAIM_NUM;
            _claimLimit = ServerProperties.Properties.GUILDS_CLAIM_LIMIT;
            ServerProperties.Properties.CLAIM_NUM = 8;
            ServerProperties.Properties.GUILDS_CLAIM_LIMIT = 1;
        }

        [TearDown]
        public void RestoreServerProperties()
        {
            ServerProperties.Properties.CLAIM_NUM = _claimNum;
            ServerProperties.Properties.GUILDS_CLAIM_LIMIT = _claimLimit;
        }

        private sealed class Scene : IDisposable
        {
            public RvrFightWorld World;
            public Region Region;
            public AbstractGameKeep Keep;
            public StandInPlayer Player;
            public Capture Out;
            public Group Group;
            public List<GameLiving> Members;
            public readonly List<GameBot> Bots = new();
            public readonly List<StandInPlayer> Humans = new();
            public void Dispose() => World.Dispose();
        }

        /// <summary>The claimer (leader of a group of his own), in a guild with the claim rank, and a keep or tower at X, Y.</summary>
        private static Scene Make(bool tower)
        {
            var scene = new Scene { World = new RvrFightWorld(1259) };
            Region region = scene.World.AddRegion(RegionId, RegionId, "#1259 flat field (rehearsal)");
            scene.Region = region;

            scene.Keep = tower ? new GameKeepTower() : new GameKeep();
            scene.Keep.DBKeep = new DbKeep
            {
                Name = tower ? "Test tower" : "Test keep", Region = RegionId, X = X, Y = Y, Z = 0,
                Realm = (byte)eRealm.Albion, BaseLevel = 50,
            };
            scene.Keep.CurrentRegion = region;
            scene.Keep.Area = new KeepArea(scene.Keep);
            region.AddArea(scene.Keep.Area);

            scene.Player = StandInPlayer.Make(region, eRealm.Albion, eCharacterClass.Armsman, 50, "Claimer");
            scene.Out = (Capture)DispatchProxy.Create<IPacketLib, Capture>();
            scene.Player.Client.Out = (IPacketLib)scene.Out;
            scene.Player.InternalID = "claimer-1259";
            var guild = new Guild(new DbGuild());
            ((Dictionary<string, GamePlayer>)typeof(Guild).GetField("m_onlineGuildPlayers", Hidden).GetValue(guild))
                .Add(scene.Player.InternalID, scene.Player);
            scene.Player.Guild = guild; // before Enter: no packets to the viewers
            scene.Player.GuildRank = new DbGuildRank { Claim = true };
            Assert.That(scene.Player.Enter(region, X, Y), Is.True, "the claimer entered");
            scene.World.Track(scene.Player);
            scene.Player.CurrentAreas = new List<IArea> { scene.Keep.Area };

            scene.Group = new Group(scene.Player);
            scene.Members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(scene.Group);
            scene.Members.Add(scene.Player);
            scene.Player.Group = scene.Group;
            return scene;
        }

        /// <summary>A real gamebot in the claimer's group, standing inside the keep's area or 6,000 away from it.</summary>
        private static GameBot AddBot(Scene scene, bool inside)
        {
            int i = scene.Bots.Count;
            GameBot bot = scene.World.NewBot(eRealm.Albion, eCharacterClass.Cleric, 50, $"Companion{i}", "GroupPve");
            Assert.That(scene.World.Place(bot, scene.Region, inside ? X + 100 + 40 * i : X + 6_000 + 40 * i, Y), Is.True, "bot placed");
            scene.Members.Add(bot);
            bot.Group = scene.Group;
            Assert.That(bot.EnterPlayerLedGroup(scene.Player), Is.True, "the gamebot joins the player's group");
            scene.Bots.Add(bot);
            return bot;
        }

        /// <summary>Another human player in the claimer's group; the server's area list says where he stands.</summary>
        private static StandInPlayer AddHuman(Scene scene, bool inside)
        {
            int i = scene.Humans.Count;
            StandInPlayer human = StandInPlayer.Make(scene.Region, eRealm.Albion, eCharacterClass.Cleric, 50, $"Friend{i}");
            Assert.That(human.Enter(scene.Region, inside ? X + 100 + 40 * i : X + 6_000 + 40 * i, Y), Is.True, "friend entered");
            scene.World.Track(human);
            human.CurrentAreas = inside ? new List<IArea> { scene.Keep.Area } : new List<IArea>();
            scene.Members.Add(human);
            human.Group = scene.Group;
            scene.Humans.Add(human);
            return human;
        }

        private static string Said(Scene scene) => string.Join(" | ", scene.Out.Messages);

        [Test]
        public void AKeepIsClaimedByAPlayerAndSevenBotsInTheArea()
        {
            using Scene scene = Make(tower: false);
            for (int i = 0; i < 7; i++)
                AddBot(scene, inside: true);
            scene.World.Tick();
            Assert.That(scene.Group.MemberCount, Is.EqualTo(8));
            Assert.That(scene.Keep.CheckForClaim(scene.Player), Is.True, Said(scene));
            Assert.That(scene.Out.Messages, Is.Empty, "no refusal was sent");
        }

        [Test]
        public void BotsOutsideTheAreaDoNotCountAndTheMessageShowsTheCount()
        {
            using Scene scene = Make(tower: false);
            for (int i = 0; i < 4; i++)
                AddBot(scene, inside: true);
            for (int i = 0; i < 3; i++)
                AddBot(scene, inside: false);
            scene.World.Tick();
            Assert.That(scene.Keep.CheckForClaim(scene.Player), Is.False);
            Assert.That(scene.Out.Messages, Does.Contain("Not enough group members are near the keep. You have 5/8."), Said(scene));
        }

        [Test]
        public void AClaimerAloneWithBotsOutsideReadsOneOfEight()
        {
            using Scene scene = Make(tower: false);
            for (int i = 0; i < 7; i++)
                AddBot(scene, inside: false);
            scene.World.Tick();
            Assert.That(scene.Keep.CheckForClaim(scene.Player), Is.False);
            Assert.That(scene.Out.Messages, Does.Contain("Not enough group members are near the keep. You have 1/8."), Said(scene));
        }

        [Test]
        public void ATowerNeedsHalfTheClaimNumber()
        {
            using Scene scene = Make(tower: true);
            for (int i = 0; i < 3; i++)
                AddBot(scene, inside: true);
            for (int i = 0; i < 4; i++)
                AddBot(scene, inside: false);
            scene.World.Tick();
            Assert.That(scene.Group.MemberCount, Is.EqualTo(8));
            Assert.That(scene.Keep.CheckForClaim(scene.Player), Is.True, "the claimer and three bots are four, half of eight: " + Said(scene));
        }

        [Test]
        public void ATowerWithOneBotTooFewInTheAreaSaysThreeOfFour()
        {
            using Scene scene = Make(tower: true);
            for (int i = 0; i < 2; i++)
                AddBot(scene, inside: true);
            for (int i = 0; i < 5; i++)
                AddBot(scene, inside: false);
            scene.World.Tick();
            Assert.That(scene.Keep.CheckForClaim(scene.Player), Is.False);
            Assert.That(scene.Out.Messages, Does.Contain("Not enough group members are near the keep. You have 3/4."), Said(scene));
        }

        [Test]
        public void AGroupOfHumansIsCountedAsBefore()
        {
            using Scene scene = Make(tower: false);
            for (int i = 0; i < 5; i++)
                AddHuman(scene, inside: true);
            for (int i = 0; i < 2; i++)
                AddHuman(scene, inside: false);
            scene.World.Tick();
            Assert.That(scene.Group.MemberCount, Is.EqualTo(8));
            Assert.That(scene.Keep.CheckForClaim(scene.Player), Is.False);
            Assert.That(scene.Out.Messages, Does.Contain("Not enough group members are near the keep. You have 6/8."), Said(scene));

            scene.Out.Messages.Clear();
            scene.Humans[5].CurrentAreas = new List<IArea> { scene.Keep.Area };
            scene.Humans[6].CurrentAreas = new List<IArea> { scene.Keep.Area };
            Assert.That(scene.Keep.CheckForClaim(scene.Player), Is.True, "all eight in the area: " + Said(scene));
        }

        [Test]
        public void HumansAndBotsAreCountedTogether()
        {
            using Scene scene = Make(tower: false);
            for (int i = 0; i < 3; i++)
                AddHuman(scene, inside: true);
            for (int i = 0; i < 4; i++)
                AddBot(scene, inside: true);
            scene.World.Tick();
            Assert.That(scene.Keep.CheckForClaim(scene.Player), Is.True, Said(scene));
        }

        [Test]
        public void ADeadBotInTheAreaIsCountedAsADeadPlayerIs()
        {
            using Scene scene = Make(tower: false);
            for (int i = 0; i < 6; i++)
                AddBot(scene, inside: true);
            GameBot dead = AddBot(scene, inside: true);
            scene.World.Tick();
            dead.Health = 0;
            Assert.That(dead.IsAlive, Is.False, "the bot is dead");
            Assert.That(scene.Keep.CheckForClaim(scene.Player), Is.True, "today a dead player in the area counts; so does a dead bot: " + Said(scene));

            // the same group with a dead human in the bot's place counts the same
            using Scene humans = Make(tower: false);
            for (int i = 0; i < 6; i++)
                AddBot(humans, inside: true);
            StandInPlayer friend = AddHuman(humans, inside: true);
            humans.World.Tick();
            friend.Health = 0;
            Assert.That(friend.IsAlive, Is.False, "the player is dead");
            Assert.That(humans.Keep.CheckForClaim(humans.Player), Is.True, Said(humans));
        }

        [Test]
        public void TheCounterReadsTheGroupsMembersInTheArea()
        {
            using Scene scene = Make(tower: false);
            AddBot(scene, inside: true);
            AddBot(scene, inside: false);
            AddHuman(scene, inside: true);
            scene.World.Tick();
            Assert.That(AbstractGameKeep.CountGroupMembersInArea(scene.Group, scene.Keep.Area), Is.EqualTo(3));
            Assert.That(AbstractGameKeep.CountGroupMembersInArea(null, scene.Keep.Area), Is.Zero);
        }
    }
}
