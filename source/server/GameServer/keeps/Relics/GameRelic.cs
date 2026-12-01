using System;
using System.Collections;
using System.Linq;
using DOL.Database;
using DOL.Events;
using DOL.GS.PacketHandler;
using DOL.GS.ServerProperties;
using DOL.Logging;

namespace DOL.GS
{
    public enum eRelicType : int
    {
        Invalid = -1,
        Strength = 0,
        Magic = 1
    }

    public class GameRelic : GameStaticItem
    {
        private static readonly Logger log = LoggerManager.Create(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const string PLAYER_CARRY_RELIC_WEAK = "IAmCarryingARelic";
        private const int RELIC_EFFECT_INTERVAL = 4000;

        private GameInventoryItem _item;
        private ECSGameTimer _currentCarrierTimer;
        private DbRelic _dbRelic;
        private ECSGameTimer _returnRelicTimer;
        private long _timeRelicOnGround;
        private GameRelicPad _returnRelicPad;

        public DateTime LastCaptureDate { get; set; } = DateTime.Now;
        public eRelicType RelicType { get; private set; }
        public eRealm OriginalRealm { get; private set; }
        public eRealm LastRealm { get; private set; } = eRealm.None;
        public GameRelicPad CurrentRelicPad { get; private set; }
        public GameLiving CurrentCarrier { get; private set; }
        private readonly object _custodyLock = new();
        // #862: a GamePlayer is not an IGamePlayer (only GameBot implements it), so reading only IGamePlayer here refused
        // every real player's pickup as "not-a-player", silently, since 1.2: no player could ever lift a relic.
        private static bool CanCarry(GameLiving living) => living is GamePlayer or IGamePlayer;
        private static IGameInventory InventoryOf(GameLiving living) => living is GamePlayer player ? player.Inventory : (living as IGamePlayer)?.Inventory;
        private static IPacketLib OutputOf(GameLiving living) => living is GamePlayer player ? player.Out : (living as IGamePlayer)?.Out;
        public bool IsMounted => CurrentRelicPad != null;
        public static int ReturnRelicInterval => Properties.RELIC_RETURN_TIME * 1000;
        /// <summary>When the relic last fell to the ground (game loop time; 0 if it never has). #862 1A: bots yield it for 20 s.</summary>
        public long DroppedAtTick => _timeRelicOnGround;

        public GameRelic() : base()
        {
            m_saveInDB = true;
        }

        public GameRelic(DbRelic obj) : this()
        {
            LoadFromDatabase(obj);
        }

        public override bool Interact(GamePlayer player)
        {
            if (!base.Interact(player))
                return false;

            return TryPickup(player);
        }

        public bool TryPickup(GameLiving player) => TryPickup(player, out _);

        /// <summary>Picks the relic up, or says why not (the bot pickup log, relic audit 2026-10-31 L10).</summary>
        public bool TryPickup(GameLiving player, out string refusal)
        {
            bool picked;
            lock (_custodyLock)
                picked = PickupCore(player, out refusal);
            if (!picked)
                LogRefusal(player, refusal);
            return picked;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _refusalLogged = new();

        /// <summary>
        /// A refusal and its reason, one line per relic, carrier kind and reason per 30 s. A bot's reasons went to its dummy
        /// client only; #862 F4: a player's are logged too, so a report of "I can't pick it up" shows which rule said no.
        /// </summary>
        private void LogRefusal(GameLiving carrier, string refusal)
        {
            if (carrier == null || string.IsNullOrEmpty(refusal) || !log.IsInfoEnabled) return;
            bool isBot = carrier is GameBot;
            string key = $"{Name}|{(isBot ? "bot" : "player")}|{refusal}";
            long now = GameLoop.GameLoopTime;
            if (_refusalLogged.TryGetValue(key, out long last) && now - last < 30_000 && now >= last) return;
            _refusalLogged[key] = now;
            int onPad = CurrentRelicPad?.GetEnemiesOnPad() ?? 0;
            string where = $"reason={refusal} onPad={onPad}/{Properties.RELIC_PLAYERS_REQUIRED_ON_PAD} mounted={IsMounted} " +
                $"distance={(int)carrier.GetDistanceTo(this)} region={carrier.CurrentRegionID} x={carrier.X} y={carrier.Y} z={carrier.Z}";
            if (isBot)
                log.Info($"RELIC_PICKUP_REFUSED relic=\"{Name}\" bot={carrier.Name} realm={GlobalConstants.RealmToName(carrier.Realm)} carrierKind=bot {where}");
            else
                log.Info($"RELIC_PICKUP_REFUSED relic=\"{Name}\" player={carrier.Name} realm={GlobalConstants.RealmToName(carrier.Realm)} carrierKind=player {where}");
        }

        /// <param name="handover">#862 2A: the relic was just handed over by its carrier beside the player (RelicCourtesy), who
        /// stood within the handover reach of the carrier rather than the pickup reach of the relic.</param>
        private bool PickupCore(GameLiving player, out string refusal, bool handover = false)
        {
            refusal = "not-a-player";
            if (!CanCarry(player) || InventoryOf(player) == null)
                return false;

            // A carried relic is out of the world. One that is in the world with a carrier still recorded is a broken
            // hand-off (2026-10-30 livestream: a bot "dropped" it and nobody could pick it up again, with no message).
            if (CurrentCarrier != null && ObjectState == eObjectState.Active)
                ClearStaleCarrier();

            if (CurrentCarrier != null)
            {
                refusal = "already-carried";
                OutputOf(player)?.SendMessage($"{CurrentCarrier.Name} is already carrying {GetName(0, false)}.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
                return false;
            }

            refusal = "not-in-world";
            if (ObjectState != eObjectState.Active)
                return false;

            if (!handover && !player.IsWithinRadius(this, WorldMgr.INTERACT_DISTANCE))
            {
                refusal = "too-far";
                OutputOf(player)?.SendMessage($"{GetName(0, true)} is too far away.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
                return false;
            }

            if (player.TempProperties.GetProperty<GameRelic>(PLAYER_CARRY_RELIC_WEAK) != null)
            {
                refusal = "carrying-another";
                OutputOf(player).SendMessage("You are already carrying a relic.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
                return false;
            }

            if (!player.IsAlive)
            {
                refusal = "dead";
                OutputOf(player).SendMessage($"You cannot pickup {GetName(0, false)}. You are dead!", eChatType.CT_System, eChatLoc.CL_SystemWindow);
                return false;
            }

            if (player.IsStealthed)
            {
                refusal = "stealthed";
                OutputOf(player).SendMessage("You cannot carry a relic while stealthed.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
                return false;
            }

            if (IsMounted)
            {
                if (player.Realm == Realm)
                {
                    refusal = "own-realm";
                    OutputOf(player).SendMessage($"You cannot pickup {GetName(0, false)}. It is owned by your realm.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
                    return false;
                }

                if (!RelicMgr.CanPickupRelicFromShrine(player, this))
                {
                    refusal = "own-relic-missing";
                    OutputOf(player).SendMessage($"You cannot pickup {GetName(0, false)}. You need to capture your realm's {Enum.GetName(RelicType)} relic first.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
                    return false;
                }
            }

            if (player is not GamePlayer human || (ePrivLevel)human.Client.Account.PrivLevel == ePrivLevel.Player)
            {
                int onPad = IsMounted ? CurrentRelicPad.GetEnemiesOnPad() : 0;
                if (IsMounted && onPad < Properties.RELIC_PLAYERS_REQUIRED_ON_PAD)
                {
                    refusal = "too-few-on-pad";
                    OutputOf(player).SendMessage($"You must have {Properties.RELIC_PLAYERS_REQUIRED_ON_PAD} players nearby the pad before taking a relic " +
                        $"({onPad} of {Properties.RELIC_PLAYERS_REQUIRED_ON_PAD} there now; your companions count when alive, not hidden and within reach of the pad).",
                        eChatType.CT_System, eChatLoc.CL_SystemWindow);
                    return false;
                }
            }

            if (!InventoryOf(player).AddItem(eInventorySlot.FirstEmptyBackpack, _item))
            {
                refusal = "backpack-full";
                OutputOf(player).SendMessage("You don't have enough space in your backpack to carry this.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
                return false;
            }

            refusal = null;

            // #862 F2: the pickup is all or nothing. The carrier's handlers and timer go in first, while the relic is still
            // on its pad or on the ground; if either fails, the bag, the carrier and the handlers are put back as they were
            // (a bot pickup used to throw here after the relic had left the pad, leaving a carrier with no drop on death).
            CurrentCarrier = player;
            player.TempProperties.SetProperty(PLAYER_CARRY_RELIC_WEAK, this);
            try
            {
                SetHandlers(player, true);
                StartPlayerTimer(player);
            }
            catch (Exception exception)
            {
                UndoFailedPickup(player);
                refusal = "error";
                if (log.IsErrorEnabled)
                    log.Error($"RELIC_PICKUP_FAILED relic=\"{Name}\" carrier={player.Name} bot={player is GameBot} mounted={IsMounted} " +
                        $"error={exception.GetType().Name}", exception);
                return false;
            }

            InventoryLogging.LogInventoryAction(this, player, eInventoryActionType.Other, _item.Template, _item.Count);
            if (log.IsInfoEnabled)
                log.Info($"RELIC_PICKUP relic=\"{Name}\" carrier={player.Name} bot={player is GameBot} mounted={IsMounted} region={CurrentRegionID} x={X} y={Y} z={Z}");
            OutputOf(player)?.SendUpdateMaxSpeed();

            GameRelicPad stolenFrom = null;
            if (IsMounted)
            {
                stolenFrom = CurrentRelicPad;
                CurrentRelicPad.RemoveRelic(this);
                _returnRelicPad = CurrentRelicPad;
                LastRealm = CurrentRelicPad.Realm;
                CurrentRelicPad = null;
            }

            RemoveFromWorld();
            Realm = 0;
            SaveIntoDatabase();

            if (_returnRelicTimer != null)
            {
                _returnRelicTimer.Stop();
                _returnRelicTimer = null;
            }

            // Relic audit 2026-10-31 (M3): the event used to fire from inside the pad while the relic still counted for the
            // pad's realm, so the sentinel scaling (RelicGuardManager.Init) was one event late.
            stolenFrom?.NotifyCustody(RelicPadEvent.RelicStolen, player, this);
            return true;
        }

        /// <summary>#862 F2: undoes a pickup whose handlers or carrier timer failed. The relic never left its pad or the ground.</summary>
        private void UndoFailedPickup(GameLiving player)
        {
            try { SetHandlers(player, false); }
            catch (Exception exception)
            {
                if (log.IsErrorEnabled)
                    log.Error($"RELIC_PICKUP_FAILED relic=\"{Name}\" step=undo-handlers", exception);
            }
            try { StartPlayerTimer(null); }
            catch (Exception exception)
            {
                if (log.IsErrorEnabled)
                    log.Error($"RELIC_PICKUP_FAILED relic=\"{Name}\" step=undo-timer", exception);
            }
            if (player.TempProperties.GetProperty<GameRelic>(PLAYER_CARRY_RELIC_WEAK) == this)
                player.TempProperties.RemoveProperty(PLAYER_CARRY_RELIC_WEAK);
            CurrentCarrier = null;
            IGameInventory inventory = InventoryOf(player);
            if (inventory != null)
                lock (inventory.Lock)
                    inventory.RemoveItem(_item);
        }

        /// <summary>
        /// #862 2A: the carrying bot hands the relic to a player of its realm who asked for it (right-click). The checks come
        /// first, so a refused handover changes nothing; the relic then leaves the bot through the ordinary drop and reaches
        /// the player through the ordinary pickup, so the player's own handlers and carrier timer run. The player is told
        /// why a refusal happened.
        /// </summary>
        public bool HandOver(GameLiving from, GameLiving to, int reach, out string refusal)
        {
            bool given, told = false;
            lock (_custodyLock)
            {
                refusal = HandOverRefusal(from, to, reach);
                given = refusal == null;
                if (given)
                {
                    Realm = eRealm.None;
                    PlayerLoosesRelic(true);
                    if (!PickupCore(to, out refusal, handover: true))
                    {
                        given = false;
                        told = RelicCourtesy.PickupToldThePlayer(refusal);
                        // The player's pickup said no after all: the bot takes the relic back, as it was.
                        PickupCore(from, out _, handover: true);
                    }
                }
            }
            if (given)
            {
                if (log.IsInfoEnabled)
                    log.Info($"RELIC_HANDOVER relic=\"{Name}\" bot={from.Name} player={to.Name} realm={GlobalConstants.RealmToName(to.Realm)} " +
                        $"region={to.CurrentRegionID} x={to.X} y={to.Y} z={to.Z}");
                return true;
            }
            if (from != null && to != null)
            {
                // The pickup itself may have told the player already: one line, not two.
                if (!told)
                    OutputOf(to)?.SendMessage(RelicCourtesy.RefusalText(refusal, from, this), eChatType.CT_System, eChatLoc.CL_SystemWindow);
                if (log.IsInfoEnabled && RelicCourtesy.RefusalLogDue(to.Name, GameLoop.GameLoopTime))
                    log.Info($"RELIC_HANDOVER_REFUSED relic=\"{Name}\" bot={from.Name} player={to.Name} reason={refusal} " +
                        $"distance={(int)to.GetDistanceTo(from)}");
            }
            return false;
        }

        /// <summary>Why the carrier can't hand the relic to this player now, or null when it can (#862 2A).</summary>
        private string HandOverRefusal(GameLiving from, GameLiving to, int reach)
        {
            if (from == null || to == null || from == to || CurrentCarrier != from)
                return "not-carrier";
            if (!CanCarry(to) || InventoryOf(to) == null)
                return "not-a-player";
            if (!from.IsAlive)
                return "carrier-dead";
            if (to.Realm != from.Realm)
                return "other-realm";
            if (!to.IsAlive)
                return "dead";
            if (!to.IsWithinRadius(from, reach))
                return "too-far";
            if (to.TempProperties.GetProperty<GameRelic>(PLAYER_CARRY_RELIC_WEAK) != null)
                return "carrying-another";
            if (to.IsStealthed)
                return "stealthed";
            if (InventoryOf(to).FindFirstEmptySlot(eInventorySlot.FirstBackpack, eInventorySlot.LastBackpack) == eInventorySlot.Invalid)
                return "backpack-full";
            return null;
        }

        public bool RelicPadTakesOver(GameRelicPad pad, bool returning)
        {
            lock (_custodyLock)
                return MountCore(pad, returning);
        }

        private bool MountCore(GameRelicPad pad, bool returning)
        {
            if (pad == null || (!returning && (CurrentCarrier == null || !CurrentCarrier.IsAlive ||
                CurrentCarrier.Realm != pad.Realm || RelicType != pad.PadType ||
                !CurrentCarrier.IsWithinRadius(pad, 250))))
                return false;
            GameLiving carrier = CurrentCarrier;
            bool captured = !returning && carrier != null;
            if (!pad.MountRelic(this, returning))
                return false;

            LastRealm = pad.Realm;
            CurrentRelicPad = pad;
            PlayerLoosesRelic(true);
            SaveIntoDatabase();
            AddToWorld();
            // M3: listeners see the relic on its new pad and of its new realm. A relic that goes back by itself (return
            // timer, missing item, server start) fires RelicReturned: it never ended the carrier event (L5) nor re-scaled the
            // sentinels before.
            pad.NotifyCustody(captured ? RelicPadEvent.RelicMounted : RelicPadEvent.RelicReturned, captured ? carrier : null, this);
            return true;
        }

        public override IList GetExamineMessages(GamePlayer player)
        {
            IList messages = base.GetExamineMessages(player);
            messages.Add(IsMounted ? $"It is owned by {(player.Realm == Realm ? "your realm" : GlobalConstants.RealmToName(Realm))}." : "It is without owner, take it!");
            return messages;
        }

        public override void LoadFromDatabase(DataObject obj)
        {
            InternalID = obj.ObjectId;
            _dbRelic = obj as DbRelic;
            CurrentRegionID = (ushort) _dbRelic.Region;
            X = _dbRelic.X;
            Y = _dbRelic.Y;
            Z = _dbRelic.Z;
            Heading = (ushort) _dbRelic.Heading;
            RelicType = (eRelicType) _dbRelic.relicType;
            Realm = (eRealm) _dbRelic.Realm;
            OriginalRealm = (eRealm) _dbRelic.OriginalRealm;
            LastRealm = (eRealm) _dbRelic.LastRealm;
            LastCaptureDate = _dbRelic.LastCaptureDate;
            Emblem = 0;
            Level = 99;

            MiniTemp template = GetRelicTemplate(OriginalRealm, RelicType);
            m_name = template.Name;
            m_model = template.Model;

            DbItemTemplate itemTemplate = new()
            {
                Name = Name,
                Object_Type = (int) eObjectType.Magical,
                Model = Model,
                IsDropable = true,
                IsPickable = false,
                Level = 99,
                Quality = 100,
                Price = 0,
                PackSize = 1,
                AllowAdd = false,
                Weight = 1000,
                Id_nb = "GameRelic",
                IsTradable = false,
                ClassType = "DOL.GS.GameInventoryRelic"
            };

            _item = GameInventoryItem.Create(itemTemplate);
        }

        public override void SaveIntoDatabase()
        {
            _dbRelic.Realm = (int) Realm;
            _dbRelic.OriginalRealm = (int) OriginalRealm;
            _dbRelic.LastRealm = (int) LastRealm;
            _dbRelic.Heading = Heading;
            _dbRelic.Region = CurrentRegionID;
            _dbRelic.relicType = (int) RelicType;
            _dbRelic.X = X;
            _dbRelic.Y = Y;
            _dbRelic.Z = Z;
            _dbRelic.LastCaptureDate = LastCaptureDate;

            if (InternalID == null)
            {
                GameServer.Database.AddObject(_dbRelic);
                InternalID = _dbRelic.ObjectId;
            }
            else
                GameServer.Database.SaveObject(_dbRelic);
        }

        protected virtual void Update()
        {
            if (_item == null || CurrentCarrier == null)
                return;

            CurrentRegionID = CurrentCarrier.CurrentRegionID;
            X = CurrentCarrier.X;
            Y = CurrentCarrier.Y;
            Z = CurrentCarrier.Z;
            Heading = CurrentCarrier.Heading;
        }

        protected virtual void PlayerLoosesRelic(bool removeFromInventory)
        {
            if (CurrentCarrier == null)
                return;

            GameLiving player = CurrentCarrier;
            // Capture the exact drop location before clearing custody. Mounted
            // relics already received their destination position from the pad.
            if (!IsMounted)
                Update();

            if (player.TempProperties.GetProperty<GameRelic>(PLAYER_CARRY_RELIC_WEAK) == null)
            {
                if (log.IsWarnEnabled)
                    log.Warn($"GameRelic: {player.Name} has already lost {Name}");

                return;
            }

            if (removeFromInventory)
            {
                lock (InventoryOf(player).Lock)
                {
                    bool success = InventoryOf(player).RemoveItem(_item);
                    InventoryLogging.LogInventoryAction(player, this, eInventoryActionType.Other, _item.Template, _item.Count);

                    if (log.IsDebugEnabled)
                        log.Debug($"Remove {_item.Name} from {player.Name}'s Inventory {(success ? "successfully." : "with errors.")}");
                }
            }

            SetHandlers(player, false);
            StartPlayerTimer(null);
            player.TempProperties.RemoveProperty(PLAYER_CARRY_RELIC_WEAK);
            CurrentCarrier = null;
            OutputOf(player).SendUpdateMaxSpeed();

            if (IsMounted == false)
            {
                _timeRelicOnGround = GameLoop.GameLoopTime;
                _returnRelicTimer = new(this, ReturnRelicTick, RELIC_EFFECT_INTERVAL);

                if (log.IsDebugEnabled)
                    log.Debug($"{Name} dropped, return timer for relic set to {ReturnRelicInterval / 1000} seconds.");

                Update();
                SaveIntoDatabase();
                AddToWorld();
            }
        }

        /// <summary>Retry interval when no pad can take a relic back (relic audit M1).</summary>
        private const int RETURN_RETRY_INTERVAL = 60_000;

        protected virtual int ReturnRelicTick(ECSGameTimer timer)
        {
            // M2: an exception here made the timer service remove the timer's owner, this relic, from the world for good.
            try
            {
                if (GameLoop.GameLoopTime - _timeRelicOnGround < ReturnRelicInterval)
                {
                    ushort effectID = (ushort) Util.Random(5811, 5815);

                    foreach (GamePlayer ppl in GetPlayersInRadius(WorldMgr.VISIBILITY_DISTANCE))
                        ppl.Out.SendSpellEffectAnimation(this, this, effectID, 0, false, 0x01);

                    return RELIC_EFFECT_INTERVAL;
                }

                lock (_custodyLock)
                {
                    if (CurrentCarrier != null || IsMounted)
                    {
                        _returnRelicTimer?.Stop();
                        _returnRelicTimer = null;
                        return 0;
                    }

                    // M1: the pad it came from may be full (three relics); it then goes to a pad of the realm it was taken
                    // from, or of its own realm. It used to be put back on the ground with the timer stopped, for good, and
                    // was added to the world twice.
                    GameRelicPad target = ReturnPadCandidates().FirstOrDefault();
                    if (target == null)
                    {
                        if (log.IsWarnEnabled)
                            log.Warn($"RELIC_RETURN_FAILED relic=\"{Name}\" reason=\"{(_returnRelicPad == null ? "no return pad" : "every matching pad is full")}\" retrySeconds={RETURN_RETRY_INTERVAL / 1000}");
                        return RETURN_RETRY_INTERVAL;
                    }

                    RemoveFromWorld();
                    if (!MountCore(target, true))
                    {
                        AddToWorld();
                        if (log.IsWarnEnabled)
                            log.Warn($"RELIC_RETURN_FAILED relic=\"{Name}\" pad=\"{target.Name}\" reason=\"mount refused\" retrySeconds={RETURN_RETRY_INTERVAL / 1000}");
                        return RETURN_RETRY_INTERVAL;
                    }

                    if (log.IsInfoEnabled)
                        log.Info($"RELIC_RETURNED relic=\"{Name}\" pad=\"{target.Name}\" realm={GlobalConstants.RealmToName(target.Realm)} reason=timer " +
                            $"groundSeconds={(GameLoop.GameLoopTime - _timeRelicOnGround) / 1000}");
                    _returnRelicTimer?.Stop();
                    _returnRelicTimer = null;
                    return 0;
                }
            }
            catch (Exception exception)
            {
                if (log.IsErrorEnabled)
                    log.Error($"RELIC_TIMER_ERROR relic=\"{Name}\" timer=return", exception);
                return RETURN_RETRY_INTERVAL;
            }
        }

        /// <summary>Pads a lost relic may go back to, best first: the pad it came from, its last realm's, its own realm's.</summary>
        private System.Collections.Generic.IEnumerable<GameRelicPad> ReturnPadCandidates() =>
            RelicMgr.GetPadsSnapshot()
                .Where(pad => pad.PadType == RelicType && pad.MountedRelics.Count < 3 &&
                    (pad == _returnRelicPad || pad.Realm == LastRealm || pad.Realm == OriginalRealm))
                .OrderBy(pad => pad == _returnRelicPad ? 0 : pad.Realm == LastRealm ? 1 : 2);

        protected virtual void StartPlayerTimer(GameLiving player)
        {
            if (player != null)
            {
                if (_currentCarrierTimer != null)
                {
                    if (log.IsWarnEnabled)
                        log.Warn("PlayerTimer already set on a player, stopping timer!");

                    _currentCarrierTimer.Stop();
                    _currentCarrierTimer = null;
                }
                
                _currentCarrierTimer = new(player, CarrierTimerTick);
                _currentCarrierTimer.Start(RELIC_EFFECT_INTERVAL);
            }
            else
            {
                if (_currentCarrierTimer != null)
                {
                    _currentCarrierTimer.Stop();
                    _currentCarrierTimer = null;
                }
            }
        }

        private long _carrierOutOfWorldSince;

        private int CarrierTimerTick(ECSGameTimer timer)
        {
            // M2: an exception here made the timer service remove the timer's owner, the carrier, from the world (a bot
            // carrier then dropped the relic as "bot-removed").
            try { return CarrierTimerTickCore(); }
            catch (Exception exception)
            {
                if (log.IsErrorEnabled)
                    log.Error($"RELIC_TIMER_ERROR relic=\"{Name}\" timer=carrier carrier={CurrentCarrier?.Name}", exception);
                return RELIC_EFFECT_INTERVAL;
            }
        }

        private int CarrierTimerTickCore()
        {
            if (CurrentCarrier == null)
                return 0;
            // M9: a carrier between RemoveFromWorld and AddToWorld of a region move is out of the world for a moment; only
            // a carrier still gone on the next tick has really left.
            if (CurrentCarrier.IsAlive && !CurrentCarrier.IsStealthed && CurrentCarrier.ObjectState != eObjectState.Active &&
                (_carrierOutOfWorldSince == 0 || GameLoop.GameLoopTime - _carrierOutOfWorldSince < RELIC_EFFECT_INTERVAL))
            {
                if (_carrierOutOfWorldSince == 0) _carrierOutOfWorldSince = GameLoop.GameLoopTime;
                return RELIC_EFFECT_INTERVAL;
            }
            if (!CurrentCarrier.IsAlive || CurrentCarrier.ObjectState != eObjectState.Active || CurrentCarrier.IsStealthed)
            {
                _carrierOutOfWorldSince = 0;
                DropFromCarrier(CurrentCarrier, !CurrentCarrier.IsAlive ? "dead" : CurrentCarrier.IsStealthed ? "stealthed" : "left-world");
                return 0;
            }
            _carrierOutOfWorldSince = 0;
            Update();

            // A bot carrier (a /raid or group companion, which the pad's area never sees) captures the relic at its
            // realm's matching shrine like a player walking onto it (2026-10-30).
            if (CurrentCarrier is GameBot carrierBot)
            {
                GameRelicPad home = RelicMgr.GetPadsSnapshot().FirstOrDefault(pad => pad.Realm == carrierBot.Realm &&
                    pad.PadType == RelicType && pad.CurrentRegionID == carrierBot.CurrentRegionID &&
                    pad.MountedRelics.Count < 3 && carrierBot.IsWithinRadius(pad, 250));
                if (home != null && RelicPadTakesOver(home, false))
                {
                    if (log.IsInfoEnabled)
                        log.Info($"RELIC_CAPTURE relic=\"{Name}\" carrier={carrierBot.Name} realm={GlobalConstants.RealmToName(carrierBot.Realm)} pad=\"{home.Name}\" path=carrier-timer");
                    return 0;
                }
            }

            // Disabled for OF.
            /*if (!GameServer.KeepManager.FrontierRegionsList.Contains(CurrentRegionID) == false)
            {
                if (log.IsDebugEnabled)
                    log.Debug($"{Name} taken out of frontiers, relic returned to previous pad.");

                RelicPadTakesOver(_returnRelicPad, true);
                SaveIntoDatabase();
                AddToWorld();
                return 0;
            }*/

            if (CurrentCarrier != null && InventoryOf(CurrentCarrier).GetFirstItemByID(_item.Id_nb, eInventorySlot.FirstBackpack, eInventorySlot.LastBackpack) == null)
            {
                GameLiving carrier = CurrentCarrier;
                if (carrier is GameBot && InventoryOf(carrier).AddItem(eInventorySlot.FirstEmptyBackpack, _item))
                {
                    if (log.IsWarnEnabled)
                        log.Warn($"RELIC_ITEM_RESTORED relic=\"{Name}\" carrier={carrier.Name}: the relic was missing from the bot's bag");
                    return RELIC_EFFECT_INTERVAL;
                }

                if (log.IsWarnEnabled)
                    log.Warn($"RELIC_DROP relic=\"{Name}\" carrier={carrier.Name} reason=not-in-backpack");

                lock (_custodyLock)
                {
                    if (CurrentCarrier != carrier)
                        return 0;
                    GameRelicPad back = ReturnPadCandidates().FirstOrDefault();
                    if (back == null || !RelicPadTakesOver(back, true))
                    {
                        // No pad to go back to: it falls where the carrier stands, free to pick up.
                        Realm = eRealm.None;
                        PlayerLoosesRelic(false);
                    }
                    else if (log.IsInfoEnabled)
                        log.Info($"RELIC_RETURNED relic=\"{Name}\" pad=\"{back.Name}\" realm={GlobalConstants.RealmToName(back.Realm)} reason=not-in-backpack");
                }
                return 0;
            }

            ushort effectID = (ushort) Util.Random(5811, 5815);

            foreach (GamePlayer player in CurrentCarrier.GetPlayersInRadius(WorldMgr.VISIBILITY_DISTANCE))
                OutputOf(player).SendSpellEffectAnimation(CurrentCarrier, CurrentCarrier, effectID, 0, false, 0x01);

            return RELIC_EFFECT_INTERVAL;
        }

        /// <summary>Every event that drops the relic from a carrier, whatever kind of carrier it is.</summary>
        private static readonly DOLEvent[] AllCarrierEvents =
            [GameLivingEvent.Dying, PlayerInventoryEvent.ItemDropped, GamePlayerEvent.Quit, GamePlayerEvent.StealthStateChanged, GamePlayerEvent.Linkdeath];

        /// <summary>
        /// #862 F1: the events a carrier's drop handlers listen to. Dying and ItemDropped hold for any carrier; Quit, stealth
        /// and Linkdeath are a player's events (GamePlayerEvent.IsValidFor is `is GamePlayer`), and registering them on a
        /// bot threw "Object is not valid for this event type" partway through the pickup. A bot that leaves the world drops
        /// the relic in GameBot.RemoveFromWorld, and the carrier timer drops it from a stealthed or vanished carrier.
        /// </summary>
        public static DOLEvent[] CarrierEvents(GameLiving carrier) =>
            carrier is GamePlayer ? AllCarrierEvents : [GameLivingEvent.Dying, PlayerInventoryEvent.ItemDropped];

        protected virtual void SetHandlers(GameLiving player, bool activate)
        {
            if (activate)
            {
                foreach (DOLEvent e in CarrierEvents(player))
                    GameEventMgr.AddHandler(player, e, new(PlayerAbsence));
            }
            else
            {
                // RemoveHandler checks no event type, so every event comes off whatever the carrier is.
                foreach (DOLEvent e in AllCarrierEvents)
                    GameEventMgr.RemoveHandler(player, e, new(PlayerAbsence));
            }
        }

        protected void PlayerAbsence(DOLEvent e, object sender, EventArgs args)
        {
            if (e == PlayerInventoryEvent.ItemDropped)
            {
                ItemDroppedEventArgs idArgs = args as ItemDroppedEventArgs;

                if (idArgs.SourceItem.Name != _item.Name)
                    return;

                idArgs.GroundItem.RemoveFromWorld();
                lock (_custodyLock)
                {
                    Realm = eRealm.None;
                    PlayerLoosesRelic(false);
                }
                return;
            }

            DropFromCarrier(sender as GameLiving, e?.Name ?? "event");
        }

        public void DropFromCarrier(GameLiving carrier, string reason = "dropped")
        {
            lock (_custodyLock)
            {
                if (carrier != CurrentCarrier || carrier == null)
                    return;
                if (log.IsInfoEnabled)
                    log.Info($"RELIC_DROP relic=\"{Name}\" carrier={carrier.Name} bot={carrier is GameBot} reason={reason} region={carrier.CurrentRegionID} x={carrier.X} y={carrier.Y} z={carrier.Z}");
                Realm = eRealm.None;
                PlayerLoosesRelic(true);
            }
        }

        /// <summary>Clears a carrier left recorded on a relic that is back in the world, so it can be picked up.</summary>
        private void ClearStaleCarrier()
        {
            GameLiving carrier = CurrentCarrier;
            if (carrier == null)
                return;
            if (log.IsWarnEnabled)
                log.Warn($"RELIC_STALE_CARRIER relic=\"{Name}\" carrier={carrier.Name}: in the world with a carrier recorded, carrier cleared");
            if (carrier.TempProperties.GetProperty<GameRelic>(PLAYER_CARRY_RELIC_WEAK) == this)
                carrier.TempProperties.RemoveProperty(PLAYER_CARRY_RELIC_WEAK);
            SetHandlers(carrier, false);
            StartPlayerTimer(null);
            IGameInventory inventory = InventoryOf(carrier);
            if (inventory != null)
                lock (inventory.Lock)
                    inventory.RemoveItem(_item);
            CurrentCarrier = null;
            OutputOf(carrier)?.SendUpdateMaxSpeed();
        }

        /// <summary>
        /// #862 F3: a carrier that dies loses the relic where it falls. The Dying handler does this too; this is the
        /// explicit call from GameBot.ProcessDeath, so a bot corpse can never carry a relic through its release.
        /// </summary>
        public static void DropOnCarrierDeath(GameLiving carrier) =>
            carrier?.TempProperties?.GetProperty<GameRelic>(PLAYER_CARRY_RELIC_WEAK)?.DropFromCarrier(carrier, "carrier-died");

        public static bool IsPlayerCarryingRelic(GameLiving player)
        {
            return player?.TempProperties?.GetProperty<GameRelic>(PLAYER_CARRY_RELIC_WEAK) != null;
        }

        public static MiniTemp GetRelicTemplate(eRealm realm, eRelicType relicType)
        {
            MiniTemp template = new();

            switch (realm)
            {
                case eRealm.Albion:
                {
                    if (relicType is eRelicType.Magic)
                    {
                        template.Name = "Merlin's Staff";
                        template.Model = 630;
                    }
                    else
                    {
                        template.Name = "Scabbard of Excalibur";
                        template.Model = 631;
                    }

                    break;
                }
                case eRealm.Midgard:
                {
                    if (relicType is eRelicType.Magic)
                    {
                        template.Name = "Horn of Valhalla";
                        template.Model = 635;
                    }
                    else
                    {
                        template.Name = "Thor's Hammer";
                        template.Model = 634;
                    }

                    break;
                }
                case eRealm.Hibernia:
                {
                    if (relicType is eRelicType.Magic)
                    {
                        template.Name = "Cauldron of Dagda";
                        template.Model = 632;
                    }
                    else
                    {
                        template.Name = "Lug's Spear of Lightning";
                        template.Model = 633;
                    }

                    break;
                }
                default:
                {
                    template.Name = "Unknown Relic";
                    template.Model = 633;
                    break;
                }
            }

            return template;
        }

        public class MiniTemp
        {
            public string Name;
            public ushort Model;
        }
    }
}
