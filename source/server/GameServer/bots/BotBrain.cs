using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Numerics;
using System.Reflection;
using DOL.Database;
using DOL.Events;
using DOL.GS;
using DOL.GS.Effects;
using DOL.GS.PacketHandler;
using DOL.GS.RealmAbilities;
using DOL.GS.SkillHandler;
using DOL.GS.Spells;
using DOL.GS.Styles;
using DOL.Logging;

namespace DOL.AI.Brain
{
    public partial class BotBrain : ABrain, IOldAggressiveBrain, IControlledBrain
    {
        private static readonly Logger log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

        public GameBot BotBody => Body as GameBot;
        private long _nextPoisonSupplyTick;

        #region IControlledBrain Implementation

        public GameLiving Owner => BotBody?.Owner;

        public eWalkState WalkState { get; protected set; } = eWalkState.Follow;

        public eAggressionState AggressionState { get; set; } = eAggressionState.Defensive;

        public bool IsMainPet { get; set; } = true;

        public virtual void Attack(GameObject target)
        {
            if (AggressionState == eAggressionState.Passive)
                AggressionState = eAggressionState.Defensive;

            if (target is GameLiving livingTarget && livingTarget != Body.TargetObject)
            {
                AddToAggroList(livingTarget, 1);
                FSM.SetCurrentState(eFSMStateType.AGGRO);
                // An attack/pull order changes the next decision target. It
                // must not cancel a legal cast already in flight; repeated
                // assist or pet-related orders otherwise make list casters
                // interrupt themselves forever.
                AttackMostWanted();
            }
        }

        public virtual void Disengage()
        {
            _orderedPullTarget = null;
            _returnToFormationAfterPull = false;
            ClearAggroList();
            FSM.SetCurrentState(eFSMStateType.FOLLOW);
        }

        public virtual void CheckAggressionStateOnPlayerOrder()
        {
            // Bots use their own AI logic, aggression state is managed by FSM
        }

        public virtual void Follow(GameObject target)
        {
            WalkState = eWalkState.Follow;
            if (target != null)
                Body.Follow(target, BotManager.FOLLOW_DISTANCE, BotManager.MAX_FOLLOW_DISTANCE);
        }

        public virtual void FollowOwner()
        {
            Follow(BotBody?.Owner);
        }

        public virtual void Stay()
        {
            WalkState = eWalkState.Stay;
            Body.StopMoving();
            FSM.SetCurrentState(eFSMStateType.IDLE);
        }

        public virtual void ComeHere()
        {
            if (BotBody?.Owner != null)
            {
                WalkState = eWalkState.ComeHere;
                Body.StopFollowing();
                Body.PathTo(BotBody.Owner, Body.MaxSpeed);
            }
        }

        public virtual void Goto(GameObject target)
        {
            if (target != null)
            {
                WalkState = eWalkState.GoTarget;
                Body.StopFollowing();
                Body.PathTo(target, Body.MaxSpeed);
            }
        }

        public virtual void UpdatePetWindow()
        {
            // Bots don't use pet windows - this is for player-controlled pets
        }

        public virtual GamePlayer GetPlayerOwner()
        {
            return BotBody?.Owner;
        }

        public virtual GameNPC GetNPCOwner()
        {
            return null; // Bots are always owned by players
        }

        public virtual GameLiving GetLivingOwner()
        {
            return BotBody?.Owner;
        }

        public virtual void SetAggressionState(eAggressionState state)
        {
            AggressionState = state;
        }

        #endregion

        #region IOldAggressiveBrain

        public int AggroLevel { get; set; } = 100;
        public int AggroRange { get; set; } = 3600;

        #endregion

        #region Aggro List

        private GameLiving _recentDirectAttacker;
        private long _recentDirectAttackTick;

        /// <summary>Forgets a recent attacker and the controller's remembered monsters that have left the world (see <see cref="GameLiving.ForgetDeparted"/>).</summary>
        public void ForgetDeparted()
        {
            if (GameLiving.HasDeparted(_recentDirectAttacker))
                _recentDirectAttacker = null;
            ForgetDepartedAggro();
            _autonomousWorldController?.ForgetDeparted();
            ForgetLeftTargets(GameLoop.GameLoopTime);
        }

        /// <summary>
        /// #865 (rc.3 gcroot, 2026-11-29: 4 of 6 traced deleted bots were held by a live brain's buff lapses): drops this
        /// brain's buff lapse decisions about deleted targets (a bot that logged out comes back as a new object, as does a
        /// resummoned pet) and the finished ones, and the finished or departed entries of its crowd control and rez retry
        /// maps. A finished entry reads the same as none, and a departed key is dropped by each map's own pass anyway, so
        /// nothing the bot decides changes. Called by <see cref="ForgetDeparted"/> (the departed sweep, game loop thread).
        /// </summary>
        public int ForgetLeftTargets(long now)
        {
            int dropped = BuffLapses.Forget(now, IsDeleted);
            dropped += DropFinishedOrDeparted(_bardPveMezRetryUntil, now);
            dropped += DropFinishedOrDeparted(_pveAddControlRetryUntil, now);
            dropped += DropFinishedOrDeparted(_shamanPveRootRetryUntil, now);
            if (_rezSkipped.Count > 0)
                foreach (GamePlayer stale in _rezSkipped.Where(pair => pair.Value < now).Select(pair => pair.Key).ToArray())
                    dropped += _rezSkipped.Remove(stale) ? 1 : 0;
            return dropped;
        }

        /// <summary>
        /// #865: a deleted bot's brain lets go of every other object it remembers (its buff lapses, its retry maps, its
        /// aggro list), so a deleted copy something still holds can't keep the bots and pets it buffed alive in turn. The
        /// returning bot is a new GameBot with a new brain; its bonds, items and state come from its saved rows. Called by
        /// <see cref="GameBot.Delete"/> after the bot left the world.
        /// </summary>
        public void ReleaseAfterDelete()
        {
            BuffLapses.Clear();
            _bardPveMezRetryUntil.Clear();
            _pveAddControlRetryUntil.Clear();
            _shamanPveRootRetryUntil.Clear();
            _rezSkipped.Clear();
            _recentDirectAttacker = null;
            ClearAggroList();
        }

        private static bool IsDeleted(GameLiving living) => living?.ObjectState == GameObject.eObjectState.Deleted;

        private static int DropFinishedOrDeparted(Dictionary<GameLiving, long> retryUntil, long now)
        {
            if (retryUntil.Count == 0)
                return 0;
            GameLiving[] drop = retryUntil.Where(pair => now >= pair.Value || GameLiving.HasDeparted(pair.Key))
                .Select(pair => pair.Key).ToArray();
            foreach (GameLiving key in drop)
                retryUntil.Remove(key);
            return drop.Length;
        }

        public const int MAX_AGGRO_DISTANCE = 3600;
        public const int MAX_AGGRO_LIST_DISTANCE = 6000;
        private const int EFFECTIVE_AGGRO_AMOUNT_CALCULATION_DISTANCE_THRESHOLD = 500;

        protected ConcurrentDictionary<GameLiving, AggroAmount> AggroList { get; private set; } = new();
        protected List<(GameLiving, long)> OrderedAggroList { get; private set; } = [];
        public GameLiving LastHighestThreatInAttackRange { get; private set; }

        public class AggroAmount(long @base = 0)
        {
            public long Base { get; set; } = @base;
            public long Effective { get; set; }
        }

        public virtual bool HasAggro => !AggroList.IsEmpty;

        /// <summary>True when the bot is already casting this very spell on this very target, which must be left to finish.
        /// The same spell picked for someone else (an emergency heal on another member) still replaces it.</summary>
        public static bool IsAlreadyCastingSpell(bool isCasting, int? currentSpellId, int spellId, object currentTarget, object target) =>
            isCasting && currentSpellId == spellId && currentTarget != null && ReferenceEquals(currentTarget, target);

        private GameLiving _committedDungeonPull;
        private long _committedDungeonPullUntil;

        public void CommitDungeonPull(GameLiving target)
        {
            if (BotBody?.IsAutonomousWorldBot != true || BotBody.IsPlayerLedGroup ||
                Body.CurrentZone?.IsDungeon != true || target?.IsAlive != true)
                return;
            // Native combat's six-second idle timeout is shorter than travel
            // plus a first cast. Give a deliberately selected corridor pull a
            // bounded approach window; ordinary aggro and watchdogs still own
            // real combat, deaths and genuinely unreachable targets.
            _committedDungeonPull = target;
            _committedDungeonPullUntil = GameLoop.GameLoopTime + 30_000;
        }

        public static bool RetainCommittedDungeonPull(bool alive, bool sameRegion, bool inAggro,
            long now, long until) => alive && sameRegion && inAggro && now < until;

        // Read once: ClearAggroList can null the field between a check and a use (NullReferenceException in
        // BotState_Aggro.Think, 2026-10-27, docs/LOG-ERROR-BACKLOG.md).
        private bool HasCommittedDungeonPull => _committedDungeonPull is { } pull &&
            RetainCommittedDungeonPull(pull.IsAlive, pull.CurrentRegion == Body.CurrentRegion,
                AggroList.ContainsKey(pull), GameLoop.GameLoopTime, _committedDungeonPullUntil);

        public virtual void AddToAggroList(GameLiving living, long aggroAmount)
        {
            if (Body.IsConfused || !Body.IsAlive || living == null)
                return;

            ForceAddToAggroList(living, aggroAmount);
        }

        // A player cannot target an NPC flagged CANTTARGET, so a bot does not fight one either. Run 27 (2026-10-19): Galladoria's
        // Corrupt Primal of Fire leaves short-lived "trail of fire" patches (untargetable, 99% resists, gone in 6 s) that burn
        // whoever stands in them; 145 raiders by the Magical Earthmender were swinging at them and 2 at the Earthmender.
        public static bool IsUntargetable(GameLiving living) => living is GameNPC { Flags: var flags } && (flags & GameNPC.eFlags.CANTTARGET) != 0;

        /// <summary>Untargetable for this bot: as <see cref="IsUntargetable"/>, except a boss meant to be finished by spells for an
        /// offensive caster (EpicEncounterTactics.FinishedBySpells: Lich Lord Sanguis's last 5%).</summary>
        public bool IsUntargetableForMe(GameLiving living) => IsUntargetable(living) &&
            !EpicEncounterTactics.MayFinishUntargetable(BotBody, living);

        public void ForceAddToAggroList(GameLiving living, long aggroAmount)
        {
            if (IsUntargetableForMe(living)) return;
            if (MorganaQuestHelp.IsMorgana(living)) return;   // #611: bots never attack Morgana, whatever her flags
            if (!CompanionEngagementMode.Allows(Body, living)) return;
            if (_autonomousWorldController?.IgnoresAggro(living, BotBody) == true) return;
            if (CompanionRaidSiege.Ignores(Body as GameBot, living)) return;
            if (living is DOL.GS.Keeps.GuardLord { ShieldedFromBots: true }) return;
            if (aggroAmount > 0)
            {
                foreach (ProtectECSGameEffect protect in living.effectListComponent.GetAbilityEffects().Where(e => e.EffectType is eEffect.Protect))
                {
                    if (protect.Target != living)
                        continue;

                    GameLiving protectSource = protect.Source;

                    if (protectSource.IsIncapacitated || protectSource.IsSitting)
                        continue;

                    if (!living.IsWithinRadius(protectSource, ProtectAbilityHandler.PROTECT_DISTANCE))
                        continue;

                    int abilityLevel = protectSource.GetAbilityLevel(Abilities.Protect);
                    long protectAmount = (long)(abilityLevel * 0.1 * aggroAmount);

                    if (protectAmount > 0)
                    {
                        aggroAmount -= protectAmount;

                        if (protectSource is GamePlayer playerProtectSource)
                        {
                            playerProtectSource.Out.SendMessage(
                                $"You absorb {protectAmount} aggro from {living.GetName(0, false)} for {Body.GetName(0, false)}!",
                                eChatType.CT_System, eChatLoc.CL_SystemWindow);
                        }

                        AggroList.AddOrUpdate(protectSource, Add, Update, protectAmount);
                    }
                }
            }

            AggroList.AddOrUpdate(living, Add, Update, aggroAmount);

            if (living is IGamePlayer player)
            {
                if (player.Group != null)
                {
                    foreach (GamePlayer playerInGroup in player.Group.GetPlayersInTheGroup())
                    {
                        if (playerInGroup != living)
                            AggroList.TryAdd((GameLiving)playerInGroup, new());
                    }
                }
            }

            static AggroAmount Add(GameLiving key, long arg)
            {
                return new(Math.Max(0, arg));
            }

            static AggroAmount Update(GameLiving key, AggroAmount oldValue, long arg)
            {
                oldValue.Base = Math.Max(0, oldValue.Base + arg);
                return oldValue;
            }
        }

        public virtual void RemoveFromAggroList(GameLiving living)
        {
            AggroList.TryRemove(living, out _);
        }

        /// <summary>Removes every aggro entry <paramref name="drop"/> says to drop; how many went.</summary>
        public int RemoveFromAggroListWhere(Func<GameLiving, bool> drop)
        {
            int removed = 0;
            foreach (GameLiving held in AggroList.Keys)
                if (drop(held) && AggroList.TryRemove(held, out _))
                    removed++;
            if (removed > 0)
                lock (((ICollection)OrderedAggroList).SyncRoot)
                    OrderedAggroList.RemoveAll(entry => !AggroList.ContainsKey(entry.Item1));
            return removed;
        }

        private void ForgetDepartedAggro()
        {
            bool removed = false;
            foreach (GameLiving held in AggroList.Keys)
                if (GameLiving.HasDeparted(held))
                    removed |= AggroList.TryRemove(held, out _);
            if (removed)
                lock (((ICollection)OrderedAggroList).SyncRoot)
                    OrderedAggroList.RemoveAll(entry => GameLiving.HasDeparted(entry.Item1));
        }

        public long GetBaseAggroAmount(GameLiving living)
        {
            return AggroList.TryGetValue(living, out AggroAmount aggroAmount) ? aggroAmount.Base : 0;
        }

        public virtual void ClearAggroList()
        {
            _committedDungeonPull = null;
            _committedDungeonPullUntil = 0;
            AggroList.Clear();

            lock (((ICollection)OrderedAggroList).SyncRoot)
            {
                OrderedAggroList.Clear();
            }

            LastHighestThreatInAttackRange = null;
        }

        protected virtual bool ShouldBeRemovedFromAggroList(GameLiving living)
        {
            return !living.IsAlive ||
                   IsUntargetableForMe(living) ||
                   living.ObjectState != GameObject.eObjectState.Active ||
                   living.CurrentRegion != Body.CurrentRegion ||
                   !Body.IsWithinRadius(living, MAX_AGGRO_LIST_DISTANCE) ||
                   (!GameServer.ServerRules.IsAllowedToAttack(Body, living, true) && !living.effectListComponent.ContainsEffectForEffectType(eEffect.Shade));
        }

        protected virtual bool ShouldBeIgnoredFromAggroList(GameLiving living)
        {
            return living.effectListComponent.ContainsEffectForEffectType(eEffect.Shade);
        }

        /// <summary>
        /// Whether a threat of <paramref name="effective"/> (object <paramref name="objectId"/>) beats the best so far. The aggro
        /// list is a ConcurrentDictionary keyed by GameLiving and enumerates in hash-code order, which differs from run to run,
        /// so two equal threats used to be picked by chance (batch 8: Scenario 8's two runs of one seed parted when A03Mercenary
        /// took M05Healer once and M06Healer the next). The rule is unchanged: higher threat wins, and a tie goes to the lower
        /// object id. No sort, no allocation. Pure.
        /// </summary>
        public static bool BeatsThreat(long effective, int objectId, long bestEffective, int bestObjectId) =>
            effective > bestEffective || effective == bestEffective && objectId < bestObjectId;

        private static int IdOf(GameLiving living) => living?.ObjectID ?? int.MaxValue;

        /// <summary>The aggro entry with the lowest object id (null when empty): the fallback pick, the same every run.</summary>
        private GameLiving LowestIdAggro()
        {
            GameLiving lowest = null;
            foreach (var pair in AggroList)
                if (pair.Key != null && (lowest == null || pair.Key.ObjectID < lowest.ObjectID))
                    lowest = pair.Key;
            return lowest;
        }

        protected virtual GameLiving CleanUpAggroListAndGetHighestModifiedThreat()
        {
            FollowGonePetsToOwners();   // #867: a dead pet's owner is the next pick, in this same turn
            OrderedAggroList.Clear();

            int attackRange = Body.attackComponent.AttackRange;
            GameLiving highestThreat = null;
            KeyValuePair<GameLiving, AggroAmount> currentTarget = default;
            long highestEffectiveAggro = -1;
            long highestEffectiveAggroInAttackRange = -1;
            GameLiving inRangeThreat = null;

            // A mesmerized or rooted monster waits while anything else is in the fight (BotBrain.CrowdControlRespect).
            bool uncontrolledAvailable = false;
            // The monster the player is mesmerizing, stunning or rooting is left alone even before the spell lands.
            GameLiving leaderHeld = PlayerLedPullCoordinator.LeaderControlTarget(AssistedPlayer);
            foreach (GameLiving candidate in AggroList.Keys)
            {
                if (candidate is { IsAlive: true } && !ShouldBeIgnoredFromAggroList(candidate) && !IsBreakablyControlled(candidate))
                {
                    uncontrolledAvailable = true;
                    break;
                }
            }
            // #568 C1: a groupmate's (or the assisted player's) fight counts too, so the mezzed add is not the only choice.
            if (!uncontrolledAvailable && !AggroList.IsEmpty)
                uncontrolledAvailable = UncontrolledFightRule(false, GroupFightsUncontrolled());

            foreach (var pair in AggroList)
            {
                GameLiving living = pair.Key;

                if (ShouldBeRemovedFromAggroList(living))
                {
                    AggroList.TryRemove(living, out _);
                    continue;
                }

                if (ShouldBeIgnoredFromAggroList(living))
                    continue;

                if (PassOverControlled(IsBreakablyControlled(living), uncontrolledAvailable) ||
                    living == leaderHeld)
                    continue;

                if (Body.TargetObject == living)
                    currentTarget = pair;

                AggroAmount aggroAmount = pair.Value;
                double distance = Body.GetDistanceTo(living);
                aggroAmount.Effective = distance > EFFECTIVE_AGGRO_AMOUNT_CALCULATION_DISTANCE_THRESHOLD ?
                                        (long)Math.Ceiling(aggroAmount.Base * (EFFECTIVE_AGGRO_AMOUNT_CALCULATION_DISTANCE_THRESHOLD / distance)) :
                                        aggroAmount.Base;

                // Higher threat wins as before; a tie goes to the lower object id (BeatsThreat), whatever the list's order.
                if (distance <= attackRange &&
                    BeatsThreat(aggroAmount.Effective, living.ObjectID, highestEffectiveAggroInAttackRange, IdOf(inRangeThreat)))
                {
                    highestEffectiveAggroInAttackRange = aggroAmount.Effective;
                    inRangeThreat = living;
                    LastHighestThreatInAttackRange = living;
                }

                if (BeatsThreat(aggroAmount.Effective, living.ObjectID, highestEffectiveAggro, IdOf(highestThreat)))
                {
                    highestEffectiveAggro = aggroAmount.Effective;
                    highestThreat = living;
                }
            }

            if (highestThreat != null)
            {
                if (currentTarget.Key != null && currentTarget.Key != highestThreat && currentTarget.Value.Effective >= highestEffectiveAggro)
                    highestThreat = currentTarget.Key;
            }
            else
            {
                return LowestIdAggro()?.ControlledBrain?.Body;
            }

            return highestThreat;
        }

        protected virtual GameLiving CalculateNextAttackTarget()
        {
            return CleanUpAggroListAndGetHighestModifiedThreat();
        }

        public virtual bool CanAggroTarget(GameLiving target)
        {
            if (MorganaQuestHelp.IsMorgana(target)) return false;   // #611: never a pull, an assist or a defense
            if (!CompanionEngagementMode.Allows(Body, target)) return false;
            if (!GameServer.ServerRules.IsAllowedToAttack(Body, target, true))
                return false;

            GameLiving realTarget = target;

            if (realTarget is GameNPC npcTarget
                && npcTarget.Brain is IControlledBrain npcTargetBrain
                && npcTargetBrain.GetLivingOwner() is GameLiving livingOwner)
            {
                realTarget = livingOwner;
            }

            if (realTarget is IGamePlayer && realTarget.Realm != Body.Realm)
                return true;

            // An enemy keep's doors and walls are fought whatever their con (owner 2026-10-29: companions would not help
            // the player break a battleground keep's door).
            if (realTarget is DOL.GS.Keeps.GameKeepDoor or DOL.GS.Keeps.GameKeepComponent && realTarget.Realm != Body.Realm)
                return true;

            // Evaluate the monster from the character's perspective, not the
            // reverse. The native NPC check rejected purple pulls because the
            // character was grey to the monster. Camp selection owns difficulty;
            // this shared execution gate only excludes non-XP grey monsters.
            // The one exception is the human leader's own fight: a companion in the player's group joins the monster the
            // player is attacking whatever its con (owner's PC, build b1b6846, 2026-11-18: hired Armsman Pannax, level 5,
            // stood idle while his player killed level 1-2 "headless dead" and "urchin quib" in Isle of Glass, grey to him).
            if (Body.IsObjectGreyCon(realTarget) && !JoinsLeaderFight(target))
                return false;

            return AggroLevel > 0;
        }

        /// <summary>A bot in a human player's group whose leader (or the leader's pet) is fighting this very target.</summary>
        private bool JoinsLeaderFight(GameLiving target) =>
            target != null && BotBody?.IsPlayerLedGroup == true &&
            PlayerLedPullCoordinator.FindLeaderTarget(AssistedPlayer) == target;

        /// <summary>
        /// Retaliation is not a new XP pull. A grey creature that actually hit
        /// the bot (or is already fighting its pet) must still be defendable.
        /// Keep proactive camp/pull selection on CanAggroTarget, while this
        /// narrower gate checks only live attack legality.
        /// </summary>
        private bool CanDefendAgainst(GameLiving target) =>
            target?.IsAlive == true &&
            CompanionEngagementMode.Allows(Body, target) &&
            target.ObjectState == GameObject.eObjectState.Active &&
            target.CurrentRegion == Body.CurrentRegion &&
            GameServer.ServerRules.IsAllowedToAttack(Body, target, true);

        public virtual void OnAttackedByEnemy(AttackData ad)
        {
            CompanionPvpEngagement.RecordThreat(BotBody, Body, ad);
            AutonomousWorldBotController.NoteRvrHit(BotBody, ad?.Attacker); // #529: a hit makes the attacker a contact (autonomous gamebots in RvR only)
            if (!Body.IsAlive || Body.ObjectState != GameObject.eObjectState.Active || FSM.GetCurrentState() == FSM.GetState(eFSMStateType.PASSIVE))
                return;

            if (ad.GeneratesAggro)
            {
                NoteRvrFire(ad); // Bots as people WP2: an area effect the bot may have to step out of (BotBrain.RvrPositioning)
                if (BotBody?.IsRecoveryResting == true)
                    BotBody.WakeRecoveryRest();
                ConvertDamageToAggroAmount(ad.Attacker, Math.Max(1, ad.Damage + ad.CriticalDamage));
                // An autonomous gamebot reacts to a player-shaped attacker like a person (BotIncomingFireReaction): an
                // area hit from a distance is threat but no personal call, and entering combat draws a reaction delay.
                BotIncomingFireKind fire = BotIncomingFireReaction.KindOf(BotBody, ad);
                if (ad.Attacker?.IsAlive == true && ad.Attacker != Body && BotIncomingFireReaction.IsPersonalCall(fire))
                {
                    _recentDirectAttacker = ad.Attacker;
                    _recentDirectAttackTick = GameLoop.GameLoopTime;
                }
                // A remote efficient bot may otherwise spend its one immediate
                // wake-up merely changing IDLE/FOLLOW to AGGRO, then wait for a
                // second background planning interval before retaliating. Enter
                // combat here, exactly as StandardMobBrain does when aggro is
                // added, so the first woken pulse executes the combat state.
                if (ShouldEnterAggroStateAfterDirectAttack(
                        HasAggro,
                        FSM.GetCurrentState() == FSM.GetState(eFSMStateType.AGGRO)))
                    EnterAggroFromIncomingFire(fire, ad.Attacker);

                // Damage is an event, so wake combat immediately without
                // increasing the ordinary idle/travel AI cadence.
                NextThinkTick = GameLoop.GameLoopTime;
                WakeForAdd(ad.Attacker, Body);   // an add on this bot is looked at now, not at the next 1 s check
            }
        }

        public static bool ShouldEnterAggroStateAfterDirectAttack(bool hasAggro, bool alreadyInAggroState) =>
            hasAggro && !alreadyInAggroState;

        protected virtual void ConvertDamageToAggroAmount(GameLiving attacker, int damage)
        {
            if (attacker is GameNPC NpcAttacker && NpcAttacker.Brain is ControlledMobBrain controlledBrain)
            {
                damage = controlledBrain.ModifyDamageWithTaunt(damage);

                int aggroForOwner = (int)(damage * 0.15);

                if (aggroForOwner == 0)
                {
                    AddToAggroList(controlledBrain.Owner, 1);
                    AddToAggroList(NpcAttacker, Math.Max(2, damage));
                }
                else
                {
                    AddToAggroList(controlledBrain.Owner, aggroForOwner);
                    AddToAggroList(NpcAttacker, damage - aggroForOwner);
                }
            }
            else
                AddToAggroList(attacker, damage);
        }

        public const int GROUP_DEFENSE_ASSIST_RADIUS = 2000;

        public static GameLiving GroupMemberForCombat(GameLiving living)
        {
            if (living is GamePlayer or GameBot) return living;
            // Only the actual main pet of a player/bot. Never walk through a
            // companion's Owner and accidentally attribute its pet to the human.
            if (living is GameNPC { Brain: ControlledMobBrain { Owner: GameLiving owner } } &&
                owner is GamePlayer or GameBot && owner.ControlledBrain?.Body == living)
                return owner;
            return living;
        }

        /// <summary>
        /// Wakes only nearby members of the victim's exact group. Being close by
        /// is never sufficient on its own, so solo bots and unrelated groups do
        /// not chain-aggro from another character's fight.
        /// </summary>
        public static void NotifyNearbyGroupBots(GameLiving victim, AttackData ad)
        {
            GameLiving groupMember = GroupMemberForCombat(victim);
            // Attached sub-pets also enlist their human-led raid in PvP. The
            // existing autonomous and PvE membership rules stay unchanged.
            GameLiving pvpMember = CompanionPvpEngagement.Character(victim);
            GamePlayer pvpLeader = pvpMember as GamePlayer ?? CompanionPvpEngagement.Leader(pvpMember);
            bool companionSubPet = pvpMember != groupMember && CompanionPvpEngagement.Enemy(pvpLeader, ad?.Attacker);
            if (companionSubPet) groupMember = pvpMember;
            Group group = groupMember?.Group;
            if (group == null || ad?.Attacker is not GameLiving attacker ||
                !attacker.IsAlive || !group.IsInTheGroup(groupMember))
                return;

            // Record the encounter synchronously so even a very short roadside
            // fight pauses autonomous travel for whole-party recovery afterward.
            AutonomousBotGroupCoordinator.MarkCombatObserved(group);
            // A groupmate dropping low wakes the group's healers at once.
            WakeHealersIfLow(group, victim, ad);

            foreach (GameLiving member in group.GetMembersInTheGroup())
            {
                if (member == victim || member is not GameBot bot ||
                    companionSubPet && CompanionPvpEngagement.Leader(bot) != pvpLeader ||
                    bot.Group != group || !group.IsInTheGroup(bot) ||
                    !bot.IsAlive || bot.ObjectState != GameObject.eObjectState.Active ||
                    bot.CurrentRegionID != victim.CurrentRegionID ||
                    !bot.IsWithinRadius(victim, GROUP_DEFENSE_ASSIST_RADIUS) ||
                    bot.Brain is not BotBrain brain)
                    continue;

                brain.OnGroupMemberAttacked(victim, ad);
                brain.WakeForAdd(attacker, victim);   // an add joined the fight
            }
            if (groupMember is GameBot raidVictim)
                foreach (GameLiving member in AutonomousRealmRaid.ClaimNearbyDefenseBroadcast(raidVictim, GameLoop.GameLoopTime))
                    if (member is GameBot helper && helper.Group != group && helper.IsAlive && helper.ObjectState == GameObject.eObjectState.Active && !helper.IsOnStableMasterRoute &&
                        helper.CurrentRegionID == victim.CurrentRegionID && helper.IsWithinRadius(victim, GROUP_DEFENSE_ASSIST_RADIUS) &&
                        helper.Brain is BotBrain helperBrain)
                        helperBrain.OnGroupMemberAttacked(victim, ad);
        }

        public void OnGroupMemberAttacked(GameLiving victim, AttackData ad)
        {
            Group group = Body?.Group;
            GameLiving groupMember = GroupMemberForCombat(victim);
            if (CompanionPvpEngagement.RecordThreat(BotBody, victim, ad))
                groupMember = CompanionPvpEngagement.Character(victim);
            bool sisterParty = groupMember is GameBot other && other.Group != group &&
                AutonomousRealmRaid.SameExpedition(BotBody, other);
            if (group == null || groupMember == null || (!sisterParty && (groupMember.Group != group || !group.IsInTheGroup(groupMember))) ||
                !group.IsInTheGroup(Body) ||
                groupMember.CurrentRegionID != Body.CurrentRegionID ||
                victim.CurrentRegionID != Body.CurrentRegionID ||
                !Body.IsWithinRadius(victim, GROUP_DEFENSE_ASSIST_RADIUS) ||
                ad?.Attacker is not GameLiving attacker || !attacker.IsAlive ||
                !GameServer.ServerRules.IsAllowedToAttack(Body, attacker, true))
                return;
            if (sisterParty && (BotBody.IsOnStableMasterRoute || Body.CurrentZone == null || Body.CurrentZone != attacker.CurrentZone ||
                !PathfindingProvider.Instance.HasLineOfSight(Body.CurrentZone, new(Body.X,Body.Y,Body.Z),
                    new(attacker.X,attacker.Y,attacker.Z),PathfindingProvider.Instance.DefaultFilters))) return;

            switch (ad.AttackResult)
            {
                case eAttackResult.Blocked:
                case eAttackResult.Evaded:
                case eAttackResult.Fumbled:
                case eAttackResult.HitStyle:
                case eAttackResult.HitUnstyled:
                case eAttackResult.Missed:
                case eAttackResult.Parried:
                    PlayerLedPullCoordinator.OnGroupThreat(groupMember);
                    AutonomousDefensivePull.OnThreat(groupMember, attacker);
                    if (sisterParty) AutonomousDefensivePull.OnThreat(BotBody, attacker);
                    AddToAggroList(attacker, attacker.EffectiveLevel + ad.Damage + ad.CriticalDamage);
                    break;
            }

            if (HasAggro)
            {
                if (sisterParty) AutonomousBotGroupCoordinator.MarkCombatObserved(group);
                // Like a direct hit, a nearby group-defense event must wake a
                // resting bot now, not wait for its next idle planning turn.
                // Membership/range/attack legality were checked above.
                if (BotBody?.IsRecoveryResting == true)
                    BotBody.WakeRecoveryRest();
                NextThinkTick = GameLoop.GameLoopTime;
                EnterAggroFromIncomingFire(
                    BotIncomingFireReaction.MateKindOf(BotBody, attacker, BotIncomingFireReaction.IsAreaEffect(ad)), attacker);
            }
        }

        #endregion

        #region Brain Core

        private bool _healerClass;

        /// <summary>The bot heals as its party's healer: a healing class (GameBot.IsHealerClass), or a Bard holding a bot
        /// party's Healer slot (#567 B7, BardHealerSlot).</summary>
        public bool IsHealer
        {
            get => _healerClass || HealerSlotGroup != null && BardHealerSlot.Holds(HealerSlotGroup, Body?.Group);
            set => _healerClass = value;
        }

        /// <summary>The bot party whose Healer slot this Bard holds (#567 B7); null for everyone else.</summary>
        public Group HealerSlotGroup { get; set; }
        public bool AlreadyCheckedHeals;
        private long _nextPriorityTauntTick;
        private long _nextDeployablePetTick;
        private long _nextCombatProgressTick;
        private long _nextMaintenanceBuffTick;
        private long _nextSongTwistTick;
        private bool _companionPerformerBuffBatch;
        private long _lastPerformerFollowTick = long.MinValue;
        private long _nextInstrumentKitCheck;
        private long _nextNecromancerCommandTick;
        private int _activeTwistedSongId;
        private long _songHoldUntil, _songMovingSince, _songStoppedSince;   // holding one song (owner 2026-10-30)
        private bool _songTraveling;
        private readonly Dictionary<int, SpellLine> _knownSpellLines = new();
        private GamePlayer _subscribedAssistedPlayer;
        private GameLiving _orderedPullTarget;
        private bool _returnToFormationAfterPull;
        private GamePlayer _activityTrackedLeader;
        private int _leaderLastX;
        private int _leaderLastY;
        private int _leaderLastZ;
        private long _leaderLastActiveTick;
        private long _temporaryCompanionLastActionTick;
        private bool _ambientWanderMovement;
        private DateTime _lastIdleRoleplayUtc = DateTime.MinValue;
        private long _nextAmbientChatCheckTick;
        private long _nextExchangeCheckTick;
        private long _nextMerchantServiceTick;
        private long _pendingExchangeListTick;
        // A listing deferred because the database writer was busy is retried this soon (ms).
        private const int ExchangeWriteRetryMs = 1_000;
        private DbInventoryItem _pendingExchangeItem;
        private int _pendingExchangePrice;
        private AutonomousWorldBotController _autonomousWorldController;

        /// <summary>A GM's /jump moved this gamebot: the trip its controller planned from the old spot is dropped
        /// (<see cref="AutonomousWorldBotController.ForgetTripAfterGmMove"/>). Nothing when it has no controller yet.</summary>
        internal void ForgetAutonomousTrip() => _autonomousWorldController?.ForgetTripAfterGmMove(BotBody);
        private long _nextFidelityCheckTick;
        private long _nextNaturalMobWakeTick;
        private eAutonomousFidelity _cachedFidelity = eAutonomousFidelity.Efficient;
        public GamePlayer AssistedPlayer => BotBody?.PlayerGroupLeader ?? BotBody?.Owner;
        public override int ThinkInterval { get; set; } = 500;

        private const int LEADER_IDLE_WANDER_DELAY_MS = 30_000;
        private const int IDLE_WANDER_CYCLE_MS = 12_000;

        public BotBrain() : base()
        {
            FSM = new FSM();
            FSM.Add(new BotState_Idle(this));
            FSM.Add(new BotState_Follow(this));
            FSM.Add(new BotState_Aggro(this));
            FSM.Add(new BotState_Passive(this));
            FSM.SetCurrentState(eFSMStateType.IDLE);
        }

        public override bool Start()
        {
            if (!base.Start())
                return false;

            // Track the current player leader for formation and group defense.
            RebindAssistedPlayer();

            return true;
        }

        public override bool Stop()
        {
            // Unregister from owner attack events
            if (_subscribedAssistedPlayer != null)
                GameEventMgr.RemoveHandler(_subscribedAssistedPlayer, GameLivingEvent.AttackedByEnemy, new DOLEventHandler(OnOwnerAttacked));
            _subscribedAssistedPlayer = null;

            eFSMStateType? before = FSM?.GetCurrentState()?.StateType;
            bool stopped = base.Stop();
            // ABrain.Stop sets WAKING_UP, which a bot brain has no state for, so the FSM is left with none. Remember the
            // state for the next Think (a state from an earlier stop is kept when this one finds none: two stops in a row).
            if (FSM?.GetCurrentState() == null)
                _stateBeforeStop = before is eFSMStateType.WAKING_UP or null ? _stateBeforeStop : before;

            if (stopped)
            {
                ClearAggroList();
                return true;
            }

            return false;
        }

        /// <summary>
        /// The FSM state this brain had when it was last stopped. GameObject.MoveTo stops and restarts the brain, so every
        /// bot moved through a keep door or teleported came out with no state: FSM.Think did nothing and a bot in a
        /// player's group, a /spawn helper or a bot-led party stood frozen until it was attacked, ordered or invited
        /// again. The next Think puts the bot back in a state.
        /// </summary>
        private eFSMStateType? _stateBeforeStop;

        /// <summary>
        /// Pure rule: the state a bot brain resumes in after a stop and restart that left its FSM with no state. Its aggro
        /// list was cleared by the stop, so a fight resumes as following its leader (the follow state re-enters a fight the
        /// leader is still in). A bot told to stay stays; passive stays passive; with no live leader, idle (the state every
        /// bot brain starts in, and the one an autonomous gamebot's own controller drives from).
        /// </summary>
        public static eFSMStateType ResumeStateAfterRestart(eFSMStateType before, bool hasLiveLeader, bool toldToStay)
        {
            if (before == eFSMStateType.PASSIVE)
                return eFSMStateType.PASSIVE;
            if (toldToStay || !hasLiveLeader)
                return eFSMStateType.IDLE;
            return before is eFSMStateType.FOLLOW or eFSMStateType.AGGRO ? eFSMStateType.FOLLOW : eFSMStateType.IDLE;
        }

        /// <summary>From Think: a brain restarted with no FSM state gets one back.</summary>
        private void ResumeStateAfterRestart()
        {
            if (_stateBeforeStop is not eFSMStateType before)
                return;
            if (FSM.GetCurrentState() != null)
            {
                _stateBeforeStop = null;
                return;
            }
            _stateBeforeStop = null;
            FSM.SetCurrentState(ResumeStateAfterRestart(before, AssistedPlayer?.IsAlive == true, WalkState == eWalkState.Stay));
        }

        /// <summary>
        /// Called when the bot's owner is attacked by an enemy.
        /// Adds the attacker to the aggro list and transitions to AGGRO state.
        /// </summary>
        /// <param name="ad">The attack data</param>
        public virtual void OnOwnerAttacked(AttackData ad)
        {
            GamePlayer leader = AssistedPlayer;
            if (leader != null)
                OnGroupMemberAttacked(leader, ad);
        }

        public void RebindAssistedPlayer()
        {
            GamePlayer next = AssistedPlayer;
            if (_subscribedAssistedPlayer == next)
                return;
            if (_subscribedAssistedPlayer != null)
                GameEventMgr.RemoveHandler(_subscribedAssistedPlayer, GameLivingEvent.AttackedByEnemy, new DOLEventHandler(OnOwnerAttacked));
            _subscribedAssistedPlayer = next;
            ResetLeaderActivity(next);
            // GamePlayer.OnAttackedByEnemy performs one group-scoped broadcast.
            // Do not subscribe every bot independently or the same attack would
            // be processed twice by player-led companions.
        }

        public virtual bool OrderPull(GameLiving target)
        {
            if (target == null || !target.IsAlive || !CanAggroTarget(target))
                return false;

            if (BotBody?.IsTemporaryCompanionRestLocked == true)
                return false;

            if (BotPartyRoles.IsSupport(BotBody))
            {
                _orderedPullTarget = null;
                _returnToFormationAfterPull = false;
                ClearAggroList();
                Body.StopAttack();
                Body.TargetObject = null;
                if (!UsesDefensiveOnlyPet)
                    Body.ControlledBrain?.Disengage();
                FSM.SetCurrentState(eFSMStateType.FOLLOW);
                return false;
            }

            _orderedPullTarget = target;
            _returnToFormationAfterPull = BotBody?.IsPlayerLedGroup == true;
            AddToAggroList(target, Math.Max(100, target.EffectiveLevel * 10));
            FSM.SetCurrentState(eFSMStateType.AGGRO);
            AttackMostWanted();
            return true;
        }

        public void AssistPlayerAttack(GameLiving target)
        {
            CompanionEngagementMode.RememberPull(AssistedPlayer, target);
            if (!CompanionEngagementMode.Allows(Body, target)) return;
            if (CompanionPvpEngagement.Enemy(CompanionPvpEngagement.Leader(Body), target))
                BotBody.WakeTemporaryCompanionRest();
            if (BotPartyRoles.IsSupport(BotBody))
            {
                TryCommandCompanionDruidPet(target);
                HoldSupportCombat();
                NextThinkTick = GameLoop.GameLoopTime;
                return;
            }
            if (ActiveOrderedPullTarget != target || !HasAggro)
            {
                if (BotBody.IsRecoveryResting) BotBody.WakeRecoveryRest();
                OrderPull(target);
                NextThinkTick = GameLoop.GameLoopTime;
            }
        }

        public virtual void PrepareForTankPull()
        {
            _orderedPullTarget = null;
            _returnToFormationAfterPull = false;
            ClearAggroList();
            Body.StopAttack();
            Body.StopFollowing();
            Body.TargetObject = null;
            Body.ControlledBrain?.Disengage();
            Body.ControlledBrain?.Follow(Body);
            if (Body.IsCasting && Body.castingComponent?.SpellHandler?.Spell?.IsHarmful == true && !PvpControlInFlight)
                Body.StopCurrentSpellcast();
        }

        public virtual void CancelOrderedPull(GameLiving target)
        {
            if (_orderedPullTarget != target) return;
            _orderedPullTarget = null;
            _returnToFormationAfterPull = false;
            RemoveFromAggroList(target);
            if (!HasAggro)
            {
                Body.StopAttack();
                if (Body.TargetObject == target) Body.TargetObject = null;
                Body.ControlledBrain?.Follow(Body);
                FSM.SetCurrentState(eFSMStateType.FOLLOW);
            }
        }

        internal GameLiving ActiveOrderedPullTarget
        {
            get
            {
                // Read once, as HasCommittedDungeonPull; clear it only if nobody set a new target meanwhile.
                GameLiving target = _orderedPullTarget;
                if (target?.IsAlive == true && target.ObjectState is GameObject.eObjectState.Active && CanAggroTarget(target))
                    return target;

                if (target != null)
                    Interlocked.CompareExchange(ref _orderedPullTarget, null, target);
                return null;
            }
        }

        private bool UsesDefensiveOnlyPet => BotBody?.CharacterClass != null &&
            AutonomousPetSupport.IsDefensiveOnlyPetClass((eCharacterClass)BotBody.CharacterClass.ID, BotBody.Group?.MemberCount > 1);

        // Class role, not pet ownership: includes Runemaster/Wizard as well as
        // summoners. Melee hybrids and archers retain their own combat policy.
        public static bool PrefersSpellRange(ICharacterClass characterClass, bool grouped = false, bool autonomous = false) =>
            characterClass?.ID == (int)eCharacterClass.Minstrel && !grouped && !autonomous ||
            characterClass?.ClassType == eClassType.ListCaster &&
            characterClass.ID != (int)eCharacterClass.Valewalker &&
            characterClass.ID != (int)eCharacterClass.Vampiir &&
            // Shamans melee between their nukes (ShamanBotCombatPolicy).
            characterClass.ID != (int)eCharacterClass.Shaman;

        private bool PrefersCurrentSpellRange() =>
            PrefersSpellRange(BotBody?.CharacterClass, BotBody?.Group?.MemberCount > 1, BotBody?.IsAutonomousWorldBot == true);

        // True when the body already runs the same melee follow NpcStartAttack would
        // issue (its own target, melee weapon, stick distance).
        private bool IsMeleeChasing(GameObject target) =>
            target != null && Body.FollowTarget == target &&
            Body.ActiveWeaponSlot != eActiveWeaponSlot.Distance &&
            Body.movementComponent.MinFollowDistance <= Body.StickMinimumRange;

        private bool UsesMinstrelHybridCombat => BotBody?.IsAutonomousWorldBot == true &&
            BotBody.CharacterClass?.ID == (int)eCharacterClass.Minstrel;

        private bool HoldsExclusiveSupportRole() =>
            BotPartyRoles.IsSupport(BotBody) &&
            ((eCharacterClass?)BotBody?.CharacterClass?.ID != eCharacterClass.Minstrel ||
             RecentDirectAttacker() is not GameLiving attacker ||
             !Body.IsWithinRadius(attacker, Body.MeleeAttackRange + 35));

        private int PlayerLedCasterEngagementRange(GameLiving target)
        {
            if (target == null || BotBody?.IsPlayerLedGroup != true ||
                !PrefersCurrentSpellRange())
                return 0;

            int range = OffensiveApproachRange(target);
            return Math.Max(0, range - 100);
        }

        private bool ApproachPlayerLedPullTarget(GameLiving target)
        {
            int range = PlayerLedCasterEngagementRange(target);
            if (range <= 0 || Body.IsWithinRadius(target, range))
                return false;

            // Walking into range is an intentional combat action; a resting bot
            // ignores follow orders.
            BotBody.WakeRecoveryRest();
            Body.StopAttack();
            if (!UsesDefensiveOnlyPet && LeaderIsFighting(target))
                CommandPetAttack(target);
            else
                Body.ControlledBrain?.Follow(Body);
            (int minDistance, int maxDistance) = PlayerLedApproachFollowDistances(range);
            Body.Follow(target, minDistance, maxDistance);
            return true;
        }

        /// <summary>
        /// Follow distances for walking a caster into range of a player-led
        /// target. The stop distance is just inside spell range. The maximum is
        /// how far away the target may be while we still chase it. It must not
        /// be the spell range: native follow gives up at once when the target
        /// is beyond the maximum, which left casters standing still whenever
        /// the target was more than a few units out of range.
        /// </summary>
        public static (int MinDistance, int MaxDistance) PlayerLedApproachFollowDistances(int engagementRange) =>
            (Math.Clamp(engagementRange - 100, 160, short.MaxValue), MAX_AGGRO_LIST_DISTANCE);

        /// <summary>True when the human leader, or the leader's own pet, is already fighting this target.</summary>
        private bool LeaderIsFighting(GameLiving target) =>
            target != null && PlayerLedPullCoordinator.FindLeaderTarget(AssistedPlayer) == target;

        /// <summary>
        /// The one combat target this bot's pet should have for this decision.
        /// Several owner systems (pull orders, protection, the last attacker,
        /// threat) can name different enemies in the same turn, and each changed
        /// order used to cancel the pet's current cast. The pet therefore keeps
        /// its current, still-valid target, and switches only when:
        /// - the owner has an explicit ordered pull target (a leader/pull
        ///   command), or
        /// - the current target has died, left, become illegal, or been mezzed, or
        /// - the candidate is attacking the owner while the current target is
        ///   attacking neither the owner nor the pet (the pet peels for its owner).
        /// None of these can alternate between two enemies.
        /// </summary>
        public GameLiving ResolvePetCombatTarget(GameLiving candidate)
        {
            if (candidate == null || Body.ControlledBrain is not ControlledMobBrain petBrain)
                return candidate;
            // sh-bosses M2: never at a boss pets cannot hurt; an add instead, or back to its owner (BotBrain.RaidBoss)
            if (PetsDoNoDamageTo(candidate) && (candidate = PetTargetInsteadOfBoss(candidate, petBrain)) == null)
                return null;

            GameLiving current = petBrain.OrderedAttackTarget;
            if (current == null || current == candidate || candidate == ActiveOrderedPullTarget)
                return candidate;
            // ... and a pet already ordered onto such a boss leaves it for the new target
            if (PetsDoNoDamageTo(current))
                return candidate;

            if (!IsValidPetCombatTarget(petBrain.Body, current))
                return candidate;

            bool candidateAttacksOwner = candidate.TargetObject == Body;
            bool currentAttacksOwnerOrPet = current.TargetObject == Body || current.TargetObject == petBrain.Body;
            return candidateAttacksOwner && !currentAttacksOwnerOrPet ? candidate : current;
        }

        public static bool IsValidPetCombatTarget(GameNPC pet, GameLiving target) =>
            pet != null && target?.IsAlive == true &&
            target.ObjectState == GameObject.eObjectState.Active &&
            target.CurrentRegion == pet.CurrentRegion &&
            !target.IsMezzed &&
            pet.IsWithinRadius(target, MAX_AGGRO_LIST_DISTANCE) &&
            CompanionEngagementMode.Allows(pet, target) &&
            GameServer.ServerRules.IsAllowedToAttack(pet, target, true);

        /// <summary>
        /// Druids and Minstrels keep a defensive pet in the bot's own pet logic, and a Druid heals with its target on a
        /// friend, so their pets only defended (owner 2026-10-31: druids send their pet in while healing, as they did
        /// before, and minstrels use their pet aggressively too, solo or grouped). Every turn of a fight the pet goes for
        /// the enemy: the human leader's target, else the bot's own hostile target, else the enemy a groupmate is
        /// attacking, else the bot's worst threat.
        /// </summary>
        private void KeepSupportPetFighting()
        {
            if (BotBody?.CharacterClass?.ID is not ((int)eCharacterClass.Druid or (int)eCharacterClass.Minstrel) ||
                Body.ControlledBrain is not ControlledMobBrain pet ||
                pet.Body?.IsAlive != true || pet.Body.ObjectState != GameObject.eObjectState.Active)
                return;
            GameLiving enemy = AssistedPlayer is GamePlayer ? PlayerLedPullCoordinator.FindLeaderTarget(AssistedPlayer) : null;
            if (enemy == null && (Body.IsAttacking || Body.InCombat || HasAggro) && Body.TargetObject is GameLiving own && own.IsAlive &&
                GameServer.ServerRules.IsAllowedToAttack(Body, own, true))
                enemy = own;
            if (enemy == null && Body.Group != null)
                enemy = Body.Group.GetMembersInTheGroup()
                    .Where(m => m != Body && m.IsAlive && m.IsAttacking && m.CurrentRegion == Body.CurrentRegion)
                    .Select(m => m.TargetObject as GameLiving)
                    .FirstOrDefault(t => t != null && GameServer.ServerRules.IsAllowedToAttack(Body, t, true));
            if (enemy == null && (Body.InCombat || HasAggro))
                enemy = CalculateNextAttackTarget();
            if (enemy != null && IsValidPetCombatTarget(pet.Body, enemy) && GameServer.ServerRules.IsAllowedToAttack(Body, enemy, true))
                CommandPetAttack(enemy);
        }

        /// <summary>Orders the pet onto the resolved target; repeated identical orders are ignored by the pet brain.</summary>
        private void CommandPetAttack(GameLiving candidate)
        {
            GameLiving target = ResolvePetCombatTarget(candidate);
            if (target != null)
                Body.ControlledBrain?.Attack(target);
        }

        private void ResetLeaderActivity(GamePlayer leader)
        {
            _activityTrackedLeader = leader;
            _leaderLastX = leader?.X ?? 0;
            _leaderLastY = leader?.Y ?? 0;
            _leaderLastZ = leader?.Z ?? 0;
            _leaderLastActiveTick = GameLoop.GameLoopTime;
            _temporaryCompanionLastActionTick = GameLoop.GameLoopTime;
        }

        private void ObserveLeaderActivity()
        {
            GamePlayer leader = AssistedPlayer;
            if (leader == null || leader != _activityTrackedLeader)
            {
                ResetLeaderActivity(leader);
                return;
            }

            long dx = leader.X - _leaderLastX;
            long dy = leader.Y - _leaderLastY;
            long dz = leader.Z - _leaderLastZ;
            bool changedPosition = dx * dx + dy * dy + dz * dz >= 64;
            bool activelyPlaying = leader.IsMoving || changedPosition || leader.InCombat || leader.IsAttacking ||
                                   (leader.IsCasting && leader.castingComponent?.SpellHandler?.Spell?.IsHarmful == true);
            if (activelyPlaying)
                _leaderLastActiveTick = GameLoop.GameLoopTime;

            _leaderLastX = leader.X;
            _leaderLastY = leader.Y;
            _leaderLastZ = leader.Z;

            GameBot bot = BotBody;
            bool companionActing = bot?.IsTemporaryGroupHelper == true &&
                ((bot.IsMoving && !CanSettleForCompanionRest(bot, leader)) || bot.InCombat || bot.IsAttacking || HasAggro ||
                 ActiveOrderedPullTarget != null ||
                 (bot.IsCasting || bot.castingComponent?.HasPendingSkillRequests == true) &&
                 !BotSongTwistPolicy.HasMobileSongCast(bot));
            if (companionActing)
                _temporaryCompanionLastActionTick = GameLoop.GameLoopTime;
        }

        internal void MarkTemporaryCompanionRestActivity()
        {
            if (BotBody?.IsTemporaryGroupHelper == true)
                _temporaryCompanionLastActionTick = GameLoop.GameLoopTime;
        }

        private static bool CanSettleForCompanionRest(GameBot bot, GamePlayer leader) =>
            bot != null && BotRestRecovery.CanSettleForRest(
                bot.IsTemporaryGroupHelper, bot.IsAutonomousWorldBot,
                leader?.IsAlive == true && bot.Group == leader.Group &&
                    bot.CurrentRegionID == leader.CurrentRegionID && bot.IsWithinRadius(leader, 350),
                leader?.IsMoving != false,
                BotRestRecovery.HasAnyResourceDeficit(bot.Health, bot.MaxHealth,
                    bot.Mana, bot.MaxMana, bot.Endurance, bot.MaxEndurance));

        private bool CanAmbientWander =>
            BotBody?.IsPlayerLedGroup == true &&
            AssistedPlayer?.IsAlive == true &&
            !BotBody.IsRecoveryResting &&
            !AutonomousRestPolicy.NeedsRecovery(
                Body.HealthPercent,
                Body.ManaPercent,
                Body.EndurancePercent,
                Body.MaxMana > 0) &&
            !AssistedPlayer.IsMoving &&
            !AssistedPlayer.InCombat &&
            !AssistedPlayer.IsAttacking &&
            GameLoop.GameLoopTime - _leaderLastActiveTick >= LEADER_IDLE_WANDER_DELAY_MS;

        public void EnforceCompanionEngagementRange()
        {
            // /defensive's range, and (#664 step 2) /hold and the drop leash for the player's whole group.
            if (!CompanionEngagementMode.Restricts(Body)) return;
            foreach (GameLiving target in AggroList.Keys)
                if (!CompanionEngagementMode.Allows(Body, target)) RemoveFromAggroList(target);
            if (ActiveOrderedPullTarget is GameLiving order && !CompanionEngagementMode.Allows(Body, order))
                CancelOrderedPull(order);
            if (Body.TargetObject is GameLiving current && !CompanionEngagementMode.Allows(Body, current))
            {
                Body.StopAttack();
                Body.StopFollowing();
                if (Body.castingComponent?.SpellHandler?.Spell?.IsHarmful == true) Body.StopCurrentSpellcast();
                Body.TargetObject = null;
            }
        }

        private bool TryMaintainTemporaryCompanionRest()
        {
            GameBot bot = BotBody;
            if (bot?.IsTemporaryGroupHelper != true || bot.IsAutonomousWorldBot || !bot.IsPlayerLedGroup)
                return false;

            GamePlayer leader = AssistedPlayer;
            CabalistRestDiagnostics.Observe(bot, leader);
            // #846: a camped bot rests at the camp, whatever the player does out there.
            bool atCamp = PartyCamp.AtCamp(bot);
            bool atPlayer = atCamp || leader?.IsAlive == true && bot.Group == leader.Group &&
                            leader.CurrentRegionID == bot.CurrentRegionID && bot.IsWithinRadius(leader, 350);
            bool movementBlocksRest = atCamp ? bot.IsMoving : !CanSettleForCompanionRest(bot, leader) && (leader == null || AutonomousRestPolicy.MovementBlocksRest(
                bot.IsMoving,
                leader.IsMoving,
                _ambientWanderMovement));
            bool combatOrOrderBlocksRest = leader?.IsAttacking == true ||
                                           (leader?.IsCasting == true &&
                                            leader.castingComponent?.SpellHandler?.Spell?.IsHarmful == true) ||
                                           ActiveOrderedPullTarget != null ||
                                           PlayerLedPullCoordinator.IsWaiting(bot) ||
                                           BotRestRecovery.BlocksRest(bot);

            bool shouldRest = BotRestRecovery.ShouldTemporaryCompanionRest(
                true,
                atPlayer,
                movementBlocksRest,
                combatOrOrderBlocksRest,
                GameLoop.GameLoopTime,
                BotRestRecovery.LatestRestActivityTick(
                    _leaderLastActiveTick,
                    _temporaryCompanionLastActionTick),
                bot.Health,
                bot.MaxHealth,
                bot.Mana,
                bot.MaxMana,
                bot.Endurance,
                bot.MaxEndurance);

            if (!shouldRest)
            {
                bot.WakeTemporaryCompanionRest();
                return false;
            }

            // Stop the old formation order once the quiet/combat gates permit
            // recovery, including before upkeep queues a non-mobile buff.
            bot.StopFollowing();
            bot.StopMovingOnPath();
            bot.StopMoving();

            // Required class buffs and permanent-pet/Bonedancer-army upkeep get
            // one chance before the rest transition. This prevents the old
            // sit-wake-sit cycle between maintenance casts. A successful cast
            // records companion activity and must finish before a new two-second
            // quiet window can qualify the bot for rest.
            if (TryRunTemporaryCompanionRequiredMaintenance())
                return true;

            _ambientWanderMovement = false;
            bool resting = bot.BeginTemporaryCompanionRest();
            if (resting && IsClassicSongClass(bot))
                TryMaintainClassicSongTwist();
            return resting;
        }

        private bool TryRunTemporaryCompanionRequiredMaintenance()
        {
            GameBot bot = BotBody;
            if (bot?.IsTemporaryGroupHelper != true || !bot.IsAlive || bot.InCombat || HasAggro)
                return false;

            // A missing real class buff is required upkeep. The normal
            // selection/cost/cooldown checks remain authoritative; CastSpell
            // clears an existing rest lock only after one valid request is selected.
            if (TryMaintainTravelAndClassBuffs())
                return true;

            eCharacterClass characterClass = (eCharacterClass)bot.CharacterClass.ID;
            if (!AutonomousPetSupport.OwnsPetUpkeep(characterClass))
                return false;

            // Main pets and Bonedancer armies must not remain absent merely
            // because their owner is recovering. Animist combat turrets are not
            // in OwnsPetUpkeep and therefore cannot wake an idle resting bot.
            return AutonomousPetSupport.Maintain(
                bot,
                null,
                ref _nextDeployablePetTick,
                out _);
        }

        private bool TryMaintainTemporaryCompanionBonedancerArmy()
        {
            GameBot bot = BotBody;
            if (bot == null || HasAggro ||
                !AutonomousPetSupport.NeedsTemporaryCompanionBonedancerArmyUpkeep(bot))
            {
                return false;
            }

            // This gate exists only for ephemeral /spawn Bonedancers. It runs
            // before owner-follow/rest can indefinitely defer the level-15+
            // commander replacement and subordinate summon. Persistent
            // autonomous gamebots remain on their existing maintenance path.
            return AutonomousPetSupport.Maintain(
                bot,
                null,
                ref _nextDeployablePetTick,
                out _);
        }

        /// <summary>Beyond this distance from its slot, a gamebot following the player paths instead of walking straight.</summary>
        public const int GamebotPathFollowDistance = 600;

        /// <summary>
        /// #486 decision A: a gamebot away ("brb") in a player's group follows him in formation (the camp holds it, as always)
        /// and does nothing else: no pull, no fight, no cast, no rest walk.
        /// </summary>
        private void AwayFollow()
        {
            if (AssistedPlayer is { IsAlive: true })
                FollowFormation();
            else if (Body.IsMoving)
                Body.StopMoving();
        }

        private void FollowFormation(bool ambientWander = false)
        {
            // Any FOLLOW entry or support path must honor a temporary caster's
            // non-mobile speed cast, even if the leader leaves IDLE range while
            // those three seconds are in progress.
            if (CompanionFollowPolicy.NativeTravelSpeedCastInProgress(BotBody))
                return;
            // The traveling-performer preflight may already have issued this
            // turn's path. Do not calculate a duplicate raid formation path.
            if (_lastPerformerFollowTick == GameLoop.GameLoopTime)
                return;
            if (!ambientWander)
                _ambientWanderMovement = false;

            GamePlayer leader = AssistedPlayer;
            if (leader == null || leader.CurrentRegion != Body.CurrentRegion)
            {
                _ambientWanderMovement = false;
                return;
            }
            // #667 step 2a: under the player's stack order every bot holds on a ring close to him (before #665's hold).
            if (!ambientWander && GroupOrderStackFollow(leader))
                return;
            // #665: a caster or healer of the player's group holds its attack-formation place while the group fights in RvR.
            if (!ambientWander && (CompanionHealerCombatHold.Holds(BotBody, leader) || CompanionFormationHolds()))
            {
                // Stop a formation walk already under way; other movement is left alone.
                if (Body.IsMoving && CompanionFollowPolicy.HasFormationOrder(BotBody))
                    Body.StopMoving();
                return;
            }

            // #846: under /camp the camp spot, not the player, is the centre of the bot's formation slot.
            if (!ambientWander && PartyCamp.For(BotBody) is { } camp)
            {
                _ambientWanderMovement = false;
                Vector3 slot = PartyCamp.Slot(BotBody, camp);
                var campPoint = new Point3D((int)slot.X, (int)slot.Y, (int)slot.Z);
                if (Body.GetDistanceTo(campPoint) > PartyCamp.ArrivalTolerance)
                {
                    if (Body.FollowTarget != null) Body.StopFollowing();
                    if (CompanionFollowPolicy.Applies(BotBody)) CompanionFollowPolicy.BeginFormation(BotBody, slot);
                    Body.PathTo(slot, Body.MaxSpeed);
                }
                else if (Body.FollowTarget == leader)
                    Body.StopFollowing();
                return;
            }
            bool tightInterior = Body.CurrentRegion?.IsDungeon == true;
            bool companionTravel = CompanionFollowPolicy.Applies(BotBody);
            // Do not run native owner-follow and formation orders concurrently.
            if (companionTravel) Body.StopFollowing();
            if (CompanionRaid.IsMember(BotBody))
            {
                // Stable, distinct slots for all 39 companions. Surface projection
                // and PathTo keep nearby slots from becoming walks through walls.
                // During a player keep siege a squad holds its own post instead (CompanionRaidSiege).
                var post = CompanionRaidSiege.FormationOverride(BotBody);
                var raidPoint = post ?? TemporaryGroupStableTravel.FormationPoint(leader, Math.Max(0, Body.GroupIndex - 1));
                if (post == null) raidPoint = CompanionFollowPolicy.FormationDestination(BotBody, raidPoint);
                _ambientWanderMovement = false;
                var point = new Point3D((int)raidPoint.X, (int)raidPoint.Y, (int)raidPoint.Z);
                if (Body.GetDistanceTo(point) > 35)
                {
                    CompanionFollowPolicy.BeginFormation(BotBody, raidPoint);
                    Body.PathTo(raidPoint, Body.MaxSpeed);
                }
                return;
            }
            AutonomousFormation.Offset formation = ambientWander
                ? AutonomousFormation.ForIdleWander(BotBody.Name, tightInterior, (int)(GameLoop.GameLoopTime / IDLE_WANDER_CYCLE_MS))
                : AutonomousFormation.For(BotBody.Name, tightInterior);
            double radians = formation.AngleDegrees * Math.PI / 180d;
            var destination = new Point3D(
                leader.X + (int)Math.Round(Math.Cos(radians) * formation.Distance),
                leader.Y + (int)Math.Round(Math.Sin(radians) * formation.Distance),
                leader.Z);
            if (companionTravel && !ambientWander && leader.CurrentZone != null)
            {
                Vector3 floor = CompanionFollowPolicy.FormationDestination(BotBody, new(destination.X, destination.Y, destination.Z));
                destination = new Point3D((int)floor.X, (int)floor.Y, (int)floor.Z);
            }
            int arrivalTolerance = ambientWander ? 12 : 20;
            if (Body.GetDistanceTo(destination) > arrivalTolerance)
            {
                if (companionTravel && !ambientWander)
                    CompanionFollowPolicy.BeginFormation(BotBody, new(destination.X, destination.Y, destination.Z));
                short speed = ambientWander
                    ? (short)Math.Clamp(Body.MaxSpeed * 2 / 5, 60, Body.MaxSpeed)
                    : Body.MaxSpeed;
                _ambientWanderMovement = ambientWander;
                // Play test 2026-10-27: a gamebot in the player's group, told "come with me" from across the zone, walked in a
                // straight line (WalkTo) into hills and, once, off the edge of the map. Far from its formation slot it paths.
                bool farGamebot = !ambientWander && BotBody.IsAutonomousWorldBot && BotBody.IsPlayerLedGroup &&
                                  Body.GetDistanceTo(destination) > GamebotPathFollowDistance;
                if (companionTravel && !ambientWander || farGamebot)
                    Body.PathTo(destination, speed);
                else
                    Body.WalkTo(destination, speed);
            }
            else if (!Body.IsMoving)
                _ambientWanderMovement = false;
        }

        private void MaybeIdleRoleplay()
        {
            // In the player's group a bot talks in /group (MaybeAutonomousWorldChat), not to strangers. Play test 2026-10-28: an
            // idle cleric in the player's group said a /say line every four or five minutes ("anyone running Stonehenge
            // Barrows today?") on top of its /group talk.
            if (!CanAmbientWander || BotBody?.IsPlayerLedGroup == true || Body.IsMoving || Body.IsCasting || Body.InCombat)
                return;

            DateTime now = DateTime.UtcNow;
            if (!AutonomousBotChat.ShouldSpeak(now, _lastIdleRoleplayUtc, false))
                return;

            GameNPC nearbyMonster = Body.GetNPCsInRadius(1200)
                .Where(npc => npc != Body && npc.IsAlive && npc.Realm == eRealm.None && CanAggroTarget(npc))
                .OrderBy(Body.GetDistanceTo)
                .FirstOrDefault();
            var context = new AutonomousBotChat.Context(
                BotBody.Name,
                BotBody.ClassName,
                Body.CurrentZone?.Description,
                nearbyMonster?.Name,
                string.Empty,
                string.Empty,
                string.Empty,
                BotBody.Level,
                Math.Max(1, (int)(Body.Group?.MemberCount ?? 1)),
                BotBody.Realm);
            if (AutonomousBotChatCoordinator.TryStartAmbient(BotBody, context))
                _lastIdleRoleplayUtc = now;
        }


        private void OnOwnerAttacked(DOLEvent e, object sender, EventArgs args)
        {
            if (args is AttackedByEnemyEventArgs attackArgs)
                OnOwnerAttacked(attackArgs.AttackData);
        }

        /// <summary>
        /// A bot swinging at its target faces it (owner 2026-10-31: gamebots meleed facing away). The attack turns an NPC
        /// only once, when it starts; a bot that then walks to its own spot (closing in, a flank, behind for a style) and
        /// stops kept facing the way it walked. Every think: standing, attacking in melee, more than 30 degrees off -> turn.
        /// </summary>
        private void FaceMeleeTarget()
        {
            GameNPC body = Body;
            if (body is not { IsAlive: true, IsAttacking: true } || body.IsMoving || body.IsCasting ||
                body.ActiveWeaponSlot == eActiveWeaponSlot.Distance ||
                body.TargetObject is not GameLiving target || !target.IsAlive || target.CurrentRegion != body.CurrentRegion ||
                !body.IsWithinRadius(target, 600))
                return;
            int off = Math.Abs(body.GetHeading(target) - body.Heading) % 4096;
            if (Math.Min(off, 4096 - off) > 4096 / 12)
                body.TurnTo(target);
        }

        public override void Think()
        {
            // A move or a keep-door pass (MoveTo stops and restarts the brain) left the FSM with no state: resume one.
            ResumeStateAfterRestart();
            // #667 step 3d: the player's sprint order (on while moving, off when it ends).
            GroupOrderSprintTick();
            // A No Lifer's buffbot (Living Server 1.2) runs its own short turn and nothing else: follow or park, buff its main.
            if (NoLiferBuffBots.Think(this)) return;
            if (BotGroupRelease.TryUnstick(BotBody)) return; // Fork: first, whatever below would keep a released bot from its player
            // Living Server linkdead (bot_living_breaks): the bot stands still and does nothing until it
            // "reconnects" (30-90 s) or is attacked (AutonomousBotSchedule.OnAttacked wakes it).
            // #485: a bot logging out sits (or stands still) for the game's twenty seconds after its goodbye.
            if (AutonomousBotSchedule.IsFrozen(BotBody) || AutonomousBotSchedule.IsQuitting(BotBody))
            {
                if (BotBody.IsMoving)
                    BotBody.StopMoving();
                return;
            }
            // Crafting 2.0 WP8 (the full bot trade): a gamebot in a trade window with a real player stands still and faces
            // the player until the window closes (at most two minutes; a fight ends it at once). Off with bot_crafter_commerce.
            if (DOL.GS.CraftingEconomy.BotTrades.HoldsStill(BotBody))
                return;
            // #486: a gamebot that said "brb" is away until its "back", its time runs out, or its group fights
            // (BotWordsWithActs). In a group with a real player it stays on follow but takes no pulls, fights or casts
            // (owner decision A, 2026-12-04); elsewhere it stands still and does nothing.
            switch (BotWordsWithActs.Away(BotBody))
            {
                case BotWordsWithActs.AwayKind.FollowOnly:
                    AwayFollow();
                    return;
                case BotWordsWithActs.AwayKind.StandStill:
                    if (BotBody.IsMoving)
                        BotBody.StopMoving();
                    return;
            }
            // Beggars (bot_living_beggars): a few Crafters live on a corner of their capital and do nothing else.
            if (AutonomousBeggars.Think(this))
                return;
            // 1.2: thrown, teleported or jailed by an encounter script: land, then get back to the raid (or wait in the jail),
            // before any follow, pull or rally order of this turn can send it elsewhere.
            if (EncounterDisplacementRecovery.Think(BotBody))
                return;
            // 1.2: a raid party sent on an encounter errand (Jailer Vifil's tunnel guards) walks there, clears it and comes back.
            if (EpicEncounterTactics.ThinkErrand(BotBody))
                return;
            // Out of a boss's blast before anything else (Xanxicar's stomp), whatever the bot is doing.
            if (EpicEncounterTactics.ThinkBlast(BotBody))
                return;
            bool nativeSpeedTravelStarted;
            if (CompanionFollowPolicy.ObserveAndCancelBuffs(BotBody, out nativeSpeedTravelStarted))
            {
                _nextMaintenanceBuffTick = 0;
                _nextDeployablePetTick = 0;
            }
            // A parked companion may have just completed a no-missing-buffs
            // scan. On the first moving owner pulse, check native group speed
            // immediately instead of waiting for that idle-scan backoff.
            if (nativeSpeedTravelStarted)
                _nextMaintenanceBuffTick = 0;
            EnforceCompanionEngagementRange();
            GameLiving nearbyPull = CompanionEngagementMode.NearbyPull(BotBody);
            if (nearbyPull != null && CanAggroTarget(nearbyPull)) AssistPlayerAttack(nearbyPull);
            AlreadyCheckedHeals = false;
            if (!HasAggro && GameLoop.GameLoopTime >= _nextPoisonSupplyTick)
            {
                _nextPoisonSupplyTick = GameLoop.GameLoopTime + 2_000;
                BotPoisonSupply.Maintain(BotBody);
            }
            AutonomousSummonActivity.RecoverOwner(BotBody);
            BotAnimistPolicy.RestoreEncounterTarget(BotBody);
            ObserveLeaderActivity();
            // The talking update: in the real player's group a gamebot calls the fight in /group (pull, adds, oom, wipe);
            // in a gamebot party that hosts the player too (B4: there the leader calls the pull).
            if (AutonomousBotCombatCalls.ObservesFight(BotBody))
                AutonomousBotCombatCalls.Observe(BotBody);
            CompanionStealth.Maintain(BotBody);
            // #522: a gamebot stealther travels hidden (and a duo's follower copies its leader).
            BotStealthTravel.Maintain(BotBody);
            WatchPetFocusShield();
            WatchHarmfulAura();
            BotBody?.WakeRecoveryRestIfCombatBlocked();
            BotBody?.EnsureAutonomousRecoveryTimers();

            if (AutonomousStuckWatchdog.Observe(BotBody))
                return;

            FaceMeleeTarget();

            // put away for its player's horse ride: nothing to do until it is back at the player's side. Checked on every
            // think, not only when the stable master hands over the ride (owner 2026-10-31: companions still ran behind)
            if (TemporaryGroupStableTravel.SyncStowWithLeaderRide(BotBody) || Body.StowedForRide)
                return;

            // Veteran review M6: a party that called RUN, a solo bot bailing out, a hired healer surviving
            // to raise its player: run, fight nothing (BotBrain.Retreat)
            if (BotBody?.IsOnStableMasterRoute == false && TryHoldRetreat())
                return;

            AutonomousBotRealmAbilities.UseActives(BotBody);

            // Once a stable ticket has boarded, its waypoint chain exclusively
            // owns movement until the final point. No ordinary bot subsystem is
            // allowed to issue a competing follow, cast, pet, or combat order.
            if (BotBody?.IsOnStableMasterRoute == true)
            {
                ThinkInterval = 1_500 + BotBody.ObjectID % 350;
                BotBody.MaintainStableMasterRoute();
                if (BotBody.IsMovingOnPath || BotBody.CurrentPathPoint != null)
                    return;
                BotBody.TryCompleteStableMasterRouteAfterArrival();
                return;
            }

            CompanionPvpEngagement.Observe(BotBody);
            KeepSupportPetFighting();
            // Goal 11: a /raid 40 or /raid 80 on a keep siege works its squad job (rams, engines) on its own.
            if (CompanionRaidSiege.Think(this))
                return;

            // A hired companion (HiredCompanions165) never runs the world bots' goals: out of its player's
            // group it rejoins them, with its player gone it waits. Inside the group it thinks as every companion does.
            if (HiredCompanions165.KeepWithOwner(BotBody))
                return;

            // Frontier enemies take priority over rally/follow/rest and optional
            // buffs, even on a PvE task. Horse travel above stays authoritative.
            if (BotBody?.IsAutonomousWorldBot == true && !BotBody.IsPlayerLedGroup)
            {
                _autonomousWorldController ??= new AutonomousWorldBotController();
                if (_autonomousWorldController.TryEngageFrontierThreat(this))
                {
                    ThinkInterval = AutonomousFidelityPolicy.IntervalMilliseconds(eAutonomousThinkMode.Combat,
                        CurrentFidelity(), AutonomousBotRegistry.PopulationForBrainTick);
                    FSM.Think();
                    return;
                }
                // #662: a bot that sized a fight up and backed off walks out of range and waits; its route waits too. It
                // still heals while it waits (a duo's healer keeps its partner up), as AutonomousDefensivePull.Hold does.
                if (_autonomousWorldController.HoldsForSightSizeUp(this))
                {
                    if (!Body.IsCasting) CheckHeals();
                    return;
                }
            }

            if (TryResurrectNearbyPlayer())
                return;

            if (AutonomousDefensivePull.Hold(BotBody))
            {
                if (!Body.IsCasting) CheckHeals();
                return;
            }

            // A Necromancer servant's long self-buff is cast by the zombie,
            // not the shade. Hold the shade's already-issued route while that
            // native servant command is queued/casting so tether-follow cannot
            // drag the zombie out of its cast. This is deliberately below
            // stable travel and combat-aware: damage or a live combat order
            // releases it immediately, and the unchanged goal controller
            // resumes the route as soon as the buff completes.
            if (TryHoldForNecromancerServantSelfBuff())
                return;

            ClearIdleOwnedPetTarget();

            if (BotBody?.IsTemporaryGroupHelper == true &&
                (BotBody.TryReturnTemporaryCompanionToLeader() || TryResurrectCompanionOwner()))
                return;
            // A hired healer raises its dead player first, as a /spawn helper does; one left far behind or stuck comes back
            // to its player (owner 2026-10-30 / 2026-10-31).
            if (BotBody?.IsHiredCompanion == true &&
                (TryResurrectCompanionOwner() || HiredCompanions165.TryRecallToOwner(BotBody) || HiredCompanions165.TryUnstick(BotBody)))
                return;
            // Any move of a hired companion (MoveTo stops the brain) left it with no state: in its player's group it follows.
            if (FSM.GetCurrentState() == null && BotBody?.IsHiredCompanion == true && BotBody.IsPlayerLedGroup)
                FSM.SetCurrentState(eFSMStateType.FOLLOW);

            if (PlayerLedPullCoordinator.IsWaiting(BotBody))
            {
                // The tank alone owns the approach. Waiting allies may heal or
                // buff, but cannot chase or send a pet ahead of first contact.
                // A companion that was recovering before the pull must stand
                // immediately; it must never retain the sitting pose in combat.
                if (BotBody.IsRecoveryResting)
                    BotBody.WakeTemporaryCompanionRest();
                if (!CheckHeals()) CheckSpells(eCheckSpellType.Defensive);
                return;
            }

            // The player's mesmerize, stun or root joins the fight on another monster of the pack (owner 2026-10-29).
            // #667: an attack order's target (or under assist the player's fight) comes first.
            GameLiving leaderTarget = PlayerGroupOrders.FocusFor(BotBody, out _) ??
                PlayerLedPullCoordinator.FindLeaderTarget(AssistedPlayer) ??
                PlayerLedPullCoordinator.FindLeaderControlFight(AssistedPlayer, BotBody);
            if (leaderTarget != null && PlayerLedPullCoordinator.Available(BotBody, AssistedPlayer) &&
                Body.IsWithinRadius(leaderTarget, GROUP_DEFENSE_ASSIST_RADIUS))
                AssistPlayerAttack(leaderTarget);

            if (BotBody?.TryMatchOwnerLevel() == true)
                return;

            WakeNearbyNaturalAggroBrains();

            // Narrow failsafe for an ephemeral /spawn companion whose owner's
            // completed portal/region transfer was not observed by its event.
            // Persistent bots and ordinary player group members never enter it.
            if (TemporaryGroupStableTravel.EnsureOwnerTransferCohesion(BotBody))
                return;

            // A used-up self bladeturn goes back up as soon as nothing is fighting
            // the bot, before rest and the rest of the upkeep (gamebots and companions).
            if (TryRestoreSelfBladeturn())
                return;

            if (TryMaintainTemporaryCompanionBonedancerArmy())
                return;

            // A parked /spawn party rests before optional songs, chants, buffs,
            // pet upkeep, or ambient roleplay can claim the AI turn. Combat,
            // pull orders, owner movement, resurrection/return travel, and full
            // recovery all release the lock and continue through normal AI.
            // Persistent autonomous playerbots never enter this branch.
            if (TryMaintainTemporaryCompanionRest())
                return;

            eAutonomousThinkMode mode = CurrentThinkMode();
            eAutonomousFidelity fidelity = CurrentFidelity();
            if (BotBody != null)
                BotBody.AutonomousFidelity = fidelity;
            // Set the cadence before any autonomous handler can return. Movement
            // remains continuous in the movement service between decisions.
            int interval = AutonomousFidelityPolicy.IntervalMilliseconds(mode, fidelity, AutonomousBotRegistry.PopulationForBrainTick);
            ThinkInterval = mode == eAutonomousThinkMode.Combat
                ? interval
                : AutonomousFidelityPolicy.Stagger(interval, BotBody?.DatabaseID ?? Body?.ObjectID ?? 0);

            // The forty-five minute goal watchdog is about a bot that has made
            // neither combat nor economic/XP progress. Record active fighting
            // at a coarse cadence so movement alone cannot hide a dead goal and
            // combat itself does not create per-frame persistence traffic.
            if (mode == eAutonomousThinkMode.Combat && BotBody?.IsAutonomousWorldBot == true &&
                (BotBody.InCombatInLast(15_000) || BotBody.ControlledBrain?.Body?.InCombatInLast(15_000) == true) &&
                GameLoop.GameLoopTime >= _nextCombatProgressTick)
            {
                _nextCombatProgressTick = GameLoop.GameLoopTime + 15_000 + BotBody.ObjectID % 2_000;
                AutonomousStuckWatchdog.MarkProgress(BotBody, eAutonomousProgressKind.Combat);
            }

            // Classic song classes rotate only learned, level-valid chants.
            // Every pulse is started through the ordinary spell handler and
            // therefore keeps its real instrument, power and interruption rules.
            // Grouped performers favor this support job; solo levelers never let
            // twisting displace their own immediate combat response.
            // A parked /spawn performer completes its ordinary buff pass before
            // another song can consume the cast slot. The batch flag below
            // keeps the song paused across the normal 1.75s buff backoff; a
            // moving owner releases it immediately for travel songs instead.
            bool companionPerformerBuffPriority = IsStationaryTemporaryCompanionPerformer();
            if (companionPerformerBuffPriority &&
                !BotRestRecovery.DeferOptionalCasterUpkeep(BotBody) &&
                TryMaintainTravelAndClassBuffs())
                return;

            FollowTravelingCompanionPerformer();
            if (TryMaintainClassicSongTwist())
                return;

            // Instant tank chants must not consume the attack/follow turn.
            TryMaintainTankChant();

            // A failed level-one summon/buff must never starve the world goal
            // controller.  The affected primary caster-pet classes postpone
            // upkeep while acquiring or following a route, then resume normal
            // pet/buff behavior at the destination or as soon as combat starts.
            bool movementFirstPetClass = BotBody != null &&
                AutonomousPetSupport.ShouldPrioritizeWorldMovement(
                    (eCharacterClass)BotBody.CharacterClass.ID,
                    BotBody.IsAutonomousWorldBot,
                    BotBody.IsTemporaryGroupHelper,
                    BotBody.IsPlayerLedGroup,
                    mode == eAutonomousThinkMode.Combat,
                    BotBody.IsMoving,
                    !string.IsNullOrWhiteSpace(BotBody.PersistentRecord?.CurrentCampId),
                    BotBody.PersistentRecord?.Activity);
            bool requiredBonedancerArmyUpkeep =
                AutonomousPetSupport.NeedsBonedancerArmyUpkeep(BotBody);
            bool requiredPrimaryPetUpkeep =
                AutonomousPetSupport.NeedsPrimaryPetUpkeep(BotBody);

            // A dungeon corridor pull is already committed after rest/readiness
            // checks. Do not let optional travel buffs repeatedly consume its
            // first combat turn. Missing primary pets still take their normal
            // upkeep path, and the combat FSM retains healing/casting rules.
            if (BotBody?.IsAutonomousWorldBot == true && !BotBody.IsPlayerLedGroup &&
                Body.CurrentZone?.IsDungeon == true && HasCommittedDungeonPull && !Body.InCombat &&
                !requiredPrimaryPetUpkeep && !requiredBonedancerArmyUpkeep &&
                Body.TargetObject is GameLiving { IsAlive: true } dungeonPull)
            {
                if (dungeonPull.CurrentRegion == Body.CurrentRegion &&
                    FSM.GetCurrentState()?.StateType == eFSMStateType.AGGRO)
                {
                    FSM.Think();
                    return;
                }
            }

            // Persistent world bots and temporary /spawn companions share this
            // conservative maintenance pass. It uses only learned spells and
            // real equipment, and never refreshes routine buffs in combat.
            bool deferCasterUpkeep = BotRestRecovery.DeferOptionalCasterUpkeep(BotBody);
            if (!companionPerformerBuffPriority && !movementFirstPetClass && !deferCasterUpkeep &&
                TryMaintainTravelAndClassBuffs())
                return;

            // Adopt a live target from our own pet before optional pet upkeep.
            // Previously this ran after Maintain(), so a pet heal/buff/summon
            // could consume every owner turn while a Hunter's pet fought alone.
            GameLiving ownedPetTarget = BotBody?.IsAutonomousWorldBot == true && !BotBody.IsPlayerLedGroup
                ? AutonomousPetSupport.ActiveOwnedPetCombatTarget(BotBody)
                : null;
            if (ownedPetTarget != null && CanDefendAgainst(ownedPetTarget))
            {
                AddToAggroList(ownedPetTarget, Math.Max(1, ownedPetTarget.EffectiveLevel));
                EnterOwnedPetCombatState(FSM);
            }

            GameLiving orderedPullTarget = ActiveOrderedPullTarget;
            // While a caster walks into spell range its pet waits with it,
            // unless the human leader (or the leader's pet) is already fighting
            // that target: then the pet joins the fight immediately.
            bool closingOnPullTarget = orderedPullTarget != null &&
                                       PlayerLedCasterEngagementRange(orderedPullTarget) is int range && range > 0 &&
                                       !Body.IsWithinRadius(orderedPullTarget, range) &&
                                       !LeaderIsFighting(orderedPullTarget);
            GameLiving petCombatTarget = UsesDefensiveOnlyPet || closingOnPullTarget
                ? null
                : ResolvePetCombatTarget(orderedPullTarget ?? Body?.TargetObject as GameLiving ?? ownedPetTarget);
            bool archerCombatOwnsPetUpkeep = BotBody?.CharacterClass != null &&
                BotRangedCombat.CombatOwnsArcherPetUpkeep(
                    (eCharacterClass)BotBody.CharacterClass.ID,
                    petCombatTarget?.IsAlive == true,
                    Body.InCombat,
                    Body.IsAttacking,
                    Body.attackComponent?.AttackState == true &&
                    Body.ActiveWeaponSlot == eActiveWeaponSlot.Distance);
            bool requiredPetUpkeep = requiredPrimaryPetUpkeep || requiredBonedancerArmyUpkeep;
            // A missing primary pet (or a missing Bonedancer subordinate) is
            // combat equipment, not an optional buff. Always allow that legal
            // summon attempt. The archer guard suppresses only routine upkeep
            // on an existing pet, so stale targets can never leave a Hunter
            // permanently petless while traveling.
            if ((!archerCombatOwnsPetUpkeep || requiredPetUpkeep) &&
                (BotAnimistPolicy.AppliesTo(BotBody) || requiredPetUpkeep ||
                 (!movementFirstPetClass && !deferCasterUpkeep)) &&
                AutonomousPetSupport.Maintain(Body, petCombatTarget, ref _nextDeployablePetTick, out _))
                return;

            // A controlled pet may reach the camp first while its persistent
            // owner loses a stale/expired aggro entry. Re-adopt only the live
            // target that this bot's own pet tree is already fighting. The
            // ordinary ranged-caster or bow policy below then closes to its
            // proper attack range; it never turns a caster into a melee bot.
            // Player-led persistent bots still publish bot-only group metadata
            // for the launcher. The human leader is never serialized there.
            if (BotBody?.IsAutonomousWorldBot == true && BotBody.IsPlayerLedGroup)
                AutonomousBotGroupCoordinator.Pulse(BotBody);

            // A hired companion says its own lines while it follows its player (CompanionChat165, rate-limited inside; the
            // gamebots' grats, group talk and calls reach it as they reach any gamebot), and starts no world talk of its own;
            // it never sells or shops on its own: what it carries is its player's to give.
            if (BotBody?.IsHiredCompanion == true)
            {
                if (BotBody.IsPlayerLedGroup)
                    CompanionChat165.TryAmbient(BotBody);
            }
            else
            {
                MaybeAutonomousWorldChat();

                if (TryHandleAutonomousMerchantService())
                    return;

                if (TryHandleAutonomousRealmExchange())
                    return;
            }

            if (HiredCompanions165.KeepWithOwner(BotBody))
                return;

            if (BotBody?.IsAutonomousWorldBot == true && !BotBody.IsPlayerLedGroup)
            {
                _autonomousWorldController ??= new AutonomousWorldBotController();
                if (_autonomousWorldController.Tick(this))
                {
                    // A decision that just started a fight (a route or camp pull) thinks again at the
                    // combat cadence. The travel/planning interval chosen above (up to ~10 s for a
                    // standing bot far from players) outlasted the aggro state's 6 s first-contact
                    // window, so the pull expired unthrown and was re-issued forever: 1,479 such
                    // loops (186 bot-hours) in run 9, 2026-10-06.
                    if (mode != eAutonomousThinkMode.Combat && HasAggro)
                        ThinkInterval = AutonomousFidelityPolicy.IntervalMilliseconds(eAutonomousThinkMode.Combat,
                            fidelity, AutonomousBotRegistry.PopulationForBrainTick);
                    return;
                }
            }

            FSM.Think();
        }

        private bool TryHoldForNecromancerServantSelfBuff()
        {
            GameBot owner = BotBody;
            if (owner?.ControlledBrain is not NecromancerPetBrain servantBrain ||
                servantBrain.Body?.IsAlive != true || !servantBrain.HasPendingSelfBuffCommand ||
                ActiveOrderedPullTarget?.IsAlive == true ||
                BotRestRecovery.BlocksRest(owner))
            {
                return false;
            }

            if (owner.IsMoving)
                owner.StopMoving();
            if (servantBrain.Body.IsMoving)
                servantBrain.Body.StopMoving();
            return true;
        }

        public static void EnterOwnedPetCombatState(FSM fsm)
        {
            // FSM.SetCurrentState always runs Exit, even for the same state.
            // Aggro.Exit stops the pending bow/cast attack and clears aggro.
            // Re-adopting our pet's opponent is not a new combat transition.
            // Keep this local to bot pet adoption; other FSM users retain their
            // intentional exit/re-entry semantics.
            if (fsm.GetCurrentState() != fsm.GetState(eFSMStateType.AGGRO))
                fsm.SetCurrentState(eFSMStateType.AGGRO);
        }

        private void ClearIdleOwnedPetTarget()
        {
            if (Body?.TargetObject == null || Body.InCombat || Body.IsAttacking || Body.IsCasting || HasAggro ||
                Body.ControlledBrain?.Body?.InCombat == true)
                return;

            if (Body.TargetObject == Body || IsOwnedPetTreeTarget(Body.ControlledBrain, Body.TargetObject, 0))
                Body.TargetObject = null;
        }

        private static bool IsOwnedPetTreeTarget(IControlledBrain brain, GameObject target, int depth)
        {
            if (brain?.Body == null || depth > 3)
                return false;
            if (brain.Body == target)
                return true;

            IControlledBrain[] children = brain.Body.ControlledNpcList;
            if (children == null)
                return false;
            foreach (IControlledBrain child in children)
                if (IsOwnedPetTreeTarget(child, target, depth + 1))
                    return true;
            return false;
        }

        /// <summary>
        /// Real clients wake APlayerVicinityBrain mobs through object-create
        /// packets. GameBots have no client, so they explicitly keep only nearby
        /// hostile brains awake. The mob still discovers and attacks the bot via
        /// StandardMobBrain.CheckNpcAggro using its database-authored range,
        /// con/faction checks, LoS, leash and combat FSM.
        /// </summary>
        private void WakeNearbyNaturalAggroBrains()
        {
            GameBot bot = BotBody;
            long now = GameLoop.GameLoopTime;
            if (bot == null || now < _nextNaturalMobWakeTick)
                return;

            _nextNaturalMobWakeTick = now + 1_250 + bot.ObjectID % 500;
            if (!bot.IsAlive || bot.ObjectState != GameObject.eObjectState.Active ||
                bot.IsOnStableMasterRoute || bot.IsStealthed ||
                bot.effectListComponent.ContainsEffectForEffectType(eEffect.Shade))
                return;

            foreach (GameNPC npc in bot.GetNPCsInRadius(StandardMobBrain.MAX_AGGRO_DISTANCE))
            {
                // A scripted encounter boss is woken by a raider nearby as by a player, aggressive or not: run 29 (2026-10-20),
                // Galladoria's Olcasgean slept as a statue with all four primals dead and 264 raiders at its staging, because
                // only its own (sleeping) brain starts the timer that wakes it.
                if (npc is IGameEpicNpc && npc.IsAlive && npc.ObjectState == GameObject.eObjectState.Active && npc != bot)
                {
                    npc.OnAutonomousBotNearby();
                    continue;
                }
                if (npc == bot || !npc.IsAlive || npc.ObjectState != GameObject.eObjectState.Active ||
                    npc is GameTaxi or GameTrainingDummy || npc.Brain is not StandardMobBrain brain ||
                    brain.AggroLevel <= 0 || brain.AggroRange <= 0 ||
                    !npc.IsWithinRadius(bot, brain.AggroRange) || !brain.CanAggroTarget(bot))
                    continue;

                npc.OnAutonomousBotNearby();
            }
        }

        private void MaybeAutonomousWorldChat()
        {
            using var aiProfile = AiProfile.Scope(AiSystem.ChatBotTurn); // AI_PROFILE: measures only
            GameBot bot = BotBody;
            long nowTick = GameLoop.GameLoopTime;
            if (bot?.IsAutonomousWorldBot != true || bot.IsTemporaryGroupHelper || nowTick < _nextAmbientChatCheckTick)
                return;
            _nextAmbientChatCheckTick = nowTick + 15_000 + BotRandom.Next(20_001) + bot.ObjectID % 4_000;
            // In the real player's group a bot keeps its realm chat to itself and talks in /group instead,
            // a line every few minutes out of combat (bot voices, 0.36-se.4; it used to say nothing at all).
            if (bot.IsPlayerLedGroup)
            {
                AutonomousBotGroupChatter.TryGroupLine(bot);
                return;
            }

            DateTime now = DateTime.UtcNow;
            // Beta 1.1.2: bots try to talk more often while their realm's channels run under the chat budget's target, so a
            // thin crowd can still keep them alive (AutonomousChatBudget.LivePressure, 1-4; two cached numbers per realm).
            double pressure = AutonomousBotVoices.Enabled
                ? AutonomousChatBudget.LivePressure(bot, AutonomousBotChatCoordinator.RealmBots(bot.Realm), nowTick)
                : 1.0;
            // Beta 1.1.2, round 5: the realm's regulars (and a guild's) talk far more often than everyone else.
            bool regular = AutonomousBotVoices.Enabled && AutonomousBotChatCoordinator.IsRegular(bot, nowTick);
            if (!AutonomousBotChat.ShouldSpeak(now, _lastIdleRoleplayUtc,
                    bot.InCombat || bot.IsAttacking || bot.IsCasting || bot.IsOnStableMasterRoute,
                    null, AutonomousBotPersonality.ChatRateFactor(bot), pressure, regular))
                return;

            OfflineWorldBotRecord record = bot.PersistentRecord;
            string item = bot.Inventory?.AllItems
                .FirstOrDefault(entry => entry != null && entry.SlotPosition >= (int)eInventorySlot.FirstBackpack &&
                                         entry.SlotPosition <= (int)eInventorySlot.LastBackpack)?.Name ?? string.Empty;
            var context = new AutonomousBotChat.Context(
                bot.Name, bot.ClassName, bot.CurrentZone?.Description,
                record?.TargetName, record?.TravelDestination, item, string.Empty,
                bot.Level, Math.Max(1, (int)(bot.Group?.MemberCount ?? 1)), bot.Realm);
            if (AutonomousBotGuildSocial.TryIdle(bot) || AutonomousBotChatCoordinator.TryStartAmbient(bot, context))
                _lastIdleRoleplayUtc = now;
        }

        private string _lastBetweenTaskPurchaseAssignment = string.Empty; // Ordinary vendor purchase throttle only.

        private long _nextArrivedServiceWarning;
        internal bool TryUseArrivedAutonomousService(GameNPC service)
        {
            if (service?.ObjectState != GameObject.eObjectState.Active || BotBody == null ||
                !BotBody.IsWithinRadius(service, GS.ServerProperties.Properties.WORLD_PICKUP_DISTANCE)) return false;
            // The world controller already selected a reachable merchant and stopped
            // beside it. Use that exact merchant on this turn; another AI action can
            // otherwise postpone the ordinary merchant pulse indefinitely.
            if (service is GameMerchant merchant && service is not RealmExchangeBroker)
                return TryHandleAutonomousMerchantService(merchant);
            if (service is not RealmExchangeBroker broker) return false;
            bool handled = TryHandleAutonomousRealmExchange(broker);
            if (handled)
            {
                _nextArrivedServiceWarning = GameLoop.GameLoopTime + 60_000;
                return true;
            }
            if (_nextArrivedServiceWarning == 0)
                _nextArrivedServiceWarning = GameLoop.GameLoopTime + 60_000;
            if (GameLoop.GameLoopTime >= _nextArrivedServiceWarning)
            {
                _nextArrivedServiceWarning = GameLoop.GameLoopTime + 60_000;
                log.Warn($"AUTONOMOUS_SERVICE_BLOCKED bot=\"{BotBody.Name}\" id={BotBody.DatabaseID} service=\"{broker.Name}\" " +
                    $"alive={BotBody.IsAlive} grouped={BotBody.Group != null} combat={BotBody.InCombat} " +
                    $"attacking={BotBody.IsAttacking} casting={BotBody.IsCasting} moving={BotBody.IsMoving} " +
                    $"capital={BotBody.CurrentRegion?.IsCapitalCity} inventoryPhase={AutonomousObjectiveAssignments.WantsBetweenTaskInventory(BotBody)} " +
                    $"expired={AutonomousObjectiveAssignments.BetweenTaskServiceExpired(BotBody)} cooldown={GameLoop.GameLoopTime < _nextExchangeCheckTick}");
            }
            return false;
        }

        private bool TryHandleAutonomousRealmExchange(RealmExchangeBroker arrivedBroker = null)
        {
            using var aiProfile = AiProfile.Scope(AiSystem.EconomyExchange); // AI_PROFILE: measures only
            GameBot bot = BotBody;
            long now = GameLoop.GameLoopTime;
            if (bot?.IsAutonomousWorldBot != true || bot.IsTemporaryGroupHelper || bot.IsPlayerLedGroup ||
                bot.Group != null || !bot.IsAlive || bot.InCombat || bot.IsAttacking || bot.IsCasting ||
                bot.IsMoving || bot.CurrentRegion?.IsCapitalCity != true ||
                !AutonomousObjectiveAssignments.WantsBetweenTaskInventory(bot) ||
                AutonomousObjectiveAssignments.BetweenTaskServiceExpired(bot))
            {
                _pendingExchangeItem = null;
                _pendingExchangePrice = 0;
                _pendingExchangeListTick = 0;
                return false;
            }

            RealmExchangeBroker broker = arrivedBroker ?? bot.GetNPCsInRadius((ushort)Math.Clamp(GS.ServerProperties.Properties.WORLD_PICKUP_DISTANCE, 1, ushort.MaxValue))
                .OfType<RealmExchangeBroker>().FirstOrDefault(candidate => candidate.Realm == bot.Realm);
            if (broker == null || broker.Realm != bot.Realm ||
                !bot.IsWithinRadius(broker, GS.ServerProperties.Properties.WORLD_PICKUP_DISTANCE))
                return false;

            if (_pendingExchangeItem != null)
            {
                if (now < _pendingExchangeListTick)
                {
                    bot.StopMoving();
                    return true;
                }

                DbInventoryItem item = _pendingExchangeItem;
                int price = _pendingExchangePrice;
                bool listed = AutonomousBotEconomy.TryList(bot, item, price, out bool listingDeferred);
                if (!listed && listingDeferred)
                {
                    // The database writer is busy: keep the reserved item and try again in a moment.
                    _pendingExchangeListTick = now + ExchangeWriteRetryMs;
                    bot.StopMoving();
                    return true;
                }
                _pendingExchangeItem = null;
                _pendingExchangePrice = 0;
                _pendingExchangeListTick = 0;
                SetExchangeStatus(bot, listed
                    ? $"Listed {item.Name} on the Realm Exchange"
                    : $"Kept {item.Name} after its listing failed",
                    listed ? $"Real item listed for {price} copper" : "The real inventory item was not removed");
                if (listed)
                    AutonomousObjectiveAssignments.TryCompleteBetweenTaskServicesIfSatisfied(bot);
                _nextExchangeCheckTick = now + 3_000 + BotRandom.Next(4_001);
                return listed;
            }

            if (now < _nextExchangeCheckTick)
                return false;
            _nextExchangeCheckTick = now + 3_000 + BotRandom.Next(4_001);

            // Reserve and post the single best item before shopping, so a full
            // 40-slot backpack—not a partially vendored remainder—determines
            // the listing. The world controller routes to a vendor after this
            // slot is occupied and returns here for upgrades only after clearing.
            AutonomousBotEconomy.ListingCandidate candidate = AutonomousBotEconomy.FindValuableListingCandidate(bot);
            if (candidate != null && AutonomousBotEconomy.CanListNow(bot, candidate.Item))
            {
                int listingPrice = AutonomousBotEconomy.RollListingPrice(candidate.Item);

                bool advertised = BotRandom.NextDouble() < 0.70 &&
                                  AutonomousBotChatCoordinator.TryAdvertiseExchangeItem(bot, candidate.Item.Name);
                if (!advertised)
                {
                    bool listed = AutonomousBotEconomy.TryList(bot, candidate.Item, listingPrice, out bool listingDeferred);
                    if (!listed && listingDeferred)
                    {
                        // The database writer is busy: reserve the item and list it in a moment, as after chatter.
                        _pendingExchangeItem = candidate.Item;
                        _pendingExchangePrice = listingPrice;
                        _pendingExchangeListTick = now + ExchangeWriteRetryMs;
                        bot.StopMoving();
                        return true;
                    }
                    if (listed)
                    {
                        SetExchangeStatus(bot, $"Listed {candidate.Item.Name} on the Realm Exchange",
                            $"Real item listed for {listingPrice} copper");
                        AutonomousObjectiveAssignments.TryCompleteBetweenTaskServicesIfSatisfied(bot);
                    }
                    return listed;
                }

                _pendingExchangeItem = candidate.Item;
                _pendingExchangePrice = listingPrice;
                _pendingExchangeListTick = now + 7_000 + BotRandom.Next(4_001);
                SetExchangeStatus(bot, $"Asking the realm about {candidate.Item.Name}",
                    $"Will list the real item for {listingPrice} copper after the chatter");
                bot.StopMoving();
                return true;
            }

            // A seam (Crafting 2.0 WP0): registered Exchange steps (list crafted stock, hand over orders, buy a template
            // piece) after the listing and before the purchase. None is registered by default.
            if (DOL.GS.CraftingEconomy.BotServiceSeams.TryRunSteps(eWorldServiceKind.RealmExchange, bot, broker, now,
                    out DOL.GS.CraftingEconomy.BotServiceResult exchangeStep))
            {
                SetExchangeStatus(bot, exchangeStep.Status, exchangeStep.Detail);
                AutonomousStuckWatchdog.MarkProgress(bot, exchangeStep.Progress);
                AutonomousObjectiveAssignments.TryCompleteBetweenTaskServicesIfSatisfied(bot);
                _nextExchangeCheckTick = now + Math.Max(1_000, exchangeStep.CooldownMs);
                return true;
            }

            AutonomousBotEconomy.PurchaseCandidate purchase = AutonomousBotEconomy.IsBackpackFull(bot)
                ? null : AutonomousBotEconomy.FindBestUsefulExchangePurchase(bot);
            if (purchase != null)
            {
                int paidCopper = purchase.Item.SellPrice;
                if (AutonomousBotEconomy.TryBuy(bot, purchase.Item, out bool purchaseDeferred))
                {
                    bool equipped = AutonomousBotEconomy.TryEquipPurchasedUpgrade(bot, purchase);
                    SetExchangeStatus(bot,
                        equipped ? $"Bought and equipped {purchase.Item.Name}" : $"Bought {purchase.Item.Name} from the Realm Exchange",
                        $"Paid {paidCopper} copper from real saved coin");
                    AutonomousStuckWatchdog.MarkProgress(bot, eAutonomousProgressKind.Money);
                    AutonomousObjectiveAssignments.TryCompleteBetweenTaskServicesIfSatisfied(bot);
                    _nextExchangeCheckTick = now + 3_000 + BotRandom.Next(4_001);
                    return true;
                }
                // The database writer was busy and nothing changed: the listing is still there, so keep the
                // cached decision and try again at the next check.
                if (purchaseDeferred)
                    return false;
            }

            // Another buyer can remove the prospective upgrade while this bot
            // travels here. Do not keep routing to a stale cached service for
            // another five minutes when the actual broker has nothing to do.
            AutonomousBotEconomy.MarkEconomyChanged(bot.DatabaseID);
            return false;
        }

        /// <summary>
        /// Executes only after an autonomous persistent bot has physically reached an ordinary
        /// merchant.  Routing remains the world-controller's responsibility; this method has no
        /// movement side effects, cannot affect /spawn helpers, and uses only saved bot inventory
        /// and copper through AutonomousBotEconomy.
        /// </summary>
        private bool TryHandleAutonomousMerchantService(GameMerchant arrivedMerchant = null)
        {
            using var aiProfile = AiProfile.Scope(AiSystem.EconomyMerchant); // AI_PROFILE: measures only
            GameBot bot = BotBody;
            long now = GameLoop.GameLoopTime;
            if (bot?.IsAutonomousWorldBot != true || bot.IsTemporaryGroupHelper || bot.IsPlayerLedGroup ||
                bot.Group != null || !bot.IsAlive || bot.InCombat || bot.IsAttacking || bot.IsCasting || bot.IsMoving ||
                now < _nextMerchantServiceTick || !AutonomousObjectiveAssignments.WantsBetweenTaskInventory(bot) ||
                AutonomousObjectiveAssignments.BetweenTaskServiceExpired(bot))
                return false;

            ushort interactionRadius = (ushort)Math.Clamp(
                GS.ServerProperties.Properties.WORLD_PICKUP_DISTANCE, 1, ushort.MaxValue);
            // Capital service areas contain several merchants inside the old
            // 900-unit lookup ring. FirstOrDefault could therefore select a
            // different, out-of-range merchant while the world controller had
            // correctly parked the bot beside its chosen vendor. The sale then
            // failed forever and the watchdog repeatedly recovered the bot.
            // Consider only merchants the bot can actually interact with and
            // prefer the nearest one; the normal sale/range checks remain the
            // final authority.
            GameMerchant merchant = arrivedMerchant;
            if (merchant == null)
                merchant = bot.GetNPCsInRadius(interactionRadius)
                    .OfType<GameMerchant>()
                    .Where(candidate => candidate.IsWithinRadius(bot, interactionRadius) &&
                                        (candidate.Realm == eRealm.None || candidate.Realm == bot.Realm))
                    .OrderBy(candidate => bot.GetDistanceTo(candidate))
                    .FirstOrDefault();
            if (merchant?.ObjectState != GameObject.eObjectState.Active ||
                !merchant.IsWithinRadius(bot, interactionRadius) ||
                merchant.Realm != eRealm.None && merchant.Realm != bot.Realm)
                return false;

            // Darkness Falls seals buy seal gear here, paid in the bot's own seals (owner 2026-10-30).
            if (merchant is GameDarknessFallsSealsMerchant sealMerchant &&
                AutonomousBotEconomy.TryBuySealItem(bot, sealMerchant, out DbInventoryItem sealGear, out int sealsPaid, out bool sealUpgrade))
            {
                SetMerchantStatus(bot, $"Bought {sealGear.Name} from {merchant.Name}", sealUpgrade
                    ? $"Paid {sealsPaid} looted seals for a seal gear upgrade"
                    : $"Paid {sealsPaid} looted seals for an item to sell; no seal upgrade left to save for");
                AutonomousStuckWatchdog.MarkProgress(bot, eAutonomousProgressKind.Inventory);
                AutonomousObjectiveAssignments.TryCompleteBetweenTaskServicesIfSatisfied(bot);
                _nextMerchantServiceTick = now + 3_000;
                return true;
            }

            if (bot.Inventory?.AllItems.Any(i=>BotSiegeRuntime.IsSupply(i.Id_nb))==true)
            {
                int repairKits=BotSiegeRuntime.TryRestockRepairKits(bot,merchant);
                if (repairKits>0)
                {
                    SetMerchantStatus(bot,$"Restocked {repairKits} siege repair kits", "Paid from saved coins; topped up to five at the current merchant");
                    AutonomousObjectiveAssignments.TryCompleteBetweenTaskServicesIfSatisfied(bot);
                    _nextMerchantServiceTick=now+30_000;
                    return true;
                }
            }

            eWorldServiceKind? service = AutonomousBotEconomy.GetNeededService(bot);
            int usedSlots = bot.Inventory?.CountSlots(true, eInventorySlot.FirstBackpack, eInventorySlot.LastBackpack) ?? 0;
            int capacity = (int)eInventorySlot.LastBackpack - (int)eInventorySlot.FirstBackpack + 1;
            if (service == eWorldServiceKind.Vendor || usedSlots >= capacity)
            {
                DbInventoryItem trash = AutonomousBotEconomy.FindVendorTrashCandidate(bot);
                if (trash != null && AutonomousBotEconomy.TrySellToVendor(bot, merchant, trash, out long earned))
                {
                    SetMerchantStatus(bot, $"Sold {trash.Name} to {merchant.Name}", $"Received {earned} saved copper from a real vendor");
                    AutonomousStuckWatchdog.MarkProgress(bot, eAutonomousProgressKind.Money);
                    AutonomousObjectiveAssignments.TryCompleteBetweenTaskServicesIfSatisfied(bot);
                    _nextMerchantServiceTick = now + 3_000;
                    return true;
                }
            }

            // Legacy full bags can contain a still-useful equipment upgrade.
            // Wear it first, without discarding or vending it; the displaced
            // piece becomes an ordinary backpack candidate on the next pulse.
            if (usedSlots >= capacity &&
                AutonomousBotEconomy.TryEquipBestOwnedUpgrade(bot, out DbInventoryItem equippedUpgrade))
            {
                SetMerchantStatus(bot, $"Equipped {equippedUpgrade.Name} before clearing the backpack",
                    "The replaced equipment remains in the real inventory for appraisal");
                AutonomousStuckWatchdog.MarkProgress(bot, eAutonomousProgressKind.Inventory);
                AutonomousObjectiveAssignments.TryCompleteBetweenTaskServicesIfSatisfied(bot);
                _nextMerchantServiceTick = now + 3_000;
                return true;
            }

            // An old character may carry 40 non-vendorable quest/reputation
            // objects indefinitely. Clear expendable backpack items only
            // after it reaches a merchant and no ordinary sale exists.
            // Equipped and swappable gear, instruments and money stay intact.
            if (usedSlots >= capacity &&
                AutonomousBotEconomy.TryClearBlockedBackpackAtMerchant(bot, true, out int discarded))
            {
                SetMerchantStatus(bot, $"Cleared {discarded} blocked backpack items at {merchant.Name}",
                    "No backpack item could be sold; combat gear, instruments and saved copper were kept");
                AutonomousStuckWatchdog.MarkProgress(bot, eAutonomousProgressKind.Inventory);
                AutonomousObjectiveAssignments.TryCompleteBetweenTaskServicesIfSatisfied(bot);
                _nextMerchantServiceTick = now + 30_000;
                return true;
            }

            if (_lastBetweenTaskPurchaseAssignment != bot.PersistentRecord.ObjectiveAssignmentId &&
                AutonomousBotEconomy.TryBuyUsefulVendorUpgrade(bot, merchant, out DbInventoryItem purchased, out long spent))
            {
                _lastBetweenTaskPurchaseAssignment = bot.PersistentRecord.ObjectiveAssignmentId;
                SetMerchantStatus(bot, $"Bought {purchased.Name} from {merchant.Name}", $"Spent {spent} saved copper on a legal equipment upgrade");
                AutonomousStuckWatchdog.MarkProgress(bot, eAutonomousProgressKind.Money);
                AutonomousObjectiveAssignments.TryCompleteBetweenTaskServicesIfSatisfied(bot);
                _nextMerchantServiceTick = now + 30_000 + BotRandom.Next(30_001);
                return true;
            }

            // A seam (Crafting 2.0 WP0): registered merchant steps (repairs, potions, materials) after the selling and
            // the upgrades, before the cosmetics. None is registered by default.
            if (DOL.GS.CraftingEconomy.BotServiceSeams.TryRunSteps(eWorldServiceKind.Vendor, bot, merchant, now,
                    out DOL.GS.CraftingEconomy.BotServiceResult merchantStep))
            {
                SetMerchantStatus(bot, merchantStep.Status, merchantStep.Detail);
                AutonomousStuckWatchdog.MarkProgress(bot, merchantStep.Progress);
                AutonomousObjectiveAssignments.TryCompleteBetweenTaskServicesIfSatisfied(bot);
                _nextMerchantServiceTick = now + Math.Max(1_000, merchantStep.CooldownMs);
                return true;
            }

            // Bot cosmetics (owner 2026-11-12): with the selling and the upgrades done, coin above the reserve buys its looks.
            if (AutonomousBotCosmetics.TryRestyle(bot, merchant, out string restyled, out long styleCopper))
            {
                SetMerchantStatus(bot, $"Had gear dyed and styled at {merchant.Name}", $"Spent {styleCopper} saved copper: {restyled}");
                AutonomousStuckWatchdog.MarkProgress(bot, eAutonomousProgressKind.Money);
                AutonomousObjectiveAssignments.TryCompleteBetweenTaskServicesIfSatisfied(bot);
                _nextMerchantServiceTick = now + 30_000 + BotRandom.Next(30_001);
                return true;
            }

            _nextMerchantServiceTick = now + 20_000 + BotRandom.Next(20_001);
            AutonomousBotEconomy.MarkEconomyChanged(bot.DatabaseID);
            return false;
        }

        private static void SetMerchantStatus(GameBot bot, string activity, string progress)
        {
            if (bot?.PersistentRecord == null)
                return;
            bot.PersistentRecord.Activity = activity;
            bot.PersistentRecord.CurrentGoal = "Use a real merchant with finite saved inventory and copper";
            bot.PersistentRecord.ObjectiveProgress = progress;
            bot.PersistentRecord.TargetName = string.Empty;
            bot.PersistentRecord.TravelDestination = bot.CurrentZone?.Description ?? string.Empty;
            bot.MarkAutonomousStateDirty();
        }

        private static void SetExchangeStatus(GameBot bot, string activity, string progress)
        {
            if (bot?.PersistentRecord == null)
                return;
            bot.PersistentRecord.Activity = activity;
            bot.PersistentRecord.CurrentGoal = "Use the Realm Exchange with real inventory and coin";
            bot.PersistentRecord.ObjectiveProgress = progress;
            bot.PersistentRecord.TargetName = string.Empty;
            bot.PersistentRecord.TravelDestination = bot.CurrentZone?.Description ?? string.Empty;
            bot.MarkAutonomousStateDirty();
            AutonomousStuckWatchdog.MarkProgress(bot, eAutonomousProgressKind.Objective);
        }

        /// <summary>#617: no maintenance or self-buff pulse for an autonomous gamebot in a battleground that saw an enemy person
        /// in the last few seconds (AutonomousBattlegroundTargets.HoldsMaintenance). Companions and the player are unchanged.</summary>
        private bool HoldsMaintenanceForBattlegroundEnemy() => AutonomousBattlegroundTargets.HoldsMaintenance(
            BotBody is { IsAutonomousWorldBot: true, IsPlayerLedGroup: false, IsTemporaryGroupHelper: false, IsHiredCompanion: false },
            Body != null && BattlegroundBrackets.IsBattlegroundRegion(Body.CurrentRegionID),
            _autonomousWorldController?.BattlegroundEnemyInSight == true);

        private bool TryMaintainTravelAndClassBuffs()
        {
            GameBot bot = BotBody;
            bool waitingForLeader = CompanionFollowPolicy.WaitingForLeaderToStop(bot);
            if (waitingForLeader && !CompanionFollowPolicy.CanStopForNativeTravelSpeed(bot))
                return false;
            if (bot == null || !bot.IsAlive || bot.IsOnStableMasterRoute || bot.InCombat || HasAggro ||
                bot.IsAttacking || bot.IsCasting || bot.IsStunned || bot.IsMezzed || bot.IsSilenced ||
                bot.castingComponent?.HasPendingSkillRequests == true ||
                GameLoop.GameLoopTime < _nextMaintenanceBuffTick)
                return false;
            // #617: an autonomous gamebot in a battleground with an enemy in sight neither buffs itself nor pulses its upkeep.
            if (HoldsMaintenanceForBattlegroundEnemy())
                return false;
            // #879: a Runemaster companion's group bladeturn chant has its own upkeep, in and out of a fight.
            if (TryMaintainRunemasterBladeturn())
                return true;

            bool autonomousPetUpkeep = bot.CharacterClass != null &&
                AutonomousPetSupport.OwnsPetUpkeep((eCharacterClass)bot.CharacterClass.ID);
            // #567 A1: an autonomous party walking (or just stopped) holds the buffs the formation follow would refuse.
            bool partyTravelHold = HoldsUpkeepForGroupTravel();
            List<Spell> known = (bot.MiscSpells ?? [])
                .Concat(bot.InstantMiscSpells ?? [])
                .Where(spell => spell != null && !spell.IsHarmful && spell.Level <= bot.Level &&
                                IsMaintainableClassBuff(spell) && !IsShortCombatShield(spell) &&
                                (!autonomousPetUpkeep ||
                                 spell.Target is not (eSpellTarget.PET or eSpellTarget.CONTROLLED)) &&
                                (spell.Target is not (eSpellTarget.PET or eSpellTarget.CONTROLLED) ||
                                 AutonomousPetSupport.ShouldMaintainRoutinePetBuff(spell, false)) &&
                                (!waitingForLeader || CompanionFollowPolicy.CanStopForNativeTravelSpeed(bot, spell)) &&
                                (!partyTravelHold || !CompanionFollowPolicy.IsOrdinaryBuff(bot, spell)) &&
                                !BotSongTwistPolicy.IsReservedPulse(bot, spell) &&
                                !(ManagesRunemasterBladeturn && CompanionRunemasterBladeturn.IsGroupBladeturnPulse(spell)))
                .DistinctBy(spell => spell.ID)
                .ToList();
            if (known.Count == 0)
            {
                // #567 A1: a held pass with nothing left looks again in a second, not on every think.
                if (partyTravelHold)
                    _nextMaintenanceBuffTick = GameLoop.GameLoopTime + BotTravelCastHold.HeldRecheckMilliseconds;
                CompleteCompanionPerformerBuffBatch(bot);
                return false;
            }

            bool traveling = IsMaintenanceTraveling();

            // Native helpful pulses replace one another. Recasting every
            // missing child alternated caster speed and bladeturn indefinitely,
            // stopping Runemasters/Theurgists on each cast before route work.
            // Managed performer/tank chants were already excluded above.
            int maintenancePulse = BotMaintenancePulsePolicy.Choose(known, traveling);
            IEnumerable<Spell> candidates = known
                .Where(spell => BotMaintenancePulsePolicy.CanMaintain(spell, maintenancePulse))
                .Where(spell => spell.SpellType != eSpellType.SpeedEnhancement || traveling)
                .OrderByDescending(spell => spell.SpellType == eSpellType.SpeedEnhancement && traveling)
                // Critical buffs first when concentration or power runs short (#491).
                .ThenByDescending(spell => BotBuffTargetPolicy.Priority(BotBody, spell.SpellType))
                .ThenByDescending(spell => spell.Value)
                .ThenByDescending(spell => spell.Level);

            GameLiving outOfRangeBuffTarget = null;
            foreach (Spell spell in candidates)
            {
                if (spell.HasRecastDelay && bot.GetSkillDisabledDuration(spell) > 0)
                    continue;
                if (bot.Mana < bot.PowerCost(spell))
                    continue;
                if (!bot.CanAffordConcentration(spell))
                    continue;
                if (BotBuffTargetPolicy.LeavesBaseBuff(bot, spell))
                    continue;
                if (spell.NeedInstrument && !TryEquipRealInstrument(bot, spell.InstrumentRequirement))
                    continue;

                GameLiving target = FindMissingMaintenanceTarget(spell);
                if (target == null)
                {
                    outOfRangeBuffTarget ??= FindOutOfRangeBuffTarget(spell);
                    continue;
                }
                // A pet buff just cast whose effect has not shown up yet keeps its
                // old bounded retry window; other missing buffs may go next.
                if (target == bot.ControlledBrain?.Body && spell.ID == _pendingMaintenancePetBuffId &&
                    GameLoop.GameLoopTime < _pendingMaintenancePetBuffUntil)
                    continue;
                // Bots as people WP2: now and then a person lets an expired buff stay off a while (BotBuffLapses).
                if (BuffLapses.Waits(target, spell.ID, GameLoop.GameLoopTime, (brain: this, bot, target, spell),
                        static s => BotSkillHands.BuffLapse(s.bot, s.target, s.spell, s.brain.NamedInPlay()),
                        static s => BotSkillHands.LapseStillAllowed(s.bot, s.brain.NamedInPlay())))
                    continue;

                bool companionPerformerBuff = IsStationaryTemporaryCompanionPerformer();
                if (companionPerformerBuff)
                    StopTwistedSong();
                GameObject previousTarget = bot.TargetObject;
                if (spell.CastTime > 0)
                {
                    bot.StopMovingOnPath();
                    bot.StopMoving();
                }
                bot.TargetObject = target;
                bool cast = CastCoordinatedBuff(spell, false);
                bot.TargetObject = previousTarget;
                if (cast && companionPerformerBuff)
                    _companionPerformerBuffBatch = true;
                if (cast)
                    BotSkillHands.NoteBuffCast(bot);
                bool isMainPetTarget = target == bot.ControlledBrain?.Body;
                // Pet effects can be applied asynchronously. The just-cast pet buff
                // is skipped for 15 seconds unless its effect appears (the
                // Cabalist/Enchanter pile symptom), while the next missing buff
                // follows right after the cast instead of waiting 15 seconds.
                if (cast && isMainPetTarget)
                {
                    _pendingMaintenancePetBuffId = spell.ID;
                    _pendingMaintenancePetBuffUntil = GameLoop.GameLoopTime + 15_000;
                }
                _nextMaintenanceBuffTick = GameLoop.GameLoopTime +
                    (cast ? (isMainPetTarget ? Math.Max(1_750, spell.CastTime + 500) : 1_750) : 5_000);

                // Persistent world bots must keep their route/goal scheduler
                // alive after a non-combat pet upkeep cast. The native cast
                // pipeline remains authoritative; returning false here merely
                // lets the controller run its normal movement decision for the
                // same pulse. Player-led and temporary companions retain the
                // ordinary action-priority behavior.
                if (cast && isMainPetTarget && bot.IsAutonomousWorldBot &&
                    !bot.IsPlayerLedGroup && !bot.InCombat && !HasAggro)
                    return false;

                return cast;
            }

            // Nothing castable from here, but a group member out of range still needs
            // a buff: walk toward them (not while following a moving leader).
            if (outOfRangeBuffTarget != null && !waitingForLeader && !partyTravelHold && ApproachSupportTarget(outOfRangeBuffTarget))
            {
                _nextMaintenanceBuffTick = GameLoop.GameLoopTime + 1_000;
                return true;
            }

            // A complete scan found nothing missing. Avoid rescanning the whole
            // spellbook on every lightweight AI tick (held: again within a second, #567 A1).
            _nextMaintenanceBuffTick = GameLoop.GameLoopTime + BotTravelCastHold.NextScanAfter(partyTravelHold, 8_000);
            CompleteCompanionPerformerBuffBatch(bot);
            return false;
        }

        private int _pendingMaintenancePetBuffId;
        private long _pendingMaintenancePetBuffUntil;
        private long _nextSelfBladeturnTick;

        /// <summary>The self "absorb the next hit" shields: Protecting Spirit, Barrier of Warding, Barrier of Negation and the like.</summary>
        public static bool IsSelfBladeturn(Spell spell) =>
            spell?.SpellType == eSpellType.Bladeturn && spell.Target == eSpellTarget.SELF &&
            !spell.IsPulsing && !spell.IsHarmful;

        /// <summary>Safe to stop for a cast: nothing on the aggro list, not swinging, not busy, not hit in the last 3 seconds.</summary>
        public static bool SelfBladeturnSafe(bool alive, bool hasAggro, bool attacking, bool busy,
            bool crowdControlled, long sinceAttackedMilliseconds) =>
            alive && !hasAggro && !attacking && !busy && !crowdControlled && sinceAttackedMilliseconds >= 3_000;

        /// <summary>Pure (#568 C8): aggro on the group holds the shield back, except in the "Attack spells: None" fight upkeep.</summary>
        public static bool SelfBladeturnAggroWaits(bool fight, bool hasAggro) => !fight && hasAggro;

        /// <summary>
        /// A used-up self bladeturn is recast as soon as it is safe. It used to go
        /// through the general buff upkeep, which waits for the combat flag to
        /// clear, skips offensive casters while they rest, and puts the shield
        /// behind every other long buff, so it came back long after the fight.
        /// </summary>
        /// <param name="fight">#568 C8: a hired caster set to "Attack spells:
        /// None" also puts it back up in the fight; aggro on the group is then no reason to wait (still never while hit in
        /// the last 3 s, swinging or busy).</param>
        private bool TryRestoreSelfBladeturn(bool fight = false)
        {
            GameBot bot = BotBody;
            if (bot == null || !bot.IsAlive)
                return false;
            long now = GameLoop.GameLoopTime;
            // Hold the turn while our own shield cast finishes, so a route or
            // follow order cannot cancel it.
            if (bot.IsCasting && IsSelfBladeturn(bot.castingComponent?.SpellHandler?.Spell) && !HasAggro)
                return true;
            if (now < _nextSelfBladeturnTick || bot.IsOnStableMasterRoute ||
                CompanionFollowPolicy.WaitingForLeaderToStop(bot) || EpicEncounterTactics.NoBladeturnHere(bot) ||
                !SelfBladeturnSafe(true, SelfBladeturnAggroWaits(fight, HasAggro), bot.IsAttacking,
                    bot.IsCasting || bot.castingComponent?.HasPendingSkillRequests == true,
                    bot.IsStunned || bot.IsMezzed || bot.IsSilenced,
                    now - bot.LastAttackedByEnemyTick))
                return false;

            Spell shield = (bot.MiscSpells ?? []).Concat(bot.InstantMiscSpells ?? [])
                .Where(spell => IsSelfBladeturn(spell) && spell.Level <= bot.Level)
                .OrderByDescending(spell => spell.Level)
                .FirstOrDefault();
            if (shield == null)
            {
                _nextSelfBladeturnTick = now + 10_000;
                return false;
            }
            if (LivingHasEffect(bot, shield) ||
                shield.HasRecastDelay && bot.GetSkillDisabledDuration(shield) > 0 ||
                bot.Mana < bot.PowerCost(shield))
            {
                _nextSelfBladeturnTick = now + 1_000;
                return false;
            }

            if (bot.IsRecoveryResting)
                bot.WakeRecoveryRest();
            if (shield.CastTime > 0)
            {
                bot.StopMovingOnPath();
                bot.StopMoving();
            }
            GameObject previousTarget = bot.TargetObject;
            bot.TargetObject = bot;
            bool cast = CastCoordinatedBuff(shield, false);
            bot.TargetObject = previousTarget;
            _nextSelfBladeturnTick = now + (cast ? Math.Max(1_000, shield.CastTime + 500) : 5_000);
            return cast;
        }

        /// <summary>
        /// A group member (not a pet) within support reach that lacks this group or
        /// single-target buff and is beyond its range, closest first.
        /// </summary>
        private GameLiving FindOutOfRangeBuffTarget(Spell spell)
        {
            if (Body.Group == null || spell.IsPulsing ||
                spell.Target is not (eSpellTarget.REALM or eSpellTarget.GROUP))
                return null;
            int range = spell.Target == eSpellTarget.GROUP
                ? Math.Max(350, spell.Range)
                : spell.CalculateEffectiveRange(Body);
            return Body.Group.GetMembersInTheGroup()
                .Where(member => member != Body && member.IsAlive && InSupportReach(member) &&
                    !Body.IsWithinRadius(member, range) && !LivingHasEffect(member, spell) &&
                    BotBuffTargetPolicy.Benefits(BotBody, member, spell))
                .OrderBy(member => Body.GetDistanceTo(member))
                .FirstOrDefault();
        }

        private bool IsStationaryTemporaryCompanionPerformer() =>
            IsTemporaryCompanionPerformer(BotBody) &&
            AssistedPlayer is { IsAlive: true, IsMoving: false } &&
            !BotBody.InCombat && !HasAggro && !BotBody.IsAttacking &&
            !CompanionFollowPolicy.WaitingForLeaderToStop(BotBody);

        private static bool IsTemporaryCompanionPerformer(GameBot bot) =>
            bot is { IsPlayerCompanion: true, IsPlayerLedGroup: true } &&
            IsClassicSongClass(bot);

        private void CompleteCompanionPerformerBuffBatch(GameBot bot)
        {
            if (!_companionPerformerBuffBatch || !IsTemporaryCompanionPerformer(bot))
                return;
            _companionPerformerBuffBatch = false;
            _nextSongTwistTick = 0;
        }

        private bool TryMaintainClassicSongTwist()
        {
            GameBot bot = BotBody;
            if (!IsClassicSongClass(bot) || !bot.IsAlive || HasResurrectionDuty())
                return false;

            bool temporaryCompanion = IsTemporaryCompanionPerformer(bot);
            bool ownerMoving = temporaryCompanion && AssistedPlayer?.IsMoving == true;
            if (_companionPerformerBuffBatch && temporaryCompanion)
            {
                if (ownerMoving || bot.InCombat || HasAggro || bot.IsAttacking)
                    CompleteCompanionPerformerBuffBatch(bot);
                else
                    return false;
            }

            if (bot.IsOnStableMasterRoute || bot.IsCasting ||
                bot.castingComponent.HasPendingSkillRequests ||
                bot.IsStunned || bot.IsMezzed || bot.IsSilenced ||
                GameLoop.GameLoopTime < _nextSongTwistTick)
                return false;

            bool groupedSupport = bot.Group?.MemberCount > 1;
            if (GameLoop.GameLoopTime >= _nextInstrumentKitCheck)
            {
                _nextInstrumentKitCheck = GameLoop.GameLoopTime + 60_000;
                if (BotStarterInstruments.Ensure(bot) && bot.IsAutonomousWorldBot)
                    AutonomousBotStatusPersistence.Queue(bot, true);
            }
            // Enhanced rest already verifies actual attacks, aggro, harmful
            // casts and pet/group combat. A lingering combat flag after the
            // fight must not stop the resting performer's harmless songs.
            bool immediateCombat = !bot.IsEnhancedResting && (bot.InCombat || HasAggro || bot.IsAttacking);

            // Bard and Skald preserve the last song's child buff, swap back to
            // their legal melee weapon, and fight in both solo and group play.
            // Autonomous Minstrels and grouped companions swap to melee;
            // only the legacy ungrouped companion keeps its ranged posture.
            // None of the three becomes a passive
            // support-only actor merely because a group exists.
            bool minstrelAtRange = !groupedSupport && !UsesMinstrelHybridCombat && (eCharacterClass)bot.CharacterClass.ID == eCharacterClass.Minstrel &&
                                    !IsUnderImmediateMeleePressure();
            // #860 item 6: in a raid or epic fight a Minstrel or Bard switches to its power-regeneration song while a healer of its
            // party is short of power (RaidHealerPower); every other fight keeps the song it held, as before.
            bool raidPowerSong = immediateCombat && !minstrelAtRange && RaidPowerSongDue(bot);
            if (immediateCombat && !minstrelAtRange && !raidPowerSong)
            {
                // A combat song (not the speed song) plays on through the fight; a grouped performer whose song needs
                // its instrument keeps it in hand.
                StopTwistedSong(preserveCombatSongs: true);
                if (!HasActiveCombatSongInstrument())
                    SwitchToUsableMeleeWeapon();
                _nextSongTwistTick = GameLoop.GameLoopTime + 1_000;
                return false;
            }

            bool traveling = bot.IsMoving || bot.IsReturningAfterRelease ||
                             bot.Group?.LivingLeader?.IsMoving == true ||
                             bot.PersistentRecord?.Activity?.Contains("travel", StringComparison.OrdinalIgnoreCase) == true ||
                             bot.PersistentRecord?.Activity?.Contains("walking", StringComparison.OrdinalIgnoreCase) == true;

            // Hold one song for the situation, like a player (owner 2026-10-30): no twisting a second song in and out.
            long now = GameLoop.GameLoopTime;
            bool moving = traveling || ownerMoving;
            if (moving)
            {
                if (_songMovingSince == 0) _songMovingSince = now;
                _songStoppedSince = 0;
            }
            else
            {
                _songMovingSince = 0;
                if (_songStoppedSince == 0) _songStoppedSince = now;
            }
            _songTraveling = moving
                ? ownerMoving || now - _songMovingSince >= BotSongTwistPolicy.TravelAfterMovingMilliseconds || _songTraveling
                : _songTraveling && now - _songStoppedSince < BotSongTwistPolicy.StayTravelingMilliseconds;

            Dictionary<eSpellType, Spell> songsByType = (bot.MiscSpells ?? [])
                .Concat(bot.InstantMiscSpells ?? [])
                .Where(spell => spell != null && spell.IsPulsing && !spell.IsHarmful &&
                                spell.Level <= bot.Level && IsMaintainableClassBuff(spell))
                .GroupBy(spell => spell.SpellType)
                .ToDictionary(group => group.Key, group => group
                    .OrderByDescending(spell => groupedSupport && spell.Target is eSpellTarget.GROUP or eSpellTarget.REALM)
                    .ThenByDescending(spell => spell.Level)
                    .ThenByDescending(spell => spell.Value).First());

            // The real pulse may have ended from interruption or lack of power.
            ECSPulseEffect activePulse = Body.effectListComponent.GetPulseEffects()
                .FirstOrDefault(effect => !effect.IsEnding && !effect.IsEnded &&
                    effect.SpellHandler?.Spell is Spell activeSpell && activeSpell.IsPulsing &&
                    !activeSpell.IsHarmful && IsMaintainableClassBuff(activeSpell));
            _activeTwistedSongId = activePulse?.SpellHandler.Spell.ID ?? 0;
            eSpellType? activeType = activePulse?.SpellHandler.Spell.SpellType;

            GameLiving[] audience = bot.Group?.GetMembersInTheGroup()
                .Where(member => member.IsAlive && member.CurrentRegionID == bot.CurrentRegionID &&
                                 bot.IsWithinRadius(member, 2000)).ToArray() ?? [bot];
            eSpellType? wanted = raidPowerSong ? eSpellType.PowerRegenBuff : BotSongTwistPolicy.PerformerHold(_songTraveling, immediateCombat,
                audience.Any(member => Short(member, m => m.MaxMana > 0 && m.ManaPercent < 85)),
                audience.Any(member => Short(member, m => m.HealthPercent < 85)),
                audience.Any(member => Short(member, m => m.EndurancePercent < 85)),
                songsByType.Keys, activeType);
            Spell song = wanted is { } type ? songsByType[type] : null;
            if (song == null || song.ID == _activeTwistedSongId)
            {
                _nextSongTwistTick = now + (song == null ? 4_000 : 1_000);
                return false;
            }
            // a held song stays at least HoldMilliseconds; starting to travel may always switch to speed
            if (activePulse != null && now < _songHoldUntil && song.SpellType != eSpellType.SpeedEnhancement)
            {
                _nextSongTwistTick = Math.Min(_songHoldUntil, now + 1_000);
                return false;
            }
            if (bot.Mana < bot.PowerCost(song) || bot.GetSkillDisabledDuration(song) > 0)
            {
                _nextSongTwistTick = now + 1_000;
                return false;
            }

            if (song.NeedInstrument && !TryEquipRealInstrument(bot, song.InstrumentRequirement))
            {
                _nextSongTwistTick = GameLoop.GameLoopTime + 5_000;
                return false;
            }

            // Switching away from an instrument ends that song's source, but
            // not its lingering child buffs. Otherwise let the native effect
            // list replace the old source only when the new song actually takes;
            // an asynchronously rejected request must not silence the anchor.
            if (activePulse?.SpellHandler.Spell is Spell previousSong && previousSong.NeedInstrument &&
                bot.ActiveWeapon?.DPS_AF != previousSong.InstrumentRequirement)
                activePulse.End();

            GameObject previousTarget = bot.TargetObject;
            GameLiving target = FindMissingMaintenanceTarget(song) ?? bot;
            bot.TargetObject = target;
            bool cast = bot.CastSpell(song, m_mobSpellLine, false);
            bot.TargetObject = previousTarget;
            if (cast)
            {
                _activeTwistedSongId = song.ID;
                _songHoldUntil = GameLoop.GameLoopTime + BotSongTwistPolicy.HoldMilliseconds;
                if (raidPowerSong)
                    RaidHealerPowerLog.Song(bot, GameLoop.GameLoopTime);
            }

            // Actual casts, child lifetimes and skill reuse own the timing, not
            // a fixed two-second toggle. No additional timer/service is created.
            _nextSongTwistTick = GameLoop.GameLoopTime + (cast ? 250 : 1_000);
            // Queuing a legal mobile song must not consume the movement turn.
            // Cast selectors still see the pending/active request and cannot
            // enqueue another spell; follow/route decisions may run alongside it.
            return cast && !immediateCombat && !BotSongTwistPolicy.IsMobileSong(bot, song);
        }

        // A member whose stats can't be read (not fully in the world yet) counts as short of nothing.
        private static bool Short(GameLiving member, Func<GameLiving, bool> test)
        {
            try { return test(member); }
            catch (Exception) { return false; }
        }

        private long SongRemainingMilliseconds(Spell song)
        {
            eEffect type = EffectHelper.GetEffectFromSpell(song);
            IEnumerable<GameLiving> members = song.Target is eSpellTarget.GROUP or eSpellTarget.REALM
                ? Body.Group?.GetMembersInTheGroup() ?? [Body] : [Body];
            return members.Where(member => member.IsAlive && Body.IsWithinRadius(member, Math.Max(350, song.Range)))
                .Select(member => member.effectListComponent.GetSpellEffects(type)
                    .Where(effect => (effect.IsActive || effect.IsStarting) && !effect.IsEnding &&
                        effect.SpellHandler?.Spell.SpellType == song.SpellType)
                    .Select(effect => effect.Duration == 0 ? long.MaxValue : Math.Max(0, effect.ExpireTick - GameLoop.GameLoopTime))
                    .DefaultIfEmpty(0).Max())
                .DefaultIfEmpty(0).Min();
        }

        private void TryMaintainTankChant()
        {
            GameBot bot = BotBody;
            if (bot?.CharacterClass == null ||
                (eCharacterClass)bot.CharacterClass.ID is not (eCharacterClass.Paladin or eCharacterClass.Warden) ||
                !bot.IsAlive || bot.IsOnStableMasterRoute || bot.IsCasting || HasResurrectionDuty() ||
                bot.castingComponent.HasPendingSkillRequests || bot.IsCrowdControlled || bot.IsSilenced ||
                GameLoop.GameLoopTime < _nextSongTwistTick)
                return;

            _nextSongTwistTick = GameLoop.GameLoopTime + 750;
            List<Spell> chants = (bot.MiscSpells ?? []).Concat(bot.InstantMiscSpells ?? [])
                .Where(spell => spell?.Level <= bot.Level && BotSongTwistPolicy.IsManagedSong(bot, spell))
                .GroupBy(spell => spell.SpellType)
                .Select(group => group.OrderByDescending(spell => spell.Level).First()).ToList();
            // No pulsing bladeturn by a fighting Legion (he eats it and blasts after five): the chant goes to another anchor.
            if (EpicEncounterTactics.NoBladeturnHere(bot)) chants.RemoveAll(spell => spell.SpellType == eSpellType.Bladeturn);
            if (chants.Count == 0) return;
            Spell active = bot.effectListComponent.GetPulseEffects()
                .FirstOrDefault(effect => !effect.IsEnding && !effect.IsEnded &&
                    BotSongTwistPolicy.IsManagedSong(bot, effect.SpellHandler?.Spell))?.SpellHandler.Spell;
            Spell chosen;
            if ((eCharacterClass)bot.CharacterClass.ID == eCharacterClass.Warden)
            {
                bool combat = bot.InCombat || HasAggro || bot.IsAttacking ||
                    bot.Group?.GetMembersInTheGroup().Any(member => member.IsAlive &&
                        member.CurrentRegionID == bot.CurrentRegionID &&
                        bot.IsWithinRadius(member, GROUP_DEFENSE_ASSIST_RADIUS) && member.InCombat) == true;
                bool traveling = bot.IsMoving || bot.IsReturningAfterRelease || bot.Group?.LivingLeader?.IsMoving == true;
                // #1045: an autonomous Warden keeps its travel chant through short stops (a cast, a turn, a route pause).
                // Wardens never run the performers' song hold, so its travel fields serve here. Companions and Wardens in a
                // player's group follow the player's own movement, as before.
                if (bot.IsAutonomousWorldBot && !bot.IsPlayerLedGroup && !bot.IsPlayerCompanion)
                {
                    bool routeIntent = traveling || bot.movementComponent is { IsDestinationValid: true, IsAtDestination: false };
                    traveling = _songTraveling = BotSongTwistPolicy.KeepWardenTravelAnchor(routeIntent, GameLoop.GameLoopTime,
                        _songTraveling, ref _songStoppedSince);
                }
                eSpellType anchor = BotSongTwistPolicy.WardenAnchor(traveling, combat,
                    bot.Group?.MemberCount > 1, chants.Any(spell => spell.SpellType == eSpellType.Bladeturn));
                // A faster speed in the group (a performer's song) replaces the
                // Warden's travel chant; it keeps bladeturn or damage add instead.
                Spell speedChant = chants.FirstOrDefault(spell => spell.SpellType == eSpellType.SpeedEnhancement);
                if (anchor == eSpellType.SpeedEnhancement && speedChant != null && GroupmateHasStrongerSpeed(speedChant))
                {
                    chants.Remove(speedChant);
                    anchor = eSpellType.Bladeturn;
                }
                chosen = chants.FirstOrDefault(spell => spell.SpellType == anchor) ??
                    chants.FirstOrDefault(spell => spell.SpellType == eSpellType.Bladeturn) ??
                    chants.FirstOrDefault(spell => spell.SpellType == eSpellType.DamageAdd);
                // No PBT round trips: its native recast can exceed child lifetime.
                // Wait for the selected anchor; do not spam/toggle the active one.
            }
            else
            {
                // A Paladin holds one chant, grouped or solo (owner 2026-10-30: endurance in a fight, no cycling):
                // endurance, else damage add, else armor. Each recast replays the chant's sound.
                eSpellType held = BotSongTwistPolicy.PaladinHold(chants.Select(spell => spell.SpellType).ToHashSet());
                chosen = chants.FirstOrDefault(spell => spell.SpellType == held);
            }

            if (chosen == null || chosen.ID == active?.ID || bot.GetSkillDisabledDuration(chosen) > 0 ||
                bot.Mana < bot.PowerCost(chosen)) return;
            GameObject oldTarget = bot.TargetObject;
            try
            {
                bot.TargetObject = bot;
                bot.CastSpell(chosen, m_mobSpellLine, false);
            }
            finally { bot.TargetObject = oldTarget; }
        }

        private bool IsUnderImmediateMeleePressure() =>
            AggroList.Keys.Any(attacker => attacker?.IsAlive == true &&
                                           Body.IsWithinRadius(attacker, Body.MeleeAttackRange + 35));

        private void StopTwistedSong(bool preserveCombatSongs = false)
        {
            if (Body == null)
                return;

            // End the maintained pulse, not the short-duration child buffs it
            // already applied. Scanning also adopts/corrects a song that was
            // started before this brain began tracking its rotation.
            // preserveCombatSongs: a melee hit or the start of a fight keeps a combat song playing, as a player does;
            // only the speed song and the rest stop.
            _activeTwistedSongId = 0;
            foreach (ECSPulseEffect active in Body.effectListComponent.GetPulseEffects()
                         .Where(effect => effect?.SpellHandler?.Spell is Spell spell &&
                                          spell.IsPulsing && !spell.IsHarmful &&
                                          IsMaintainableClassBuff(spell))
                         .ToList())
            {
                if (preserveCombatSongs && !active.IsEnding && !active.IsEnded && PreserveCombatSong(active.SpellHandler.Spell))
                    _activeTwistedSongId = active.SpellHandler.Spell.ID;
                else
                    active.End();
            }
        }

        /// <summary>A Bard's, Minstrel's or Skald's managed song, other than the speed song, plays on in a fight.</summary>
        private bool PreserveCombatSong(Spell spell) => PreservesCombatSong(BotBody, spell);

        public static bool PreservesCombatSong(GameBot bot, Spell spell) =>
            IsClassicSongClass(bot) && spell != null && spell.SpellType != eSpellType.SpeedEnhancement &&
            BotSongTwistPolicy.IsManagedSong(bot, spell);

        /// <summary>
        /// A song that needs its instrument stops on the next pulse once the instrument is put away (SpellHandler pulse
        /// check). A grouped performer keeps it in hand and plays on; a solo one has nobody else to fight for it, so it
        /// still draws its weapon.
        /// </summary>
        private bool KeepsCombatSongInstrument(Spell spell) =>
            spell?.NeedInstrument == true && PreserveCombatSong(spell) && BotBody?.Group?.MemberCount > 1 &&
            Body.ActiveWeapon is { Object_Type: (int)eObjectType.Instrument };

        private bool HasActiveCombatSongInstrument() =>
            IsClassicSongClass(BotBody) &&
            Body.effectListComponent.GetPulseEffects().Any(effect => !effect.IsEnding && !effect.IsEnded &&
                KeepsCombatSongInstrument(effect.SpellHandler?.Spell));

        /// <summary>Paladins and Wardens chant while they melee: a hit never stops the chant.</summary>
        public static bool KeepsChantInMelee(GameBot bot) => bot?.CharacterClass != null &&
            (eCharacterClass)bot.CharacterClass.ID is eCharacterClass.Paladin or eCharacterClass.Warden;

        private static bool IsClassicSongClass(GameBot bot) => bot?.CharacterClass != null &&
            IsClassicSongClass((eCharacterClass)bot.CharacterClass.ID);

        public static bool IsClassicSongClass(eCharacterClass characterClass) => characterClass is
            eCharacterClass.Bard or eCharacterClass.Minstrel or eCharacterClass.Skald;

        private GameLiving FindMissingMaintenanceTarget(Spell spell)
        {
            if (spell.Target is eSpellTarget.PET or eSpellTarget.CONTROLLED)
            {
                GameLiving pet = Body.ControlledBrain?.Body;
                return pet?.IsAlive == true && Body.IsWithinRadius(pet, Math.Max(350, spell.Range)) && !LivingHasEffect(pet, spell)
                    ? pet
                    : null;
            }

            if (spell.Target == eSpellTarget.SELF)
                return LivingHasEffect(Body, spell) ? null : Body;

            if (spell.Target == eSpellTarget.GROUP)
            {
                // A moving native-speed companion only needs to start its own
                // pulse. A group member briefly missing the child effect is
                // not grounds to stop again and restart the three-second cast.
                if (CompanionFollowPolicy.IsNativeCompanionTravelSpeed(BotBody, spell))
                    return LivingHasEffect(Body, spell) ? null : Body;
                IEnumerable<GameLiving> members = Body.Group?.GetMembersInTheGroup() ?? [Body];
                return members.Any(member => member.IsAlive && Body.IsWithinRadius(member, Math.Max(350, spell.Range)) &&
                                             !LivingHasEffect(member, spell) && BotBuffTargetPolicy.Benefits(BotBody, member, spell)) ||
                       FindMissingPartyPetBuffTarget(spell) != null
                    ? Body
                    : null;
            }

            if (spell.Target == eSpellTarget.REALM)
            {
                if (!spell.IsPulsing)
                    return FindRandomMissingRealmBuffTarget(spell, 350);
                if (!LivingHasEffect(Body, spell) && BotBuffTargetPolicy.Benefits(BotBody, Body, spell))
                    return Body;
                return Body.Group?.GetMembersInTheGroup()
                    .FirstOrDefault(member => member != Body && member.IsAlive &&
                                              Body.IsWithinRadius(member, Math.Max(350, spell.Range)) &&
                                              !LivingHasEffect(member, spell) &&
                                              BotBuffTargetPolicy.Benefits(BotBody, member, spell)) ?? FindMissingPartyPetBuffTarget(spell);
            }

            return null;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, BotBuffReservations<GameLiving>> BuffClaims = new();

        /// <summary>This caster's lapsed buffs (Bots as people WP2).</summary>
        private readonly BotBuffLapses<GameLiving> BuffLapses = new();

        /// <summary>
        /// Whether a named monster is in play for this bot (Bots as people WP2: no buff lapse at a boss): its ordered or
        /// committed pull, or anything on its aggro list. BotSkillHands adds its own and its groupmates' targets. Read at a
        /// lapse decision and while one runs only.
        /// </summary>
        internal bool NamedInPlay()
        {
            if (BotSkillHands.IsNamed(ActiveOrderedPullTarget) || BotSkillHands.IsNamed(_committedDungeonPull))
                return true;
            foreach (GameLiving living in AggroList.Keys)
                if (BotSkillHands.IsNamed(living))
                    return true;
            return false;
        }

        private GameLiving FindRandomMissingRealmBuffTarget(Spell spell, int minimumRange = 0)
        {
            Group group = Body.Group;
            var claims = group == null ? null : BuffClaims.GetValue(AutonomousRealmRaid.SupportScope(BotBody), _ => new());
            int family = (int)EffectHelper.GetEffectFromSpell(spell);
            long now = GameLoop.GameLoopTime;
            int range = Math.Max(minimumRange, spell.CalculateEffectiveRange(Body));
            IEnumerable<GameLiving> members = spell.Target == eSpellTarget.REALM ? AutonomousRealmRaid.SupportMembers(BotBody) : group?.GetMembersInTheGroup() ?? [Body];
            // One pool: players, companions, world bots and valid attached pets.
            // Do not leave pets until every humanoid has been processed first.
            // Only targets the buff does something for (#491): no power regen or
            // acuity on a class without a use for it, no regen buffs on pets.
            List<GameLiving> pool = members.Concat(BotGroupPetBuffTargets.Enumerate(BotBody, spell))
                .Where(target => target != null && target.IsAlive && Body.IsWithinRadius(target, range) &&
                    !LivingHasEffect(target, spell) && !(claims?.IsReserved(target, family, now) ?? false) &&
                    BotBuffTargetPolicy.Benefits(BotBody, target, spell))
                .ToList();
            // #571 step 4: a companion or a bot in a player's group buffs by job (tanks, melee, healers,
            // casters; pets last), or by the hired companion's "Buff priority" AI option.
            if (BotBuffTargetPolicy.UsesPlayerGroupRules(BotBody))
            {
                int buffPriority = CompanionOptions165.Choice(BotBody, CompanionOptions165.BuffPriorityKey);
                GameLiving chosen = BotBuffReservations<GameLiving>.ChooseBest(pool, _ => true,
                    target => BotBuffTargetPolicy.TargetRank(target, spell.SpellType, buffPriority));
                // #879: a pet only once no character in reach still lacks a buff of this caster.
                return chosen != null && !PetMayTake(chosen, spell) ? null : chosen;
            }
            // STR/CON and DEX/QUI reach the tanks and melee damage dealers before the casters.
            return BotBuffReservations<GameLiving>.Choose(pool, target =>
                       BotBuffTargetPolicy.PreferredSpecTarget(spell.SpellType,
                           BotBuffTargetPolicy.KindOf(target, out ICharacterClass cls), cls?.ClassType ?? eClassType.ListCaster)) ??
                   BotBuffReservations<GameLiving>.Choose(pool, _ => true);
        }

        private bool CastCoordinatedBuff(Spell spell, bool? queued = null)
        {
            Group group = Body.Group;
            GameLiving target = Body.TargetObject as GameLiving;
            bool shared = group != null && target != null && spell.Target == eSpellTarget.REALM &&
                !spell.IsPulsing && IsMaintainableClassBuff(spell);
            BotBuffReservations<GameLiving> claims = shared ? BuffClaims.GetValue(AutonomousRealmRaid.SupportScope(BotBody), _ => new()) : null;
            int family = shared ? (int)EffectHelper.GetEffectFromSpell(spell) : 0;
            if (shared && (LivingHasEffect(target, spell) ||
                !claims.TryReserve(Body, target, family, GameLoop.GameLoopTime, spell.CastTime)))
                return false;
            bool cast = false;
            try
            {
                cast = queued.HasValue ? Body.CastSpell(spell, m_mobSpellLine, queued.Value) : Body.CastSpell(spell, m_mobSpellLine);
                return cast;
            }
            finally
            {
                if (shared && !cast) claims.Release(Body, target, family);
            }
        }

        /// <summary>
        /// #879: whether this pet may take the buff now (<see cref="BotBuffTargetPolicy.PetMayTake"/>): in a player's group,
        /// not while a character within reach still lacks one of this caster's realm or group buffs that would help it.
        /// </summary>
        private bool PetMayTake(GameLiving target, Spell spell)
        {
            BotBuffTargetPolicy.TargetKind kind = BotBuffTargetPolicy.KindOf(target, out _);
            bool playerGroupRules = BotBuffTargetPolicy.UsesPlayerGroupRules(BotBody);
            if (BotBuffTargetPolicy.PetMayTake(kind, spell.Target, playerGroupRules, false))
                return true;
            return BotBuffTargetPolicy.PetMayTake(kind, spell.Target, playerGroupRules, CharacterStillMissesABuff());
        }

        /// <summary>#879: a character of the group (player, companion or gamebot) within reach lacks a buff this caster gives.</summary>
        private bool CharacterStillMissesABuff()
        {
            GameBot bot = BotBody;
            if (bot?.Group == null)
                return false;
            List<GameLiving> characters = bot.Group.GetMembersInTheGroup()
                .Where(member => member != null && member.IsAlive && member.ObjectState == GameObject.eObjectState.Active &&
                    member.CurrentRegionID == bot.CurrentRegionID &&
                    BotBuffTargetPolicy.KindOf(member, out _) == BotBuffTargetPolicy.TargetKind.Character)
                .ToList();
            foreach (Spell buff in (bot.MiscSpells ?? []).Concat(bot.InstantMiscSpells ?? []))
            {
                if (!BotBuffTargetPolicy.CountsForCharacters(buff, bot.Level) || !IsMaintainableClassBuff(buff) ||
                    IsShortCombatShield(buff) || BotBuffTargetPolicy.LeavesBaseBuff(bot, buff))
                    continue;
                int range = Math.Max(350, buff.Target == eSpellTarget.GROUP ? buff.Range : buff.CalculateEffectiveRange(bot));
                foreach (GameLiving member in characters)
                    if (bot.IsWithinRadius(member, range) && !LivingHasEffect(member, buff) &&
                        BotBuffTargetPolicy.Benefits(bot, member, buff))
                        return true;
            }
            return false;
        }

        private GameLiving FindMissingPartyPetBuffTarget(Spell spell)
        {
            GameNPC pet = BotGroupPetBuffTargets.Enumerate(BotBody, spell)
                .FirstOrDefault(candidate => !LivingHasEffect(candidate, spell) && BotBuffTargetPolicy.Benefits(BotBody, candidate, spell) &&
                    PetMayTake(candidate, spell));
            // Native group spells fan out from the caster; realm buffs target one pet.
            return pet == null ? null : spell.Target == eSpellTarget.GROUP ? Body : pet;
        }

        internal static bool TryEquipRealInstrument(GameLiving bot, int requiredInstrument)
        {
            bool CorrectInstrument(DbInventoryItem item) =>
                item?.Object_Type == (int)eObjectType.Instrument &&
                (requiredInstrument <= 0 || item.DPS_AF == requiredInstrument);

            if (CorrectInstrument(bot.ActiveWeapon))
                return true;

            DbInventoryItem distance = bot.Inventory?.GetItem(eInventorySlot.DistanceWeapon);
            if (CorrectInstrument(distance))
            {
                bot.SwitchWeapon(eActiveWeaponSlot.Distance);
                return true;
            }

            DbInventoryItem twoHand = bot.Inventory?.GetItem(eInventorySlot.TwoHandWeapon);
            if (CorrectInstrument(twoHand))
            {
                bot.SwitchWeapon(eActiveWeaponSlot.TwoHanded);
                return true;
            }

            DbInventoryItem packed = bot.Inventory?.AllItems.FirstOrDefault(item =>
                item != null && item.SlotPosition >= (int)eInventorySlot.FirstBackpack &&
                item.SlotPosition <= (int)eInventorySlot.LastBackpack && CorrectInstrument(item));
            if (packed != null && bot.Inventory.MoveItem(
                    (eInventorySlot)packed.SlotPosition,
                    eInventorySlot.TwoHandWeapon,
                    packed.Count))
            {
                bot.SwitchWeapon(eActiveWeaponSlot.TwoHanded);
                return CorrectInstrument(bot.ActiveWeapon);
            }

            return false;
        }

        /// <summary>
        /// The Spiritmaster's one-minute damage shields (Boon of the Fallen and
        /// its ranks). Cast as routine upkeep they ran out before the next fight
        /// and cost the bot a 4-second cast each time, so they are cast only in
        /// combat. Pet focus shields (pulsing) and longer shields are unchanged.
        /// </summary>
        public static bool IsShortCombatShield(Spell spell) =>
            spell?.SpellType == eSpellType.DamageShield && !spell.IsConcentration && !spell.IsPulsing &&
            spell.Target != eSpellTarget.PET && spell.Duration > 0 && spell.Duration <= 60_000;

        /// <summary>
        /// In a fight: shield the pet that is fighting. One cast per expiry, never out of combat. The bot no longer
        /// shields itself when attacked (#1153: the shield's damage breaks roots); a self or group shield is never cast.
        /// </summary>
        private bool TryShortCombatShield()
        {
            if (Body.MiscSpells == null || Body.IsCasting || !Body.CanCastMiscSpells || Body.TargetObject is not GameLiving enemy)
                return false;

            Spell shield = Body.MiscSpells
                .Where(spell => IsShortCombatShield(spell) && !AutonomousPetSupport.RequiresManagedPetFocusShield(BotBody, spell) &&
                                !BotBuffTargetPolicy.HeldBack(spell) && CanCastDefensiveSpell(spell))
                .OrderByDescending(spell => spell.Level)
                .FirstOrDefault();
            if (shield == null)
                return false;

            GameLiving pet = Body.ControlledBrain?.Body;
            GameLiving target =
                pet != null && pet.IsAlive && pet.InCombat && !LivingHasEffect(pet, shield) &&
                Body.IsWithinRadius(pet, shield.CalculateEffectiveRange(Body)) ? pet :
                Body.InCombat && enemy.TargetObject == Body && !LivingHasEffect(Body, shield) &&
                !BotBuffTargetPolicy.KeptOffCharacters(shield.SpellType) ? Body : null;
            if (target == null)
                return false;

            GameObject oldTarget = Body.TargetObject;
            Body.TargetObject = target;
            bool cast = Body.CastSpell(shield, m_mobSpellLine);
            Body.TargetObject = oldTarget;
            return cast;
        }

        internal static bool IsMaintainableClassBuff(Spell spell) => spell?.SpellType switch
        {
            eSpellType.SpeedEnhancement or
            eSpellType.BodySpiritEnergyBuff or eSpellType.HeatColdMatterBuff or
            eSpellType.SpiritResistBuff or eSpellType.EnergyResistBuff or eSpellType.HeatResistBuff or
            eSpellType.ColdResistBuff or eSpellType.BodyResistBuff or eSpellType.MatterResistBuff or
            eSpellType.AllMagicResistBuff or eSpellType.EnduranceRegenBuff or eSpellType.PowerRegenBuff or
            eSpellType.AblativeArmor or eSpellType.AcuityBuff or eSpellType.AFHitsBuff or
            eSpellType.ArmorAbsorptionBuff or eSpellType.BaseArmorFactorBuff or eSpellType.SpecArmorFactorBuff or
            eSpellType.PaladinArmorFactorBuff or eSpellType.Buff or eSpellType.CelerityBuff or
            eSpellType.ConstitutionBuff or eSpellType.CourageBuff or eSpellType.CrushSlashTrustBuff or
            eSpellType.DexterityBuff or eSpellType.DexterityQuicknessBuff or eSpellType.EffectivenessBuff or
            eSpellType.FatigueConsumptionBuff or eSpellType.FlexibleSkillBuff or eSpellType.HasteBuff or
            eSpellType.HealthRegenBuff or eSpellType.HeroismBuff or eSpellType.MagicResistBuff or
            eSpellType.MeleeDamageBuff or eSpellType.MLABSBuff or eSpellType.ParryBuff or
            eSpellType.PowerHealthEnduranceRegenBuff or eSpellType.StrengthBuff or
            eSpellType.StrengthConstitutionBuff or eSpellType.SuperiorCourageBuff or
            eSpellType.ToHitBuff or eSpellType.WeaponSkillBuff or eSpellType.DamageAdd or
            eSpellType.OffensiveProc or eSpellType.DefensiveProc or eSpellType.DamageShield or
            eSpellType.Bladeturn => true,
            _ => false
        };

        /// <summary>
        /// Another living groupmate provides a faster speed: a bot that knows one
        /// (it will run it), or a real player who is running one right now.
        /// </summary>
        private bool GroupmateHasStrongerSpeed(Spell speed)
        {
            // #1139: read the group once; a disband on another service nulls it between a check and a second read.
            List<GameLiving> members = BotGroupSupport.MembersOfGroup(() => Body?.Group);
            if (members.Count == 0 || speed == null)
                return false;
            foreach (GameLiving member in members)
            {
                if (member == Body || !member.IsAlive)
                    continue;
                if (member is GamePlayer player)
                {
                    if (player.effectListComponent.GetPulseEffects().Any(effect =>
                            !effect.IsEnding && !effect.IsEnded &&
                            effect.SpellHandler?.Spell is Spell running &&
                            running.SpellType == eSpellType.SpeedEnhancement && running.Value > speed.Value))
                        return true;
                    continue;
                }
                if (member is not GameBot mate)
                    continue;
                if ((mate.MiscSpells ?? []).Concat(mate.InstantMiscSpells ?? [])
                    .Any(spell => spell != null && spell.SpellType == eSpellType.SpeedEnhancement &&
                                  spell.Level <= mate.Level && spell.Value > speed.Value))
                    return true;
            }
            return false;
        }

        private eAutonomousThinkMode CurrentThinkMode() => HasAggro || Body?.InCombat == true
                ? eAutonomousThinkMode.Combat
                : BotBody?.IsPlayerLedGroup == true
                    ? eAutonomousThinkMode.PlayerLed
                    : BotBody?.IsRecoveryResting == true
                        ? eAutonomousThinkMode.Resting
                        : Body?.IsMoving == true || AutonomousGroupMotion.GroupTraveling(BotBody)
                            ? eAutonomousThinkMode.Travel
                            : eAutonomousThinkMode.Planning;

        private eAutonomousFidelity CurrentFidelity()
        {
            if (BotBody?.IsPlayerLedGroup == true)
                return eAutonomousFidelity.NearbyHuman;

            long now = GameLoop.GameLoopTime;
            if (now < _nextFidelityCheckTick)
                return _cachedFidelity;
            _nextFidelityCheckTick = now + 5_000 + (Body?.ObjectID ?? 0) % 1_500;
            if (Body?.IsVisibleToPlayers != true)
                return _cachedFidelity = eAutonomousFidelity.Efficient;
            return _cachedFidelity = Body.GetPlayersInRadius(6000).Count > 0
                ? eAutonomousFidelity.NearbyHuman
                : eAutonomousFidelity.Standard;
        }

        public override void KillFSM()
        {
            FSM.KillFSM();
        }

        public override void Notify(DOLEvent e, object sender, EventArgs args)
        {
            if (e == GameLivingEvent.AttackedByEnemy && args is AttackedByEnemyEventArgs attackArgs)
            {
                OnAttackedByEnemy(attackArgs.AttackData);
            }
        }

        #endregion

        #region FSM States

        private class BotState : FSMState
        {
            protected BotBrain _brain;

            public BotState(BotBrain brain) : base()
            {
                _brain = brain;
            }

            public override void Enter() { }
            public override void Exit() { }
            public override void Think() { }
        }

        private class BotState_Idle : BotState
        {
            public BotState_Idle(BotBrain brain) : base(brain)
            {
                StateType = eFSMStateType.IDLE;
            }

            public override void Enter()
            {
                if (_brain.Body != null)
                {
                    _brain.Body.StopFollowing();
                    _brain.Body.StopAttack();
                }
            }

            public override void Think()
            {
                _brain.AlreadyCheckedHeals = false;

                if (_brain.HasAggro)
                {
                    _brain.FSM.SetCurrentState(eFSMStateType.AGGRO);
                    return;
                }

                GamePlayer leader = _brain.AssistedPlayer;
                if (leader != null && leader.IsAlive)
                {
                    // Check if owner is attacking something
                    if (leader.TargetObject is GameLiving ownerTarget
                        && !BotPartyRoles.IsSupport(_brain.BotBody)
                        && PlayerLedPullCoordinator.Available(_brain.BotBody, leader)
                        && _brain.Body.IsWithinRadius(ownerTarget, GROUP_DEFENSE_ASSIST_RADIUS)
                        && (leader.IsAttacking || (leader.IsCasting && leader.castingComponent?.SpellHandler?.Spell?.IsHarmful == true))
                        && _brain.CanAggroTarget(ownerTarget))
                    {
                        _brain.AddToAggroList(ownerTarget, 1);
                        _brain.FSM.SetCurrentState(eFSMStateType.AGGRO);
                        return;
                    }

                    if (!_brain.Body.IsWithinRadius(leader, 650))
                    {
                        _brain.FSM.SetCurrentState(eFSMStateType.FOLLOW);
                        return;
                    }
                }

                _brain.CheckSpells(eCheckSpellType.Defensive);
            }
        }

        private class BotState_Follow : BotState
        {
            public BotState_Follow(BotBrain brain) : base(brain)
            {
                StateType = eFSMStateType.FOLLOW;
            }

            public override void Enter()
            {
                _brain.FollowFormation();
            }

            public override void Think()
            {
                _brain.AlreadyCheckedHeals = false;

                if (_brain.HasAggro)
                {
                    _brain.FSM.SetCurrentState(eFSMStateType.AGGRO);
                    return;
                }

                // Persistent world bots have no human leader. Their release walk
                // must run before the ordinary owner/leader guard or they would
                // enter IDLE immediately and remain stranded at the bind point.
                if (_brain.BotBody.ContinueReturnJourney())
                    return;

                GamePlayer leader = _brain.AssistedPlayer;
                if (leader == null || !leader.IsAlive)
                {
                    _brain.FSM.SetCurrentState(eFSMStateType.IDLE);
                    return;
                }

                // Check if owner is in combat or attacking something
                if (leader.IsAttacking || (leader.IsCasting && leader.castingComponent?.SpellHandler?.Spell?.IsHarmful == true))
                {
                    // Try to get owner's target
                    if (leader.TargetObject is GameLiving ownerTarget
                        && !BotPartyRoles.IsSupport(_brain.BotBody)
                        && PlayerLedPullCoordinator.Available(_brain.BotBody, leader)
                        && _brain.Body.IsWithinRadius(ownerTarget, GROUP_DEFENSE_ASSIST_RADIUS)
                        && ownerTarget.IsAlive
                        && _brain.CanAggroTarget(ownerTarget))
                    {
                        _brain.AddToAggroList(ownerTarget, 1);
                        _brain.FSM.SetCurrentState(eFSMStateType.AGGRO);
                        return;
                    }

                    // If owner is in combat but we don't have a valid target, check recent attackers
                }

                // #665: in an RvR fight a caster or healer of the player's group (one that isn't on the attack, a healer
                // above all) walks for its attack-formation place first; heals still come first (it walks only while
                // nobody needs one) and it never walks out of a cast.
                if (_brain.TryCompanionFormationSupport())
                    return;

                // No combat — heal/buff
                if (_brain.CheckHeals())
                {
                    _brain.FollowDuringMobileSong();
                    return;
                }

                // A native caster-speed pulse is not a mobile performer song.
                // Keep the temporary companion planted for the real cast; the
                // next FOLLOW pulse resumes formation as soon as it finishes.
                if (CompanionFollowPolicy.NativeTravelSpeedCastInProgress(_brain.BotBody))
                    return;

                // Temporary companions already passed through the strict rest
                // preflight before songs, buffs, pets, roleplay, and this FSM.
                // Keep the autonomous threshold policy byte-for-byte scoped to
                // non-temporary playerbots until companion behavior is proven.
                if (!_brain.BotBody.IsTemporaryGroupHelper)
                {
                    bool atCamp = PartyCamp.AtCamp(_brain.BotBody); // #846: rests at the camp
                    bool rest = AutonomousRestPolicy.ShouldRest(
                        atCamp || leader.CurrentRegionID == _brain.Body.CurrentRegionID &&
                            _brain.Body.IsWithinRadius(leader, 350),
                        AutonomousRestPolicy.MovementBlocksRest(
                            _brain.Body.IsMoving,
                            leader.IsMoving && !atCamp,
                            _brain._ambientWanderMovement),
                        BotRestRecovery.BlocksRest(_brain.BotBody),
                        _brain.BotBody.IsRecoveryResting,
                        _brain.Body.HealthPercent,
                        _brain.Body.ManaPercent,
                        _brain.Body.EndurancePercent,
                        _brain.Body.MaxMana > 0);
                    if (rest)
                        _brain._ambientWanderMovement = false;
                    if (rest)
                        _brain.BotBody.BeginRecoveryRest();
                    else
                        _brain.BotBody.WakeRecoveryRest();
                    if (rest)
                        return;
                }

                // Ambient movement is deliberately the lowest priority. Healing,
                // pet maintenance, resting and defensive abilities all finish first.
                if (!_brain.Body.InCombat && _brain.CheckSpells(eCheckSpellType.Defensive))
                {
                    _brain.FollowDuringMobileSong();
                    return;
                }

                // Idle bots stand in formation; there is no idle wandering (it walked
                // at 40% speed). Idle chat around a resting leader is kept.
                _brain.FollowFormation();
                if (_brain.CanAmbientWander && !_brain.Body.IsCasting)
                    _brain.MaybeIdleRoleplay();
            }

            public override void Exit()
            {
                _brain.Body.StopFollowing();
            }
        }

        private class BotState_Aggro : BotState
        {
            private const int LEAVE_WHEN_OUT_OF_COMBAT_FOR = 6000;
            private long _aggroEndTime;

            public BotState_Aggro(BotBrain brain) : base(brain)
            {
                StateType = eFSMStateType.AGGRO;
            }

            public override void Enter()
            {
                _brain._ambientWanderMovement = false;
                // The first-contact window starts at the state's first think, not when it was set:
                // a pull or raid call ordered between thinks (travel/planning intervals reach ~10 s)
                // otherwise expired before the bot ever acted on it (run 9/10 pull loops, raid
                // target calls that never landed on Summoner Cunovinda).
                _aggroEndTime = long.MaxValue;
                _brain.BeginIncomingFireHold();
            }

            public override void Exit()
            {
                _brain.EndIncomingFireHold();
                _brain.Body.StopAttack();
                _brain.Body.TargetObject = null;
                _brain.ClearAggroList();
            }

            public override void Think()
            {
                _brain.AlreadyCheckedHeals = false;
                if (_aggroEndTime == long.MaxValue)
                    _aggroEndTime = GameLoop.GameLoopTime + LEAVE_WHEN_OUT_OF_COMBAT_FOR;
                // #867: the pet the bot was fighting died; its owner takes its place before an empty list ends the fight.
                _brain.FollowGonePetsToOwners();

                if (_brain._returnToFormationAfterPull && _brain.ActiveOrderedPullTarget == null &&
                    _brain.CalculateNextAttackTarget() == null)
                {
                    _brain._returnToFormationAfterPull = false;
                    if (_brain.Body.IsCasting)
                        _brain.Body.StopCurrentSpellcast();
                    _brain.Body.StopAttack();
                    _brain.Body.TargetObject = null;
                    _brain.ClearAggroList();
                    _brain.FSM.SetCurrentState(_brain.AssistedPlayer?.IsAlive == true
                        ? eFSMStateType.FOLLOW
                        : eFSMStateType.IDLE);
                    return;
                }

                if (_brain.ActiveOrderedPullTarget == null &&
                    (!_brain.HasAggro || (!_brain.HasCommittedDungeonPull &&
                        !_brain.Body.InCombatInLast(LEAVE_WHEN_OUT_OF_COMBAT_FOR) && GameServiceUtils.ShouldTick(_aggroEndTime))))
                {
                    if (!_brain.Body.IsMezzed && !_brain.Body.IsStunned)
                    {
                        if (_brain.AssistedPlayer != null && _brain.AssistedPlayer.IsAlive)
                            _brain.FSM.SetCurrentState(eFSMStateType.FOLLOW);
                        else
                            _brain.FSM.SetCurrentState(eFSMStateType.IDLE);

                        return;
                    }
                }

                // Passive stance: heals only, no attacking
                if (_brain.BotBody.Stance == eBotStance.Passive)
                {
                    _brain.CheckHeals();
                    return;
                }

                // Just hit by a player: a moment before answering (heals and cures go out at once).
                if (_brain.HoldsIncomingFire())
                {
                    _brain.CheckHeals();
                    return;
                }

                if (_brain.HoldsExclusiveSupportRole())
                {
                    _brain.PerformGroupSupport();
                }
                else if (_brain.IsHealer)
                {
                    if (!_brain.CheckHeals())
                        _brain.AttackMostWanted();
                }
                else
                    _brain.AttackMostWanted();
            }
        }

        private class BotState_Passive : BotState
        {
            public BotState_Passive(BotBrain brain) : base(brain)
            {
                StateType = eFSMStateType.PASSIVE;
            }

            public override void Enter()
            {
                _brain.Body.StopAttack();
                _brain.Body.StopFollowing();
                _brain.ClearAggroList();
            }

            public override void Think()
            {
                _brain.AlreadyCheckedHeals = false;

                if (_brain.IsHealer)
                    _brain.CheckHeals();
            }
        }

        #endregion

        #region Combat

        public virtual void AttackMostWanted()
        {
            if (!IsActive)
                return;
            NoteCastForStep();

            // Veteran review M6: a solo caster steps straight back from a rooted or snared monster (once per 20 s)
            if (TryCasterStepBack())
                return;

            if (AutonomousDefensivePull.Hold(BotBody))
            {
                if (!Body.IsCasting) CheckHeals();
                return;
            }

            EnforceCompanionEngagementRange();

            if (HoldsExclusiveSupportRole())
            {
                PerformGroupSupport();
                return;
            }

            // A pet focus shield channel stands still; heals and add control may take over it.
            if (WatchPetFocusShield())
            {
                ContinuePetFocusShield();
                return;
            }

            // The native handler owns an accepted cast through completion (and
            // handles real hits, range/LOS loss and death). Do not replace it
            // with a melee/range/pull decision merely because an enemy is near.
            // This also preserves legal uninterruptible casts.
            if (Body.IsCasting &&
                !SavageBotCombatPolicy.MayAttackDuringActiveCast(
                    (eCharacterClass)BotBody.CharacterClass.ID,
                    Body.castingComponent?.SpellHandler?.Spell))
                return;

            GameLiving protectionTarget = FindProtectionTarget();
            if (protectionTarget != null)
                AddToAggroList(protectionTarget, 10000);

            GameLiving directAttacker = KillOrderAttacker(RecentDirectAttacker());

            // Bow release is driven by AttackAction, not by this brain pulse.
            // Re-entering the general target/movement decision while Aim is
            // pending is what produced the rapid draw animation with no arrow.
            // A close attacker or a group-protection emergency still breaks the
            // guard and follows the existing defensive/melee behavior.
            // A stalled close-range draw (see RequestArcherMeleeFallback) no
            // longer owns the turn, so the melee fallback below can engage.
            if (!ArcherMeleeFallbackActive && Body.TargetObject is GameLiving currentBowTarget &&
                BotRangedCombat.BowDrawOwnsDecision(
                    (eCharacterClass)BotBody.CharacterClass.ID,
                    Body.attackComponent?.AttackState == true,
                    Body.ActiveWeaponSlot,
                    currentBowTarget.IsAlive && currentBowTarget.ObjectState == GameObject.eObjectState.Active &&
                    (currentBowTarget is not DOL.GS.Keeps.GuardLord bowLord || Body.IsWithinRadius(bowLord, LordHoldRadius(bowLord))),
                    Body.attackComponent != null &&
                    Body.IsWithinRadius(currentBowTarget, CapRangeForTarget(currentBowTarget, Body.attackComponent.AttackRange)),
                    directAttacker != null && Body.IsWithinRadius(directAttacker, Body.MeleeAttackRange + 200),
                    protectionTarget != null))
                return;

            GameObject previousAttackTarget = Body.TargetObject;
            GameLiving activePetTarget = BotBody?.IsAutonomousWorldBot == true && !BotBody.IsPlayerLedGroup
                ? AutonomousPetSupport.ActiveOwnedPetCombatTarget(BotBody)
                : null;
            if (activePetTarget != null)
                AddToAggroList(activePetTarget, Math.Max(1, activePetTarget.EffectiveLevel));
            // The pet's fight is not followed onto a mesmerized or rooted monster (BotBrain.CrowdControlRespect).
            if (activePetTarget != null && IsBreakablyControlled(activePetTarget))
                activePetTarget = null;
            // Once our own pet has made contact, keep the owner and pet on that
            // same live opponent unless the owner is personally attacked or is
            // protecting a group member. Generic aggro may still contain the
            // previous pull and used to make archers/casters repeatedly switch
            // away from the fight their pet had already started.
            // #571 step 1 (bot_leader_focus): a damage dealer in a real player's group fights the player's target before
            // its own attacker or its top threat (BotBrain.LeaderFocus, CompanionLeaderFocus).
            // The top threat is worked out only where the choice before needed it (CalculateNextAttackTarget cleans the list).
            GameLiving leaderFocus = protectionTarget == null ? LeaderFocusTarget() : null;
            // #569 step 6 (bot_party_main_assist): in a bot-only gamebot PvE party the members fight the tank's kill target
            // in the same place in the order (BotBrain.MainAssist). Never with leader focus: that needs a real player.
            GameLiving partyAssist = protectionTarget == null && leaderFocus == null ? PartyMainAssistTarget(directAttacker) : null;
            GameLiving threatTarget = protectionTarget == null && partyAssist == null && directAttacker == null && activePetTarget == null
                ? CalculateNextAttackTarget() : null;
            Body.TargetObject = CompanionLeaderFocus.Choose(protectionTarget, leaderFocus ?? partyAssist, directAttacker, activePetTarget, threatTarget);
            NoteLeaderFocus(leaderFocus, directAttacker, activePetTarget, threatTarget);
            // The tank publishes its target as the kill target; a peel on an add never moves a live one.
            OfferPartyKillTarget(Body.TargetObject as GameLiving, protectionTarget != null &&
                Body.TargetObject == protectionTarget && protectionTarget.TargetObject != Body);
            if (RvrTacticsTarget(Body.TargetObject as GameLiving, protectionTarget, directAttacker) is { } rvrCalled) Body.TargetObject = rvrCalled;
            // #505: the brain's target decision, change-only, in a war zone (logging only).
            if (BotBody is { IsAutonomousWorldBot: true } tracedBot && Body.TargetObject is GameLiving tracedTarget &&
                tracedTarget.Realm != Body.Realm && tracedTarget.Realm != eRealm.None && AutonomousRvrRecordScope.InWar(Body))
            {
                string rule = ReferenceEquals(tracedTarget, protectionTarget) ? "brain.protect" :
                    ReferenceEquals(tracedTarget, directAttacker) ? "brain.attacker" :
                    ReferenceEquals(tracedTarget, activePetTarget) ? "brain.pet" :
                    ReferenceEquals(tracedTarget, (RvrFightBoards.Peek(Body)?.Plan?.CalledTarget)) ? "brain.called" : "brain.aggro";
                string before = RvrDecide.Memory.Last(tracedBot.DatabaseID, "target");
                RvrDecide.Target(tracedBot, "brain", tracedTarget, rule, previousAttackTarget is GameLiving was ? $"was={was.Name}" : null);
                if (!string.Equals(before, RvrDecide.Memory.Last(tracedBot.DatabaseID, "target"), StringComparison.Ordinal))
                    RvrFights.Touch(Body, tracedTarget, "target");
            }
            RedirectPetFromControlledTarget(Body.TargetObject as GameLiving);
            MaintainTankPeel();
            // #828 step 2 (owner 128A): an autonomous raid's tanks hold its boss for the whole raid: his main tank and off-tank
            // fight him, and the nearest raid tank taunts him back off a non-tank, whatever party it is in (RaidTanking).
            GameNPC raidHold = BotBody != null ? RaidTanking.Think(BotBody, GameLoop.GameLoopTime) : null;
            // A tethered boss outside its tether is immune: stop hitting it and lead it home (AutonomousTetherReset).
            if (Body.TargetObject is GameNPC tetheredBoss && AutonomousTetherReset.TryHandle(BotBody, tetheredBoss))
                return;
            // An epic encounter's tactic (EpicEncounterTactics, from the encounter catalog): its required adds first, fight it
            // at home, or the boss it dies with. May set a new target and fight on, or use this turn to stand off.
            if (Body.TargetObject is GameNPC tacticTarget && EpicEncounterTactics.TryHandle(BotBody, tacticTarget))
                return;

            if (Body.TargetObject is GameLiving wallTarget && AutonomousRvrDefense.HoldWall(BotBody, wallTarget))
            {
                if (BotRangedCombat.IsDedicatedArcher((eCharacterClass)BotBody.CharacterClass.ID) &&
                    BotBody.Inventory.GetItem(eInventorySlot.DistanceWeapon) != null &&
                    Body.ActiveWeaponSlot != eActiveWeaponSlot.Distance)
                    BotBody.SwitchWeapon(eActiveWeaponSlot.Distance);
                int defenseRange = PrefersCurrentSpellRange() ? OffensiveApproachRange(wallTarget) :
                    Body.attackComponent.AttackRange;
                if (!AutonomousRvrDefense.IsCommittedDefender(BotBody) && (!Body.IsWithinRadius(wallTarget, defenseRange) ||
                    !PathfindingProvider.Instance.HasLineOfSight(Body.CurrentZone, new(Body.X, Body.Y, Body.Z),
                        new(wallTarget.X, wallTarget.Y, wallTarget.Z), PathfindingProvider.Instance.DefaultFilters)))
                {
                    Body.StopAttack();
                    Body.StopFollowing();
                    Body.StopMovingOnPath();
                    Body.StopMoving();
                    CheckHeals();
                    return;
                }
            }

            if (Body.TargetObject != null)
            {
                // Close on a keep or tower lord: melee and tanks to 280 (their chase does the rest), casters, archers and
                // healers only into his reach, where they keep their formation spot behind the melee (1.2.2, RvrLordFormation).
                if (BotBody.IsAutonomousWorldBot && Body.TargetObject is DOL.GS.Keeps.GuardLord lord &&
                    !Body.IsWithinRadius(lord, LordHoldRadius(lord)))
                {
                    Body.StopAttack();
                    Body.PathTo(new Point3D(lord.X, lord.Y, lord.Z), Body.MaxSpeed);
                    return;
                }
                if (Body.TargetObject is GameLiving rvrFightTarget && TryRvrTacticsMove(rvrFightTarget)) return;
                // #665: a caster of the player's group walks for its place in the group's RvR attack formation.
                if (Body.TargetObject is GameLiving formationTarget && TryCompanionFormationMove(formationTarget)) return;
                if (Body.TargetObject is GameLiving ambushTarget && TryApproachAmbush(ambushTarget))
                    return;
                // A damage-dealing gamebot steps behind (or beside) a monster fighting someone else, for its back and
                // side styles (BotBrain.Flank). Epic tactics above keep raids to themselves.
                if (Body.TargetObject is GameLiving flankTarget && TryFlank(flankTarget))
                    return;
                // Then, standing there and swinging, it circles a little now and then instead of standing like a post
                // (BotBrain.CombatMovement). A tank holding aggro stays put; raids and player-led groups as before.
                if (Body.TargetObject is GameLiving circleTarget && TryCircle(circleTarget))
                    return;
                if (Body.IsStealthed)
                    Body.Stealth(false);

                if (Body.TargetObject is GameLiving pullTarget && pullTarget == ActiveOrderedPullTarget &&
                    ApproachPlayerLedPullTarget(pullTarget))
                    return;

                bool rangedCaster = PrefersCurrentSpellRange();

                // A melee bot already chasing its own target at stick range keeps
                // that order. Clearing it every think made NpcStartAttack stop the
                // running bot and re-follow, which clients saw as rubberbanding.
                // A caster meleeing because it is out of power chases like a melee bot.
                bool outOfPowerMelee = rangedCaster && OutOfPowerForOffense();
                if (rangedCaster && !outOfPowerMelee || !IsMeleeChasing(Body.TargetObject))
                    Body.StopFollowing();
                if (!rangedCaster && Body.TargetObject is GameLiving meleeTarget && TryEngageUnderMeleePressure(meleeTarget))
                    return;

                // End our own staff swings/chase before considering a spell.
                // Otherwise each new swing refreshes SelfInterruptTime forever.
                // Actual incoming interruption still goes through native rules.
                // A caster with no power for any attack spell keeps swinging.
                if (rangedCaster && !Body.IsBeingInterruptedByOther && Body.attackComponent.AttackState &&
                    !OutOfPowerForOffense())
                    Body.StopAttack();

                if (!UsesDefensiveOnlyPet)
                {
                    // Primary caster-pet classes never hand ownership of the AI
                    // turn to the pet. The pet gets the same target while the
                    // owner continues immediately through its ordinary legal
                    // spell/range/melee decision below.
                    if (BotBody.CharacterClass != null &&
                        AutonomousPetSupport.UsesIndependentOwnerPetCombat((eCharacterClass)BotBody.CharacterClass.ID))
                        AutonomousPetSupport.SynchronizeIndependentPet(
                            Body,
                            Body.ControlledBrain,
                            ResolvePetCombatTarget(Body.TargetObject as GameLiving));
                    else
                        CommandPetAttack(Body.TargetObject as GameLiving);
                }

                // A raid tank holding the raid's boss taunts him, not its own party's attacker (RaidTanking).
                if (protectionTarget != null && raidHold == null && TryPriorityTaunt(protectionTarget))
                {
                    // An instant taunt (a Paladin's chant taunt) keeps the swing going like any instant; one with a cast
                    // time still stops it (#571 step 5).
                    if (!BotHybridMeleePolicy.ContinueMeleeAfterInstant(!rangedCaster, IsMinstrelBot,
                            BotPvpCrowdControl.PlayerLike(Body.TargetObject as GameLiving), true, Body.IsCasting,
                            Body.castingComponent?.SpellHandler?.Spell, Body.castingComponent?.HasPendingSkillRequests == true,
                            PendingSpellOrNull()))
                    {
                        Body.StopAttack();
                        return;
                    }
                }

                // A caster steps aside now and then right after a cast ended, never during one (BotBrain.CombatMovement).
                if (rangedCaster && !outOfPowerMelee && Body.TargetObject is GameLiving casterStepTarget &&
                    TryCasterStep(casterStepTarget))
                    return;

                bool bowCycleOwnsAction = Body.attackComponent != null &&
                    Body.rangeAttackComponent != null &&
                    BotRangedCombat.BowCycleOwnsAction(
                        (eCharacterClass)BotBody.CharacterClass.ID,
                        Body.attackComponent.AttackState,
                        Body.ActiveWeaponSlot,
                        Body.rangeAttackComponent.RangedAttackState);
                bool spellAction = !bowCycleOwnsAction && CheckSpells(eCheckSpellType.Offensive);
                bool hasPendingSpell = Body.castingComponent?.HasPendingSkillRequests == true;
                Spell pendingSpell = null;
                if (hasPendingSpell)
                    Body.castingComponent.TryPeekPendingSpell(out pendingSpell);
                bool continueSavageMelee = SavageBotCombatPolicy.ContinueMeleeAfterSpell(
                    (eCharacterClass)BotBody.CharacterClass.ID,
                    spellAction,
                    Body.IsCasting,
                    Body.castingComponent?.SpellHandler?.Spell,
                    hasPendingSpell,
                    pendingSpell);
                bool preserveRangedDraw = BotRangedCombat.PreserveDrawAfterInstantSpell(
                    spellAction,
                    Body.IsCasting,
                    Body.castingComponent?.HasPendingSkillRequests == true,
                    Body.ActiveWeaponSlot,
                    Body.rangeAttackComponent?.RangedAttackState ?? eRangedAttackState.None);
                bool continueMinstrelMelee = MinstrelBotCombatPolicy.ContinueAfterInstantDamage(
                    UsesMinstrelHybridCombat, spellAction, Body.IsCasting,
                    Body.castingComponent?.SpellHandler?.Spell, hasPendingSpell, pendingSpell);
                // Any other melee bot whose spell this turn was an instant keeps its swing and chase too: the engine stops
                // melee only for a cast with a cast time (#571 step 5).
                // The Minstrel keeps its own rule above; crowd control on a player-like enemy stops the swing (review of #777).
                bool continueHybridMelee = BotHybridMeleePolicy.ContinueMeleeAfterInstant(
                    !rangedCaster, IsMinstrelBot, BotPvpCrowdControl.PlayerLike(Body.TargetObject as GameLiving), spellAction,
                    Body.IsCasting,
                    Body.castingComponent?.SpellHandler?.Spell, hasPendingSpell, pendingSpell);
                if (spellAction && !continueSavageMelee && !preserveRangedDraw && !continueMinstrelMelee &&
                    !continueHybridMelee)
                {
                    Body.StopAttack();
                }
                else
                {
                    // The performer can still heal, control or shout above. A grouped performer's instrument song needs
                    // the instrument in hand, so it doesn't take the weapon or unarmed fallback.
                    if (HasActiveCombatSongInstrument())
                    {
                        Body.StopAttack();
                        return;
                    }

                    if (rangedCaster && Body.TargetObject is GameLiving spellTarget)
                    {
                        // Try casts (including instant spells) first.
                        // A close incoming attack permits melee, and so does
                        // having no power for any attack spell: the caster walks
                        // in with its staff until it can cast again. Cooldowns,
                        // an already-active debuff or a rejected cast never
                        // order a staff charge.
                        if (TryEngageUnderMeleePressure(spellTarget)) return;
                        if (TryOutOfPowerMelee(spellTarget)) return;
                        ApproachForOffensiveSpell(spellTarget);
                        return;
                    }

                    CheckOffensiveAbilities();

                    if (Body.ControlledBrain != null && !UsesDefensiveOnlyPet)
                        CommandPetAttack(Body.TargetObject as GameLiving);

                    if (BotBody.CharacterClass.ClassType == eClassType.ListCaster && BotBody.CharacterClass.ID != (int)eCharacterClass.Valewalker)
                    {
                        if (Body.TargetObject is GameLiving casterTarget && ApproachForOffensiveSpell(casterTarget))
                            return;

                    }

                    // Switch weapon based on stance and target distance before attacking
                    if (Body.TargetObject is GameLiving livingTarget)
                    {
                        int distance = (int)Body.GetDistanceTo(livingTarget);
                        var stance = BotBody.Stance;
                        DbInventoryItem distanceItem = BotBody.Inventory.GetItem(eInventorySlot.DistanceWeapon);
                        bool hasRangedCombatWeapon = BotRangedCombat.CanUse(BotBody, distanceItem) &&
                                                     Body.Endurance >= Body.rangeAttackComponent.ShotEnduranceCost;
                        // #569 step 7 (anti flip-flop): back to the bow from melee only with endurance for three shots, and
                        // once in melee a monster has to step 150 past melee reach before the bow comes back.
                        bool onBow = Body.ActiveWeaponSlot == eActiveWeaponSlot.Distance;
                        bool bowWorthIt = !BotWeaponSetPolicy.On ? hasRangedCombatWeapon :
                            hasRangedCombatWeapon && BotWeaponSetPolicy.EnduranceForBow(Body.Endurance,
                                Body.rangeAttackComponent.ShotEnduranceCost, onBow);
                        int meleeHold = BotWeaponSetPolicy.On ? BotWeaponSetPolicy.MeleeHold(onBow) : 0;

                        // Direct melee pressure was handled above by
                        // TryEngageUnderMeleePressure.  Until that happens, a
                        // persistent Scout/Hunter/Ranger holds bow range even
                        // when its target closes inside nominal melee distance.
                        // Proximity alone must not restart a valid draw.
                        bool targetForcesMelee = distance <= Body.MeleeAttackRange + meleeHold &&
                                                 !BotRangedCombat.UsesAutonomousBowPositioning(BotBody) ||
                                                 ArcherMeleeFallbackActive;

                        bool useRanged = BotRangedCombat.ShouldUseRangedWeapon(
                            (eCharacterClass)BotBody.CharacterClass.ID,
                            stance,
                            targetForcesMelee,
                            bowWorthIt);
                        // An epic rule says this target is fought with the distance weapon only (Funus: a melee swing from
                        // a mercenary, armsman, infiltrator or scout heals him to full). Short of endurance for a shot the
                        // bot waits; it never falls back to its melee weapon on him.
                        if (EpicEncounterTactics.FightsAtRange(BotBody, livingTarget))
                        {
                            if (!hasRangedCombatWeapon)
                            {
                                if (Body.ActiveWeaponSlot != eActiveWeaponSlot.Distance) Body.StopAttack();
                                return;
                            }
                            useRanged = true;
                        }
                        if (useRanged)
                        {
                            if (Body.ActiveWeaponSlot != eActiveWeaponSlot.Distance)
                                Body.SwitchWeapon(eActiveWeaponSlot.Distance);

                            // df-bosses L2: an archer stands where a raid boss takes damage (Legion: inside 1,400)
                            int rangedAttackRange = CapRangeForTarget(livingTarget, Body.attackComponent.AttackRange);
                            if (BotRangedCombat.ShouldCloseToRangedRange(
                                    true, distance, rangedAttackRange))
                            {
                                int desired = BotRangedCombat.BowApproachDistance(Body.MeleeAttackRange, rangedAttackRange);
                                BotBody.WakeRecoveryRest();   // a resting bot ignores follow orders
                                Body.StopAttack();
                                Body.Follow(livingTarget,
                                    (short)Math.Clamp(desired, 160, short.MaxValue),
                                    (short)Math.Clamp((int)MAX_AGGRO_LIST_DISTANCE, 200, (int)short.MaxValue));
                                return;
                            }
                        }
                        else
                        {
                            // Includes the class-level Savage override. A real
                            // melee weapon makes StartAttack close to the target
                            // instead of entering the ranged draw state. Repair
                            // the GameBot loadout once before conceding that the
                            // actor has no legal melee action; never leave a
                            // stale "Fighting" target with no weapon.
                            bool weaponReady = SwitchToUsableMeleeWeapon();
                            if (!weaponReady)
                            {
                                BotBody.EnsureBotWeaponReady();
                                weaponReady = SwitchToUsableMeleeWeapon();
                            }
                            if (!weaponReady)
                            {
                                Body.StopAttack();
                                Body.TargetObject = null;
                                return;
                            }
                            QueueUsableMeleeStyle();
                        }
                    }

                    // Preserve a draw already in progress. Melee keeps its
                    // existing follow/retry behavior; a new target still starts.
                    if (Body.ActiveWeaponSlot != eActiveWeaponSlot.Distance ||
                        BotRangedCombat.NeedsAttackStart(Body.attackComponent.AttackState, previousAttackTarget, Body.TargetObject))
                        Body.StartAttack(Body.TargetObject);
                }
            }
            else
            {
                TryEnterStealthWhileIdle();
            }
        }

        private void TryEnterStealthWhileIdle()
        {
            // Idle is not a reason to hide (and slow travel). Stealth belongs to
            // the approach to a legal enemy player/bot, not random PvE pauses,
            // or to a companion hidden with its hidden player (CompanionStealth).
            // A gamebot stealther travelling hidden (BotStealthTravel, #522) is not idling in stealth either.
            // #531 step 2c-2: a bot hidden by Vanish stays hidden for it (the escape), idle or not
            if (Body.IsStealthed && !CompanionStealth.HoldsStealth(BotBody) && !BotStealthTravel.HoldsStealth(BotBody) &&
                !RvrRealmActives.Vanished(Body))
                Body.Stealth(false);
        }

        private bool TryApproachAmbush(GameLiving target)
        {
            if (!BotRvrAmbush.CanApproach(BotBody, target)) return false;
            int range = Body.MeleeAttackRange;
            // #522: with the stealth openers on, a hidden archer stops at its bow's opener range (1,500-2,300 when the bow
            // reaches; BotStealthArcher), not at 1,000.
            if (BotRangedCombat.IsDedicatedArcher((eCharacterClass)BotBody.CharacterClass.ID) &&
                BotRangedCombat.CanUse(BotBody, BotBody.Inventory.GetItem(eInventorySlot.DistanceWeapon)))
                range = BotStealthArcher.ApproachRange(BotBody, GS.ServerProperties.Properties.RVR_BOT_STEALTH_OPENERS && RvrTacticsActive());
            if (Body.IsWithinRadius(target, range)) return false;
            Body.Stealth(true);
            if (!Body.IsStealthed) return false; // A running song can legally prevent stealth.
            Body.Follow(target, (short)range, (short)MAX_AGGRO_LIST_DISTANCE);
            return true;
        }

        private bool NeedsOffensiveSpellApplication(GameLiving target, Spell spell) =>
            spell != null && (spell.Duration == 0 || !LivingHasEffect(target, spell) ||
                spell.SpellType is eSpellType.DirectDamageWithDebuff or eSpellType.DamageSpeedDecrease);

        private int OffensiveApproachRange(GameLiving target)
        {
            int range = SpellApproachRange();
            // An Animist fights through its shrooms: stand where they reach the
            // target (1,000), not at nuke range (1,500), so every shroom can be
            // planted beside the Animist instead of out by the enemy.
            int shroomRange = BotAnimistPolicy.ShroomStandoffRange(BotBody);
            // df-bosses L2: never beyond the range a raid boss can be damaged from (BotBrain.RaidBoss)
            return CapRangeForTarget(target, shroomRange > 0 && range > 0 ? Math.Min(range, shroomRange) : range);
        }

        private int SpellApproachRange()
        {
            // SortSpells stores bolts and instant nukes outside HarmfulSpells.
            // Read the small learned list so those classes use their real range.
            return Body.Spells?.Where(spell => spell != null && spell.IsHarmful &&
                    spell.Level <= Body.Level && spell.Target is eSpellTarget.ENEMY or eSpellTarget.AREA or eSpellTarget.CONE &&
                    spell.SpellType is not eSpellType.Charm and not eSpellType.Amnesia and not eSpellType.Confusion and not eSpellType.Taunt &&
                    !AutonomousPetSupport.RequiresManagedPetFocusShield(BotBody, spell) &&
                    AnimistSingleTargetPolicy.AllowsAutomatedSpell(BotBody, spell))
                .Select(spell => spell.Target == eSpellTarget.AREA && spell.Range <= 0
                    ? Math.Max(1, spell.Radius) : Math.Max(1, spell.CalculateEffectiveRange(Body)))
                .DefaultIfEmpty(0).Max() ?? 0;
        }

        private long _closerSpellApproachUntilTick;

        /// <summary>
        /// A watched pull that has not connected asks the caster to stand well
        /// inside its spell range for a while (a wandering target, awkward
        /// terrain, or a cast that kept failing at the edge of range).
        /// </summary>
        public void RequestCloserSpellApproach(long untilTick) => _closerSpellApproachUntilTick = untilTick;

        private long _archerMeleeFallbackUntilTick;

        /// <summary>
        /// A watched pull whose archer stalled close to its target (the native NPC
        /// attack treats ~300 units as melee distance for bows, while the bot keeps
        /// holding its bow there) fights it in melee for a while instead.
        /// </summary>
        public void RequestArcherMeleeFallback(long untilTick) => _archerMeleeFallbackUntilTick = untilTick;

        private bool ArcherMeleeFallbackActive => GameLoop.GameLoopTime < _archerMeleeFallbackUntilTick;

        private bool ApproachForOffensiveSpell(GameLiving target)
        {
            if (target?.IsAlive != true || Body.IsCrowdControlled ||
                !PrefersCurrentSpellRange())
                return false;

            int castRange = OffensiveApproachRange(target);
            if (castRange > 0 && GameLoop.GameLoopTime < _closerSpellApproachUntilTick)
                castRange = Math.Max(300, castRange * 6 / 10);
            if (castRange <= 0 || Body.IsWithinRadius(target, castRange))
                return false;

            int desired = Math.Max(160, castRange - 100);
            // Walking into range is an intentional combat action. A resting
            // bot ignores follow orders, so an out-of-range target would
            // otherwise leave it standing still indefinitely.
            BotBody.WakeRecoveryRest();
            Body.StopAttack();
            Body.Follow(target,
                (short)Math.Clamp(desired, 160, short.MaxValue),
                (short)Math.Clamp((int)MAX_AGGRO_LIST_DISTANCE, 200, (int)short.MaxValue));
            return true;
        }

        /// <summary>
        /// A bot may fall back to its melee weapon on <paramref name="target"/> (pressed in melee, or out of power) unless an
        /// epic rule says it fights this target with its distance weapon only (Funus: a scout's, mercenary's, armsman's or
        /// infiltrator's melee hit heals him to full). Play test duo13: every melee switch traced on Funus came from the
        /// melee-pressure fallback, and 50 of his 51 heals were scouts swinging their swords while he stood on them.
        /// </summary>
        public static bool MayFallBackToMelee(GameBot bot, GameLiving target) =>
            !EpicEncounterTactics.FightsAtRange(bot, target);

        private bool TryEngageUnderMeleePressure(GameLiving target)
        {
            if (target?.IsAlive != true || !Body.IsWithinRadius(target, Body.MeleeAttackRange + 35))
                return false;
            // The ranged branch of AttackMostWanted keeps the distance weapon; the rule's step-back opens the range.
            if (!MayFallBackToMelee(BotBody, target))
                return false;

            // Being close to an enemy is not itself an interruption. A caster
            // may legally finish a spell while the selected mob has not yet
            // attacked. SelfInterruptTime is also raised by the bot's own
            // melee swings, so only an external hit/targeted attack should
            // force the melee fallback.
            // LastInterrupter retains the last actor indefinitely; identity is
            // not proof of a current hit once the interruption window expires.
            bool actuallyUnderAttack = Body.IsBeingInterruptedByOther ||
                target == _recentDirectAttacker &&
                GameLoop.GameLoopTime - _recentDirectAttackTick <= 5_000;
            // A grouped performer holding the instrument its combat song needs plays on (it can still heal and control).
            if (!actuallyUnderAttack || HasActiveCombatSongInstrument())
                return false;

            // A player cannot repeatedly begin an interruptible cast while a mob
            // is standing on them. Stop the failed cast loop and defend with the
            // class-appropriate melee weapon until range is opened again.
            if (Body.IsCasting)
                Body.StopCurrentSpellcast();

            // A Paladin's or Warden's chant pulses on while it fights, and a performer's combat song survives a hit:
            // they used to drop at every hit.
            if (!KeepsChantInMelee(BotBody))
                StopTwistedSong(preserveCombatSongs: true);
            SwitchToUsableMeleeWeapon();

            CheckOffensiveAbilities();
            TryUseInstantOffenseWhileMeleeing(target);
            CommandPetAttack(target);

            QueueUsableMeleeStyle();

            if (!Body.attackComponent.AttackState)
                Body.StartAttack(target);
            return true;
        }

        /// <summary>
        /// True when the caster knows attack spells but cannot pay for any of them.
        /// A spell that costs nothing (or none known) never counts as out of power.
        /// </summary>
        public static bool OutOfPower(IEnumerable<int> attackSpellCosts, int mana)
        {
            bool any = false;
            foreach (int cost in attackSpellCosts)
            {
                if (cost <= mana)
                    return false;
                any = true;
            }
            return any;
        }

        private bool OutOfPowerForOffense()
        {
            if (Body.Spells == null || BotBody == null)
                return false;
            return OutOfPower(Body.Spells
                .Where(spell => spell != null && spell.IsHarmful && spell.Level <= Body.Level &&
                    spell.Target is eSpellTarget.ENEMY or eSpellTarget.AREA or eSpellTarget.CONE &&
                    spell.SpellType is not eSpellType.Charm and not eSpellType.Amnesia and
                        not eSpellType.Confusion and not eSpellType.Taunt &&
                    !AutonomousPetSupport.RequiresManagedPetFocusShield(BotBody, spell) &&
                    !BotSpellPower.BlocksAttackerRotation(BotBody, spell) &&
                    !IsOutclassedDamageSpell(spell) &&
                    AnimistSingleTargetPolicy.AllowsAutomatedSpell(BotBody, spell))
                .Select(spell => BotBody.PowerCost(spell)), Body.Mana);
        }

        /// <summary>
        /// Bots always fight with their best damage ranks. A damage spell is skipped
        /// when a higher rank of the same kind is known, or when it is under half the
        /// level of the bot's best damage spell (the top rank of a barely trained
        /// line, e.g. a level 4 lifedrain on a level 50 Bonedancer, hits for 1). When
        /// the real spells cost more power than the bot has, it melees instead.
        /// </summary>
        public static bool IsOutclassedDamageSpell(Spell spell, IEnumerable<Spell> known, int casterLevel)
        {
            if (spell == null || !spell.IsHarmful || !BotCasterPriority.IsDamage(spell))
                return false;
            int best = 0;
            foreach (Spell other in known)
            {
                if (other == null || other == spell || !other.IsHarmful || other.Level > casterLevel ||
                    !BotCasterPriority.IsDamage(other))
                    continue;
                best = Math.Max(best, other.Level);
                if (other.Level > spell.Level && other.SpellType == spell.SpellType &&
                    other.Target == spell.Target && (other.Radius > 0) == (spell.Radius > 0) &&
                    (other.CastTime <= 0) == (spell.CastTime <= 0) && other.IsPBAoE == spell.IsPBAoE)
                    return true;
            }
            return best - spell.Level >= 5 && spell.Level * 2 < best;
        }

        private bool IsOutclassedDamageSpell(Spell spell) =>
            Body?.Spells != null && IsOutclassedDamageSpell(spell, Body.Spells, Body.Level);

        /// <summary>
        /// A caster (pet classes included) with no power for any attack spell walks
        /// in and fights with its staff alongside its pet, then casts again as soon
        /// as it can pay for a spell. A Necromancer's shade has no melee.
        /// </summary>
        private bool TryOutOfPowerMelee(GameLiving target)
        {
            if (target?.IsAlive != true || Body.IsCasting ||
                BotBody?.CharacterClass?.ID == (int)eCharacterClass.Necromancer ||
                !GameServer.ServerRules.IsAllowedToAttack(Body, target, true) ||
                !MayFallBackToMelee(BotBody, target) ||
                !OutOfPowerForOffense())
                return false;

            StopTwistedSong(preserveCombatSongs: true);
            SwitchToUsableMeleeWeapon();
            CheckOffensiveAbilities();
            CommandPetAttack(target);
            QueueUsableMeleeStyle();
            // Re-issue the attack (which restarts the melee chase) when the target ran
            // off, e.g. after aggroing a distant party member.
            if (!Body.attackComponent.AttackState || Body.TargetObject != target ||
                !IsMeleeChasing(target) && !Body.IsWithinRadius(target, Body.MeleeAttackRange))
            {
                Body.TargetObject = target;
                Body.StartAttack(target);
            }
            return true;
        }

        private GameLiving RecentDirectAttacker()
        {
            GameLiving attacker = _recentDirectAttacker;
            if (attacker?.IsAlive != true || attacker.ObjectState != GameObject.eObjectState.Active ||
                attacker.CurrentRegion != Body.CurrentRegion ||
                GameLoop.GameLoopTime - _recentDirectAttackTick > 5_000 ||
                !Body.IsWithinRadius(attacker, MAX_AGGRO_LIST_DISTANCE) || !CanDefendAgainst(attacker))
            {
                _recentDirectAttacker = null;
                return null;
            }

            return attacker;
        }

        private void QueueUsableMeleeStyle()
        {
            using var aiProfile = AiProfile.Scope(AiSystem.CombatStyle); // AI_PROFILE: measures only
            if (Body.styleComponent.NextCombatStyle != null || Body.ActiveWeapon == null)
                return;
            Body.styleComponent.NextCombatStyle = BotMeleeStylePolicy.Select(BotBody,
                Body.attackComponent.attackAction.LastAttackData, false);
        }

        private bool SwitchToUsableMeleeWeapon()
        {
            if (BotBody?.CharacterClass?.ID == (int)eCharacterClass.Savage)
            {
                if (!SavageBotWeaponPolicy.TryBestActiveSlot(BotBody, out eActiveWeaponSlot savageSlot))
                    return false;
                if (Body.ActiveWeaponSlot != savageSlot)
                    Body.SwitchWeapon(savageSlot);
                return true;
            }

            DbInventoryItem rightHand = BotBody?.Inventory?.GetItem(eInventorySlot.RightHandWeapon);
            DbInventoryItem leftHand = BotBody?.Inventory?.GetItem(eInventorySlot.LeftHandWeapon);
            DbInventoryItem twoHand = BotBody?.Inventory?.GetItem(eInventorySlot.TwoHandWeapon);
            bool rightUsable = BotWeaponStats.FitsConfiguredSlot(BotBody, rightHand, eInventorySlot.RightHandWeapon);
            bool leftUsable = BotWeaponStats.CanUseMelee(BotBody, leftHand);
            bool twoHandUsable = BotWeaponStats.FitsConfiguredSlot(BotBody, twoHand, eInventorySlot.TwoHandWeapon);
            // The standard attack action requires a real primary-hand weapon.
            // An off-hand-only persisted loadout is not combat-ready; weapon
            // reconciliation will move/create a legal primary weapon instead.
            bool oneHandUsable = rightUsable;
            // 1.2 epic rule (Kvasir: cold heals him): with one melee set that would land a forbidden damage type on the target
            // and another that would not, the bot fights with the clean one (a raider swaps weapons for the fight).
            if (Body.TargetObject is GameNPC ruled && oneHandUsable && twoHandUsable)
            {
                bool oneHandHeals = EpicEncounterTactics.WeaponForbidden(ruled, rightHand) ||
                                    leftUsable && leftHand.Object_Type != (int)eObjectType.Shield && EpicEncounterTactics.WeaponForbidden(ruled, leftHand);
                bool twoHandHeals = EpicEncounterTactics.WeaponForbidden(ruled, twoHand);
                if (oneHandHeals && !twoHandHeals) oneHandUsable = false;
                else if (twoHandHeals && !oneHandHeals) twoHandUsable = false;
            }
            // #569 step 7 (bot_weapon_set_rules): one rule with the attack start (BotWeaponSetPolicy): the player's readied
            // set for a hired companion, a party's only Guard tank on its trained shield, the set trained higher, the build.
            bool preferTwoHand = BotWeaponSetPolicy.On
                ? BotWeaponSetPolicy.PreferTwoHanded(BotBody, twoHandUsable, oneHandUsable, BotWeaponSetPolicy.TwoHandedBuild(BotBody))
                : PreferTwoHandedSlot(twoHandUsable, oneHandUsable, BotWeaponSetPolicy.TwoHandedBuild(BotBody));

            if (preferTwoHand)
            {
                if (Body.ActiveWeaponSlot != eActiveWeaponSlot.TwoHanded)
                    Body.SwitchWeapon(eActiveWeaponSlot.TwoHanded);
                return true;
            }

            if (oneHandUsable)
            {
                if (Body.ActiveWeaponSlot != eActiveWeaponSlot.Standard)
                    Body.SwitchWeapon(eActiveWeaponSlot.Standard);
                return true;
            }

            return false;
        }

        /// <summary>
        /// The two-handed slot is used only when it holds a usable weapon. A two-handed build
        /// that has no usable two-hander yet (a level 1 Skald, a Paladin or Armsman before its
        /// two-handed ability) fights with whatever one-hander it has meanwhile.
        /// </summary>
        public static bool PreferTwoHandedSlot(bool twoHandUsable, bool oneHandUsable, bool twoHandedBuild) =>
            twoHandUsable && (!oneHandUsable || twoHandedBuild);

        private void TryUseInstantOffenseWhileMeleeing(GameLiving target)
        {
            if (target?.IsAlive != true || Body.InstantHarmfulSpells == null)
                return;

            Body.TargetObject = target;
            foreach (Spell spell in Body.InstantHarmfulSpells
                         .Where(spell => spell != null && spell.Level <= Body.Level)
                         .OrderByDescending(spell => spell.Level))
            {
                if (CheckInstantOffensiveSpells(spell))
                    break;
            }
        }

        private void HoldSupportCombat()
        {
            Body.StopAttack();
            if (!UsesDefensiveOnlyPet) Body.ControlledBrain?.Disengage();
            // A mez or stun on an add (TryPveAddControl) is a support action and finishes.
            if (Body.IsCasting && Body.castingComponent?.SpellHandler?.Spell is { IsHarmful: true } casting &&
                !IsAddControlSpell(casting))
                Body.StopCurrentSpellcast();
        }

        private void PerformGroupSupport()
        {
            if (CompanionFollowPolicy.SendsDruidPet(BotBody))
                TryCommandCompanionDruidPet(CalculateNextAttackTarget());
            HoldSupportCombat();
            if (TryRvrTacticsSupport()) return;
            if (TryCompanionFormationSupport()) return; // #665: a healer of the player's group walks for its place
            if (!CheckHeals() && !TryPvpCrowdControl() && !TryPveAddControl() && !TryShedAggroInSupport() &&
                !TryGroupCelerity())
                CheckSpells(eCheckSpellType.Defensive);
            if (BotBody.IsPlayerLedGroup)
            {
                if (!Body.IsCasting && Body.castingComponent?.HasPendingSkillRequests != true)
                    FollowFormation();
                else
                    FollowDuringMobileSong();
            }
        }

        private void FollowDuringMobileSong()
        {
            if (BotBody?.IsPlayerLedGroup == true && !BotBody.IsRecoveryResting &&
                !BotBody.IsIncapacitated && !BotBody.IsOnStableMasterRoute &&
                BotSongTwistPolicy.HasMobileSongCast(Body))
                FollowFormation();
        }

        private void TryCommandCompanionDruidPet(GameLiving target)
        {
            if (!CompanionFollowPolicy.SendsDruidPet(BotBody) || target?.IsAlive != true ||
                !CanAggroTarget(target) || !CompanionEngagementMode.Allows(Body, target) ||
                !Body.IsWithinRadius(target, GROUP_DEFENSE_ASSIST_RADIUS) ||
                Body.ControlledBrain is not { Body: { IsAlive: true } } pet) return;
            // The Druid remains a support actor. Only its pet gets an attack
            // order, and an existing matching order is not restarted each tick.
            if (pet is ControlledMobBrain controlled && controlled.OrderedAttackTarget == target) return;
            // sh-bosses M2: never at a boss pets cannot hurt (Summoner Lossren); an add instead, or no order
            if (PetsDoNoDamageTo(target))
            {
                if (pet is not ControlledMobBrain mob || (target = PetTargetInsteadOfBoss(target, mob)) == null ||
                    mob.OrderedAttackTarget == target)
                    return;
            }
            pet.Attack(target);
        }

        private void FollowTravelingCompanionPerformer()
        {
            // Only player-led /spawn performers: ordinary gamebot route and
            // scheduling rules are untouched. Optional upkeep can otherwise
            // return before the FOLLOW state's mobile-song movement branch.
            if (BotBody is not { IsPlayerCompanion: true,
                    IsRecoveryResting: false, IsOnStableMasterRoute: false, IsAlive: true } bot ||
                !IsClassicSongClass(bot) || !bot.IsPlayerLedGroup || bot.IsIncapacitated ||
                bot.InCombat || HasAggro || bot.IsAttacking ||
                FSM.GetCurrentState()?.StateType != eFSMStateType.FOLLOW ||
                AssistedPlayer is not { IsAlive: true, IsMoving: true } leader ||
                leader.CurrentRegion != bot.CurrentRegion ||
                (bot.IsCasting || bot.castingComponent?.HasPendingSkillRequests == true) &&
                    !BotSongTwistPolicy.HasMobileSongCast(bot))
                return;

            FollowFormation();
            _lastPerformerFollowTick = GameLoop.GameLoopTime;
        }

        private bool IsTankClass => BotPartyRoles.IsTank(BotBody);

        public bool TryAssistAutonomousPveCombat()
        {
            if (BotBody?.IsAutonomousWorldBot != true || BotBody.IsPlayerLedGroup ||
                BotBody.IsTemporaryGroupHelper || Body.Group == null)
                return false;

            // Use the party's actual combat targets, not a new camp search.
            // The controller must then yield to the normal combat FSM so support,
            // pet attacks and movement into spell/melee range can execute.
            GameLiving target = Body.Group.GetMembersInTheGroup()
                .Where(member => member != Body && member?.IsAlive == true &&
                    member.CurrentRegion == Body.CurrentRegion &&
                    (member.InCombat || member.IsAttacking))
                .Select(member => member.TargetObject as GameLiving)
                .Where(candidate => CanDefendAgainst(candidate) &&
                    Body.IsWithinRadius(candidate, GROUP_DEFENSE_ASSIST_RADIUS))
                .OrderBy(candidate => Body.GetDistanceTo(candidate))
                .FirstOrDefault();
            if (target == null)
                return false;

            AddToAggroList(target, 1);
            FSM.SetCurrentState(eFSMStateType.AGGRO);
            return HasAggro;
        }

        private GameLiving FindProtectionTarget()
        {
            if (RvrTacticsProtectionTarget(out GameLiving rvrProtect)) return rvrProtect;
            // #664 step 3a: in a #663 place a tank of the player's group peels enemy-realm foes in its own order (125A);
            // only a monster on a groupmate is left to the search below.
            bool companionPeel = TryCompanionRvrProtectionTarget(out GameLiving companionProtect, out GamePlayer peelLeader);
            if (companionProtect != null) return companionProtect;
            if (!IsTankClass || Body?.Group == null)
                return null;

            GamePlayer leader = AssistedPlayer;
            HashSet<GameLiving> protectedMembers = Body.Group.GetMembersInTheGroup()
                .Where(member => member?.IsAlive == true && member.CurrentRegionID == Body.CurrentRegionID &&
                                 Body.IsWithinRadius(member, GROUP_DEFENSE_ASSIST_RADIUS))
                .ToHashSet();
            if (protectedMembers.Count == 0)
                return null;

            IEnumerable<GameLiving> candidates = AggroList.Keys
                .Concat(Body.GetNPCsInRadius(2600).Cast<GameLiving>())
                .Concat(Body.GetPlayersInRadius(2600).Cast<GameLiving>())
                .Distinct();
            return candidates
                .Where(candidate => candidate?.IsAlive == true &&
                                    candidate.TargetObject is GameLiving victim &&
                                    protectedMembers.Contains(victim) &&
                                    !(companionPeel && CompanionPvpEngagement.Enemy(peelLeader, candidate)) &&
                                    CanAggroTarget(candidate))
                .OrderByDescending(candidate => candidate.TargetObject == leader)
                .ThenByDescending(candidate => candidate.TargetObject is GameBot bot && bot.Brain is BotBrain { IsHealer: true })
                .ThenBy(candidate => Body.GetDistanceTo(candidate))
                .FirstOrDefault();
        }

        private bool IsMinstrelBot => BotBody?.CharacterClass?.ID == (int)eCharacterClass.Minstrel;

        private Spell PendingSpellOrNull()
        {
            Spell pending = null;
            if (Body.castingComponent?.HasPendingSkillRequests == true)
                Body.castingComponent.TryPeekPendingSpell(out pending);
            return pending;
        }

        private bool TryPriorityTaunt(GameLiving target)
        {
            if (RvrSlamQueued(target)) return false; // an open-field slam queued on it stays (BotBrain.TankPeel)
            if (!IsTankClass || target?.TargetObject is not GameLiving victim || Body.Group == null ||
                victim.Group != Body.Group || !Body.Group.IsInTheGroup(victim) ||
                victim.CurrentRegionID != Body.CurrentRegionID ||
                !Body.IsWithinRadius(victim, GROUP_DEFENSE_ASSIST_RADIUS))
                return false;

            return TauntNow(target, false);
        }

        /// <summary>
        /// An encounter tactic's taunt (EpicEncounterTactics.TauntDue: Govannon's demon, when his target is not a tank): the
        /// class's taunt spell when one is ready (Paladin chants, Sluaghbinder), and a taunt style that fits the weapon in
        /// hand as the next style (every tank class has them). True when a taunt spell was cast.
        /// </summary>
        public bool TauntForEncounter(GameLiving target) => IsTankClass && target != null && TauntNow(target, true);

        private bool TauntNow(GameLiving target, bool usableStyleOnly)
        {
            if (GameLoop.GameLoopTime >= _nextPriorityTauntTick)
            {
                // Instant taunts (no cast time, like the Sluaghbinder's) are
                // sorted into InstantHarmfulSpells, so look in both lists.
                Spell taunt = (Body.HarmfulSpells ?? Enumerable.Empty<Spell>())
                    .Concat(Body.InstantHarmfulSpells ?? Enumerable.Empty<Spell>())
                    .Where(spell => spell.SpellType == eSpellType.Taunt &&
                                    Body.GetSkillDisabledDuration(spell) <= 0 &&
                                    Body.Mana >= BotBody.PowerCost(spell) &&
                                    Body.IsWithinRadius(target, Math.Max(500, spell.Range)))
                    .OrderByDescending(spell => spell.Level)
                    .FirstOrDefault();
                if (taunt != null)
                {
                    _nextPriorityTauntTick = GameLoop.GameLoopTime + 2500;
                    return Body.CastSpell(taunt, m_mobSpellLine);
                }
            }

            Style tauntStyle = BotBody.StylesTaunt?
                .Where(style => style.Level <= Body.Level)
                .Where(style => !usableStyleOnly || Body.ActiveWeapon != null &&
                    StyleProcessor.CanUseStyle(Body.attackComponent?.attackAction?.LastAttackData, Body, style, Body.ActiveWeapon))
                .OrderByDescending(style => style.Level)
                .FirstOrDefault();
            if (tauntStyle != null)
            {
                Body.styleComponent.NextCombatStyle = tauntStyle;
                Body.styleComponent.NextCombatBackupStyle = BotBody.StylesAnytime?
                    .Where(style => style.Level <= Body.Level)
                    .OrderByDescending(style => style.Level)
                    .FirstOrDefault();
            }

            return false;
        }

        /// <summary>#1070: a bot's Stag lasts and recharges as a player's does (the handler's 30 s and 15 minutes), in milliseconds.</summary>
        public static (int Duration, int Reuse) BotStagTiming => (StagAbilityHandler.DURATION, StagAbilityHandler.REUSE_TIMER);

        public void CheckOffensiveAbilities()
        {
            if (Body.AbilityCount <= 0)
                return;

            foreach (Ability ab in Body.GetAllAbilities())
            {
                if (Body.GetSkillDisabledDuration(ab) == 0)
                {
                    switch (ab.KeyName)
                    {
                        case Abilities.Berserk:
                        {
                            if (Body.TargetObject is GameLiving target)
                            {
                                if (Body.IsWithinRadius(Body.TargetObject, Body.MeleeAttackRange) &&
                                    GameServer.ServerRules.IsAllowedToAttack(Body, target, true))
                                {
                                    // #1070: a long cooldown is kept for a dangerous fight (asked again every think)
                                    if (BotFightDanger.Holds(BotBody, "Berserk", BerserkAbilityHandler.REUSE_TIMER))
                                        break;
                                    var berserk = new BerserkECSGameEffect(
                                        new ECSGameEffectInitParams(Body, BerserkAbilityHandler.DURATION, 1));

                                    // Constructing an ECS effect does not activate it. Only consume
                                    // the reuse timer after the frenzy was accepted by the effect
                                    // service, otherwise bots silently waste Berserk every seven minutes.
                                    if (berserk.Start())
                                    {
                                        Body.DisableSkill(ab, BerserkAbilityHandler.REUSE_TIMER);
                                        BotFightDanger.NoteUsed(BotBody, "Berserk", BerserkAbilityHandler.REUSE_TIMER);
                                    }
                                }
                            }
                            break;
                        }

                        case Abilities.Stag:
                        {
                            if (Body.TargetObject is GameLiving target)
                            {
                                if (Body.IsWithinRadius(Body.TargetObject, Body.MeleeAttackRange) &&
                                    GameServer.ServerRules.IsAllowedToAttack(Body, target, true))
                                {
                                    // #1070: the handler's own times, as a player gets (both are already milliseconds;
                                    // the old code multiplied them again: a 41-hour reuse), and the effect is started:
                                    // building it does not activate it, so a bot's Stag never took effect.
                                    (int duration, int reuse) = BotStagTiming;
                                    // #1070: a long cooldown is kept for a dangerous fight (asked again every think)
                                    if (BotFightDanger.Holds(BotBody, "Stag", reuse))
                                        break;
                                    var stag = new StagECSGameEffect(new ECSGameEffectInitParams(Body, duration, 1), ab.Level);
                                    if (stag.Start())
                                    {
                                        Body.DisableSkill(ab, reuse);
                                        BotFightDanger.NoteUsed(BotBody, "Stag", reuse);
                                    }
                                }
                            }
                            break;
                        }
                    }
                }
            }
        }

        #endregion

        #region Spells

        public enum eCheckSpellType
        {
            Offensive,
            Defensive,
            CrowdControl
        }

        protected static SpellLine m_mobSpellLine = SkillBase.GetSpellLine(GlobalSpellsLines.Mob_Spells);

        public virtual bool CheckSpells(eCheckSpellType type)
        {
            using var aiProfile = AiProfile.Scope(AiSystem.CombatSpells); // AI_PROFILE: measures only
            if (Body == null || Body.Spells == null || Body.Spells.Count <= 0)
                return false;

            // CastSpell starts an asynchronous cast/animation. Re-entering
            // this selector on every AI pulse while that cast is still active
            // makes Wizards, Necromancers and other ranged casters repeatedly
            // select/interrupt their own spell. Treat an active cast as the
            // completed decision for this pulse and wait for the native cast
            // pipeline to finish.
            if (Body.IsCasting || Body.castingComponent?.HasPendingSkillRequests == true)
                return true;

            // Necromancer commands finish on the shade first, then the servant
            // performs the real cast. Do not enqueue another command while the
            // servant is still casting or has a queued spell; that produced the
            // visible rapid-fire loop and repeatedly replaced pending actions.
            if (Body.ControlledBrain is NecromancerPetBrain necromancerPetBrain &&
                necromancerPetBrain.HasPendingBotCommand)
                return true;

            bool casted = false;
            List<Spell> spellsToCast = new();

            if (CheckHeals())
                return true;

            // A classic Necromancer does not cast its servant attacks directly.
            // The shade issues a PetSpell wrapper and the native
            // NecromancerPetBrain queues/executes its SubSpellID on the zombie.
            // Most wrappers are instant and therefore never entered the generic
            // interruptible-spell selector below; handle that command pipeline
            // explicitly while retaining all native cost, queue, range and
            // servant-cast behavior.
            // #860 item 6: in a raid fight the Necromancer's Gift goes to the raid healer lowest on power (RaidHealerPower).
            if (TryRaidPowerTransfer())
                return true;

            if (TryIssueNecromancerServantCommand(type))
                return true;

            if (!casted && type == eCheckSpellType.Defensive)
            {
                if (Body.CanCastMiscSpells)
                    casted = CheckDefensiveSpells(Body.MiscSpells);
            }
            else if (!casted && type == eCheckSpellType.Offensive)
            {
                // #667 step 2c: the player's PBAoE order first (walk in on his target, hold for the other bombers, bomb).
                if (TryGroupOrderBomb()) return true;
                // #667 step 3b: the caster of the player's control order casts its hold first.
                if (TryGroupOrderControl()) return true;
                // df-bosses L2: from where the target takes no damage, no attack spell: the caller walks in to range
                if (BeyondTargetDamageRange()) return false;
                if (TryPvpCrowdControl()) return true;
                // #568 C4: Life Transfer, Amnesia for the pet, shedding a monster to the tank, PvP utility (once a second)
                if (TryUtilitySpells()) return true;
                if (TryBardPveAddMez()) return true;
                if (TryPveAddControl()) return true;
                if (TryGroupCelerity()) return true;
                if (TryShamanPveAddRoot()) return true;
                if (TryShortCombatShield()) return true;
                // #879: a Runemaster companion puts its group's pulsing bladeturn back up in the fight
                if (TryMaintainRunemasterBladeturn()) return true;
                if (TryNoAttackSpellsBladeturn()) return true;
                if (BotBody.CharacterClass.ID == (int)eCharacterClass.Cleric)
                {
                    if (!Util.Chance(Math.Max(5, Body.ManaPercent - 50)))
                        return false;
                }

                // #568 C6: up to two opening debuffs on a fresh target that lasts; C5: damage waits for the tank or pet
                // Owner 2026-11-26 (#568): neither in a realm raid or warband nor against a tactic boss.
                bool veteranRulesHere = CasterVeteranRulesApply();
                bool debuffOpening = veteranRulesHere && DebuffOpeningWorthwhile();
                bool holdDamage = veteranRulesHere && HoldDamageForTank();

                // Check instant spells
                if (Body.CanCastInstantHarmfulSpells)
                {
                    IEnumerable<Spell> instantOffense = Body.InstantHarmfulSpells;
                    if (UsesMinstrelHybridCombat)
                        instantOffense = instantOffense.OrderByDescending(BotCasterPriority.IsDamage);
                    else if (debuffOpening)
                        instantOffense = instantOffense.OrderByDescending(BotCasterPriority.IsDebuff);
                    foreach (Spell spell in instantOffense)
                    {
                        bool meleePressure = Body.IsBeingInterruptedByOther &&
                            Body.IsWithinRadius(Body.TargetObject, Body.MeleeAttackRange + 35);
                        if (!BotCasterPriority.AllowInstant(spell, PrefersCurrentSpellRange(), meleePressure, debuffOpening))
                            continue;
                        // C6: a resist debuff only for the bot's own damage types (unless the player picked it)
                        if (!PlaybookDebuffFits(spell))
                            continue;
                        if (holdDamage && BotCasterPriority.IsDamage(spell))
                            continue;
                        if (CheckInstantOffensiveSpells(spell))
                        {
                            NoteOpeningDebuff(spell);
                            return true;
                        }
                    }
                }

                if (Body.CanCastInstantMiscSpells)
                {
                    IEnumerable<Spell> instantMisc = Body.InstantMiscSpells;
                    if (BotBody.CharacterClass.ID == (int)eCharacterClass.Savage)
                        instantMisc = instantMisc.OrderBy(spell => SavageBotCombatPolicy.BuffPriority(spell.SpellType));
                    foreach (Spell spell in instantMisc)
                    {
                        if (CheckInstantDefensiveSpells(spell))
                            return true;
                    }
                }

                // Autonomous Minstrels try available instants first, then close
                // with their real weapon. No spell, cooldown, or low power must
                // leave a level-1 (or higher) Minstrel waiting at spell range.
                if (UsesMinstrelHybridCombat)
                    return false;

                // Nightshade melee focus
                if (BotBody.CharacterClass.ID == (int)eCharacterClass.Nightshade)
                    return false;

                // A point blank spell with a cast time: cast in place, or walk in while the group holds the monsters.
                if (TryPointBlankArea())
                    return true;

                // A pet being hit, power to save: the pet focus shield instead of nukes (BotPetFocusShieldPolicy).
                if (Body.ManaPercent <= BotPetFocusShieldPolicy.MaxPowerPercent && TryStartPetFocusShield(false))
                    return true;

                // Melee hybrids prefer melee when in range
                if (!PrefersCurrentSpellRange() && (BotBody.CanUsePositionalStyles || BotBody.CanUseAnytimeStyles) && (Body.IsWithinRadius(Body.TargetObject, 550) || Body.ManaPercent <= 10))
                    return false;

                if (BotBody.CanCastCrowdControlSpells)
                {
                    int ccChance = 50;

                    GameLiving livingTarget = Body.TargetObject as GameLiving;

                    if (livingTarget?.TargetObject == Body && Body.IsWithinRadius(Body.TargetObject, 500))
                        ccChance = 95;

                    if ((!PrefersCurrentSpellRange() || Body.IsBeingInterruptedByOther) && Util.Chance(ccChance))
                    {
                        foreach (Spell spell in BotBody.CrowdControlSpells)
                        {
                            // #568 C2: never a mez or root on the monster this bot is trying to kill (the next hit breaks
                            // it, or it only slows the kill): CanCastOffensiveSpell reads ControlAllowedOnTarget. Adds are
                            // controlled by their own rules; player-like enemies keep their PvP control.
                            if (CanCastOffensiveSpell(spell) && !LivingHasEffect((GameLiving)Body.TargetObject, spell))
                                spellsToCast.Add(spell);
                        }
                    }
                }

                // #568 C6 (Prima: "forget bolts in large battles, since they'll often be blocked"): a bolt
                // is the opener, or for a target nobody else is meleeing; a Wizard or Theurgist bolts only as the opener, and
                // no bolt goes into a monster meleeing the caster. Bolts and the other attack spells are offered together;
                // the playbook puts the bolt first while it is the opener. A bolt held back is still cast when nothing
                // else does damage.
                bool crowdControlQueued = spellsToCast.Count > 0;
                bool boltsAllowed = BotBody.CanCastBolts && !holdDamage;
                bool boltsHeldForMelee = boltsAllowed && !crowdControlQueued && Body.TargetObject is GameLiving boltTarget &&
                    (!BotCasterPriority.BoltWorthwhile(OthersMeleeing(boltTarget)) ||
                     !BotPlaybook.BoltLands(0, boltTarget.TargetObject == Body &&
                                               Body.IsWithinRadius(boltTarget, Body.MeleeAttackRange + 50)) ||
                     !BoltAllowedByPlaybook(BotBody.Playbook.BoltOpenerOnly, PlaybookDamageCastsOn(boltTarget)));
                if (boltsAllowed && !boltsHeldForMelee && !crowdControlQueued)
                {
                    foreach (Spell spell in BotBody.BoltSpells)
                    {
                        if (CanCastOffensiveSpell(spell))
                            spellsToCast.Add(spell);
                    }
                }

                if (!crowdControlQueued)
                {
                    if (Body.CanCastHarmfulSpells)
                    {
                        foreach (Spell spell in Body.HarmfulSpells)
                        {
                            if (spell.SpellType == eSpellType.Charm ||
                                spell.SpellType == eSpellType.Amnesia ||
                                spell.SpellType == eSpellType.Confusion ||
                                spell.SpellType == eSpellType.Taunt)
                                continue;

                            if (CanCastOffensiveSpell(spell))
                                spellsToCast.Add(spell);
                        }
                    }
                }

                // a bolt held back from a melee scrum is still better than no attack spell at all
                if (boltsHeldForMelee && !spellsToCast.Exists(BotCasterPriority.IsDamage))
                    foreach (Spell spell in BotBody.BoltSpells)
                        if (CanCastOffensiveSpell(spell))
                            spellsToCast.Add(spell);

                // Nothing else to cast while the pet is being hit: the shield, above 60% power too.
                if (spellsToCast.Count == 0 && TryStartPetFocusShield(true))
                    return true;

                if (spellsToCast.Count > 0)
                {
                    // Do not roll a DoT/debuff already on this mob and mistake
                    // its refusal for a reason to abandon ranged combat.
                    spellsToCast.RemoveAll(spell => !NeedsOffensiveSpellApplication((GameLiving)Body.TargetObject, spell));
                    if (spellsToCast.Count == 0) return Body.IsCasting;
                    // #568 C5: while holding damage only real debuffs (and an interrupt/peel stun) go, never a snare, root
                    // or nearsight on the monster the tank or pet holds. Waiting is this turn's decision.
                    if (holdDamage)
                    {
                        bool playerLikeTarget = BotPvpCrowdControl.PlayerLike(Body.TargetObject as GameLiving);
                        spellsToCast.RemoveAll(HoldStrips(playerLikeTarget));
                        if (spellsToCast.Count == 0) return true;
                    }
                    // #568 C6: a resist debuff for a damage type the bot does not deal is no cast at all (Void Eldritch)
                    spellsToCast.RemoveAll(PlaybookDebuffMisfits);
                    if (spellsToCast.Count == 0) return Body.IsCasting;
                    // #568 C3: the plain nuke over a snare-nuke on a held monster
                    PreferPlainNukeOverSnareNuke(spellsToCast, Body.TargetObject as GameLiving);
                    // #568 C2: a stun kept by ControlAllowedOnTarget interrupts a cast or peels: it goes first
                    Spell urgentStun = spellsToCast.Find(BotControlSpells.IsStun);
                    if (PrefersCurrentSpellRange() &&
                        spellsToCast.Exists(spell => spell.Range > Body.MeleeAttackRange))
                        spellsToCast.RemoveAll(spell => spell.Range <= Body.MeleeAttackRange);
                    if (PrefersCurrentSpellRange() && spellsToCast.Exists(BotCasterPriority.IsDamage))
                        spellsToCast.RemoveAll(spell => !BotCasterPriority.IsDamage(spell) && spell != urgentStun &&
                                                        !(debuffOpening && BotCasterPriority.IsDebuff(spell)));
                    if (spellsToCast.Count == 0) return Body.IsCasting;
                    // #568 C6: debuff first, then nuke - a resist debuff for the bot's own damage type first, then the others
                    Spell openingDebuff = urgentStun == null && debuffOpening && !Body.IsBeingInterrupted
                        ? ChoosePlaybookOpeningDebuff(spellsToCast)
                        : null;
                    if (openingDebuff != null && !BotInterruptPolicy.CastWouldBeLost(Body, openingDebuff) &&
                        CheckOffensiveSpells(openingDebuff))
                    {
                        NoteOpeningDebuff(openingDebuff);
                        return true;
                    }
                    bool shamanHybrid = ShamanBotCombatPolicy.IsHybrid((eCharacterClass)BotBody.CharacterClass.ID);
                    // Two or more monsters in the fight within an area damage spell's reach: that spell, when its total
                    // beats the best single nuke. Area spells that would wake a mez or pull a monster are dropped here.
                    Spell areaChoice = urgentStun == null ? ChooseAreaDamage(spellsToCast, Body.TargetObject as GameLiving) : null;
                    if (urgentStun == null && spellsToCast.Count == 0) return Body.IsCasting;
                    Spell spellToCast = urgentStun ?? areaChoice ?? (shamanHybrid
                        ? spellsToCast.OrderBy(ShamanBotCombatPolicy.RotationPriority)
                            .ThenByDescending(spell => spell.Level).First()
                        : BotBody.IsEndgameCompanion
                        ? TemporaryCompanionBalance.HighestSpell(spellsToCast)
                        // #568 C6: the playbook order, not a random pick; the skill-mistake layer stays on top
                        : BotSpellPower.WithSkill(BotBody, spellsToCast,
                            ChoosePlaybookAttack(spellsToCast, Body.TargetObject as GameLiving) ?? spellsToCast[0]));

                    if (!BotInterruptPolicy.CastWouldBeLost(Body, spellToCast))
                    {
                        casted = CheckOffensiveSpells(spellToCast);
                        NotePlaybookCast(spellToCast, casted);
                    }
                    else if (shamanHybrid && ShamanBotCombatPolicy.HoldMeleeForCast(true,
                                 Body.IsBeingInterruptedByOther, Body.IsBeingSelfInterrupted))
                    {
                        // A ready nuke or an expired damage over time ends the
                        // melee: stop swinging so the Shaman's own swing timer
                        // runs out and the cast starts on a following turn.
                        Body.StopAttack();
                        return true;
                    }
                    // Only an open-field gamebot's key cast quickcasts (BotQuickCast, #531 step 2d). Instants remain available above;
                    // an interrupted ordinary cast waits for its legal window.
                }
            }

            return casted || Body.IsCasting;
        }

        private bool TryIssueNecromancerServantCommand(eCheckSpellType type)
        {
            if (BotBody?.CharacterClass?.ID != (int)eCharacterClass.Necromancer ||
                type != eCheckSpellType.Offensive ||
                Body.ControlledBrain is not NecromancerPetBrain servantBrain ||
                servantBrain.Body?.IsAlive != true ||
                servantBrain.Body.ObjectState is not GameObject.eObjectState.Active ||
                GameLoop.GameLoopTime < _nextNecromancerCommandTick ||
                Body.IsCasting || servantBrain.HasPendingBotCommand)
                return false;

            GameLiving target;
            IEnumerable<Spell> commands = Body.Spells
                .Where(spell => spell != null && spell.SpellType == eSpellType.PetSpell &&
                                spell.SubSpellID > 0 && spell.Level <= Body.Level &&
                                Body.GetSkillDisabledDuration(spell) <= 0 &&
                                Body.Mana >= BotBody.PowerCost(spell));

            target = Body.TargetObject as GameLiving;
            if (target?.IsAlive != true || !GameServer.ServerRules.IsAllowedToAttack(Body, target, true))
                return false;

            // Helpful servant commands are exclusively maintained by
            // AutonomousPetSupport. Keeping them out of this combat selector
            // prevents a second cooldown/queue from recasting buffs or treating
            // one-shot power transfer as idle upkeep.
            GameLiving servant = servantBrain.Body;
            commands = commands.Where(spell => spell.IsHarmful &&
                Body.IsWithinRadius(target, Math.Max(1, spell.CalculateEffectiveRange(Body))) &&
                ServantCanReach(target, spell) &&
                ServantPayloadNeedsApplication(target, spell));

            // One command per servant line (the highest learned rank of each payload kind), so every line gets used.
            // Taking the four highest-level commands overall kept out the lower-level area debuffs (Shroud of
            // Affliction, Vortex of Anguish) whenever damage lines had higher ranks (owner report 2026-10-15).
            Spell[] best = commands
                .GroupBy(ServantCommandKind)
                .Select(line => line.OrderByDescending(spell => spell.Level).ThenByDescending(spell => spell.SubSpellID).First())
                .ToArray();
            if (best.Length == 0)
                return false;

            // A debuff the target does not have yet goes first, on a single enemy as on a pack: area debuffs are worth
            // casting on one target too.
            Spell[] debuffs = best.Where(spell => SkillBase.GetSpellByID(spell.SubSpellID) is { } payload && IsServantDebuff(payload)).ToArray();
            Spell command = debuffs.Length > 0
                ? debuffs[BotRandom.Next(debuffs.Length)]
                : BotBody.IsEndgameCompanion
                    ? TemporaryCompanionBalance.HighestSpell(best)
                    : best[BotRandom.Next(best.Length)];
            GameObject oldTarget = Body.TargetObject;
            Body.TargetObject = target;
            bool cast = Body.CastSpell(command, ResolveKnownSpellLine(command), false);
            Body.TargetObject = oldTarget;
            _nextNecromancerCommandTick = GameLoop.GameLoopTime + (cast ? 750 : 2_000);
            return cast;

            // A point-blank payload (Billowing Death and its ranks: range 0, radius 350) bursts around the servant, so
            // the servant, not the shade, must stand by the target. It was sent from 1,500 away and hit nothing.
            bool ServantCanReach(GameLiving commandTarget, Spell wrapper)
            {
                Spell payload = SkillBase.GetSpellByID(wrapper.SubSpellID);
                if (payload == null || payload.Range > 0 || payload.Radius <= 0)
                    return true;
                return servant.CurrentRegionID == commandTarget.CurrentRegionID &&
                       servant.IsWithinRadius(commandTarget, Math.Max(100, payload.Radius * 8 / 10));
            }

            bool ServantPayloadNeedsApplication(GameLiving commandTarget, Spell wrapper)
            {
                Spell payload = SkillBase.GetSpellByID(wrapper.SubSpellID);
                if (payload == null)
                    return false;

                if (payload.IsHealing)
                    return commandTarget.HealthPercent < 88;

                return payload.Duration <= 0 || !LivingHasEffect(commandTarget, payload);
            }
        }

        /// <summary>A servant command's line: what its payload does, its damage type, and whether it is single-target,
        /// a targeted area or a burst around the servant.</summary>
        public static string ServantCommandKind(Spell wrapper)
        {
            Spell payload = SkillBase.GetSpellByID(wrapper.SubSpellID);
            if (payload == null)
                return $"wrapper:{wrapper.ID}";
            string shape = payload.Radius <= 0 ? "single" : payload.Range <= 0 ? "pbaoe" : "area";
            return $"{payload.SpellType}/{payload.DamageType}/{shape}";
        }

        /// <summary>Stat, resist, armor and speed debuffs (Shroud of Affliction, Vortex of Anguish and the like).</summary>
        public static bool IsServantDebuff(Spell payload) =>
            payload.SpellType == eSpellType.SpeedDecrease ||
            payload.SpellType.ToString().Contains("Debuff", StringComparison.Ordinal);

        private SpellLine ResolveKnownSpellLine(Spell spell)
        {
            if (spell == null)
                return m_mobSpellLine;
            if (_knownSpellLines.TryGetValue(spell.ID, out SpellLine cached))
                return cached;

            foreach (var tuple in BotBody.GetAllUsableListSpells())
            {
                if (tuple?.Item1 == null || tuple.Item2 == null ||
                    !tuple.Item2.OfType<Spell>().Any(known => known.ID == spell.ID))
                    continue;
                _knownSpellLines[spell.ID] = tuple.Item1;
                return tuple.Item1;
            }

            return m_mobSpellLine;
        }

        protected bool CanCastOffensiveSpell(Spell spell)
        {
            if (spell == null || spell.Level > Body.Level || IsOutclassedDamageSpell(spell) ||
                Body.TargetObject is not GameLiving target || !target.IsAlive ||
                !BardBotCrowdControlPolicy.AllowsOrdinaryOffense((eCharacterClass)BotBody.CharacterClass.ID, spell.SpellType) ||
                !ShamanBotCombatPolicy.AllowsOrdinaryOffense((eCharacterClass)BotBody.CharacterClass.ID, spell) ||
                // #568 C2: snares, stuns, roots, mez and nearsight on the bot's own target by their own rules
                !ControlAllowedOnTarget(spell, target) ||
                // #568 C6: a spell the companion's AI Options refuse at the cast is no candidate, so the playbook's pick
                // (an opening debuff marked Skip, a bolt under "Nukes only") never blocks the rotation
                CompanionSpellOptions165.Blocks(BotBody, spell) ||
                BotSpellPower.BlocksAttackerRotation(BotBody, spell) ||
                EpicEncounterTactics.ForbidsSpell(BotBody, target, spell) ||
                !NeedsOffensiveSpellApplication(target, spell) ||
                Body.GetSkillDisabledDuration(spell) > 0 || Body.Mana < BotBody.PowerCost(spell) ||
                // 1.2 epic tactics: no damage type the target is immune to (Orshom's Fire: cold only), and nothing at all on a
                // boss this bot must not hit (Funus heals to full from the wrong class).
                EpicEncounterTactics.SpellWasted(target, spell) || EpicEncounterTactics.MustNotHit(BotBody, target))
                return false;

            if (spell.CastTime > 0 && spell.Target is eSpellTarget.ENEMY or eSpellTarget.AREA or eSpellTarget.CONE)
            {
                int range = spell.Target == eSpellTarget.AREA && spell.Range <= 0
                    ? Math.Max(1, spell.Radius)
                    : Math.Max(1, spell.CalculateEffectiveRange(Body));
                if (!Body.IsWithinRadius(target, range))
                    return false;
                // A point blank spell hits around the caster: never one that would wake a mezzed enemy or pull one not in the
                // fight (the blast rule of TryPointBlankArea; review of #950: this list could cast it on a mezzed pile).
                return !spell.IsPBAoE || !EvaluateBlast(Body, spell).Vetoed;
            }

            return false;
        }

        protected bool CanCastDefensiveSpell(Spell spell)
        {
            if (CompanionFollowPolicy.DeferBuff(BotBody, spell)) return false;
            // Legion eats the bladeturn of his target, and five of them set off his soul blast (epic wave 3).
            if (spell?.SpellType == eSpellType.Bladeturn && EpicEncounterTactics.NoBladeturnHere(BotBody)) return false;
            if (spell == null || spell.IsHarmful || spell.Level > Body.Level ||
                !BotBody.CanAffordConcentration(spell) ||
                BotSongTwistPolicy.IsReservedPulse(BotBody, spell) ||
                Body.Mana < BotBody.PowerCost(spell))
                return false;

            if (BotInterruptPolicy.CastWouldBeLost(Body, spell))
                return false;

            if (Body.GetSkillDisabledDuration(spell) > 0)
                return false;

            return true;
        }

        protected virtual bool CheckOffensiveSpells(Spell spell)
        {
            if (spell == null || Body.Mana < BotBody.PowerCost(spell))
                return false;

            if (spell.NeedInstrument && !TryEquipRealInstrument(BotBody, spell.InstrumentRequirement))
                return false;

            bool casted = false;

            if (Body.TargetObject is GameLiving living && NeedsOffensiveSpellApplication(living, spell) &&
                !EpicEncounterTactics.ForbidsSpell(BotBody, living, spell))
            {
                AimGroundSpell(spell, living);
                casted = Body.CastSpell(spell, m_mobSpellLine);
            }

            return casted;
        }

        protected virtual bool CheckInstantDefensiveSpells(Spell spell)
        {
            if (CompanionFollowPolicy.DeferBuff(BotBody, spell)) return false;
            if (spell == null || spell.Level > Body.Level || Body.Mana < BotBody.PowerCost(spell) ||
                !BotBody.CanAffordConcentration(spell) ||
                BotSongTwistPolicy.IsReservedPulse(BotBody, spell) ||
                ManagesRunemasterBladeturn && CompanionRunemasterBladeturn.IsGroupBladeturnPulse(spell) ||   // #879: its own upkeep
                spell.HasRecastDelay && Body.GetSkillDisabledDuration(spell) > 0)
                return false;

            bool castSpell = false;

            switch (spell.SpellType)
            {
                case eSpellType.SavageEnduranceHeal:
                    castSpell = SavageBotCombatPolicy.ShouldUseEnduranceHeal(
                        Body.HealthPercent, Body.EndurancePercent);
                    break;

                case eSpellType.SavageCrushResistanceBuff:
                case eSpellType.SavageSlashResistanceBuff:
                case eSpellType.SavageThrustResistanceBuff:
                case eSpellType.SavageCombatSpeedBuff:
                case eSpellType.SavageDPSBuff:
                case eSpellType.SavageParryBuff:
                case eSpellType.SavageEvadeBuff:
                    int activeSavageBuffs = Body.effectListComponent.GetEffects(eEffect.SavageBuff)
                        .Count(effect => effect?.SpellHandler?.Spell != null);
                    // Health-cost buffs only once the Savage is actually at its
                    // target, never while still walking up (a level 1 Savage
                    // arrived half dead), and just one of them below level 10.
                    // Read the target once (#869): another service can clear it between two reads (it died this
                    // tick), and a second cast of Body.TargetObject threw, which removed the bot from the world.
                    GameLiving buffTarget = Body.TargetObject as GameLiving;
                    bool atTarget = buffTarget != null && buffTarget.IsAlive &&
                        Body.IsWithinRadius(buffTarget, Body.MeleeAttackRange + 150);
                    if (atTarget &&
                        SavageBotCombatPolicy.ShouldUseBuff(spell.SpellType, Body.HealthPercent, activeSavageBuffs, Body.Level,
                            buffTarget.HealthPercent) &&
                        !LivingHasEffect(Body, spell))
                        castSpell = true;
                    break;

                case eSpellType.SummonHunterPet:
                    // Summons have an effect on the pet, not the caster. An
                    // owner-effect check incorrectly created a new pet every turn.
                    castSpell = Body.ControlledBrain == null;
                    break;

                case eSpellType.CombatHeal:
                case eSpellType.DamageAdd:
                case eSpellType.PaladinArmorFactorBuff:
                case eSpellType.DexterityQuicknessBuff:
                case eSpellType.EnduranceRegenBuff:
                case eSpellType.CombatSpeedBuff:
                case eSpellType.AblativeArmor:
                case eSpellType.Bladeturn:
                case eSpellType.OffensiveProc:
                    if (spell.SpellType == eSpellType.CombatSpeedBuff)
                    {
                        GameObject speedTarget = Body.TargetObject;
                        if (speedTarget != null && !Body.IsWithinRadius(speedTarget, Body.MeleeAttackRange))
                            break;
                    }

                    if (!LivingHasEffect(Body, spell))
                        castSpell = true;
                    break;
            }

            return castSpell && Body.CastSpell(spell, m_mobSpellLine);
        }

        protected virtual bool CheckInstantOffensiveSpells(Spell spell)
        {
            if (spell == null || IsOutclassedDamageSpell(spell) || Body.Mana < BotBody.PowerCost(spell) ||
                !BardBotCrowdControlPolicy.AllowsOrdinaryOffense((eCharacterClass)BotBody.CharacterClass.ID, spell.SpellType) ||
                spell.HasRecastDelay && Body.GetSkillDisabledDuration(spell) > 0 ||
                EpicEncounterTactics.ForbidsSpell(BotBody, Body.TargetObject as GameLiving, spell) ||
                // As CanCastOffensiveSpell: nothing on a boss this bot must not hit (duo14: reavers' instant DoTs healed Funus).
                EpicEncounterTactics.MustNotHit(BotBody, Body.TargetObject as GameLiving) ||
                CompanionSpellOptions165.Blocks(BotBody, spell))
                return false;
            // #568 C2: an instant stun only interrupts or peels, no instant mez on the bot's own monster (Minstrel Stunning
            // Yell, Healer Paralyzing Glance); player-like enemies keep their PvP control
            if (!ControlAllowedOnTarget(spell, Body.TargetObject as GameLiving))
                return false;

            bool castSpell = false;

            switch (spell.SpellType)
            {
                case eSpellType.DirectDamage:
                case eSpellType.NightshadeNuke:
                case eSpellType.Lifedrain:
                case eSpellType.DexterityDebuff:
                case eSpellType.DexterityQuicknessDebuff:
                case eSpellType.StrengthDebuff:
                case eSpellType.StrengthConstitutionDebuff:
                case eSpellType.CombatSpeedDebuff:
                case eSpellType.DamageOverTime:
                case eSpellType.MeleeDamageDebuff:
                case eSpellType.ArmorAbsorptionDebuff:
                case eSpellType.AllStatsPercentDebuff:
                case eSpellType.CrushSlashThrustDebuff:
                case eSpellType.EffectivenessDebuff:
                case eSpellType.Disease:
                case eSpellType.Stun:
                case eSpellType.Mez:
                case eSpellType.Mesmerize:
                    // A point blank spell (range 0) hits around the caster: the old check wanted the target within range 0,
                    // so these were never cast (issue #17). Two or more monsters in the fight around it, nothing woken or pulled.
                    if (spell.IsPBAoE)
                    {
                        castSpell = InstantPointBlankWorthwhile(spell, Body.TargetObject as GameLiving);
                        break;
                    }
                    if (AreaBlastVetoed(spell, Body.TargetObject))
                        break;

                    if (!LivingHasEffect((GameLiving)Body.TargetObject, spell) && Body.IsWithinRadius(Body.TargetObject, spell.Range))
                        castSpell = true;
                    break;
            }

            ECSGameEffect pulseEffect = EffectListService.GetPulseEffectOnTarget(Body, spell);

            if (pulseEffect != null)
                return false;

            if (castSpell)
            {
                return Body.CastSpell(spell, m_mobSpellLine);
            }

            return false;
        }

        private bool IsMaintenanceTraveling() => BotBody is { } bot &&
            (bot.IsMoving || bot.IsReturningAfterRelease || bot.Group?.LivingLeader?.IsMoving == true ||
             bot.PersistentRecord?.Activity?.Contains("travel", StringComparison.OrdinalIgnoreCase) == true ||
             bot.PersistentRecord?.Activity?.Contains("walking", StringComparison.OrdinalIgnoreCase) == true);

        protected bool CheckDefensiveSpells(Spell spell)
        {
            if (spell.SpellType == eSpellType.SpeedEnhancement && spell.IsPulsing && !IsMaintenanceTraveling())
                return false;
            if (!CanCastDefensiveSpell(spell))
                return false;

            bool casted = false;

            // No pet near an encounter that devours pets (AutonomousPetSupport.PetEaterNear).
            if ((AutonomousPetSupport.IsMainPetSummon(spell.SpellType) || spell.SpellType == eSpellType.SummonMinion) &&
                AutonomousPetSupport.PetEaterNear(Body) != null)
                return false;

            Body.TargetObject = null;

            if (spell.NeedInstrument)
                return false;

            switch (spell.SpellType)
            {
                #region Summon

                case eSpellType.SummonCommander:
                case eSpellType.SummonUnderhill:
                case eSpellType.SummonDruidPet:
                case eSpellType.SummonSimulacrum:
                case eSpellType.SummonSpiritFighter:
                    if (Body.ControlledBrain != null)
                        return false;
                    Body.TargetObject = Body;
                    break;

                case eSpellType.SummonMinion:
                    if (Body.ControlledBrain != null)
                    {
                        IControlledBrain[] icb = Body.ControlledBrain.Body?.ControlledNpcList;
                        // A level-one Bonedancer Returned Commander has no
                        // subordinate array. Treat that as unavailable rather
                        // than aborting the bot's entire think turn. The
                        // autonomous pet policy replaces the commander when a
                        // valid rank becomes known.
                        if (icb == null || icb.Length == 0)
                            break;

                        int numberofpets = 0;

                        for (int i = 0; i < icb.Length; i++)
                        {
                            if (icb[i] != null)
                                numberofpets++;
                        }

                        if (numberofpets >= icb.Length)
                            break;

                        Body.TargetObject = Body;
                    }
                    break;

                #endregion

                #region Buffs

                case eSpellType.SpeedEnhancement when spell.IsPulsing:
                    if (!LivingHasEffect(Body, spell))
                        Body.TargetObject = Body;
                    break;

                case eSpellType.BodySpiritEnergyBuff:
                case eSpellType.HeatColdMatterBuff:
                case eSpellType.SpiritResistBuff:
                case eSpellType.EnergyResistBuff:
                case eSpellType.HeatResistBuff:
                case eSpellType.ColdResistBuff:
                case eSpellType.BodyResistBuff:
                case eSpellType.MatterResistBuff:
                case eSpellType.AllMagicResistBuff:
                case eSpellType.EnduranceRegenBuff:
                case eSpellType.PowerRegenBuff:
                case eSpellType.AblativeArmor:
                case eSpellType.AcuityBuff:
                case eSpellType.AFHitsBuff:
                case eSpellType.ArmorAbsorptionBuff:
                case eSpellType.BaseArmorFactorBuff:
                case eSpellType.SpecArmorFactorBuff:
                case eSpellType.PaladinArmorFactorBuff:
                case eSpellType.Buff:
                case eSpellType.CelerityBuff:
                case eSpellType.ConstitutionBuff:
                case eSpellType.CourageBuff:
                case eSpellType.CrushSlashTrustBuff:
                case eSpellType.DexterityBuff:
                case eSpellType.DexterityQuicknessBuff:
                case eSpellType.EffectivenessBuff:
                case eSpellType.FatigueConsumptionBuff:
                case eSpellType.FlexibleSkillBuff:
                case eSpellType.HasteBuff:
                case eSpellType.HealthRegenBuff:
                case eSpellType.HeroismBuff:
                case eSpellType.KeepDamageBuff:
                case eSpellType.MagicResistBuff:
                case eSpellType.MeleeDamageBuff:
                case eSpellType.MLABSBuff:
                case eSpellType.ParryBuff:
                case eSpellType.PowerHealthEnduranceRegenBuff:
                case eSpellType.StrengthBuff:
                case eSpellType.StrengthConstitutionBuff:
                case eSpellType.SuperiorCourageBuff:
                case eSpellType.ToHitBuff:
                case eSpellType.WeaponSkillBuff:
                case eSpellType.DamageAdd:
                case eSpellType.OffensiveProc:
                case eSpellType.DefensiveProc:
                case eSpellType.DamageShield:
                case eSpellType.SpeedEnhancement when spell.Target == eSpellTarget.PET:
                case eSpellType.CombatSpeedBuff when spell.Duration > 20:
                case eSpellType.CombatSpeedBuff when spell.IsConcentration:
                case eSpellType.MesmerizeDurationBuff when !spell.IsPulsing:
                case eSpellType.Bladeturn when !spell.IsPulsing:
                {
                    if (!BotBody.CanAffordConcentration(spell))
                        break;
                    // A specialist buffer leaves the base buffs to the group's healer bots (#491).
                    if (BotBuffTargetPolicy.LeavesBaseBuff(BotBody, spell))
                        break;
                    // #1153: no self or group damage shield; it would land on characters and break their roots.
                    if (BotBuffTargetPolicy.HeldBack(spell))
                        break;

                    if (spell.Target == eSpellTarget.REALM && !spell.IsPulsing)
                    {
                        Body.TargetObject = FindRandomMissingRealmBuffTarget(spell);
                        break;
                    }

                    if (spell.Target == eSpellTarget.PET)
                    {
                        if (spell.SpellType == eSpellType.DamageShield)
                            return false;

                        if (Body.ControlledBrain?.Body != null)
                        {
                            if (!LivingHasEffect(Body.ControlledBrain.Body, spell))
                                Body.TargetObject = Body.ControlledBrain.Body;
                        }

                        break;
                    }

                    if (!LivingHasEffect(Body, spell) && (spell.Target == eSpellTarget.SELF || BotBuffTargetPolicy.Benefits(BotBody, Body, spell)))
                    {
                        Body.TargetObject = Body;
                        break;
                    }

                    if (Body.Group != null)
                    {
                        if (spell.Target == eSpellTarget.REALM || spell.Target == eSpellTarget.GROUP)
                        {
                            foreach (GameLiving groupMember in Body.Group.GetMembersInTheGroup())
                            {
                                if (groupMember != Body)
                                {
                                    if (!LivingHasEffect(groupMember, spell) && Body.IsWithinRadius(groupMember, spell.Range) && groupMember.IsAlive &&
                                        BotBuffTargetPolicy.Benefits(BotBody, groupMember, spell))
                                    {
                                        Body.TargetObject = groupMember;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                    if (Body.TargetObject == null)
                        Body.TargetObject = FindMissingPartyPetBuffTarget(spell);
                }
                break;

                #endregion

                #region Cures

                case eSpellType.CureDisease:
                    if (Body.IsDiseased)
                    {
                        Body.TargetObject = Body;
                        break;
                    }

                    if (Body.Group != null)
                    {
                        foreach (GameLiving groupMember in Body.Group.GetMembersInTheGroup())
                        {
                            if (groupMember != Body && groupMember.IsDiseased && Body.IsWithinRadius(groupMember, spell.Range))
                            {
                                Body.TargetObject = groupMember;
                                break;
                            }
                        }
                    }
                    break;

                case eSpellType.CurePoison:
                    if (Body.IsPoisoned)
                    {
                        Body.TargetObject = Body;
                        break;
                    }

                    if (Body.Group != null)
                    {
                        foreach (GameLiving groupMember in Body.Group.GetMembersInTheGroup())
                        {
                            if (groupMember != Body && groupMember.IsPoisoned && Body.IsWithinRadius(groupMember, spell.Range))
                            {
                                Body.TargetObject = groupMember;
                                break;
                            }
                        }
                    }
                    break;

                case eSpellType.CureMezz:
                    if (Body.Group != null)
                    {
                        foreach (GameLiving groupMember in Body.Group.GetMembersInTheGroup())
                        {
                            if (groupMember != Body && groupMember.IsMezzed && Body.IsWithinRadius(groupMember, spell.Range))
                            {
                                Body.TargetObject = groupMember;
                                break;
                            }
                        }
                    }
                    break;

                #endregion
            }

            if (Body?.TargetObject != null)
            {
                casted = CastCoordinatedBuff(spell);
            }

            return casted;
        }

        bool CheckDefensiveSpells(List<Spell> spells)
        {
            List<(Spell, GameLiving)> spellsToCast = new(spells.Count);

            foreach (Spell spell in spells)
            {
                if (Body.InCombat && IsMaintainableClassBuff(spell))
                    continue;
                // Cast in the fight by TryShortCombatShield, never as upkeep.
                if (IsShortCombatShield(spell))
                    continue;
                // Caster-pet classes, including a Bonedancer's commander tree,
                // maintain their controlled pets through AutonomousPetSupport. The
                // generic defensive selector historically treated PET spells
                // as self buffs, queued the cast, then lost the AI turn when
                // the native target validation rejected it.  Repeating that on
                // every FOLLOW pulse starved formation movement forever after
                // the first successful summon.
                if (BotBody?.CharacterClass != null &&
                    AutonomousPetSupport.OwnsPetUpkeep(
                        (eCharacterClass)BotBody.CharacterClass.ID) &&
                    spell.Target is eSpellTarget.PET or eSpellTarget.CONTROLLED)
                {
                    continue;
                }
                if (CanCastDefensiveSpell(spell, out GameLiving target))
                    spellsToCast.Add((spell, target));
            }

            if (spellsToCast.Count == 0)
                return false;

            // #1245: a hired or /bot companion casts the highest rank it can afford of each buff, never a lower one that is
            // only there because the pick below is random. A higher rank that does not fit is no candidate, so its lower rank stays.
            if (BotBody.CastsHighestBuffRank)
                BotBuffRankPolicy.KeepHighestRanks(spellsToCast, static entry => entry.Item1, SkillBase.GetSpellByID);

            // The most critical buffs go first (#491): endurance regen, spec buffs and haste before the rest.
            int topPriority = spellsToCast.Max(entry => BotBuffTargetPolicy.Priority(BotBody, entry.Item1.SpellType));
            spellsToCast = spellsToCast.Where(entry => BotBuffTargetPolicy.Priority(BotBody, entry.Item1.SpellType) == topPriority).ToList();
            GameObject oldTarget = Body.TargetObject;
            (Spell spell, GameLiving target) spellToCast = BotBody.IsEndgameCompanion
                ? spellsToCast.OrderByDescending(entry => entry.Item1.Level).ThenByDescending(entry => entry.Item1.ID).First()
                : spellsToCast[Util.Random(spellsToCast.Count - 1)];
            Body.TargetObject = spellToCast.target;
            bool cast = CastCoordinatedBuff(spellToCast.spell);

            Body.TargetObject = oldTarget;
            return cast;

            bool CanCastDefensiveSpell(Spell spell, out GameLiving target)
            {
                target = null;
                if (CompanionFollowPolicy.DeferBuff(BotBody, spell)) return false;
                if (spell?.SpellType == eSpellType.Bladeturn && EpicEncounterTactics.NoBladeturnHere(BotBody)) return false;

                if (spell.Level > Body.Level || Body.Mana < BotBody.PowerCost(spell) ||
                    !BotBody.CanAffordConcentration(spell) ||
                    BotSongTwistPolicy.IsReservedPulse(BotBody, spell) ||
                    spell.NeedInstrument || BotInterruptPolicy.CastWouldBeLost(Body, spell) ||
                    (spell.HasRecastDelay && Body.GetSkillDisabledDuration(spell) > 0))
                {
                    return false;
                }

                target = FindTargetForDefensiveSpell(spell);
                return target != null;
            }
        }

        protected virtual GameLiving FindTargetForDefensiveSpell(Spell spell)
        {
            // Do not let the secondary defensive selector undo stationary PBT
            // upkeep by starting caster speed again on the next FOLLOW pulse.
            if (spell.SpellType == eSpellType.SpeedEnhancement && spell.IsPulsing && !IsMaintenanceTraveling())
                return null;
            if (BotBody != null && BotBuffTargetPolicy.LeavesBaseBuff(BotBody, spell))
                return null;
            if (spell.Target == eSpellTarget.REALM && !spell.IsPulsing && IsMaintainableClassBuff(spell))
                return FindRandomMissingRealmBuffTarget(spell);
            GameLiving target = null;

            switch (spell.SpellType)
            {
                case eSpellType.SpeedEnhancement when spell.IsPulsing:
                    if (!LivingHasEffect(Body, spell))
                        target = Body;
                    break;

                case eSpellType.BodySpiritEnergyBuff:
                case eSpellType.HeatColdMatterBuff:
                case eSpellType.AblativeArmor:
                case eSpellType.AcuityBuff:
                case eSpellType.AFHitsBuff:
                case eSpellType.ArmorAbsorptionBuff:
                case eSpellType.BaseArmorFactorBuff:
                case eSpellType.SpecArmorFactorBuff:
                case eSpellType.PaladinArmorFactorBuff:
                case eSpellType.Buff:
                case eSpellType.ConstitutionBuff:
                case eSpellType.CourageBuff:
                case eSpellType.CrushSlashTrustBuff:
                case eSpellType.DexterityBuff:
                case eSpellType.DexterityQuicknessBuff:
                case eSpellType.HealthRegenBuff:
                case eSpellType.StrengthBuff:
                case eSpellType.StrengthConstitutionBuff:
                case eSpellType.SuperiorCourageBuff:
                case eSpellType.DamageAdd:
                case eSpellType.OffensiveProc:
                case eSpellType.DefensiveProc:
                case eSpellType.Bladeturn when !spell.IsPulsing:
                    if (!LivingHasEffect(Body, spell) && (spell.Target == eSpellTarget.SELF || BotBuffTargetPolicy.Benefits(BotBody, Body, spell)))
                    {
                        target = Body;
                        break;
                    }

                    if (Body.Group != null && (spell.Target == eSpellTarget.REALM || spell.Target == eSpellTarget.GROUP))
                    {
                        foreach (GameLiving groupMember in Body.Group.GetMembersInTheGroup())
                        {
                            if (groupMember != Body && !LivingHasEffect(groupMember, spell) && Body.IsWithinRadius(groupMember, spell.Range) && groupMember.IsAlive &&
                                BotBuffTargetPolicy.Benefits(BotBody, groupMember, spell))
                            {
                                target = groupMember;
                                break;
                            }
                        }
                    }
                    if (target == null)
                        target = FindMissingPartyPetBuffTarget(spell);
                    break;
            }

            return target;
        }

        // Mirrors SpellHandler.HasConflictingEffectWith.
        public static bool DotsConflict(Spell spell, Spell existing) =>
            spell.ID == existing.ID ||
            (spell.EffectGroup != 0 || existing.EffectGroup != 0
                ? spell.EffectGroup == existing.EffectGroup
                : spell.SpellType == existing.SpellType);

        /// <summary>
        /// #567 A3: whether a present heal-over-time or regeneration effect holds a new one back: the server's conflict rule
        /// (<see cref="DotsConflict"/>), and an effect with no spell is still a block. Pure.
        /// </summary>
        public static bool HotBlockedBy(Spell hot, Spell existing) => existing == null || DotsConflict(hot, existing);

        /// <summary>#567 B5: when this healer first saw its party in the current fight (0: not in one).</summary>
        private long _healFightStart;

        /// <summary>
        /// #567 A3: a groupmate bot is casting (or has queued) a heal over time at this target that the server would make
        /// conflict with this one, so a second would only overwrite it.
        /// </summary>
        private bool GroupmateCastsHotAt(GameLiving target, Spell hot)
        {
            if (target == null || hot == null || Body.Group is not Group group)
                return false;
            foreach (GameLiving member in group.GetMembersInTheGroup())
                if (member != Body && member is GameBot mate &&
                    (CastsAt(mate.castingComponent?.SpellHandler) || CastsAt(mate.castingComponent?.QueuedSpellHandler)))
                    return true;
            return false;

            bool CastsAt(ISpellHandler handler) =>
                handler?.Spell is Spell other && handler.Target == target &&
                EffectHelper.GetEffectFromSpell(other) == EffectHelper.GetEffectFromSpell(hot) && DotsConflict(hot, other);
        }

        /// <summary>
        /// #1245 (owner, 2026-12-18): out of combat, a bot that casts the highest buff rank (<see cref="GameBot.CastsHighestBuffRank"/>)
        /// counts its OWN lower rank of this buff on <paramref name="target"/> as missing when <paramref name="spell"/>, the higher
        /// rank, fits now. The engine replaces the lower rank itself: two concentration effects of one kind cannot coexist, so
        /// <c>EffectListComponent.AddOrEnableEffectInternal</c> puts the weaker one in <c>effectsToStop</c> and ends it, which frees its
        /// concentration; nothing is cancelled by hand here. Another caster's effect, of any rank, or a rank that is not lower
        /// still counts as "has it", as before.
        /// "Fits" is the cast-time check as it is: the lower rank still holds its concentration when the higher is checked
        /// (<c>EffectListComponent.HandleConcentration</c> calls <c>SpellHandler.CheckConcentrationCost</c> before the weaker effect
        /// ends), so the higher rank needs free concentration of its own and no credit is given for the lower one. A higher rank that
        /// does not fit leaves the lower one running and is not tried again until it does. Reads effects only; remembers nothing.
        /// </summary>
        private bool OwnLowerRankIsReplaced(GameLiving target, Spell spell, eEffect spellEffect)
        {
            GameBot bot = BotBody;
            // The cheap conditions first: most callers are gamebots and fights, which end here without a rule-flag lookup.
            if (bot == null || !spell.IsConcentration || Body.InCombat || spell.Level > Body.Level ||
                !bot.CastsHighestBuffRank || Body.Mana < bot.PowerCost(spell) || !bot.CanAffordConcentration(spell))
                return false;

            // What the engine will compare (ECSGameEffect.IsBetterThan): the running effect's stored effectiveness against the
            // new cast's, 1 + BuffEffectiveness% of this bot now (SpellHandler.CalculateBuffDebuffEffectiveness; a bot's
            // SingleStatBuff spec factor is 1).
            double newEffectiveness = 1 + Body.GetModified(eProperty.BuffEffectiveness) * 0.01;
            bool replaces = false;
            foreach (ECSGameEffect existing in target.effectListComponent.GetEffects(spellEffect))
            {
                if (existing is not ECSGameSpellEffect { SpellHandler: { } handler } || handler.Caster != Body ||
                    !BotBuffRankPolicy.ReplacesOwnLowerRank(spell, handler.Spell, SkillBase.GetSpellByID, newEffectiveness, existing.Effectiveness))
                    return false;
                replaces = true;
            }

            return replaces;
        }

        public bool LivingHasEffect(GameLiving target, Spell spell)
        {
            if (target == null)
                return true;

            eEffect spellEffect = EffectHelper.GetEffectFromSpell(spell);

            if (spellEffect is eEffect.DirectDamage or eEffect.Pet or eEffect.Unknown)
                return false;

            ISpellHandler spellHandler = Body.castingComponent.SpellHandler;

            if (spellHandler != null && spellHandler.Spell.ID == spell.ID && spellHandler.Target == target)
                return true;

            ISpellHandler queuedSpellHandler = Body.castingComponent.QueuedSpellHandler;

            if (queuedSpellHandler != null && queuedSpellHandler.Spell.ID == spell.ID && queuedSpellHandler.Target == target)
                return true;

            if (spell.SpellType is eSpellType.OffensiveProc or eSpellType.DefensiveProc)
            {
                List<ECSGameSpellEffect> existingEffects = target.effectListComponent.GetSpellEffects(spellEffect);

                foreach (ECSGameSpellEffect effect in existingEffects)
                {
                    if (effect.SpellHandler.Spell.ID == spell.ID || (spell.EffectGroup > 0 && effect.SpellHandler.Spell.EffectGroup == spell.EffectGroup))
                        return true;
                    // A same-or-higher rank of this proc line already wins
                    // the effect conflict; recasting a lower rank only burns power.
                    if (spell.Group != 0 && effect.SpellHandler.Spell.Group == spell.Group &&
                        effect.SpellHandler.Spell.Level >= spell.Level)
                        return true;
                }

                return false;
            }

            // Every native Savage self-buff intentionally shares eEffect.SavageBuff.
            // A category-only lookup therefore made the first active buff suppress
            // all other DPS, haste, parry, evade, and resistance families.
            if (spellEffect == eEffect.SavageBuff)
                return target.effectListComponent.GetEffects(eEffect.SavageBuff)
                    .Any(effect => SavageBotCombatPolicy.SameBuffFamily(
                        spell, effect?.SpellHandler?.Spell));

            ECSGameEffect pulseEffect = EffectListService.GetPulseEffectOnTarget(target, spell);

            if (pulseEffect != null)
                return true;

            // #567 A3: a heal over time or a regeneration is held back
            // only by an effect the server would make it conflict with (SpellHandler.HasConflictingEffectWith), as DoTs are
            // below: a Skald's Song of Rest (effect group 72) no longer stops a Shaman's regeneration (71). Immunities as before.
            if (spellEffect is eEffect.HealOverTime or eEffect.HealthRegenBuff)
                return target.effectListComponent.GetSpellEffects(spellEffect).Any(effect => HotBlockedBy(spell, effect?.SpellHandler?.Spell)) ||
                       HasImmunityEffect(EffectHelper.GetImmunityEffectFromSpell(spell)) ||
                       HasImmunityEffect(EffectHelper.GetNpcImmunityEffectFromSpell(spell));

            // DoTs from different effect groups stack (Sluaghbinder Rot + Bane), so
            // only a DoT the server would treat as conflicting blocks a new one.
            if (spellEffect == eEffect.DamageOverTime)
                return target.effectListComponent.GetSpellEffects(spellEffect)
                    .Any(effect => effect?.SpellHandler?.Spell is Spell existing && DotsConflict(spell, existing));

            // #1245: the bot's own lower rank of this buff is not "has it" when the higher rank fits (OwnLowerRankIsReplaced).
            if (EffectListService.GetEffectOnTarget(target, spellEffect) != null && !OwnLowerRankIsReplaced(target, spell, spellEffect))
                return true;

            return HasImmunityEffect(EffectHelper.GetImmunityEffectFromSpell(spell)) || HasImmunityEffect(EffectHelper.GetNpcImmunityEffectFromSpell(spell));

            bool HasImmunityEffect(eEffect immunityEffect)
            {
                return immunityEffect is not eEffect.Unknown && EffectListService.GetEffectOnTarget(target, immunityEffect) != null;
            }
        }

        #endregion

        #region Healing

        private long nextCureTime = 0;

        /// <summary>The spell a BotHealTriage165 pick names (null for None).</summary>
        private Spell HealSpellFor(BotHealTriage165.HealPick pick) => pick switch
        {
            BotHealTriage165.HealPick.Instant => BotBody.HealInstant,
            BotHealTriage165.HealPick.InstantGroup => BotBody.HealInstantGroup,
            BotHealTriage165.HealPick.OverTime => BotBody.HealOverTime,
            BotHealTriage165.HealPick.Efficient => BotBody.HealEfficient,
            BotHealTriage165.HealPick.Big => BotBody.HealBig,
            BotHealTriage165.HealPick.Group => BotBody.HealGroup,
            _ => null,
        };

        bool CheckHealSpell(Spell spell)
        {
            return spell != null
                && !BotInterruptPolicy.CastWouldBeLost(BotBody, spell, includeSelfInterrupt: false)
                && (!spell.HasRecastDelay || BotBody.GetSkillDisabledDuration(spell) <= 0)
                && BotBody.Mana >= BotBody.PowerCost(spell);
        }

        private readonly BotSupportReach _supportReach = new();

        // Living Server (bot_living_death): an autonomous gamebot that can rez raises a real player of its
        // realm lying dead within 1,500 units who is not in its group. The player still gets the normal
        // accept/decline prompt, and is offered at most once every 90 seconds by any bot (a decline is not
        // answered with another box). Never while the bot or its group fights, never into hostile mobs, and
        // never by a bot on a siege job, holding a siege position, carrying a relic or in an RvR event force.
        // A corpse it can't reach within 20 seconds is skipped for 2 minutes (review 2026-10-16).
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<GamePlayer, (long BotId, long Until)> PlayerRezClaims = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<GamePlayer, long> PlayerRezOffered = new();
        public const int PlayerRezSearchRadius = 1_500;
        public const long PlayerRezOfferCooldownMs = 90_000;
        public const long PlayerRezApproachMs = 20_000;
        public const int PlayerRezHostileRadius = 700;
        private long _nextPlayerRezCheck;
        private long _nextRezBoxCheck;
        private GamePlayer _rezTarget;
        private long _rezTargetSince;
        private long _nextRezWalk;
        private readonly Dictionary<GamePlayer, long> _rezSkipped = new();
        public const long PlayerRezCastHoldMs = 30_000;

        private bool IsRezzableCorpse(GameBot bot, GamePlayer player, long now) =>
            player != null && !player.IsAlive && player.Realm == bot.Realm && player.ObjectState == GameObject.eObjectState.Active &&
            player.CurrentRegion == bot.CurrentRegion && (bot.Group == null || player.Group != bot.Group) &&
            bot.IsWithinRadius(player, PlayerRezSearchRadius) && player.TempProperties.GetProperty<GameLiving>("RESURRECT_CASTER") == null &&
            !(_rezSkipped.TryGetValue(player, out long skipped) && now < skipped) &&
            !(PlayerRezOffered.TryGetValue(player, out long offered) && now < offered) &&
            (!PlayerRezClaims.TryGetValue(player, out var claim) || claim.BotId == bot.DatabaseID || claim.Until < now);

        private static bool HostilesNear(GameBot bot, GameLiving corpse) =>
            corpse.GetNPCsInRadius(PlayerRezHostileRadius).Any(npc => npc != null && npc.IsAlive && npc is not GameBot &&
                npc.Brain is IOldAggressiveBrain { AggroLevel: > 0 } && GameServer.ServerRules.IsAllowedToAttack(npc, bot, true));

        // 1.2 play-check prep (2026-11-15): every RvR gamebot keeps its force id ("rvr-<id>") once it has run its RvR goal,
        // and it is never cleared, so "has a force id" meant no bot that had ever done RvR (every bot in a battleground or
        // the frontier) would rez a stranger. The schedule had the same mistake, fixed in 1.1.3; the id's event is asked.
        private static bool FreeToRezStrangers(GameBot bot) =>
            FreeToRezStrangers(bot.IsOnStableMasterRoute, bot.IsReturningAfterRelease, BotSiegeRuntime.Assigned(bot),
                BotSiegeRuntime.HoldingPosition(bot), bot.TempProperties.GetProperty<GameRelic>(GameRelic.PLAYER_CARRY_RELIC_WEAK) != null,
                AutonomousBotSchedule.InRealmEvent(bot));

        /// <summary>The rule, pure: a bot may rez a player outside its group unless it travels, runs back after a death, is at
        /// a siege, carries a relic or is committed to a realm event (a force id alone is not one).</summary>
        public static bool FreeToRezStrangers(bool onStableRoute, bool returningAfterRelease, bool atSiege, bool holdingSiegePosition,
            bool carryingRelic, bool inRealmEvent) =>
            !onStableRoute && !returningAfterRelease && !atSiege && !holdingSiegePosition && !carryingRelic && !inRealmEvent;

        private long _nextRezSkipReport;

        /// <summary>
        /// Says in the server log why a rez bot near a dead player of its realm is not rezzing them (at most
        /// every 15 seconds per bot), so a missing rez can be checked in game (in-game check 2026-10-17).
        /// </summary>
        private void ReportRezSkip(GameBot bot, string reason, long now)
        {
            if (now < _nextRezSkipReport || !log.IsInfoEnabled || bot?.CurrentRegion == null)
                return;
            _nextRezSkipReport = now + 15_000;
            GamePlayer corpse = ClientService.Instance.GetPlayersOfRegion(bot.CurrentRegion).FirstOrDefault(player =>
                player != null && !player.IsAlive && player.Realm == bot.Realm && bot.IsWithinRadius(player, PlayerRezSearchRadius));
            if (corpse == null)
                return;
            string detail = reason == "no_rezzable_corpse"
                ? $" hostiles_near={HostilesNear(bot, corpse)} same_group={bot.Group != null && corpse.Group == bot.Group} " +
                  $"box_open={corpse.TempProperties.GetProperty<GameLiving>("RESURRECT_CASTER") != null} " +
                  $"recently_offered={PlayerRezOffered.TryGetValue(corpse, out long offered) && now < offered} " +
                  $"skipped={_rezSkipped.TryGetValue(corpse, out long skipped) && now < skipped}"
                : string.Empty;
            log.Info($"LIVING_SERVER_REZ_SKIP bot=\"{bot.Name}\" corpse=\"{corpse.Name}\" distance={(int)bot.GetDistanceTo(corpse)} reason={reason}{detail}");
        }

        private void DropRezTarget(long now, bool skip)
        {
            if (skip && _rezTarget != null)
            {
                foreach (GamePlayer stale in _rezSkipped.Where(pair => pair.Value < now).Select(pair => pair.Key).ToArray())
                    _rezSkipped.Remove(stale);
                _rezSkipped[_rezTarget] = now + 120_000;
            }
            if (_rezTarget != null && PlayerRezClaims.TryGetValue(_rezTarget, out var claim) && claim.BotId == BotBody?.DatabaseID)
                PlayerRezClaims.TryRemove(_rezTarget, out _);
            _rezTarget = null;
        }

        private bool TryResurrectNearbyPlayer()
        {
            GameBot bot = BotBody;
            long now = GameLoop.GameLoopTime;
            if (!AutonomousLivingServer.DeathOn || bot?.IsAutonomousWorldBot != true || bot.IsTemporaryGroupHelper ||
                bot.IsPlayerLedGroup || !bot.IsAlive || bot.ResurrectionSpell == null || bot.CurrentRegion == null)
            {
                if (_rezTarget != null)
                    DropRezTarget(now, false);
                if (AutonomousLivingServer.DeathOn && bot?.ResurrectionSpell != null && bot.IsPlayerLedGroup)
                    ReportRezSkip(bot, "in_player_group", now);
                else if (AutonomousLivingServer.DeathOn && bot?.IsAutonomousWorldBot == true && bot.IsAlive && bot.ResurrectionSpell == null &&
                         AutonomousLivingServer.IsRezClassId(bot.CharacterClass?.ID ?? 0))
                    ReportRezSkip(bot, "no_rez_spell", now);
                return false;
            }
            if (bot.IsCasting)
                return bot.castingComponent.SpellHandler?.Spell?.SpellType == eSpellType.Resurrect && bot.TargetObject is GamePlayer;
            // A rez box from a gamebot is open: once it closes (accepted, declined or timed out), no bot offers
            // again for 90 seconds. Checked by every rez bot nearby, whatever its mana or fight state.
            if (now >= _nextRezBoxCheck)
            {
                _nextRezBoxCheck = now + 2_000;
                foreach (GamePlayer player in ClientService.Instance.GetPlayersOfRegion(bot.CurrentRegion))
                    if (!player.IsAlive && player.TempProperties.GetProperty<GameLiving>("RESURRECT_CASTER") is GameBot)
                        PlayerRezOffered[player] = now + PlayerRezOfferCooldownMs;
            }
            if (bot.InCombat || HasAggro || bot.IsCrowdControlled || bot.IsSilenced || !FreeToRezStrangers(bot) ||
                bot.Group != null && bot.Group.GetMembersInTheGroup().Any(member => member.IsAlive && member.InCombat))
            {
                if (_rezTarget != null)
                    DropRezTarget(now, false);
                ReportRezSkip(bot, bot.InCombat ? "in_combat" : HasAggro ? "has_aggro" : !FreeToRezStrangers(bot) ? "busy" :
                    bot.IsCrowdControlled || bot.IsSilenced ? "controlled" : "group_fighting", now);
                return false;
            }
            Spell resurrection = bot.ResurrectionSpell;
            GamePlayer corpse = _rezTarget;
            if (!IsRezzableCorpse(bot, corpse, now))
            {
                if (_rezTarget != null)
                    DropRezTarget(now, false);
                corpse = null;
                if (now < _nextPlayerRezCheck)
                    return false;
                _nextPlayerRezCheck = now + 2_000;
                if (resurrection.Level > bot.Level || !CheckHealSpell(resurrection))
                {
                    ReportRezSkip(bot, resurrection.Level > bot.Level ? "spell_level" : "spell_not_ready", now);
                    return false;
                }
                if (PlayerRezClaims.Count > 8)
                    foreach (var stale in PlayerRezClaims.Where(pair => pair.Value.Until < now || pair.Key.IsAlive).Select(pair => pair.Key).ToArray())
                        PlayerRezClaims.TryRemove(stale, out _);
                if (PlayerRezOffered.Count > 8)
                    foreach (var stale in PlayerRezOffered.Where(pair => pair.Value < now).Select(pair => pair.Key).ToArray())
                        PlayerRezOffered.TryRemove(stale, out _);
                List<GamePlayer> players = ClientService.Instance.GetPlayersOfRegion(bot.CurrentRegion);
                corpse = players
                    .Where(player => IsRezzableCorpse(bot, player, now) && !HostilesNear(bot, player))
                    .OrderBy(Body.GetDistanceTo).FirstOrDefault();
                if (corpse == null)
                {
                    ReportRezSkip(bot, "no_rezzable_corpse", now);
                    return false;
                }
                // One bot per corpse; the claim is taken atomically so two bots thinking at once can't both start.
                if (!PlayerRezClaims.TryAdd(corpse, (bot.DatabaseID, now + 30_000)) &&
                    !(PlayerRezClaims.TryGetValue(corpse, out var held) && held.BotId == bot.DatabaseID))
                {
                    if (!(PlayerRezClaims.TryGetValue(corpse, out var old) && old.Until < now &&
                          PlayerRezClaims.TryUpdate(corpse, (bot.DatabaseID, now + 30_000), old)))
                        return false;
                }
                _rezTarget = corpse;
                _rezTargetSince = now;
                // 1.1.3: the healer says it is coming ("need a rez? omw"), once per death (AutonomousLivingServer.Engage.cs).
                AutonomousLivingServer.OnRezClaimed(bot, corpse);
            }
            if (!CheckHealSpell(resurrection))
                return false;
            int range = bot.castingComponent.CalculateSpellRange(resurrection);
            if (!bot.IsWithinRadius(corpse, range) || !BotGroupSupport.HasCorpseLineOfSight(bot, corpse))
            {
                if (now - _rezTargetSince > PlayerRezApproachMs || HostilesNear(bot, corpse))
                {
                    if (log.IsInfoEnabled)
                        log.Info($"LIVING_SERVER_REZ_SKIP bot=\"{bot.Name}\" corpse=\"{corpse.Name}\" distance={(int)bot.GetDistanceTo(corpse)} " +
                                 $"reason={(HostilesNear(bot, corpse) ? "hostiles_near" : "could_not_reach")} line_of_sight={BotGroupSupport.HasCorpseLineOfSight(bot, corpse)}");
                    DropRezTarget(now, true);
                    return false;
                }
                if (now >= _nextRezWalk || !bot.IsMoving)
                {
                    _nextRezWalk = now + 3_000;
                    bot.StopMovingOnPath();
                    bot.WalkTo(new Point3D(corpse.X, corpse.Y, corpse.Z), bot.MaxSpeed);
                }
                return true;
            }
            var handler = ScriptMgr.CreateSpellHandler(bot, resurrection, m_mobSpellLine);
            if (handler == null || bot.Mana < Math.Max(bot.PowerCost(resurrection), handler.PowerCost(corpse)))
            {
                if (log.IsInfoEnabled)
                    log.Info($"LIVING_SERVER_REZ_SKIP bot=\"{bot.Name}\" corpse=\"{corpse.Name}\" reason={(handler == null ? "no_handler" : "no_power")}");
                DropRezTarget(now, true);
                return false;
            }
            GameObject previous = bot.TargetObject;
            bot.attackComponent.StopAttack();
            bot.StopFollowing();
            bot.StopMoving();
            bot.TargetObject = corpse;
            if (!bot.CastSpell(resurrection, m_mobSpellLine, false))
            {
                if (log.IsInfoEnabled)
                    log.Info($"LIVING_SERVER_REZ_SKIP bot=\"{bot.Name}\" corpse=\"{corpse.Name}\" reason=cast_refused");
                bot.TargetObject = previous;
                DropRezTarget(now, true);
                return false;
            }
            // Held briefly while the cast runs; the 90-second hold starts when the box actually opens (above).
            PlayerRezOffered[corpse] = now + PlayerRezCastHoldMs;
            if (log.IsInfoEnabled)
                log.Info($"LIVING_SERVER_REZ bot=\"{bot.Name}\" corpse=\"{corpse.Name}\" distance={(int)bot.GetDistanceTo(corpse)}");
            DropRezTarget(now, false);
            AutonomousLivingServer.OnOfferingRez(bot, corpse);
            return true;
        }

        /// <summary>
        /// A group member a heal or buff may be aimed at: this bot, or a member within
        /// 2,500 units in the same region that is not being skipped after a failed approach.
        /// </summary>
        private long _nextRaidCureScan;
        private long _nextRaidCureLog;

        /// <summary>
        /// A mesmerized member of this bot's raid, of any party, that it can cure from where it stands, or null: autonomous
        /// raiders with the cure only, scanned twice a second (<see cref="RaidCureMezz"/>).
        /// </summary>
        private GameLiving RaidMezzedToCure()
        {
            if (!BotBody.IsAutonomousWorldBot || BotBody.CureMezz == null || BotBody.Group == null) return null;
            long now = GameLoop.GameLoopTime;
            if (now < _nextRaidCureScan) return null;
            _nextRaidCureScan = now + 500;
            if (AutonomousRealmRaid.GetView(BotBody.Group) == null || !CheckHealSpell(BotBody.CureMezz)) return null;
            int range = BotBody.castingComponent.CalculateSpellRange(BotBody.CureMezz);
            var living = new List<GameLiving>();
            var mezzed = new List<RaidCureMezz.Mezzed>();
            foreach (GameLiving member in AutonomousRealmRaid.SupportMembers(BotBody))
            {
                if (member == null || member == Body || !member.IsAlive || !member.IsMezzed ||
                    member.CurrentRegion != Body.CurrentRegion || !Body.IsWithinRadius(member, range))
                    continue;
                GameBot bot = member as GameBot;
                living.Add(member);
                mezzed.Add(new(member.ObjectID, bot?.CureMezz != null,
                    bot?.CharacterClass != null && BotPartyRoles.IsHealingClass((eCharacterClass)bot.CharacterClass.ID),
                    BotPartyRoles.IsTank(bot)));
            }
            // Sweep 7c (H-1): a raider another curer is curing is left out, and the one taken is claimed for the cast.
            long curer = Body.ObjectID;
            int pick = RaidCureMezz.Choose(mezzed, curer, id => RaidCureClaims.IsClaimed(RaidCureClaims.Kind.Mezz, id, curer, now));
            if (pick < 0) return null;
            if (!RaidCureClaims.TryClaim(RaidCureClaims.Kind.Mezz, mezzed[pick].Id, curer, now, BotBody.CureMezz.CastTime)) return null;
            if (now >= _nextRaidCureLog && log.IsInfoEnabled)
            {
                _nextRaidCureLog = now + 15_000;
                log.Info($"RAID_CURE_MEZZ bot={Body.Name} class=\"{BotBody.CharacterClass?.Name}\" target=\"{living[pick].Name}\" " +
                         $"rank={RaidCureMezz.Rank(mezzed[pick])} mezzedInReach={mezzed.Count} spell=\"{BotBody.CureMezz.Name}\"");
            }
            return living[pick];
        }

        private bool InSupportReach(GameLiving member) =>
            member == Body || member != null && member.CurrentRegion == Body.CurrentRegion &&
            Body.IsWithinRadius(member, BotSupportReach.SupportRadius) &&
            !_supportReach.IsSkipped(member, GameLoop.GameLoopTime);

        // Owner 2026-10-27: a /spawn companion does not walk away from its player to heal or buff a member that is
        // far from the player (in a battleground the Cleric and Friar ran off alone to buff a revived Paladin).
        public const int CompanionSupportLeash = 1_500;

        public static bool LeavesPlayerToSupport(bool temporaryCompanion, bool autonomous, bool playerNear, int targetToPlayer) =>
            temporaryCompanion && !autonomous && playerNear && targetToPlayer > CompanionSupportLeash;

        private bool LeavesPlayerToSupport(GameLiving target) =>
            AssistedPlayer is { IsAlive: true } player && LeavesPlayerToSupport(BotBody?.IsTemporaryGroupHelper == true,
                BotBody?.IsAutonomousWorldBot == true, player.CurrentRegionID == Body.CurrentRegionID,
                player.CurrentRegionID == target.CurrentRegionID ? (int)player.GetDistanceTo(target) : int.MaxValue);

        /// <summary>
        /// Walks toward a group member that is out of range of a heal or buff. False once the
        /// walk has made no progress for 12 seconds (that member is then skipped for 30).
        /// </summary>
        private bool ApproachSupportTarget(GameLiving target)
        {
            // #846: a camped healer or buffer doesn't walk out of the camp; the player comes back to it.
            if (target == null || target == Body || !InSupportReach(target) || LeavesPlayerToSupport(target) ||
                PartyCamp.LeavesCamp(BotBody, target) ||
                !_supportReach.KeepApproaching(target, Body.GetDistanceTo(target), GameLoop.GameLoopTime))
                return false;
            BotBody.WalkTo(new Point3D(target.X, target.Y, target.Z), BotBody.MaxSpeed);
            return true;
        }

        public bool CheckHeals()
        {
            using var aiProfile = AiProfile.Scope(AiSystem.CombatHeals); // AI_PROFILE: measures only
            const byte ManaThreshold = 90;
            const long CureDelay = 5000;

            if (AlreadyCheckedHeals || (!Body.CanCastHealSpells && !(Body.Group != null && BotBody.ResurrectionSpell != null)) || Body.IsStunned || Body.IsMezzed || Body.IsSilenced)
                return false;

            AlreadyCheckedHeals = true;

            // #667 step 3c: the player's rez order first (now, healers first, one rezzer per corpse).
            if (TryGroupOrderRez())
                return true;
            if (TryResurrectGroupMember())
                return true;
            if (TryResurrectSiegeComrade())
                return true;

            if (!Body.CanCastHealSpells) return false;

            // Check if we can cast any instant heals
            bool canCastInstantHeal = CheckHealSpell(BotBody.HealInstant);
            bool canCastInstantGroupHeal = CheckHealSpell(BotBody.HealInstantGroup);

            // A hit only costs a heal still casting at its half-cast point (BotInterruptPolicy): give up only when no heal can land.
            if (BotBody.IsBeingInterruptedByOther && !canCastInstantHeal && !canCastInstantGroupHeal &&
                !CheckHealSpell(BotBody.HealBig) && !CheckHealSpell(BotBody.HealEfficient) && !CheckHealSpell(BotBody.HealGroup) &&
                !CheckHealSpell(BotBody.HealOverTime) && !CheckHealSpell(BotBody.HealOverTimeGroup))
                return false;

            bool isCastingHeal = BotBody.IsCasting && BotBody.castingComponent.SpellHandler.Spell.IsHealing &&
                !BotSongTwistPolicy.HasMobileSongCast(BotBody);

            if (isCastingHeal && !canCastInstantHeal && !canCastInstantGroupHeal)
                return true;

            // Working variables
            int amountToHeal = 0;
            int numEmergency = 0;
            int numNeedHealing = 0;
            // Own-party members in reach under RaidCurePoison.DangerPercent (the raid cure waits for them).
            int partyInDanger = 0;
            // The 1.2.1 Summoner Pain rules in Summoner's Hall only; v1.2's elsewhere (RaidCurePoison.PainRules).
            bool painRules = RaidCurePoison.PainRules(Body.CurrentRegionID);
            Spell spellToCast = null;
            GameLiving spellTarget = null;
            bool startedCasting = false;
            // #567 B1-B5 (bot_healer_period_rules, on by default): the 1.65 healer (BotHealTriage165). Off: the rules before.
            // Never in a raid or a warband (shared support) or against a boss with a tactic: those keep their own rules.
            bool raidSupport = AutonomousRealmRaid.HasSharedSupport(BotBody);
            // A boss fight holds steady from think to think: the healer's, the assisted player's or the party leader's target.
            bool bossFight = BotHealTriage165.IsBossTarget(Body.TargetObject) ||
                BotHealTriage165.IsBossTarget(AssistedPlayer?.TargetObject) ||
                BotHealTriage165.IsBossTarget(Body.Group?.LivingLeader?.TargetObject);
            bool periodRules = BotHealTriage165.Applies(BotHealTriage165.On, raidSupport, bossFight);
            // #860 item 6 (owner decision 90A): in a raid or epic fight a healer under 30% power heals only raiders under 50% until
            // its power is back to 50% (RaidHealerPower).
            bool powerTriage = UpdatePowerTriage(IsHealer && InRaidPowerFight(raidSupport, bossFight));
            // The most hurt patient in reach, for triage when the turn's pick is above its line.
            GameLiving mostHurt = null;
            // B4's tank: the most hurt living tank in reach, found in the group walk below (no second walk, no allocation).
            GameLiving preHotTank = null;
            int healerNeedAt = BotHealTriage165.HealerNeedAt(periodRules);
            bool partyInFight = false;
            // B2: a tank is triaged 10 points lower (never into the emergency band); without the rules, plain health.
            int TriageHealth(GameLiving living) =>
                periodRules ? BotHealTriage165.TriageHealth(living.HealthPercent, BotHealTriage165.IsTank(living)) : living.HealthPercent;

            // Check group health
            if (Body.Group != null)
            {
                foreach (GameLiving member in Body.Group.GetMembersInTheGroup())
                {
                    if (!member.IsAlive || !InSupportReach(member))
                        continue;
                    partyInFight |= member.InCombat || member.IsAttacking;
                    if (periodRules && BotHealTriage165.IsTank(member) &&
                        (preHotTank == null || member.HealthPercent < preHotTank.HealthPercent))
                        preHotTank = member;

                    int deficit = member.MaxHealth - member.Health;

                    if (deficit > 0)
                    {
                        amountToHeal += deficit;
                        if (mostHurt == null || member.HealthPercent < mostHurt.HealthPercent) mostHurt = member;
                        if (RaidCurePoison.InDanger(member.HealthPercent, member.IsPoisoned, painRules)) partyInDanger++;
                        int triage = TriageHealth(member);

                        if (triage < 65)
                        {
                            numNeedHealing++;

                            if (member.HealthPercent < 40)
                                numEmergency++;

                            if (!BotBody.IsTemporaryGroupHelper
                                    ? spellTarget == null || triage < TriageHealth(spellTarget)
                                    : TemporaryCompanionPetHealing.PreferHealingTarget(BotBody, member, spellTarget))
                                spellTarget = member;
                        }
                        else if (IsHealer && triage < healerNeedAt)
                        {
                            numNeedHealing++;

                            if (!BotBody.IsTemporaryGroupHelper
                                    ? spellTarget == null || triage < TriageHealth(spellTarget)
                                    : TemporaryCompanionPetHealing.PreferHealingTarget(BotBody, member, spellTarget))
                                spellTarget = member;
                        }
                    }
                }

                // A temporary companion treats the exact player-led party's
                // pets as party-adjacent heal targets. Attached pets are walked as a
                // bounded tree; the local-radius pass also finds Theurgist and
                // Animist field pets which native code intentionally leaves
                // outside ControlledBrain. Ownership must resolve to the player
                // or an exact-group temporary companion.
                if (BotBody.IsTemporaryGroupHelper)
                {
                    int fieldPetRange = new[]
                    {
                        BotBody.HealInstant, BotBody.HealBig, BotBody.HealEfficient,
                        BotBody.HealOverTime, BotBody.HealGroup, BotBody.HealInstantGroup
                    }.Where(spell => spell != null)
                     .Select(spell => BotBody.castingComponent.CalculateSpellRange(spell))
                     .DefaultIfEmpty(0).Max();

                    foreach (GameNPC playerPet in TemporaryCompanionPetHealing.TriageTargets(BotBody, fieldPetRange))
                    {
                        int deficit = playerPet.MaxHealth - playerPet.Health;
                        if (deficit <= 0)
                            continue;

                        amountToHeal += deficit;
                        if (playerPet.HealthPercent < 65)
                        {
                            numNeedHealing++;
                            if (playerPet.HealthPercent < 40)
                                numEmergency++;
                            if (TemporaryCompanionPetHealing.PreferHealingTarget(BotBody, playerPet, spellTarget))
                                spellTarget = playerPet;
                        }
                        else if (IsHealer && playerPet.HealthPercent < 80)
                        {
                            numNeedHealing++;
                            if (TemporaryCompanionPetHealing.PreferHealingTarget(BotBody, playerPet, spellTarget))
                                spellTarget = playerPet;
                        }
                    }
                }

                // A player-led bot party exists to support its player leader.  When the
                // leader needs a heal, prefer that player over autonomous bot members;
                // healthy leaders do not prevent the healer from tending the rest.
                GamePlayer assistedPlayer = AssistedPlayer;
                if (BotBody.IsPlayerLedGroup && assistedPlayer?.IsAlive == true && Body.Group.IsInTheGroup(assistedPlayer) &&
                    InSupportReach(assistedPlayer))
                {
                    bool playerNeedsHealing = TriageHealth(assistedPlayer) < 65 || (IsHealer && TriageHealth(assistedPlayer) < healerNeedAt);
                    if (playerNeedsHealing)
                        spellTarget = assistedPlayer;
                }

                // A real relic carrier remains fully governed by native relic
                // rules.  For an allied group member in a legal heal range,
                // however, keeping that carrier alive takes precedence over
                // ordinary group triage.
                // #572: the relic carriers read through a 2 s server-wide cache (BotBrain.RvrSupport.cs).
                GameLiving relicCarrier = RelicCarriers()
                    .FirstOrDefault(carrier => carrier?.IsAlive == true && carrier.Realm == BotBody.Realm &&
                                               (Body.Group.IsInTheGroup(carrier) || BotBody.IsAutonomousWorldBot &&
                                                AutonomousObjectiveAssignments.Is(BotBody, eAutonomousObjectiveKind.RvR)) && CanHealRelicCarrier(carrier));
                if (relicCarrier != null && relicCarrier.HealthPercent < 100 &&
                    (!BotBody.IsTemporaryGroupHelper ||
                     TemporaryCompanionPetHealing.PreferHealingTarget(BotBody, relicCarrier, spellTarget)))
                {
                    spellTarget = relicCarrier;
                    // A 80-99% carrier may not have met ordinary triage's
                    // threshold, so make the existing non-emergency spell
                    // selection operational without inventing extra deficit or
                    // altering its real emergency threshold.
                    numNeedHealing = Math.Max(1, numNeedHealing);
                }
            }
            else
            {
                amountToHeal = BotBody.MaxHealth - BotBody.Health;

                if (amountToHeal > 0)
                {
                    spellTarget = BotBody;

                    if (BotBody.HealthPercent < 65)
                    {
                        numNeedHealing = 1;

                        if (BotBody.HealthPercent < 40)
                            numEmergency = 1;
                    }
                }
            }

            // RvR support uses ordinary, range/LOS-checked single-target heals.
            // This does not extend PvE/companion triage to unrelated NPCs.
            if (BotBody.IsAutonomousWorldBot && AutonomousObjectiveAssignments.Is(BotBody, eAutonomousObjectiveKind.RvR))
            {
                // #572: held 2 s, ranked before any line-of-sight raycast (BotBrain.RvrSupport.cs).
                GameLiving support = RvrSupportTarget();
                if (support != null && (spellTarget == null || spellTarget.HealthPercent >= 40 || support.HealthPercent < spellTarget.HealthPercent))
                {
                    spellTarget = support;
                    amountToHeal = Math.Max(amountToHeal, support.MaxHealth - support.Health);
                    numNeedHealing = Math.Max(1, numNeedHealing);
                    if (support.HealthPercent < 40) numEmergency = Math.Max(1, numEmergency);
                }
            }

            // A storming battleground healer heals its fellow stormers. Ungrouped (as gamebots on a battleground tour are), it
            // healed only itself: the RvR block above is for the frontier objective. Owner, 2026-11-16: the zerg's healers
            // stood behind and kept its fighters up while they killed the gate's guards. The same range and line-of-sight
            // checks as the RvR block; companions and players' groups are untouched (only autonomous stormers qualify).
            if (BotBody.IsAutonomousWorldBot && BattlegroundBrackets.IsBattlegroundRegion(Body.CurrentRegionID) &&
                AutonomousBattlegroundKeepRally.IsStorming(Body.CurrentRegionID, Body.Realm, BotBody.DatabaseID))
            {
                GameLiving stormer = Body.GetNPCsInRadius((ushort)AutonomousBattlegroundKeepRally.StormerHealRadius).OfType<GameBot>()
                    .Where(other => other != Body && other.IsAlive && other.Realm == Body.Realm &&
                        other.HealthPercent < AutonomousBattlegroundKeepRally.StormerHealBelowPercent)
                    .OrderBy(other => other.HealthPercent)
                    .Take(4)
                    .FirstOrDefault(other => AutonomousBattlegroundKeepRally.IsStorming(Body.CurrentRegionID, Body.Realm, other.DatabaseID) &&
                        PathfindingProvider.Instance.HasLineOfSight(Body.CurrentZone, new(Body.X, Body.Y, Body.Z),
                            new(other.X, other.Y, other.Z), PathfindingProvider.Instance.DefaultFilters));
                if (stormer != null && (spellTarget == null || spellTarget.HealthPercent >= 40 || stormer.HealthPercent < spellTarget.HealthPercent))
                {
                    spellTarget = stormer;
                    amountToHeal = Math.Max(amountToHeal, stormer.MaxHealth - stormer.Health);
                    numNeedHealing = Math.Max(1, numNeedHealing);
                    if (stormer.HealthPercent < 40) numEmergency = Math.Max(1, numEmergency);
                    AutonomousBattlegroundKeepRally.NoteStormerHeal(Body.CurrentRegionID, Body.Realm);
                }
            }

            if (raidSupport)
            {
                // Lowest-health raid member or pet in range, without sorting the whole roster.
                GameLiving raidPatient = null;
                foreach (GameLiving m in AutonomousRealmRaid.SupportMembers(BotBody))
                    if (m != null && m.IsAlive && m.CurrentRegionID == Body.CurrentRegionID && m.HealthPercent < 80 &&
                        Body.IsWithinRadius(m, 1800) && (raidPatient == null || m.HealthPercent < raidPatient.HealthPercent))
                        raidPatient = m;
                foreach (GameLiving m in AutonomousRealmRaid.SupportPets(BotBody, 1800))
                    if (m.HealthPercent < 80 && (raidPatient == null || m.HealthPercent < raidPatient.HealthPercent))
                        raidPatient = m;
                // dragon-fight M1: a real player of the realm fighting beside the raid, not in its parties, is healed too
                foreach (GameLiving m in BotGroupSupport.RaidGuests(BotBody))
                    if (m.IsAlive && m.CurrentRegionID == Body.CurrentRegionID && m.HealthPercent < 80 &&
                        Body.IsWithinRadius(m, 1800) && (raidPatient == null || m.HealthPercent < raidPatient.HealthPercent))
                        raidPatient = m;
                if (raidPatient != null && (mostHurt == null || raidPatient.HealthPercent < mostHurt.HealthPercent))
                    mostHurt = raidPatient;
                if (raidPatient != null && (spellTarget == null || raidPatient.HealthPercent < spellTarget.HealthPercent))
                {
                    spellTarget = raidPatient;
                    numNeedHealing = Math.Max(1, numNeedHealing);
                    if (raidPatient.HealthPercent < 40) numEmergency = Math.Max(1, numEmergency);
                }
            }

            // 1.2: a raider an encounter just threw, teleported or jailed comes first (EncounterDisplacementRecovery.PreferPatient).
            GameLiving displacedPatient = EncounterDisplacementRecovery.DisplacedPatient(BotBody, spellTarget, InSupportReach);
            if (displacedPatient != null)
            {
                spellTarget = displacedPatient;
                amountToHeal = Math.Max(amountToHeal, displacedPatient.MaxHealth - displacedPatient.Health);
                numNeedHealing = Math.Max(1, numNeedHealing);
                if (displacedPatient.HealthPercent < 40) numEmergency = Math.Max(1, numEmergency);
            }

            // 1.2 (epic wave 2): the raider a boss mechanic marks (a glare's, the party under Xanxicar's stomp, anyone under
            // half beside Legion) comes next (EpicEncounterTactics.SignalPatient).
            GameLiving markedPatient = displacedPatient == null ? EpicEncounterTactics.SignalPatient(BotBody, spellTarget, InSupportReach) : null;
            if (markedPatient != null)
            {
                spellTarget = markedPatient;
                amountToHeal = Math.Max(amountToHeal, markedPatient.MaxHealth - markedPatient.Health);
                numNeedHealing = Math.Max(1, numNeedHealing);
                if (markedPatient.HealthPercent < 40) numEmergency = Math.Max(1, numEmergency);
            }

            // 1.2.2 (#412): in the Green Knight's fight half a heal on a raider his tree hits is threat on that tree, and pulls it
            // onto the healer, who is then silenced: such a raider waits until under half while another is healed (or none).
            if (spellTarget != null && displacedPatient == null && spellTarget != Body &&
                EpicEncounterTactics.GreenKnightHoldsHeal(BotBody, spellTarget))
            {
                GameLiving other = EpicEncounterTactics.GreenKnightOtherPatient(BotBody, spellTarget, InSupportReach);
                if (other != null)
                {
                    spellTarget = other;
                    amountToHeal = Math.Max(amountToHeal, other.MaxHealth - other.Health);
                    numNeedHealing = Math.Max(1, numNeedHealing);
                    if (other.HealthPercent < 40) numEmergency = Math.Max(1, numEmergency);
                }
                else
                {
                    spellTarget = null;
                    numNeedHealing = 0;
                    numEmergency = 0;
                }
            }

            // #860 item 6: a healer in power triage heals only a raider under 50%: the turn's pick if it is one, else the most hurt
            // patient in reach if that is one and the Green Knight's hold (#412) does not leave it be, else none. Cures and
            // resurrection are not heals and are unchanged.
            RaidHealerPower.TriageChoice triageChoice = !powerTriage || spellTarget == null ? RaidHealerPower.TriageChoice.Pick :
                RaidHealerPower.TriagePatient(spellTarget.HealthPercent, mostHurt?.IsAlive == true ? (int?)mostHurt.HealthPercent : null,
                    mostHurt != null && EpicEncounterTactics.GreenKnightHoldsHeal(BotBody, mostHurt));
            if (triageChoice != RaidHealerPower.TriageChoice.Pick)
            {
                RaidHealerPowerLog.Held(Body, GameLoop.GameLoopTime);
                if (triageChoice == RaidHealerPower.TriageChoice.MostHurt)
                {
                    spellTarget = mostHurt;
                    numNeedHealing = Math.Max(1, numNeedHealing);
                }
                else
                {
                    spellTarget = null;
                    numNeedHealing = 0;
                    numEmergency = 0;
                }
            }

            // 1.2 (sweep 7b): inside a raid's fight a damage over time on several raiders (Summoner Pain) is cured before the
            // turn's heal, unless a member of this bot's own party is in danger or a boss mechanic marks a patient (RaidCurePoison).
            bool raidCureFirst = TryRaidCurePoison(partyInDanger, displacedPatient != null || markedPatient != null, painRules,
                out Spell raidCure, out GameLiving raidCureTarget);
            if (raidCureFirst)
            {
                spellToCast = raidCure;
                spellTarget = raidCureTarget;
            }

            // Emergency heal
            // B5: a group heal only with three or more hurt, and not in a fight's first four seconds (the pull).
            long healNow = GameLoop.GameLoopTime;
            if (!partyInFight)
                _healFightStart = 0;
            else if (_healFightStart == 0)
                _healFightStart = healNow;
            // A patient a boss mechanic chose (displaced or marked) is healed by the rules before B3-B5.
            bool periodPicks = BotHealTriage165.PicksApply(periodRules, displacedPatient != null || markedPatient != null);
            bool groupHealOk = !periodPicks ||
                BotHealTriage165.GroupHealWorthwhile(numNeedHealing, partyInFight, partyInFight ? healNow - _healFightStart : 0);

            if (spellToCast == null && numEmergency > 0)
            {
                bool castReady = !canCastInstantHeal && !isCastingHeal;
                spellToCast = HealSpellFor(BotHealTriage165.EmergencyPick(canCastInstantHeal, canCastInstantGroupHeal, isCastingHeal,
                    castReady && CheckHealSpell(BotBody.HealBig), castReady && CheckHealSpell(BotBody.HealEfficient),
                    castReady && CheckHealSpell(BotBody.HealGroup), groupHealOk));
            }

            // Cure Mezz/Disease/Poison
            if (spellToCast == null)
            {
                // Read the group once: another worker can disband it mid-check (overnight run 2026-10-20, CheckHeals NRE).
                Group cureGroup = Body.Group;
                if (cureGroup != null)
                {
                    foreach (GameLiving member in cureGroup.GetMembersInTheGroup().OrderBy(member => member == AssistedPlayer ? 0 : 1))
                    {
                        if (member.IsMezzed && member != Body && InSupportReach(member) && CheckHealSpell(BotBody.CureMezz))
                        {
                            spellToCast = BotBody.CureMezz;
                            spellTarget = member;
                            break;
                        }
                    }

                    // A dotted group is answered with the group cure, not one cure per member (BotIncomingFireReaction).
                    if (spellToCast == null && nextCureTime < GameLoop.GameLoopTime && BotIncomingFireReaction.Applies(BotBody) &&
                        CheckHealSpell(BotBody.CurePoisonGroup))
                    {
                        GameLiving[] dotted = cureGroup.GetMembersInTheGroup()
                            .Where(member => member != null && member.IsAlive && member.IsPoisoned && InSupportReach(member)).ToArray();
                        if (BotIncomingFireReaction.PrefersGroupCure(dotted.Length))
                        {
                            spellToCast = BotBody.CurePoisonGroup;
                            spellTarget = dotted[0];
                        }
                    }

                    if (spellToCast == null && nextCureTime < GameLoop.GameLoopTime)
                    {
                        foreach (GameLiving member in cureGroup.GetMembersInTheGroup().OrderBy(member => member == AssistedPlayer ? 0 : 1))
                        {
                            if (!InSupportReach(member))
                                continue;
                            if (member.IsDiseased)
                            {
                                if (CheckHealSpell(BotBody.CureDisease))
                                {
                                    spellToCast = BotBody.CureDisease;
                                    spellTarget = member;
                                    break;
                                }
                                else if (CheckHealSpell(BotBody.CureDiseaseGroup))
                                {
                                    spellToCast = BotBody.CureDiseaseGroup;
                                    spellTarget = member;
                                    break;
                                }
                            }

                            if (member.IsPoisoned)
                            {
                                if (CheckHealSpell(BotBody.CurePoison))
                                {
                                    spellToCast = BotBody.CurePoison;
                                    spellTarget = member;
                                    break;
                                }
                                else if (CheckHealSpell(BotBody.CurePoisonGroup))
                                {
                                    spellToCast = BotBody.CurePoisonGroup;
                                    spellTarget = member;
                                    break;
                                }
                            }
                        }
                    }
                }
                else
                {
                    if (BotBody.IsDiseased && nextCureTime < GameLoop.GameLoopTime && CheckHealSpell(BotBody.CureDisease))
                    {
                        spellToCast = BotBody.CureDisease;
                        spellTarget = BotBody;
                    }
                    else if (BotBody.IsPoisoned && nextCureTime < GameLoop.GameLoopTime && CheckHealSpell(BotBody.CurePoison))
                    {
                        spellToCast = BotBody.CurePoison;
                        spellTarget = BotBody;
                    }
                }
            }

            // Non-emergency heal
            if (spellToCast == null && numNeedHealing > 0)
            {
                if (!BotBody.IsCasting || (numEmergency > 0 && !isCastingHeal))
                {
                    // #661: no heal over time on a player who refused it (/buff refuse hot): another heal instead.
                    bool hotReady = CheckHealSpell(BotBody.HealOverTime) && !LivingHasEffect(spellTarget, BotBody.HealOverTime) &&
                        !GroupmateCastsHotAt(spellTarget, BotBody.HealOverTime) &&
                        !PlayerBuffRefusals.Refuses(spellTarget, BotBody.HealOverTime.SpellType);
                    bool efficientReady = !hotReady && CheckHealSpell(BotBody.HealEfficient);
                    bool bigReady = !hotReady && BotBody.ManaPercent >= ManaThreshold && CheckHealSpell(BotBody.HealBig);
                    bool bigWorthIt = bigReady && spellTarget != null &&
                        (spellTarget.MaxHealth - spellTarget.Health) >= GameBot.HealAmount(BotBody.HealBig, spellTarget);
                    // B3: outside an emergency the small (efficient) heal before the big one (BotHealTriage165.NonEmergencyPick).
                    spellToCast = HealSpellFor(BotHealTriage165.NonEmergencyPick(periodPicks, numEmergency, hotReady, efficientReady,
                        bigWorthIt, !hotReady && !efficientReady && !bigWorthIt && CheckHealSpell(BotBody.HealGroup), groupHealOk));
                }
            }

            // B4: a heal over time on the tank as a fight wears it down (below 90%, before it needs a heal), never moving
            // or stopping the healer: the tank already in range, a cast-time one only on a healer standing free.
            if (spellToCast == null && periodPicks && numEmergency == 0 && !powerTriage && partyInFight && !BotBody.IsCasting &&
                BotBody.HealOverTime is Spell preHot && CheckHealSpell(preHot) &&
                BotHealTriage165.PreHotHealerFree(preHot.IsInstantCast, Body.IsAttacking, Body.IsMoving))
            {
                GameLiving tank = preHotTank != null &&
                    Body.IsWithinRadius(preHotTank, BotBody.castingComponent.CalculateSpellRange(preHot)) ? preHotTank : null;
                // The Green Knight's hold (#412) comes first: no heal over time on a tank one of his trees is hitting.
                if (tank != null && !EpicEncounterTactics.GreenKnightHoldsHeal(BotBody, tank) &&
                    BotHealTriage165.PreHotTank(true, tank.InCombat || tank.IsAttacking, tank.HealthPercent,
                        LivingHasEffect(tank, preHot) || GroupmateCastsHotAt(tank, preHot) ||
                        PlayerBuffRefusals.Refuses(tank, preHot.SpellType), BotBody.ManaPercent))
                {
                    spellToCast = preHot;
                    spellTarget = tank;
                }
            }

            // The raid's mesmerized, across its parties, before ordinary healing (RaidCureMezz).
            if (RaidCureMezz.ComesBeforeHealing(numEmergency) && RaidMezzedToCure() is GameLiving raidMezzed)
            {
                if (raidCureFirst && raidCure == BotBody.CurePoison && raidCureTarget != null)
                    RaidCureClaims.Release(RaidCureClaims.Kind.Poison, raidCureTarget.ObjectID, Body.ObjectID);
                spellToCast = BotBody.CureMezz;
                spellTarget = raidMezzed;
            }

            // Cast the selected spell
            if (BotBody.IsAutonomousWorldBot && (AutonomousObjectiveAssignments.Is(BotBody, eAutonomousObjectiveKind.RvR) || AutonomousRealmRaid.GetView(BotBody.Group) != null) &&
                spellTarget != null && spellTarget != Body && Body.Group?.IsInTheGroup(spellTarget) != true &&
                (spellToCast == BotBody.HealGroup || spellToCast == BotBody.HealInstantGroup))
                spellToCast = CheckHealSpell(BotBody.HealBig) ? BotBody.HealBig :
                    CheckHealSpell(BotBody.HealEfficient) ? BotBody.HealEfficient :
                    CheckHealSpell(BotBody.HealInstant) ? BotBody.HealInstant : null;
            // #828 step 4: an autonomous raid healer holds a cast-time single heal (the big or the efficient one, a group heal
            // turned into one above included) on a tank at 50% or more whom another healer's heal already landing brings to 80%,
            // and heals the most hurt other patient under 80% instead, else nothing this turn (RaidHealHold). A patient a boss
            // mechanic chose (displaced or marked) keeps its heal. The raid reservation skips a held tank on every turn.
            bool holdTankHeals = spellToCast != null && spellTarget != null && RaidHealHold.Applies(BotBody.IsAutonomousWorldBot,
                BotBody.IsPlayerLedGroup, IsHealer, InRaidPowerFight(raidSupport, bossFight));
            if (holdTankHeals && spellTarget != Body && !raidCureFirst && displacedPatient == null && markedPatient == null &&
                (spellToCast == BotBody.HealBig || spellToCast == BotBody.HealEfficient) && BotHealTriage165.IsTank(spellTarget) &&
                spellTarget.HealthPercent >= RaidHealHold.TankAtOrAbovePercent)
            {
                double incoming = BotGroupSupport.IncomingHealFromOthers(BotBody, spellTarget);
                if (RaidHealHold.Holds(true, true, spellTarget.HealthPercent, incoming,
                        BotGroupSupport.ProjectedHealthPercent(spellTarget.Health, spellTarget.MaxHealth, incoming)))
                {
                    RaidHealerPowerLog.TankHeld(Body, GameLoop.GameLoopTime);
                    GameLiving heldTank = spellTarget;
                    spellTarget = mostHurt != null && RaidHealHold.NextPatient(mostHurt.IsAlive, mostHurt == heldTank,
                        mostHurt.HealthPercent, EpicEncounterTactics.GreenKnightHoldsHeal(BotBody, mostHurt), powerTriage)
                        ? mostHurt : null;
                    if (spellTarget == null)
                        spellToCast = null;
                }
            }
            if (spellToCast != null && spellTarget != null)
            {
                // The same spell is already being cast (a cure mezz on a mate who is still mezzed is picked again on
                // every turn): let it finish. Stopping it below and starting over made the healer recast without end.
                if (IsAlreadyCastingSpell(BotBody.IsCasting, BotBody.castingComponent?.SpellHandler?.Spell?.ID, spellToCast.ID,
                        BotBody.castingComponent?.SpellHandler?.Target, spellTarget))
                    return true;
                spellTarget = BotGroupSupport.ReserveHeal(BotBody, spellToCast, spellTarget, holdTankHeals);
                if (spellTarget == null) return isCastingHeal;
                if (!BotBody.IsWithinRadius(spellTarget, BotBody.castingComponent.CalculateSpellRange(spellToCast)))
                {
                    // Walk into range; give up on a member it cannot get closer to.
                    return ApproachSupportTarget(spellTarget) || isCastingHeal;
                }
                _supportReach.Reached(spellTarget);

                if (!spellToCast.IsInstantCast)
                {
                    if (BotBody.IsCasting)
                        BotBody.StopCurrentSpellcast();
                    else if (BotBody.IsAttacking)
                        BotBody.StopAttack();
                }

                GameObject oldTarget = BotBody.TargetObject;
                BotBody.TargetObject = spellTarget;
                startedCasting = BotBody.CastSpell(spellToCast, m_mobSpellLine, false);

                if (!startedCasting)
                {
                    BotGroupSupport.CancelHeal(BotBody);
                    BotBody.TargetObject = oldTarget;
                    // A raid cure that did not start gives its raider back to the other curers (RaidCureClaims).
                    if (spellToCast == BotBody.CureMezz)
                        RaidCureClaims.Release(RaidCureClaims.Kind.Mezz, spellTarget.ObjectID, Body.ObjectID);
                    else if (spellToCast == BotBody.CurePoison)
                        RaidCureClaims.Release(RaidCureClaims.Kind.Poison, spellTarget.ObjectID, Body.ObjectID);
                }
                else
                {
                    // Sweep 6f: a raid's cure poison casts are summed in the log (RAID_CURE_POISON, logging only).
                    if (spellToCast.SpellType == eSpellType.CurePoison && spellTarget != null)
                        RaidCureLog.Record(BotBody, spellTarget, GameLoop.GameLoopTime, spellToCast == BotBody.CurePoisonGroup,
                            raidCureFirst && spellToCast == raidCure && _raidCurePastDanger);
                    // The raid cure waits its delay whether the cure is instant or not: the next turns heal (sweep 7b).
                    if (raidCureFirst && spellToCast == raidCure)
                        nextCureTime = GameLoop.GameLoopTime + RaidCurePoison.CureDelayFor(painRules);
                    if (spellToCast.IsInstantCast)
                    {
                        BotBody.TargetObject = oldTarget;
                        startedCasting = false;
                    }
                    else if (!(raidCureFirst && spellToCast == raidCure) &&
                             (spellToCast.SpellType == eSpellType.CureDisease || spellToCast.SpellType == eSpellType.CurePoison))
                        nextCureTime = GameLoop.GameLoopTime + CureDelay;
                }
            }

            return startedCasting || isCastingHeal;
        }

        private long _nextRaidPoisonScan;
        /// <summary>This turn's raid cure was cast while a member of the curer's party was in danger (a fresh one, 1.2.1 #410).</summary>
        private bool _raidCurePastDanger;

        /// <summary>
        /// This turn's raid cure (RaidCurePoison, sweep 7b): an autonomous raider of a realm raid with its class's cure poison
        /// (CurePoison or CurePoisonGroup) cures a damage over time that several raiders in its reach carry before it heals.
        /// </summary>
        private bool TryRaidCurePoison(int partyInDanger, bool markedPatient, bool painRules, out Spell cure, out GameLiving target)
        {
            cure = null;
            target = null;
            _raidCurePastDanger = false;
            Group group = Body.Group;
            if (!BotBody.IsAutonomousWorldBot || group == null || BotBody.CurePoison == null && BotBody.CurePoisonGroup == null)
                return false;
            long now = GameLoop.GameLoopTime;
            // 1.2.1 (#410 round 2): a party member in danger no longer stops the scan; RaidCurePoison.Decide still cures only
            // the fresh ones then (two or more), and heals first otherwise.
            if (nextCureTime >= now || now < _nextRaidPoisonScan || markedPatient) return false;
            // v1.2 outside Summoner's Hall: a party member in danger stops the raid cure (regression audit, item 2).
            if (!painRules && partyInDanger > 0) return false;
            _nextRaidPoisonScan = now + RaidCurePoison.ScanMilliseconds;
            if (AutonomousRealmRaid.GetView(group) == null) return false;
            bool canSingle = CheckHealSpell(BotBody.CurePoison), canGroup = CheckHealSpell(BotBody.CurePoisonGroup);
            if (!canSingle && !canGroup) return false;
            int singleRange = canSingle ? BotBody.castingComponent.CalculateSpellRange(BotBody.CurePoison) : 0;
            int groupRange = !canGroup ? 0 : BotBody.CurePoisonGroup.Range > 0
                ? BotBody.castingComponent.CalculateSpellRange(BotBody.CurePoisonGroup) : (int)BotBody.CurePoisonGroup.Radius;
            var living = new List<GameLiving>();
            var dotted = new List<RaidCurePoison.Dotted>();
            IEnumerable<GameLiving> members = canSingle ? AutonomousRealmRaid.SupportMembers(BotBody) : group.GetMembersInTheGroup();
            foreach (GameLiving member in members)
            {
                if (member == null || !member.IsAlive || member.CurrentRegion != Body.CurrentRegion || !member.IsPoisoned) continue;
                bool own = group.IsInTheGroup(member);
                bool groupReach = own && canGroup && Body.IsWithinRadius(member, groupRange);
                if (!groupReach && !(canSingle && Body.IsWithinRadius(member, singleRange))) continue;
                living.Add(member);
                // Own party: within the group cure's reach when the class has one (it cures only those), else any.
                var (left, length) = RaidCurePoison.DotTime(member);
                dotted.Add(new(member.ObjectID, canGroup ? groupReach : own, member.HealthPercent, member.Health,
                    RaidCurePoison.IsFresh(left, length)));
            }
            long curer = Body.ObjectID;
            var (which, pick) = RaidCurePoison.Decide(true, true, canGroup, canSingle, dotted, partyInDanger, false, curer,
                id => RaidCureClaims.IsClaimed(RaidCureClaims.Kind.Poison, id, curer, now), painRules: painRules);
            if (which == RaidCurePoison.Cure.None || pick < 0) return false;
            // Sweep 7c (H-1): a single cure claims its raider for the cast, so the raid's other curers take someone else.
            if (which == RaidCurePoison.Cure.Single &&
                !RaidCureClaims.TryClaim(RaidCureClaims.Kind.Poison, dotted[pick].Id, curer, now, BotBody.CurePoison.CastTime))
                return false;
            cure = which == RaidCurePoison.Cure.Group ? BotBody.CurePoisonGroup : BotBody.CurePoison;
            _raidCurePastDanger = partyInDanger > 0;
            // The group cure takes the caster's party around it; aimed at itself it needs no walk.
            target = which == RaidCurePoison.Cure.Group ? Body : living[pick];
            return true;
        }

        private bool CanHealRelicCarrier(GameLiving carrier)
        {
            Spell[] heals = [BotBody.HealInstant, BotBody.HealBig, BotBody.HealEfficient, BotBody.HealOverTime];
            return heals.Any(spell => spell != null && BotBody.IsWithinRadius(carrier, BotBody.castingComponent.CalculateSpellRange(spell)));
        }

        private long _nextCompanionResurrectionTick;

        private bool TryResurrectCompanionOwner()
        {
            GameBot bot = BotBody;
            if (bot?.IsTemporaryGroupHelper != true && bot?.IsHiredCompanion != true) return false;
            GamePlayer owner = bot.CompanionPlayer;
            Spell resurrection = bot.ResurrectionSpell;
            if (owner == null || owner.IsAlive || resurrection == null || owner.ObjectState != GameObject.eObjectState.Active ||
                owner.CurrentRegionID != bot.CurrentRegionID ||
                !TemporaryCompanionRecovery.CanPrioritizeOwnerResurrection(true, bot.IsAlive, owner.IsAlive,
                    bot.Group != null && bot.Group == owner.Group && bot.Group.IsInTheGroup(bot) && bot.Group.IsInTheGroup(owner),
                    bot.PlayerGroupLeader == owner, resurrection != null && resurrection.Level <= bot.Level,
                    TemporaryCompanionRecovery.HasPartyCombat(bot)))
                return false;

            if (bot.IsCasting) return true;
            if (bot.IsCrowdControlled || bot.IsSilenced) return false;
            if (GameLoop.GameLoopTime < _nextCompanionResurrectionTick) return true;
            _nextCompanionResurrectionTick = GameLoop.GameLoopTime + 2000;
            // Use the native resurrection cost for this corpse, not the generic
            // spell.Power field (resurrection overrides its power calculation).
            var handler = ScriptMgr.CreateSpellHandler(bot, resurrection, m_mobSpellLine);
            if (handler == null) return false;
            int requiredPower = Math.Max(bot.PowerCost(resurrection), handler.PowerCost(owner));
            if (bot.Mana < requiredPower)
            {
                bot.BeginTemporaryCompanionRest();
                return true;
            }
            if (owner.TempProperties.GetProperty<GameLiving>("RESURRECT_CASTER") != null)
                return true; // The normal accept/decline prompt is already open.
            bot.WakeRecoveryRest();
            if (!CheckHealSpell(resurrection)) return true;
            return TryResurrectGroupMember();
        }

        private long _nextResurrectionBlockReportTick;

        // Resurrection outranks chant and song upkeep. A Paladin's chant (or a
        // bard's song) was queued early in the think; the resurrection later in
        // the same think was then refused because a cast was already pending
        // (31 Paladin "cast refused" reports in one evening run, Albion holding
        // 570 of 950 resurrection timeouts). Upkeep resumes once nobody waits.
        private bool HasResurrectionDuty()
        {
            GameBot bot = BotBody;
            Spell resurrection = bot?.ResurrectionSpell;
            if (resurrection == null || bot.Group == null || !bot.IsAlive)
                return false;
            int range = bot.castingComponent.CalculateSpellRange(resurrection);
            // #1139: the group can be disbanded (Group becomes null) by another service between the check above and
            // here; the corpse scan reads the group once and treats a vanished group as nobody waiting.
            bool corpseWaiting = BotGroupSupport.CorpseWaitingInGroup(bot, () => bot.Group, range);
            return BotGroupSupport.ResurrectionOutranksUpkeep(true, true, bot.Mana >= bot.PowerCost(resurrection), corpseWaiting);
        }

        // Diagnostic for failed group resurrections (an in-range resurrector stood idle
        // for the whole corpse wait in hundreds of cases). At most one line per bot per
        // minute, and only while a dead group member is actually within spell range.
        private void ReportResurrectionBlock(Spell resurrection, string reason, GameLiving corpse = null)
        {
            Group group = Body.Group; // read once (#1139): a disband on another service nulls it
            if (group == null || !BotBody.IsAutonomousWorldBot || GameLoop.GameLoopTime < _nextResurrectionBlockReportTick)
                return;
            int range = BotBody.castingComponent.CalculateSpellRange(resurrection);
            corpse ??= group.GetMembersInTheGroup().FirstOrDefault(member => member != Body && !member.IsAlive &&
                member.ObjectState == GameObject.eObjectState.Active && member.CurrentRegionID == Body.CurrentRegionID &&
                Body.IsWithinRadius(member, range));
            if (corpse == null)
                return;
            _nextResurrectionBlockReportTick = GameLoop.GameLoopTime + 60_000;
            reason ??= BotGroupSupport.DescribeResurrectionBlock(BotBody, resurrection, corpse);
            log.Info($"AUTONOMOUS_RESURRECTION_BLOCKED bot=\"{BotBody.Name}\" class=\"{BotBody.ClassName}\" corpse=\"{corpse.Name}\" " +
                     $"distance={Body.GetDistanceTo(corpse)} spell=\"{resurrection.Name}\" mana={BotBody.Mana}/{BotBody.MaxMana} " +
                     $"inCombat={Body.InCombat} reason=\"{reason}\"");
        }

        private long _nextSiegeRaiseScanTick;
        // #854: the last siege raise, so a raise that did not land backs this healer off that corpse.
        private readonly AutonomousSiegeResurrection.RaiseMemory<GameBot> _siegeRaises = new();

        /// <summary>
        /// A siege attacker's healer raises fallen realm-mates near it, not only its own party (AutonomousSiegeResurrection).
        /// Out of combat only, as players raised between waves; one corpse per healer at a time.
        /// </summary>
        private bool TryResurrectSiegeComrade()
        {
            Spell resurrection = BotBody.ResurrectionSpell;
            long now = GameLoop.GameLoopTime;
            // In the battle too, as players raised from the back line: only while nothing has hit the healer for a few
            // seconds and no enemy stands by the corpse. Out of combat only, no siege corpse was ever raised (run 22: 48
            // Midgard dead at Dun Dagda, none raised, each waiting for a raise before walking back from its muster).
            bool fighting = Body.InCombat;
            if (resurrection == null || now < _nextSiegeRaiseScanTick || Body.IsCasting)
                return false;
            _nextSiegeRaiseScanTick = now + 3_000;
            // #854: a raise that did not land (cancelled under fire, or the cast refused) frees its corpse for another healer.
            if (_siegeRaises.Settle(Body.IsCasting, dead => !dead.IsAlive && dead.ObjectState == GameObject.eObjectState.Active, now) is { } missed)
                AutonomousSiegeResurrection.Release(missed, BotBody);
            // An RvR healer of the realm that is not in the siege army itself (a roaming group at the battle) raises the
            // army's dead too, as any realm-mate would (run 27: 20-100 such checks per 5 minutes with dead beside them).
            if (!AutonomousSiegeResurrection.IsSiegeAttacker(BotBody) &&
                !(AutonomousObjectiveAssignments.Is(BotBody, eAutonomousObjectiveKind.RvR) && AutonomousSiegeResurrection.HasFallenComradeNear(BotBody)))
            {
                _nextSiegeRaiseScanTick = now + 15_000;
                return false;
            }
            // #854: never start a raise that the Resurrect cast's own continue rule (BotGroupSupport.ContinueResurrection, which
            // runs for a healer in a group) would cancel on the next think.
            if (!AutonomousSiegeResurrection.MayStartRaise(fighting, Body.Group != null, Body.IsBeingInterruptedByOther, now - Body.LastAttackedByEnemyTick,
                    Body.attackComponent.AttackerTracker.Attackers.Any(a => a.IsAlive && a.TargetObject == Body)))
            {
                AutonomousSiegeResurrection.Note(AutonomousSiegeResurrection.Check.UnderAttack);
                return false;
            }
            if (!AutonomousSiegeResurrection.CanRaise(BotBody) || !CheckHealSpell(resurrection))
            {
                AutonomousSiegeResurrection.Note(AutonomousSiegeResurrection.Check.CannotCast);
                return false;
            }
            GameBot corpse = AutonomousSiegeResurrection.ClaimCorpse(BotBody, fighting, dead => _siegeRaises.Skips(dead, now), out bool enemyBlocked);
            AutonomousSiegeResurrection.Note(corpse != null ? AutonomousSiegeResurrection.Check.Corpse :
                enemyBlocked ? AutonomousSiegeResurrection.Check.EnemyByCorpse : AutonomousSiegeResurrection.Check.NoCorpse);
            if (corpse == null)
                return false;
            int range = BotBody.castingComponent.CalculateSpellRange(resurrection);
            if (!BotBody.IsWithinRadius(corpse, range) || !BotGroupSupport.HasCorpseLineOfSight(BotBody, corpse))
            {
                Vector3 current = new(BotBody.X, BotBody.Y, BotBody.Z);
                Vector3 desired = new(corpse.X, corpse.Y, corpse.Z);
                AutonomousThreatAwarePathing.SafeStep step = AutonomousThreatAwarePathing.ChooseStep(BotBody, current, desired, 900);
                BotBody.PathTo(step.Position, BotBody.MaxSpeed);
                return true;
            }
            GameObject previous = BotBody.TargetObject;
            BotBody.attackComponent.StopAttack();
            BotBody.StopFollowing();
            BotBody.StopMoving();
            BotBody.TargetObject = corpse;
            if (BotBody.CastSpell(resurrection, m_mobSpellLine, false))
            {
                _siegeRaises.Cast(corpse, now);
                log.Info($"AUTONOMOUS_SIEGE_RESURRECTION healer=\"{BotBody.Name}\" corpse=\"{corpse.Name}\" realm={GlobalConstants.RealmToName(BotBody.Realm)} " +
                         $"region={BotBody.CurrentRegionID} at={BotBody.X},{BotBody.Y},{BotBody.Z}");
                return true;
            }
            BotBody.TargetObject = previous;
            AutonomousSiegeResurrection.Release(corpse, BotBody);
            return false;
        }

        private bool TryResurrectGroupMember()
        {
            Spell resurrection = BotBody.ResurrectionSpell;
            // Read once: the group can be disbanded between two reads (owner's PC, build b1b6846, 2026-11-18: two
            // NullReferenceExceptions at 07:08:17 here, for Thanturbuffs and Grimizrad).
            Group group = Body.Group;
            if (group != null)
            {
                if (Body.IsCasting && Body.castingComponent.SpellHandler?.Spell?.SpellType == eSpellType.Resurrect)
                    return BotGroupSupport.ContinueResurrection(BotBody);
                if (resurrection == null) return false;
                // A queued resurrection that hasn't started yet is not a reason to queue a second (play test 2026-10-27: two
                // casts reached the player back to back, and the second dialog's arrival declined the first).
                if (Body.castingComponent.HasPendingSkillRequests &&
                    group.GetMembersInTheGroup().Any(member => member != Body && !member.IsAlive))
                    return true;
                if (Body.IsCasting || !CheckHealSpell(resurrection))
                {
                    ReportResurrectionBlock(resurrection, Body.IsCasting ? "casting another spell" :
                        BotBody.Mana < BotBody.PowerCost(resurrection) ? $"not enough power to cast ({BotBody.Mana}/{BotBody.PowerCost(resurrection)})" :
                        BotBody.IsBeingInterruptedByOther ? "being interrupted" : "resurrection on recast");
                    return false;
                }
                // A real player is raised where the caster stands: clear what would hit them first (play test 2026-10-28).
                int raiseRange = BotBody.castingComponent.CalculateSpellRange(resurrection);
                GameLiving playerCorpse = group.GetMembersInTheGroup().FirstOrDefault(member => member is GamePlayer && !member.IsAlive &&
                    member.ObjectState == GameObject.eObjectState.Active && member.CurrentRegionID == Body.CurrentRegionID &&
                    Body.IsWithinRadius(member, raiseRange));
                if (playerCorpse != null && BotGroupSupport.ThreatToRaisedPlayer(BotBody) is GameNPC threat)
                {
                    // Back off to a clear spot within rez range, as players rez from the edge of a camp. In a camp that
                    // respawns (in-game check 2026-10-28) clearing alone never ended. Nothing may be hitting the caster now
                    // (InCombat lingers after each kill, so it never ended there either); at the spot, fight what is left.
                    if (Body.attackComponent.AttackerTracker.Count == 0 &&
                        BotGroupSupport.SafeRaiseSpot(BotBody, playerCorpse, raiseRange) is Vector3 spot &&
                        Vector2.Distance(new(Body.X, Body.Y), new(spot.X, spot.Y)) > 80)
                    {
                        BotBody.attackComponent.StopAttack();
                        BotBody.StopFollowing();
                        BotBody.PathTo(spot, BotBody.MaxSpeed);
                        ReportResurrectionBlock(resurrection, $"moving clear of {threat.Name} before raising a player");
                        return true;
                    }
                    if (!Body.InCombat && CanAggroTarget(threat))
                    {
                        AddToAggroList(threat, Math.Max(100, threat.EffectiveLevel * 10));
                        FSM.SetCurrentState(eFSMStateType.AGGRO);
                        AttackMostWanted();
                    }
                    ReportResurrectionBlock(resurrection, $"clearing {threat.Name} before raising a player");
                    return false;
                }
                GameLiving corpse = BotGroupSupport.ReserveResurrection(BotBody, resurrection);
                if (corpse != null)
                {
                    GameObject previous = BotBody.TargetObject;
                    BotBody.attackComponent.StopAttack();
                    BotBody.StopFollowing();
                    BotBody.StopMoving();
                    BotBody.TargetObject = corpse;
                    if (BotBody.CastSpell(resurrection, m_mobSpellLine, false)) return true;
                    BotBody.TargetObject = previous;
                    BotGroupSupport.CancelResurrection(BotBody);
                    ReportResurrectionBlock(resurrection, BotBody.castingComponent.HasPendingSkillRequests
                        ? "another cast was already queued" : "the resurrection cast was refused", corpse);
                    return false;
                }
                ReportResurrectionBlock(resurrection, null);
            }
            if (resurrection == null || group == null || Body.InCombat || group.GetMembersInTheGroup().Any(m => m.IsAlive && m.InCombat) || Body.IsCasting || !CheckHealSpell(resurrection))
                return false;

            int range = BotBody.castingComponent.CalculateSpellRange(resurrection);
            bool regrouping = AutonomousBotGroupCoordinator.IsRecovering(BotBody);
            GameLiving deadMember = group.GetMembersInTheGroup()
                .Where(member => member != Body && !member.IsAlive && member.ObjectState is GameObject.eObjectState.Active &&
                                 member.CurrentRegionID == Body.CurrentRegionID)
                // Raise nearby casualties. A distant corpse: an autonomous gamebot party grants one resurrector a walk to
                // it, regrouping or not, unless it lies by what killed it (#570 step 4); everyone else keeps the old rule
                // (never chase a distant corpse back into the failed pull while regrouping).
                .Where(member => BotBody.IsWithinRadius(member, range) ||
                                 AutonomousBotGroupCoordinator.MayWalkToCorpse(BotBody, member, regrouping))
                .OrderBy(member => member == AssistedPlayer ? 0 : 1)
                .ThenBy(Body.GetDistanceTo)
                .FirstOrDefault();
            if (deadMember == null)
                return false;

            if (!BotBody.IsWithinRadius(deadMember, range) || !BotGroupSupport.HasCorpseLineOfSight(BotBody, deadMember))
            {
                Vector3 current = new(BotBody.X, BotBody.Y, BotBody.Z);
                Vector3 desired = new(deadMember.X, deadMember.Y, deadMember.Z);
                AutonomousThreatAwarePathing.SafeStep step = AutonomousThreatAwarePathing.ChooseStep(BotBody, current, desired, 900);
                BotBody.PathTo(step.Position, BotBody.MaxSpeed);
                return true;
            }

            // In-range corpses must obtain the shared reservation above.
            return false;
        }

        #endregion
    }
}
