using System;
using System.Linq;
using System.Numerics;
using DOL.AI.Brain;
using DOL.Database;
using DOL.GS.Scripts;

namespace DOL.GS;

/// <summary>Bot passengers on the existing Old Frontiers porter's cast cycle.</summary>
public static class AutonomousFrontierTransport
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<OFTeleporter, byte> Porters = new();
    public static void Register(OFTeleporter porter) => Porters[porter] = 0;
    public static void Unregister(OFTeleporter porter) => Porters.TryRemove(porter, out _);
    public static OFTeleporter NearestPorter(GameBot bot) => Porters.Keys
        .Where(p => p.ObjectState == GameObject.eObjectState.Active && p.CurrentRegion == bot.CurrentRegion && p.Realm == bot.Realm)
        .OrderBy(bot.GetDistanceTo).FirstOrDefault();

    public static GameBot[] BoardingParty(GameBot bot, Passage passage) =>
        HasCommittedSiegePassage(bot, passage) || passage.Medallion == "home_necklace" &&
        AutonomousObjectiveAssignments.Parse(bot.PersistentRecord?.ObjectiveKind) != eAutonomousObjectiveKind.RvR
            ? [bot] // Initial PvE meetups can have members returning from different frontiers.
            : bot.Group?.GetMembersInTheGroup().OfType<GameBot>().ToArray() ?? [bot];

    /// <summary>How far from its porter a medallion merchant is looked for.</summary>
    public const int MedallionMerchantRadius = 3000;

    /// <summary>The merchant beside <paramref name="porter"/> that sells <paramref name="medallion"/> to the realm, or null.</summary>
    public static GameMerchant MedallionMerchantNear(OFTeleporter porter, eRealm realm, string medallion) =>
        porter?.GetNPCsInRadius(MedallionMerchantRadius).OfType<GameMerchant>()
            .Where(npc => (npc.Realm == realm || npc.Realm == eRealm.None) &&
                          npc.TradeItems?.GetAllItems().Values.OfType<DbItemTemplate>().Any(item => item.Id_nb == medallion) == true)
            .OrderBy(porter.GetDistanceTo).FirstOrDefault();

    /// <summary>
    /// The porter a bot heads for: the nearest one whose medallion merchant stands beside it, else the nearest one. A realm
    /// has porters at more places than it sells frontier medallions, and the nearest porter by straight distance could have
    /// no merchant beside it: a bot without the ticket then stood "Waiting for a frontier teleporter" until the watchdog moved
    /// it on (#418). A bot that holds the ticket picks the same porter, so a warband with and without tickets meets at one
    /// circle. Pure: <paramref name="sellsTicket"/> is asked in distance order and only until one answers yes.
    /// </summary>
    public static T ChoosePorter<T>(System.Collections.Generic.IEnumerable<(T Porter, double Distance)> candidates,
        Func<T, bool> sellsTicket) where T : class
    {
        var ordered = candidates.Where(c => c.Porter != null).OrderBy(c => c.Distance).Select(c => c.Porter).ToList();
        if (ordered.Count == 0) return null;
        foreach (T porter in ordered)
            if (sellsTicket(porter)) return porter;
        return ordered[0];
    }

    /// <summary>The porter <see cref="ChoosePorter{T}"/> picks for this bot and passage.</summary>
    public static OFTeleporter PorterFor(GameBot bot, Passage passage) =>
        ChoosePorter(Porters.Keys
                .Where(p => p.ObjectState == GameObject.eObjectState.Active && p.CurrentRegion == bot.CurrentRegion && p.Realm == bot.Realm)
                .Select(p => (p, (double)bot.GetDistanceTo(p))),
            porter => MedallionMerchantNear(porter, bot.Realm, passage.Medallion) != null);

    private sealed class BoardingBatch
    {
        public bool Active;
        public FrontierBoardingQueue<GameBot> Waiting = new();
        public System.Collections.Generic.HashSet<GameBot> Handled = new();
        public ECSGameTimer Timer;
        public long OpenUntil;
        public long LastCeremony;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OFTeleporter, BoardingBatch> Batches = new();
    public const string RequestKey = "RvrFrontierPassage";
    public const int BoardingRadius = 500;
    public const int SlicePassengerLimit = 8;
    public const int SliceMilliseconds = 3;
    public const int SliceIntervalMilliseconds = 50;
    public const int BoardingWindowMilliseconds = 30_000;
    public const long WarbandWaitMilliseconds = 60_000;
    private const string BlockedSinceKey = "RvrFrontierBlockedSince";
    /// <summary>When this bot's warband last held it (#1003 part 3): a hold not renewed within
    /// <see cref="WarbandHoldGapMilliseconds"/> is over.</summary>
    private const string BlockedLastKey = "RvrFrontierBlockedLast";

    /// <summary>
    /// #1003 part 3 (rc.5, e3e9016: <c>heldForWarband=11010s</c>, Ogg): the hold's stamp was removed only on a departure, so
    /// a bot held once that then left the porter without boarding kept it, and a later visit read hours of "hold" (and its
    /// warband's 60-s wait was skipped at once). A hold renewed within this long is one hold; after it a new one starts.
    /// The gap is one and a half of the porters' ceremony interval (<c>of_teleport_interval</c>, 120 s by default: 180 s), so
    /// a held bot, seen again at every ceremony, renews its hold before the gap ends at any interval; a fixed gap shorter
    /// than the interval would restart the hold at every ceremony and its partial departure would never come.
    /// </summary>
    public static long WarbandHoldGap(int teleportIntervalSeconds) => Math.Max(1, teleportIntervalSeconds) * 1_500L;

    /// <summary><see cref="WarbandHoldGap"/> for the server's <c>of_teleport_interval</c>.</summary>
    public static long WarbandHoldGapMilliseconds => WarbandHoldGap(ServerProperties.Properties.OF_REPORT_INTERVAL);

    /// <summary>When the warband hold seen at <paramref name="now"/> started (pure): the old start while the hold was renewed
    /// within <paramref name="gap"/>, else now.</summary>
    public static long HoldSince(long since, long lastHeld, long now, long gap) =>
        since > 0 && lastHeld > 0 && now >= lastHeld && now - lastHeld <= gap ? since : now;

    /// <summary>The seconds of the current warband hold (pure): 0 with none, or when it was not renewed within
    /// <paramref name="gap"/>.</summary>
    public static long HeldSeconds(long since, long lastHeld, long now, long gap) =>
        since <= 0 || lastHeld <= 0 || now < lastHeld || now - lastHeld > gap ? 0 : Math.Max(0, now - since) / 1000;

    /// <summary>
    /// #1003 part 2 (pure): a bot inside a dungeon (outside the three frontier regions) with no route to its frontier leaves
    /// the dungeon first instead of waiting for a porter there. rc.5: 27 RVR_FRONTIER_WAIT_LONG from Krondon (region 61),
    /// <c>declined:outside-the-frontiers-or-relic porter=none</c>, 300 s and more; no porter ever comes to a dungeon.
    /// </summary>
    public static bool LeavesDungeonFirst(ushort currentRegion, bool inDungeon) =>
        inDungeon && currentRegion is not (1 or 100 or 200);

    /// <summary>
    /// A wait at a porter longer than this is logged (RVR_FRONTIER_WAIT_LONG, #418), and again each time this much more has
    /// passed. The slowest wait that works is about four minutes (a bot reaching the circle just after a boarding window,
    /// then a warband held for its minute: a departure at the third ceremony, 120 s apart by default), so a bot still there
    /// after five should have left, and it is named twice before the 15-minute watchdog moves it.
    /// </summary>
    public const long LongWaitMilliseconds = 300_000;
    /// <summary>A gap of more than this between two porter-wait turns starts a new wait.</summary>
    public const long WaitGapMilliseconds = 30_000;

    public static bool WaitContinues(long lastNote, long now) => lastNote > 0 && now >= lastNote && now - lastNote <= WaitGapMilliseconds;

    public static bool LongWaitReportDue(long waitSince, long lastReport, long now) =>
        waitSince > 0 && now - waitSince >= LongWaitMilliseconds && (lastReport == 0 || now - lastReport >= LongWaitMilliseconds);

    public static bool PartialDepartureDue(long blockedSince, long now) =>
        blockedSince > 0 && now - blockedSince >= WarbandWaitMilliseconds;
    /// <summary>
    /// A full backpack at the medallion merchant keeps the bot there only while a sale actually made room.
    /// With nothing sellable it used to hold "Making room for frontier medallion" every turn until the
    /// fifteen-minute watchdog sent it to its capital.
    /// </summary>
    public static bool KeepWaitingForMedallionRoom(bool backpackFull, bool soldTrash) => backpackFull && soldTrash;

    /// <summary>How long a bot with a full bag and nothing to sell stays away from the medallion merchant.</summary>
    public const long MedallionNoRoomBackoffMilliseconds = 5 * 60_000;

    public static bool SliceFull(int processed, double elapsedMilliseconds) =>
        processed >= SlicePassengerLimit || elapsedMilliseconds >= SliceMilliseconds;

    public static Vector3 WaitingOffset(long botId, int attempt = 0)
    {
        // Stable per character, not per warband: no shared endpoint at the NPC.
        ulong seed = unchecked((ulong)botId * 11400714819323198485UL);
        double angle = ((seed >> 16) % 65536) * (Math.PI * 2 / 65536) + attempt * 2.399963229728653;
        float radius = WaitingRingInner + (float)(seed % (WaitingRingOuter - WaitingRingInner + 1));
        return new((float)Math.Cos(angle) * radius, (float)Math.Sin(angle) * radius, 0);
    }

    /// <summary>The waiting ring's inner radius (2D): clear of the porter itself, so no shared endpoint at the NPC.</summary>
    public const int WaitingRingInner = 220;
    /// <summary>The waiting ring's outer radius (2D) before the floor snap (#418: was 410).</summary>
    public const int WaitingRingOuter = 350;

    /// <summary>
    /// How far a walk can end from its waiting spot and still count as there: <c>IsRouteDestinationReached</c> stops a bot
    /// within 48 units in 2D and 96 in height of it (sqrt(48^2 + 96^2) is about 107), so a spot must leave this much of the boarding
    /// circle to spare (#418).
    /// </summary>
    public const int WaitingSpotArrivalSlack = 110;

    /// <summary>
    /// The farthest a waiting spot may be from its porter, in 3D (#418). It was 450: a bot stopped by the arrival rule up to
    /// ~107 units off a spot 450 out could stand past the 500-unit boarding circle, "Boarding frontier teleporter" with
    /// notReady=outside-circle until the 15-minute watchdog (rc.3: 34 of 57 long waits).
    /// </summary>
    public const int WaitingSpotMaxDistance = BoardingRadius - WaitingSpotArrivalSlack;

    /// <summary>Whether a floor point is a waiting spot for a porter at <paramref name="center"/>: inside the circle with
    /// the arrival slack to spare, and at least 200 units clear of the porter in 2D. Pure.</summary>
    public static bool WaitingSpotFits(Vector3 center, Vector3 floor) =>
        Vector3.Distance(center, floor) <= WaitingSpotMaxDistance &&
        Vector2.Distance(new(center.X, center.Y), new(floor.X, floor.Y)) >= 200;

    /// <summary>Within this distance of its porter a bot is at the porter: a wait outside the circle starts to count.</summary>
    public const int WaitingApproachRadius = 1000;
    /// <summary>A bot this long at its porter and still outside the boarding circle gives its waiting spot up (#418).</summary>
    public const long OutsideCircleGiveUpMilliseconds = 30_000;

    /// <summary>
    /// #1003 part 1: whether a boarding turn counts as a wait at the porter (RVR_FRONTIER_WAIT_LONG's clock). Only within
    /// <see cref="WaitingApproachRadius"/> of it; a bot farther out with its ticket is still walking to its waiting spot,
    /// and that walk is not a wait (the watchdog sees a stalled walk). rc.5 (e3e9016): 31 boarding rows with porterDist
    /// 4,535 to 253,097 (median 50,628), none within 2,000. Pure.
    /// </summary>
    public static bool CountsAsPorterWait(int porterDistance) => porterDistance >= 0 && porterDistance <= WaitingApproachRadius;
    /// <summary>Waiting spots on the ring a bot tries before it waits on the floor beside the porter itself (#418).</summary>
    public const int WaitingSpotTries = 3;

    /// <summary>
    /// Whether a bot at its porter gives its waiting spot up (#418): it is not inside the boarding circle, and it either
    /// stands at the spot (the spot is outside the circle) or has been at the porter, outside the circle, for
    /// <see cref="OutsideCircleGiveUpMilliseconds"/> (the spot can't be reached). Pure.
    /// </summary>
    public static bool GiveUpWaitingSpot(bool insideCircle, bool atSpot, long outsideSince, long now) =>
        !insideCircle && (atSpot || outsideSince > 0 && now - outsideSince >= OutsideCircleGiveUpMilliseconds);

    public static bool TryWaitingPoint(GameBot bot, OFTeleporter porter, out Vector3 point)
        => TryWaitingPoint(bot, porter, 0, out point, out _);

    public static bool TryWaitingPoint(GameBot bot, OFTeleporter porter, int firstAttempt, out Vector3 point, out int attemptUsed)
        => TryWaitingPoint(PathfindingProvider.Instance, porter.CurrentZone, new(porter.X, porter.Y, porter.Z),
            bot.Realm, bot.DatabaseID, firstAttempt, out point, out attemptUsed);

    public static bool TryWaitingPoint(IPathfindingMgr nav, Zone zone, Vector3 center, eRealm realm, long botId, out Vector3 point)
        => TryWaitingPoint(nav, zone, center, realm, botId, 0, out point, out _);

    /// <summary>
    /// A waiting spot on the ring around a porter, trying eight angles from <paramref name="firstAttempt"/> on (a bot that
    /// gave a spot up asks again from the attempt after it). <paramref name="attemptUsed"/> is the attempt that gave the spot.
    /// </summary>
    public static bool TryWaitingPoint(IPathfindingMgr nav, Zone zone, Vector3 center, eRealm realm, long botId,
        int firstAttempt, out Vector3 point, out int attemptUsed)
    {
        point = default;
        attemptUsed = -1;
        if (zone == null || !nav.IsAvailable || !nav.HasNavmesh(zone)) return false;
        return FirstFittingAttempt(firstAttempt, attempt =>
        {
            Vector3? floor = nav.GetClosestPoint(zone, center + WaitingOffset(botId, attempt), 32, 32, 96, nav.DefaultFilters);
            return floor.HasValue && WaitingSpotFits(center, floor.Value) &&
                   AutonomousRealmBoundary.Allows(realm, zone.ZoneRegion.ID, zone.ID) &&
                   AutonomousZoneItinerary.HasCompleteCorridor(nav, zone, center, floor.Value) ? floor : null;
        }, out point, out attemptUsed);
    }

    /// <summary>
    /// The ring search's attempt loop (#418 review): eight attempts from <paramref name="firstAttempt"/> (at least 0), the
    /// first whose <paramref name="candidate"/> gives a spot wins, and <paramref name="attemptUsed"/> is <b>that</b> attempt,
    /// not the first asked, so the next search (from attemptUsed + 1) never hands the same spot back. Pure.
    /// </summary>
    public static bool FirstFittingAttempt(int firstAttempt, Func<int, Vector3?> candidate, out Vector3 point, out int attemptUsed)
    {
        point = default;
        attemptUsed = -1;
        int first = Math.Max(0, firstAttempt);
        for (int attempt = first; attempt < first + 8; attempt++)
        {
            if (candidate(attempt) is not Vector3 spot) continue;
            point = spot;
            attemptUsed = attempt;
            return true;
        }
        return false;
    }

    /// <summary>The small ring beside the porter for the last-resort spot (2D): clear of the porter's model, well inside the circle.</summary>
    public const int FloorRingInner = 60;
    public const int FloorRingOuter = 180;

    /// <summary>
    /// A bot's offset on the small ring beside the porter, stable per character like <see cref="WaitingOffset"/> (so bots
    /// that fall back don't stack on one point at the NPC, which made the porter hard to click). Pure.
    /// </summary>
    public static Vector3 FloorOffset(long botId, int attempt = 0)
    {
        ulong seed = unchecked((ulong)botId * 0x9E3779B97F4A7C15UL + 0x632BE59BD9B4E019UL);
        double angle = ((seed >> 20) % 65536) * (Math.PI * 2 / 65536) + attempt * 2.399963229728653;
        float radius = FloorRingInner + (float)(seed % (FloorRingOuter - FloorRingInner + 1));
        return new((float)Math.Cos(angle) * radius, (float)Math.Sin(angle) * radius, 0);
    }

    /// <summary>Whether a floor point is a last-resort spot beside a porter at <paramref name="center"/>: within
    /// <see cref="WaitingSpotMaxDistance"/> in 3D and at least <see cref="FloorRingInner"/> - 32 clear in 2D. Pure.</summary>
    public static bool FloorSpotFits(Vector3 center, Vector3 floor) =>
        Vector3.Distance(center, floor) <= WaitingSpotMaxDistance &&
        Vector2.Distance(new(center.X, center.Y), new(floor.X, floor.Y)) >= FloorRingInner - 32;

    /// <summary>
    /// The last resort for a bot that could not wait inside the circle from the ring (#418): its own spot on a small ring
    /// beside the porter (<see cref="FloorOffset"/>, 60-180 across), with the same corridor check as the ring spots, so a
    /// spot on ground under a raised dais or on a navmesh island is refused.
    /// </summary>
    public static bool TryPorterFloor(IPathfindingMgr nav, Zone zone, Vector3 center, eRealm realm, long botId, out Vector3 point)
    {
        point = default;
        if (zone == null || !nav.IsAvailable || !nav.HasNavmesh(zone) ||
            !AutonomousRealmBoundary.Allows(realm, zone.ZoneRegion.ID, zone.ID)) return false;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            Vector3? floor = nav.GetClosestPoint(zone, center + FloorOffset(botId, attempt), 32, 32, 96, nav.DefaultFilters);
            if (!floor.HasValue || !FloorSpotFits(center, floor.Value) ||
                !AutonomousZoneItinerary.HasCompleteCorridor(nav, zone, center, floor.Value)) continue;
            point = floor.Value;
            return true;
        }
        return false;
    }

    public sealed record Passage(ushort Region, string Medallion, GameLocation Location);
    public sealed record Request(OFTeleporter Porter, Passage Passage, string ForceId);

    private static AutonomousRvrEventLayer.Plan ActiveSiegePlan(GameBot bot)
    {
        if (bot?.IsAutonomousWorldBot != true || BotDutyLeases.IsSpokenForByPlayer(bot) || bot.IsTemporaryGroupHelper ||
            !AutonomousObjectiveAssignments.Is(bot, eAutonomousObjectiveKind.RvR)) return null;
        string force = bot.TempProperties.GetProperty<string>("RvrEventForce") ?? $"rvr-{bot.DatabaseID}";
        return AutonomousRvrEventLayer.KeepPlan(force, bot.Realm, GameLoop.GameLoopTime);
    }

    public static bool PassageMatchesSiege(GameBot bot, Passage passage)
    {
        var plan=ActiveSiegePlan(bot);
        return plan==null || plan.RegionId==passage?.Region;
    }
    public static bool HasCommittedSiegePassage(GameBot bot, Passage passage) =>
        ActiveSiegePlan(bot) is { } plan && plan.RegionId==passage?.Region;
    public static bool HasDefenderPriority(GameBot bot, Passage passage) =>
        ActiveSiegePlan(bot) is { Intent: AutonomousRvrEventLayer.Intent.DefendEvent } plan && plan.RegionId==passage?.Region;

    // These are the existing OFTeleporter destinations, shared with its player
    // callback. The two invading realms arrive at different native portal keeps.
    public static Passage Destination(eRealm realm, ushort region) => (realm, region) switch
    {
        (eRealm.Albion, 100) => new(100,"odin_necklace",new("Odin Alb",100,596364,631509,5971)),
        (eRealm.Albion, 200) => new(200,"emain_necklace",new("Emain Alb",200,475835,343661,4080)),
        (eRealm.Midgard, 1) => new(1,"hadrian_necklace",new("Hadrian Mid",1,655200,293217,4879)),
        (eRealm.Midgard, 200) => new(200,"emain_necklace",new("Emain Mid",200,474107,295199,3871)),
        (eRealm.Hibernia, 1) => new(1,"hadrian_necklace",new("Hadrian Hib",1,605743,293676,4839)),
        (eRealm.Hibernia, 100) => new(100,"odin_necklace",new("Odin Hib",100,596055,581400,6031)),
        (eRealm.Albion, 1) => new(1,"home_necklace",new("Home Alb",1,584285,477200,2600)),
        (eRealm.Midgard, 100) => new(100,"home_necklace",new("Home Mid",100,766811,669605,5736)),
        (eRealm.Hibernia, 200) => new(200,"home_necklace",new("Home Hib",200,334386,420071,5184)),
        _ => null,
    };

    /// <summary>A realm's own frontier region (Albion 1, Midgard 100, Hibernia 200), 0 for none.</summary>
    public static ushort HomeFrontier(eRealm realm) => realm switch
    {
        eRealm.Albion => 1,
        eRealm.Midgard => 100,
        eRealm.Hibernia => 200,
        _ => 0,
    };

    /// <summary>
    /// Whether a bot in <paramref name="currentRegion"/> must reach its own frontier before it can ride a porter to
    /// <paramref name="destinationRegion"/>: it stands outside the three frontier regions (a capital, a dungeon) and the
    /// destination is another realm's frontier. Pure.
    /// </summary>
    public static bool NeedsHomeFrontierFirst(ushort currentRegion, ushort destinationRegion, ushort homeFrontier) =>
        homeFrontier != 0 && currentRegion is not (1 or 100 or 200) &&
        destinationRegion is 1 or 100 or 200 && destinationRegion != homeFrontier;

    /// <summary>The frontiers a bot standing in one of the three frontier regions can reach by its realm's porter.</summary>
    public static ushort[] PorterFrontiers(eRealm realm, ushort currentRegion) =>
        currentRegion is 1 or 100 or 200
            ? new ushort[] { 1, 100, 200 }.Where(region => region != currentRegion && Destination(realm, region) != null).ToArray()
            : [];

    public static DbInventoryItem Ticket(GameBot bot, Passage passage) => bot.Inventory.AllItems
        .FirstOrDefault(item => item.SlotPosition >= (int)eInventorySlot.FirstBackpack &&
            item.SlotPosition <= (int)eInventorySlot.LastBackpack && item.Count > 0 && item.Id_nb == passage.Medallion);

    public static bool Ready(GameBot bot, OFTeleporter porter, Request request) => NotReadyReason(bot, porter, request) == null;

    /// <summary>
    /// The first boarding check <paramref name="bot"/> fails at <paramref name="porter"/>, null when it may board. The checks
    /// and their order are <see cref="Ready"/>'s; the names are for RVR_FRONTIER_WAIT_LONG (#418).
    /// </summary>
    public static string NotReadyReason(GameBot bot, OFTeleporter porter, Request request)
    {
        if (bot is not { IsAutonomousWorldBot: true }) return "not-a-gamebot";
        if (!bot.IsAlive) return "dead";
        if (porter == null) return "no-porter";
        if (bot.Realm != porter.Realm) return "realm";
        if (BotDutyLeases.IsSpokenForByPlayer(bot)) return "player-lease";
        if (bot.IsTemporaryGroupHelper) return "group-helper";
        if (bot.IsStunned || bot.IsMezzed) return "stunned-or-mezzed";
        if (bot.ObjectState != GameObject.eObjectState.Active) return "inactive";
        if (bot.CurrentRegion != porter.CurrentRegion) return "other-region";
        if (!bot.IsWithinRadius(porter, BoardingRadius)) return "outside-circle";
        if (bot.InCombat || bot.IsAttacking || (bot.Brain as BotBrain)?.HasAggro == true) return "in-combat";
        if (GameRelic.IsPlayerCarryingRelic(bot)) return "relic";
        if (!CanBoardForObjective(bot.Realm, AutonomousObjectiveAssignments.KindFor(bot), request?.Passage))
            return $"objective-{AutonomousObjectiveAssignments.KindFor(bot)}";
        if (!PassageMatchesSiege(bot, request?.Passage)) return "siege-elsewhere";
        if (request?.Porter != porter) return "other-porter";
        if (request.ForceId != (bot.TempProperties.GetProperty<string>("RvrEventForce") ?? $"rvr-{bot.DatabaseID}")) return "force-changed";
        if (Ticket(bot, request.Passage) == null) return "no-ticket";
        return null;
    }

    /// <summary>Seconds since <paramref name="porter"/>'s last boarding call (its ceremony), -1 when none was seen.</summary>
    public static long SecondsSinceCeremony(OFTeleporter porter)
    {
        if (porter == null || !Batches.TryGetValue(porter, out var batch) || batch.LastCeremony == 0) return -1;
        return (GameLoop.GameLoopTime - batch.LastCeremony) / 1000;
    }

    /// <summary>Seconds this bot's warband has held it back at the circle (0 when not held).</summary>
    public static long SecondsHeldForWarband(GameBot bot)
    {
        if (bot == null) return 0;
        return HeldSeconds(bot.TempProperties.GetProperty<long>(BlockedSinceKey, 0L),
            bot.TempProperties.GetProperty<long>(BlockedLastKey, 0L), GameLoop.GameLoopTime, WarbandHoldGapMilliseconds);
    }

    public static bool CanBoardForObjective(eRealm realm, eAutonomousObjectiveKind objective, Passage passage)
    {
        if (passage == null) return false;
        Passage canonical = Destination(realm, passage.Region);
        if (canonical == null || canonical.Medallion != passage.Medallion) return false;
        return objective == eAutonomousObjectiveKind.RvR || passage.Medallion == "home_necklace";
    }

    public static void Depart(OFTeleporter porter)
    {
        var batch = Batches.GetOrCreateValue(porter);
        lock (batch)
        {
        batch.OpenUntil = GameLoop.GameLoopTime + BoardingWindowMilliseconds;
        batch.LastCeremony = GameLoop.GameLoopTime;
        if (batch.Waiting.OrdinaryCount == 0)
            foreach (var passenger in porter.GetNPCsInRadius(BoardingRadius).OfType<GameBot>()) batch.Waiting.Enqueue(passenger);
        if (batch.Active) return;
        // The ceremony authorizes this batch; spread actual transfers over
        // bounded slices rather than remove/add hundreds of actors at once.
        batch.Handled.Clear();
        batch.Active = true;
        batch.Timer = new ECSGameTimer(porter) { Callback = _ => ProcessBatch(porter, batch) };
        batch.Timer.Start(1);
        }
    }

    private static int ProcessBatch(OFTeleporter porter, BoardingBatch batch)
    {
        lock (batch) return ProcessBatchLocked(porter, batch);
    }

    private static int ProcessBatchLocked(OFTeleporter porter, BoardingBatch batch)
    {
        int processed = 0;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
        if (porter.ObjectState != GameObject.eObjectState.Active) { batch.Waiting.Clear(); batch.OpenUntil = 0; }
        else if (batch.Waiting.Count == 0 && GameLoop.GameLoopTime < batch.OpenUntil)
        {
            batch.Handled.Clear();
            foreach (var passenger in porter.GetNPCsInRadius(BoardingRadius).OfType<GameBot>()) batch.Waiting.Enqueue(passenger);
        }
        int examined = 0;
        while (examined < 64 && System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds < SliceMilliseconds &&
            batch.Waiting.TryDequeue(out var bot, out bool priority))
        {
            examined++;
            if (batch.Handled.Contains(bot)) continue;
            var request = bot.TempProperties.GetProperty<Request>(RequestKey);
            if (priority && !HasDefenderPriority(bot, request?.Passage)) continue;
            if (!Ready(bot,porter,request)) continue;
            var group = BoardingParty(bot, request.Passage);
            bool MemberReady(GameBot member) => member.CurrentRegionID == request.Passage.Region ||
                member.TempProperties.GetProperty<Request>(RequestKey) is Request memberRequest &&
                memberRequest.Passage.Region == request.Passage.Region && Ready(member, porter, memberRequest);
            if (!group.All(MemberReady))
            {
                long now = GameLoop.GameLoopTime;
                // #1003 part 3: a hold not renewed within the gap is over; this one starts now.
                long since = HoldSince(bot.TempProperties.GetProperty<long>(BlockedSinceKey, 0L),
                    bot.TempProperties.GetProperty<long>(BlockedLastKey, 0L), now, WarbandHoldGapMilliseconds);
                bot.TempProperties.SetProperty(BlockedSinceKey, since);
                bot.TempProperties.SetProperty(BlockedLastKey, now);
                if (!PartialDepartureDue(since, now)) continue;
                group = group.Where(MemberReady).ToArray();
            }
            int departed=0;
            for (int index = 0; index < group.Length; index++)
            {
                // A warband is checked together but even its transfers can be
                // split across ticks; one costly transfer cannot trigger seven more.
                if (SliceFull(processed, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds))
                {
                    foreach (var pending in group.Skip(index))
                        if(priority)batch.Waiting.EnqueuePriority(pending);else batch.Waiting.Enqueue(pending);
                    break;
                }
                var member = group[index];
                batch.Handled.Add(member);
                if(member.CurrentRegionID==request.Passage.Region) continue;
                processed++;
                var ticket = Ticket(member,request.Passage);
                member.StopMovingOnPath(); member.StopMoving();
                // #522: a stealther comes out of stealth to use the porter, as a player must talk to it.
                if (member.IsStealthed) member.Stealth(false);
                if (!member.MoveTo(request.Passage.Location)) continue;
                departed++;
                member.Inventory.RemoveItem(ticket);
                member.TempProperties.RemoveProperty(RequestKey);
                member.TempProperties.RemoveProperty(BlockedSinceKey);
                member.TempProperties.RemoveProperty(BlockedLastKey);
                member.ForcePathReplot();
                AutonomousBotEconomy.MarkInventoryChanged(member);
                AutonomousStuckWatchdog.MarkProgress(member,eAutonomousProgressKind.Movement);
                AutonomousBotStatusPersistence.Queue(member,true);
            }
            var log=DOL.Logging.LoggerManager.Create(typeof(AutonomousFrontierTransport));
            if(departed>0 && log.IsInfoEnabled) log.Info($"RVR_FRONTIER_DEPARTURE force={request.ForceId} count={departed} porter=\"{porter.Name}\" destination=\"{request.Passage.Location.Name}\" region={request.Passage.Region}");
            if (SliceFull(processed, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds)) break;
        }
        }
        catch (Exception error)
        {
            DOL.Logging.LoggerManager.Create(typeof(AutonomousFrontierTransport)).Error("Frontier boarding slice failed; unprocessed passengers retained", error);
        }
        if (batch.Waiting.Count > 0) return SliceIntervalMilliseconds;
        if (GameLoop.GameLoopTime < batch.OpenUntil) return 2000;
        batch.Handled.Clear();
        lock (batch) { batch.Active = false; batch.Timer = null; }
        return 0;
    }

    public static bool WakeBoardingPorter(GameBot bot, Request request)
    {
        if (request?.Porter == null || !Ready(bot, request.Porter, request)) return false;
        if (HasDefenderPriority(bot, request.Passage))
        {
            var batch = Batches.GetOrCreateValue(request.Porter);
            lock (batch)
            {
                bool wasEmpty=batch.Waiting.Count==0;
                batch.Waiting.EnqueuePriority(bot);
                if (!batch.Active)
                {
                    batch.Handled.Clear();
                    batch.Active = true;
                    batch.Timer = new ECSGameTimer(request.Porter) { Callback = _ => ProcessBatch(request.Porter, batch) };
                    batch.Timer.Start(1);
                }
                else if(wasEmpty) batch.Timer.Start(1); // wake a two-second ordinary boarding scan
            }
            return true;
        }
        // Friendly service NPCs are not eligible for the hostile-mob wake scan.
        // Wake the actual pad only; retain its native brain, spell and schedule.
        request.Porter.OnAutonomousBotNearby();
        return true;
    }
}
