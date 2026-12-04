using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS.Keeps;
using DOL.Logging;
using DOL.GS.ServerProperties;

namespace DOL.GS
{
    /// <summary>
    /// #664 step 1, the world read for <see cref="CompanionRvrEngage"/>: the player's group looks as one party on the
    /// AutonomousRvrPerception rules (one memory per group, so what one of them notices the group knows), sizes the fight
    /// up before it opens, picks, and logs COMPANION_RVR_ENGAGE. Called from CompanionPvpEngagement.Observe.
    /// Step 2: the pick is kept through a short spell out of sight and let go past the leash; <see cref="MayFight(GameLiving,
    /// GameLiving)"/> is the per-bot gate for /hold and the leash (CompanionEngagementMode.Allows asks it).
    /// </summary>
    public static partial class CompanionRvrEngage
    {
        private sealed class Party
        {
            public readonly AutonomousRvrPerception.Memory Memory = new();
            public readonly AutonomousRvrPerception.ObserverBudget Observers = new();
            public long NextLook, LastLook;
            public GameLiving Pick;
            public long PickSeenAt;
            public bool Held;
            public readonly List<GameLiving> Ready = new();
            public readonly List<GameLiving> Known = new();
            public string LastCall;
            public GameLiving LastLogged;
        }

        private static readonly ConditionalWeakTable<GamePlayer, Party> Parties = new();
        private static readonly Logger Log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The perception rolls (0 to 1). Tests may replace it to make the notice curve certain.</summary>
        public static Func<double> Roll = Util.RandomDouble;

        /// <summary>The group pick runs for this player now (the switch, a #663 place).</summary>
        public static bool Applies(GamePlayer leader) =>
            leader != null && Applies(On, AutonomousWorldBotController.IsBattleground(leader));

        /// <summary>
        /// The real player whose group this bot is in: a befriended gamebot's group leader, a /spawn, /raid or /bot
        /// companion's owner, a hired companion's player; null when the bot is not in that player's group.
        /// </summary>
        public static GamePlayer GroupLeader(GameBot bot)
        {
            GamePlayer leader = bot?.PlayerGroupLeader ?? bot?.Owner;
            return leader != null && bot.Group != null && bot.Group == leader.Group &&
                bot.Group.IsInTheGroup(bot) && bot.Group.IsInTheGroup(leader) ? leader : null;
        }

        /// <summary>This bot of <paramref name="leader"/>'s group joins the group pick.</summary>
        public static bool Joins(GameBot bot, GamePlayer leader)
        {
            if (bot == null || leader == null) return false;
            eFSMStateType? state = (bot.Brain as BotBrain)?.FSM?.GetCurrentState()?.StateType;
            // /bot stay puts a /bot companion in IDLE; other bots pass through IDLE in their own work, so only theirs counts.
            bool botCompanion = !bot.IsAutonomousWorldBot && !bot.IsTemporaryGroupHelper;
            return Joins(GroupLeader(bot) == leader, bot.Stance == eBotStance.Passive, state == eFSMStateType.PASSIVE,
                botCompanion && state == eFSMStateType.IDLE);
        }

        /// <summary>
        /// The group's own pick is <paramref name="target"/> and it is within /defensive's bound of the player, so a
        /// /defensive companion (CompanionEngagementMode.Allows) may fight it beyond the PvE 350.
        /// </summary>
        public static bool Engaged(GamePlayer leader, GameLiving target)
        {
            if (target == null || !Applies(leader) || !Parties.TryGetValue(leader, out Party party)) return false;
            lock (party)
                return party.Pick == target && target.CurrentRegionID == leader.CurrentRegionID &&
                    leader.IsWithinRadius(target, DefensiveBound);
        }

        /// <summary>
        /// The group's pick now, or null: looks (at most every <see cref="LookIntervalMilliseconds"/>), then keeps or
        /// changes the pick by the rules. <paramref name="defensive"/> is the player's /defensive.
        /// </summary>
        public static GameLiving Choose(GamePlayer leader, bool defensive)
        {
            if (!Applies(leader) || leader.IsAlive != true || leader.Group == null) return null;
            Party party = Parties.GetOrCreateValue(leader);
            int bound = Bound(defensive), leash = Leash(defensive);
            long now = GameLoop.GameLoopTime;
            lock (party)
            {
                if (now >= party.NextLook)
                {
                    double interval = party.LastLook > 0 ? now - party.LastLook : LookIntervalMilliseconds;
                    party.LastLook = now;
                    party.NextLook = now + LookIntervalMilliseconds;
                    Look(leader, party, now, interval);
                    Decide(leader, party, bound, leash, defensive, now);
                }
                else if (party.Pick != null && !StillGood(leader, party.Pick, leash))
                    party.Pick = null;
                return party.Held ? null : party.Pick;
            }
        }

        /// <summary>The group noticed <paramref name="target"/> in its last look (#664 step 3b: it sees a pet's owner).</summary>
        public static bool Knows(GamePlayer leader, GameLiving target)
        {
            if (leader == null || target == null || !Parties.TryGetValue(leader, out Party party)) return false;
            lock (party) return party.Known.Contains(target) || party.Ready.Contains(target);
        }

        /// <summary>
        /// #664 step 3b: the group's focus went to <paramref name="owner"/>, whose pet hit one of the group (COMPANION_RVR_ENGAGE
        /// call=owner why=pet, change-only with the group's other calls).
        /// </summary>
        public static void NotePetOwner(GamePlayer leader, GameLiving owner, bool defensive)
        {
            if (leader == null || owner == null) return;
            Party party = Parties.GetOrCreateValue(leader);
            lock (party)
            {
                if (!Logs("owner", owner, party.LastCall, party.LastLogged)) return;
                party.LastCall = "owner";
                party.LastLogged = owner;
                if (!Log.IsInfoEnabled) return;
                int size = leader.Group?.MemberCount ?? 1;
                int fromPlayer = owner.CurrentRegionID == leader.CurrentRegionID ? (int)leader.GetDistanceTo(owner) : -1;
                int rank = owner is GameBot bot && bot.CharacterClass != null ? Rank(RvrRoles.For((eCharacterClass)bot.CharacterClass.ID)) : 2;
                Log.Info($"COMPANION_RVR_ENGAGE leader=\"{leader.Name}\" call=owner target=\"{owner.Name}\" kind=bot " +
                         $"rank={rank} fromPlayer={fromPlayer} stance={(defensive ? "defensive" : "aggressive")} size={size} " +
                         $"known={party.Known.Count} odds=- bar=- why=pet region={leader.CurrentRegionID}");
            }
        }

        /// <summary>The group's pick as it stands (null while none, or while it holds off a losing fight).</summary>
        public static GameLiving CurrentPick(GamePlayer leader)
        {
            if (leader == null || !Parties.TryGetValue(leader, out Party party)) return null;
            lock (party) return party.Held ? null : party.Pick;
        }

        /// <summary>The group holds off a fight it would clearly lose (its last look's size-up said so).</summary>
        public static bool Holding(GamePlayer leader)
        {
            if (leader == null || !Parties.TryGetValue(leader, out Party party)) return false;
            lock (party) return party.Held;
        }

        /// <summary>Forget the group's pick and memory (the player changed stance or left).</summary>
        public static void Reset(GamePlayer player)
        {
            if (player != null) Parties.Remove(player);
        }

        private static bool StillGood(GamePlayer leader, GameLiving target, int leash) =>
            Alive(leader, target) && leader.IsWithinRadius(target, leash);

        private static bool Alive(GamePlayer leader, GameLiving target) =>
            target.IsAlive && target.ObjectState == GameObject.eObjectState.Active &&
            target.CurrentRegionID == leader.CurrentRegionID && CompanionPvpEngagement.Enemy(leader, target);

        /// <summary>The bot, its pet and its owner bot: who "me" is for /hold's self-defence.</summary>
        internal static bool HitsUs(GameBot bot, GameLiving actor, GameLiving target)
        {
            if (target == null) return false;
            GameLiving pet = bot.ControlledBrain?.Body;
            return Hits(target, actor) || actor != bot && Hits(target, bot) || pet != null && pet != actor && Hits(target, pet);
        }

        /// <summary>#846: <paramref name="enemy"/> is hitting <paramref name="victim"/> (<see cref="Hits"/>), for the camp's gate.</summary>
        internal static bool HitsLiving(GameLiving enemy, GameLiving victim) => enemy != null && Hits(enemy, victim);

        /// <summary><paramref name="enemy"/> is hitting <paramref name="victim"/>: it just hit the victim (<see cref="NoteHit"/>),
        /// it is among the victim's attackers, or it has the victim targeted and is attacking or casting.</summary>
        private static bool Hits(GameLiving enemy, GameLiving victim) =>
            victim != null && enemy.IsAlive &&
            (JustHit(enemy, victim) ||
             victim.attackComponent?.AttackerTracker?.ContainsAttacker(enemy) == true ||
             enemy.TargetObject == victim && (enemy.IsAttacking || enemy.IsCasting));

        /// <summary>How long a hit noted by <see cref="NoteHit"/> counts as "hitting" without the attacker tracker.</summary>
        public const long JustHitMilliseconds = 2_000;

        private sealed class HitNote
        {
            public GameLiving Attacker;
            public long Tick;
        }

        private static readonly ConditionalWeakTable<GameLiving, HitNote> LastHits = new();

        /// <summary>
        /// A bot or a bot's pet was hit (GameBot/GameNPC.OnAttackedByEnemy, before the brain hears of it). The attacker tracker
        /// only learns of a spell hit after the brain has decided on aggro (GameLiving.OnAttackedByEnemy), so /hold's
        /// self-defence reads this note: the first bolt, a DoT tick or a finished cast is answered at once.
        /// </summary>
        public static void NoteHit(GameLiving victim, AttackData ad)
        {
            GameLiving attacker = ad?.Attacker;
            if (victim == null || attacker == null || attacker == victim || !ad.IsHit || !ad.CausesCombat || OwnerBot(victim) == null) return;
            HitNote note = LastHits.GetOrCreateValue(victim);
            lock (note)
            {
                note.Attacker = attacker;
                note.Tick = GameLoop.GameLoopTime;
            }
        }

        private static bool JustHit(GameLiving enemy, GameLiving victim)
        {
            if (!LastHits.TryGetValue(victim, out HitNote note)) return false;
            lock (note)
                return note.Attacker == enemy && GameLoop.GameLoopTime - note.Tick <= JustHitMilliseconds;
        }

        /// <summary>
        /// <paramref name="target"/> is hitting someone of the player's group near him (the player, a bot, a pet of
        /// theirs), or hit one lately (CompanionPvpEngagement.Threatens).
        /// </summary>
        public static bool HittingGroup(GamePlayer leader, GameLiving target)
        {
            if (leader?.Group == null || target == null) return false;
            if (CompanionPvpEngagement.Threatens(leader, target)) return true;
            foreach (GameLiving member in leader.Group.GetMembersInTheGroup())
            {
                if (member == null || member.CurrentRegionID != leader.CurrentRegionID) continue;
                if (Hits(target, member) || member.ControlledBrain?.Body is GameLiving pet && Hits(target, pet)) return true;
            }
            return false;
        }

        /// <summary>Someone of the player's group near him is fighting an enemy-realm foe: attacking or casting at one, or
        /// hit by one (so a new pick is not an opening, <see cref="Opening"/>).</summary>
        public static bool InEnemyFight(GamePlayer leader)
        {
            if (leader?.Group == null) return false;
            foreach (GameLiving member in leader.Group.GetMembersInTheGroup())
            {
                if (member == null || !member.IsAlive || member.CurrentRegionID != leader.CurrentRegionID ||
                    !leader.IsWithinRadius(member, BotBrain.GROUP_DEFENSE_ASSIST_RADIUS))
                    continue;
                if ((member.IsAttacking || member.IsCasting) && member.TargetObject is GameLiving target &&
                    CompanionPvpEngagement.Enemy(leader, target) && target.IsAlive)
                    return true;
                ICollection<GameLiving> attackers = member.attackComponent?.AttackerTracker?.Attackers;
                if (attackers != null)
                    foreach (GameLiving attacker in attackers)
                        if (attacker != null && attacker.IsAlive && CompanionPvpEngagement.Enemy(leader, attacker))
                            return true;
            }
            return false;
        }

        /// <summary>The bot (a pet's owner bot, or the bot itself) whose group rules govern <paramref name="actor"/>.</summary>
        private static GameBot OwnerBot(GameLiving actor)
        {
            for (int depth = 0; depth < 8 && actor != null; depth++)
            {
                if (actor is GameBot bot) return bot;
                actor = (actor as GameNPC)?.Brain is IControlledBrain controlled ? controlled.Owner : null;
            }
            return null;
        }

        /// <summary>The player whose group's /hold or leash governs <paramref name="actor"/> (a bot of his group or its
        /// pet), or null: not in a player's group, or neither /hold nor a #663 place applies.</summary>
        public static GamePlayer Restricting(GameLiving actor)
        {
            GameBot bot = OwnerBot(actor);
            GamePlayer leader = bot == null ? null : GroupLeader(bot);
            return leader != null && (CompanionEngagementMode.PlayerHolding(leader) || Applies(leader)) ? leader : null;
        }

        /// <summary>
        /// Step 2's per-bot gate (<see cref="MayFight(bool, bool, bool, bool, int, int, bool, bool)"/>): /hold, then the
        /// drop leash. True for anything these rules don't cover (a bot outside a player's group, PvE, monsters).
        /// </summary>
        public static bool MayFight(GameLiving actor, GameLiving target)
        {
            if (target == null) return true;
            GameBot bot = OwnerBot(actor);
            GamePlayer leader = bot == null ? null : GroupLeader(bot);
            if (leader == null) return true;
            // A friend (a groupmate a healer targets, a realm guard or merchant) is never what these rules are about.
            if (target.Realm != eRealm.None && target.Realm == bot.Realm) return true;
            if (CompanionEngagementMode.PlayerHolding(leader))
                return MayFight(true, HitsUs(bot, actor, target), false, false, 0, 0, false, false);
            if (!Applies(leader)) return true;
            // #664 step 3b (owner decision 126C): another class's pet is fought only by the bot it hits and the tank peeling it.
            // Ahead of the enemy check: a Theurgist's pets and an Animist's turrets are not registered with their owner
            // (CompanionPvpEngagement.Character refuses them), so CompanionRvrPets resolves their owner through the pet brain.
            if (CompanionRvrPets.Kind(target) == CompanionPetKind.Other && CompanionRvrPets.EnemyPet(leader, target) &&
                !CompanionRvrPets.MayFight(CompanionPetKind.Other, HitsUs(bot, actor, target), CompanionRvrPets.Peels(bot, target),
                    PlayerLedPullCoordinator.FindLeaderTarget(leader) == target || PlayerGroupOrders.Ordered(leader, target)))
                return false;
            if (!CompanionPvpEngagement.Enemy(leader, target)) return true;
            // #533 step 1: the chase leash every RvR bot uses (anchor, time limit, enemy guards).
            if (ChaseStop(bot, actor, leader, target, GameLoop.GameLoopTime) != RvrChaseStop.None) return false;
            int leash = Leash(CompanionEngagementMode.PlayerDefensive(leader));
            int fromPlayer = target.CurrentRegionID == leader.CurrentRegionID ? leader.GetDistanceTo(target) : int.MaxValue;
            if (fromPlayer <= leash) return true;
            return MayFight(false, HitsUs(bot, actor, target), true, true, fromPlayer, leash,
                PlayerLedPullCoordinator.FindLeaderTarget(leader) == target || PlayerGroupOrders.Ordered(leader, target),
                HittingGroup(leader, target));
        }

        private sealed class Chase
        {
            public RvrChaseClock Clock;
            public GameLiving GaveUp;
            public long GaveUpUntil;
            public RvrChaseStop Why;
        }

        private static readonly ConditionalWeakTable<GameBot, Chase> Chases = new();

        /// <summary>
        /// #533 step 1: a bot of the player's group after a fleeing enemy-realm foe stops by the same rule as a gamebot
        /// (<see cref="RvrChaseLeash"/>): past its leash (<see cref="Leash"/>) from its anchor (the group's healers near the
        /// player, else the player), past an Average chase's time limit, or within reach of an enemy keep's guards. The
        /// player's own target and an enemy hitting the group are never given up. A chase given up stays given up for
        /// <see cref="BotBrain.RvrChaseGiveUpMilliseconds"/> unless the foe turns on the group. None: it may go on.
        /// </summary>
        public static RvrChaseStop ChaseStop(GameBot bot, GameLiving actor, GamePlayer leader, GameLiving target, long now)
        {
            if (bot == null || leader == null || target == null || !target.IsAlive || target.CurrentRegionID != bot.CurrentRegionID ||
                bot.CurrentRegionID != leader.CurrentRegionID)
                return RvrChaseStop.None;
            Chase chase = Chases.GetOrCreateValue(bot);
            RvrChaseStop stop;
            lock (chase)
            {
                if (ReferenceEquals(chase.GaveUp, target) && now < chase.GaveUpUntil)
                    return Exempt(bot, actor, leader, target) ? RvrChaseStop.None : chase.Why;
                // The clock follows the bot's own target only: the gate is also asked about aggro candidates, which must
                // not restart it.
                if (!ReferenceEquals(bot.TargetObject, target))
                    return RvrChaseStop.None;
                var (anchor, anchorKind) = CompanionAnchor(leader, bot);
                double botFrom = RvrChaseLeash.Distance(anchor, bot.X, bot.Y);
                double targetFrom = RvrChaseLeash.Distance(anchor, target.X, target.Y);
                chase.Clock = RvrChaseLeash.Tick(chase.Clock, RvrPartyKey.TargetKey(target), botFrom, targetFrom, target.IsMoving, now);
                if (!RvrChaseLeash.Outbound(botFrom, targetFrom))
                    return RvrChaseStop.None;
                long chased = chase.Clock.ChaseMilliseconds(now);
                int leash = Leash(CompanionEngagementMode.PlayerDefensive(leader));
                // The keep lookup only on a running chase: a wall defender standing and fighting is no chase.
                (double botToKeep, double targetToKeep) = chased > 0
                    ? BotBrain.NearestEnemyKeeps(bot, bot.X, bot.Y, target.X, target.Y)
                    : (double.MaxValue, double.MaxValue);
                stop = RvrChaseLeash.Decide(botFrom, targetFrom, leash, false, chased, CompanionChaseLimitMilliseconds,
                    botToKeep, targetToKeep);
                if (stop == RvrChaseStop.None || Exempt(bot, actor, leader, target))
                    return RvrChaseStop.None;
                chase.GaveUp = target;
                chase.GaveUpUntil = now + BotBrain.RvrChaseGiveUpMilliseconds;
                chase.Why = stop;
                chase.Clock = default;
                // One row per give-up: a bot gives a target up at most once per RvrChaseGiveUpMilliseconds.
                if (Log.IsInfoEnabled)
                    Log.Info($"RVR_CHASE who=companion group=\"{leader.Name}\" bot=\"{bot.Name}\" target=\"{target.Name}\" " +
                             $"why={RvrChaseLeash.Word(stop)} anchor={RvrChaseLeash.Word(anchorKind)} " +
                             $"fromGroup={(int)botFrom} targetFromGroup={(int)targetFrom} leash={leash} " +
                             $"chaseS={chased / 1000.0:0.0} limitS={CompanionChaseLimitMilliseconds / 1000.0:0.0} " +
                             $"keep={(int)Math.Min(Math.Min(botToKeep, targetToKeep), int.MaxValue)} boldness=0.00 skill=Average");
            }
            // The group lets its pick go too, so the next look does not send the bot straight back after it.
            if (Parties.TryGetValue(leader, out Party party))
                lock (party)
                    if (party.Pick == target)
                    {
                        Drop(leader, party, "chase-" + RvrChaseLeash.Word(stop), CompanionEngagementMode.PlayerDefensive(leader));
                        party.Pick = null;
                    }
            return stop;
        }

        /// <summary>A companion's chase time limit: an Average gamebot's, not bold.</summary>
        public static long CompanionChaseLimitMilliseconds => RvrChaseLeash.TimeLimitMilliseconds(RvrSkillTier.Average, 0);

        /// <summary>Never given up as a chase (<see cref="RvrChaseLeash.CompanionNeverDrops"/>).</summary>
        private static bool Exempt(GameBot bot, GameLiving actor, GamePlayer leader, GameLiving target) =>
            RvrChaseLeash.CompanionNeverDrops(hitsUs: HitsUs(bot, actor, target),
                playersTarget: PlayerLedPullCoordinator.FindLeaderTarget(leader) == target,
                ordered: PlayerGroupOrders.Ordered(leader, target),
                hittingGroup: HittingGroup(leader, target));

        /// <summary>
        /// A companion's chase anchor: the centre of the living healers of the player's group near him (the chaser left
        /// out), else the player himself.
        /// </summary>
        public static (System.Numerics.Vector3 Point, RvrChaseAnchorKind Kind) CompanionAnchor(GamePlayer leader, GameLiving chaser)
        {
            var healers = new List<RvrCombatant>(4);
            if (leader.Group != null)
                foreach (GameLiving member in leader.Group.GetMembersInTheGroup())
                {
                    if (member == null || member == chaser || !member.IsAlive || member.CurrentRegionID != leader.CurrentRegionID ||
                        !leader.IsWithinRadius(member, BotBrain.GROUP_DEFENSE_ASSIST_RADIUS))
                        continue;
                    int classId = member is GamePlayer player ? player.CharacterClass?.ID ?? 0 :
                        member is GameBot memberBot ? memberBot.CharacterClass?.ID ?? 0 : 0;
                    if (RvrRoles.For((eCharacterClass)classId) == RvrRole.Healer)
                        healers.Add(new RvrCombatant { Role = RvrRole.Healer, X = member.X, Y = member.Y, Z = member.Z });
                }
            System.Numerics.Vector3? centre = RvrChaseLeash.HealerCentre(healers);
            return centre.HasValue ? (centre.Value, RvrChaseAnchorKind.Healers)
                : (new System.Numerics.Vector3(leader.X, leader.Y, leader.Z), RvrChaseAnchorKind.Player);
        }

        /// <summary>
        /// #664 step 3a: the enemy-realm bots and pets the tank's peel reads, with no new area search: what the group's
        /// perception memory knows (its last look), the group's threat memory (CompanionPvpEngagement.AddThreats), the
        /// group's pick, and the attackers and targets of the player's group members and their pets. Only enemies alive in
        /// the player's region (CompanionPvpEngagement.Enemy: enemy gamebots and their pets).
        /// </summary>
        public static List<GameLiving> PeelEnemies(GamePlayer leader)
        {
            var found = new HashSet<GameLiving>();
            if (leader?.Group == null) return new List<GameLiving>();
            if (Parties.TryGetValue(leader, out Party party))
                lock (party)
                {
                    foreach (GameLiving known in party.Known) found.Add(known);
                    if (party.Pick != null) found.Add(party.Pick);
                }
            CompanionPvpEngagement.AddThreats(leader, found);
            foreach (GameLiving member in leader.Group.GetMembersInTheGroup())
            {
                if (member == null || member.CurrentRegionID != leader.CurrentRegionID) continue;
                AddFighters(member, found);
                if (member.ControlledBrain?.Body is GameLiving pet) AddFighters(pet, found);
            }
            var enemies = new List<GameLiving>(found.Count);
            foreach (GameLiving enemy in found)
                if (enemy != null && enemy.IsAlive && enemy.ObjectState == GameObject.eObjectState.Active &&
                    enemy.CurrentRegionID == leader.CurrentRegionID &&
                    (CompanionPvpEngagement.Enemy(leader, enemy) || CompanionRvrPets.UnregisteredEnemyPet(leader, enemy)))
                    enemies.Add(enemy); // #664 step 3b: a Theurgist's pet or an Animist's turret on a member is peeled too
            return enemies;
        }

        private static void AddFighters(GameLiving member, HashSet<GameLiving> found)
        {
            if (member.TargetObject is GameLiving target) found.Add(target);
            ICollection<GameLiving> attackers = member.attackComponent?.AttackerTracker?.Attackers;
            if (attackers != null)
                foreach (GameLiving attacker in attackers)
                    if (attacker != null) found.Add(attacker);
        }

        /// <summary>
        /// #667: the size-up for an attack the player orders (the group's line, as an opening): the player and his group
        /// near him against the enemy bots near <paramref name="target"/>. Only for the warning (owner answer 5: obey, but
        /// warn); the group goes in whatever it says.
        /// </summary>
        public static RvrSightDecision SizeUpAgainst(GamePlayer leader, GameLiving target)
        {
            if (leader?.Group == null || target == null || !AutonomousWorldBotController.IsBattleground(leader)) return default;
            var known = new List<GameLiving>();
            foreach (GameNPC npc in target.GetNPCsInRadius((ushort)RvrSightSizeUp.AllyRadius))
                if (npc is GameBot && npc.IsAlive && CompanionPvpEngagement.Enemy(leader, npc) && !npc.IsStealthed)
                    known.Add(npc);
            if (target is GameBot && !known.Contains(target) && CompanionPvpEngagement.Enemy(leader, target))
                known.Add(target);
            return known.Count == 0 ? default : SizeUp(Facts(leader, known));
        }

        /// <summary>Who looks: the player and his bots near him, alive, in his region.</summary>
        private static List<GameLiving> Lookers(GamePlayer leader)
        {
            var lookers = new List<GameLiving>(8) { leader };
            foreach (GameLiving member in leader.Group.GetMembersInTheGroup())
                if (member is GameBot bot && bot.IsAlive && bot.ObjectState == GameObject.eObjectState.Active &&
                    bot.CurrentRegionID == leader.CurrentRegionID && GroupLeader(bot) == leader &&
                    leader.IsWithinRadius(bot, BotBrain.GROUP_DEFENSE_ASSIST_RADIUS))
                    lookers.Add(bot);
            return lookers;
        }

        private static void Look(GamePlayer leader, Party party, long now, double interval)
        {
            party.Ready.Clear();
            party.Known.Clear();
            RvrBotAwareness awareness = AutonomousRvrPerception.ParseAwareness(Properties.RVR_BOT_AWARENESS);
            RvrAwarenessProfile profile = AutonomousRvrPerception.Profile(awareness);
            List<GameLiving> lookers = Lookers(leader);
            int radius = Math.Min(profile.OuterRange, BotBrain.GROUP_DEFENSE_ASSIST_RADIUS + profile.AlwaysNoticeRadius);
            Func<int> reaction = () => AutonomousRvrPerception.ReactionDelayMilliseconds(leader.Level, null, Roll(), profile);
            var groups = new Dictionary<long, (List<GameLiving> Targets, List<RvrPartyMember> Members)>();
            // The attack rules from a bot's seat, as the /raid scan asks them (SelectRoamer).
            GameLiving attacker = lookers.OfType<GameBot>().FirstOrDefault() ?? (GameLiving)leader;
            foreach (GameNPC npc in leader.GetNPCsInRadius((ushort)radius))
            {
                if (!CompanionPvpEngagement.Enemy(leader, npc) || !npc.IsAlive || npc.ObjectState != GameObject.eObjectState.Active ||
                    npc.CurrentRegionID != leader.CurrentRegionID || !GameServer.ServerRules.IsAllowedToAttack(attacker, npc, true))
                    continue;
                long key = RvrPartyKey.TargetKey(npc);
                if (npc.IsStealthed)
                {
                    // The close-range rule only, from the nearest bot that sees it (a call about a stealther is never shared:
                    // only who noticed it can see it, so the group engages only through that bot's eyes).
                    GameBot near = lookers.OfType<GameBot>().Where(bot => bot.IsWithinRadius(npc, RvrStealthNotice.MaxRange))
                        .OrderBy(bot => bot.GetDistanceTo(npc)).FirstOrDefault();
                    if (near == null || !BotSiegeRuntime.Visible(near, npc)) continue;
                    double chance = RvrStealthNotice.ChancePerScan(
                        AutonomousWorldBotController.StealthSighting(near, npc, lineOfSight: true), awareness, interval);
                    RvrScanOutcome outcome = AutonomousRvrPerception.ScanStealthed(party.Memory, 0, key, now, chance, Roll(), reaction);
                    if (outcome.Result is RvrScanResult.Engage || outcome.Result is RvrScanResult.Noticed && outcome.DelayMilliseconds <= 0)
                        party.Ready.Add(npc);
                    if (outcome.Result is RvrScanResult.Engage or RvrScanResult.Noticed or RvrScanResult.Reacting)
                        party.Known.Add(npc);
                    continue;
                }
                // The nearest of the group that has it in line of sight sees it (spotting by groupmates).
                GameLiving eyes = null;
                foreach (GameLiving looker in lookers.OrderBy(l => l.GetDistanceTo(npc)).Take(LookersPerEnemy))
                {
                    if (looker.GetDistanceTo(npc) > profile.OuterRange) break;
                    if (BotSiegeRuntime.Visible(looker, npc)) { eyes = looker; break; }
                }
                if (eyes == null) continue;
                long partyKey = RvrPartyKey.Of(npc);
                if (!groups.TryGetValue(partyKey, out var entry))
                    groups[partyKey] = entry = (new List<GameLiving>(2), new List<RvrPartyMember>(2));
                entry.Targets.Add(npc);
                entry.Members.Add(new RvrPartyMember(key, new RvrSighting(eyes.GetDistanceTo(npc), npc.InCombat, npc.IsCasting,
                    npc.Group?.MemberCount ?? 1, eyes.IsObjectInFront(npc, AutonomousRvrPerception.FacingConeDegrees), !npc.IsMoving),
                    npc.X, npc.Y, npc.Z));
            }
            var results = new List<RvrMemberOutcome>();
            foreach (KeyValuePair<long, (List<GameLiving> Targets, List<RvrPartyMember> Members)> pair in groups)
            {
                var entry = pair.Value;
                results.Clear();
                AutonomousRvrPerception.ScanParty(party.Memory, party.Observers, 0, (int)leader.Realm, pair.Key, entry.Members, now,
                    profile, interval, Roll(), reaction, mayAnswerCall: true, results);
                for (int i = 0; i < results.Count; i++)
                {
                    RvrMemberOutcome outcome = results[i];
                    if (outcome.Result is RvrScanResult.Engage || outcome.Result is RvrScanResult.Noticed && outcome.DelayMilliseconds <= 0)
                        party.Ready.Add(entry.Targets[i]);
                    if (outcome.Result is RvrScanResult.Engage or RvrScanResult.Noticed or RvrScanResult.Reacting)
                        party.Known.Add(entry.Targets[i]);
                }
            }
        }

        /// <summary>What the group's pick knows of <paramref name="target"/> (its kill-order rank, hold, health, distance from the
        /// player). Public for the tests that pin #664 step 3b's rank of a Necromancer's pet.</summary>
        public static CompanionRvrCandidate Candidate(GamePlayer leader, GameLiving target, bool ready)
        {
            GameLiving owner = CompanionPvpEngagement.Character(target);
            RvrRole ownerRole = owner is GameBot bot && bot.CharacterClass != null
                ? RvrRoles.For((eCharacterClass)bot.CharacterClass.ID) : RvrRole.Unknown;
            // #664 step 3b: a Necromancer's pet is the necro (his caster's rank); another pet ranks as a pet.
            RvrRole role = owner != target ? CompanionRvrPets.PickRole(CompanionRvrPets.Kind(target), ownerRole) : ownerRole;
            return new CompanionRvrCandidate(Rank(role), ready, BotBrain.IsBreakablyControlled(target),
                target.HealthPercent, (int)leader.GetDistanceTo(target));
        }

        private static void Decide(GamePlayer leader, Party party, int bound, int leash, bool defensive, long now)
        {
            // Step 2: past the leash the pick is let go (the bots let go of it too: MayFight).
            if (party.Pick != null && !StillGood(leader, party.Pick, leash))
            {
                if (Alive(leader, party.Pick))
                    Drop(leader, party, "leash", defensive);
                party.Pick = null;
            }
            // Never an enemy in a safe or bind area or under hostile guards (review of e0027909): the guards would join.
            var targets = new List<GameLiving>(party.Ready.Count + 1);
            // #664 step 3b (126C): the group never takes another class's pet as its own pick (only the bot it hits and the
            // peeling tank fight one); a Necromancer's pet it does.
            foreach (GameLiving target in party.Ready)
                if (CompanionRvrPets.GroupTakes(CompanionRvrPets.Kind(target)) &&
                    MayOpenOn(InSafeArea(target), UnderHostileGuards(leader, target)))
                    targets.Add(target);
            if (party.Pick != null)
            {
                bool seen = targets.Contains(party.Pick);
                if (seen)
                    party.PickSeenAt = now;
                // Step 2 (review of #765): a pick out of sight for a look or two is kept, not dropped and opened again.
                else if (!party.Pick.IsStealthed && KeepsOutOfSight(false, now, party.PickSeenAt) &&
                         MayOpenOn(InSafeArea(party.Pick), UnderHostileGuards(leader, party.Pick)))
                    targets.Add(party.Pick);
                else
                {
                    // Seen (or still remembered) but now under hostile guards or in a safe area: logged as its own reason.
                    bool barred = !MayOpenOn(InSafeArea(party.Pick), UnderHostileGuards(leader, party.Pick));
                    Drop(leader, party, barred ? "guards" : "sight", defensive);
                    party.Pick = null;
                }
            }
            var candidates = new List<CompanionRvrCandidate>(targets.Count);
            foreach (GameLiving target in targets)
                candidates.Add(Candidate(leader, target, true));
            int current = party.Pick == null ? -1 : targets.IndexOf(party.Pick);
            // Opening a fight (no pick and nobody fighting): a held enemy is never taken (review of e0027909: mez and run),
            // and the fight is sized up first. Mid-fight a held enemy is taken only when it is the last one left.
            bool opening = Opening(party.Pick != null, InEnemyFight(leader));
            int chosen = Pick(candidates, bound, current, opening: opening, leash: leash);
            GameLiving pick = chosen >= 0 ? targets[chosen] : null;
            if (pick == null)
            {
                party.Pick = null;
                party.Held = false;
                return;
            }
            if (pick != party.Pick)
                party.PickSeenAt = now;
            // Opening a fight: size it up. A group already fighting goes on.
            RvrSightDecision decision = default;
            bool sized = opening;
            if (sized)
            {
                decision = SizeUp(Facts(leader, party.Known));
                party.Held = decision.Call == RvrSightCall.BackOff;
                if (party.Held)
                {
                    Note(leader, party, "hold", pick, candidates[chosen], decision, defensive);
                    return;
                }
            }
            bool changed = party.Pick != pick;
            party.Pick = pick;
            party.Held = false;
            if (changed)
                Note(leader, party, "engage", pick, candidates[chosen], decision, defensive, sized);
        }

        /// <summary>
        /// #664 step 3b: the group may turn on <paramref name="target"/> (a pet's owner) by the rule its own pick obeys
        /// (<see cref="MayOpenOn"/>): not in a safe or bind area, not under guards hostile to the player.
        /// </summary>
        public static bool MayGoFor(GamePlayer leader, GameLiving target) =>
            leader != null && target != null && MayOpenOn(InSafeArea(target), UnderHostileGuards(leader, target));

        /// <summary>The enemy stands in a safe or bind area (as the autonomous scan's IsSafeArea).</summary>
        private static bool InSafeArea(GameLiving target) => AutonomousWorldBotController.IsSafeArea(target);

        /// <summary>A live keep or tower guard of a realm hostile to the player covers the enemy (GuardCover of its aggro range).</summary>
        private static bool UnderHostileGuards(GamePlayer leader, GameLiving target)
        {
            foreach (GameNPC npc in target.GetNPCsInRadius((ushort)MaxGuardCover))
                if (npc is GameKeepGuard guard && guard.IsAlive && guard.ObjectState == GameObject.eObjectState.Active &&
                    guard.Realm != leader.Realm && guard.Realm != eRealm.None &&
                    target.IsWithinRadius(guard, GuardCover((guard.Brain as IOldAggressiveBrain)?.AggroRange ?? 0)))
                    return true;
            return false;
        }

        /// <summary>The size-up facts: the player and his group within RvrSightSizeUp.AllyRadius against the enemy people the group has noticed.</summary>
        private static RvrSightFacts Facts(GamePlayer leader, List<GameLiving> known)
        {
            int allies = 1, levels = leader.Level;
            foreach (GameLiving member in leader.Group.GetMembersInTheGroup())
                if (member != leader && member.IsAlive && member.CurrentRegionID == leader.CurrentRegionID &&
                    leader.IsWithinRadius(member, RvrSightSizeUp.AllyRadius))
                {
                    allies++;
                    levels += member.Level;
                }
            int enemies = 0, healers = 0, enemyLevels = 0, top = 0;
            foreach (GameLiving enemy in known)
            {
                if (enemy is not GameBot bot) continue; // people only, as #662 counts them
                enemies++;
                enemyLevels += bot.Level;
                top = Math.Max(top, bot.Level);
                if (bot.CharacterClass != null && RvrRoles.For((eCharacterClass)bot.CharacterClass.ID) == RvrRole.Healer) healers++;
            }
            return new RvrSightFacts
            {
                OwnLevel = leader.Level,
                Allies = allies,
                Fighters = allies,
                AllyAverageLevel = levels / allies,
                Enemies = enemies,
                EnemyHealers = healers,
                EnemyAverageLevel = enemies > 0 ? enemyLevels / enemies : 0,
                EnemyTopLevel = top,
            };
        }

        /// <summary>The group let its pick go (step 2): <paramref name="why"/> is leash (past the leash), sight (out of
        /// sight longer than the memory) or guards (it stepped under hostile guards or into a safe area).</summary>
        private static void Drop(GamePlayer leader, Party party, string why, bool defensive)
        {
            GameLiving target = party.Pick;
            if (target == null || !Logs("drop", target, party.LastCall, party.LastLogged)) return;
            party.LastCall = "drop";
            party.LastLogged = target;
            if (!Log.IsInfoEnabled) return;
            int size = leader.Group?.MemberCount ?? 1;
            string kind = CompanionPvpEngagement.Character(target) == target ? "bot" : "pet";
            int fromPlayer = target.CurrentRegionID == leader.CurrentRegionID ? (int)leader.GetDistanceTo(target) : -1;
            // The player's group engaged an enemy on its own in RvR, held off a fight it would clearly lose, or let its pick go (#664).
            Log.Info($"COMPANION_RVR_ENGAGE leader=\"{leader.Name}\" call=drop target=\"{target.Name}\" kind={kind} " +
                     $"rank=- fromPlayer={fromPlayer} stance={(defensive ? "defensive" : "aggressive")} size={size} " +
                     $"known={party.Known.Count} odds=- bar=- why={why} region={leader.CurrentRegionID}");
        }

        private static void Note(GamePlayer leader, Party party, string call, GameLiving target, in CompanionRvrCandidate candidate,
            in RvrSightDecision decision, bool defensive, bool sized = true)
        {
            if (!Logs(call, target, party.LastCall, party.LastLogged)) return;
            party.LastCall = call;
            party.LastLogged = target;
            if (!Log.IsInfoEnabled) return;
            int size = leader.Group?.MemberCount ?? 1;
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            string odds = sized ? decision.Odds.ToString("0.##", invariant) : "-";
            string bar = sized ? decision.Line.ToString("0.##", invariant) : "-";
            string why = sized ? decision.Reason : "switch";
            string kind = CompanionPvpEngagement.Character(target) == target ? "bot" : "pet";
            string stance = defensive ? "defensive" : "aggressive";
            // The player's group engaged an enemy on its own in RvR, held off a fight it would clearly lose, or let its pick go (#664).
            Log.Info($"COMPANION_RVR_ENGAGE leader=\"{leader.Name}\" call={call} target=\"{target.Name}\" kind={kind} " +
                     $"rank={candidate.Rank} fromPlayer={candidate.FromPlayer} stance={stance} size={size} " +
                     $"known={party.Known.Count} odds={odds} bar={bar} why={why} region={leader.CurrentRegionID}");
        }
    }
}
