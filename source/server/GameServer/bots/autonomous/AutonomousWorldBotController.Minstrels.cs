using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DOL.GS.ServerProperties;

namespace DOL.GS
{
    /// <summary>
    /// Realm minstrels (#1098): the town list and the spot a performer stands on (RealmMinstrelsRuntime places them), and
    /// the gamebots' listening turn. A passing autonomous gamebot near a performance asks RealmMinstrels.Decide once per
    /// performance; one that stops walks to the edge of the crowd, faces the performer, listens 20-90 s and leaves with
    /// /clap or /cheer. An urgent task that comes up while it listens takes it away at once, without applause.
    /// Companions and the bots of a player's group never reach this turn on their own (they follow their player), and
    /// the gate refuses them too.
    /// </summary>
    public sealed partial class AutonomousWorldBotController
    {
        /// <summary>A town a performer may stand in, with the NPC it was found by and its area (null in a capital).</summary>
        public sealed record MinstrelTown(RealmMinstrels.TownCandidate Candidate, GameNPC Anchor, AbstractArea Area);

        /// <summary>
        /// Every realm town the town breaks would accept (IdleTownCatalog's test: a named town area, or a capital, holding a
        /// friendly merchant, trainer or stable master, outside the frontier), without the camp-level filter: a performer
        /// needs only the town. Centre and radius come from the area's circle; a capital is centred on its service NPCs.
        /// </summary>
        public static List<MinstrelTown> MinstrelTowns()
        {
            var towns = new List<MinstrelTown>();
            var seen = new HashSet<(ushort, ushort)>();
            foreach (Region region in WorldMgr.GetAllRegions().Where(region => region != null &&
                         !region.IsDungeon && AutonomousCapnBryGoalCatalog.IsClassicOrShroudedIslesExpansion(region.Expansion)))
            {
                GameNPC[] anchors = region.Objects.OfType<GameNPC>().Where(npc =>
                    npc.ObjectState == GameObject.eObjectState.Active && npc.CurrentZone != null &&
                    npc is GameMerchant or GameTrainer or GameStableMaster).ToArray();
                foreach (GameNPC anchor in anchors)
                {
                    Zone zone = anchor.CurrentZone;
                    eRealm realm = ProtectedRealm(region.ID, zone.ID);
                    if (realm == eRealm.None || anchor.Realm != eRealm.None && anchor.Realm != realm || IsFrontierZone(region.ID, zone.ID))
                        continue;
                    AbstractArea area = anchor.CurrentAreas?.OfType<AbstractArea>().FirstOrDefault(IsIdleTownArea);
                    if (!region.IsCapitalCity && area == null)
                        continue;
                    if (!seen.Add((region.ID, region.IsCapitalCity ? ushort.MaxValue : area.ID)))
                        continue;
                    if (region.IsCapitalCity)
                    {
                        GameNPC[] own = anchors.Where(npc => npc.Realm == realm || npc.Realm == eRealm.None).ToArray();
                        int cx = (int)own.Average(npc => (double)npc.X), cy = (int)own.Average(npc => (double)npc.Y);
                        GameNPC heart = own.OrderBy(npc => DistanceSquared(npc.X, npc.Y, cx, cy)).First();
                        towns.Add(new(new(region.Description, realm, region.ID, heart.X, heart.Y, RealmMinstrels.DefaultTownRadius, true), heart, null));
                    }
                    else
                    {
                        (int x, int y, int radius) = area is Area.Circle circle ? (circle.X, circle.Y, circle.Radius)
                            : (anchor.X, anchor.Y, RealmMinstrels.DefaultTownRadius);
                        towns.Add(new(new(area.Description, realm, region.ID, x, y, radius, false), anchor, area));
                    }
                }
            }
            return towns;
        }

        /// <summary>
        /// Where a town's performer stands: near the town's bindstone (or its service NPC) on the navmesh, clear of service
        /// NPCs and the stone, inside the town and outside every live monster's aggro range, facing the stone.
        /// </summary>
        public static bool TryChooseMinstrelSpot(MinstrelTown town, out Point3D spot, out ushort heading)
        {
            spot = null;
            heading = 0;
            GameNPC anchor = town.Anchor;
            if (anchor?.ObjectState != GameObject.eObjectState.Active || anchor.CurrentZone == null)
                return false;
            Zone zone = anchor.CurrentZone;
            Point3D bind = BotReleaseBindPoints.Nearest(town.Candidate.Region, anchor.X, anchor.Y, town.Candidate.Realm);
            Vector3 focus = bind != null && DistanceSquared(bind.X, bind.Y, anchor.X, anchor.Y) <= 1_500L * 1_500L &&
                            anchor.CurrentRegion.GetZone(bind.X, bind.Y) == zone
                ? new(bind.X, bind.Y, bind.Z) : new(anchor.X, anchor.Y, anchor.Z);
            List<GameNPC> nearby = anchor.GetNPCsInRadius(3_500);
            List<Vector3> services = AutonomousServiceNpcClearance.ServicePositions(nearby);
            IPathfindingMgr nav = PathfindingProvider.Instance;
            bool meshed = nav != null && nav.IsAvailable && nav.HasNavmesh(zone);
            for (int attempt = 0; meshed && attempt < 16; attempt++)
            {
                Vector3? candidate = nav.GetRandomPoint(zone, focus, 420, nav.DefaultFilters);
                if (!candidate.HasValue || anchor.CurrentRegion.GetZone((int)candidate.Value.X, (int)candidate.Value.Y) != zone)
                    continue;
                Vector3 point = candidate.Value;
                float fromFocus = Vector2.Distance(new(point.X, point.Y), new(focus.X, focus.Y));
                if (fromFocus < 160 || MathF.Abs(point.Z - focus.Z) > 64 ||
                    BotReleaseBindPoints.IsNearBindstone(town.Candidate.Region, point.X, point.Y, point.Z, BindstoneMinstrelClearance) ||
                    !AutonomousServiceNpcClearance.IsClearOf(point, services, AutonomousServiceNpcClearance.TownBreakClearRadius) ||
                    town.Area != null && !town.Area.IsContaining(new Point3D((int)point.X, (int)point.Y, (int)point.Z), false) ||
                    InLiveAggroRange(nearby, point))
                    continue;
                spot = new Point3D((int)point.X, (int)point.Y, (int)point.Z);
                heading = HeadingTo(point, focus);
                return true;
            }
            // No mesh, or nothing clear: beside the focus, as a town NPC would stand.
            Vector3 beside = new(focus.X + 200, focus.Y, focus.Z);
            Vector3 floor = meshed ? nav.GetClosestPoint(zone, beside, 64, 64, 128, nav.DefaultFilters) ?? focus : beside;
            spot = new Point3D((int)floor.X, (int)floor.Y, (int)floor.Z);
            heading = HeadingTo(floor, focus);
            return true;
        }

        public const float BindstoneMinstrelClearance = 160f;

        private static ushort HeadingTo(Vector3 from, Vector3 to) =>
            new Point3D((int)from.X, (int)from.Y, (int)from.Z).GetHeading((int)to.X, (int)to.Y);

        // ---- The listening turn -------------------------------------------------------------------------------------

        private RealmPerformer _listeningPerformer;
        private MinstrelPerformance _listeningTo;
        private long _listenUntil, _listenStarted, _nextMinstrelLook, _minstrelDecided;
        private Vector3? _listenSpot;

        /// <summary>The facts of the gate for a live bot (RealmMinstrels.ListenerFacts).</summary>
        private RealmMinstrels.ListenerFacts MinstrelFacts(GameBot bot) => new(
            IsGamebot: bot.IsAutonomousWorldBot,
            IsCompanion: bot.IsHiredCompanion || bot.IsTemporaryGroupHelper || bot.IsEpicSpecialForce || bot.IsNoLiferBuffBot,
            InPlayerGroup: bot.Group?.GetMembersInTheGroup().Any(member => member is GamePlayer) == true,
            Fighting: bot.InCombat || bot.IsAttacking,
            Dead: !bot.IsAlive,
            Urgent: RealmMinstrels.UrgentTask(
                inGroup: bot.Group != null,
                groupForming: _groupDirective?.IsDynamic == true,
                rvrOrBattleground: AutonomousObjectiveAssignments.Is(bot, eAutonomousObjectiveKind.RvR) ||
                                   AutonomousObjectiveAssignments.Is(bot, eAutonomousObjectiveKind.Battleground),
                raidTravel: AutonomousRealmRaid.GetTravelView(bot) != null,
                riding: bot.IsOnStableMasterRoute || bot.IsOnHorse,
                relic: GameRelic.IsPlayerCarryingRelic(bot),
                promise: ChatPromises.ActiveFor(bot) is { Mode: ChatPromiseMode.Walk },
                craft: AutonomousObjectiveAssignments.HasBetweenTaskFlag(bot.PersistentRecord, BotCrafterSeams.TripFlag) ||
                       AutonomousBotCraftOrders.HasOpenWork(bot)),
            Idle: _townIdleUntilUtc.HasValue || AutonomousObjectiveAssignments.IsBetweenPveTasks(bot),
            Personality: AutonomousBotPersonality.For(bot),
            PersonalitiesOn: AutonomousBotPersonality.Enabled);

        /// <summary>True while the bot listens (it holds still); false when it has nothing to listen to.</summary>
        private bool HandleMinstrelListening(GameBot bot, long now)
        {
            if (_listeningTo != null)
                return ContinueListening(bot, now);
            if (now < _nextMinstrelLook)
                return false;
            _nextMinstrelLook = now + 2_000;
            RealmPerformer performer = RealmMinstrelsRuntime.PerformingNear(bot);
            MinstrelPerformance performance = performer?.Current;
            if (performance == null || performance.Id == _minstrelDecided)
                return false;
            _minstrelDecided = performance.Id;   // one decision per bot per performance
            RealmMinstrels.ListenDecision decision = performance.TryJoin(bot.DatabaseID, bot, MinstrelFacts(bot), Random.Shared.NextDouble());
            if (!decision.Stop)
            {
                RealmMinstrelsRuntime.Listener("passed", bot.DatabaseID, performer, performance, decision.Reason, 0);
                return false;
            }
            int seconds = RealmMinstrels.ListenSeconds(AutonomousBotPersonality.For(bot), AutonomousBotPersonality.Enabled, Random.Shared.NextDouble());
            _listeningPerformer = performer;
            _listeningTo = performance;
            _listenStarted = now;
            _listenUntil = now + seconds * 1_000L;
            _listenSpot = ListenSpot(bot, performer);
            bot.WakeRecoveryRest();
            RealmMinstrelsRuntime.Listener("stopped", bot.DatabaseID, performer, performance, decision.Reason, seconds);
            SetStatus(bot, "Listening to a song", $"Listen to {performer.Name} in {performer.Town}",
                $"Stopped for about {seconds} s", performer.Name, performer.Town);
            return ContinueListening(bot, now);
        }

        private bool ContinueListening(GameBot bot, long now)
        {
            RealmPerformer performer = _listeningPerformer;
            MinstrelPerformance performance = _listeningTo;
            string reason = null;
            bool applaud = false;
            if (!performance.Has(bot.DatabaseID))
                reason = "released";                        // the performer let go of it (RealmMinstrelsRuntime.Prune)
            else if (!ReferenceEquals(performer.Current, performance))
                (reason, applaud) = ("song-ended", true);
            else if (MinstrelFacts(bot) is var facts && (facts.Fighting || facts.Dead || facts.Urgent != null))
                reason = facts.Dead ? "dead" : facts.Fighting ? "fighting" : facts.Urgent;
            else if (now >= _listenUntil)
                (reason, applaud) = ("heard-enough", true);
            else if (bot.CurrentRegionID != performer.CurrentRegionID || !bot.IsWithinRadius(performer, RealmMinstrels.LeaveRadius))
                reason = "moved-away";
            if (reason != null)
            {
                if (reason != "released")
                {
                    performance.Leave(bot.DatabaseID);
                    RealmMinstrelsRuntime.Listener("left", bot.DatabaseID, performer, performance, reason, (int)((now - _listenStarted) / 1_000));
                }
                if (applaud)
                    bot.Emote(RealmMinstrels.Applause(Random.Shared.NextDouble()));
                _listeningPerformer = null;
                _listeningTo = null;
                _listenSpot = null;
                return false;
            }
            if (_listenSpot is Vector3 spot && Vector2.DistanceSquared(new(bot.X, bot.Y), new(spot.X, spot.Y)) > 40 * 40)
            {
                if (!bot.IsMoving && !IssuePath(bot, spot))
                    _listenSpot = null;                     // no way to the crowd's edge: listen from here
                return true;
            }
            if (bot.IsMoving)
            {
                bot.StopMovingOnPath();
                bot.StopMoving();
            }
            BotTurning.TurnGradually(bot, bot.GetHeading(performer));
            return true;
        }

        /// <summary>A spot at the edge of the crowd on the bot's side of the performer (RingMinimum-RingMaximum), or null to
        /// listen where it stands (already close enough, or no mesh).</summary>
        private static Vector3? ListenSpot(GameBot bot, RealmPerformer performer)
        {
            float distance = bot.GetDistanceTo(performer);
            if (distance >= RealmMinstrels.RingMinimum && distance <= RealmMinstrels.RingMaximum)
                return null;
            Zone zone = performer.CurrentZone;
            IPathfindingMgr nav = PathfindingProvider.Instance;
            if (zone == null || nav == null || !nav.IsAvailable || !nav.HasNavmesh(zone))
                return null;
            double angle = Math.Atan2(bot.Y - performer.Y, bot.X - performer.X) + ((int)(bot.ObjectID % 9) - 4) * 0.18;
            float ring = RealmMinstrels.RingMinimum + (bot.ObjectID % 7) * (RealmMinstrels.RingMaximum - RealmMinstrels.RingMinimum) / 6f;
            var point = new Vector3(performer.X + (float)(Math.Cos(angle) * ring), performer.Y + (float)(Math.Sin(angle) * ring), performer.Z);
            return nav.GetClosestPoint(zone, point, 60, 60, 128, nav.DefaultFilters);
        }
    }
}
