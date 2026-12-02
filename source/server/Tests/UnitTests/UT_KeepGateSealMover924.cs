using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.Database;
using DOL.GS;
using DOL.GS.Keeps;
using DOL.GS.ServerProperties;
using DOL.GS.ServerRules;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// Issue #924 step 2 (owner decisions 130A and Q131 A): the live mover's keep gate rule without a navmesh. A straight path
    /// across a shut keep door the navmesh does not know holds a gamebot of another realm; it passes when the door is open,
    /// when <c>keep_gate_seal</c> is off, and when the door's keep or id is in <c>keep_gate_seal_off</c>. A detour that
    /// still crosses the door is refused; one round it is taken. The two registered gates Q131 lists are covered too; any
    /// other registered door is not. The doors come through <c>DoorMgr.RegisterDoor</c> and <c>DoorMgr.WidenKeepGates</c>, as
    /// at start-up. The keep planner's door clause (<c>AutonomousKeepApproachNavigation.BlocksPlannedWalk</c>) is checked
    /// for posterns. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_KeepGateSealMover924
    {
        private sealed class Actor : GameBot
        {
            public Actor() : base((OfflineWorldBotRecord)null) { }
            public override int X { get; set; }
            public override int Y { get; set; }
            public override int Z { get; set; }
            public override ushort Heading { get; set; }
            public override bool IsAlive => true;
            public override eRealm Realm { get; set; }
            public override Region CurrentRegion { get; set; }
        }

        private sealed class TestDoor : GameKeepDoor
        {
            public override int X { get; set; }
            public override int Y { get; set; }
            public override int Z { get; set; }
            public override ushort Heading { get; set; }
            public override Region CurrentRegion { get; set; }
            public override eDoorState State { get; set; }
            public bool Postern;
            public override bool IsPostern { get => Postern; set => Postern = value; }
        }

        /// <summary>A straight walk from start to end; with door avoidance filters, optionally a walk round the door.</summary>
        private sealed class Mesh : PathfindingMgrBase
        {
            public bool Registers;
            public bool DetourAround;
            public override bool IsAvailable => true;
            public override bool HasNavmesh(Zone zone) => true;
            public override bool HasLineOfSight(Zone zone, Vector3 from, Vector3 to, EDtPolyFlags[] filters) => true;
            public override bool RegisterDoor(GameDoorBase door) => Registers;
            public override PathfindingResult GetPathStraight(Zone zone, Vector3 from, Vector3 to, EDtPolyFlags[] filters, Span<WrappedPathfindingNode> nodes)
            {
                if (DetourAround && filters == BlockingDoorAvoidanceFilters)
                {
                    nodes[0] = new(from, EDtPolyFlags.Walk);
                    nodes[1] = new(new(from.X + 400, from.Y, from.Z), EDtPolyFlags.Walk);
                    nodes[2] = new(new(to.X + 400, to.Y, to.Z), EDtPolyFlags.Walk);
                    nodes[3] = new(to, EDtPolyFlags.Walk);
                    return new(PathfindingStatus.PathFound, 4);
                }
                nodes[0] = new(from, EDtPolyFlags.Walk);
                nodes[1] = new(to, EDtPolyFlags.Walk);
                return new(PathfindingStatus.PathFound, 2);
            }
        }

        private sealed class Server : GameServer
        {
            protected override IServerRules ServerRulesImpl => new NormalServerRules();
            protected override IObjectDatabase DataBaseImpl => Empty;
        }
        private static readonly IObjectDatabase Empty = DispatchProxy.Create<IObjectDatabase, UT_UnobservedConcentration.EmptyReads>();

        private const ushort RegionId = 924;
        private static readonly Vector3 From = new(1000, 800, 0), To = new(1000, 1200, 0);

        private IPathfindingMgr _previousNav;
        private GameServer _previousServer;
        private bool _seal;
        private string _off;
        private readonly List<int> _registered = new();
        private Region _region;
        private Zone _zone;

        [SetUp]
        public void Setup()
        {
            _previousNav = PathfindingProvider.Instance;
            _previousServer = GameServer.Instance;
            GameServer.LoadTestDouble((Server)RuntimeHelpers.GetUninitializedObject(typeof(Server)));
            _seal = Properties.KEEP_GATE_SEAL;
            _off = Properties.KEEP_GATE_SEAL_OFF;
            Properties.KEEP_GATE_SEAL = true;
            Properties.KEEP_GATE_SEAL_OFF = "";
            _region = (Region)RuntimeHelpers.GetUninitializedObject(typeof(Region));
            typeof(Region).GetField("m_regionData", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_region, new RegionData { Id = RegionId });
            _zone = new Zone(_region, 924, "seal test", 0, 0, 65536, 65536, 924, false, 0, false, 0, 0, 0, 0, 0);
            typeof(Region).GetField("m_zones", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_region, new List<Zone> { _zone });
        }

        [TearDown]
        public void Cleanup()
        {
            foreach (int id in _registered)
                DoorMgr.UnregisterDoor(id);
            _registered.Clear();
            Properties.KEEP_GATE_SEAL = _seal;
            Properties.KEEP_GATE_SEAL_OFF = _off;
            DoorMgr.WidenKeepGates();
            PathfindingProvider.SetPathfindingMgr(_previousNav);
            GameServer.LoadTestDouble(_previousServer);
        }

        private Mesh UseMesh(bool registers = false)
        {
            var mesh = new Mesh { Registers = registers };
            PathfindingProvider.SetPathfindingMgr(mesh);
            return mesh;
        }

        /// <summary>A shut door of a Midgard keep across the walk (heading 0: the way through is +Y), registered as at start-up.</summary>
        private TestDoor Door(int doorId, int keepId, bool postern = false, eRealm keepRealm = eRealm.Midgard, Vector2? keepCentre = null)
        {
            var keep = (GameKeep)RuntimeHelpers.GetUninitializedObject(typeof(GameKeep));
            // Far from the walk, so the mover is never "within the walls" (Pathfinder.CanUseFriendlyKeepDoor).
            Vector2 centre = keepCentre ?? new(50000, 50000);
            keep.DBKeep = new DbKeep { KeepID = keepId, Realm = (byte)keepRealm, X = (int)centre.X, Y = (int)centre.Y };
            keep.Doors = new();
            var component = (GameKeepComponent)RuntimeHelpers.GetUninitializedObject(typeof(GameKeepComponent));
            component.Keep = keep;
            var door = (TestDoor)RuntimeHelpers.GetUninitializedObject(typeof(TestDoor));
            door.X = 1000; door.Y = 1000; door.Z = 0; door.Heading = 0;
            door.CurrentRegion = _region;
            door.State = eDoorState.Closed;
            door.Postern = postern;
            door.DoorId = doorId;
            door.Component = component;
            DoorMgr.RegisterDoor(door);
            _registered.Add(doorId);
            return door;
        }

        private Actor Bot()
        {
            var bot = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
            bot.Realm = eRealm.Albion;
            bot.CurrentRegion = _region;
            bot.X = (int)From.X; bot.Y = (int)From.Y; bot.Z = (int)From.Z;
            typeof(GameLiving).GetField("<TempProperties>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(bot, new PropertyCollection());
            typeof(GameBot).GetProperty(nameof(GameBot.IsAutonomousWorldBot)).SetValue(bot, true);
            typeof(GameBot).GetProperty(nameof(GameBot.PersistentRecord)).SetValue(bot, new OfflineWorldBotRecord { ObjectiveAssignmentId = "travel" });
            typeof(GameNPC).GetField("m_brains", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(bot, new ArrayList());
            typeof(GameNPC).GetField("m_ownBrain", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(bot, new BotBrain());
            return bot;
        }

        /// <summary>Whether a fresh mover of another realm gets a next node on the walk from From to To.</summary>
        private bool Moves(out Vector3? next)
        {
            var path = new Pathfinder(Bot());
            return path.TryGetNextNode(_zone, From, To, out next);
        }

        /// <summary>Whether a fresh mover of <paramref name="realm"/> at <paramref name="from"/> gets a next node towards
        /// <paramref name="to"/>; where it stands afterwards.</summary>
        private bool MovesFrom(Vector3 from, Vector3 to, out Vector3 standsAt, eRealm realm = eRealm.Albion)
        {
            var bot = Bot();
            bot.Realm = realm;
            bot.X = (int)from.X; bot.Y = (int)from.Y; bot.Z = (int)from.Z;
            bool moves = new Pathfinder(bot).TryGetNextNode(_zone, from, to, out _);
            standsAt = new(bot.X, bot.Y, bot.Z);
            return moves;
        }

        private bool MovesFrom(Vector3 from, Vector3 to) => MovesFrom(from, to, out _);

        /// <summary>Caer Caledon's gate (Q131 A) at 1000,1000, heading 0; its Midgard keep 1,200 behind it along +Y (the entry
        /// test's ring 1,200 from the centre, its inner circle 1,100).</summary>
        private TestDoor Caledon()
        {
            var door = Door(KeepGateSeal.CaledonOuterGate, 31, keepCentre: new(1000, 2200));
            DoorMgr.WidenKeepGates();
            Assert.That(KeepGateSeal.CrossingDoors(RegionId), Does.Contain(door));
            return door;
        }

        [Test]
        public void Caledon_TheShutGateHoldsAWalkIn_AndTheOpenGatePasses()
        {
            UseMesh(registers: true);
            var door = Caledon();
            Assert.That(MovesFrom(From, To), Is.False, "straight in through the shut gate");
            Assert.That(MovesFrom(new(1150, 800, 0), new(1150, 1200, 0)), Is.False, "in beside the gate, 150 from its spot");
            Assert.That(MovesFrom(new(600, 1020, 0), new(1050, 1150, 0)), Is.False, "along the wall, then in at the gate");
            Assert.That(MovesFrom(new(1300, 800, 0), new(1300, 1200, 0)), Is.True, "300 from its spot: not the gate's opening");
            door.State = eDoorState.Open;
            Assert.That(MovesFrom(From, To), Is.True, "open gate");
            Assert.That(MovesFrom(new(1150, 800, 0), new(1150, 1200, 0)), Is.True, "open gate, beside");
        }

        // #955 re-review (tmp/955r-caledon-disc-hold): walks that never pass the shut gate are not held.
        [Test]
        public void Caledon_AnNpcStandingAtTheShutGateCanWalkAway()
        {
            UseMesh(registers: true);
            Caledon();
            // 120 outside the shut gate (where a gate attacker stands), walking straight away from the keep.
            Assert.That(MovesFrom(new(1000, 880, 0), new(1000, 300, 0)), Is.True, "walks away from the gate, never enters");
        }

        [Test]
        public void Caledon_AWalkInsideTheCourtyardBehindTheShutGatePasses()
        {
            UseMesh(registers: true);
            Caledon();
            // 150 inside the walls, along the gate: never outside.
            Assert.That(MovesFrom(new(600, 1150, 0), new(1400, 1150, 0)), Is.True, "a walk inside the walls");
        }

        [Test]
        public void Caledon_OpenGateControl()
        {
            UseMesh(registers: true);
            var door = Caledon();
            door.State = eDoorState.Open;
            Assert.That(MovesFrom(new(1000, 880, 0), new(1000, 300, 0)), Is.True, "open gate: walk away");
            Assert.That(MovesFrom(new(600, 1150, 0), new(1400, 1150, 0)), Is.True, "open gate: walk inside");
        }

        [Test]
        public void Caledon_AFriendlyBotBesideTheShutGateIsNotMovedThroughIt()
        {
            UseMesh(registers: true);
            Caledon();
            // A Midgard bot 187 from the gate's spot whose step goes in at the gate (the entry test) but crosses the door's own
            // line 171 along it, past its 160: the door is held for others, never offered to it for passing.
            Vector3 from = new(1180, 950, 0), to = new(1150, 1120, 0);
            Assert.That(KeepGateSeal.WalkBlockedBy(KeepGateSeal.CaledonOuterGate, new(1000, 1000, 0), 0, new(1000, 2200), [from, to]), Is.True);
            var bot = Bot();
            bot.Realm = eRealm.Midgard;
            bot.X = (int)from.X; bot.Y = (int)from.Y;
            var path = new Pathfinder(bot);
            Assert.That(path.TryGetNextNode(_zone, from, to, out _), Is.True, "a friend is not held");
            Assert.That(path.DoorsOfferedForPassing(), Is.Empty, "not offered for passing");
            Assert.That(new Vector3(bot.X, bot.Y, bot.Z), Is.EqualTo(from), "not moved through the gate");

            // Straight through, the door's own line is crossed: then it is offered.
            var straight = new Pathfinder(Bot());
            straight.TryGetNextNode(_zone, From, To, out _);
            Assert.That(straight.DoorsOfferedForPassing().Select(d => d.DoorId), Does.Contain(KeepGateSeal.CaledonOuterGate));
        }

        [Test]
        public void ThePlannerJudgesTheQ131GatesAsTheMoverDoes()
        {
            var mesh = UseMesh(registers: true);
            var door = Caledon();
            var planner = new AutonomousKeepApproachNavigation(mesh, [], [], [door]);
            var nodes = new WrappedPathfindingNode[8];
            PathfindingResult Plan(Vector3 from, Vector3 to) => planner.GetPathStraight(_zone, from, to, mesh.DefaultFilters, nodes);
            Assert.That(Plan(new(1150, 800, 0), new(1150, 1200, 0)).Status, Is.EqualTo(PathfindingStatus.NoPathFound), "in beside the shut gate");
            Assert.That(Plan(new(600, 1020, 0), new(1050, 1150, 0)).Status, Is.EqualTo(PathfindingStatus.NoPathFound), "along the wall, then in");
            Assert.That(Plan(new(1000, 880, 0), new(1000, 300, 0)).Status, Is.EqualTo(PathfindingStatus.PathFound), "away from it");
            Assert.That(Plan(new(600, 1150, 0), new(1400, 1150, 0)).Status, Is.EqualTo(PathfindingStatus.PathFound), "inside, along it");
        }

        [Test]
        public void AShutUnregisteredKeepDoorHoldsTheMover()
        {
            UseMesh();
            var door = Door(924000101, 51);
            DoorMgr.WidenKeepGates();
            Assert.That(DoorMgr.IsUnregisteredInNavmesh(door), Is.True, "the fake mesh has no polygons for it");
            Assert.That(KeepGateSeal.CrossingDoors(RegionId), Does.Contain(door));
            Assert.That(Moves(out _), Is.False, "held at the shut door: the straight detour crosses it too");

            door.State = eDoorState.Open;
            Assert.That(Moves(out Vector3? next), Is.True, "an open door is walked through");
            Assert.That(next, Is.EqualTo(To));
        }

        [Test]
        public void ADetourRoundTheDoorIsTaken()
        {
            var mesh = UseMesh();
            Door(924000102, 51);
            DoorMgr.WidenKeepGates();
            mesh.DetourAround = true;
            Assert.That(Moves(out Vector3? next), Is.True, "the detour does not cross the door");
            Assert.That(next.Value.X, Is.EqualTo(From.X + 400));
        }

        [Test]
        public void TheSwitchTurnsTheRuleOff()
        {
            UseMesh();
            Door(924000103, 51);
            DoorMgr.WidenKeepGates();
            Properties.KEEP_GATE_SEAL = false;
            Assert.That(KeepGateSeal.CrossingDoors(RegionId), Is.Empty, "read live");
            Assert.That(Moves(out _), Is.True, "the old behaviour: the navmesh does not know the door");
        }

        [TestCase("51")]
        [TestCase("7, 924000104")]
        public void TheOffListLeavesAKeepOrADoorOut(string off)
        {
            UseMesh();
            Door(924000104, 51);
            Properties.KEEP_GATE_SEAL_OFF = off;
            DoorMgr.WidenKeepGates();
            Assert.That(KeepGateSeal.CrossingDoors(RegionId), Is.Empty);
            Assert.That(Moves(out _), Is.True);
        }

        [Test]
        public void TheQ131GatesAreCoveredWhileOtherRegisteredDoorsAreNot()
        {
            UseMesh(registers: true);
            var other = Door(924000105, 51);
            DoorMgr.WidenKeepGates();
            Assert.That(DoorMgr.IsUnregisteredInNavmesh(other), Is.False);
            Assert.That(KeepGateSeal.CrossingDoors(RegionId), Is.Empty, "a registered door relies on its polygons");
            Assert.That(Moves(out _), Is.True, "the fake mesh's path has no door polygons, so nothing holds it");
            DoorMgr.UnregisterDoor(924000105);
            _registered.Remove(924000105);

            var berkstead = Door(KeepGateSeal.CrossingRuleDoorIds[0], 51);
            DoorMgr.WidenKeepGates();
            Assert.That(KeepGateSeal.CrossingDoors(RegionId), Does.Contain(berkstead), "Q131 A: Caer Berkstead's outer gate");
            Assert.That(Moves(out _), Is.False);
            Assert.That(KeepGateSeal.CrossingRuleDoorIds, Is.EquivalentTo(new[] { 14078701, 250000301 }), "Berkstead 01 and Caledon 01");
        }

        [Test]
        public void ThePlannerBlocksAShutEnemyPosternUnderTheSeal()
        {
            UseMesh();
            var postern = Door(924000107, 51, postern: true);
            Assert.That(postern.IsAttackableDoor, Is.False);
            Assert.That(postern.IsAlive, Is.False, "a postern has no health");
            Assert.That(AutonomousKeepApproachNavigation.BlocksPlannedWalk(postern, RegionId, eRealm.Albion), Is.True, "enemy, shut");
            Assert.That(AutonomousKeepApproachNavigation.BlocksPlannedWalk(postern, RegionId, eRealm.Midgard), Is.False, "own keep");
            Assert.That(AutonomousKeepApproachNavigation.BlocksPlannedWalk(postern, RegionId + 1, eRealm.Albion), Is.False, "another region");
            postern.State = eDoorState.Open;
            Assert.That(AutonomousKeepApproachNavigation.BlocksPlannedWalk(postern, RegionId, eRealm.Albion), Is.False, "open");
            postern.State = eDoorState.Closed;
            Properties.KEEP_GATE_SEAL = false;
            Assert.That(AutonomousKeepApproachNavigation.BlocksPlannedWalk(postern, RegionId, eRealm.Albion), Is.False, "seal off: as before");

            // A broken gate (attackable, no health) never blocks.
            Properties.KEEP_GATE_SEAL = true;
            var gate = Door(924000108, 51);
            Assert.That(gate.IsAttackableDoor, Is.True);
            Assert.That(AutonomousKeepApproachNavigation.BlocksPlannedWalk(gate, RegionId, eRealm.Albion), Is.False);
        }

        [Test]
        public void SealsNeedsAKeepDoorAndTheSwitch()
        {
            UseMesh();
            var door = Door(924000109, 51);
            Assert.That(KeepGateSeal.Seals(door), Is.True);
            Properties.KEEP_GATE_SEAL_OFF = "51";
            Assert.That(KeepGateSeal.Seals(door), Is.False);
            Properties.KEEP_GATE_SEAL_OFF = "52";
            Assert.That(KeepGateSeal.Seals(door), Is.True);
            Properties.KEEP_GATE_SEAL = false;
            Assert.That(KeepGateSeal.Seals(door), Is.False);
            Properties.KEEP_GATE_SEAL = true;
            Assert.That(KeepGateSeal.Seals((GameDoorBase)RuntimeHelpers.GetUninitializedObject(typeof(GameDoor))), Is.False, "not a keep door");
        }
    }
}
