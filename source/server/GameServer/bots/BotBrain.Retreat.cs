using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Numerics;
using DOL.GS;

namespace DOL.AI.Brain
{
    /// <summary>
    /// The brain side of knowing when to leave (BotGroupRetreat has the rules; veteran review M6, 2026-11-11).
    /// A party member under its party's RUN order, a solo gamebot bailing out of a fight it is losing badly, and a hired
    /// healer whose player died in a lost fight all stop fighting, drop their targets, put their pets on follow, sprint,
    /// use an escape realm ability and run to the plan's point. Routes: one request when the run starts (a party member
    /// may ask once more if it stopped short); a straight walk otherwise. An RvR stance retreat (#533 step 2) asks again
    /// every 3 s instead, waypoint by waypoint along the planner's route. Performers keep their speed song up.
    /// A solo caster also takes one straight step back after a root or snare lands on its own monster (owner O3: solo
    /// only, at most once per 20 s, no route request).
    /// </summary>
    public partial class BotBrain
    {
        private sealed class PersonalRetreat
        {
            private static long _nextId = long.MaxValue / 2;
            public long Id { get; } = System.Threading.Interlocked.Increment(ref _nextId);
            public ushort Region;
            public Vector3 Point;
            public long Until;
            public long EarliestEnd;
            public string Kind;
            public GameLiving Corpse;
        }

        private PersonalRetreat _personalRetreat;
        private long _activeRetreatId;
        /// <summary>
        /// #1239, #1247: this bot's think holds a retreat now, so it ends before the realm actives: exactly the two conditions of the think's
        /// own line (<c>BotBody?.IsOnStableMasterRoute == false &amp;&amp; TryHoldRetreat()</c>): a retreat is active (<c>_activeRetreatId</c>, set by the
        /// last think that held one and cleared when it ended) and the bot is not on a stable-master route (a boarded bot's think goes past it to
        /// the actives). Plain reads from another thread, no lock, no game object kept: a decision that only waits a second.
        /// </summary>
        public bool RetreatHeld => System.Threading.Volatile.Read(ref _activeRetreatId) != 0 && BotBody is { IsOnStableMasterRoute: false };
        private string _activeRetreatKind;
        private int _retreatRoutesLeft;
        private long _nextRetreatMoveTick;
        /// <summary>When this run last asked for a path or a walk (the stopped-short re-path waits at least half a second).</summary>
        private long _lastRetreatMoveTick = long.MinValue / 2;
        /// <summary>The last leg order of this run: what, where to, when (read by the fight harness, UT_RvrRetreatWiring533).</summary>
        private (BotGroupRetreat.Move Move, Vector3 Target, long At) _lastRetreatStep;
        private long _nextRetreatSpeedTick;
        private List<(IControlledBrain Brain, eAggressionState State)> _retreatPets;
        private Vector3 _lastPeacePosition;
        private ushort _lastPeaceRegion;
        private bool _hasPeacePosition;
        private ImmutableArray<Vector3> _retreatRoute = [];
        private int _retreatWaypoint;
        private bool _retreatRepath;
        /// <summary>The route and re-path flag the next BeginRetreat takes (set just before it; its signature stays as the rehearsals call it).</summary>
        private ImmutableArray<Vector3> _nextRetreatRoute = [];
        private bool _nextRetreatRepath;
        private bool _soloBailUsedThisFight;
        private long _nextSoloBailLook;
        private long _nextSurviveLook;
        private GameLiving _survivedForCorpse;
        private long _lastStepBackTick = -BotGroupRetreat.StepBackMilliseconds;
        private long _stepBackUntil;

        /// <summary>Solo bail-out: the run lasts at most this long, at least <see cref="SoloBailMinimumMilliseconds"/>.</summary>
        public const long SoloBailMilliseconds = 15_000;
        public const long SoloBailMinimumMilliseconds = 4_000;
        public const int SoloBailDistance = 2_500;
        /// <summary>A companion healer surviving to raise runs at most this long.</summary>
        public const long SurviveMilliseconds = 20_000;

        /// <summary>True while a retreat owns this bot's turn (called early in Think, after /passive).</summary>
        private bool TryHoldRetreat()
        {
            GameBot bot = BotBody;
            // #667 step 3e: the player's retreat order runs whatever bot_veteran_retreat says (the player called it).
            BotGroupRetreat.Order ordered = bot?.IsAlive == true ? PlayerGroupOrders.RetreatFor(bot) : null;
            if (bot == null || !BotGroupRetreat.Enabled && ordered == null || !bot.IsAlive)
            {
                if (bot?.IsAlive == true)
                    RvrStanceRetreatOrder(null, GameLoop.GameLoopTime);   // 1.2 WP4: stances run without the retreat too
                EndRetreat();
                return false;
            }
            long now = GameLoop.GameLoopTime;
            if (!bot.InCombat && !bot.IsAttacking)
            {
                _lastPeacePosition = new(bot.X, bot.Y, bot.Z);
                _lastPeaceRegion = bot.CurrentRegionID;
                _hasPeacePosition = true;
                _soloBailUsedThisFight = false;
            }
            // The party RUN reads the group's fight board (AutonomousBotGroupCoordinator.CheckGroupRun only peeks at it,
            // under the coordinator lock). Add control, roots and pets don't rebuild it every think here (1.2 keeps its own
            // versions of those), so a fighting gamebot party member keeps it fresh here (one rebuild and one area search
            // per group per second at most, outside any lock).
            if (bot.Group != null && (bot.InCombat || bot.IsAttacking) && bot.IsAutonomousWorldBot &&
                !bot.IsPlayerLedGroup && !bot.IsTemporaryGroupHelper)
                FightBoard();

            long id;
            Vector3 point;
            string kind;
            ImmutableArray<Vector3> route = [];
            bool repath = false;
            BotGroupRetreat.Order order = bot.IsAutonomousWorldBot && !bot.IsPlayerLedGroup && !bot.IsTemporaryGroupHelper
                ? BotGroupRetreat.Active(bot.Group, now)
                : null;
            order = RvrStanceRetreatOrder(order, now);   // 1.2 WP4: the open-field stance (BotBrain.RvrTactics.cs)
            if (ordered != null && ordered.Region == bot.CurrentRegionID)
            {
                // #667 step 3e: on the way it fights back only when it can't get away (rooted, or below half health and hit).
                GameLiving attacker = RecentDirectAttacker();
                if (PlayerGroupOrders.RetreatFightsBack(attacker != null && attacker.IsAlive && bot.IsWithinRadius(attacker, 600),
                        bot.MaxSpeed <= 0, bot.HealthPercent))
                {
                    EndRetreat();
                    return false;
                }
                id = ordered.Id;
                point = ordered.Point;
                kind = "party";
            }
            else if (order != null && order.Region == bot.CurrentRegionID)
            {
                id = order.Id;
                point = order.Point;
                kind = "party";
                route = order.Route;
                repath = order.Repath;
            }
            else if (CurrentPersonalRetreat(bot, now) is { } personal)
            {
                id = personal.Id;
                point = personal.Point;
                kind = personal.Kind;
            }
            else
            {
                EndRetreat();
                return false;
            }

            if (id != _activeRetreatId)
            {
                _nextRetreatRoute = route;
                _nextRetreatRepath = repath;
                BeginRetreat(bot, id, point, kind);
            }
            KeepRetreating(bot, point, now);
            return true;
        }

        /// <summary>
        /// #533 step 2: where this bot last stood out of combat in <paramref name="region"/> (the way its group came), for
        /// the RvR retreat point. False when it has not stood still out of combat in that region since it logged in.
        /// </summary>
        public bool TryLastPeacePosition(ushort region, out Vector3 point)
        {
            point = _lastPeacePosition;
            return _hasPeacePosition && _lastPeaceRegion == region;
        }

        private PersonalRetreat CurrentPersonalRetreat(GameBot bot, long now)
        {
            PersonalRetreat plan = _personalRetreat;
            if (plan != null)
            {
                // #868: a petless Necromancer's run has its own end rule (a pet back ends it at once; after breaking contact,
                // the power for a summon or nobody hunting it), not the plain "over at EarliestEnd" of the default arm.
                bool over = now >= plan.Until || plan.Region != bot.CurrentRegionID ||
                    (plan.Kind == "necro"
                        ? PetlessNecromancerRunOver(bot, plan, now)
                        : now >= plan.EarliestEnd && plan.Kind switch
                        {
                            "solo" => !bot.InCombat,
                            "survive" => plan.Corpse is not { IsAlive: false, ObjectState: GameObject.eObjectState.Active } ||
                                         (FightBoard()?.MonstersOnGroup ?? 0) == 0,
                            _ => true,
                        });
                if (!over)
                    return plan;
                _personalRetreat = null;
            }
            plan = ConsiderPetlessNecromancer(bot, now) ?? ConsiderSoloBail(bot, now) ?? ConsiderSurvivingToRez(bot, now);
            _personalRetreat = plan;
            return plan;
        }

        private long _nextPetlessNecroLook;
        /// <summary>The pet loss this bot has already run from (the break-contact run happens once per loss).</summary>
        private long _petlessNecroRanFromLoss = long.MinValue;

        private static bool HasLivePet(GameBot bot) =>
            bot.ControlledBrain?.Body is { IsAlive: true, ObjectState: GameObject.eObjectState.Active };

        /// <summary>#868: the live attackers within the threat radius, their centre and the nearest one's distance.</summary>
        private static (int Count, Vector3 Centre, int Nearest) PetlessNecromancerAttackers(GameBot bot)
        {
            int count = 0, nearest = int.MaxValue;
            Vector3 sum = Vector3.Zero;
            ICollection<GameLiving> attackers = bot.attackComponent?.AttackerTracker.Attackers;
            if (attackers != null)
                foreach (GameLiving attacker in attackers)
                {
                    if (attacker is not { IsAlive: true } || attacker.CurrentRegionID != bot.CurrentRegionID)
                        continue;
                    int distance = (int)bot.GetDistanceTo(attacker);
                    if (distance > NecromancerPetlessFlee.ThreatRadius)
                        continue;
                    count++;
                    sum += new Vector3(attacker.X, attacker.Y, attacker.Z);
                    nearest = Math.Min(nearest, distance);
                }
            return (count, count > 0 ? sum / count : Vector3.Zero, nearest);
        }

        private static bool PetlessNecromancerHunted(GameBot bot, long now, out (int Count, Vector3 Centre, int Nearest) attackers)
        {
            attackers = PetlessNecromancerAttackers(bot);
            bool sameRegion = bot.NecromancerPetLostRegion == bot.CurrentRegionID;
            Vector3 spot = bot.NecromancerPetLostSpot;
            int toLoss = sameRegion
                ? (int)Vector2.Distance(new Vector2(bot.X, bot.Y), new Vector2(spot.X, spot.Y))
                : int.MaxValue;
            return NecromancerPetlessFlee.Hunted(attackers.Nearest, sameRegion ? now - bot.NecromancerPetLostAt : -1, toLoss);
        }

        private static bool PetlessNecromancerRunOver(GameBot bot, PersonalRetreat plan, long now) =>
            NecromancerPetlessFlee.Over(now, plan.EarliestEnd, plan.Until, HasLivePet(bot),
                DOL.GS.AutonomousPetSupport.NecromancerCanResummon(bot, out _), PetlessNecromancerHunted(bot, now, out _));

        /// <summary>
        /// #868 (owner, 2026-11-30): a Necromancer bot whose pet died runs from the enemy to shelter until it has the power
        /// for a new summon (at least <see cref="NecromancerPetlessFlee.BreakContactMilliseconds"/> after the loss), then the
        /// ordinary pet upkeep resummons. Gamebots, companions and /spawn helpers alike.
        /// </summary>
        private PersonalRetreat ConsiderPetlessNecromancer(GameBot bot, long now)
        {
            if (bot.CharacterClass?.ID != (int)eCharacterClass.Necromancer || now < _nextPetlessNecroLook ||
                bot.IsIncapacitated || HasLivePet(bot) || bot.IsCasting && bot.castingComponent?.SpellHandler?.Spell?.SpellType == eSpellType.SummonNecroPet)
                return null;
            _nextPetlessNecroLook = now + 500;
            bool hunted = PetlessNecromancerHunted(bot, now, out var attackers);
            bool canSummon = DOL.GS.AutonomousPetSupport.NecromancerCanResummon(bot, out int summonCost);
            long sinceLoss = bot.NecromancerPetLostRegion == bot.CurrentRegionID ? now - bot.NecromancerPetLostAt : -1;
            if (!NecromancerPetlessFlee.Starts(true, hunted, canSummon, sinceLoss,
                    _petlessNecroRanFromLoss == bot.NecromancerPetLostAt))
                return null;
            _petlessNecroRanFromLoss = bot.NecromancerPetLostAt;

            Vector3 here = new(bot.X, bot.Y, bot.Z);
            Vector3 enemy = attackers.Count > 0 ? attackers.Centre : bot.NecromancerPetLostSpot;
            var mates = new List<Vector3>();
            if (bot.Group != null)
                foreach (GameLiving member in bot.Group.GetMembersInTheGroup())
                    if (member != bot && member is { IsAlive: true } && member.CurrentRegionID == bot.CurrentRegionID)
                        mates.Add(new Vector3(member.X, member.Y, member.Z));
            IPathfindingMgr nav = PathfindingProvider.Instance;
            Func<Vector3, Vector3, bool> enemySees = nav != null && nav.IsAvailable && bot.CurrentZone != null
                ? (from, to) => nav.HasLineOfSight(bot.CurrentZone, from, to, nav.DefaultFilters)
                : null;
            (Vector3 point, NecromancerPetlessFlee.Shelter shelter) = NecromancerPetlessFlee.ShelterPoint(here, enemy, mates,
                BotGroupRetreat.NearestBind(bot.CurrentRegionID, bot.X, bot.Y, bot.Realm),
                AutonomousWorldBotController.TryCampSafeSpot(_autonomousWorldController?.CurrentCampId, bot.CurrentRegionID,
                    out Vector3 campSafe) ? campSafe : null,
                enemySees);
            log.Info($"BOT_NECRO_PETLESS_FLEE bot=\"{bot.Name}\" level={bot.Level} health={bot.Health} mana={bot.Mana} " +
                     $"summonCost={summonCost} canSummon={canSummon} attackers={attackers.Count} sinceLoss={sinceLoss} " +
                     $"shelter={shelter} to={bot.CurrentRegionID}:{(int)point.X},{(int)point.Y}");
            return new PersonalRetreat
            {
                Region = bot.CurrentRegionID, Point = point, Kind = "necro",
                Until = now + NecromancerPetlessFlee.PlanMilliseconds,
                EarliestEnd = Math.Max(now + 500, bot.NecromancerPetLostAt + NecromancerPetlessFlee.BreakContactMilliseconds),
            };
        }

        /// <summary>A solo gamebot losing badly with no heal or crowd control ready leaves, once per fight.</summary>
        private PersonalRetreat ConsiderSoloBail(GameBot bot, long now)
        {
            if (!bot.IsAutonomousWorldBot || bot.IsTemporaryGroupHelper || bot.Group != null || !bot.InCombat ||
                _soloBailUsedThisFight || now < _nextSoloBailLook || bot.IsIncapacitated)
                return null;
            // #522: a stealther whose opener lost its edge (BotStealthEdge: the target still above half health, or a second
            // enemy joined) runs whatever its own health, and re-hides once out of combat (BotStealthTravel).
            string edgeReason = null;
            bool edgeGone = DOL.GS.ServerProperties.Properties.RVR_BOT_STEALTH_OPENERS && RvrTacticsActive() && BotStealthEdge.Gone(bot, now, out edgeReason);
            if (!edgeGone && bot.HealthPercent >= 50)
                return null;
            _nextSoloBailLook = now + 500;
            GameLiving target = bot.TargetObject as GameLiving;
            int attackers = bot.attackComponent?.AttackerTracker.Count ?? 0;
            // #533 step 3: the one disengage decision (solo bail profile; the old rule and its values unchanged)
            if (!RvrDisengage.Decide(new RvrDisengageFacts
                {
                    HealthPercent = bot.HealthPercent, TargetHealthPercent = target?.IsAlive == true ? target.HealthPercent : 0,
                    Attackers = attackers, EdgeGone = edgeGone,
                    // #600 step 4 (owner 2026-12-02): a lone defender at its own keep fights on.
                    Profile = RvrTacticsScope.ProfileOf(bot),
                    HealReady = !edgeGone && SpellReady(bot, bot.HealSpells, bot.InstantHealSpells, IsSelfHeal),
                    ControlReady = !edgeGone && SpellReady(bot, bot.CrowdControlSpells, bot.InstantCrowdControlSpells, _ => true),
                }).Run)
                return null;
            if (edgeGone)
                BotStealthEdge.Clear(bot);
            _soloBailUsedThisFight = true;
            Vector3 here = new(bot.X, bot.Y, bot.Z);
            Vector3 enemy = target != null ? new(target.X, target.Y, target.Z) : here;
            // M6 / M11: to the realm's bindstone close by, else the camp's safe spot worked out ahead, else back the way
            // it came (from the monster through the spot where the fight found it); one route request either way
            Vector3 point = BotGroupRetreat.SafePoint(here,
                BotGroupRetreat.NearestBind(bot.CurrentRegionID, bot.X, bot.Y, bot.Realm),
                AutonomousWorldBotController.TryCampSafeSpot(_autonomousWorldController?.CurrentCampId, bot.CurrentRegionID,
                    out Vector3 campSafe) ? campSafe : null,
                enemy, BotGroupRetreat.RetreatPoint(here, _lastPeacePosition, enemy, SoloBailDistance));
            RvrDecide.Event(bot, "brain", "flee", $"{bot.CurrentRegionID}:{(int)point.X},{(int)point.Y}",
                edgeGone ? "flee.stealthEdge" : "flee.soloBail", $"health={bot.HealthPercent} attackers={attackers}");
            log.Info($"BOT_SOLO_BAIL bot=\"{bot.Name}\" level={bot.Level} class=\"{bot.ClassName}\" health={bot.HealthPercent} " +
                     $"target=\"{target?.Name}\" targetHealth={target?.HealthPercent} attackers={attackers} " +
                     $"to={bot.CurrentRegionID}:{(int)point.X},{(int)point.Y} reason={edgeReason ?? "losing"}");
            return new PersonalRetreat
            {
                Region = bot.CurrentRegionID, Point = point, Kind = "solo",
                Until = now + SoloBailMilliseconds, EarliestEnd = now + SoloBailMinimumMilliseconds,
            };
        }

        /// <summary>A hired healer whose player died in a lost fight runs, then comes back to raise.</summary>
        private PersonalRetreat ConsiderSurvivingToRez(GameBot bot, long now)
        {
            if (!bot.IsPlayerLedGroup || bot.ResurrectionSpell == null || now < _nextSurviveLook ||
                AssistedPlayer is not GamePlayer player)
                return null;
            _nextSurviveLook = now + 1_000;
            if (player.IsAlive)
            {
                _survivedForCorpse = null;
                return null;
            }
            if (_survivedForCorpse == player || player.CurrentRegionID != bot.CurrentRegionID)
                return null;
            GroupFightBoard board = FightBoard();
            int fighters = 0;
            foreach (GameLiving member in board?.Members ?? [])
                if (member != bot && member.IsAlive && !(member is GameBot { ResurrectionSpell: not null } other &&
                        BotPartyRoles.IsHealingClass((eCharacterClass)other.CharacterClass.ID)))
                    fighters++;
            if (!BotGroupRetreat.CompanionHealerSurvives(true, true, board?.MonstersOnGroup ?? 0, fighters))
                return null;
            _survivedForCorpse = player;
            Vector3 here = new(bot.X, bot.Y, bot.Z);
            Vector3 monsters = here;
            Vector3 sum = Vector3.Zero;
            int counted = 0;
            foreach (GameNPC npc in board.NpcsOnGroup)
            {
                sum += new Vector3(npc.X, npc.Y, npc.Z);
                counted++;
            }
            if (counted > 0)
                monsters = sum / counted;
            Vector3 point = BotGroupRetreat.RetreatPoint(here, null, monsters, SoloBailDistance);
            log.Info($"COMPANION_SURVIVE_TO_REZ bot=\"{bot.Name}\" player=\"{player.Name}\" monsters={board.MonstersOnGroup} " +
                     $"fighters={fighters} region={bot.CurrentRegionID}");
            return new PersonalRetreat
            {
                Region = bot.CurrentRegionID, Point = point, Kind = "survive", Corpse = player,
                Until = now + SurviveMilliseconds, EarliestEnd = now + SoloBailMinimumMilliseconds,
            };
        }

        private static bool IsSelfHeal(Spell spell) =>
            spell.SpellType is eSpellType.Heal or eSpellType.CombatHeal or eSpellType.HealOverTime or eSpellType.SpreadHeal;

        private static bool SpellReady(GameBot bot, List<Spell> spells, List<Spell> instant, Func<Spell, bool> wanted)
        {
            foreach (List<Spell> list in new[] { spells, instant })
            {
                if (list == null)
                    continue;
                try
                {
                    foreach (Spell spell in list)
                        if (spell != null && spell.Level <= bot.Level && wanted(spell) && bot.GetSkillDisabledDuration(spell) <= 0 &&
                            bot.Mana >= bot.PowerCost(spell))
                            return true;
                }
                catch (InvalidOperationException) { }   // a respec cleared the list mid-scan
            }
            return false;
        }

        private void BeginRetreat(GameBot bot, long id, Vector3 point, string kind)
        {
            EndRetreat();
            _activeRetreatId = id;
            _activeRetreatKind = kind;
            _retreatRoute = _nextRetreatRoute.IsDefault ? [] : _nextRetreatRoute;
            _retreatRepath = _nextRetreatRepath;
            _nextRetreatRoute = [];
            _nextRetreatRepath = false;
            _retreatWaypoint = RvrRetreatPoint.NextWaypoint(_retreatRoute, 0, new Vector3(bot.X, bot.Y, bot.Z));
            if (bot.IsRecoveryResting)
                bot.WakeRecoveryRest();
            DropTheFight(bot);
            _retreatPets = new();
            var visited = new HashSet<IControlledBrain>();
            foreach (GameNPC pet in BotGroupPetBuffTargets.AttachedTree(Body.ControlledBrain, Body, visited))
                if (pet.Brain is IControlledBrain petBrain)
                {
                    _retreatPets.Add((petBrain, petBrain.AggressionState));
                    if (petBrain is StandardMobBrain { HasAggro: true } petAggro)
                        petAggro.ClearAggroList();
                    petBrain.SetAggressionState(eAggressionState.Passive);   // disengage and follow the owner
                }
            // #531 step 2c-2: an open-field gamebot that bought Vanish (the Infiltrator) hides as it runs from a fight it is
            // losing to an enemy realm (RvrRealmActives.TryVanishOnRetreat)
            // #533 step 3: a Minstrel that bought Speed of Sound uses it as the run begins, so its mates run at its speed
            if (kind != "survive")
            {
                RvrRealmActives.TryVanishOnRetreat(bot);
                RvrRealmActives.TrySpeedOfSoundOnRetreat(bot);
            }
            // one route request when the run starts; a party member may ask once more if it stops short (an RvR stance
            // retreat asks again every 3 s: BotGroupRetreat.NextMove)
            _retreatRoutesLeft = kind == "party" ? 1 : 0;
            _nextRetreatMoveTick = GameLoop.GameLoopTime + BotGroupRetreat.RepathMilliseconds;
            _lastRetreatMoveTick = GameLoop.GameLoopTime;
            bot.StopFollowing();
            _lastRetreatStep = (BotGroupRetreat.Move.Path, RetreatTarget(point), GameLoop.GameLoopTime);
            bot.PathTo(_lastRetreatStep.Target, bot.MaxSpeed);
        }

        /// <summary>The point a running member heads for now: the route's current waypoint, else the plan's point.</summary>
        private Vector3 RetreatTarget(Vector3 point) =>
            _retreatRoute.IsDefaultOrEmpty ? point : _retreatRoute[Math.Clamp(_retreatWaypoint, 0, _retreatRoute.Length - 1)];

        private void DropTheFight(GameBot bot)
        {
            if (bot.IsAttacking)
                bot.StopAttack();
            if (bot.IsCasting && bot.castingComponent?.SpellHandler?.Spell is { } casting &&
                casting.SpellType != eSpellType.SpeedEnhancement)
                bot.StopCurrentSpellcast();
            if (HasAggro)
                ClearAggroList();
            if (bot.TargetObject is GameLiving)
                bot.TargetObject = null;
        }

        private void KeepRetreating(GameBot bot, Vector3 point, long now)
        {
            DropTheFight(bot);
            if (!bot.IsSprinting && bot.EndurancePercent > 10 && bot.Sprint(true))
                bot.StartEnduranceRegeneration();
            TryRetreatSpeed(bot, now);
            if (!_retreatRoute.IsDefaultOrEmpty)
                _retreatWaypoint = RvrRetreatPoint.NextWaypoint(_retreatRoute, _retreatWaypoint, new Vector3(bot.X, bot.Y, bot.Z));
            bool arrived = bot.IsWithinRadius(new Point3D((int)point.X, (int)point.Y, (int)point.Z), 250);
            BotGroupRetreat.Move move = BotGroupRetreat.NextMove(arrived, bot.IsMoving, now, _nextRetreatMoveTick, _retreatRepath,
                _retreatRoutesLeft, _lastRetreatMoveTick);
            if (move == BotGroupRetreat.Move.Stay)
                return;
            _nextRetreatMoveTick = now + BotGroupRetreat.RepathMilliseconds;
            _lastRetreatMoveTick = now;
            if (!_retreatRepath)
                _retreatRoutesLeft--;
            _lastRetreatStep = (move, move == BotGroupRetreat.Move.Path ? RetreatTarget(point) : point, now);
            if (move == BotGroupRetreat.Move.Path)
                bot.PathTo(_lastRetreatStep.Target, bot.MaxSpeed);
            else
                bot.WalkTo(point, bot.MaxSpeed);   // no route request: straight on
        }

        /// <summary>A performer keeps its speed song up while running.</summary>
        private void TryRetreatSpeed(GameBot bot, long now)
        {
            if (now < _nextRetreatSpeedTick || bot.IsCasting || bot.castingComponent?.HasPendingSkillRequests == true)
                return;
            _nextRetreatSpeedTick = now + 2_000;
            Spell speed = null;
            foreach (List<Spell> list in new[] { bot.MiscSpells, bot.InstantMiscSpells })
                if (list != null)
                    foreach (Spell spell in list)
                        if (spell is { IsPulsing: true, IsHarmful: false, SpellType: eSpellType.SpeedEnhancement } &&
                            spell.Level <= bot.Level && bot.GetSkillDisabledDuration(spell) <= 0 &&
                            bot.Mana >= bot.PowerCost(spell) && (speed == null || spell.Level > speed.Level))
                            speed = spell;
            if (speed == null)
                return;
            foreach (ECSPulseEffect pulse in Body.effectListComponent.GetPulseEffects())
                if (!pulse.IsEnding && !pulse.IsEnded && pulse.SpellHandler?.Spell?.SpellType == eSpellType.SpeedEnhancement)
                    return;
            if (speed.NeedInstrument && !TryEquipRealInstrument(bot, speed.InstrumentRequirement))
                return;
            GameObject previous = bot.TargetObject;
            bot.TargetObject = bot;
            bot.CastSpell(speed, m_mobSpellLine, false);
            bot.TargetObject = previous;
        }

        private void EndRetreat()
        {
            if (_activeRetreatId == 0)
                return;
            _activeRetreatId = 0;
            _retreatRoute = [];
            _retreatRepath = false;
            _retreatWaypoint = 0;
            GameBot bot = BotBody;
            if (_retreatPets != null)
                foreach ((IControlledBrain brain, eAggressionState state) in _retreatPets)
                    if (brain?.Body?.IsAlive == true && brain.AggressionState == eAggressionState.Passive &&
                        state != eAggressionState.Passive)
                        brain.SetAggressionState(state);
            _retreatPets = null;
            if (bot?.IsSprinting == true)
                bot.Sprint(false);
            if (bot != null && log.IsInfoEnabled)
                log.Info($"BOT_RETREAT_ENDED bot=\"{bot.Name}\" kind={_activeRetreatKind} alive={bot.IsAlive} health={bot.HealthPercent}");
        }

        /// <summary>
        /// O3 / M6 caster step-back: a solo caster whose own monster is rooted or snared close by takes one straight step
        /// back to nuke range (at most once per 20 s, no route request). True while the step owns the turn.
        /// </summary>
        private bool TryCasterStepBack()
        {
            GameBot bot = BotBody;
            long now = GameLoop.GameLoopTime;
            if (now < _stepBackUntil)
            {
                if (bot.IsMoving)
                    return true;
                _stepBackUntil = 0;
            }
            if (!BotGroupRetreat.Enabled || bot == null || !bot.IsAutonomousWorldBot || bot.IsTemporaryGroupHelper ||
                bot.Group != null || bot.IsCasting || bot.IsIncapacitated ||
                Body.TargetObject is not GameNPC target || target is GameBot || !target.IsAlive ||
                // #416 follow-up: never out of a keep or tower lord's damage radius (GuardLord takes nothing from beyond 400 / 300).
                target is DOL.GS.Keeps.GuardLord)
                return false;
            bool rootedOrSnared = IsBreakablyControlled(target) && !target.IsMezzed ||
                target.effectListComponent?.ContainsEffectForEffectType(eEffect.MovementSpeedDebuff) == true;
            if (!BotGroupRetreat.CasterStepsBack(true, PrefersCurrentSpellRange(), rootedOrSnared,
                    (int)bot.GetDistanceTo(target), now - _lastStepBackTick))
                return false;
            _lastStepBackTick = now;
            int standOff = BotGroupRetreat.StepBackStandOff(SpellApproachRange());
            Vector2 away = new(bot.X - target.X, bot.Y - target.Y);
            if (away.LengthSquared() < 1)
                away = new(1, 0);
            Vector2 spot = new Vector2(target.X, target.Y) + Vector2.Normalize(away) * standOff;
            Vector3 from = new(bot.X, bot.Y, bot.Z), to = new(spot.X, spot.Y, bot.Z);
            if (!PathfindingProvider.Instance.HasLineOfSight(Body.CurrentZone, from, to, PathfindingProvider.Instance.DefaultFilters))
                return false;   // a wall behind: stay and fight (no route request)
            float walk = Vector2.Distance(new(from.X, from.Y), spot);
            if (bot.IsAttacking)
                bot.StopAttack();
            bot.WalkTo(to, bot.MaxSpeed);
            _stepBackUntil = now + (long)(walk * 1000 / Math.Max(1, (int)bot.MaxSpeed)) + 250;
            return true;
        }
    }
}
