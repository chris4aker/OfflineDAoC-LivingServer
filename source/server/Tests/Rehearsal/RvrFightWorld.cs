using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using DOL.AI.Brain;
using DOL.Database;
using DOL.Events;
using DOL.Language;
using DOL.GS.PropertyCalc;
using DOL.GS.ServerProperties;
using DOL.GS.ServerRules;
using DOL.Logging;

namespace DOL.GS.Tests.Rehearsal
{
    /// <summary>
    /// The RvR fight rehearsal's world (#520, docs/rvr-audit-1.2.3/evidence.md F2, F6 and section 5.2): one real
    /// <see cref="Region"/> with one flat stand-in zone, real gamebots (<see cref="GameBot"/> built from a record, with
    /// their real class, stats, specializations and property calculators), and the game loop's own services ticked in
    /// the loop's order (<c>GameLoop.BuildTickSequence</c>) on this thread, 30 ticks a simulated second. The brains are
    /// the bots' own (<see cref="BotBrain.Think"/> through <see cref="NpcService"/>), and damage, crowd control and
    /// interrupts go through the server's own spell handlers, attack component and effect list.
    ///
    /// What is stood in, because CI has no world database and no navmesh:
    /// - the database: reads find nothing, writes are accepted and dropped;
    /// - the zone and its navmesh: a flat 65,536-unit square under a flat stand-in navmesh (<see cref="FlatNavmesh"/>): paths
    ///   are straight lines and line of sight is always clear;
    /// - the spells: the world database's spell table is not in CI, so each class gets a short era-shaped kit
    ///   (<see cref="RvrFightKits"/>): heals, a direct-damage nuke, the crowd controllers' mez; the handlers are the server's;
    /// - the server settings: every ServerProperty at its shipped (attribute) default, plus what a scenario sets;
    /// - the frontier scan and the coordinator: see <see cref="RvrFightScan"/> (the controller's scan is private, needs a
    ///   navmesh and rolls BotRandom, so the rehearsal scans with the same public rule and seeded rolls).
    /// The world never writes to disk and restores every static it changed when disposed.
    /// </summary>
    public sealed class RvrFightWorld : IDisposable
    {
        public const int TicksPerSecond = 30;
        public const long Start = 1_000_000;
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags HiddenStatic = BindingFlags.Static | BindingFlags.NonPublic;

        private sealed class Server : GameServer
        {
            protected override IObjectDatabase DataBaseImpl => Db;
            protected override IServerRules ServerRulesImpl => Rules;
        }

        private static readonly IObjectDatabase Db = DispatchProxy.Create<IObjectDatabase, NothingStored>();
        private static readonly IServerRules Rules = new NormalServerRules();

        /// <summary>The stand-in database: reads find nothing, saves and adds succeed and keep nothing.</summary>
        public class NothingStored : DispatchProxy
        {
            protected override object Invoke(MethodInfo method, object[] args)
            {
                Type type = method.ReturnType;
                if (type == typeof(void))
                    return null;
                if (type == typeof(bool))
                    return !method.Name.StartsWith("Select") && !method.Name.StartsWith("Find");
                if (type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type))
                {
                    Type item = type.GetGenericArguments()[0];
                    return Activator.CreateInstance(typeof(List<>).MakeGenericType(item));
                }
                return type.IsValueType ? Activator.CreateInstance(type) : null;
            }
        }

        private static readonly PropertyInfo Clock = typeof(GameLoop).GetProperty(nameof(GameLoop.GameLoopTime));
        private static readonly FieldInfo ThreadPoolField = typeof(GameLoop).GetField("_threadPool", HiddenStatic);
        private static readonly FieldInfo TickDurationField = typeof(GameLoop).GetField("<TickDuration>k__BackingField", HiddenStatic);

        private readonly GameServer _previousServer;
        private readonly long _previousClock;
        private readonly object _previousPool;
        private readonly double _previousTickDuration;
        private readonly SynchronizationContext _previousContext;
        private readonly IPropertyCalculator[] _previousCalculators;
        private readonly Dictionary<FieldInfo, object> _previousProperties = new();
        private readonly Dictionary<ushort, Region> _previousRegions = new();
        private readonly List<ushort> _addedRegions = new();
        private readonly object _previousTranslations;
        private readonly string _previousLanguage;
        private readonly Util.SeededRandomScope _random;
        private readonly IPathfindingMgr _previousNav;
        private readonly List<Action> _undo = new();
        private readonly List<GameLiving> _livings = new();
        private readonly ErrorCapture _errors;
        private readonly FreshServiceStores _stores;
        private readonly PinnedStatics _statics;
        private readonly FreshBotMemory _memory;
        private readonly bool _navReplaced, _randomOpen;
        private bool _disposed, _clockSet;
        private long _nextBotId;

        public int Seed { get; }
        /// <summary>The flat stand-in navmesh (a scenario may stand walls on it that block line of sight).</summary>
        public FlatNavmesh Nav { get; private set; }
        public Region Region { get; private set; }
        public IReadOnlyList<GameLiving> Livings => _livings;
        public RvrFightRecorder Recorder { get; }
        public long Now => GameLoop.GameLoopTime;
        public long Elapsed => GameLoop.GameLoopTime - Start;

        /// <summary>Every error line logged while the world lived.</summary>
        public IReadOnlyList<string> Errors => _errors.Lines;

        /// <summary>
        /// Errors a service caught (the entity that threw was removed from the world, GameServiceUtils), and, since the #967
        /// review (#605), errors the gamebot goal runner caught ("Autonomous goal execution failed": the goal threw, the bot
        /// lost its camp and waits 15 s; AutonomousWorldBotController). Before, the storm's StartKeepManager
        /// NullReferenceException (#966) was logged as the second kind and passed every "no service threw" check.
        /// </summary>
        public int ServiceErrors => _errors.Lines.Count(IsThrowLine);

        /// <summary>Whether an error line says something threw and was caught: a service's or the goal runner's. Pure.</summary>
        public static bool IsThrowLine(string line) => line != null &&
            (line.StartsWith("Critical error encountered", StringComparison.Ordinal) ||
             line.StartsWith(GoalFailedPrefix, StringComparison.Ordinal));

        /// <summary>The goal runner's error line (AutonomousWorldBotController.Tick's catch).</summary>
        public const string GoalFailedPrefix = "Autonomous goal execution failed";

        public RvrFightWorld(int seed, IReadOnlyDictionary<string, object> settings = null)
        {
            Seed = seed;
            _nextBotId = 9_520_000_000L + seed * 1_000L;
            _previousServer = GameServer.Instance;
            _previousClock = GameLoop.GameLoopTime;
            _previousPool = ThreadPoolField.GetValue(null);
            _previousTickDuration = GameLoop.TickDuration;
            _previousContext = SynchronizationContext.Current;
            // #973 review: a constructor that throws part way puts back what it had changed (Dispose skips the rest)
            try
            {
                var server = (Server)RuntimeHelpers.GetUninitializedObject(typeof(Server));
                typeof(GameServer).GetField("m_database", Hidden)?.SetValue(server, Db);
                try
                {
                    typeof(DOL.Network.BaseServer).GetField("<Configuration>k__BackingField", Hidden)?.SetValue(server, new GameServerConfiguration());
                }
                catch (Exception)
                {
                    // without a configuration only the code that reads the server type differs (none the fight reaches)
                }
                GameServer.LoadTestDouble(server);
                // #605 (review of #967): every world's stand-in server has an empty keep manager from the start. A goal's turn
                // that asks for the keeps (a battleground's, a frontier tour's) otherwise made the server start its own, which
                // threw (GameServer.StartKeepManager) and cost that bot its turn: scenario 7's and the open field's gamebots
                // hit it too, not only the storm's. A scenario may still give it keeps (StandInKeeps).
                StandInKeeps();
                // the NPC manager's ambient texts, which AddToWorld reads (empty: the database holds none)
                typeof(GameServer).GetProperty(nameof(GameServer.NpcManager)).SetValue(server, new NpcManager(server));

                PropertyInfo translations = typeof(LanguageMgr).GetProperty(nameof(LanguageMgr.Translations));
                _previousTranslations = translations.GetValue(null);
                _previousLanguage = Properties.SERV_LANGUAGE;
                if (_previousTranslations == null)
                    translations.SetValue(null, Activator.CreateInstance(translations.PropertyType));
                _undo.Add(() =>
                {
                    translations.SetValue(null, _previousTranslations);
                    Properties.SERV_LANGUAGE = _previousLanguage;
                });

                // AutonomousBeggars chooses its beggars once per run from the world database and keeps the set: under this
                // world's empty stand-in database that is an empty set, which outlived the world and made every later test
                // that asks who begs see no beggar (UT_BotCrafterRoster, #664's CI). Put back what was there.
                FieldInfo beggars = typeof(AutonomousBeggars).GetField("_chosen", HiddenStatic);
                object previousBeggars = beggars?.GetValue(null);
                _undo.Add(() => beggars?.SetValue(null, previousBeggars));
                ShippedSettings(settings);
                Properties.SERV_LANGUAGE ??= "EN";

                var calculators = (IPropertyCalculator[])typeof(GameLiving).GetField("m_propertyCalc", HiddenStatic).GetValue(null);
                _previousCalculators = calculators.ToArray();
                GameLiving.LoadCalculators();

                _clockSet = true;
                Clock.SetValue(null, Start);
                TickDurationField.SetValue(null, 1000.0 / TicksPerSecond);
                var pool = new GameLoopThreadPoolSingleThreaded();
                pool.Init();
                // Init makes this thread look like the game loop's; loads that wait on a task then wait on a service that
                // is not running. The rehearsal runs the services itself, so the thread keeps its own context.
                SynchronizationContext.SetSynchronizationContext(_previousContext);
                ThreadPoolField.SetValue(null, pool);

                // #605: the services tick their objects in store order, so each world starts with empty stores (what earlier
                // tests left there would otherwise change the order the bots think in, and a seed would not repeat)
                _stores = new FreshServiceStores();
                _statics = new PinnedStatics();
                StartGoalAllocatorClock();
                _memory = new FreshBotMemory();
                _previousNav = PathfindingProvider.Instance;
                _navReplaced = true;
                PathfindingProvider.SetPathfindingMgr(Nav = new FlatNavmesh(seed));
                _random = Util.SeededScope(seed);
                _randomOpen = true;
                _errors = new ErrorCapture();
                Recorder = new RvrFightRecorder(this);
                ForgetRvrState();
            }
            catch (Exception)
            {
                Dispose();
                throw;
            }
        }

        /// <summary>
        /// #605 (PR #982): the goal allocator's one-minute clock (AutonomousObjectiveAssignments.ReconcileIfDue) is
        /// process-wide. A fresh process holds it at 0, so the first world in a process ran the allocator's pass on its first
        /// tick, whose Fisher-Yates shuffle draws from BotRandom since #982, and every later world found it a minute past the
        /// last world's start and skipped it: the first world's bot stream parted from the next one's at tick one (PR #990's
        /// scenario 8, run on its own). Each world now starts as if the pass had just run: the bots keep the goals their
        /// scenario gave them for the first minute, as in every world but a process's first before, and the pass falls due
        /// at the same tick in every world. Set after the pinned statics and before the seed opens; it draws nothing.
        /// </summary>
        private static void StartGoalAllocatorClock()
        {
            FieldInfo clock = typeof(AutonomousObjectiveAssignments).GetField("_nextRebalanceTick", HiddenStatic);
            object interval = typeof(AutonomousObjectiveAssignments).GetField("RebalanceIntervalMilliseconds", HiddenStatic)
                ?.GetRawConstantValue();
            if (clock == null || interval is not long minute)
                throw new InvalidOperationException("#605: the goal allocator's clock or interval was renamed; update the rehearsal");
            clock.SetValue(null, Start + minute);
        }

        /// <summary>
        /// The server's process-wide RvR tables, emptied when a world starts and when it ends. Each world starts its clock at
        /// <see cref="Start"/> and reuses region ids and object ids, so entries another fight world left (an earlier test)
        /// would read as fresh and as the same enemies here (review of PR #787: the rehearsal opened differently after
        /// UT_BattlegroundFights617).
        /// </summary>
        private static void ForgetRvrState()
        {
            AutonomousWorldBotController.RvrContactTable.Clear();
            AutonomousWorldBotController.RvrContactShadowTally.Clear();
            AutonomousBattlegroundRallyContact.Clear();
            // #486: a gamebot's "brb" is noted by its id; a chat test's "brb" for the same id would hold a bot of this world still.
            BotWordsWithActs.Clear();
            foreach (string name in new[] { "RvrPerceptionMemory", "RvrObservers" })
            {
                object table = typeof(AutonomousWorldBotController).GetField(name, HiddenStatic)?.GetValue(null);
                table?.GetType().GetMethod("Clear", Type.EmptyTypes)?.Invoke(table, null);
            }
            ForgetWarbandRosters();
        }

        /// <summary>
        /// #605 Q1 (batch 8, Scenario 8 parted at trace line 1949): the support rosters' ten-second rebuild clock
        /// (RealmWarbandSupport._next) is process-wide. A world ends with an immediate rebuild that sets it ten seconds past
        /// that world's end, so the next world, whose clock starts again at <see cref="Start"/>, got no timed rebuild for its
        /// whole run, while the first world in a process got one every ten seconds. Since Q1 the size-up reads the rosters, so
        /// the two runs of one seed fought differently. Each world now starts with no rosters and the clock due at once.
        /// </summary>
        private static void ForgetWarbandRosters()
        {
            FieldInfo next = typeof(RealmWarbandSupport).GetField("_next", HiddenStatic)
                ?? throw new InvalidOperationException("#605: RealmWarbandSupport._next was renamed; update the rehearsal");
            next.SetValue(null, 0L);
            foreach (string name in new[] { "_groups", "_leads", "_leadIds", "_scopes" })
            {
                FieldInfo field = typeof(RealmWarbandSupport).GetField(name, HiddenStatic)
                    ?? throw new InvalidOperationException($"#605: RealmWarbandSupport.{name} was renamed; update the rehearsal");
                field.SetValue(null, Activator.CreateInstance(field.FieldType));
            }
        }

        /// <summary>Every ServerProperty at its shipped default (the attribute's), then the scenario's values.</summary>
        private void ShippedSettings(IReadOnlyDictionary<string, object> settings)
        {
            foreach (FieldInfo field in typeof(Properties).GetFields(BindingFlags.Static | BindingFlags.Public))
            {
                if (field.IsInitOnly || field.GetCustomAttribute<ServerPropertyAttribute>() is not { } attribute)
                    continue;
                _previousProperties[field] = field.GetValue(null);
                object value = attribute.DefaultValue;
                if (settings != null && settings.TryGetValue(attribute.Key, out object chosen))
                    value = chosen;
                try
                {
                    field.SetValue(null, value == null ? null : Convert.ChangeType(value, field.FieldType, System.Globalization.CultureInfo.InvariantCulture));
                }
                catch (Exception)
                {
                    // a default of another type (none today): keep the field as it was
                }
            }
        }

        /// <summary>A real region with one flat zone covering it (no navmesh), registered with WorldMgr while the world lives.</summary>
        public Region AddRegion(ushort regionId, ushort zoneId, string name)
        {
            var region = new Region(new RegionData { Id = regionId, Name = name, Description = name, Mobs = [] });
            region.Zones.Add(new Zone(region, zoneId, name, 0, 0, 65536, 65536, zoneId, false, 0, false, 0, 0, 0, 0, 0)
            {
                IsPathfindingEnabled = true, // under the flat stand-in navmesh
            });
            if (WorldMgr.Regions.TryGetValue(regionId, out Region previous))
                _previousRegions[regionId] = previous;
            WorldMgr.Regions[regionId] = region;
            _addedRegions.Add(regionId);
            Region ??= region;
            return region;
        }

        /// <summary>
        /// A level-<paramref name="level"/> autonomous gamebot of a real class, built as the server loads one from its
        /// record (stats, specializations, starter gear, property calculators); not yet in the world.
        /// </summary>
        public GameBot NewBot(eRealm realm, eCharacterClass characterClass, byte level, string name, string objective = "RvR")
        {
            eRace race = RvrFightKits.Race(realm, characterClass);
            var record = new OfflineWorldBotRecord
            {
                BotId = ++_nextBotId, Name = name, Realm = (int)realm, ClassId = (int)characterClass,
                ClassName = characterClass.ToString(), RaceId = (int)race, RaceName = race.ToString(), Level = level,
                IsAlive = true, ObjectiveKind = objective, LastSavedUtc = string.Empty,
            };
            var bot = new GameBot(record);
            bot.Spells = RvrFightKits.For(characterClass, level);
            if (bot.CharacterClass.ClassType != eClassType.ListCaster)
                ArmStandIn(bot);
            return bot;
        }

        /// <summary>Puts a living into the region at a spot, as AddToWorld does in game.</summary>
        public bool Place(GameLiving living, Region region, int x, int y, int z = 0, ushort heading = 0)
        {
            living.CurrentRegion = region;
            living.X = x;
            living.Y = y;
            living.Z = z;
            living.Heading = heading;
            if (living is GameNPC npc)
                npc.SpawnPoint = new Point3D(x, y, z);
            bool added = living.AddToWorld();
            if (added)
            {
                living.Health = living.MaxHealth;
                living.Mana = living.MaxMana;
                living.Endurance = living.MaxEndurance;
                _livings.Add(living);
            }
            return added;
        }

        /// <summary>
        /// #966: a keep manager for this world's stand-in server, holding <paramref name="keeps"/> (none: an empty one). Without
        /// one the first bot that asks for it (a battleground goal's turn) makes the server start its own, which threw in
        /// the stand-in server (GameServer.StartKeepManager) and cost that bot its turn. The server goes with the world.
        /// </summary>
        public DOL.GS.Keeps.DefaultKeepManager StandInKeeps(params DOL.GS.Keeps.AbstractGameKeep[] keeps)
        {
            var manager = new DOL.GS.Keeps.DefaultKeepManager();
            foreach (DOL.GS.Keeps.AbstractGameKeep keep in keeps)
                manager.Keeps[keep.KeepID] = keep;
            typeof(GameServer).GetField("m_keepManager", Hidden).SetValue(GameServer.Instance, manager);
            return manager;
        }

        /// <summary>Counts a living the scenario put in the world itself (the recorder watches it; Dispose takes it out).</summary>
        public void Track(GameLiving living)
        {
            if (!_livings.Contains(living))
                _livings.Add(living);
        }

        /// <summary>
        /// A bot-only RvR party, as the coordinator forms one (the leader first), registered with the coordinator as its
        /// own session (AutonomousBotGroupCoordinator.NewSession needs a rendezvous on a navmesh, so the session is made
        /// here: its rendezvous is where the party stands, its task clock is an RvR one, and it is past its assembly).
        /// Without a session the coordinator's pulse disbands the group as it would an orphan.
        /// </summary>
        public Group Form(IReadOnlyList<GameLiving> members)
        {
            var group = new Group(members[0]);
            foreach (GameLiving member in members)
                group.AddMember(member);
            GroupMgr.AddGroup(group);
            if (members[0] is GameBot leader)
                AdoptSession(group, leader, members.Count);
            _undo.Add(() =>
            {
                foreach (GameLiving member in group.GetMembersInTheGroup().ToList())
                    member.Group = null;
                GroupMgr.RemoveGroup(group);
                RvrFightBoards.Forget(group);
            });
            return group;
        }

        private static readonly Type SessionType = typeof(AutonomousBotGroupCoordinator).GetNestedType("Session", BindingFlags.NonPublic);
        private static readonly FieldInfo SessionsField = typeof(AutonomousBotGroupCoordinator).GetField("Sessions", HiddenStatic);
        private int _sessions;

        private void AdoptSession(Group group, GameBot leader, int size)
        {
            object session = Activator.CreateInstance(SessionType);
            void Set(string name, object value) => SessionType.GetProperty(name).SetValue(session, value);
            Set("Group", group);
            Set("Leader", leader);
            Set("Id", AutonomousBotGroupCoordinator.SessionId(leader.Realm, 9_000 + Seed % 1_000 * 10 + ++_sessions));
            Set("Rendezvous", new System.Numerics.Vector3(leader.X, leader.Y, leader.Z));
            Set("RendezvousRegion", leader.CurrentRegionID);
            Set("RendezvousName", "rehearsal field");
            Set("TaskClock", new AutonomousGroupTaskClock(eAutonomousObjectiveKind.RvR, new Random(Seed)));
            Set("ObjectiveKind", eAutonomousObjectiveKind.RvR);
            Set("LockedSize", size);
            Set("Phase", "Choosing group target");
            Set("LeaderReadyForAssembly", true);
            var sessions = (IDictionary)SessionsField.GetValue(null);
            sessions[group] = session;
            _undo.Add(() => sessions.Remove(group));
        }

        /// <summary>
        /// Stand-in weapon training for a melee gamebot: the class's spec lines and their weapon abilities come from the world
        /// database (SkillBase), which CI lacks, so the bot is given the weapon abilities and then arms itself through its own
        /// starter-weapon code (GameBot.EnsureAutonomousStarterWeapon: a generated weapon of its class's type and level).
        /// </summary>
        public static void ArmStandIn(GameBot bot)
        {
            foreach (FieldInfo field in typeof(Abilities).GetFields(BindingFlags.Static | BindingFlags.Public))
                if (field.Name.StartsWith("Weapon_", StringComparison.Ordinal) && field.GetValue(null) is string key && !bot.HasAbility(key))
                    bot.AddAbility(SkillBase.GetAbility(key, 1), false);
            typeof(GameBot).GetMethod("EnsureAutonomousStarterWeapon", Hidden)?.Invoke(bot, null);
        }

        /// <summary>The game loop: <paramref name="seconds"/> simulated seconds of the server's services, in their order.</summary>
        public void Run(double seconds, Action<RvrFightWorld> eachTick = null)
        {
            int ticks = (int)Math.Round(seconds * TicksPerSecond);
            for (int i = 0; i < ticks; i++)
            {
                Tick();
                eachTick?.Invoke(this);
            }
        }

        public void Tick()
        {
            long next = GameLoop.GameLoopTime + 1000 / TicksPerSecond + (GameLoop.GameLoopTime % 3 == 0 ? 1 : 0);
            Clock.SetValue(null, next);
            GameLoopService.Instance.Tick();
            TimerService.Instance.Tick();
            NpcService.Instance.Tick();
            AttackService.Instance.Tick();
            CastingService.Instance.Tick();
            EffectService.Instance.Tick();
            EffectListService.Instance.BeginTick();
            EffectListService.Instance.EndTick();
            MovementService.Instance.Tick();
            ReaperService.Instance.Tick();
            ZoneService.Instance.Tick();
            Recorder.Observe();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            // #973 review: what the world changed is put back even when taking its livings out throws
            try
            {
                Recorder?.Dispose();
                foreach (GameLiving living in _livings)
                {
                    try
                    {
                        if (living.ObjectState == GameObject.eObjectState.Active)
                            living.RemoveFromWorld();
                    }
                    catch (Exception)
                    {
                        // the world is going anyway
                    }
                    if (living is GameNPC npc && npc.Brain != null)
                        ServiceObjectStore.Remove(npc.Brain);
                    if (living.castingComponent != null) ServiceObjectStore.Remove(living.castingComponent);
                    if (living.effectListComponent != null) ServiceObjectStore.Remove(living.effectListComponent);
                    if (living.movementComponent != null) ServiceObjectStore.Remove(living.movementComponent);
                    if (living.attackComponent != null) ServiceObjectStore.Remove(living.attackComponent);
                    if (living is GameBot bot)
                    {
                        AutonomousBotRegistry.Unregister(bot);
                        AutonomousStuckWatchdog.Unregister(bot);
                        RvrFightBoards.Forget(bot);
                    }
                }
                // the services drop what was removed on their next pass
                for (int i = 0; i < 3; i++)
                {
                    Clock.SetValue(null, GameLoop.GameLoopTime + 34);
                    TimerService.Instance.Tick();
                    NpcService.Instance.Tick();
                    AttackService.Instance.Tick();
                    CastingService.Instance.Tick();
                    EffectService.Instance.Tick();
                    EffectListService.Instance.BeginTick();
                    EffectListService.Instance.EndTick();
                    MovementService.Instance.Tick();
                    ZoneService.Instance.Tick();
                }
            }
            finally
            {
                _stores?.Dispose();
                _statics?.Dispose();
                _memory?.Dispose();
                for (int i = _undo.Count - 1; i >= 0; i--)
                    _undo[i]();
                foreach (ushort id in _addedRegions)
                    WorldMgr.Regions.Remove(id);
                foreach (var (id, region) in _previousRegions)
                    WorldMgr.Regions[id] = region;
                ForgetRvrState();
                _errors?.Dispose();
                if (_randomOpen)
                    _random.Dispose();
                if (_navReplaced)
                    PathfindingProvider.SetPathfindingMgr(_previousNav);
                ThreadPoolField.SetValue(null, _previousPool);
                TickDurationField.SetValue(null, _previousTickDuration);
                SynchronizationContext.SetSynchronizationContext(_previousContext);
                if (_previousCalculators != null)
                {
                    var calculators = (IPropertyCalculator[])typeof(GameLiving).GetField("m_propertyCalc", HiddenStatic).GetValue(null);
                    Array.Copy(_previousCalculators, calculators, calculators.Length);
                }
                foreach (var (field, value) in _previousProperties)
                    field.SetValue(null, value);
                if (_clockSet)
                    Clock.SetValue(null, _previousClock);
                GameServer.LoadTestDouble(_previousServer);
            }
        }

        /// <summary>
        /// #605: the server's service object stores (ServiceObjectStore: brains, components, effects, timers, sub-zone
        /// objects), emptied for the world's life. The services tick their objects in store order, and a store reuses and
        /// compacts its slots, so whatever earlier tests left in them changed the order the bots thought in from one run of a
        /// seed to the next. The stores' own state is set aside and put back when the world ends; whatever is still in the
        /// world's stores then (a timer or an effect that outlived it) goes back into the server's own, as it would have.
        /// </summary>
        private sealed class FreshServiceStores : IDisposable
        {
            private static readonly FieldInfo ArraysField = typeof(ServiceObjectStore).GetField("_serviceObjectArrays", HiddenStatic);
            private static readonly MethodInfo AddMethod = typeof(ServiceObjectStore).GetMethod(nameof(ServiceObjectStore.Add));
            private readonly List<(object Array, FieldInfo Field, object Value)> _saved = new();
            private readonly List<object> _arrays = new();

            public FreshServiceStores()
            {
                foreach (object entry in (IEnumerable)ArraysField.GetValue(null))
                {
                    object array = entry.GetType().GetProperty("Value").GetValue(entry);
                    _arrays.Add(array);
                    foreach (FieldInfo field in array.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    {
                        object value = field.GetValue(array);
                        _saved.Add((array, field, value));
                        field.SetValue(array, Empty(field, value));
                    }
                }
            }

            private static object Empty(FieldInfo field, object value)
            {
                Type type = field.FieldType;
                if (type == typeof(int))
                    return field.Name == "_lastValidIndex" ? -1 : 0;
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
                    return Activator.CreateInstance(type, ((IList)value)?.GetType().GetProperty("Capacity")?.GetValue(value) ?? 16);
                return type.GetConstructor(Type.EmptyTypes) != null ? Activator.CreateInstance(type) : Activator.CreateInstance(type, 1024);
            }

            public void Dispose()
            {
                var leftovers = new List<(Type Type, IServiceObject Item)>();
                foreach (object array in _arrays)
                {
                    array.GetType().GetMethod("Update").Invoke(array, null);
                    Type itemType = array.GetType().GetGenericArguments()[0];
                    var items = (IList)array.GetType().GetProperty("Items").GetValue(array);
                    foreach (object item in items)
                        if (item is IServiceObject { ServiceObjectId.IsSet: true } serviceObject)
                        {
                            serviceObject.ServiceObjectId.Unset();
                            leftovers.Add((itemType, serviceObject));
                        }
                }
                foreach (var (array, field, value) in _saved)
                    field.SetValue(array, value);
                foreach (var (type, item) in leftovers)
                    AddMethod.MakeGenericMethod(type).Invoke(null, new object[] { item });
            }
        }

        /// <summary>
        /// #605: the server's process-wide pulse clocks and serials that a fight moves (<c>Pinned</c>:
        /// AutonomousBotGroupCoordinator._nextRvrFormationTick, RvrPartyKey._nextSerial,
        /// AutonomousBotRegistry._populationForBrainTick and the like) and the force intents keyed by bot id. Each world starts its clock at <see cref="Start"/>, so what the last world left there (a pulse due at its
        /// own end, a serial further on, an intent for the same bot ids) made the next run of a seed start from another
        /// state. Every world starts them from the values the first world of the process found; the intents are set aside
        /// for the world's life.
        /// </summary>
        private sealed class PinnedStatics : IDisposable
        {
            /// <summary>The pulse clocks and serials a fight was seen to move (a diagnosis run on PR #946 listed every static a
            /// fight changed); each is "type.field". #605 (PR #982): the goal allocator's epoch too; its clock is set by
            /// <see cref="StartGoalAllocatorClock"/>.</summary>
            private static readonly string[] Pinned =
            [
                "DOL.AI.Brain.BotBrain._relicCarriersUntil",
                "DOL.GS.AutonomousBotGroupCoordinator._lastMaintenanceTick",
                "DOL.GS.AutonomousBotGroupCoordinator._nextBattlegroundBattlegroupTick",
                "DOL.GS.AutonomousBotGroupCoordinator._nextBattlegroupTick",
                "DOL.GS.AutonomousBotGroupCoordinator._nextBrokenSessionSweep",
                "DOL.GS.AutonomousBotGroupCoordinator._nextGroupPveFormationTick",
                "DOL.GS.AutonomousBotGroupCoordinator._nextMusterPartyTick",
                "DOL.GS.AutonomousBotGroupCoordinator._nextRvrFormationTick",
                "DOL.GS.AutonomousBotGroupCoordinator._nextSiegePartyTick",
                "DOL.GS.AutonomousBotRegistry._nextPopulationSampleTick",
                "DOL.GS.AutonomousBotRegistry._populationForBrainTick",
                "DOL.GS.AutonomousBotSchedule._nextLinkdeadRoll",
                "DOL.GS.AutonomousBotSchedule._nextLogoutScan",
                "DOL.GS.AutonomousChatBudget._playerRegionsAt",
                "DOL.GS.AutonomousEpicSpecialForces._nextCleanup",
                "DOL.GS.AutonomousLivingServer._nextEngageScan",
                "DOL.GS.AutonomousLivingServer._nextMemoryScan",
                "DOL.GS.AutonomousLivingServer._nextPulse",
                "DOL.GS.AutonomousLivingServer._nextRealmScan",
                "DOL.GS.AutonomousObjectiveAssignments._epoch",
                "DOL.GS.AutonomousRealmRaid._nextForcedRecruitment",
                "DOL.GS.AutonomousRealmRaid._nextPlayerInvitePulse",
                "DOL.GS.AutonomousRealmRaid._nextPulse",
                "DOL.GS.AutonomousRvrEventLayer._lastExpireTick",
                "DOL.GS.AutonomousRvrEventLayer._nextDefensePulse",
                "DOL.GS.AutonomousRvrEventLayer._nextStragglerSweep",
                "DOL.GS.AutonomousTales._nextPulse",
                "DOL.GS.AutonomousWorldBotController._campCapturedTick",
                "DOL.GS.AutonomousWorldBotController._nextCampCaptureTick",
                "DOL.GS.BotGroupRetreat+Order._nextId",
                "DOL.GS.BotLedGroups._nextPulse",
                "DOL.GS.BotMovementHabitsRuntime._budgetSecond",
                "DOL.GS.BotMovementHabitsRuntime._budgetUsed",
                "DOL.GS.EpicPlaytestSweep._nextPulse",
                "DOL.GS.LoreAtmosphere._nextPulse",
                "DOL.GS.NoLiferBuffBots._nextPulse",
                "DOL.GS.RealmWarbandSupport._next",
                "DOL.GS.RvrPartyKey._nextSerial",
            ];
            private static List<(FieldInfo Field, object Value)> _baseline;
            private static readonly FieldInfo IntentsField = typeof(AutonomousRvrEventLayer).GetField("ForceIntents", HiddenStatic);
            private readonly List<DictionaryEntry> _intents = new();

            public PinnedStatics()
            {
                _baseline ??= Fields().Select(field => (field, field.GetValue(null))).ToList();
                foreach (var (field, value) in _baseline)
                    field.SetValue(null, value);
                if (IntentsField?.GetValue(null) is IDictionary intents)
                {
                    foreach (DictionaryEntry entry in intents)
                        _intents.Add(entry);
                    intents.Clear();
                }
            }

            private static IEnumerable<FieldInfo> Fields()
            {
                Assembly assembly = typeof(GameServer).Assembly;
                foreach (string name in Pinned)
                {
                    int dot = name.LastIndexOf('.');
                    FieldInfo field = assembly.GetType(name[..dot])?.GetField(name[(dot + 1)..],
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (field != null && !field.IsLiteral && !field.IsInitOnly)
                        yield return field;
                }
            }

            /// <summary>The clocks and serials stay where the world left them (as before #605); the intents set aside come back.</summary>
            public void Dispose()
            {
                if (IntentsField?.GetValue(null) is IDictionary intents)
                    foreach (DictionaryEntry entry in _intents)
                        intents[entry.Key] = entry.Value;
            }
        }

        /// <summary>
        /// #973: what the server remembers per gamebot across fights, keyed by the bot's id or its person. A world gives its
        /// bots the same ids on every run of a seed (<c>_nextBotId</c>), so what an earlier world's bots learned or left (their
        /// skill rows in the people store, their skill and mistake caches, a group wait, a service decision, a death note)
        /// was read by the next run's bots as their own: their skill grew from run to run, and a seed's fight parted from
        /// its own repeat after enough earlier runs in the process (the bomb cases and other harness tests run seed 520
        /// first). Each world gets an empty people store and empty tables; what was there comes back when it ends.
        /// </summary>
        internal sealed class FreshBotMemory : IDisposable
        {
            /// <summary>Process-wide tables keyed by a gamebot's id or person ("type.field"); a missing one throws, so a
            /// rename can't quietly bring the leak back.</summary>
            internal static readonly string[] SetAside =
            [
                "DOL.GS.BotSkill.Bots",
                "DOL.GS.BotSkillHands.Bots",
                "DOL.GS.AutonomousObjectiveAssignments.GroupWaits",
                "DOL.GS.AutonomousBotEconomy.ServiceDecisions",
                "DOL.GS.AutonomousBotVoices.DiedAt",
                "DOL.GS.AutonomousBotVoices.Deaths",
                "DOL.GS.AutonomousLivingServer.AskedAtDeath",
            ];

            private readonly BotPeopleStore _previousStore;
            private readonly List<(IDictionary Table, List<DictionaryEntry> Entries)> _saved = new();

            public FreshBotMemory()
            {
                List<IDictionary> tables = Tables();
                // a store with no database: the fight's lessons stay in memory and go with the world
                _previousStore = BotPeopleStore.UseForTests(new BotPeopleStore(() => null));
                foreach (IDictionary table in tables)
                {
                    var entries = new List<DictionaryEntry>();
                    foreach (DictionaryEntry entry in table)
                        entries.Add(entry);
                    table.Clear();
                    _saved.Add((table, entries));
                }
            }

            /// <summary>The tables of <see cref="SetAside"/>, found by name.</summary>
            internal static List<IDictionary> Tables()
            {
                Assembly assembly = typeof(GameServer).Assembly;
                var tables = new List<IDictionary>();
                foreach (string name in SetAside)
                {
                    int dot = name.LastIndexOf('.');
                    FieldInfo field = assembly.GetType(name[..dot])?.GetField(name[(dot + 1)..], BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (field?.GetValue(null) is not IDictionary table)
                        throw new InvalidOperationException($"#973: the rehearsal sets aside {name}, which is not a static dictionary any more");
                    tables.Add(table);
                }
                return tables;
            }

            public void Dispose()
            {
                BotPeopleStore.UseForTests(_previousStore);
                foreach (var (table, entries) in _saved)
                {
                    table.Clear();
                    foreach (DictionaryEntry entry in entries)
                        table[entry.Key] = entry.Value;
                }
            }
        }

        /// <summary>
        /// The warnings and errors every server logger writes while the world lives (the services log an entity that
        /// threw, then remove it from the world), so a rehearsal can say what broke.
        /// </summary>
        private sealed class ErrorCapture : IDisposable
        {
            private static readonly FieldInfo QueueField = typeof(Logger).GetField("_queueProcessor", Hidden);
            private static readonly FieldInfo CollectionField = typeof(LogEntryQueueProcessor).GetField("_loggingQueue", Hidden);
            private static List<Logger> _loggers;
            private readonly System.Collections.Concurrent.BlockingCollection<LogEntry> _entries = new();
            private readonly LogEntryQueueProcessor _processor = new();
            private readonly List<(Logger Logger, object Previous)> _swapped = new();
            private readonly List<string> _lines = new();

            public ErrorCapture()
            {
                CollectionField.SetValue(_processor, _entries);
                foreach (Logger logger in Loggers())
                {
                    _swapped.Add((logger, QueueField.GetValue(logger)));
                    QueueField.SetValue(logger, _processor);
                }
            }

            public IReadOnlyList<string> Lines
            {
                get
                {
                    while (_entries.TryTake(out LogEntry entry))
                        if (entry.Level is ELogLevel.Error or ELogLevel.Fatal)
                            _lines.Add((entry.Message ?? string.Empty) + (entry.Exception != null ? $" ({entry.Exception.GetType().Name}: {entry.Exception.Message} at {entry.Exception.StackTrace?.Split('\n').FirstOrDefault()?.Trim()})" : string.Empty));
                    return _lines;
                }
            }

            private static List<Logger> Loggers()
            {
                if (_loggers != null)
                    return _loggers;
                var found = new HashSet<Logger>(ReferenceEqualityComparer.Instance);
                foreach (Type type in SafeTypes(typeof(GameServer).Assembly))
                {
                    if (type.ContainsGenericParameters)
                        continue;
                    foreach (FieldInfo field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        if (!typeof(Logger).IsAssignableFrom(field.FieldType))
                            continue;
                        try
                        {
                            if (field.GetValue(null) is Logger logger)
                                found.Add(logger);
                        }
                        catch (Exception)
                        {
                            // a type whose static constructor needs the running server: not one the fight reaches
                        }
                    }
                }
                return _loggers = found.ToList();
            }

            private static IEnumerable<Type> SafeTypes(Assembly assembly)
            {
                try { return assembly.GetTypes(); }
                catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); }
            }

            public void Dispose()
            {
                foreach (var (logger, previous) in _swapped)
                    QueueField.SetValue(logger, previous);
            }
        }
    }
}
