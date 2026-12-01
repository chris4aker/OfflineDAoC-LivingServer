using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.Database;
using DOL.Events;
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

    [SetUp]
    public void SetUp()
    {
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

    [TearDown]
    public void TearDown()
    {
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
}
