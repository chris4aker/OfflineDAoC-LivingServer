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
        private TestDoor Door(int doorId, int keepId, bool postern = false, eRealm keepRealm = eRealm.Midgard, Vector2? keepCentre = null,
            Vector3? at = null, ushort heading = 0)
        {
            var keep = (GameKeep)RuntimeHelpers.GetUninitializedObject(typeof(GameKeep));
            // Far from the walk, so the mover is never "within the walls" (Pathfinder.CanUseFriendlyKeepDoor).
            Vector2 centre = keepCentre ?? new(50000, 50000);
            keep.DBKeep = new DbKeep { KeepID = keepId, Realm = (byte)keepRealm, X = (int)centre.X, Y = (int)centre.Y };
            keep.Doors = new();
            var component = (GameKeepComponent)RuntimeHelpers.GetUninitializedObject(typeof(GameKeepComponent));
            component.Keep = keep;
            var door = (TestDoor)RuntimeHelpers.GetUninitializedObject(typeof(TestDoor));
            Vector3 spot = at ?? new(1000, 1000, 0);
            door.X = (int)spot.X; door.Y = (int)spot.Y; door.Z = (int)spot.Z; door.Heading = heading;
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

        // Caer Caledon's gate 01 as the world has it (#955 re-review 2): door 250000301 at 32673,39237,3783, heading 2665, its
        // Midgard keep's centre 33089,38271. The floors are the navmesh's (run 46797855456).
        private static readonly Vector3 CaledonGate = new(32673, 39237, 3783);
        private static readonly Vector2 CaledonKeep = new(33089, 38271);
        private static readonly Vector3 OutsideFloor = new(32584, 39242, 3722), UnderTheGateInside = new(32768, 39105, 3721);

        private TestDoor Caledon()
        {
            var door = Door(KeepGateSeal.CaledonOuterGate, 31, keepCentre: CaledonKeep, at: CaledonGate, heading: 2665);
            DoorMgr.WidenKeepGates();
            Assert.That(KeepGateSeal.CrossingDoors(RegionId), Does.Contain(door));
            return door;
        }

        [Test]
        public void Caledon_TheShutGateHoldsAWalkIn_AndTheOpenGatePasses()
        {
            UseMesh(registers: true);
            var door = Caledon();
            Assert.That(MovesFrom(OutsideFloor, UnderTheGateInside), Is.False, "from the outside floor in under the gate");
            Assert.That(MovesFrom(new(32768, 39315, 3785), new(32768, 39337, 3721)), Is.False, "down from the gate's outer apron");
            door.State = eDoorState.Open;
            Assert.That(MovesFrom(OutsideFloor, UnderTheGateInside), Is.True, "open gate");
            Assert.That(MovesFrom(new(32768, 39315, 3785), new(32768, 39337, 3721)), Is.True, "open gate, from the apron");
        }

        // #955 re-review 2 (c): the floor just inside the walls behind the shut gate walks to the keep.
        [Test]
        public void Caledon_AFloorJustInsideTheShutGateWalksToTheKeep()
        {
            UseMesh(registers: true);
            Caledon();
            Assert.That(MovesFrom(new(32836, 39264, 3722), new(CaledonKeep.X, CaledonKeep.Y, 3722)), Is.True, "32836,39264, 117 behind the door's line");
            foreach (Vector3 floor in UT_KeepGateSealRules924.CaledonInsideFloors)
                Assert.That(MovesFrom(floor, new(CaledonKeep.X, CaledonKeep.Y, 3722)), Is.True, $"{floor}");
        }

        // #955 re-review (tmp/955r-caledon-disc-hold): walks that never pass the shut gate are not held.
        [Test]
        public void Caledon_AnNpcStandingAtTheShutGateCanWalkAway()
        {
            UseMesh(registers: true);
            Caledon();
            Assert.That(MovesFrom(new(32694, 39290, 3779), new(32615, 39473, 3722)), Is.True, "from the gate's apron, away from the keep");
            Assert.That(MovesFrom(new(32646, 39400, 3725), new(32583, 39547, 3720)), Is.True, "from outside the gate, away");
        }

        [Test]
        public void Caledon_AWalkInsideTheCourtyardBehindTheShutGatePasses()
        {
            UseMesh(registers: true);
            Caledon();
            Assert.That(MovesFrom(new(32836, 39264, 3722), new(32677, 39234, 3722)), Is.True, "along the low floor inside");
            Assert.That(MovesFrom(new(32741, 39179, 3786), new(32941, 38912, 3786)), Is.True, "the gate's level, inside");
        }

        [Test]
        public void Caledon_OpenGateControl()
        {
            UseMesh(registers: true);
            var door = Caledon();
            door.State = eDoorState.Open;
            Assert.That(MovesFrom(new(32694, 39290, 3779), new(32615, 39473, 3722)), Is.True, "open gate: walk away");
            Assert.That(MovesFrom(new(32836, 39264, 3722), new(32677, 39234, 3722)), Is.True, "open gate: walk inside");
        }

        [Test]
        public void Caledon_AFriendlyBotBesideTheShutGateIsNotMovedThroughIt()
        {
            UseMesh(registers: true);
            Caledon();
            // A Midgard bot on the gate's outer apron, 123 from its spot, stepping down to the floor under the gateway: the face
            // test blocks it, but the step never crosses the door's own line, so the door is never offered to it for passing.
            Vector3 from = new(32768, 39315, 3785), to = new(32768, 39337, 3721);
            Assert.That(KeepGateSeal.WalkBlockedBy(KeepGateSeal.CaledonOuterGate, CaledonGate, 2665, CaledonKeep, [from, to]), Is.True);
            Assert.That(KeepGateSeal.WalkCrossesDoor([from, to], CaledonGate, 2665), Is.False);
            var bot = Bot();
            bot.Realm = eRealm.Midgard;
            bot.X = (int)from.X; bot.Y = (int)from.Y; bot.Z = (int)from.Z;
            var path = new Pathfinder(bot);
            Assert.That(path.TryGetNextNode(_zone, from, to, out _), Is.True, "a friend is not held");
            Assert.That(path.DoorsOfferedForPassing(), Is.Empty, "not offered for passing");
            Assert.That(new Vector3(bot.X, bot.Y, bot.Z), Is.EqualTo(from), "not moved through the gate");

            // In across the door's own line: then it is offered.
            var through = new Pathfinder(Bot());
            through.TryGetNextNode(_zone, OutsideFloor, UnderTheGateInside, out _);
            Assert.That(through.DoorsOfferedForPassing().Select(d => d.DoorId), Does.Contain(KeepGateSeal.CaledonOuterGate));
        }

        [Test]
        public void ThePlannerJudgesTheQ131GatesAsTheMoverDoes()
        {
            var mesh = UseMesh(registers: true);
            var door = Caledon();
            var planner = new AutonomousKeepApproachNavigation(mesh, [], [], [door]);
            var nodes = new WrappedPathfindingNode[8];
            PathfindingResult Plan(Vector3 from, Vector3 to) => planner.GetPathStraight(_zone, from, to, mesh.DefaultFilters, nodes);
            Assert.That(Plan(OutsideFloor, UnderTheGateInside).Status, Is.EqualTo(PathfindingStatus.NoPathFound), "in under the shut gate");
            Assert.That(Plan(new(32768, 39315, 3785), new(32768, 39337, 3721)).Status, Is.EqualTo(PathfindingStatus.NoPathFound), "down from the apron");
            Assert.That(Plan(new(32694, 39290, 3779), new(32615, 39473, 3722)).Status, Is.EqualTo(PathfindingStatus.PathFound), "away from it");
            Assert.That(Plan(new(32836, 39264, 3722), new(CaledonKeep.X, CaledonKeep.Y, 3722)).Status, Is.EqualTo(PathfindingStatus.PathFound), "inside, to the keep");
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
