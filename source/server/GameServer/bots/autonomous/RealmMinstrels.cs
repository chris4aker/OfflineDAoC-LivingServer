using System;
using System.Collections.Generic;
using System.Linq;
using DOL.GS.PacketHandler;

namespace DOL.GS;

/// <summary>
/// Realm minstrels who sing the lore (#1098; owner decisions 10A-15B, 2026-12-04). Three performer NPCs per realm, the
/// Albion Minstrel, the Midgard Skald and the Hibernia Bard: one in the capital and one in each of the two busiest
/// secondary towns. They sing the realm's legends (<see cref="RealmSongs"/>) a verse at a time, with emotes, one
/// performance every 10-15 minutes. Always on, with no switch (14B).
/// <list type="bullet">
/// <item><b>Not gamebots.</b> A performer is a <see cref="RealmPerformer"/>, a peaceful town NPC: never a GameBot, never in
/// the bot registry, the roster table or the population counts (<see cref="CountsInPopulation"/>). It never fights,
/// groups or loots.</item>
/// <item><b>Placement ("busiest" measured from where bots spend time, 11B).</b> The server keeps no per-town dwell count,
/// so the towns are chosen at start-up from saved data (<see cref="ChooseTowns"/>): each town scores
/// <see cref="PresentWeight"/> per gamebot whose saved position is inside it and <see cref="BindWeight"/> per gamebot bound
/// there. The capital always gets one; the two best-scored other towns get the others; <see cref="FallbackTowns"/> fills in
/// on a fresh world.</item>
/// <item><b>Listeners (13A).</b> A passing autonomous gamebot stops by task and personality (<see cref="Decide"/>): never
/// on an urgent task, never a companion or a bot in a player's group; idle, sociable or patient bots sometimes listen
/// for 20-90 s and then clap or cheer. At most <see cref="UsualCap"/> listeners, or <see cref="CrowdCap"/> when a crowd
/// forms. Players are never touched.</item>
/// </list>
/// These are the pure rules; RealmMinstrelsRuntime places the performers and runs the performances, and the controller's
/// listening turn (AutonomousWorldBotController.Minstrels.cs) asks <see cref="Decide"/>.
/// </summary>
public static class RealmMinstrels
{
    public const int PerformersPerRealm = 3;

    /// <summary>One performance every 10-15 minutes (12A); the first comes 1-4 minutes after placement.</summary>
    public const int GapMinimumMs = 10 * 60_000, GapMaximumMs = 15 * 60_000;
    public const int FirstMinimumMs = 60_000, FirstMaximumMs = 240_000;

    /// <summary>A verse (a few lines) every 9 seconds; the intro comes first, the outro last.</summary>
    public const int VerseGapMs = 9_000;

    /// <summary>A gamebot this close to a performance notices it.</summary>
    public const int HearingRadius = 900;

    /// <summary>A listener stands this far from the performer, and leaves past <see cref="LeaveRadius"/>.</summary>
    public const int RingMinimum = 170, RingMaximum = 320, LeaveRadius = 1_200;

    /// <summary>A listener listens this long (13A: 20-90 s).</summary>
    public const int ListenMinimumSeconds = 20, ListenMaximumSeconds = 90;

    /// <summary>At most this many listeners; when a crowd forms (<see cref="CrowdChance"/> of performances), up to
    /// <see cref="CrowdCap"/> (13A: "about 8").</summary>
    public const int UsualCap = 4, CrowdCap = 8;
    public const double CrowdChance = 0.25;

    /// <summary>Town scores: a gamebot saved inside the town, and a gamebot bound there.</summary>
    public const int PresentWeight = 2, BindWeight = 1;

    /// <summary>A town without an area circle counts this far around its centre.</summary>
    public const int DefaultTownRadius = 2_000;

    /// <summary>
    /// The towns a fresh world falls back on, in order (the start towns first, then the next towns on the leveling road;
    /// BotPlaceKnowledge.StartTown, data/chat/places.json). Matched against the live town names, case ignored.
    /// </summary>
    public static readonly IReadOnlyDictionary<eRealm, string[]> FallbackTowns = new Dictionary<eRealm, string[]>
    {
        [eRealm.Albion] = ["cotswold", "ludlow", "humberton"],
        [eRealm.Midgard] = ["mularn", "audliten", "fort atla"],
        [eRealm.Hibernia] = ["mag mell", "ardee", "tir na mbeo"],
    };

    /// <summary>"Albion Minstrel", "Midgard Skald", "Hibernia Bard" (10A): the line under the performer's name.</summary>
    public static string TitleFor(eRealm realm) => realm switch
    {
        eRealm.Albion => "Albion Minstrel",
        eRealm.Midgard => "Midgard Skald",
        eRealm.Hibernia => "Hibernia Bard",
        _ => null,
    };

    /// <summary>The performers' own names: the capital's first, then the towns'. None is a gamebot, companion or lore name
    /// (UT_RealmMinstrels checks).</summary>
    public static readonly IReadOnlyDictionary<eRealm, string[]> Names = new Dictionary<eRealm, string[]>
    {
        [eRealm.Albion] = ["Talwyn", "Merewen", "Cadogan"],
        [eRealm.Midgard] = ["Torgny", "Vigborg", "Gyrid"],
        [eRealm.Hibernia] = ["Dairine", "Mairenn", "Breasal"],
    };

    /// <summary>The lute (objects.csv 227, the model gamebot minstrels and bards carry: BotStarterInstruments).</summary>
    public const int LuteModel = 227;

    #region Population

    /// <summary>
    /// Who is part of the population: real players and gamebots, never a performer or any other town NPC. Used for the
    /// audience a performance reports (MINSTREL_PERFORMANCE audience=). The bot registry, the roster table and the
    /// population controller only ever hold GameBots, which a performer never is. Pure.
    /// </summary>
    public static bool CountsInPopulation(GameObject living) => living is GamePlayer or GameBot && living is not RealmPerformer;

    /// <summary>The people among <paramref name="near"/> (<see cref="CountsInPopulation"/>). Pure.</summary>
    public static int Census(IEnumerable<GameObject> near) => near?.Count(CountsInPopulation) ?? 0;

    #endregion

    #region Placement

    /// <summary>A town a performer may stand in: its name, realm, region, centre and radius.</summary>
    public readonly record struct TownCandidate(string Name, eRealm Realm, ushort Region, int X, int Y, int Radius, bool Capital);

    /// <summary>Where a saved gamebot is (<paramref name="Bind"/> false) or is bound (true).</summary>
    public readonly record struct SavedSpot(eRealm Realm, ushort Region, int X, int Y, bool Bind);

    /// <summary>A chosen town: why ("capital", "measured", "fallback") and its score.</summary>
    public readonly record struct TownPick(TownCandidate Town, int Score, string Source);

    /// <summary>
    /// Each non-capital town's score from the saved spots of its realm's gamebots (<see cref="PresentWeight"/> inside,
    /// <see cref="BindWeight"/> bound there). A spot counts for the nearest town whose circle holds it. Pure.
    /// </summary>
    public static Dictionary<TownCandidate, int> Scores(eRealm realm, IReadOnlyList<TownCandidate> towns, IEnumerable<SavedSpot> spots)
    {
        var scores = towns.Where(town => town.Realm == realm && !town.Capital).Distinct().ToDictionary(town => town, _ => 0);
        foreach (SavedSpot spot in spots ?? [])
        {
            if (spot.Realm != realm)
                continue;
            TownCandidate? best = null;
            double bestDistance = double.MaxValue;
            foreach (TownCandidate town in scores.Keys)
            {
                if (town.Region != spot.Region)
                    continue;
                double dx = (double)spot.X - town.X, dy = (double)spot.Y - town.Y, distance = dx * dx + dy * dy;
                double radius = town.Radius > 0 ? town.Radius : DefaultTownRadius;
                if (distance <= radius * radius && distance < bestDistance)
                {
                    best = town;
                    bestDistance = distance;
                }
            }
            if (best is TownCandidate found)
                scores[found] += spot.Bind ? BindWeight : PresentWeight;
        }
        return scores;
    }

    /// <summary>
    /// The realm's three towns (11B): its capital, then the two best-scored other towns (ties by name), then the fallback
    /// list for any place still open. Fewer when the realm has fewer towns. Pure.
    /// </summary>
    public static List<TownPick> ChooseTowns(eRealm realm, IReadOnlyList<TownCandidate> towns, IEnumerable<SavedSpot> spots)
    {
        var picks = new List<TownPick>();
        TownCandidate? capital = towns.Where(town => town.Realm == realm && town.Capital).OrderBy(town => town.Name, StringComparer.Ordinal)
            .Cast<TownCandidate?>().FirstOrDefault();
        if (capital is TownCandidate city)
            picks.Add(new TownPick(city, 0, "capital"));
        Dictionary<TownCandidate, int> scores = Scores(realm, towns, spots);
        foreach (var pair in scores.Where(pair => pair.Value > 0).OrderByDescending(pair => pair.Value)
                     .ThenBy(pair => pair.Key.Name, StringComparer.Ordinal))
        {
            if (picks.Count(pick => !pick.Town.Capital) >= PerformersPerRealm - 1)
                break;
            if (picks.All(pick => !SameTown(pick.Town, pair.Key)))
                picks.Add(new TownPick(pair.Key, pair.Value, "measured"));
        }
        foreach (string key in FallbackTowns.GetValueOrDefault(realm, []))
        {
            if (picks.Count(pick => !pick.Town.Capital) >= PerformersPerRealm - 1)
                break;
            TownCandidate? match = scores.Keys.Where(town => town.Name.Contains(key, StringComparison.OrdinalIgnoreCase) &&
                                                             picks.All(pick => !SameTown(pick.Town, town)))
                .OrderBy(town => town.Name, StringComparer.Ordinal).Cast<TownCandidate?>().FirstOrDefault();
            if (match is TownCandidate town)
                picks.Add(new TownPick(town, scores[town], "fallback"));
        }
        return picks;
    }

    private static bool SameTown(TownCandidate a, TownCandidate b) =>
        a.Region == b.Region && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

    #endregion

    #region Listening

    /// <summary>What a passing bot is doing, as plain values (the controller reads a live bot; tests build their own).</summary>
    /// <param name="IsGamebot">An autonomous gamebot. Players, companions and every other NPC are never listeners.</param>
    /// <param name="Urgent">The bot's urgent task (<see cref="UrgentTask"/>), or null.</param>
    /// <param name="Idle">On a town break or between tasks.</param>
    public readonly record struct ListenerFacts(bool IsGamebot, bool IsCompanion, bool InPlayerGroup, bool Fighting, bool Dead,
        string Urgent, bool Idle, BotPersonality Personality, bool PersonalitiesOn);

    /// <summary>Stop or not, and why ("idle", "sociable", "patient" for a stop; the refusal otherwise).</summary>
    public readonly record struct ListenDecision(bool Stop, string Reason);

    /// <summary>
    /// The urgent task that keeps a bot walking (13A: "raids, RvR musters, groups meeting up, fights, travel to a
    /// deadline"), or null. A bot in any group or a forming party follows the group; a realm force, a battleground, a
    /// realm raid's travel, a stable ride, a relic and a chat promise all have somewhere to be. So has a crafter with an
    /// order to make or a craft trip under way (review of #1099): the order's expiry and the trip's 8-minute legs run on
    /// while it stands, although the trip counts as a task break. Pure.
    /// </summary>
    public static string UrgentTask(bool inGroup, bool groupForming, bool rvrOrBattleground, bool raidTravel, bool riding,
        bool relic, bool promise, bool craft = false)
    {
        if (inGroup || groupForming) return "group";
        if (rvrOrBattleground) return "rvr";
        if (raidTravel) return "raid";
        if (relic) return "relic";
        if (riding) return "riding";
        if (promise) return "promise";
        // mutation: craft reason removed
        return null;
    }

    /// <summary>The listener cap of a performance: <see cref="CrowdCap"/> when a crowd forms, else <see cref="UsualCap"/>.</summary>
    public static int Cap(bool crowd) => crowd ? CrowdCap : UsualCap;

    /// <summary>
    /// The chance a free bot stops (13A, the personality gate): a bot on a town break or between tasks 0.55; a Socialite or
    /// a bot of sociability 7+ 0.35; a bot of patience 7+ 0.25; anyone else never. With personalities off only the idle
    /// rule holds. A crowd draws more (x1.5, at most 0.9). Pure.
    /// </summary>
    public static (double Chance, string Why) StopChance(ListenerFacts facts, bool crowd)
    {
        BotPersonalityTraits traits = facts.Personality.Traits;
        (double chance, string why) = facts.Idle ? (0.55, "idle")
            : !facts.PersonalitiesOn ? (0.0, "not-interested")
            : facts.Personality.Type == BotPersonalityType.Socialite || traits.Sociability >= 7 ? (0.35, "sociable")
            : traits.Patience >= 7 ? (0.25, "patient")
            : (0.0, "not-interested");
        return (crowd ? Math.Min(0.9, chance * 1.5) : chance, why);
    }

    /// <summary>
    /// Whether a passing bot stops to listen (13A). In order: only autonomous gamebots; never a companion or a bot in a
    /// player's group (they follow their player); never one fighting, dead or on an urgent task; never past the
    /// listener cap; then the personality gate with <paramref name="roll"/> in [0, 1). Pure.
    /// </summary>
    public static ListenDecision Decide(ListenerFacts facts, int listeners, bool crowd, double roll)
    {
        if (!facts.IsGamebot) return new(false, "not-a-gamebot");
        if (facts.IsCompanion) return new(false, "companion");
        if (facts.InPlayerGroup) return new(false, "player-group");
        if (facts.Dead) return new(false, "dead");
        if (facts.Fighting) return new(false, "fighting");
        if (facts.Urgent != null) return new(false, facts.Urgent);
        if (listeners >= Cap(crowd)) return new(false, "crowd-full");
        (double chance, string why) = StopChance(facts, crowd);
        if (chance <= 0) return new(false, why);
        return roll < chance ? new(true, why) : new(false, "walked-on");
    }

    /// <summary>How long a listener stays: 20-90 s, the patient longer (patience 0-9 shifts the roll). Pure.</summary>
    public static int ListenSeconds(BotPersonality personality, bool personalitiesOn, double roll)
    {
        double lean = personalitiesOn ? (personality.Traits.Patience - 4.5) / 18.0 : 0;
        double share = Math.Clamp(roll + lean, 0, 1);
        return ListenMinimumSeconds + (int)Math.Round(share * (ListenMaximumSeconds - ListenMinimumSeconds));
    }

    /// <summary>The applause as a listener leaves: /clap or /cheer.</summary>
    public static eEmote Applause(double roll) => roll < 0.5 ? eEmote.Clap : eEmote.Cheer;

    #endregion

    #region Performances

    /// <summary>The wait to the next performance, 10-15 minutes. Pure.</summary>
    public static int NextGapMs(double roll) => GapMinimumMs + (int)(Math.Clamp(roll, 0, 1) * (GapMaximumMs - GapMinimumMs));

    /// <summary>The wait to a performer's first performance, 1-4 minutes. Pure.</summary>
    public static int FirstGapMs(double roll) => FirstMinimumMs + (int)(Math.Clamp(roll, 0, 1) * (FirstMaximumMs - FirstMinimumMs));

    /// <summary>The next song: any but the one just sung (when there is another). Pure.</summary>
    public static int NextSong(int count, int last, double roll)
    {
        if (count <= 0) return -1;
        if (count == 1) return 0;
        int pick = Math.Clamp((int)(Math.Clamp(roll, 0, 0.999999) * (count - 1)), 0, count - 2);
        return last >= 0 && last < count && pick >= last ? pick + 1 : pick;
    }

    /// <summary>
    /// The performer's emote for a verse: the realm's own manner (the minstrel presents and dances, the skald raises his
    /// hand and salutes like a warrior, as upstream's Freeya sings with /military; the bard presents and raises), the last
    /// verse a flourish. Bow opens and closes the performance. Pure.
    /// </summary>
    public static eEmote VerseEmote(eRealm realm, int verse, int verses)
    {
        if (verse >= verses - 1)
            return realm == eRealm.Midgard ? eEmote.Victory : eEmote.Present;
        eEmote[] manner = realm switch
        {
            eRealm.Albion => [eEmote.Present, eEmote.Dance, eEmote.Raise, eEmote.Ponder],
            eRealm.Midgard => [eEmote.Military, eEmote.Raise, eEmote.Present, eEmote.Ponder],
            _ => [eEmote.Present, eEmote.Raise, eEmote.Ponder, eEmote.Dance],
        };
        return manner[Math.Abs(verse) % manner.Length];
    }

    #endregion
}
