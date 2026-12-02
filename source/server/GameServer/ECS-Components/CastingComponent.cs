using System;
using System.Collections.Generic;
using System.Threading;
using DOL.AI.Brain;
using DOL.Events;
using DOL.GS.PacketHandler;
using DOL.GS.Spells;
using DOL.Language;
using DOL.Logging;
using static DOL.GS.GameObject;

namespace DOL.GS
{
    public class CastingComponent : IServiceObject
    {
        private static readonly Logger log = LoggerManager.Create(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private const string ALREADY_CASTING_MESSAGE = "You are already casting a spell!";
        private const int NO_QUEUE_INPUT_BUFFER = 250; // 250ms is roughly equivalent to the delay between inputs imposed by the client.

        private readonly Queue<StartSkillRequest> _startSkillRequests = new(); // This isn't the actual spell queue. Also contains abilities.
        private readonly Queue<CastSpellRequest> _castSpellRequestPool = new();
        private readonly Queue<UseAbilityRequest> _useAbilityRequestPool = new();
        private readonly Lock _startSkillRequestsLock = new();

        /// <summary>
        /// A monster's instant spell may not be asked for again on the same target within this time, nor queued twice, and a
        /// monster keeps at most <see cref="MaxNpcPendingRequests"/> requests. Live run of 2026-10-21: 69 scripted encounters cast
        /// from OnAttackEnemy, and a spell's hit on each target is reported as an attack too. Lydsyg (Iarnvidiur's Lair) recast his
        /// area disease on every one of 150 raiders it landed on (45% each): the queue grew without end, the server took 35 GB in
        /// ten minutes and stopped. With one player and a few targets the chain died out by itself.
        /// </summary>
        public const int NpcInstantRecastGapMs = 1_000;
        public const int MaxNpcPendingRequests = 16;
        private int _lastNpcSpellId = -1;
        private int _lastNpcSpellTarget; // the target's ObjectID: no reference is kept
        private long _lastNpcSpellTime;

        /// <summary>True when a monster's request repeats the instant spell it just cast, or one already waiting (see the fields above).</summary>
        public static bool NpcRecastBlocked(bool instant, int spellId, int target, int lastSpellId, int lastTarget, long lastTime,
            long now, int pending, bool duplicatePending) =>
            pending >= MaxNpcPendingRequests || duplicatePending ||
            instant && spellId == lastSpellId && target == lastTarget && now - lastTime < NpcInstantRecastGapMs;

        private bool IsGuardedNpc => Owner is GameNPC and not GameBot;
        private readonly DuringCastLosCheckListener _duringCastLosCheckListener;
        private readonly EndOfCastLosCheckListener _endOfCastLosCheckListener;

        public GameLiving Owner { get; }
        public SpellHandler SpellHandler { get; protected set; }
        public SpellHandler QueuedSpellHandler { get; private set; }
        public ServiceObjectId ServiceObjectId { get; } = new(ServiceObjectType.CastingComponent);
        public bool IsCasting => SpellHandler != null; // May not be actually casting yet.

        /// <summary>A focus spell's channel after its cast (the caster stands; its next spell ends the focus).</summary>
        public bool IsFocusChanneling => SpellHandler is { CastState: eCastState.Focusing } handler && handler.Spell?.IsFocus == true;

        // A requested cast is asynchronous: IsCasting alone does not cover the
        // interval before the casting service accepts it. Bots must not build a
        // burst of requests that all inspected the same pre-cast mana balance.
        public bool HasPendingSkillRequests
        {
            get { lock (_startSkillRequestsLock) return _startSkillRequests.Count != 0; }
        }

        // Read-only snapshot for bot movement decisions during the asynchronous
        // request -> handler hand-off. Never dequeue or start a skill here.
        internal bool TryPeekPendingSpell(out Spell spell)
        {
            lock (_startSkillRequestsLock)
            {
                bool pending = _startSkillRequests.TryPeek(out StartSkillRequest request);
                // An ability may be enqueued behind a song. Only a single
                // pending spell is safe to classify as a mobile song.
                spell = _startSkillRequests.Count == 1 ? (request as CastSpellRequest)?.Spell : null;
                return pending;
            }
        }

        protected CastingComponent(GameLiving owner)
        {
            Owner = owner;
            _duringCastLosCheckListener = new(this);
            _endOfCastLosCheckListener = new(this);
        }

        public static CastingComponent Create(GameLiving living)
        {
            if (living is GameNPC npc)
                return new NpcCastingComponent(npc);
            else if (living is GamePlayer player)
                return new PlayerCastingComponent(player);
            else
                return new CastingComponent(living);
        }

        public void Tick()
        {
            if (Owner.ObjectState is not eObjectState.Active)
            {
                ServiceObjectStore.Remove(this);
                return;
            }

            SpellHandler?.Tick();

            // Only process up to count per tick to avoid infinite loops caused by some scripted NPCs able to call CastSpell recursively.
            int count = _startSkillRequests.Count;

            // Requests are added from other threads (a scripted boss casting from OnAttackedByEnemy runs on the attack
            // threads): take each one under the lock, run it outside (StartSkill may queue another). Unlocked, the
            // queue was corrupted: Galladoria's Organic-Energy Mechanism threw in Queue.Grow on every hit (2026-10-17).
            while (count-- > 0)
            {
                StartSkillRequest startSkillRequest;
                lock (_startSkillRequestsLock)
                {
                    if (!_startSkillRequests.TryDequeue(out startSkillRequest))
                        break;
                    if (IsGuardedNpc && startSkillRequest is CastSpellRequest starting && starting.Spell != null)
                    {
                        _lastNpcSpellId = starting.Spell.ID;
                        _lastNpcSpellTarget = starting.Target?.ObjectID ?? 0;
                        _lastNpcSpellTime = GameLoop.GameLoopTime;
                    }
                }
                startSkillRequest.StartSkill();
                startSkillRequest.ResetAndReturn();
            }

            if (SpellHandler == null && QueuedSpellHandler == null && _startSkillRequests.Count == 0)
                ServiceObjectStore.Remove(this);
        }

        public bool RequestCastSpell(
            Spell spell,
            SpellLine spellLine,
            ISpellCastingAbilityHandler spellCastingAbilityHandler = null,
            GameLiving target = null, // Always null for players.
            bool checkLos = true)
        {
            bool wantsLos = checkLos && spell.RequiresLosCheck();
            GamePlayer losChecker = wantsLos ? GetLosChecker(target) : null;
            return RequestCastSpellInternal(spell, spellLine, spellCastingAbilityHandler, target, losChecker, wantsLos);
        }

        /// <param name="wantsLos">The caller asked for a line-of-sight check (NpcCastingComponent judges one on the navmesh
        /// when no client can be asked, 1.2.3).</param>
        protected virtual bool RequestCastSpellInternal(
            Spell spell,
            SpellLine spellLine,
            ISpellCastingAbilityHandler spellCastingAbilityHandler,
            GameLiving target,
            GamePlayer losChecker,
            bool wantsLos = false)
        {
            if (Owner.IsIncapacitated)
                Owner.Notify(GameLivingEvent.CastFailed, this, new CastFailedEventArgs(null, CastFailedEventArgs.Reasons.CrowdControlled));

            if (!CanCastSpell())
                return false;

            lock (_startSkillRequestsLock)
            {
                if (Owner is GameBot bot && (_startSkillRequests.Count != 0 ||
                    BotSpellPower.IsOffensiveCaster(bot) && IsCasting && !IsFocusChanneling))
                    return false;

                if (IsGuardedNpc && spell != null)
                {
                    bool duplicate = false;
                    foreach (StartSkillRequest pending in _startSkillRequests)
                    {
                        if (pending is CastSpellRequest queued && queued.Spell?.ID == spell.ID && queued.Target == target)
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (NpcRecastBlocked(spell.IsInstantCast, spell.ID, target?.ObjectID ?? 0, _lastNpcSpellId, _lastNpcSpellTarget, _lastNpcSpellTime,
                            GameLoop.GameLoopTime, _startSkillRequests.Count, duplicate))
                        return false;
                }

                if (!_castSpellRequestPool.TryDequeue(out CastSpellRequest request))
                    request = new();

                request.Init(this, spell, spellLine, spellCastingAbilityHandler, target, losChecker);
                _startSkillRequests.Enqueue(request);
            }

            ServiceObjectStore.Add(this);
            return true;
        }

        protected virtual GamePlayer GetLosChecker(GameLiving target)
        {
            return null;
        }

        /// <param name="spellHandler">The handler asking (SpellHandler.CheckDuringCast passes itself); null: the component's.
        /// Owner's PC, 2026-11-19 14:56:33 (build 1.2-43c43aa): the component's SpellHandler was cleared during the tick (an
        /// interrupt or the cast ending), this line threw a NullReferenceException in CastingService and the service removed
        /// the gamebot Carik from the world. The handler and its LoS checker are now read once; a missing one means no check.</param>
        /// <returns>False: no check, and the caller takes the target as in view (as with no checker). True: a client was
        /// asked, or an end of the check has left the world and the cast's view stays as it was.</returns>
        /// <remarks>1.2.1, the gap behind that crash: the checker is a real player's client, and it can't always be asked.
        /// It has no packet sender before its login completes, and it refuses the request while it is not in the playing
        /// state (zoning, logging out, link-dead) or when an end of the check has no object id. The refusal used to be
        /// dropped: an end-of-cast check then stayed pending for ever with its damage never dealt, and an NPC's spell
        /// (NpcCastingComponent) waited for ever while counting as "casting". Now a checker that can't be asked is the same
        /// as no checker (what NpcAttackAction does for melee), and a spell at something that left the world is not
        /// applied.</remarks>
        public bool StartDuringCastLosCheck(GameLiving target, SpellHandler spellHandler = null)
        {
            spellHandler ??= SpellHandler;
            // Target check may appear redundant since CastingComponent is supposed to set LosChecker to null when no LoS check is required.
            // But for player casted spells, the target is determined by SpellHandler.
            var packets = spellHandler?.LosChecker?.Out;
            if (packets == null || target == null || target == Owner)
                return false;

            // 1.2.1: the checker's client no longer has a dead bot whose fall it was shown (BotDeathAnimation): it can't
            // judge it, so no check (the cast goes on as with no checker; the range checks stay the server's).
            if (BotDeathAnimation.HidesFrom(target, spellHandler.LosChecker))
                return false;

            if (LeftTheWorld(Owner, target))
                return true;

            _duringCastLosCheckListener.SpellHandler = spellHandler;
            return packets.SendLosCheckRequest(Owner, target, _duringCastLosCheckListener);
        }

        /// <returns>False: no check, and the caller applies the spell now (as with no checker). True: the client's answer
        /// applies it, or an end of the check has left the world and nothing is applied.</returns>
        public bool StartEndOfCastLosCheck(GameLiving target, SpellHandler spellHandler)
        {
            // The asking handler's checker (it is the component's handler while its cast ends); read once, see above.
            var packets = (spellHandler ?? SpellHandler)?.LosChecker?.Out;
            if (packets == null || target == null || target == Owner)
                return false;

            if (BotDeathAnimation.HidesFrom(target, (spellHandler ?? SpellHandler)?.LosChecker))
                return false; // 1.2.1: as above

            if (LeftTheWorld(Owner, target))
                return true;

            // Registered before the request: a cached answer is delivered inside it.
            _endOfCastLosCheckListener.AddPendingLosCheck(target, spellHandler);

            if (packets.SendLosCheckRequest(Owner, target, _endOfCastLosCheckListener))
                return true;

            _endOfCastLosCheckListener.RemovePendingLosCheck(target, spellHandler);
            return false;
        }

        /// <summary>No client can check a pair with an end that has left the world (object id 0): it refuses the request.</summary>
        protected static bool LeftTheWorld(GameObject source, GameObject target)
        {
            return source == null || target == null || source.ObjectID == 0 || target.ObjectID == 0;
        }

        public void RequestUseAbility(Ability ability)
        {
            // Always allowed. The handler will check if the ability can be used or not.
            lock (_startSkillRequestsLock)
            {
                if (!_useAbilityRequestPool.TryDequeue(out UseAbilityRequest startUseAbilityRequest))
                    startUseAbilityRequest = new();

                startUseAbilityRequest.Init(this, ability);
                _startSkillRequests.Enqueue(startUseAbilityRequest);
            }

            ServiceObjectStore.Add(this);
        }

        public int CalculateSpellRange(Spell spell)
        {
            const int minRange = 32;
            return spell == null ? minRange : Math.Max(minRange, (int) (spell.Range * Owner.GetModified(eProperty.SpellRange) * 0.01));
        }

        public void InterruptCasting(bool moving)
        {
            // A race condition can happen here.
            SpellHandler spellHandler = SpellHandler;

            if (spellHandler != null)
            {
                if (spellHandler.IsInCastingPhase)
                {
                    foreach (GamePlayer player in Owner.GetPlayersInRadius(WorldMgr.VISIBILITY_DISTANCE))
                        player.Out.SendInterruptAnimation(Owner);
                }

                // Only send a spell cancel message if we're not cancelling a focus spell (already handled by `CancelFocusSpells`).
                if (!CancelFocusSpells(moving))
                    SendSpellCancelMessage(moving, false);
            }

            ClearSpellHandlers();
        }

        public bool CancelFocusSpells(bool moving)
        {
            SpellHandler spellHandler = SpellHandler;

            if (spellHandler == null || !spellHandler.Spell.IsFocus)
                return false;

            spellHandler.CancelFocusSpells();
            SendSpellCancelMessage(moving, true);
            return true;
        }

        protected virtual void SendSpellCancelMessage(bool moving, bool focusSpell) { }

        public virtual void ClearSpellHandlers()
        {
            QueuedSpellHandler = null;
            SpellHandler = null;
            // A bot's cast is queued before the casting service starts it.
            // Death/teleport/disengage must cancel these requests too, otherwise
            // a stale spell starts again AFTER StopCurrentSpellcast returned.
            // Keep ordinary player input/queue semantics unchanged.
            if (Owner is GameBot)
            {
                lock (_startSkillRequestsLock)
                {
                    while (_startSkillRequests.TryDequeue(out StartSkillRequest pending))
                        pending.ResetAndReturn();
                }
            }
        }

        public void ClearUpQueuedSpellHandler()
        {
            QueuedSpellHandler = null;
        }

        public virtual void OnSpellCast(Spell spell) { }

        public void PromoteQueuedSpellHandler()
        {
            if (Owner is NecromancerPet necroPet && necroPet.Brain is NecromancerPetBrain necroBrain)
                necroBrain.CheckAttackSpellQueue();

            if (QueuedSpellHandler != null)
            {
                SpellHandler = QueuedSpellHandler;
                QueuedSpellHandler = null;
            }
            else
                SpellHandler = null;
        }

        protected virtual bool CanCastSpell()
        {
            return !Owner.IsCrowdControlled && !Owner.IsSilenced;
        }

        public void ReturnToPool(CastSpellRequest request)
        {
            // The pools are taken from under _startSkillRequestsLock on other threads; return under it too.
            lock (_startSkillRequestsLock)
            {
                // A few classes can cast many instant spells simultaneously.
                if (_castSpellRequestPool.Count > 10)
                    return;

                _castSpellRequestPool.Enqueue(request);
            }
        }

        public void ReturnToPool(UseAbilityRequest request)
        {
            lock (_startSkillRequestsLock)
            {
                if (_useAbilityRequestPool.Count > 2)
                    return;

                _useAbilityRequestPool.Enqueue(request);
            }
        }

        public bool CheckCooldown(Spell spell)
        {
            return ProcessCooldown(Owner.GetSkillDisabledDuration(spell), "spell");
        }

        public bool CheckCooldown(Ability ability)
        {
            return ProcessCooldown(Owner.GetSkillDisabledDuration(ability), "ability");
        }

        private bool ProcessCooldown(int durationMs, string skillType)
        {
            if (durationMs <= 0)
                return true;

            int totalSeconds = durationMs / 1000 + 1;
            string timeMsg;

            if (totalSeconds >= 60)
            {
                int minutes = totalSeconds / 60;
                int seconds = totalSeconds % 60;
                timeMsg = $"{minutes} minutes {seconds} seconds";
            }
            else
                timeMsg = $"{totalSeconds} seconds";

            (Owner as GamePlayer)?.Out.SendMessage($"You must wait {timeMsg} to use this {skillType}!", eChatType.CT_System, eChatLoc.CL_SystemWindow);
            return false;
        }

        public class CastSpellRequest : StartSkillRequest
        {
            public Spell Spell { get; private set; }
            public SpellLine SpellLine { get; private set ; }
            public ISpellCastingAbilityHandler SpellCastingAbilityHandler { get; private set; }
            public GameLiving Target { get; private set; }
            public GamePlayer LosChecker { get; private set; } // Only used by NPCs.

            public void Init(CastingComponent castingComponent, Spell spell, SpellLine spellLine, ISpellCastingAbilityHandler spellCastingAbilityHandler, GameLiving target, GamePlayer losChecker)
            {
                Init(castingComponent);
                Spell = spell;
                SpellLine = spellLine;
                SpellCastingAbilityHandler = spellCastingAbilityHandler;
                Target = target;
                LosChecker = losChecker;
            }

            public override void ResetAndReturn()
            {
                Spell = null;
                SpellLine = null;
                SpellCastingAbilityHandler = null;
                Target = null;
                LosChecker = null;
                CastingComponent.ReturnToPool(this);
                base.ResetAndReturn();
            }

            public override void StartSkill()
            {
                // #667 step 2c: a planned bomb's armed lift is taken by this start, whatever happens to it below, so it can never
                // wait for a later cast (BotPvpCrowdControl.ArmBombLift).
                bool lifts = BotPvpCrowdControl.TakeBombLift(CastingComponent.Owner, Spell);
                // Cancel pulsing spell if already active.
                if (Spell.IsPulsing && CastingComponent.Owner.ActivePulseSpells.ContainsKey(Spell.SpellType))
                {
                    ECSPulseEffect effect = EffectListService.GetPulseEffectOnTarget(CastingComponent.Owner, Spell);

                    if (effect != null)
                    {
                        if (effect.End() && CastingComponent.Owner is GamePlayer player)
                        {
                            if (Spell.InstrumentRequirement == 0)
                                player.Out.SendMessage("You cancel your effect.", eChatType.CT_Spell, eChatLoc.CL_SystemWindow);
                            else
                                player.Out.SendMessage("You stop playing your song.", eChatType.CT_Spell, eChatLoc.CL_SystemWindow);
                        }

                        return;
                    }
                }

                SpellHandler newSpellHandler = ScriptMgr.CreateSpellHandler(CastingComponent.Owner, Spell, SpellLine) as SpellHandler;
                newSpellHandler.Target = Target;
                newSpellHandler.LosChecker = LosChecker;
                newSpellHandler.Ability = SpellCastingAbilityHandler;
                newSpellHandler.LiftsMezProtection = false;
                Spell newSpell = newSpellHandler.Spell;

                SpellHandler currentSpellHandler = CastingComponent.SpellHandler;
                Spell currentSpell = currentSpellHandler?.Spell;

                if (currentSpellHandler != null)
                {
                    if (newSpell.IsInstantCast)
                        newSpellHandler.Tick();
                    else if (currentSpell != null)
                    {
                        if (CastingComponent.Owner is not GamePlayer player)
                        {
                            // A bot's focus channel gives way to its next spell, as a player's does: the new spell's
                            // CheckBeginCast ends the focus. Queued behind the channel, every later spell waited for it
                            // to end and the bot stood in place (why bots' pet focus shields were disabled).
                            if (CastingComponent.Owner is GameBot && currentSpell.IsFocus &&
                                currentSpellHandler.CastState is eCastState.Focusing)
                            {
                                CastingComponent.SpellHandler = newSpellHandler;
                                return;
                            }
                            CastingComponent.QueuedSpellHandler = newSpellHandler;
                            return;
                        }

                        // Handle songs.
                        if (newSpell.CastTime > 0 && currentSpell.InstrumentRequirement != 0)
                        {
                            // Since flute mez is allowed to effectively stay in a casting state even after losing LoS for example, we allow the player to cast other songs here.
                            // Otherwise the only way to cancel an out of LoS / range flute mez is to swap weapons.
                            if (currentSpellHandler.CastState is eCastState.CastingRetry)
                            {
                                CastingComponent.InterruptCasting(false);

                                if (newSpell.SpellType is eSpellType.Mesmerize && newSpell.InstrumentRequirement != 0)
                                {
                                    currentSpellHandler.MessageToCaster("You stop playing your song.", eChatType.CT_Spell);
                                    return;
                                }

                                // Not very elegant, but we need to do something with our new spell now that we've cancelled the flute mez.
                                if (CastingComponent.SpellHandler == null)
                                    StartSkill();

                                return;
                            }

                            if (player != null)
                            {
                                if (newSpell.InstrumentRequirement != 0)
                                    player.Out.SendMessage(LanguageMgr.GetTranslation(player.Client.Account.Language, "GamePlayer.CastSpell.AlreadyPlaySong"), eChatType.CT_SpellResisted, eChatLoc.CL_SystemWindow);
                                else
                                    player.Out.SendMessage($"You must wait {(currentSpellHandler.CastStartTick + currentSpell.CastTime - GameLoop.GameLoopTime) / 1000 + 1} seconds to cast a spell!", eChatType.CT_SpellResisted, eChatLoc.CL_SystemWindow);
                            }

                            return;
                        }

                        // Focus spells aren't allowed to have any spell be queued after them.
                        if (currentSpell.IsFocus)
                        {
                            if (currentSpellHandler.CastState is eCastState.Focusing)
                                CastingComponent.SpellHandler = newSpellHandler;
                            else
                                player.Out.SendMessage(ALREADY_CASTING_MESSAGE, eChatType.CT_SpellResisted, eChatLoc.CL_SystemWindow);

                            return;
                        }

                        if (player.SpellQueue)
                        {
                            player.Out.SendMessage($"{ALREADY_CASTING_MESSAGE} You prepare this spell as a follow up!", eChatType.CT_SpellResisted, eChatLoc.CL_SystemWindow);
                            CastingComponent.QueuedSpellHandler = newSpellHandler;
                        }
                        else if (currentSpellHandler.IsInCastingPhase && currentSpellHandler.IsCastEndingSoon(NO_QUEUE_INPUT_BUFFER))
                            CastingComponent.QueuedSpellHandler = newSpellHandler; // Spell queue is disabled. Silently queue the spell.
                        else
                            player.Out.SendMessage(ALREADY_CASTING_MESSAGE, eChatType.CT_SpellResisted, eChatLoc.CL_SystemWindow);
                    }
                }
                else
                {
                    if (newSpell.IsInstantCast)
                        newSpellHandler.Tick();
                    else
                    {
                        CastingComponent.SpellHandler = newSpellHandler;
                        newSpellHandler.Tick();
                    }
                }
            }
        }

        public class UseAbilityRequest : StartSkillRequest
        {
            public Ability Ability { get; private set; }

            public void Init(CastingComponent castingComponent, Ability ability)
            {
                Init(castingComponent);
                Ability = ability;
            }

            public override void ResetAndReturn()
            {
                Ability = null;
                CastingComponent.ReturnToPool(this);
                base.ResetAndReturn();
            }

            public override void StartSkill()
            {
                // Only players are currently supported.
                if (CastingComponent.Owner is not GamePlayer player || !CastingComponent.CheckCooldown(Ability))
                    return;

                IAbilityActionHandler handler = SkillBase.GetAbilityActionHandler(Ability.KeyName);

                if (handler != null)
                    handler.Execute(Ability, player);
                else
                    Ability.Execute(player);
            }
        }

        public abstract class StartSkillRequest
        {
            protected CastingComponent CastingComponent { get; private set; }

            public void Init(CastingComponent castingComponent)
            {
                CastingComponent = castingComponent;
            }

            public virtual void ResetAndReturn()
            {
                CastingComponent = null;
            }

            public virtual void StartSkill() { }
        }

        private class DuringCastLosCheckListener : ILosCheckListener
        {
            private CastingComponent _castingComponent;

            public SpellHandler SpellHandler { get; set; }

            public DuringCastLosCheckListener(CastingComponent castingComponent)
            {
                _castingComponent = castingComponent;
            }

            public void HandleLosCheckResponse(GamePlayer player, LosCheckResponse response, ushort targetId)
            {
                // Ensure the spell handler is still relevant.
                if (SpellHandler == null || SpellHandler != _castingComponent.SpellHandler)
                    return;

                // Let the spell handler handle the response on its next tick.
                SpellHandler.HasLos = response is LosCheckResponse.True;
            }
        }

        private class EndOfCastLosCheckListener : ILosCheckListener
        {
            private CastingComponent _castingComponent;
            private Dictionary<ushort, List<SpellHandler>> _pendingLosChecks;

            public EndOfCastLosCheckListener(CastingComponent castingComponent)
            {
                _castingComponent = castingComponent;
            }

            public void AddPendingLosCheck(GameLiving target, SpellHandler spellHandler)
            {
                _pendingLosChecks ??= new();

                if (_pendingLosChecks.TryGetValue(target.ObjectID, out var list))
                    list.Add(spellHandler);
                else
                    _pendingLosChecks[target.ObjectID] = [spellHandler]; // Consider pooling if end of cast LoS checks become common.
            }

            /// <summary>Takes back a check whose request was refused: no answer will come for it.</summary>
            public void RemovePendingLosCheck(GameLiving target, SpellHandler spellHandler)
            {
                if (_pendingLosChecks == null || !_pendingLosChecks.TryGetValue(target.ObjectID, out var list))
                    return;

                list.Remove(spellHandler);

                if (list.Count == 0)
                    _pendingLosChecks.Remove(target.ObjectID);
            }

            public void HandleLosCheckResponse(GamePlayer player, LosCheckResponse response, ushort targetId)
            {
                if (_pendingLosChecks == null)
                {
                    if (log.IsErrorEnabled)
                        log.Error($"{nameof(EndOfCastLosCheckListener)} encountered null {nameof(_pendingLosChecks)}");

                    return;
                }

                if (!_pendingLosChecks.Remove(targetId, out var spellHandlers))
                    return;

                if (_castingComponent.Owner.CurrentRegion.GetObject(targetId) is not GameLiving target)
                    return;

                foreach (SpellHandler spellHandler in spellHandlers)
                {
                    if (spellHandler.CastState is not eCastState.Finished)
                    {
                        if (log.IsWarnEnabled)
                            log.Warn($"{nameof(EndOfCastLosCheckListener)} received LoS response for spell handler not in {nameof(eCastState.Finished)} state. (Spell handler: {spellHandler})");

                        continue;
                    }

                    spellHandler.OnEndOfCastLosCheck(target, response);
                }
            }
        }
    }
}
