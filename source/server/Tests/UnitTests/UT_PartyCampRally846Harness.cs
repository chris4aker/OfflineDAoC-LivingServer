using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #846 /camp and /follow, #898 the rally, through the real brains and gates in the fight harness (RvrFightWorld): a
    /// stand-in player and real gamebots befriended into his group on a flat PvE field (a region that is no battleground
    /// and no frontier), with level-matched monsters standing there. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_PartyCampRally846Harness
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const ushort Field = 846, OtherField = 847;
        private const int X = 30_000, Y = 30_000;
        private static readonly eCharacterClass[] Classes =
        [
            eCharacterClass.Mercenary, eCharacterClass.Cleric, eCharacterClass.Wizard,
        ];

        [OneTimeSetUp]
        public void Logging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        private sealed class Scene : IDisposable
        {
            public RvrFightWorld World;
            public Region Region, Other;
            public StandInPlayer Player;
            public readonly List<GameBot> Group = new();
            public GameBot Outsider;
            public void Dispose() => World.Dispose();
        }

        /// <param name="away">Per companion, how far from the player it stands (0: beside him); -1: in the other region.</param>
        private static Scene Make(params int[] away)
        {
            if (away.Length == 0) away = [0, 0, 0];
            var scene = new Scene { World = new RvrFightWorld(846, RvrFightRehearsal.Repeatable) };
            RvrFightWorld world = scene.World;
            scene.Region = world.AddRegion(Field, Field, "#846 flat field (rehearsal)");
            scene.Other = world.AddRegion(OtherField, OtherField, "#898 another region (rehearsal)");
            scene.Player = StandInPlayer.Make(scene.Region, eRealm.Albion, eCharacterClass.Armsman, 22, "Leader");
            Assert.That(scene.Player.Enter(scene.Region, X, Y), Is.True, "the player entered");
            world.Track(scene.Player);
            var group = new Group(scene.Player);
            var members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(group);
            members.Add(scene.Player);
            scene.Player.Group = group;
            for (int i = 0; i < away.Length; i++)
            {
                GameBot bot = world.NewBot(eRealm.Albion, Classes[i % Classes.Length], 22, $"Companion{i}", "GroupPve");
                bool placed = away[i] < 0
                    ? world.Place(bot, scene.Other, X, Y)
                    : world.Place(bot, scene.Region, X - 100 - 40 * i - away[i], Y + 40 * i);
                Assert.That(placed, Is.True, "companion placed");
                members.Add(bot);
                bot.Group = group;
                Assert.That(bot.EnterPlayerLedGroup(scene.Player), Is.True, "the gamebot joins the player's group");
                scene.Group.Add(bot);
            }
            // An autonomous gamebot of the same realm that is not in the player's group, far off.
            scene.Outsider = world.NewBot(eRealm.Albion, eCharacterClass.Armsman, 22, "Outsider", "GroupPve");
            Assert.That(world.Place(scene.Outsider, scene.Region, X + 5_000, Y + 5_000), Is.True, "outsider placed");
            world.Tick();
            scene.Outsider.Brain?.Stop();
            return scene;
        }

        private static GameNPC Monster(Scene scene, string name, int x, int y)
        {
            var npc = new GameNPC { Name = name, Level = 22, Realm = eRealm.None };
            Assert.That(scene.World.Place(npc, scene.Region, x, y), Is.True, name + " placed");
            npc.Brain?.Stop();
            return npc;
        }

        private static int From(GameObject living, int x, int y) =>
            (int)Math.Sqrt((double)(living.X - x) * (living.X - x) + (double)(living.Y - y) * (living.Y - y));

        // ---- /camp and /follow (#846) ----

        [Test]
        public void ControlWithoutACampTheGroupFollowsThePlayerOut()
        {
            using Scene scene = Make();
            scene.Player.MoveInRegionTo(X + 1_500, Y);
            scene.World.Run(15);
            foreach (GameBot bot in scene.Group)
                Assert.That(bot.GetDistanceTo(scene.Player), Is.LessThan(600), $"{bot.Name} followed");
        }

        [Test]
        public void CampHoldsTheSpotWhenThePlayerWalksOffAndFollowResumes()
        {
            using Scene scene = Make();
            string reply = PartyCamp.Make(scene.Player, "command", out bool set);
            Assert.That(set, Is.True, reply);
            Assert.That(PartyCamp.Camped(scene.Player), Is.True);
            foreach (GameBot bot in scene.Group)
                Assert.That(PartyCamp.Holds(bot), Is.True, $"{bot.Name} holds the camp");
            Assert.That(PartyCamp.Holds(scene.Outsider), Is.False, "a gamebot outside the group has no camp");

            scene.Player.MoveInRegionTo(X + 1_500, Y);
            scene.World.Run(15);
            foreach (GameBot bot in scene.Group)
            {
                Assert.That(From(bot, X, Y), Is.LessThan(400), $"{bot.Name} stays at the camp");
                Assert.That(bot.GetDistanceTo(scene.Player), Is.GreaterThan(1_000), $"{bot.Name} didn't follow him out");
            }

            Assert.That(PartyCamp.Follow(scene.Player, "command"), Does.Contain("FOLLOW"));
            Assert.That(PartyCamp.Camped(scene.Player), Is.False);
            scene.World.Run(15);
            foreach (GameBot bot in scene.Group)
                Assert.That(bot.GetDistanceTo(scene.Player), Is.LessThan(600), $"{bot.Name} follows again");
        }

        [Test]
        public void CampedTheyLeaveTheFarPullAndFightWhatIsBroughtBack()
        {
            using Scene scene = Make();
            GameNPC far = Monster(scene, "a far monster", X + 1_500, Y + 300);
            GameNPC near = Monster(scene, "a pulled monster", X + 250, Y);
            PartyCamp.Make(scene.Player, "command", out _);
            // The player stands out at the far one and swings at it.
            scene.Player.MoveInRegionTo(X + 1_400, Y + 300);
            scene.Player.TargetObject = far;
            scene.Player.attackComponent.AttackState = true;
            foreach (GameBot bot in scene.Group)
                Assert.That(CompanionEngagementMode.Allows(bot, far), Is.False, $"{bot.Name}: not out of the camp");
            scene.World.Run(3);
            Assert.That(scene.Group.Any(bot => bot.TargetObject == far), Is.False, "nobody went for the far pull");

            // Back at the camp with the monster on him.
            scene.Player.MoveInRegionTo(X + 200, Y);
            scene.Player.TargetObject = near;
            foreach (GameBot bot in scene.Group)
                Assert.That(CompanionEngagementMode.Allows(bot, near), Is.True, $"{bot.Name}: what is at the camp");
            scene.World.Run(3);
            Assert.That(scene.Group.Any(bot => bot.Brain is BotBrain { HasAggro: true } && !BotPartyRoles.IsSupport(bot)), Is.True,
                "the fighters assist on the pull");
        }

        [Test]
        public void AnAttackOrderTakesThemOutRegroupEndsTheCamp()
        {
            using Scene scene = Make();
            GameNPC far = Monster(scene, "a far monster", X + 1_500, Y);
            PartyCamp.Make(scene.Player, "command", out _);
            scene.Player.TargetObject = far;
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Attack, "command", out bool given);
            Assert.That(given, Is.True);
            Assert.That(CompanionEngagementMode.Allows(scene.Group[0], far), Is.True, "the explicit order wins for its fight");
            Assert.That(PartyCamp.Camped(scene.Player), Is.True, "the camp stays for after it");
            PlayerGroupOrders.Give(scene.Player, GroupOrder.Regroup, "command", out given);
            Assert.That(given, Is.True);
            Assert.That(PartyCamp.Camped(scene.Player), Is.False, "regroup brings them to him: the camp ends");
        }

        [Test]
        public void TheGroupWordsMakeAndBreakCamp()
        {
            using Scene scene = Make();
            Assert.That(PlayerGroupOrders.FromGroupChat(scene.Player, "follow me"), Is.False, "no camp: talk");
            Assert.That(PlayerGroupOrders.FromGroupChat(scene.Player, "camp"), Is.True);
            Assert.That(PartyCamp.Camped(scene.Player), Is.True);
            Assert.That(PlayerGroupOrders.FromGroupChat(scene.Player, "follow"), Is.True);
            Assert.That(PartyCamp.Camped(scene.Player), Is.False);
        }

        // ---- the rally (#898) ----

        [Test]
        public void RallyWalksTheNearAndMovesTheFarAndTheOtherRegion()
        {
            using Scene scene = Make(800, 5_000, -1);
            string reply = PartyRally.Rally(scene.Player, "command", out bool rallied);
            Assert.That(rallied, Is.True, reply);
            Assert.Multiple(() =>
            {
                Assert.That(scene.Group[0].GetDistanceTo(scene.Player), Is.GreaterThan(600), "the near one walks (not moved)");
                Assert.That(scene.Group[1].CurrentRegionID, Is.EqualTo(Field));
                Assert.That(scene.Group[1].GetDistanceTo(scene.Player), Is.LessThan(400), "the far one is beside him");
                Assert.That(scene.Group[2].CurrentRegionID, Is.EqualTo(Field), "the one in another region came over");
                Assert.That(scene.Group[2].GetDistanceTo(scene.Player), Is.LessThan(400));
                Assert.That(From(scene.Outsider, X + 5_000, Y + 5_000), Is.LessThan(5), "the outsider is never moved");
            });
            scene.World.Run(8);
            Assert.That(scene.Group[0].GetDistanceTo(scene.Player), Is.LessThan(PartyRally.ArrivedRadius), "the near one walked over");
        }

        [Test]
        public void ARallyMovesAWalkerThatIsStuck()
        {
            using Scene scene = Make(1_200);
            GameBot stuck = scene.Group[0];
            PartyRally.Rally(scene.Player, "command", out bool rallied);
            Assert.That(rallied, Is.True);
            // It can't walk: its brain is stopped and it stands where it is.
            stuck.Brain?.Stop();
            stuck.StopMovingOnPath();
            stuck.StopMoving();
            Assert.That(stuck.GetDistanceTo(scene.Player), Is.GreaterThan(1_000));
            scene.World.Run(PartyRally.StuckCheckMilliseconds / 1000.0 + 1);
            Assert.That(stuck.GetDistanceTo(scene.Player), Is.LessThan(PartyRally.ArrivedRadius), "moved to him after the check");
        }

        /// <summary>A walker that can't walk: its brain stopped, standing where it is.</summary>
        private static void Freeze(GameBot bot)
        {
            bot.Brain?.Stop();
            bot.StopMovingOnPath();
            bot.StopMoving();
        }

        /// <summary>The bot is in a fight of its own: a monster beside it on its aggro list.</summary>
        private static GameNPC IntoAFight(Scene scene, GameBot bot)
        {
            GameNPC monster = Monster(scene, "its own monster", bot.X - 60, bot.Y);
            ((BotBrain)bot.Brain).ForceAddToAggroList(monster, 500);
            Assert.That(PartyRally.Fighting(bot), Is.True, "in its own fight");
            return monster;
        }

        [Test]
        public void ARallyNeverMovesAFarBotOutOfItsOwnFight()
        {
            using Scene scene = Make(5_000, -1);
            GameBot far = scene.Group[0], other = scene.Group[1];
            Freeze(far);
            IntoAFight(scene, far);
            string reply = PartyRally.Rally(scene.Player, "command", out bool rallied);
            Assert.That(rallied, Is.True, reply);
            Assert.That(reply, Does.Contain("1 still fighting"));
            Assert.That(far.GetDistanceTo(scene.Player), Is.GreaterThan(4_000), "the fighting bot stays in its fight");
            Assert.That(other.CurrentRegionID, Is.EqualTo(Field), "control: the idle one in another region came over");
        }

        [Test]
        public void TheStuckCheckNeverMovesAWalkerThatGotIntoAFight()
        {
            using Scene scene = Make(1_200, 1_200);
            GameBot fighter = scene.Group[0], stuck = scene.Group[1];
            PartyRally.Rally(scene.Player, "command", out bool rallied);
            Assert.That(rallied, Is.True);
            Freeze(fighter);
            Freeze(stuck);
            IntoAFight(scene, fighter); // a monster jumps it on its way
            scene.World.Run(PartyRally.StuckCheckMilliseconds / 1000.0 + 1);
            Assert.That(fighter.GetDistanceTo(scene.Player), Is.GreaterThan(1_000), "not taken out of its fight");
            Assert.That(stuck.GetDistanceTo(scene.Player), Is.LessThan(PartyRally.ArrivedRadius), "control: the idle stuck one is moved");
        }

        [Test]
        public void TheStuckCheckMovesNobodyOnceThePlayerIsInCombat()
        {
            using Scene scene = Make(1_200);
            GameBot stuck = scene.Group[0];
            PartyRally.Rally(scene.Player, "command", out bool rallied);
            Assert.That(rallied, Is.True);
            Freeze(stuck);
            scene.Player.attackComponent.AttackState = true; // a fight starts before the check
            scene.World.Run(PartyRally.StuckCheckMilliseconds / 1000.0 + 1);
            Assert.That(stuck.GetDistanceTo(scene.Player), Is.GreaterThan(1_000), "no move once the player fights (84A)");
            scene.Player.attackComponent.AttackState = false;
            Assert.That(PartyRally.CheckWalkers(scene.Player), Is.Zero, "the check is spent: nothing moves later by itself");
            Assert.That(stuck.GetDistanceTo(scene.Player), Is.GreaterThan(1_000));
        }

        // ---- the /spawn helpers' 3000 pull-back and the camp (#846) ----

        [Test]
        public void TheCampTurnsOffAHelpersPullBackAndItsEndTurnsItOn()
        {
            using Scene scene = Make(0);
            GameBot helper = scene.Group[0];
            // A /spawn helper of this player (the flags the /spawn path sets).
            typeof(GameBot).GetProperty(nameof(GameBot.IsTemporaryGroupHelper))!.SetValue(helper, true);
            typeof(GameBot).GetProperty(nameof(GameBot.Owner))!.SetValue(helper, scene.Player);
            Assert.That(helper.IsTemporaryGroupHelper && helper.Owner == scene.Player, Is.True);
            PartyCamp.Make(scene.Player, "command", out bool set);
            Assert.That(set, Is.True);
            Assert.That(PartyCamp.Holds(helper), Is.True);
            Freeze(helper);

            scene.Player.MoveInRegionTo(X + TemporaryCompanionRecovery.MaximumLeaderDistance + 1_000, Y);
            Assert.That(helper.GetDistanceTo(scene.Player), Is.GreaterThan(TemporaryCompanionRecovery.MaximumLeaderDistance));
            Assert.That(helper.TryReturnTemporaryCompanionToLeader(), Is.False, "camped: no pull-back");
            Assert.That(From(helper, X, Y), Is.LessThan(400), "it stays at the camp");

            PartyCamp.Follow(scene.Player, "command");
            scene.World.Run(TemporaryCompanionRecovery.CheckIntervalMilliseconds / 1000.0 + 0.5);
            Freeze(helper);
            helper.TryReturnTemporaryCompanionToLeader();
            Assert.That(helper.GetDistanceTo(scene.Player), Is.LessThan(400), "camp over: the pull-back brings it to him");
        }

        [Test]
        public void ARallyIsRefusedInCombatAndDuringItsCooldown()
        {
            using Scene scene = Make(5_000);
            GameBot far = scene.Group[0];
            int before = far.GetDistanceTo(scene.Player);
            scene.Player.attackComponent.AttackState = true; // the player swings at something
            string reply = PartyRally.Rally(scene.Player, "command", out bool rallied);
            Assert.That(rallied, Is.False);
            Assert.That(reply, Does.Contain("combat"));
            Assert.That(far.GetDistanceTo(scene.Player), Is.EqualTo(before), "nobody moved mid-fight");
            Assert.That(PartyRally.LastRally(scene.Player), Is.Zero, "a refused rally starts no cooldown");

            scene.Player.attackComponent.AttackState = false;
            PartyRally.Rally(scene.Player, "command", out rallied);
            Assert.That(rallied, Is.True, "out of combat it runs");
            Assert.That(far.GetDistanceTo(scene.Player), Is.LessThan(400));
            reply = PartyRally.Rally(scene.Player, "command", out rallied);
            Assert.That(rallied, Is.False, "the cooldown holds");
            Assert.That(reply, Does.Contain("Wait"));
        }

        [Test]
        public void ARallyEndsTheCamp()
        {
            using Scene scene = Make();
            PartyCamp.Make(scene.Player, "command", out _);
            Assert.That(PlayerGroupOrders.FromGroupChat(scene.Player, "rally"), Is.True);
            Assert.That(PartyCamp.Camped(scene.Player), Is.False);
            Assert.That(PartyRally.LastRally(scene.Player), Is.GreaterThan(0));
        }
    }
}
