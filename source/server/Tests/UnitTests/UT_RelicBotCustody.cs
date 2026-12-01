using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.Database;
using DOL.Events;
using DOL.GS.PacketHandler;
using NUnit.Framework;

namespace DOL.GS.Tests;

/// <summary>
/// #862: a bot that picks up a relic is a real carrier. Its pickup used to throw partway (a player-only event registered on a
/// GameBot), leaving a carrier with no drop on death and no carrier timer: bots "threw the relic away", and a dead carrier
/// released and captured. These run the real SetHandlers and StartPlayerTimer; only the world, database and pad adapters
/// are isolated.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class UT_RelicBotCustody
{
    private GameServer _previousServer;
    private object _previousTranslations;
    private string _previousLanguage;
    private bool _previousNews;
    private Region _region;
    private readonly System.Collections.Generic.List<GameObject> _cleanup = [];

    private sealed class InertServer : GameServer
    {
        protected override IObjectDatabase DataBaseImpl => DispatchProxy.Create<IObjectDatabase, DOL.UnitTests.UT_UnobservedConcentration.EmptyReads>();
        protected override DOL.GS.ServerRules.IServerRules ServerRulesImpl => new DOL.GS.ServerRules.NormalServerRules();
    }

    /// <summary>A relic whose world, database and timer adapters are inert; its handlers and carrier timer are the real ones.</summary>
    private class Relic : GameRelic
    {
        public int CarrierTimerStarts;
        public override ushort CurrentRegionID { get => CurrentRegion?.ID ?? 0; set { } }
        public override void SaveIntoDatabase() { }
        public override bool AddToWorld() { ObjectState = eObjectState.Active; return true; }
        public override bool RemoveFromWorld() { ObjectState = eObjectState.Inactive; return true; }
        protected override void StartPlayerTimer(GameLiving player)
        {
            if (player != null) CarrierTimerStarts++;
            base.StartPlayerTimer(player);
        }
        public ECSGameTimer CarrierTimer => (ECSGameTimer)typeof(GameRelic).GetField("_currentCarrierTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(this);
        public void StopTimers()
        {
            CarrierTimer?.Stop();
            ((ECSGameTimer)typeof(GameRelic).GetField("_returnRelicTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(this))?.Stop();
        }
    }

    /// <summary>A relic whose handler registration fails, for the all-or-nothing pickup (F2).</summary>
    private sealed class FailingRelic : Relic
    {
        protected override void SetHandlers(GameLiving player, bool activate)
        {
            if (activate) throw new ArgumentException("Object is not valid for this event type");
            base.SetHandlers(player, activate);
        }
    }

    private sealed class Carrier : GameBot
    {
        private Carrier() : base((OfflineWorldBotRecord)null) { }
        public bool Alive = true;
        public override bool IsAlive => Alive;
        public override bool IsStealthed => false;
        public override eRealm Realm { get; set; }
        public override IControlledBrain ControlledBrain { get; set; }
        public override int X => RealX;
        public override int Y => RealY;
        public override int Z => RealZ;
    }

    /// <summary>A packet lib that keeps the system messages sent to the player and does nothing else.</summary>
    public class MessageLib : DispatchProxy
    {
        public readonly System.Collections.Generic.List<string> Messages = [];
        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            if (targetMethod.Name == "SendMessage" && args.Length > 0 && args[0] is string text)
                Messages.Add(text);
            return targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void)
                ? Activator.CreateInstance(targetMethod.ReturnType) : null;
        }
    }

    /// <summary>A real player (GamePlayer) with a bag, a client account and a packet lib that records messages.</summary>
    private sealed class Asker : GamePlayer
    {
        private Asker() : base(null, null) { }
        public GameClient Connection;
        public IPacketLib Lib;
        public bool Alive = true;
        public override GameClient Client => Connection;
        public override IPacketLib Out => Lib;
        public override bool IsAlive => Alive;
        public override bool IsStealthed => false;
        public override eRealm Realm { get; set; }
        public override IControlledBrain ControlledBrain { get; set; }
        public System.Collections.Generic.List<string> Messages => ((MessageLib)(object)Lib).Messages;
    }

    private Asker NewPlayer(eRealm realm, int x)
    {
        var player = (Asker)RuntimeHelpers.GetUninitializedObject(typeof(Asker));
        typeof(GameLiving).GetField("<TempProperties>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(player, new PropertyCollection());
        foreach (string name in new[] { "_objectInRadiusCachesLock", "_objectsInRadiusCaches" })
        {
            var field = typeof(GameObject).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
            field.SetValue(player, Activator.CreateInstance(field.FieldType));
        }
        player.Connection = (GameClient)RuntimeHelpers.GetUninitializedObject(typeof(GameClient));
        player.Connection.Account = new DbAccount { Name = "test", PrivLevel = 1 };
        player.Lib = DispatchProxy.Create<IPacketLib, MessageLib>();
        player.Inventory = new BotInventory();
        player.CurrentRegion = _region;
        player.X = x; player.Y = 1000; player.Z = 100;
        player.Realm = realm;
        player.ObjectState = GameObject.eObjectState.Active;
        player.Alive = true;   // an uninitialised object runs no field initialisers
        _cleanup.Add(player);
        return player;
    }

    [SetUp]
    public void SetUp()
    {
        RelicCourtesy.ResetForTests();
        _said.Clear();
        _previousSpeak = RelicCourtesy.Speak;
        RelicCourtesy.Speak = (bot, line) => _said.Add(line);
        RvrEventTestState.Clear();
        _previousServer = GameServer.Instance;
        _previousLanguage = DOL.GS.ServerProperties.Properties.SERV_LANGUAGE;
        _previousNews = DOL.GS.ServerProperties.Properties.RECORD_NEWS;
        DOL.GS.ServerProperties.Properties.SERV_LANGUAGE = "EN";
        DOL.GS.ServerProperties.Properties.RECORD_NEWS = false;
        GameServer.LoadTestDouble((InertServer)RuntimeHelpers.GetUninitializedObject(typeof(InertServer)));
        var translations = typeof(DOL.Language.LanguageMgr).GetProperty("Translations");
        _previousTranslations = translations.GetValue(null);
        if (_previousTranslations == null) translations.SetValue(null, Activator.CreateInstance(translations.PropertyType));
        _region = new Region(new RegionData { Id = 100, Name = "Relic custody test", Description = "Relic custody test", Mobs = [] });
    }

    private readonly System.Collections.Generic.List<string> _said = [];
    private Action<GameBot, string> _previousSpeak;

    [TearDown]
    public void TearDown()
    {
        RelicCourtesy.Speak = _previousSpeak;
        RelicCourtesy.ResetForTests();
        foreach (GameObject o in _cleanup)
        {
            if (o is Relic relic) relic.StopTimers();
            GameEventMgr.RemoveAllHandlersForObject(o);
        }
        _cleanup.Clear();
        RvrEventTestState.Clear();
        GameServer.LoadTestDouble(_previousServer);
        DOL.GS.ServerProperties.Properties.SERV_LANGUAGE = _previousLanguage;
        DOL.GS.ServerProperties.Properties.RECORD_NEWS = _previousNews;
        typeof(DOL.Language.LanguageMgr).GetProperty("Translations").SetValue(null, _previousTranslations);
    }

    private T NewRelic<T>() where T : Relic, new()
    {
        var relic = new T { CurrentRegion = _region, X = 1000, Y = 1000, Z = 100 };
        relic.AddToWorld();
        var item = new GameInventoryRelic(new DbItemTemplate { Id_nb = "GameRelic", Name = "Test relic", Model = 634, Level = 99 });
        typeof(GameRelic).GetField("_item", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(relic, item);
        _cleanup.Add(relic);
        return relic;
    }

    private static DbInventoryItem ItemOf(GameRelic relic) =>
        (DbInventoryItem)typeof(GameRelic).GetField("_item", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(relic);

    private Carrier NewBot(eRealm realm)
    {
        var bot = (Carrier)RuntimeHelpers.GetUninitializedObject(typeof(Carrier));
        typeof(GameLiving).GetField("<TempProperties>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(bot, new PropertyCollection());
        typeof(GameBot).GetField("_dummyLib", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(bot, new BotDummyPacketLib());
        typeof(GameNPC).GetField("m_brains", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(bot, new ArrayList());
        foreach (string name in new[] { "_objectInRadiusCachesLock", "_objectsInRadiusCaches" })
        {
            var field = typeof(GameObject).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
            field.SetValue(bot, Activator.CreateInstance(field.FieldType));
        }
        bot.Inventory = new BotInventory();
        bot.movementComponent = new NpcMovementComponent(bot);
        bot.CurrentRegion = _region;
        bot.X = 1000; bot.Y = 1000; bot.Z = 100;
        bot.Realm = realm;
        bot.ObjectState = GameObject.eObjectState.Active;
        bot.Alive = true;
        _cleanup.Add(bot);
        return bot;
    }

    private GameRelicPad HomePadOf(eRealm realm) =>
        new() { CurrentRegion = _region, X = 1100, Y = 1000, Z = 100, Emblem = realm == eRealm.Albion ? 1 : realm == eRealm.Midgard ? 2 : 3 };

    private static void Die(GameLiving carrier) =>
        GameEventMgr.Notify(GameLivingEvent.Dying, carrier, new DyingEventArgs(null));

    [Test]
    public void BotPickup_DoesNotThrow_AndStartsCarrierTimer()
    {
        var relic = NewRelic<Relic>();
        var bot = NewBot(eRealm.Albion);
        bool picked = false;
        Assert.DoesNotThrow(() => picked = relic.TryPickup(bot));
        Assert.Multiple(() =>
        {
            Assert.That(picked, Is.True);
            Assert.That(relic.CurrentCarrier, Is.SameAs(bot));
            Assert.That(GameRelic.IsPlayerCarryingRelic(bot), Is.True);
            Assert.That(bot.Inventory.AllItems, Does.Contain(ItemOf(relic)));
            Assert.That(relic.ObjectState, Is.EqualTo(GameObject.eObjectState.Inactive), "A carried relic is out of the world.");
            Assert.That(relic.CarrierTimerStarts, Is.EqualTo(1));
            Assert.That(relic.CarrierTimer, Is.Not.Null);
            Assert.That(relic.CarrierTimer.IsAlive, Is.True, "The carrier timer (glow, position, drop checks, home-pad capture) runs.");
            Assert.That(relic.CarrierTimer.Owner, Is.SameAs(bot));
        });
    }

    [Test]
    public void BotCarrierDies_DropsRelicAtCorpse()
    {
        var relic = NewRelic<Relic>();
        var bot = NewBot(eRealm.Albion);
        Assert.That(relic.TryPickup(bot), Is.True);
        bot.X = 1150; bot.Y = 1020;
        bot.Alive = false;
        Die(bot);
        Assert.Multiple(() =>
        {
            Assert.That(relic.CurrentCarrier, Is.Null);
            Assert.That(GameRelic.IsPlayerCarryingRelic(bot), Is.False);
            Assert.That(bot.Inventory.AllItems, Does.Not.Contain(ItemOf(relic)));
            Assert.That(relic.ObjectState, Is.EqualTo(GameObject.eObjectState.Active), "The relic lies on the ground, free to pick up.");
            Assert.That(relic.X, Is.EqualTo(1150));
            Assert.That(relic.Y, Is.EqualTo(1020));
            Assert.That(relic.CarrierTimer, Is.Null, "The carrier timer stops with the drop.");
        });
    }

    [Test]
    public void DeadBotCarrier_CannotCapture()
    {
        var relic = NewRelic<Relic>();
        var bot = NewBot(eRealm.Albion);
        Assert.That(relic.TryPickup(bot), Is.True);
        bot.X = 1100;
        bot.Alive = false;   // dead, before any drop has run
        Assert.That(relic.RelicPadTakesOver(HomePadOf(eRealm.Albion), false), Is.False);
    }

    [Test]
    public void ReleasedBotCarrier_CannotCaptureWithoutAFreshPickup()
    {
        var relic = NewRelic<Relic>();
        var bot = NewBot(eRealm.Albion);
        Assert.That(relic.TryPickup(bot), Is.True);
        bot.Alive = false;
        Die(bot);
        // The release: the bot is alive again and walks to its home shrine.
        bot.Alive = true;
        bot.X = 1100;
        GameRelicPad home = HomePadOf(eRealm.Albion);
        Assert.Multiple(() =>
        {
            Assert.That(GameRelic.IsPlayerCarryingRelic(bot), Is.False);
            Assert.That(relic.RelicPadTakesOver(home, false), Is.False);
            Assert.That(home.MountedRelics, Does.Not.Contain(relic));
        });
    }

    [Test]
    public void GameBotDeath_DropsCarriedRelic_EvenWithoutTheDyingHandler()
    {
        var relic = NewRelic<Relic>();
        var bot = NewBot(eRealm.Albion);
        Assert.That(relic.TryPickup(bot), Is.True);
        GameEventMgr.RemoveAllHandlersForObject(bot);   // the broken custody of 1.2-1.2.2: no Dying handler
        bot.X = 1050;
        GameRelic.DropOnCarrierDeath(bot);              // what GameBot.ProcessDeath calls first (F3)
        Assert.Multiple(() =>
        {
            Assert.That(relic.CurrentCarrier, Is.Null);
            Assert.That(GameRelic.IsPlayerCarryingRelic(bot), Is.False);
            Assert.That(relic.ObjectState, Is.EqualTo(GameObject.eObjectState.Active));
            Assert.That(relic.X, Is.EqualTo(1050));
        });
    }

    [Test]
    public void FailedPickup_LeavesRelicWhereItWas()
    {
        var relic = NewRelic<FailingRelic>();
        var bot = NewBot(eRealm.Albion);
        bool picked = true;
        string refusal = null;
        Assert.DoesNotThrow(() => picked = relic.TryPickup(bot, out refusal));
        Assert.Multiple(() =>
        {
            Assert.That(picked, Is.False);
            Assert.That(refusal, Is.EqualTo("error"));
            Assert.That(relic.CurrentCarrier, Is.Null);
            Assert.That(GameRelic.IsPlayerCarryingRelic(bot), Is.False);
            Assert.That(bot.Inventory.AllItems, Is.Empty);
            Assert.That(relic.ObjectState, Is.EqualTo(GameObject.eObjectState.Active), "Still on the ground, where it was.");
            Assert.That(relic.X, Is.EqualTo(1000));
            Assert.That(relic.CarrierTimer, Is.Null);
        });
        // Another bot can still take it.
        var other = (Relic)NewRelic<Relic>();
        Assert.That(other.TryPickup(NewBot(eRealm.Midgard)), Is.True);
    }

    [Test]
    public void Handlers_OnlyValidEventsForCarrierType()
    {
        var bot = NewBot(eRealm.Albion);
        DOLEvent[] botEvents = GameRelic.CarrierEvents(bot);
        Assert.That(botEvents, Is.Not.Empty);
        Assert.That(botEvents.All(e => e.IsValidFor(bot)), Is.True, "Every event registered on a bot carrier is valid for a GameBot.");
        Assert.That(botEvents, Does.Contain(GameLivingEvent.Dying));
        Assert.That(botEvents, Does.Contain(PlayerInventoryEvent.ItemDropped));

        var player = (GamePlayer)RuntimeHelpers.GetUninitializedObject(typeof(GamePlayer));
        DOLEvent[] playerEvents = GameRelic.CarrierEvents(player);
        Assert.That(playerEvents.All(e => e.IsValidFor(player)), Is.True);
        Assert.That(playerEvents, Is.SupersetOf(new DOLEvent[]
            { GameLivingEvent.Dying, PlayerInventoryEvent.ItemDropped, GamePlayerEvent.Quit, GamePlayerEvent.StealthStateChanged, GamePlayerEvent.Linkdeath }));
    }

    [Test]
    public void DroppedRelic_CanBePickedUpAgainAndCaptured()
    {
        var relic = NewRelic<Relic>();
        var first = NewBot(eRealm.Albion);
        Assert.That(relic.TryPickup(first), Is.True);
        first.Alive = false;
        Die(first);
        var second = NewBot(eRealm.Albion);
        Assert.That(relic.TryPickup(second), Is.True);
        Assert.That(relic.CarrierTimerStarts, Is.EqualTo(2));
        second.X = 1100;
        GameRelicPad home = HomePadOf(eRealm.Albion);
        Assert.That(relic.RelicPadTakesOver(home, false), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(home.MountedRelics, Does.Contain(relic));
            Assert.That(relic.CurrentCarrier, Is.Null);
            Assert.That(second.Inventory.AllItems, Is.Empty);
            Assert.That(relic.CarrierTimer, Is.Null);
        });
    }

    // ---------------------------------------------------------------- 1A and 2A (owner, 2026-11-29; flow confirmed 81A)

    [Test]
    public void PlayerInteractsWithCarrierBot_SameRealm_TakesRelic()
    {
        var relic = NewRelic<Relic>();
        var bot = NewBot(eRealm.Albion);
        Assert.That(relic.TryPickup(bot), Is.True);
        var player = NewPlayer(eRealm.Albion, 1200);   // 200 away: beyond the ground pickup's reach, within the handover's
        Assert.That(bot.Interact(player), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(relic.CurrentCarrier, Is.SameAs(player), "The relic went to the player through the normal pickup.");
            Assert.That(GameRelic.IsPlayerCarryingRelic(player), Is.True);
            Assert.That(GameRelic.IsPlayerCarryingRelic(bot), Is.False);
            Assert.That(player.Inventory.AllItems, Does.Contain(ItemOf(relic)));
            Assert.That(bot.Inventory.AllItems, Does.Not.Contain(ItemOf(relic)));
            Assert.That(relic.ObjectState, Is.EqualTo(GameObject.eObjectState.Inactive));
            Assert.That(relic.CarrierTimerStarts, Is.EqualTo(2), "The player's own carrier timer runs.");
            Assert.That(relic.CarrierTimer?.Owner, Is.SameAs(player));
            Assert.That(_said, Has.Count.EqualTo(1));
            Assert.That(RelicCourtesy.HandoverLines, Does.Contain(_said[0]));
            Assert.That(RelicCourtesy.EscortedCarrier(bot, out GameRelic escorted), Is.SameAs(player), "The bot escorts the player.");
            Assert.That(escorted, Is.SameAs(relic));
        });
        // The player's handlers are the player's: dying drops it.
        player.Alive = false;
        Die(player);
        Assert.That(relic.CurrentCarrier, Is.Null);
        Assert.That(RelicCourtesy.EscortedCarrier(bot, out _), Is.Null, "The escort ends when the player no longer carries it.");
    }

    [Test]
    public void PlayerInteracts_OtherRealmOrTooFar_Refused()
    {
        var relic = NewRelic<Relic>();
        var bot = NewBot(eRealm.Albion);
        Assert.That(relic.TryPickup(bot), Is.True);

        var enemy = NewPlayer(eRealm.Midgard, 1100);
        Assert.That(bot.Interact(enemy), Is.True);
        Assert.That(relic.CurrentCarrier, Is.SameAs(bot));
        Assert.That(enemy.Messages.Last(), Does.Contain("own realm"));

        var far = NewPlayer(eRealm.Albion, 1300);       // 300 away
        Assert.That(relic.HandOver(bot, far, RelicCourtesy.HandoverRadius, out string refusal), Is.False);
        Assert.That(refusal, Is.EqualTo("too-far"));
        Assert.That(bot.Interact(far), Is.True);
        Assert.That(far.Messages.Last(), Does.Contain("too far"));

        var dead = NewPlayer(eRealm.Albion, 1100);
        dead.Alive = false;
        Assert.That(relic.HandOver(bot, dead, RelicCourtesy.HandoverRadius, out refusal), Is.False);
        Assert.That(refusal, Is.EqualTo("dead"));

        var near = NewPlayer(eRealm.Albion, 1100);
        bot.Alive = false;
        Assert.That(relic.HandOver(bot, near, RelicCourtesy.HandoverRadius, out refusal), Is.False);
        Assert.That(refusal, Is.EqualTo("carrier-dead"));
        bot.Alive = true;

        Assert.Multiple(() =>
        {
            Assert.That(relic.CurrentCarrier, Is.SameAs(bot), "Every refusal leaves the bot carrying.");
            Assert.That(bot.Inventory.AllItems, Does.Contain(ItemOf(relic)));
            Assert.That(relic.CarrierTimerStarts, Is.EqualTo(1), "A refused handover never drops or re-picks the relic.");
            Assert.That(_said, Is.Empty);
            Assert.That(RelicCourtesy.EscortedCarrier(bot, out _), Is.Null);
        });
    }

    [Test]
    public void HiredCompanionCarrier_InteractHandsOverBeforeDialog()
    {
        // GameBot.Interact asks for the relic before the hired companion's hire window or any chat menu: a carrier hands
        // over and returns at once, whatever kind of bot it is (a hired companion, a /raid companion, a gamebot).
        var relic = NewRelic<Relic>();
        var companion = NewBot(eRealm.Hibernia);
        Assert.That(relic.TryPickup(companion), Is.True);
        var player = NewPlayer(eRealm.Hibernia, 1050);
        Assert.That(RelicCourtesy.TryHandOver(companion, player), Is.True);
        Assert.That(relic.CurrentCarrier, Is.SameAs(player));
        // A bot with no relic leaves the interact to its usual path.
        Assert.That(RelicCourtesy.TryHandOver(companion, NewPlayer(eRealm.Hibernia, 1050)), Is.False);
    }

    [Test]
    public void BotYieldsDroppedRelic_WhenPlayerOfRealmNearby()
    {
        var relic = NewRelic<Relic>();
        var carrier = NewBot(eRealm.Albion);
        Assert.That(relic.TryPickup(carrier), Is.True);
        carrier.Alive = false;
        Die(carrier);                                   // the relic falls
        Assert.That(relic.CurrentCarrier, Is.Null);
        // The game loop doesn't run in a unit test (its time is 0); give the drop a time.
        typeof(GameRelic).GetField("_timeRelicOnGround", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(relic, 100_000L);
        long dropped = relic.DroppedAtTick;
        Assert.That(dropped, Is.EqualTo(100_000L));
        var bot = NewBot(eRealm.Albion);
        var friend = NewPlayer(eRealm.Albion, 1100);
        var enemy = NewPlayer(eRealm.Midgard, 1100);
        Assert.Multiple(() =>
        {
            Assert.That(RelicCourtesy.BotYieldsDroppedRelic(bot, relic, dropped + 5_000, [friend]), Is.True,
                "A real player of the realm near a fresh drop gets it first.");
            Assert.That(RelicCourtesy.BotYieldsDroppedRelic(bot, relic, dropped + 5_000, [enemy]), Is.False);
            Assert.That(RelicCourtesy.BotYieldsDroppedRelic(bot, relic, dropped + 5_000, []), Is.False, "No player: first come.");
            Assert.That(RelicCourtesy.BotYieldsDroppedRelic(bot, relic, dropped + RelicCourtesy.YieldMilliseconds, [friend]), Is.False,
                "After 20 s the bots take it.");
        });
        friend.Alive = false;
        Assert.That(RelicCourtesy.BotYieldsDroppedRelic(bot, relic, dropped + 5_000, [friend]), Is.False, "A dead player can't take it.");
        Assert.Multiple(() =>
        {
            Assert.That(RelicCourtesy.BotYields(mounted: true, playerOfRealmNear: true, droppedAt: 1, now: 2), Is.False,
                "A relic on a shrine keeps the chosen-carrier rule.");
            Assert.That(RelicCourtesy.BotYields(false, true, 0, 5_000), Is.False, "A relic that never fell is not a drop.");
            Assert.That(RelicCourtesy.BotYields(false, true, 10_000, 29_999), Is.True);
            Assert.That(RelicCourtesy.BotYields(false, true, 10_000, 30_000), Is.False);
        });
    }

    [Test]
    public void RealPlayer_PicksUpRelicDroppedByBot()
    {
        // A GamePlayer is not an IGamePlayer: the pickup refused every real player as "not-a-player", silently, since 1.2.
        var relic = NewRelic<Relic>();
        var bot = NewBot(eRealm.Albion);
        Assert.That(relic.TryPickup(bot), Is.True);
        bot.Alive = false;
        Die(bot);
        var player = NewPlayer(eRealm.Albion, 1100);
        Assert.That(relic.TryPickup(player, out string refusal), Is.True, $"refused: {refusal}");
        Assert.Multiple(() =>
        {
            Assert.That(relic.CurrentCarrier, Is.SameAs(player));
            Assert.That(player.Inventory.AllItems, Does.Contain(ItemOf(relic)));
            Assert.That(relic.CarrierTimer?.Owner, Is.SameAs(player));
        });
        var otherRelic = NewRelic<Relic>();
        Assert.That(otherRelic.TryPickup(player, out refusal), Is.False);
        Assert.That(refusal, Is.EqualTo("carrying-another"));
        Assert.That(player.Messages, Does.Contain("You are already carrying a relic."), "A player is told why.");
        player.X = 1100;
        Assert.That(relic.RelicPadTakesOver(HomePadOf(eRealm.Albion), false), Is.True, "The player caps it at the home shrine.");
        Assert.That(player.Inventory.AllItems, Does.Not.Contain(ItemOf(relic)));
    }

    [Test]
    public void HandoverRefusalRows_OnePerPlayerPerFiveSeconds_AndNoSecondLine()
    {
        // #862 review: an enemy clicking a carrier over and over writes one row per player per 5 s, not one per click.
        Assert.Multiple(() =>
        {
            Assert.That(RelicCourtesy.RefusalLogDue("Clicker", 10_000), Is.True);
            Assert.That(RelicCourtesy.RefusalLogDue("Clicker", 10_500), Is.False);
            Assert.That(RelicCourtesy.RefusalLogDue("Other", 10_500), Is.True, "per player");
            Assert.That(RelicCourtesy.RefusalLogDue("Clicker", 10_000 + RelicCourtesy.RefusalLogMilliseconds - 1), Is.False);
            Assert.That(RelicCourtesy.RefusalLogDue("Clicker", 10_000 + RelicCourtesy.RefusalLogMilliseconds), Is.True);
            // A pickup that refused inside the handover already told the player: the handover's own text is not added.
            Assert.That(RelicCourtesy.PickupToldThePlayer("backpack-full"), Is.True);
            Assert.That(RelicCourtesy.PickupToldThePlayer("carrying-another"), Is.True);
            Assert.That(RelicCourtesy.PickupToldThePlayer("not-in-world"), Is.False, "the pickup says nothing for this one");
            Assert.That(RelicCourtesy.PickupToldThePlayer("error"), Is.False);
            Assert.That(RelicCourtesy.PickupToldThePlayer("other-realm"), Is.False, "the handover's own check");
        });

        // The wiring in GameRelic.HandOver (a refusal inside the pickup is reachable only in a rare race, so it is pinned in
        // the source): the pickup's refusal sets told, the handover's text is sent only without it, and the row is throttled.
        string dir = TestContext.CurrentContext.TestDirectory;
        while (dir != null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir, "source", "server", "GameServer")))
            dir = System.IO.Path.GetDirectoryName(dir);
        Assert.That(dir, Is.Not.Null);
        string source = System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "source", "server", "GameServer", "keeps", "Relics",
            "GameRelic.cs"));
        int handOver = source.IndexOf("public bool HandOver(", StringComparison.Ordinal);
        Assert.That(handOver, Is.GreaterThan(0));
        int pickup = source.IndexOf("if (!PickupCore(to, out refusal, handover: true))", handOver, StringComparison.Ordinal);
        int told = source.IndexOf("told = RelicCourtesy.PickupToldThePlayer(refusal);", handOver, StringComparison.Ordinal);
        int gate = source.IndexOf("if (!told)", handOver, StringComparison.Ordinal);
        int text = source.IndexOf("RelicCourtesy.RefusalText(refusal, from, this)", handOver, StringComparison.Ordinal);
        int row = source.IndexOf("RelicCourtesy.RefusalLogDue(to.Name, GameLoop.GameLoopTime)", handOver, StringComparison.Ordinal);
        int refusedRow = source.IndexOf("RELIC_HANDOVER_REFUSED", handOver, StringComparison.Ordinal);
        Assert.Multiple(() =>
        {
            Assert.That(told, Is.GreaterThan(pickup).And.GreaterThan(0), "told comes from the handover's own pickup");
            Assert.That(gate, Is.GreaterThan(told), "the text is gated on told");
            Assert.That(text, Is.GreaterThan(gate), "the handover's text comes right under the gate");
            Assert.That(source.Substring(gate, text - gate).Count(c => c == ';'), Is.Zero, "nothing between the gate and the text");
            Assert.That(row, Is.GreaterThan(text).And.LessThan(refusedRow), "the refused row is throttled per player");
        });
    }
}
