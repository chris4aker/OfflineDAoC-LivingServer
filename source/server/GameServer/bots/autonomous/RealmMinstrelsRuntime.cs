using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using DOL.AI.Brain;
using DOL.Events;
using DOL.GS.PacketHandler;
using DOL.GS.Realm;
using DOL.Logging;

namespace DOL.GS;

/// <summary>
/// A realm performer (#1098): the Albion Minstrel, the Midgard Skald or the Hibernia Bard. A peaceful town NPC with a
/// blank brain and a lute: it never fights, groups or loots, is never a GameBot and is never saved. A player who speaks
/// to it hears a greeting from the realm's song book.
/// </summary>
public sealed class RealmPerformer : GameNPC
{
    public RealmPerformer() : base(new BlankBrain()) { }

    /// <summary>The town it sings in (its row's town=).</summary>
    public string Town { get; init; } = string.Empty;

    /// <summary>The performance under way, or null between performances.</summary>
    public MinstrelPerformance Current => Volatile.Read(ref _current);
    private MinstrelPerformance _current;

    internal int LastSong = -1;
    internal ECSGameTimer Timer;

    internal void Begin(MinstrelPerformance performance) => Volatile.Write(ref _current, performance);
    internal void End() => Volatile.Write(ref _current, null);

    public override bool AddToWorld()
    {
        var template = new GameNpcInventoryTemplate();
        template.AddNPCEquipment(eInventorySlot.Cloak, 57, Realm == eRealm.Albion ? 66 : 0);
        template.AddNPCEquipment(eInventorySlot.TwoHandWeapon, RealmMinstrels.LuteModel);
        Inventory = template.CloseTemplate();
        SwitchWeapon(eActiveWeaponSlot.TwoHanded);
        return base.AddToWorld();
    }

    public override bool Interact(GamePlayer player)
    {
        if (!base.Interact(player))
            return false;
        string[] greetings = RealmSongs.For(Realm)?.Greetings ?? [];
        if (greetings.Length > 0)
            SayTo(player, greetings[Random.Shared.Next(greetings.Length)]);
        return true;
    }
}

/// <summary>One performance: the song, whether a crowd forms, and who is listening (capped, <see cref="RealmMinstrels.Cap"/>).</summary>
public sealed class MinstrelPerformance
{
    private static long _nextId;
    private readonly Dictionary<long, GameBot> _listeners = new();

    public MinstrelPerformance(RealmSong song, bool crowd)
    {
        Id = Interlocked.Increment(ref _nextId);
        Song = song;
        Crowd = crowd;
    }

    public long Id { get; }
    public RealmSong Song { get; }
    public bool Crowd { get; }
    public int Verse { get; internal set; } = -1;
    public int Peak { get; private set; }

    public int Count
    {
        get { lock (_listeners) return _listeners.Count; }
    }

    /// <summary>Asks <see cref="RealmMinstrels.Decide"/> and, on a stop, takes a place in the crowd, both under one lock so
    /// the cap holds against bots deciding on parallel AI turns.</summary>
    public RealmMinstrels.ListenDecision TryJoin(long botId, GameBot bot, RealmMinstrels.ListenerFacts facts, double roll)
    {
        lock (_listeners)
        {
            if (_listeners.ContainsKey(botId))
                return new(true, "already");
            RealmMinstrels.ListenDecision decision = RealmMinstrels.Decide(facts, _listeners.Count, Crowd, roll);
            if (decision.Stop)
            {
                _listeners[botId] = bot;
                Peak = Math.Max(Peak, _listeners.Count);
            }
            return decision;
        }
    }

    public bool Has(long botId)
    {
        lock (_listeners) return _listeners.ContainsKey(botId);
    }

    public bool Leave(long botId)
    {
        lock (_listeners) return _listeners.Remove(botId);
    }

    public KeyValuePair<long, GameBot>[] Snapshot()
    {
        lock (_listeners) return _listeners.ToArray();
    }
}

/// <summary>
/// Places the realm performers at start-up and runs their performances (#1098). Always on, with no switch (14B). The
/// placement rules are RealmMinstrels.ChooseTowns; the town list and the spot come from the controller's town code
/// (AutonomousWorldBotController.Minstrels.cs).
/// Rows (logs only), so a PC log shows it working:
/// <c>MINSTREL_PLACED realm= town= source= score= spots= region= x= y= z=</c>,
/// <c>MINSTREL_PERFORMANCE realm= town= song= verses= crowd= cap= audience=</c>,
/// <c>MINSTREL_PERFORMANCE_END realm= town= song= listeners= peak=</c> and
/// <c>MINSTREL_LISTENER event= botId= realm= town= song= reason= seconds= listeners=</c>.
/// </summary>
public static class RealmMinstrelsRuntime
{
    private static readonly Logger Log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);
    private static RealmPerformer[] _performers = [];
    private static Timer _placeTimer;

    /// <summary>How long after start-up the performers are placed (the world, the navmeshes and the binds are loaded).</summary>
    public const int PlaceDelayMs = 20_000;

    public static IReadOnlyList<RealmPerformer> Performers => Volatile.Read(ref _performers);

    [GameServerStartedEvent]
    public static void OnServerStarted(DOLEvent e, object sender, EventArgs args)
    {
        _placeTimer?.Dispose();
        _placeTimer = new Timer(_ =>
        {
            try
            {
                Place();
            }
            catch (Exception exception)
            {
                Log.Warn("Realm minstrels: placement failed", exception);
            }
        }, null, PlaceDelayMs, Timeout.Infinite);
    }

    [GameServerStoppedEvent]
    public static void OnServerStopped(DOLEvent e, object sender, EventArgs args)
    {
        _placeTimer?.Dispose();
        _placeTimer = null;
        foreach (RealmPerformer performer in Interlocked.Exchange(ref _performers, []))
        {
            try
            {
                performer.Timer?.Stop();
                performer.Delete();
            }
            catch (Exception)
            {
                // Shutting down: nothing to keep.
            }
        }
    }

    /// <summary>The saved gamebots' positions and binds (RealmMinstrels.SavedSpot): where bots spend their time.</summary>
    private static List<RealmMinstrels.SavedSpot> SavedSpots()
    {
        var spots = new List<RealmMinstrels.SavedSpot>();
        foreach (OfflineWorldBotRecord record in GameServer.Database.SelectAllObjects<OfflineWorldBotRecord>())
        {
            if (record == null || record.IsRetired)
                continue;
            var realm = (eRealm)record.Realm;
            if (record.RegionId > 0)
                spots.Add(new(realm, (ushort)record.RegionId, record.X, record.Y, false));
            if (record.BindRegionId > 0)
                spots.Add(new(realm, (ushort)record.BindRegionId, record.BindX, record.BindY, true));
        }
        return spots;
    }

    private static void Place()
    {
        if (Performers.Count > 0)
            return;
        List<AutonomousWorldBotController.MinstrelTown> towns = AutonomousWorldBotController.MinstrelTowns();
        List<RealmMinstrels.SavedSpot> spots = SavedSpots();
        RealmMinstrels.TownCandidate[] candidates = towns.Select(town => town.Candidate).ToArray();
        var placed = new List<RealmPerformer>();
        foreach (eRealm realm in new[] { eRealm.Albion, eRealm.Midgard, eRealm.Hibernia })
        {
            List<RealmMinstrels.TownPick> picks = RealmMinstrels.ChooseTowns(realm, candidates, spots);
            string[] names = RealmMinstrels.Names[realm];
            for (int i = 0; i < picks.Count && i < names.Length; i++)
            {
                RealmMinstrels.TownPick pick = picks[i];
                AutonomousWorldBotController.MinstrelTown town = towns.First(t => t.Candidate == pick.Town);
                if (!AutonomousWorldBotController.TryChooseMinstrelSpot(town, out Point3D spot, out ushort heading))
                {
                    Log.Warn($"MINSTREL_UNPLACED realm={GlobalConstants.RealmToName(realm)} town=\"{pick.Town.Name}\" reason=no-spot");
                    continue;
                }
                var performer = new RealmPerformer
                {
                    Town = pick.Town.Name,
                    Name = names[i],
                    GuildName = RealmMinstrels.TitleFor(realm),
                    Realm = realm,
                    Model = (ushort)(realm switch
                    {
                        eRealm.Albion => PlayerRace.Briton,
                        eRealm.Midgard => PlayerRace.Norseman,
                        _ => PlayerRace.Celt,
                    }).GetModel(i == 1 ? eGender.Female : eGender.Male),
                    Level = 40,
                    Size = 50,
                    CurrentRegionID = town.Candidate.Region,
                    X = spot.X,
                    Y = spot.Y,
                    Z = spot.Z,
                    Heading = heading,
                    Flags = GameNPC.eFlags.PEACE,
                };
                if (!performer.AddToWorld())
                {
                    Log.Warn($"MINSTREL_UNPLACED realm={GlobalConstants.RealmToName(realm)} town=\"{pick.Town.Name}\" reason=add-failed");
                    continue;
                }
                int first = RealmMinstrels.FirstGapMs(Random.Shared.NextDouble());
                performer.Timer = new ECSGameTimer(performer, _ => Tick(performer));
                performer.Timer.Start(first);
                placed.Add(performer);
                LivingRows.Emit($"MINSTREL_PLACED realm={GlobalConstants.RealmToName(realm)} town=\"{pick.Town.Name}\" source={pick.Source} score={pick.Score} " +
                                $"spots={spots.Count} region={town.Candidate.Region} x={spot.X} y={spot.Y} z={spot.Z} firstInSeconds={first / 1000}");
            }
        }
        Volatile.Write(ref _performers, placed.ToArray());
        if (RealmSongs.Problems.Count > 0)
            foreach (string problem in RealmSongs.Problems)
                Log.Warn("Realm minstrels: songs: " + problem);
    }

    /// <summary>One step of a performer's cycle: start a song, sing the next verse, or end it. Returns the next wait.</summary>
    internal static int Tick(RealmPerformer performer)
    {
        try
        {
            if (performer.ObjectState != GameObject.eObjectState.Active)
                return 0;
            RealmSongBook book = RealmSongs.For(performer.Realm);
            if (book == null || book.Songs.Length == 0)
                return RealmMinstrels.GapMaximumMs;
            MinstrelPerformance performance = performer.Current;
            if (performance == null)
            {
                int index = RealmMinstrels.NextSong(book.Songs.Length, performer.LastSong, Random.Shared.NextDouble());
                performer.LastSong = index;
                performance = new MinstrelPerformance(book.Songs[index], Random.Shared.NextDouble() < RealmMinstrels.CrowdChance);
                performer.Begin(performance);
                performer.Emote(eEmote.Bow);
                Sing(performer, book.IntroFor(performance.Song));
                int audience = RealmMinstrels.Census(performer.GetPlayersInRadius(RealmMinstrels.HearingRadius).Cast<GameObject>()
                    .Concat(performer.GetNPCsInRadius(RealmMinstrels.HearingRadius)));
                LivingRows.Emit($"MINSTREL_PERFORMANCE realm={GlobalConstants.RealmToName(performer.Realm)} town=\"{performer.Town}\" song={performance.Song.Id} " +
                                $"verses={performance.Song.Verses.Length} crowd={(performance.Crowd ? 1 : 0)} " +
                                $"cap={RealmMinstrels.Cap(performance.Crowd)} audience={audience}");
                return RealmMinstrels.VerseGapMs;
            }
            Prune(performer, performance);
            int verse = performance.Verse + 1;
            if (verse < performance.Song.Verses.Length)
            {
                performance.Verse = verse;
                performer.Emote(RealmMinstrels.VerseEmote(performer.Realm, verse, performance.Song.Verses.Length));
                Sing(performer, performance.Song.Verses[verse]);
                return RealmMinstrels.VerseGapMs;
            }
            Sing(performer, book.Outro);
            performer.Emote(eEmote.Bow);
            performer.End();
            LivingRows.Emit($"MINSTREL_PERFORMANCE_END realm={GlobalConstants.RealmToName(performer.Realm)} town=\"{performer.Town}\" song={performance.Song.Id} " +
                            $"listeners={performance.Count} peak={performance.Peak}");
            return RealmMinstrels.NextGapMs(Random.Shared.NextDouble());
        }
        catch (Exception exception)
        {
            Log.Warn("Realm minstrels: a performance step failed", exception);
            performer.End();
            return RealmMinstrels.GapMaximumMs;
        }
    }

    /// <summary>
    /// The performer's one way to speak: a town NPC's /say to the players around it (GameLiving.Say), not a bot line, so it
    /// does not go through BotSayGate (its budgets would drop verses). The one raw send of this file in
    /// tools/bot-voices/say_gate_ratchet.json.
    /// </summary>
    private static void Sing(RealmPerformer performer, string line) => performer.Say(line);

    /// <summary>Lets go of listeners a fight, a death or a walk took away (their own turn could not say so).</summary>
    private static void Prune(RealmPerformer performer, MinstrelPerformance performance)
    {
        foreach (var (id, bot) in performance.Snapshot())
        {
            string reason = bot == null || bot.ObjectState != GameObject.eObjectState.Active ? "gone"
                : !bot.IsAlive ? "dead"
                : bot.InCombat ? "fighting"
                : bot.CurrentRegionID != performer.CurrentRegionID || !bot.IsWithinRadius(performer, RealmMinstrels.LeaveRadius) ? "moved-away"
                : null;
            if (reason != null && performance.Leave(id))
                Listener("left", id, performer, performance, reason, -1);
        }
    }

    /// <summary>The performer singing nearest a bot within hearing, or null.</summary>
    public static RealmPerformer PerformingNear(GameLiving bot)
    {
        RealmPerformer best = null;
        float bestDistance = float.MaxValue;
        foreach (RealmPerformer performer in Performers)
        {
            if (performer.Current == null || performer.CurrentRegionID != bot.CurrentRegionID ||
                performer.ObjectState != GameObject.eObjectState.Active)
                continue;
            float distance = performer.GetDistanceTo(bot);
            if (distance <= RealmMinstrels.HearingRadius && distance < bestDistance)
            {
                best = performer;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>A MINSTREL_LISTENER row (stopped, left, passed). Passed rows are budgeted harder.</summary>
    public static void Listener(string kind, long botId, RealmPerformer performer, MinstrelPerformance performance, string reason, int seconds)
    {
        if (!LivingRows.Enabled || !LivingRows.Take(kind == "passed" ? "MINSTREL_LISTENER_PASSED" : "MINSTREL_LISTENER",
                kind == "passed" ? 20 : 60))
            return;
        LivingRows.Emit($"MINSTREL_LISTENER event={kind} botId={botId} realm={GlobalConstants.RealmToName(performer.Realm)} town=\"{performer.Town}\" " +
                        $"song={performance.Song.Id} reason={reason} seconds={seconds} listeners={performance.Count}");
    }
}
