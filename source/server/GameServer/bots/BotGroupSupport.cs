using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace DOL.GS
{
    // Group-local, short-lived claims. No database work or additional timers.
    public static class BotGroupSupport
    {
        public static bool CanFinishResurrectionBeforeRelease(long castStarted, long deadline, long now, int castTime) =>
            castStarted > 0 && castStarted <= deadline && now >= castStarted &&
            now < castStarted + Math.Clamp((long)castTime + 2000, 2000, 60000);

        public static bool HasCorpseLineOfSight(GameBot caster, GameLiving corpse) =>
            caster.CurrentZone?.IsDungeon != true ||
            !PathfindingProvider.Instance.IsAvailable || !PathfindingProvider.Instance.HasNavmesh(caster.CurrentZone) ||
            PathfindingProvider.Instance.HasLineOfSight(caster.CurrentZone,
                new(caster.X, caster.Y, caster.Z), new(corpse.X, corpse.Y, corpse.Z),
                PathfindingProvider.Instance.DefaultFilters);
        private sealed class State
        {
            public readonly object Sync = new();
            public readonly CompanionRaidResurrectionReservations<GameLiving> Resurrection = new();
            public readonly Dictionary<GameBot, HealClaim> Heals = new();
            public GameLiving[] Guests = [];
            public long GuestsUntil;
        }

        /// <summary>How far round the asking healer a realm raid looks for real players fighting beside it.</summary>
        public const int RaidGuestRadius = 2_000;
        /// <summary>... at most this often per raid; every healer of the raid shares the list in between.</summary>
        public const long RaidGuestRefreshMilliseconds = 1_000;

        /// <summary>Pure (dragon-fight M1): a real player of the raid's realm, alive and in a fight, is healed with the raid.</summary>
        public static bool IsRaidGuest(bool alive, bool sameRealm, bool inCombat) => alive && sameRealm && inCombat;

        /// <summary>
        /// dragon-fight M1: real players of the realm fighting beside a realm raid without being in one of its parties
        /// (a player who came along without joining a party). The raid's shared heal claims covered only its roster, so its healers let
        /// that player die to the dragon's glare and breaths. Built at most once a second per raid by whichever healer asks
        /// first (one player-only search round that healer) and shared by all of them; empty outside a realm raid.
        /// </summary>
        public static GameLiving[] RaidGuests(GameBot bot)
        {
            if (bot == null || AutonomousRealmRaid.GetView(bot.Group) == null)
                return [];
            object scope = AutonomousRealmRaid.SupportScope(bot);
            if (scope == null || scope is Group)
                return [];
            State state = States.GetOrCreateValue(scope);
            long now = GameLoop.GameLoopTime;
            lock (state.Sync)
            {
                if (now < state.GuestsUntil)
                    return state.Guests;
                state.GuestsUntil = now + RaidGuestRefreshMilliseconds;
            }
            List<GameLiving> found = null;
            foreach (GamePlayer player in bot.GetPlayersInRadius(RaidGuestRadius))
                if (player != null && IsRaidGuest(player.IsAlive, player.Realm == bot.Realm, player.InCombat))
                    (found ??= new List<GameLiving>(2)).Add(player);
            GameLiving[] guests = found?.ToArray() ?? [];
            lock (state.Sync)
                state.Guests = guests;
            return guests;
        }
        private sealed record HealClaim(GameLiving Target, Spell Spell, long Started, long Expires);
        private static readonly ConditionalWeakTable<object, State> States = new();

        public static int CombatResurrectionBudget(int healers, int criticalMembers) =>
            Math.Max(0, Math.Min(healers / 2, healers - Math.Max(1, criticalMembers)));

        public static double ProjectedHealthPercent(int health, int maxHealth, double incoming) =>
            100.0 * (health + Math.Max(0, incoming)) / Math.Max(1, maxHealth);

        /// <summary>
        /// Whether a healer is under fire for a resurrection: being interrupted, hit within the last 3 s, or targeted by a
        /// living attacker. A Resurrect cast is cancelled while this holds (<see cref="ContinueResurrection"/>), so a siege
        /// raise must not start while it holds either (#854: rc.3 build 1226c04e6f56 logged 8,628 siege raise casts, 57% the
        /// same healer on the same corpse within 10 s, because a targeted healer started the cast and had it cancelled at once).
        /// </summary>
        public static bool UnderAttack(GameBot bot) => UnderAttack(bot.IsBeingInterruptedByOther,
            GameLoop.GameLoopTime - bot.LastAttackedByEnemyTick,
            bot.attackComponent.AttackerTracker.Attackers.Any(a => a.IsAlive && a.TargetObject == bot));

        /// <summary>The rule of <see cref="UnderAttack(GameBot)"/>. Pure.</summary>
        public static bool UnderAttack(bool interrupted, long millisecondsSinceHit, bool targetedByLivingAttacker) =>
            interrupted || millisecondsSinceHit < 3000 || targetedByLivingAttacker;

        /// <summary>A group healer other than <paramref name="caster"/> has reserved this corpse's raise (#854).</summary>
        public static bool IsResurrectionReservedByOther(GameLiving corpse, GameBot caster)
        {
            object scope = corpse is GameBot bot ? AutonomousRealmRaid.SupportScope(bot) : null;
            return scope != null && States.TryGetValue(scope, out State state) &&
                state.Resurrection.IsReservedByOther(corpse, caster, GameLoop.GameLoopTime);
        }

        public static bool ContinueResurrection(GameBot bot)
        {
            if (bot.Group != null && bot.IsAlive && !bot.IsCrowdControlled && !bot.IsSilenced && !UnderAttack(bot))
                return true;
            bot.StopCurrentSpellcast();
            CancelResurrection(bot);
            return false;
        }

        public static void CancelResurrection(GameBot bot)
        {
            if (bot.Group != null && States.TryGetValue(AutonomousRealmRaid.SupportScope(bot), out State state))
                state.Resurrection.ReleaseCaster(bot);
        }

        /// <summary>How far from the resurrector a hostile counts as a danger to a raised player: they stand where the caster is.</summary>
        public const int RaiseDangerRadius = 1_200;

        /// <summary>
        /// Whether a real player may be raised now. Play test 2026-10-28: a level 50 cleric raised a level 1 player in a
        /// level 25 camp; a leech hit the raised player before the rez damage immunity could heal it back (that effect heals
        /// after the hit, so a killing blow still kills) and he died again in two seconds, twice. Gamebot corpses keep the
        /// combat rez budget; a human player is raised once nothing near the caster is fighting or would aggro. Pure.
        /// </summary>
        public static bool SafeToRaisePlayer(int hostilesFightingNear, int aggressiveHostilesNear) =>
            hostilesFightingNear == 0 && aggressiveHostilesNear == 0;

        /// <summary>A hostile near a raise: where it is, whether it is fighting, and how close it aggroes (0: never).</summary>
        public readonly record struct RaiseHostile(Vector3 Position, bool Fighting, int AggroReach);

        /// <summary>Whether a player raised at <paramref name="point"/> would be safe from these hostiles. Pure.</summary>
        public static bool PointIsSafeToRaise(Vector3 point, IEnumerable<RaiseHostile> hostiles)
        {
            int fighting = 0, aggressive = 0;
            foreach (RaiseHostile hostile in hostiles)
            {
                float distance = Vector2.Distance(new(point.X, point.Y), new(hostile.Position.X, hostile.Position.Y));
                if (hostile.Fighting && distance <= RaiseDangerRadius) fighting++;
                else if (hostile.AggroReach > 0 && distance <= hostile.AggroReach) aggressive++;
            }
            return SafeToRaisePlayer(fighting, aggressive);
        }

        private static List<(GameNPC Npc, RaiseHostile Hostile)> RaiseHostiles(GameBot bot, int radius)
        {
            var list = new List<(GameNPC, RaiseHostile)>();
            foreach (GameNPC npc in bot.GetNPCsInRadius((ushort)Math.Min(ushort.MaxValue, radius)))
            {
                if (npc == null || npc == bot || npc is GameBot || !npc.IsAlive || npc.ObjectState != GameObject.eObjectState.Active ||
                    (npc.Flags & (GameNPC.eFlags.PEACE | GameNPC.eFlags.CANTTARGET)) != 0 || npc.Realm != eRealm.None ||
                    !GameServer.ServerRules.IsAllowedToAttack(bot, npc, true))
                    continue;
                int reach = npc.Brain is DOL.AI.Brain.StandardMobBrain brain && brain.AggroLevel > 0 && brain.AggroRange > 0
                    ? brain.AggroRange + 300 : 0;
                if (!npc.InCombat && reach == 0) continue;
                list.Add((npc, new RaiseHostile(new(npc.X, npc.Y, npc.Z), npc.InCombat, reach)));
            }
            return list;
        }

        /// <summary>The nearest hostile beside the caster that would hit a player raised there (null when it is clear).</summary>
        public static GameNPC ThreatToRaisedPlayer(GameBot bot)
        {
            var hostiles = RaiseHostiles(bot, RaiseDangerRadius + 1_000);
            Vector3 here = new(bot.X, bot.Y, bot.Z);
            if (PointIsSafeToRaise(here, hostiles.Select(h => h.Hostile)))
                return null;
            return hostiles.OrderBy(h => bot.GetDistanceTo(h.Npc)).Select(h => h.Npc).FirstOrDefault();
        }

        /// <summary>
        /// A spot within rez range of <paramref name="corpse"/> where a raised player would be safe, nearest the caster first
        /// (null when there is none). Players rez from the edge of a camp; the raised player stands where the caster is.
        /// </summary>
        public static Vector3? SafeRaiseSpot(GameBot bot, GameLiving corpse, int range)
        {
            if (bot?.CurrentZone == null || corpse == null || range < 300)
                return null;
            var hostiles = RaiseHostiles(bot, range + RaiseDangerRadius + 1_500).Select(h => h.Hostile).ToList();
            Vector3 body = new(corpse.X, corpse.Y, corpse.Z);
            Vector3 here = new(bot.X, bot.Y, bot.Z);
            Vector3? best = null;
            float bestDistance = float.MaxValue;
            for (int ring = 400; ring <= range - 100; ring += 250)
            {
                for (int step = 0; step < 16; step++)
                {
                    double angle = step * Math.PI / 8;
                    Vector3 raw = new(body.X + (float)Math.Cos(angle) * ring, body.Y + (float)Math.Sin(angle) * ring, body.Z);
                    Vector3? ground = AutonomousNavigationSurface.MoveAlongGround(PathfindingProvider.Instance, bot.CurrentZone, body, raw);
                    if (ground is not Vector3 spot || Vector3.Distance(spot, body) > range - 50 || !PointIsSafeToRaise(spot, hostiles))
                        continue;
                    if (bot.CurrentZone.IsDungeon && PathfindingProvider.Instance.IsAvailable &&
                        !PathfindingProvider.Instance.HasLineOfSight(bot.CurrentZone, spot, body, PathfindingProvider.Instance.DefaultFilters))
                        continue;
                    float distance = Vector3.Distance(spot, here);
                    if (distance < bestDistance) { best = spot; bestDistance = distance; }
                }
                if (best != null) break;   // the nearest ring with a safe spot keeps the walk short
            }
            return best;
        }

        public const int DeclinedRezPauseMs = 60_000;

        /// <summary>Whether a resurrection was declined within the last minute (0: never). Pure.</summary>
        public static bool RecentlyDeclined(long declinedAt, long now) => declinedAt > 0 && now - declinedAt < DeclinedRezPauseMs;

        public static GameLiving ReserveResurrection(GameBot bot, Spell spell)
        {
            if (bot.Group == null || !bot.IsAlive || bot.IsCasting || bot.IsCrowdControlled || bot.IsSilenced || UnderAttack(bot))
                return null;
            int range = bot.castingComponent.CalculateSpellRange(spell);
            // A wounded party elsewhere in the dungeon cannot consume this
            // room's healer budget. The shared reservation still prevents two
            // parties assigning a resurrector to the same corpse.
            var members = AutonomousRealmRaid.SupportMembers(bot)
                .Where(m => m.ObjectState == GameObject.eObjectState.Active &&
                    m.CurrentRegionID == bot.CurrentRegionID && bot.IsWithinRadius(m, range)).ToArray();
            bool combat = members.Any(m => m.IsAlive && m.InCombat);
            int healers = members.OfType<GameBot>().Count(b => b.IsAlive && b.CanCastHealSpells &&
                b.CurrentRegionID == bot.CurrentRegionID && !b.IsCrowdControlled && !b.IsSilenced && !UnderAttack(b) && b.ManaPercent >= 20);
            // Keep at least half the available healers healing during combat.
            int critical = members.Count(m => m.IsAlive && m.CurrentRegionID == bot.CurrentRegionID && m.HealthPercent < 35);
            int budget = combat ? CombatResurrectionBudget(healers, critical) : healers;
            // The group can be disbanded by another worker mid-check (overnight run 2026-10-20: a null scope key).
            object scope = AutonomousRealmRaid.SupportScope(bot);
            if (scope == null) return null;
            State state = States.GetOrCreateValue(scope);
            foreach (GameLiving corpse in members.Where(m => !m.IsAlive && m.ObjectState == GameObject.eObjectState.Active &&
                m.CurrentRegionID == bot.CurrentRegionID && bot.IsWithinRadius(m, range)).OrderBy(m => m is GamePlayer ? 0 : 1).ThenBy(bot.GetDistanceTo))
            {
                if (!HasCorpseLineOfSight(bot, corpse)) continue;
                if (corpse.TempProperties.GetProperty<GameLiving>("RESURRECT_CASTER") != null) continue;
                // A siege healer of another party is already raising this corpse (#854).
                if (!AutonomousSiegeResurrection.MayGroupReserve(corpse is GameBot siegeCorpse && AutonomousSiegeResurrection.IsClaimedByOther(siegeCorpse, bot))) continue;
                // A player who just said no (to release, or to wait for someone else) isn't asked again for a minute.
                if (RecentlyDeclined(corpse.TempProperties.GetProperty<long>(DOL.GS.Spells.ResurrectSpellHandler.RESURRECT_DECLINED_AT_PROPERTY),
                        GameLoop.GameLoopTime)) continue;
                int cost = (int)(bot.MaxMana * Math.Max(.1f, .5f + (corpse.Level - bot.Level) / (float)Math.Max(1, (int)bot.Level)));
                if (bot.Mana < cost) continue;
                if (state.Resurrection.TryReserve(bot, corpse, GameLoop.GameLoopTime, spell.CastTime,
                    true, combat, combat ? budget + 1 : healers, false, bot.CanCastHealSpells)) return corpse;
            }
            return null;
        }

        /// <summary>
        /// Diagnostic only: the first check that stops this bot reserving a resurrection of
        /// <paramref name="corpse"/>. Mirrors ReserveResurrection without reserving anything.
        /// </summary>
        /// <summary>A resurrector with power and a waiting corpse in range pauses chant and song upkeep.</summary>
        public static bool ResurrectionOutranksUpkeep(bool hasResurrection, bool grouped, bool enoughPower, bool corpseWaitingInRange) =>
            hasResurrection && grouped && enoughPower && corpseWaitingInRange;

        /// <summary>
        /// #1139: whether a fallen group member is waiting in resurrection range and not already being raised.
        /// The group is read once through <paramref name="groupOf"/>; a group that vanished (disbanded on another
        /// service after the caller's own null check) means nobody is waiting, not an exception that removes the bot.
        /// </summary>
        public static bool CorpseWaitingInGroup(GameBot bot, Func<Group> groupOf, int range)
        {
            Group group = groupOf();
            if (group == null)
                return false;
            return group.GetMembersInTheGroup().Any(member => member != bot && !member.IsAlive &&
                member.ObjectState == GameObject.eObjectState.Active && member.CurrentRegionID == bot.CurrentRegionID &&
                bot.IsWithinRadius(member, range) && member.TempProperties.GetProperty<GameLiving>("RESURRECT_CASTER") == null);
        }

        /// <summary>#1139: the group's members through one read of the group; a vanished group has none.</summary>
        public static List<GameLiving> MembersOfGroup(Func<Group> groupOf)
        {
            Group group = groupOf();
            return group == null ? new List<GameLiving>() : group.GetMembersInTheGroup();
        }

        public static string DescribeResurrectionBlock(GameBot bot, Spell spell, GameLiving corpse)
        {
            if (bot.IsCasting) return "casting another spell";
            if (bot.IsCrowdControlled || bot.IsSilenced) return "crowd controlled or silenced";
            if (UnderAttack(bot)) return "under attack";
            if (!HasCorpseLineOfSight(bot, corpse)) return "no line of sight to the corpse";
            if (corpse.TempProperties.GetProperty<GameLiving>("RESURRECT_CASTER") != null) return "another resurrection is already pending on the corpse";
            int cost = (int)(bot.MaxMana * Math.Max(.1f, .5f + (corpse.Level - bot.Level) / (float)Math.Max(1, (int)bot.Level)));
            if (bot.Mana < cost) return $"not enough power for the reservation ({bot.Mana}/{cost} of {bot.MaxMana})";
            return "the shared reservation refused (another resurrector holds it, or healers are needed for combat)";
        }

        public static void CancelHeal(GameBot bot)
        {
            if (bot.Group != null && States.TryGetValue(AutonomousRealmRaid.SupportScope(bot), out State state))
                lock (state.Sync) state.Heals.Remove(bot);
        }

        /// <summary>A cure (poison, disease, mesmerize, nearsight, all) removes an effect: it goes to the raider the healer chose,
        /// never to the raid's lowest health (pure). Sweep 7b (owner's PC, build 9a173f4): a raid healer's single cure poison was
        /// re-aimed at the lowest raider under 80%, poisoned or not, or dropped when nobody was under 80%.</summary>
        public static bool IsCure(eSpellType type) => type is eSpellType.CurePoison or eSpellType.CureDisease or eSpellType.CureMezz or
            eSpellType.CureAll or eSpellType.CureNearsight or eSpellType.CureNearsightCustom;

        /// <summary>Whether the raid's heal reservation may re-aim this spell at the raid's lowest raider (pure).</summary>
        public static bool Reserves(bool sharedSupport, bool isHealing, eSpellType type, eSpellTarget target, bool instant, int duration) =>
            sharedSupport && isHealing && !IsCure(type) && target == eSpellTarget.REALM && !instant && duration <= 0;

        /// <summary>#828 step 4: a heal that lands at once when its cast ends (not a heal over time, a cure or a regeneration
        /// buff), so it counts as a heal already landing on its target (pure).</summary>
        public static bool IsLandingHeal(eSpellType type, int duration) =>
            duration <= 0 && type is eSpellType.Heal or eSpellType.CombatHeal or eSpellType.OmniHeal or eSpellType.SpreadHeal or
                eSpellType.MercHeal;

        /// <summary>How long a claim counts before its healer is seen casting the claimed spell (the casting service takes a
        /// request on its next tick); after this a claim whose cast was interrupted or ended counts no more.</summary>
        public const long ClaimGraceMilliseconds = 500;

        /// <summary>
        /// #828 step 4: whether another healer's raid claim counts as a heal landing on the target (pure): not the asking
        /// healer's own, on this target, its healer alive, not expired, and either new (within 500 ms) or still being cast.
        /// </summary>
        public static bool CountsClaim(bool ownClaim, bool sameTarget, bool healerAlive, long started, long expires, long now,
            bool stillCastingThatSpell) =>
            !ownClaim && sameTarget && healerAlive && expires > now &&
            (now - started <= ClaimGraceMilliseconds || stillCastingThatSpell);

        /// <summary>The heal other healers' claims (<see cref="CountsClaim"/>) put on <paramref name="target"/>; call under
        /// state.Sync. Each counted healer goes into <paramref name="counted"/>.</summary>
        private static double ClaimedOn(State state, GameBot bot, GameLiving target, long now, ref HashSet<GameLiving> counted)
        {
            double incoming = 0;
            foreach (KeyValuePair<GameBot, HealClaim> claim in state.Heals)
            {
                GameBot healer = claim.Key;
                if (!CountsClaim(healer == bot, claim.Value.Target == target, healer.IsAlive, claim.Value.Started, claim.Value.Expires,
                        now, healer.castingComponent?.SpellHandler?.Spell == claim.Value.Spell))
                    continue;
                incoming += Math.Max(0, GameBot.HealAmount(claim.Value.Spell, target));
                (counted ??= new HashSet<GameLiving>()).Add(healer);
            }
            return incoming;
        }

        /// <summary>Tests only: a raid heal claim by <paramref name="healer"/> on <paramref name="target"/>, as ReserveHeal
        /// writes one (its scope: the healer's raid, warband or party).</summary>
        public static void ClaimHealForTests(GameBot healer, GameLiving target, Spell spell, long started)
        {
            State state = States.GetOrCreateValue(AutonomousRealmRaid.SupportScope(healer));
            lock (state.Sync)
                state.Heals[healer] = new(target, spell, started, started + Math.Clamp(spell.CastTime + 500, 1000, 15000));
        }

        /// <summary>One raider the raid reservation may aim a heal at: its health now and with the other healers' claims.</summary>
        public readonly record struct ReserveCandidate<T>(T Target, bool Tank, int HealthPercent, double Incoming, double Projected);

        /// <summary>
        /// The raid reservation's pick (pure): the raider under 80% with the lowest projected health under 100% (the preferred
        /// one on a tie), skipping a tank the hold leaves be when <paramref name="holdTanks"/> (#828 step 4, RaidHealHold).
        /// Null when none.
        /// </summary>
        public static T PickReserved<T>(IEnumerable<ReserveCandidate<T>> candidates, T preferred, bool holdTanks) where T : class
        {
            T best = null;
            double bestScore = double.MaxValue;
            foreach (ReserveCandidate<T> c in candidates)
            {
                if (c.Target == null || c.HealthPercent >= 80 || c.Projected >= 100) continue;
                if (RaidHealHold.Holds(holdTanks, c.Tank, c.HealthPercent, c.Incoming, c.Projected)) continue;
                if (c.Projected < bestScore || c.Projected == bestScore && ReferenceEquals(c.Target, preferred))
                {
                    best = c.Target;
                    bestScore = c.Projected;
                }
            }
            return best;
        }

        /// <summary>
        /// #828 step 4: the heal other healers already have landing on <paramref name="target"/>: the raid's live reservations
        /// by other healers (a cast-time heal claimed in ReserveHeal), and the heals the bot's party mates are casting at him.
        /// Each healer counts once. Never throws: a raid or party changing under it counts as nothing incoming.
        /// </summary>
        public static double IncomingHealFromOthers(GameBot bot, GameLiving target)
        {
            if (bot == null || target == null)
                return 0;
            try
            {
                double incoming = 0;
                HashSet<GameLiving> counted = null;
                long now = GameLoop.GameLoopTime;
                object scope = AutonomousRealmRaid.SupportScope(bot);
                if (scope != null && States.TryGetValue(scope, out State state))
                    lock (state.Sync)
                        incoming += ClaimedOn(state, bot, target, now, ref counted);
                if (bot.Group is Group group)
                    foreach (GameLiving mate in group.GetMembersInTheGroup())
                    {
                        if (mate == null || mate == bot || !mate.IsAlive || counted?.Contains(mate) == true)
                            continue;
                        var handler = mate.castingComponent?.SpellHandler;
                        if (handler?.Spell is Spell heal && handler.Target == target && IsLandingHeal(heal.SpellType, heal.Duration))
                            incoming += Math.Max(0, GameBot.HealAmount(heal, target));
                    }
                return incoming;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <param name="holdTanks">#828 step 4 (RaidHealHold.Applies to this healer, whatever the turn's own pick): a tank another
        /// healer's heal already brings to 80% is skipped, so the reservation never aims a heal at a held tank.</param>
        public static GameLiving ReserveHeal(GameBot bot, Spell spell, GameLiving preferred, bool holdTanks = false)
        {
            if (!Reserves(CompanionRaid.IsMember(bot) || AutonomousRealmRaid.HasSharedSupport(bot), spell.IsHealing, spell.SpellType,
                    spell.Target, spell.IsInstantCast, spell.Duration))
                return preferred;
            object scope = AutonomousRealmRaid.SupportScope(bot);
            State state = States.GetOrCreateValue(scope);
            int range = bot.castingComponent.CalculateSpellRange(spell);
            var candidates = AutonomousRealmRaid.SupportMembers(bot).Concat(AutonomousRealmRaid.SupportPets(bot, range)).Concat(
                TemporaryCompanionPetHealing.TriageTargets(bot, range).Cast<GameLiving>()).Concat(RaidGuests(bot))   // M1
                .Distinct().ToArray();
            lock (state.Sync)
            {
                long now = GameLoop.GameLoopTime;
                foreach (var entry in state.Heals.ToArray())
                    if (entry.Value.Expires <= now || !entry.Key.IsAlive || !ReferenceEquals(AutonomousRealmRaid.SupportScope(entry.Key), scope) ||
                        now - entry.Value.Started > 500 && entry.Key.castingComponent.SpellHandler?.Spell != entry.Value.Spell)
                        state.Heals.Remove(entry.Key);
                state.Heals.Remove(bot);
                var pool = new List<ReserveCandidate<GameLiving>>(candidates.Length);
                foreach (GameLiving target in candidates)
                {
                    if (!target.IsAlive || target.CurrentRegionID != bot.CurrentRegionID || !bot.IsWithinRadius(target, range) || target.HealthPercent >= 80) continue;
                    HashSet<GameLiving> counted = null;
                    double incoming = ClaimedOn(state, bot, target, now, ref counted);
                    pool.Add(new(target, BotHealTriage165.IsTank(target), target.HealthPercent, incoming,
                        ProjectedHealthPercent(target.Health, target.MaxHealth, incoming)));
                }
                GameLiving best = PickReserved(pool, preferred, holdTanks);
                if (best != null)
                    state.Heals[bot] = new(best, spell, now, now + Math.Clamp(spell.CastTime + 500, 1000, 15000));
                return best;
            }
        }
    }
}
