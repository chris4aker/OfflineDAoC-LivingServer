using System;
using System.Threading;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DOL.AI.Brain;
using DOL.GS.Keeps;
using DOL.GS.PacketHandler;

namespace DOL.GS
{
    public static partial class AutonomousRvrEventLayer
    {
        public const long DefenseResponseMilliseconds = 4 * 60 * 60_000L;
        public const long DefenseQuietMilliseconds = 3 * 60_000L;
        /// <summary>A player's attack on a keep, waiting for the coordinator pulse. <c>Sustained</c>: a door was hit or a
        /// guard died in this attack (#523 (b), owner 2026-11-27, 45A), which raises a defense even for a lone attacker.</summary>
        private sealed record Alarm(AbstractGameKeep Keep, GamePlayer Player, long Tick, bool Sustained = false);

        /// <summary>What an enemy did to a keep (<see cref="ObserveKeepAttack"/>).</summary>
        public enum KeepAttackKind { GuardHit, GuardKilled, DoorHit }

        /// <summary>
        /// #523 step 1 (b), owner 2026-11-27 (45A, war.md finding 2 fix 2): a lone guard pull raises no alarm. Guard damage
        /// alone raises no defense below Standard scale (one attacker seen at the keep) until a guard dies or a door is hit.
        /// Period: the owning guild was told when a guard died, with the enemy count (GuardSpam); a lone ganker who hit a
        /// guard and left drew nothing (reference.md 5.1, 5.5-5.6).
        /// </summary>
        public static bool AlarmRaisesDefense(DefenseScale scale, bool sustained) => sustained || scale >= DefenseScale.Standard;

        // Goal 11 (owner 2026-10-07): the response is sized to the force that started the attack - a solo player, a
        // group (player + up to 7), a /raid 40 or a /raid 80 - and the announcement says how big a force was rallied.
        // #523, owner 2026-11-24: sized "by the attackers actually seen" at the keep (SeenForceSize), not the roster.
        public enum DefenseScale { Small, Standard, Large, Massive }

        public static DefenseScale ScaleOf(int forceSize) => forceSize switch
        {
            > 40 => DefenseScale.Massive,
            > 8 => DefenseScale.Large,
            > 1 => DefenseScale.Standard,
            _ => DefenseScale.Small,
        };

        /// <summary>The player plus everyone in their group or companion raid, wherever they are (the roster).</summary>
        public static int ForceSize(GamePlayer player) => Math.Max(1, (int)(player?.Group?.MemberCount ?? 1));

        /// <summary>
        /// #523, owner 2026-11-24: a player-attack defense is "sized by the attackers actually seen". The attack itself
        /// is seen, so never below one.
        /// </summary>
        public static int SeenForceSize(int seenAtKeep) => Math.Max(1, seenAtKeep);

        /// <summary>
        /// The attackers seen at the keep: the attacking player and the members of their group or companion raid
        /// (companions count as group members, as <see cref="ForceSize"/> counted them), plus the attacking realm's
        /// autonomous gamebots at the keep (owner, 2026-11-27, #788 answer 49A: sized by the player's group or raid at the
        /// keep "plus the attacking realm's gamebots at the keep", in line with #784's 1B: "bots should be performing their
        /// own sieges and defense without the player"). Each is counted once, only of the attacker's realm, and only if alive,
        /// in play, in the keep's region and inside the fighting ring (<c>AttackerAtKeep</c>, the ring #784 counts the
        /// attackers in: 9,500, Z within 2,000). Members or bots elsewhere, dead or of another realm are not counted; pets
        /// and siege engines were never part of the force count and still are not.
        /// Owner, 2026-11-27, #788 answer 56A: "this defense's own recruits don't count toward its size". The attacking
        /// realm's gamebots this defense has recruited as its helpers (<paramref name="ownRecruit"/>) are left out of the
        /// gamebots counted; the player's group or raid and the attacking realm's other gamebots at the keep still count.
        /// </summary>
        public static int SeenForceSize(GameLiving attacker, ushort keepRegion, int keepX, int keepY, int keepZ,
            IEnumerable<GameLiving> realmBots = null, Func<GameLiving, bool> ownRecruit = null)
        {
            if (attacker == null) return SeenForceSize(0);
            bool AtKeep(GameLiving living) => living != null && living.Realm == attacker.Realm &&
                AttackerAtKeep(living.IsAlive, living.ObjectState == GameObject.eObjectState.Active, living.CurrentRegionID,
                    keepRegion, living.X - keepX, living.Y - keepY, living.Z - keepZ);
            var seen = new HashSet<GameLiving>(ReferenceEqualityComparer.Instance);
            if (AtKeep(attacker)) seen.Add(attacker);
            if (attacker.Group is { } group)
                foreach (GameLiving member in group.GetMembersInTheGroup())
                    if (AtKeep(member)) seen.Add(member);
            if (realmBots != null)
                foreach (GameLiving bot in realmBots)
                    if (AtKeep(bot) && ownRecruit?.Invoke(bot) != true) seen.Add(bot);
            return SeenForceSize(seen.Count);
        }

        /// <summary>The gamebots that can count as the attacking realm's at a keep: online autonomous world bots (the
        /// registry's roster, which leaves out companions, hired companions, Special Forces and buffbots), not a player's
        /// temporary helpers. Realm and ring are checked by <see cref="SeenForceSize(GameLiving, ushort, int, int, int, IEnumerable{GameLiving})"/>.
        /// A field so a test can supply its own roster.</summary>
        private static Func<IEnumerable<GameLiving>> AttackerRealmBotSource = () =>
            AutonomousBotRegistry.Snapshot().Where(bot => bot.IsAutonomousWorldBot && !bot.IsTemporaryGroupHelper);

        private static int SeenForceSize(GamePlayer player, AbstractGameKeep keep, IEnumerable<GameLiving> realmBots,
            Func<GameLiving, bool> ownRecruit) =>
            keep == null ? SeenForceSize(0) : SeenForceSize(player, keep.Region, keep.X, keep.Y, keep.Z, realmBots, ownRecruit);

        /// <summary>Called under Sync. Whether a gamebot is one of this player-attack defense's own attacking-realm recruits:
        /// its event force is among the defense's attacker-side forces (#788 answer 56A).</summary>
        private static bool IsOwnRecruit(ActiveEvent defense, GameLiving living)
        {
            if (defense == null || defense.Attackers.Count == 0 || living == null) return false;
            string force = living.TempProperties?.GetProperty<string>("RvrEventForce") ??
                (living is GameBot bot ? $"rvr-{bot.DatabaseID}" : null);
            return force != null && defense.Attackers.ContainsKey(force);
        }

        public static string RallyLine(DefenseScale scale) => scale switch
        {
            DefenseScale.Massive => "A massive defense force has been rallied!",
            DefenseScale.Large => "A large defensive force has been rallied!",
            DefenseScale.Standard => "A defense force has been rallied!",
            _ => "A small defense force has been rallied!",
        };

        // #523 (c), owner 2026-11-27 (46B): a player's attack keeps the horn and the size line (this replaces war.md fix 3).
        // A war horn, once to the attacking player when the defense is first raised and again only when the force grows
        // into a bigger tier; never repeated per hit. Client sound id (cc_sounds.csv). Default 219 (RelicTaken_Hibernia.wav,
        // a swelling low horn call); 0 turns it off.
        [ServerProperties.ServerProperty("autonomous", "player_keep_defense_horn_sound",
            "Client sound id played once to a player whose keep attack raises a realm defense (0 = none).", 219)]
        public static int DefenseHornSound = 219;
        private sealed record ResponseForce(Force Force, GameBot[] Members);
        private sealed record Warning(GamePlayer Player, string Text, long Until, long Next);
        private static readonly ConcurrentDictionary<string, Alarm> DefenseAlarms = new();
        private static readonly ConcurrentDictionary<string, long> KeepCombatPressure = new();
        private static readonly Dictionary<string, Warning> DefenseWarnings = new();
        private static long _nextDefensePulse;

        // Damage callbacks only replace a bounded, per-keep alarm. Recruitment,
        // chat and all population work run in the coordinator service phase.
        public static void ObserveKeepAttack(AbstractGameKeep keep, GameObject source, KeepAttackKind kind = KeepAttackKind.GuardHit)
        {
            if (keep == null || !AutonomousRvrKeepPolicy.IsSiegeObjective(keep)) return;
            string id = $"rvr-keep-{keep.KeepID}";
            long now = GameLoop.GameLoopTime;
            if (source != null && source.Realm != eRealm.None && source.Realm != keep.Realm)
            {
                KeepCombatPressure[id] = now;
                ObserveBattlegroundSiege(keep, source.Realm, now, PlayerInstigator(source) != null);
                CompanionRaidSiege.ObserveKeepUnderAttack(keep);
            }
            GamePlayer player = PlayerInstigator(source);
            if (player == null || player.Realm == eRealm.None || player.Realm == keep.Realm) return;
            // Goal 11: the player's raid fights this siege on its own, planned bot siege or not.
            CompanionRaidSiege.RequestAssault(player, keep);
            bool sustained = kind != KeepAttackKind.GuardHit;
            if (DefenseAlarms.TryGetValue(id, out var previous))
            {
                // A door hit or a guard death stays with the alarm while it lives (DefenseQuietMilliseconds).
                sustained |= previous.Sustained && now - previous.Tick <= DefenseQuietMilliseconds;
                // One alarm a second, but a door hit or a guard death is never dropped by that throttle.
                if (now - previous.Tick < 1000 && (previous.Sustained || !sustained)) return;
            }
            DefenseAlarms[id] = new(keep, player, now, sustained);
        }

        // Battleground keeps have no planned siege event, so a siege "starts" when an enemy realm first damages the keep
        // after it has been quiet for BattlegroundSiegeQuietMilliseconds (owner 2026-10-07: announce battleground keep
        // sieges starting and keeps taken; the take itself is announced by PlayerMgr.BroadcastCapture).
        public const long BattlegroundSiegeQuietMilliseconds = 5 * 60_000L;
        private static readonly Dictionary<(int Keep, eRealm Attacker, eRealm Holder), long> BattlegroundSiegePressure = new();

        // Timed per attacking realm and holder, so a three-realm brawl announces each realm's siege once, not every hit.
        public static bool BattlegroundSiegeIsNew(long previousTick, long now) =>
            previousTick == 0 || now - previousTick >= BattlegroundSiegeQuietMilliseconds;

        // #853 (rc.3 PC log: "X's forces are assaulting the unclaimed Thidranki Faste" 127 times in 11 hours, no capture): a
        // bots-only assault on an unclaimed keep is announced again for the same realm only after this long. A siege of a
        // held keep, one a player is in, and the capture itself are announced as before.
        public const long UnclaimedAssaultRepeatMilliseconds = 30 * 60_000L;
        private static readonly Dictionary<(int Keep, eRealm Attacker), long> UnclaimedAssaultAnnounced = new();

        public static bool BattlegroundSiegeAnnounced(bool fresh, bool unclaimed, bool playerInvolved, long lastAnnounced, long now) =>
            fresh && (!unclaimed || playerInvolved || lastAnnounced == 0 || now - lastAnnounced >= UnclaimedAssaultRepeatMilliseconds);

        private static void ObserveBattlegroundSiege(AbstractGameKeep keep, eRealm attacker, long now, bool playerInvolved)
        {
            if (!BattlegroundBrackets.IsBattlegroundRegion(keep.Region)) return;
            // A stray bot of a realm too small for an assault is no siege (Thidranki, 2026-10-17: nine announced
            // sieges in two hours by one or two bots each, none of which went anywhere). Players always count.
            if (!playerInvolved && AutonomousBattlegroundWave.TooFewForAssault(attacker, BattlegroundBrackets.ForRegion(keep.Region)))
                return;
            bool fresh;
            lock (BattlegroundSiegePressure)
            {
                var key = ((int)keep.KeepID, attacker, keep.Realm);
                fresh = BattlegroundSiegeIsNew(BattlegroundSiegePressure.GetValueOrDefault(key), now);
                BattlegroundSiegePressure[key] = now;
            }
            if (!fresh) return;
            bool unclaimed = keep.Realm == eRealm.None;
            bool announce;
            lock (UnclaimedAssaultAnnounced)
            {
                var key = ((int)keep.KeepID, attacker);
                announce = BattlegroundSiegeAnnounced(fresh, unclaimed, playerInvolved, UnclaimedAssaultAnnounced.GetValueOrDefault(key), now);
                if (announce && unclaimed)
                    UnclaimedAssaultAnnounced[key] = now;
            }
            string battleground = BattlegroundBrackets.ForRegion(keep.Region)?.Name ?? "the battleground";
            if (announce)
                GameWideAnnouncements.Queue(AnnouncementKind.RvrBattleground,
                    GameWideAnnouncements.BattlegroundSiegeStarted(attacker, keep.Name, battleground, keep.Realm));
            var log = DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer));
            if (log.IsInfoEnabled) log.Info($"BG_SIEGE_STARTED keep=\"{keep.Name}\" region={keep.Region} attacker={GlobalConstants.RealmToName(attacker)} " +
                $"holder={(keep.Realm == eRealm.None ? "unclaimed" : GlobalConstants.RealmToName(keep.Realm))} announced={announce}");
        }

        /// <summary>When an enemy realm last damaged this keep (0 if never).</summary>
        public static long LastKeepPressure(AbstractGameKeep keep) =>
            keep == null ? 0 : KeepCombatPressure.GetValueOrDefault($"rvr-keep-{keep.KeepID}");

        public static GamePlayer PlayerInstigator(GameObject source)
        {
            for (int depth = 0; source != null && depth < 8; depth++)
            {
                if (source is GamePlayer player) return player;
                source = source switch
                {
                    GameBot bot when !bot.IsAutonomousWorldBot => bot.Owner ?? bot.PlayerGroupLeader,
                    GameSiegeWeapon siege => siege.Owner,
                    GameNPC npc when npc.Brain is IControlledBrain controlled => controlled.Owner,
                    _ => null
                };
            }
            return null;
        }

        public static int ResponseCap(bool defending) => defending ? 240 : 96;

        /// <summary>Bots recruited per realm for a player-started attack; the defending realm answers in strength,
        /// allied and third-realm helpers stay smaller. Never above <see cref="ResponseCap(bool)"/>.</summary>
        public static int ResponseCap(bool defending, DefenseScale scale) => Math.Min(ResponseCap(defending), scale switch
        {
            DefenseScale.Massive => defending ? 240 : 96,
            DefenseScale.Large => defending ? 128 : 48,
            DefenseScale.Standard => defending ? 48 : 16,
            _ => defending ? 24 : 8,
        });
        /// <summary>
        /// #523 step 1 (a), owner 2026-11-24: a defense against a player's attack "ends about 10 minutes after the attackers
        /// leave, like bot sieges do". True once nothing of the attack has been seen for <see cref="RepelMilliseconds"/>.
        /// </summary>
        public static bool PlayerAttackRepelled(long nowTick, long lastSeenTick) =>
            lastSeenTick > 0 && nowTick - lastSeenTick >= RepelMilliseconds;

        /// <summary>An attacker still counts as at the keep: alive, in play, in its region and inside the fighting ring
        /// (<see cref="FightingAttendanceRadius"/>, Z within 2,000), the ring a bot siege counts its attackers in.</summary>
        public static bool AttackerAtKeep(bool alive, bool active, ushort region, ushort keepRegion, float dx, float dy, float dz) =>
            alive && active && region == keepRegion && Math.Abs(dz) <= 2000 &&
            dx * dx + dy * dy <= (float)FightingAttendanceRadius * FightingAttendanceRadius;

        private static bool AttackerAtKeep(GameLiving living, LiveObjective target) => living != null &&
            AttackerAtKeep(living.IsAlive, living.ObjectState == GameObject.eObjectState.Active, living.CurrentRegionID,
                target.RegionId, living.X - target.X, living.Y - target.Y, living.Z - target.Z);

        /// <summary>
        /// The last moment the attack on a player-defense keep was seen: a hit on its guards or doors by any enemy realm
        /// (the player, their companions, pets and siege engines included), the attacking player or one of their group at
        /// the keep, or a recruited bot of the attacking realm there. Updates <c>AttackersLastSeenTick</c>.
        /// </summary>
        private static long PlayerAttackLastSeen(ActiveEvent active, long nowTick)
        {
            GamePlayer player = active.AttackingPlayer;
            bool forceThere = Attendance(active, active.AttackerRealm, nowTick) > 0 || AttackerAtKeep(player, active.Target) ||
                player?.Group?.GetMembersInTheGroup().Any(member => member != player && member.Realm == active.AttackerRealm &&
                    AttackerAtKeep(member, active.Target)) == true;
            if (forceThere) active.AttackersLastSeenTick = nowTick;
            long hit = KeepCombatPressure.GetValueOrDefault(active.TargetId);
            return Math.Max(Math.Max(active.LastPressureTick, active.AttackersLastSeenTick), hit <= nowTick ? hit : 0);
        }

        /// <summary>
        /// #523 step 1 (e), owner 2026-11-27 (48A): on the player path the third realm answers as it does a bot siege, through
        /// <see cref="RealmEventPolicy.CanRespond"/>: only when its roll came up (<see cref="RealmEventPolicy.ThirdRealmChance"/>)
        /// and <see cref="RealmEventPolicy.ThirdRealmDelayMilliseconds"/> after the alarm. Period: the third realm often
        /// arrived late (reference.md 5.6).
        /// </summary>
        public static bool ThirdRealmJoinsDefense(bool intervenes, long sinceAlarmMilliseconds) =>
            RealmEventPolicy.CanRespond(false, true, true, intervenes, sinceAlarmMilliseconds);

        /// <summary>Share of whole warbands held back from each event (incidental nearby combat stays with normal AI).</summary>
        public const int ResponseReservePercent = 30;

        /// <summary>
        /// Whether a warband (named by its lowest member id) sits out this event. #523 step 2: the draw was the id alone, so
        /// the same 30% of warbands sat out every defense for as long as the roster lasted (defense.md finding 1). It is now
        /// drawn per event: still 30% of the warbands each time, but different ones from event to event, and the same
        /// event always holds back the same ones.
        /// </summary>
        public static bool ResponseReserve(long id, ulong eventSeed) =>
            Mix(unchecked((ulong)id ^ Mix(eventSeed))) % 100 < ResponseReservePercent;

        /// <summary>A warband held back from this event: in the reserve, unless it is of the guild that claims the keep.</summary>
        public static bool HeldInReserve(long lowestMemberId, ulong eventSeed, int claimDefenseRank) =>
            claimDefenseRank != 0 && ResponseReserve(lowestMemberId, eventSeed);

        /// <summary>A stable seed for one event: its target and the tick it began (FNV-1a over the target id).</summary>
        public static ulong ReserveSeed(string targetId, long createdTick)
        {
            ulong hash = 14695981039346656037UL;
            foreach (char c in targetId ?? "")
                hash = unchecked((hash ^ c) * 1099511628211UL);
            return unchecked(hash ^ (ulong)createdTick);
        }

        private static ulong Mix(ulong z)
        {
            // splitmix64's finaliser: neighbouring ids and seeds land far apart.
            z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
            z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
            return z ^ (z >> 31);
        }

        public static bool CanRedirectDefense(eRealm previousDefender, eRealm nextDefender,
            string previousPlayer, string nextPlayer, long previousPressure, long nextPressure) =>
            previousDefender == nextDefender && previousDefender != eRealm.None &&
            !string.IsNullOrEmpty(previousPlayer) && previousPlayer == nextPlayer && nextPressure > previousPressure;

        // Different defending realms keep independent four-hour commitments.
        private static bool IsLatestDefenseFocus(ActiveEvent active) => !active.DefenseReaction ||
            !Events.Values.Any(next => next.DefenseReaction && next != active &&
                CanRedirectDefense(active.DefenderRealm, next.DefenderRealm, active.PlayerAccount,
                    next.PlayerAccount, active.LastPressureTick, next.LastPressureTick));

        public static bool BeginDefenseResponse(LiveObjective target, eRealm attacker, string playerAccount, long now) =>
            BeginDefenseResponse(target, attacker, playerAccount, now, DefenseScale.Massive);

        public static bool BeginDefenseResponse(LiveObjective target, eRealm attacker, string playerAccount, long now, DefenseScale scale)
        {
            if (target == null || target.IsPortalKeep || target.IsRelicCarrier || target.OwningRealm == eRealm.None ||
                attacker is not (eRealm.Albion or eRealm.Midgard or eRealm.Hibernia) || attacker == target.OwningRealm) return false;
            using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            {
                // A siege the bots planned (owner 2026-10-07): the player is helping it, not starting one. The fight
                // counts as an observed attack, but no player defense, warning or horn.
                if (Events.TryGetValue(target.Id, out var planned) && !planned.DefenseReaction)
                {
                    planned.AttackObserved = true;
                    return false;
                }
                if (!Events.TryGetValue(target.Id, out var active))
                {
                    active = new ActiveEvent { TargetId = target.Id, Target = target, AttackerRealm = attacker,
                        DefenderRealm = target.OwningRealm, RelicKeep = target.IsRelicKeep, CreatedTick = now,
                        ExpiresTick = now + DefenseResponseMilliseconds, BattleStarted = true, BattleStartedTick = now,
                        DefenseReaction = true, DefenseScale = scale };
                    Events[target.Id] = active;
                    RealmEventRecords.Begin(target.Id, target.Name, target.IsRelicKeep ? "Relic keep" : "Keep",
                        GlobalConstants.RealmToName(attacker), "Player attack: immediate defense response, until the attackers leave");
                    RealmEventRecords.Progress(target.Id, "Battle", "Defenders, friendly helpers and third-realm forces converging", 0, 0);
                }
                bool firstAlarm = active.LastPressureTick == 0;
                if (scale > active.DefenseScale) active.DefenseScale = scale; // never shrinks once rallied
                active.AttackObserved = true;
                active.LastPressureTick = now;
                active.PlayerAccount = playerAccount;
                return firstAlarm;
            }
        }

        /// <summary>
        /// #603 (133A, 134A): what the realm is calling its RvR gamebots to now, for an eight forming. A defence of one of its
        /// keeps first (a relic keep before an ordinary one, then the latest pressed), else a siege it is mustering or
        /// fighting, else the open field. <c>CallsPve</c>: the defence also calls the realm's PvE gamebots
        /// (<see cref="RvrPvePull.Triggers"/>).
        /// </summary>
        public readonly record struct RealmCall(RvrEightScope Scope, string EventId, string Place, bool CallsPve);

        /// <summary>The realm's call to arms now (<see cref="RealmCall"/>); the open field when there is none.</summary>
        public static RealmCall CallToArms(eRealm realm, long now)
        {
            if (Events.Count == 0) return default;
            using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            {
                ActiveEvent defence = Events.Values
                    .Where(e => e.ExpiresTick > now && e.DefenderRealm == realm && RecruitsDefenders(e))
                    .OrderByDescending(e => e.RelicKeep).ThenByDescending(e => e.LastPressureTick)
                    .ThenBy(e => e.TargetId, StringComparer.Ordinal).FirstOrDefault();
                if (defence != null)
                    return new(defence.RelicKeep ? RvrEightScope.RelicDefence : RvrEightScope.KeepDefence, defence.TargetId,
                        defence.Target.Name, CallsPve(defence));
                ActiveEvent siege = Events.Values
                    .Where(e => e.ExpiresTick > now && e.AttackerRealm == realm && (e.BattleStarted || e.Marching))
                    .OrderBy(e => e.TargetId, StringComparer.Ordinal).FirstOrDefault();
                return siege != null ? new(RvrEightScope.Siege, siege.TargetId, siege.Target.Name, false) : default;
            }
        }

        /// <summary>Whether a keep event is still running (not ended, not past its deadline).</summary>
        public static bool IsEventRunning(string targetId, long now)
        {
            if (string.IsNullOrEmpty(targetId) || Events.Count == 0) return false;
            using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
                return Events.TryGetValue(targetId, out ActiveEvent active) && active.ExpiresTick > now;
        }

        /// <summary>Called under Sync. The attackers of a defence, present or heading there: the attacking realm's recruited
        /// forces, plus, for a player's attack, the force last seen at the keep (the player's group and the attacking
        /// realm's other gamebots there).</summary>
        private static int AttackersOf(ActiveEvent active) =>
            active.Attackers.Values.Sum() + (active.DefenseReaction ? active.SeenAttackers : 0);

        /// <summary>Called under Sync. #603 (134A): whether this defence calls the defending realm's PvE gamebots: a relic keep
        /// always, otherwise when the attackers outnumber the defenders present or heading there 2 to 1 or more.</summary>
        private static bool CallsPve(ActiveEvent active) => RecruitsDefenders(active) &&
            RvrPvePull.Triggers(active.RelicKeep, AttackersOf(active), active.Defenders.Values.Sum());

        /// <summary>
        /// Called under Sync. #603 (134A): calls the defending realm's PvE gamebots in <paramref name="nearby"/> (nearest
        /// first, already passed by <see cref="RvrPvePull.MayPull"/>) to <paramref name="active"/>, one solo force each,
        /// within the realm's quarter (<paramref name="room"/>) and the defence's own defender cap, and only while the
        /// defence still calls for them. Returns how many joined; <paramref name="called"/> gets each, for the objective
        /// switch after the lock.
        /// </summary>
        private static int CallPveDefenders(ActiveEvent active, List<(GameBot Bot, double Minutes)> nearby, Dictionary<eRealm, int> room,
            HashSet<GameBot> taken, List<(GameBot Bot, string EventId, string Place)> called)
        {
            eRealm realm = active.DefenderRealm;
            int left = room.GetValueOrDefault(realm);
            int cap = active.DefenseReaction ? ResponseCap(true, active.DefenseScale) : SiegeRealmCap(active, realm);
            int joined = 0;
            foreach (var (bot, _) in nearby)
            {
                if (left <= 0 || !CallsPve(active)) break;
                if (taken.Contains(bot)) continue;
                var force = new Force($"rvr-{bot.DatabaseID}", realm, 1, RvrPvePull.RequiredLevel, 0, MemberIds: [bot.DatabaseID]);
                if (ReleasedForces.ContainsKey(force.GroupId) ||
                    Events.Values.Any(e => Participants(e, realm).ContainsKey(force.GroupId)) ||
                    CarrierEvents.Values.Any(c => c.Participants.Values.Any(r => r.ContainsKey(force.GroupId)))) continue;
                if (!TryJoin(active.Defenders, force, cap)) break;
                taken.Add(bot);
                bot.TempProperties.SetProperty("RvrEventForce", force.GroupId);
                BotDutyLeases.Claim(bot, eDutyLeaseKind.RvrEvent, force.GroupId, DutyLeaseReason.RvrForce, active.Target.Name);
                called.Add((bot, active.TargetId, active.Target.Name));
                left--;
                joined++;
            }
            room[realm] = left;
            return joined;
        }

        public static void PulseDefense(long now)
        {
            if (now < _nextDefensePulse) return;
            _nextDefensePulse = now + 5000;
            // #603 (134A): PvE gamebots whose defence is over go back to their PvE task (outside the lock: it reads events).
            AutonomousRvrPvePull.Sweep(now);
            (string Id, eRealm Realm, ushort Region, int X, int Y)[] pveCalls = [];
            using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            {
                Expire(now);
                GameLiving[] realmBots = null; // taken once per pulse, only when an alarm needs it
                foreach (var pair in DefenseAlarms.ToArray())
                {
                    if (now - pair.Value.Tick > DefenseQuietMilliseconds)
                    {
                        DefenseAlarms.TryRemove(pair.Key, out _);
                        continue;
                    }
                    var alarm = pair.Value;
                    if (alarm.Keep.Realm == alarm.Player.Realm) continue;
                    var keep = alarm.Keep;
                    var target = new LiveObjective(pair.Key, keep.Name, keep.IsRelic ? Intent.AssaultRelicKeep : Intent.AssaultKeep,
                        keep.Realm, keep.Region, keep.X, keep.Y, keep.Z, keep.IsRelic, 0, 0, 0, 0, UnderAttack: true);
                    // Counted here, in the coordinator pulse, not in the damage callback (#523, owner 2026-11-24).
                    // 56A: the helpers this defense has recruited are not counted toward its own size.
                    ActiveEvent defense = Events.TryGetValue(pair.Key, out var running) && running.DefenseReaction ? running : null;
                    int seen = SeenForceSize(alarm.Player, keep, realmBots ??= AttackerRealmBotSource().ToArray(),
                        bot => IsOwnRecruit(defense, bot));
                    DefenseScale scale = ScaleOf(seen);
                    // #523 (b): a lone guard pull waits. The alarm is kept, so a door hit or a guard death in the next
                    // quiet minutes still raises it; a planned siege at the keep is still marked as attacked below.
                    if (!Events.ContainsKey(pair.Key) && !AlarmRaisesDefense(scale, alarm.Sustained)) continue;
                    DefenseScale before = Events.TryGetValue(pair.Key, out var existing) && existing.DefenseReaction ? existing.DefenseScale : scale;
                    bool firstAlarm = BeginDefenseResponse(target, alarm.Player.Realm,
                        alarm.Player.Client?.Account?.Name ?? alarm.Player.Name, alarm.Tick, scale);
                    var active = Events.GetValueOrDefault(pair.Key);
                    if (active == null || !active.DefenseReaction)
                    {
                        DefenseAlarms.TryRemove(pair.Key, out _);
                        continue;
                    }
                    active.AttackingPlayer = alarm.Player;
                    active.SeenAttackers = seen;
                    bool grew = !firstAlarm && active.DefenseScale > before;
                    if (firstAlarm || grew)
                    {
                        string rally = RallyLine(active.DefenseScale);
                        string text = firstAlarm
                            ? $"Your attack on {alarm.Keep.Name} has raised the alarm! {rally}"
                            : $"{GlobalConstants.RealmToName(alarm.Keep.Realm)} answers your growing army at {alarm.Keep.Name}! {rally}";
                        DefenseWarnings[pair.Key] = new(alarm.Player, text, now + 15_000, now);
                        if (DefenseHornSound > 0) alarm.Player.Out.SendSoundEffect((ushort)DefenseHornSound, 0, 0, 0, 0, 0);
                        DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer)).Info(
                            // The size of the bot defense against a player's keep attack, where force= counts the player's group and the attacking realm's gamebots at the keep (not this defense's own recruits) and roster= the whole group.
                            $"PLAYER_KEEP_DEFENSE_SIZED event={pair.Key} keep=\"{alarm.Keep.Name}\" force={seen} roster={ForceSize(alarm.Player)} scale={active.DefenseScale} " +
                            $"defenders={ResponseCap(true, active.DefenseScale)} helpers={ResponseCap(false, active.DefenseScale)} first={firstAlarm}");
                    }
                    if (firstAlarm)
                    {
                        AutonomousBotGuildSocial.OnClaimedKeepAttacked(alarm.Keep.Guild, alarm.Keep.Name);
                        RealmEventNotices.Queue(pair.Key, active.DefenderRealm, $"{alarm.Keep.Name} is under attack! {RallyLine(active.DefenseScale)} Rally to its defense immediately!");
                        RealmEventNotices.Queue(pair.Key, alarm.Player.Realm, $"Our forces are attacking {alarm.Keep.Name}. Nearby warbands, lend them aid!");
                        RealmEventNotices.Queue(pair.Key, OtherRealm(active), $"Enemy armies are clashing at {alarm.Keep.Name}. Scouts and warbands, seize your opportunity!");
                    }
                }
                // Quiet travel or an attack in another realm does not cancel
                // this defense. Capture or its fixed deadline still ends it.
                foreach (var stale in KeepCombatPressure.Where(p => now - p.Value > DefenseResponseMilliseconds).ToArray())
                    KeepCombatPressure.TryRemove(stale.Key, out _);
                foreach (var pair in DefenseWarnings.ToArray())
                {
                    var warning = pair.Value;
                    if (now >= warning.Until || warning.Player.ObjectState != GameObject.eObjectState.Active)
                    { DefenseWarnings.Remove(pair.Key); continue; }
                    if (now >= warning.Next)
                    {
                        warning.Player.Out.SendMessage(warning.Text, eChatType.CT_ScreenCenter, eChatLoc.CL_SystemWindow);
                        DefenseWarnings[pair.Key] = warning with { Next = now + 5000 };
                    }
                }
                if (!Events.Values.Any(RecruitsDefenders)) return;
                // #603 (134A): the defences that call the realm's PvE gamebots now (checked again after this pulse's RvR recruits).
                pveCalls = Events.Values.Where(e => IsLatestDefenseFocus(e) && CallsPve(e))
                    .Select(e => (e.TargetId, e.DefenderRealm, e.Target.RegionId, e.Target.X, e.Target.Y)).ToArray();
            }

            // Resolve coordinator IDs BEFORE taking the event lock (the group
            // coordinator consults event state while holding its own lock).
            GameBot[] roster = AutonomousBotRegistry.Snapshot();
            var forces = roster
                .Where(b => b.IsAutonomousWorldBot && !b.IsTemporaryGroupHelper && !BotDutyLeases.IsSpokenForByPlayer(b) &&
                    b.Level == 50 && b.IsAlive && b.ObjectState == GameObject.eObjectState.Active &&
                    AutonomousObjectiveAssignments.Is(b, eAutonomousObjectiveKind.RvR))
                .GroupBy(AutonomousBotGroupCoordinator.RvrForceId)
                .Select(g => new ResponseForce(new Force(g.Key, g.First().Realm, g.First().Group?.MemberCount ?? g.Count(), 50, 0,
                    MemberIds: g.Select(b => b.DatabaseID).ToArray()), g.ToArray())).ToArray();
            // #603 (134A): the PvE gamebots each calling defence may take (nearest first, within the travel budget) and each
            // realm's room under its quarter. Read outside the lock; the pull itself is decided under it.
            var pveNearby = new Dictionary<string, List<(GameBot Bot, double Minutes)>>(StringComparer.Ordinal);
            var pveRoom = new Dictionary<eRealm, int>();
            foreach (var call in pveCalls)
            {
                if (!pveRoom.ContainsKey(call.Realm))
                    pveRoom[call.Realm] = RvrPvePull.Room(AutonomousRvrPvePull.OnPve(roster, call.Realm),
                        AutonomousRvrPvePull.CalledCount(call.Realm));
                if (pveRoom[call.Realm] > 0)
                    pveNearby[call.Id] = AutonomousRvrPvePull.Candidates(roster, call.Realm, call.Region, call.X, call.Y);
            }
            var pveTaken = new HashSet<GameBot>();
            var pveCalled = new List<(GameBot Bot, string EventId, string Place)>();
            using (AiProfile.Lock(Sync, AiSystem.LockRvrEvents))
            {
                foreach (var candidate in forces)
                foreach (var active in Events.Values.Where(e => e.BattleStarted && Participants(e, candidate.Force.Realm).ContainsKey(candidate.Force.GroupId)))
                foreach (var bot in candidate.Members)
                {
                    if (bot.CurrentRegionID == active.Target.RegionId &&
                        Vector2.DistanceSquared(new(bot.X, bot.Y), new(active.Target.X, active.Target.Y)) <= 9000 * 9000 &&
                        Math.Abs(bot.Z - active.Target.Z) <= 2000)
                        active.Present[bot.DatabaseID] = (candidate.Force.GroupId, bot.Realm, now, bot, new(bot.X, bot.Y, bot.Z), bot.CurrentRegionID);
                    else active.Present.Remove(bot.DatabaseID);
                }
                // A bot siege whose army was seen marching gathers its defenders before the battle (CallDefendersAtMarch);
                // attackers and the third realm are recruited only once the battle is on.
                // #854: among bot sieges, the emptiest defense recruits first. In creation order the older defense took every
                // free warband on each pulse (rc.3: Dun Bolg, opened 20:12, over Dun Crauchon, opened 22:16 and lost with 2 of 96).
                foreach (var active in Events.Values.Where(e => RecruitsDefenders(e) && IsLatestDefenseFocus(e))
                             .OrderByDescending(e => e.LastPressureTick)
                             .ThenBy(e => e.DefenseReaction ? 0d : RealmEventPolicy.DefenseFill(e.Defenders.Values.Sum(), DefenderCapFor(e)))
                             .ToArray())
                {
                    int before = active.Attackers.Values.Sum() + active.Defenders.Values.Sum() + active.ThirdRealm.Values.Sum();
                    // A bot guild's own warbands answer first when its claimed keep is attacked (docs/BOT-GUILDS.md, phase 4).
                    string claimGuildId = active.DefenseReaction ? AutonomousBotGuildKeeps.ClaimGuildIdOf(active.Target.RegionId, active.Target.Name) : null;
                    // #603 (94A): the guild claim first, then the forces in the keep's region, one carrying an Ice Wizard
                    // first (the ice spec's period role is keep defence and sieges), then the nearest as before.
                    foreach (var candidate in forces.OrderBy(f => RvrKeepFightWizards.RecruitKey(
                                 AutonomousBotGuildKeeps.ClaimDefenseRank(claimGuildId, f.Members),
                                 f.Members.Any(b => b.CurrentRegionID == active.Target.RegionId),
                                 RvrKeepFightWizards.KeepFightRank(f.Members.Select(b => ((eCharacterClass)(b.CharacterClass?.ID ?? 0), b.BotSpec?.EraRole))),
                                 f.Members.Min(b => b.CurrentRegionID == active.Target.RegionId ?
                                     Vector2.DistanceSquared(new(b.X, b.Y), new(active.Target.X, active.Target.Y)) : float.MaxValue))))
                    {
                        Force force = candidate.Force;
                        if (!active.BattleStarted && force.Realm != active.DefenderRealm) continue;
                        // #530 step 5c: a strike draws no attacker reinforcements; it fights with the warbands that mustered.
                        if (active.Strike && force.Realm == active.AttackerRealm) continue;
                        if (Participants(active, force.Realm).ContainsKey(force.GroupId)) continue;
                        // #523 (e), owner 2026-11-27 (48A): the third realm joins a player's siege on its roll, after a delay.
                        if (active.DefenseReaction && force.Realm == OtherRealm(active) &&
                            !ThirdRealmJoinsDefense(active.ThirdRealmIntervenes, now - active.BattleStartedTick)) continue;
                        if (ReleasedForces.ContainsKey(force.GroupId) ||
                            CarrierEvents.Values.Any(c => c.Participants.Values.Any(r => r.ContainsKey(force.GroupId)))) continue;
                        // Keep a 30% reserve of whole warbands, drawn afresh for each event (#523 step 2);
                        // incidental nearby combat remains handled by normal AI.
                        if (HeldInReserve(candidate.Members.Min(b => b.DatabaseID), ReserveSeed(active.TargetId, active.CreatedTick),
                                AutonomousBotGuildKeeps.ClaimDefenseRank(claimGuildId, candidate.Members))) continue;
                        if (candidate.Members.Any(b => b.InCombat || b.IsAttacking || b.IsStunned || b.IsMezzed ||
                            (b.Brain as BotBrain)?.HasAggro == true || GameRelic.IsPlayerCarryingRelic(b))) continue;
                        // Missing/dead members may catch up. Only mixed-level,
                        // non-RvR or player-led parties are ineligible.
                        if (candidate.Members.Any(b => b.Group != null && b.Group.GetMembersInTheGroup().Any(m =>
                            m is not GameBot member || member.Level != 50 || BotDutyLeases.IsSpokenForByPlayer(member) ||
                            !member.IsAutonomousWorldBot || !AutonomousObjectiveAssignments.Is(member, eAutonomousObjectiveKind.RvR)))) continue;
                        var previous = Events.Values.FirstOrDefault(e => Participants(e, force.Realm).ContainsKey(force.GroupId));
                        if (previous != null && (!previous.DefenseReaction || !active.DefenseReaction ||
                            !CanRedirectDefense(previous.DefenderRealm, active.DefenderRealm,
                                previous.PlayerAccount, active.PlayerAccount, previous.LastPressureTick, active.LastPressureTick))) continue;
                        int cap = active.DefenseReaction ? ResponseCap(force.Realm == active.DefenderRealm, active.DefenseScale) : SiegeRealmCap(active, force.Realm);
                        if (!TryJoin(Participants(active, force.Realm), force, cap)) continue;
                        // #523 (h): a force holding a keep it took that joins this event drops its hold with no release.
                        JoinedEventDropsClaimHold(force.GroupId);
                        if (previous != null)
                        {
                            Participants(previous, force.Realm).Remove(force.GroupId);
                            previous.Slots.Remove(force.GroupId);
                            foreach (long id in force.MemberIds) previous.Present.Remove(id);
                        }
                        foreach (GameBot bot in candidate.Members)
                        {
                            bot.TempProperties.SetProperty("RvrEventForce", force.GroupId);
                            BotDutyLeases.Claim(bot, eDutyLeaseKind.RvrEvent, force.GroupId, DutyLeaseReason.RvrForce, active.Target.Name);
                        }
                        // The keep's own realm gathers first and marches in as one wave (allies and third realm do not).
                        if (active.DefenseReaction && force.Realm == active.DefenderRealm && !active.DefenseMustering && !active.DefenseMarching)
                            BeginDefenseMuster(active, now, PlayerDefenseMusterMilliseconds);
                        // A bot siege's defenders called at the march gather at their muster and man the walls together.
                        else if (!active.DefenseReaction && !active.BattleStarted && SiegeScheduling && force.Realm == active.DefenderRealm &&
                                 !active.DefenseMustering && !active.DefenseMarching)
                            BeginDefenseMuster(active, now);
                    }
                    // #603 (134A): the realm's RvR gamebots answered first; the PvE gamebots are called only for what is still short.
                    int pveJoined = pveNearby.TryGetValue(active.TargetId, out var nearbyPve)
                        ? CallPveDefenders(active, nearbyPve, pveRoom, pveTaken, pveCalled) : 0;
                    if (pveJoined > 0 && active.DefenseReaction && !active.DefenseMustering && !active.DefenseMarching)
                        BeginDefenseMuster(active, now, PlayerDefenseMusterMilliseconds);
                    else if (pveJoined > 0 && !active.DefenseReaction && !active.BattleStarted && SiegeScheduling &&
                             !active.DefenseMustering && !active.DefenseMarching)
                        BeginDefenseMuster(active, now);
                    int assigned = active.Attackers.Values.Sum() + active.Defenders.Values.Sum() + active.ThirdRealm.Values.Sum();
                    if (assigned != before)
                    {
                        string detail = $"Reinforcements converging: attackers={active.Attackers.Values.Sum()}, defenders={active.Defenders.Values.Sum()}, third realm={active.ThirdRealm.Values.Sum()}";
                        RealmEventRecords.Progress(active.TargetId, "Battle", detail, assigned,
                            Attendance(active, active.AttackerRealm, now) + Attendance(active, active.DefenderRealm, now) + Attendance(active, OtherRealm(active), now));
                        // pveJoined= counts the PvE gamebots called to this defence in this pulse (#603, 134A).
                        DOL.Logging.LoggerManager.Create(typeof(AutonomousRvrEventLayer)).Info($"RVR_REINFORCEMENTS event={active.TargetId} {detail} pveJoined={pveJoined}");
                    }
                }
            }
            // #603 (134A): the called PvE gamebots take the defence's task; one whose state changed meanwhile leaves the force.
            foreach ((GameBot bot, string eventId, string place) in pveCalled)
                if (!AutonomousRvrPvePull.TryPull(bot, eventId, place, now))
                {
                    bot.TempProperties.RemoveProperty("RvrEventForce");
                    RemoveForce($"rvr-{bot.DatabaseID}");
                }
        }
    }
}
