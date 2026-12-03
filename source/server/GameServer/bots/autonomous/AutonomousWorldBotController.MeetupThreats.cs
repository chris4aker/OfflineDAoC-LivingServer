using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DOL.AI.Brain;

namespace DOL.GS
{
    /// <summary>
    /// A party member walking alone to its meetup (1.2.3, #536, owner decision 2A, 2026-12-03). Only a travelling leader
    /// looks ahead on its route (<c>GuardOpenWorldTravel</c>); a member walking to the formation point had no look-ahead at
    /// all. In rc.5, 68 grouped deaths to purple monsters below 50 were in assembly, 56 of them at levels 1-9 (three level-1
    /// members of one party died three times each on an 11-minute walk). Now a member goes around an aggressive monster above
    /// its party's pull ceiling when there is a way around: it only detours, it never pulls and never gives anything up.
    /// </summary>
    public static class AutonomousMeetupThreatPolicy
    {
        /// <summary>Whether a monster on the walk is one to go around: a party ceiling applies and the monster is above it.</summary>
        public static bool GoesAround(int partyPullCeiling, int monsterLevel) =>
            partyPullCeiling >= 0 && !AutonomousGroupCampBand.MayPull(partyPullCeiling, monsterLevel);

        /// <summary>A detour is taken when one exists and this monster has not used up its detours.</summary>
        public static bool TakesDetour(bool detourAvailable, int detoursSoFar) =>
            detourAvailable && detoursSoFar <= AutonomousRouteThreatPolicy.MaxDetoursPerThreat;
    }

    public sealed partial class AutonomousWorldBotController
    {
        /// <summary>
        /// Before a member's walk order to its formation point: the first aggressive monster above the party's pull ceiling
        /// whose aggro crosses the next stretch of the route is gone around (a detour waypoint that IssuePath walks first).
        /// Never consumes the turn and never pulls: with no way around the member walks on as before.
        /// </summary>
        private void GuardMeetupTravel(GameBot bot, Vector3 destination)
        {
            if (!AutonomousRouteThreatPolicy.Enabled || bot.Brain is not BotBrain brain || bot.CurrentZone == null ||
                bot.CurrentZone.IsDungeon || bot.CurrentRegion?.IsDungeon == true || bot.IsOnStableMasterRoute ||
                brain.HasAggro || bot.InCombat || _routeRecoveryWaypoint.HasValue)
                return;
            int ceiling = PartyPullCeiling(bot);
            if (ceiling < 0)
                return;
            long now = GameLoop.GameLoopTime;
            if (now < _nextRouteThreatScanTick)
                return;
            _nextRouteThreatScanTick = now + AutonomousRouteThreatPolicy.ScanMilliseconds + bot.ObjectID % 500;

            IPathfindingMgr nav = PathfindingProvider.Instance;
            Zone zone = bot.CurrentZone;
            if (!nav.IsAvailable || !nav.HasNavmesh(zone))
                return;
            Span<Vector3> route = stackalloc Vector3[257];
            route[0] = new(bot.X, bot.Y, bot.Z);
            int count = bot.movementComponent.CopyUpcomingPath(destination, route[1..]) + 1;
            if (count < 2)
            {
                route[1] = destination;
                count = 2;
            }
            ReadOnlySpan<Vector3> corridor = route[..count];
            eCharacterClass characterClass = (eCharacterClass)(bot.CharacterClass?.ID ?? 0);
            int margin = BotSpellPower.IsOffensiveCaster(bot) ||
                         characterClass is eCharacterClass.Scout or eCharacterClass.Hunter or eCharacterClass.Ranger
                ? AutonomousRouteThreatPolicy.RangedMargin : AutonomousRouteThreatPolicy.MeleeMargin;

            GameNPC[] threats = bot.GetNPCsInRadius((ushort)AutonomousRouteThreatPolicy.ScanRadius)
                .Where(npc => IsExperienceMonster(npc) && npc.IsAlive && !npc.InCombat &&
                              npc.Brain is StandardMobBrain mob && mob.AggroRange > 0 && mob.CanAggroTarget(bot))
                .OrderBy(npc => bot.GetDistanceTo(npc)).Take(24).ToArray();
            GameNPC blocker = null;
            float first = float.MaxValue;
            foreach (GameNPC npc in threats)
            {
                if (!AutonomousMeetupThreatPolicy.GoesAround(ceiling, npc.EffectiveLevel))
                    continue;
                // A monster at the formation point itself can't be gone around.
                if (Vector2.Distance(new(npc.X, npc.Y), new(destination.X, destination.Y)) <= AutonomousRouteThreatPolicy.CampSkipRadius)
                    continue;
                if (AutonomousDungeonPolicy.IntersectsCorridor(corridor, new(npc.X, npc.Y, npc.Z),
                        ((StandardMobBrain)npc.Brain).AggroRange + margin, AutonomousRouteThreatPolicy.LookAhead, out float along) &&
                    along < first)
                {
                    blocker = npc;
                    first = along;
                }
            }
            if (blocker == null)
                return;
            int detours = _routeThreatDetours.GetValueOrDefault(blocker);
            Vector3? detour = FindRouteThreatDetour(nav, zone, corridor, blocker, ((StandardMobBrain)blocker.Brain).AggroRange,
                margin, destination, threats);
            if (!AutonomousMeetupThreatPolicy.TakesDetour(detour.HasValue, detours))
                return;
            _routeThreatDetours[blocker] = detours + 1;
            _routeRecoveryWaypoint = detour.Value;
            _routeRecoveryArrivalRadius = 60;
            _nextMoveOrderTick = 0;
            bot.ForcePathReplot();
            Log.Info($"AUTONOMOUS_MEETUP_THREAT_DETOUR bot={bot.Name} id={bot.DatabaseID} level={bot.Level} " +
                     $"group={_groupDirective?.GroupId} target=\"{blocker.Name}\" targetLevel={blocker.EffectiveLevel} ceiling={ceiling} " +
                     $"along={first:0} detours={detours + 1} zone=\"{zone.Description}\" at={blocker.X},{blocker.Y},{blocker.Z}");
        }
    }
}
