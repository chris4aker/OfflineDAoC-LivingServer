using System;
using DOL.Database;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DOL.GS.Keeps;
using DOL.GS.ServerRules;

namespace DOL.GS;

/// <summary>
/// Answers from the live world for questions the reply corpus can only guess at (chat audit 2026-10-21): where people of a
/// level are hunting right now, where the enemy has been seen, whether a bot is in the place a player asked about, and where
/// the bot is. Every answer names what is really true on this server at that moment, or nothing.
/// </summary>
public static class AutonomousChatLiveAnswers
{
    /// <summary>The level asked about ("good camp for 24?"), else the asker's, else the bot's.</summary>
    public static int LevelAsked(string text, int fallback)
    {
        foreach (Match match in Regex.Matches(text ?? string.Empty, @"\b(\d{1,2})s?\b"))
            if (int.TryParse(match.Groups[1].Value, out int level) && level is >= 1 and <= 50)
                return level;
        return fallback;
    }

    /// <summary>
    /// "where is a good place to level at 24?": the zone where bots of that level are camping now, else a zone of the realm whose
    /// monsters are of that level (places.json, from the world data), and a dungeon for it. 1.2.2 chat audit (C4, fix F3): a realm
    /// named ("where do mids level at 20?") is answered for that realm from the place data, and a solo question ("where can a 15
    /// minstrel solo?") gets a zone, not a group dungeon.
    /// </summary>
    public static string WhereToHunt(GameBot bot, GamePlayer asker, string incoming, Random random)
    {
        if (bot == null)
            return null;
        int level = LevelAsked(incoming, asker?.Level ?? bot.Level);
        eRealm named = AutonomousChatShortTalk.RealmNamed(incoming);
        eRealm realm = named is eRealm.Albion or eRealm.Midgard or eRealm.Hibernia ? named : bot.Realm;
        string camped = realm != bot.Realm ? null : AutonomousBotRegistry.Snapshot()
            .Where(other => other.Realm == bot.Realm && other.IsAlive && Math.Abs(other.Level - level) <= 2 &&
                            !string.IsNullOrEmpty(other.PersistentRecord?.CurrentCampId) && other.CurrentZone != null &&
                            !other.CurrentZone.IsRvR && other.CurrentRegion?.IsRvR != true &&
                            !AutonomousBotVoices.IsCapitalRegion(other.CurrentRegionID) && !string.IsNullOrWhiteSpace(other.CurrentZone.Description))
            .GroupBy(other => other.CurrentZone.Description)
            .OrderByDescending(group => group.Count())
            .Select(group => group.Key)
            .FirstOrDefault();
        bool solo = AutonomousChatShortTalk.AsksSolo(incoming);
        string zone = camped ?? CatalogZone(realm, level);
        string dungeon = level >= 7 && !solo ? AutonomousBotVoices.DungeonFor(realm, level) : null;
        return HuntText(realm, level, zone, dungeon, camped != null, random);
    }

    /// <summary>
    /// The zone of a realm whose monsters are of a level (places.json "levels", the 20th-80th percentile of the world data's
    /// monsters there): the one whose range is centred nearest the level, the narrower first. Null when none holds it. Pure.
    /// </summary>
    public static string CatalogZone(eRealm realm, int level, IEnumerable<AutonomousChatPlaces.Place> places = null)
    {
        string code = realm switch { eRealm.Albion => "alb", eRealm.Midgard => "mid", eRealm.Hibernia => "hib", _ => null };
        if (code == null)
            return null;
        return (places ?? AutonomousChatPlaces.All)
            .Where(p => p.Realm == code && p.Type == "zone" && p.Levels is { Length: 2 } l && level >= l[0] && level <= l[1])
            .OrderBy(p => Math.Abs((p.Levels[0] + p.Levels[1]) / 2.0 - level)).ThenBy(p => p.Levels[1] - p.Levels[0])
            .Select(p => p.Zones.FirstOrDefault() ?? p.Key).FirstOrDefault();
    }

    /// <summary>Whether a dungeon's monsters (places.json "levels") are within four levels of <paramref name="level"/>; a dungeon
    /// the place data has no levels for fits. Pure.</summary>
    public static bool DungeonFits(string dungeon, int level, IEnumerable<AutonomousChatPlaces.Place> places = null)
    {
        AutonomousChatPlaces.Place place = AutonomousChatQuestions.PlaceNamed(dungeon, places ?? AutonomousChatPlaces.All);
        return place?.Levels is not { Length: 2 } l || level >= l[0] - 4 && level <= l[1] + 4;
    }

    /// <summary>
    /// The where-to-level answer: <paramref name="zone"/> and <paramref name="dungeon"/> (either may be null), said as people camping
    /// there now only when <paramref name="busy"/> (bots of the level are). A realm other than the asker's is a realm's own zones,
    /// and below level 10 with nothing found, the realm's starter zones. Pure.
    /// </summary>
    public static string HuntText(eRealm realm, int level, string zone, string dungeon, bool busy, Random random)
    {
        // A dungeon whose monsters (places.json, from the world data) are far from the level is left out: "Varulvhamn" at 27
        // (its monsters are 37-42) read as wrong.
        if (dungeon != null && !DungeonFits(dungeon, level))
            dungeon = null;
        if (zone != null && dungeon != null && !zone.Contains(dungeon, StringComparison.OrdinalIgnoreCase))
            return busy
                ? random.Next(3) switch
                {
                    0 => $"for {level} try {zone}, lots of people camping there right now. or {dungeon} if you get a group",
                    1 => $"{zone} is busy with {level}s at the moment, {dungeon} is good too with a group",
                    _ => $"{dungeon} with a group, or {zone} solo, thats where the {level}s are",
                }
                : random.Next(3) switch
                {
                    0 => $"for {level} try {zone}, or {dungeon} if you get a group",
                    1 => $"{zone} is about right at {level}, {dungeon} with a group",
                    _ => $"{dungeon} with a group, or {zone} solo at {level}",
                };
        if (zone != null)
            return busy
                ? random.Next(2) == 0 ? $"{zone}, saw a bunch of {level}s camping there" : $"try {zone}, thats where the {level}s are right now"
                : random.Next(2) == 0 ? $"{zone}, the mobs there are about {level}" : $"try {zone}, about right for {level}";
        if (dungeon != null)
            return random.Next(2) == 0 ? $"{dungeon} is good around {level} if you can get a group" : $"{dungeon} for {level}, bring a group";
        return StarterZones(realm, level, random);
    }

    /// <summary>
    /// Play test 2026-10-27: "where should i level?" from a level 1 got no answer, because no bot hunts that low. A new player's
    /// realm has its starter zones (the zones with the most level 1-5 monsters in the world data: Camelot Hills, Vale of Mularn,
    /// Connacht and Lough Derg). Below level 10 only. Pure.
    /// </summary>
    public static string StarterZones(eRealm realm, int level, Random random)
    {
        if (level >= 10)
            return null;
        string zones = realm switch
        {
            eRealm.Albion => "Camelot Hills, right outside Cotswold",
            eRealm.Midgard => "the Vale of Mularn, all around town",
            eRealm.Hibernia => "Connacht or Lough Derg around Mag Mell",
            _ => null,
        };
        if (zones == null)
            return null;
        return random.Next(2) == 0 ? $"at {level}? {zones}, everything there is easy" : $"{zones}. stay there till 5 or so";
    }

    /// <summary>
    /// "where are the mids?": what the realm has seen. The talking update: first the realm's latest sightings on its news board
    /// (frontier bots report what they see), with how long ago; else enemies that a bot or player of the realm can see now;
    /// else that it is quiet. Before, the answer came from where every enemy gamebot really was, seen or not.
    /// </summary>
    public static string EnemySighting(GameBot bot, Random random) => EnemySighting(bot, random, out _);

    /// <summary>
    /// <see cref="EnemySighting(GameBot, Random)"/>, with the realm's sighting the answer was made from (#604: its realm and
    /// count go in the answer's RVR_VOICE_EVENT row), or null when it came from no sighting off the board.
    /// </summary>
    public static string EnemySighting(GameBot bot, Random random, out ChatNewsItem from)
    {
        from = null;
        if (bot == null)
            return null;
        ChatNewsItem latest = AutonomousChatNews.Board.EnemySightings(bot.Realm, DateTime.UtcNow).FirstOrDefault();
        from = latest;
        // Chat 1.2 (LOG-019, owner's PC 01:55: "saw a couple mids at hadrian's wall just now" from a bot in Avalon City): the board
        // is what the realm heard; only a bot in that zone says it saw them.
        if (latest != null)
            return SightingText(latest, DateTime.UtcNow, random,
                saw: string.Equals(bot.CurrentZone?.Description, latest.Zone, StringComparison.OrdinalIgnoreCase));
        // Only watchers in the frontier can see enemies there (review 2026-10-26: all bots against all enemies was millions of
        // distance checks with a 9,000-bot roster).
        ILookup<ushort, GameLiving> watchers = AutonomousBotRegistry.Snapshot()
            .Where(other => other.Realm == bot.Realm && other.IsAlive && (other.CurrentZone?.IsRvR == true || other.CurrentRegion?.IsRvR == true))
            .Concat<GameLiving>(ClientService.Instance.GetPlayersOfRealm(bot.Realm))
            .ToLookup(watcher => watcher.CurrentRegionID);
        var seen = AutonomousBotRegistry.Snapshot()
            .Where(other => other.Realm != bot.Realm && other.Realm is eRealm.Albion or eRealm.Midgard or eRealm.Hibernia && other.IsAlive &&
                            other.CurrentZone != null && (other.CurrentZone.IsRvR || other.CurrentRegion?.IsRvR == true) &&
                            !string.IsNullOrWhiteSpace(other.CurrentZone.Description) &&
                            watchers[other.CurrentRegionID].Any(watcher => watcher.IsWithinRadius(other, SightRadius)))
            .GroupBy(other => (other.Realm, Zone: other.CurrentZone.Description, ZoneRealm: FrontierHome(other.CurrentZone.Description)))
            // Enemies on our side of the frontier first, then on neutral ground, then in their own homeland (live check
            // 2026-10-21: "where are the mids?" drew "big group of mids in Uppland", Midgard's own frontier).
            .OrderByDescending(group => group.Key.ZoneRealm == bot.Realm ? 2 : group.Key.ZoneRealm == group.Key.Realm ? 0 : 1)
            .ThenByDescending(group => group.Count())
            .FirstOrDefault();
        if (seen == null)
            return random.Next(2) == 0 ? "havent seen any, quiet out there right now" : "quiet atm, no enemies that i know of";
        string enemy = seen.Key.Realm switch { eRealm.Albion => "albs", eRealm.Midgard => "mids", _ => "hibs" };
        // LOG-033: a place as chat writes it, lower case. LOG-019: "saw" only from a bot in that zone.
        string zone = AutonomousChatFieldTalk.ShortZone(seen.Key.Zone);
        bool there = string.Equals(bot.CurrentZone?.Description, seen.Key.Zone, StringComparison.OrdinalIgnoreCase);
        // All of them home in their own frontier: say so, rather than "zerg in Uppland" as if they were coming.
        if (seen.Key.ZoneRealm == seen.Key.Realm)
            return random.Next(2) == 0 ? $"{enemy} are sitting in their own frontier, around {zone}"
                : $"none on our side, {enemy} are back home in {zone}";
        return seen.Count() >= 8
            ? random.Next(2) == 0 ? $"big group of {enemy} in {zone}" : $"{enemy} zerg in {zone} last i heard"
            : random.Next(2) == 0 && there ? $"saw some {enemy} around {zone}" : $"a few {enemy} in {zone}";
    }

    /// <summary>How far a bot or player of the realm sees an enemy for "where are the mids?".</summary>
    public const int SightRadius = 3_500;

    /// <summary>The classes that stealth (classic): the assassins and the archers, and the minstrel.</summary>
    public static bool IsStealther(eCharacterClass cls) => cls is eCharacterClass.Infiltrator or eCharacterClass.Shadowblade or
        eCharacterClass.Nightshade or eCharacterClass.Scout or eCharacterClass.Hunter or eCharacterClass.Ranger or eCharacterClass.Minstrel;

    /// <summary>
    /// "any stealthers out?" (1.1.3, after RC5: it was never answered): an enemy stealther a bot or player of the realm can see in
    /// the frontier now ("saw an inf near hadrian's wall"), else that none was seen. Only what the realm could see, as for
    /// <see cref="EnemySighting"/>.
    /// </summary>
    public static string StealthSighting(GameBot bot, Random random, int askerLevel = 0)
    {
        if (bot == null)
            return null;
        // Chat 1.2 (LOG-019, owner's PC 07:25: a level-50 necromancer's "any stealthers out?" drew "ya, 6 or so around murdaigean",
        // the 25-29 battleground): a battleground's stealthers only for an asker who could go there.
        bool Reachable(string zone) => askerLevel <= 0 || BattlegroundLevels(zone) is not { } band || askerLevel >= band.Low && askerLevel <= band.High;
        ILookup<ushort, GameLiving> watchers = AutonomousBotRegistry.Snapshot()
            .Where(other => other.Realm == bot.Realm && other.IsAlive && (other.CurrentZone?.IsRvR == true || other.CurrentRegion?.IsRvR == true))
            .Concat<GameLiving>(ClientService.Instance.GetPlayersOfRealm(bot.Realm))
            .ToLookup(watcher => watcher.CurrentRegionID);
        GameBot[] seen = AutonomousBotRegistry.Snapshot()
            .Where(other => other.Realm != bot.Realm && other.Realm is eRealm.Albion or eRealm.Midgard or eRealm.Hibernia && other.IsAlive &&
                            other.CharacterClass != null && IsStealther((eCharacterClass)other.CharacterClass.ID) &&
                            other.CurrentZone != null && (other.CurrentZone.IsRvR || other.CurrentRegion?.IsRvR == true) &&
                            !string.IsNullOrWhiteSpace(other.CurrentZone.Description) && Reachable(other.CurrentZone.Description) &&
                            watchers[other.CurrentRegionID].Any(watcher => watcher.IsWithinRadius(other, SightRadius)))
            .ToArray();
        if (seen.Length == 0)
            return random.Next(3) switch
            {
                0 => "havent seen any",
                1 => "none that i saw",
                _ => "not that i saw, still watch ur back",
            };
        GameBot one = seen[random.Next(seen.Length)];
        string cls = AutonomousChatFieldTalk.ShortClass(one.CharacterClass.Name, random), zone = AutonomousChatFieldTalk.ShortZone(one.CurrentZone.Description);
        return seen.Length >= 3
            ? random.Next(2) == 0 ? $"ya, {seen.Length} or so around {zone}" : $"few of them, saw a {cls} near {zone}"
            : random.Next(2) == 0 ? $"saw a {cls} near {zone}" : $"ya, a {cls} around {zone}";
    }

    /// <summary>How near a keep a bot counts as at it ("any1 at bold?").</summary>
    public const int AtKeepRadius = 4_000;

    /// <summary>
    /// "any1 at bold?", "anyone in hadrian's wall?" (1.1.3, after RC5): who of the realm is really there. The answerer says "me"
    /// only when it is there; else how many of the realm are, or that nobody is. <paramref name="place"/> is a keep or a zone.
    /// </summary>
    public static string WhoIsAt(GameBot answerer, string place, Random random)
    {
        if (answerer == null || string.IsNullOrWhiteSpace(place))
            return null;
        AbstractGameKeep keep = KeepNamed(place);
        bool At(GameLiving living) => IsAt(living, place, keep);
        int there = AutonomousBotRegistry.Snapshot().Count(other => other.Realm == answerer.Realm && other.IsAlive && other != answerer && At(other));
        string name = keep != null ? AutonomousChatFieldTalk.ShortKeep(keep.Name, random) : place.ToLowerInvariant();
        if (At(answerer))
            return there == 0 ? Pick(random, $"me, at {name}", "me, just me tho") : there < 4 ? Pick(random, $"me and {there} more", "me, few of us") :
                Pick(random, $"me, {there}+ of us here", "me, lots of us here");
        return there switch
        {
            0 => Pick(random, "nobody i think", "dont think so", "nobody last i looked"),
            < 4 => Pick(random, "a couple i think", $"few of us at {name}", "one or two"),
            _ => Pick(random, $"ya, {there} or so at {name}", "ya, lots of ppl there"),
        };
    }

    /// <summary>Whether a bot or player is at a keep (within <see cref="AtKeepRadius"/>) or in a zone named <paramref name="place"/>.</summary>
    public static bool IsAt(GameLiving living, string place) => IsAt(living, place, KeepNamed(place));

    private static bool IsAt(GameLiving living, string place, AbstractGameKeep keep)
    {
        if (living == null || string.IsNullOrWhiteSpace(place))
            return false;
        if (keep != null)
            return living.CurrentRegion == keep.CurrentRegion &&
                   Math.Pow(living.X - keep.X, 2) + Math.Pow(living.Y - keep.Y, 2) <= (double)AtKeepRadius * AtKeepRadius;
        return living is GameBot bot ? IsIn(bot, place) : PlaceMatches(place, [living.CurrentZone?.Description, living.CurrentRegion?.Description], KnownPlaces());
    }

    private static AbstractGameKeep KeepNamed(string place)
    {
        try
        {
            return GameServer.KeepManager.GetFrontierKeeps().FirstOrDefault(k => string.Equals(k.Name, place, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            // No frontier loaded: the place is a zone.
            return null;
        }
    }

    private static string Pick(Random random, params string[] options) => options[random.Next(options.Length)];

    /// <summary>
    /// A sighting off the news board in chat words: "6 mids in emain macha, couple min ago". "saw ..." only when the teller
    /// <paramref name="saw"/> them (is in that zone); otherwise what it heard (chat 1.2, LOG-019). Pure.
    /// </summary>
    public static string SightingText(ChatNewsItem item, DateTime now, Random random, bool saw = false)
    {
        string enemy = item.Enemy switch { eRealm.Albion => "albs", eRealm.Midgard => "mids", _ => "hibs" };
        double minutes = Math.Max(0, (now - item.When).TotalMinutes);
        string when = minutes < 2 ? "just now" : minutes < 6 ? "couple min ago" : $"{(int)minutes} min ago";
        string size = item.Size >= 8 ? "big group of" : item.Size >= 3 ? $"{item.Size}" : "a couple";
        string zone = AutonomousChatFieldTalk.ShortZone(item.Zone);
        return random.Next(2) == 0 ? $"{size} {enemy} in {zone}, {when}" : saw ? $"saw {size} {enemy} at {zone} {when}" : $"heard {size} {enemy} at {zone}, {when}";
    }

    /// <summary>The count <see cref="SightingText"/> says for a sighting: its size from 3 to 7, else none (0; #604). Pure.</summary>
    public static int SightingSaidCount(ChatNewsItem item) => item == null ? 0 : item.Size is >= 3 and < 8 ? item.Size : 0;

    /// <summary>The levels a battleground is for (Abermenai 15-19, Thidranki 20-24, Murdaigean 25-29, Caledonia 30-35), or null. Pure.</summary>
    public static (int Low, int High)? BattlegroundLevels(string zone) => zone?.Trim().ToLowerInvariant() switch
    {
        "abermenai" => (15, 19),
        "thidranki" => (20, 24),
        "murdaigean" => (25, 29),
        "caledonia" => (30, 35),
        _ => null,
    };

    /// <summary>
    /// Whose side of the frontier a zone is (the world data leaves every zone's realm at 0): Albion's Forest Sauvage, Snowdonia,
    /// Pennine Mountains and Hadrian's Wall; Midgard's Uppland, Yggdra Forest, Jamtland Mountains and Odin's Gate; Hibernia's
    /// Emain Macha, Breifine, Cruachan Gorge and Mount Collory. None for battlegrounds and the rest.
    /// </summary>
    public static eRealm FrontierHome(string zone) => zone switch
    {
        "Forest Sauvage" or "Snowdonia" or "Pennine Mountains" or "Hadrian's Wall" => eRealm.Albion,
        "Uppland" or "Yggdra Forest" or "Jamtland Mountains" or "Odin's Gate" => eRealm.Midgard,
        "Emain Macha" or "Breifine" or "Cruachan Gorge" or "Mount Collory" => eRealm.Hibernia,
        _ => eRealm.None,
    };

    /// <summary>True when the bot is in the place a player named ("camelot", "black mountains", "the frontier").</summary>
    public static bool IsIn(GameBot bot, string place)
    {
        if (bot == null || string.IsNullOrWhiteSpace(place))
            return false;
        if (place is "frontier" or "rvr" or "the frontier")
            return bot.CurrentZone?.IsRvR == true || bot.CurrentRegion?.IsRvR == true;
        // Where the bot is, not where it is going (in-game check 2026-10-21: a bot in Camelot Hills on its way to Camelot
        // answered "anyone in camelot?").
        return PlaceMatches(place, [bot.CurrentZone?.Description, bot.CurrentRegion?.Description],
            KnownPlaces());
    }

    /// <summary>
    /// A place named in chat matches a name that is that place: "camelot" is the City of Camelot, not Camelot Hills (live check
    /// 2026-10-21: "anyone in camelot?" drew "im in Camelot Hills"). When some zone or region is the place itself ("camelot",
    /// "city of camelot", "camelot city"), only those count; otherwise any name containing the words does.
    /// </summary>
    public static bool PlaceMatches(string place, IEnumerable<string> names, IReadOnlyCollection<string> known)
    {
        string wanted = Normal(place);
        if (wanted.Length == 0)
            return false;
        bool exactExists = known.Any(name => IsExactly(Normal(name), wanted));
        foreach (string name in names)
        {
            string n = Normal(name);
            if (n.Length == 0)
                continue;
            if (exactExists ? IsExactly(n, wanted) : (" " + n + " ").Contains(" " + wanted + " ", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool IsExactly(string name, string wanted) => name == wanted || name == "city of " + wanted || name == wanted + " city";

    private static string Normal(string text)
    {
        string t = Regex.Replace((text ?? string.Empty).ToLowerInvariant(), @"[^a-z0-9' ]", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        return t.StartsWith("the ") ? t[4..] : t;
    }

    private static string[] _knownPlaces;

    /// <summary>Every zone and region name of the world, read once.</summary>
    private static IReadOnlyCollection<string> KnownPlaces()
    {
        if (_knownPlaces != null)
            return _knownPlaces;
        try
        {
            _knownPlaces = WorldMgr.GetAllRegions()
                .SelectMany(region => new[] { region.Description }.Concat(region.Zones.Select(zone => zone.Description)))
                .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToArray();
        }
        catch
        {
            return [];
        }
        return _knownPlaces;
    }

    /// <summary>"anyone in camelot?" answered by a bot that is there; null from one that isn't.</summary>
    public static string InPlace(GameBot bot, string place, Random random)
    {
        if (!IsIn(bot, place))
            return null;
        string zone = bot.CurrentZone?.Description ?? place;
        return random.Next(3) switch
        {
            0 => $"here, in {zone}",
            1 => $"im in {zone}, whats up?",
            _ => $"yep, {zone}",
        };
    }

    /// <summary>"where are you?": the bot's zone, level and class.</summary>
    public static string WhereIAm(GameBot bot, GamePlayer asker, Random random) =>
        bot == null ? null : AutonomousBotChatCoordinator.WhereText(string.IsNullOrWhiteSpace(bot.CurrentZone?.Description) ? "the frontier" : bot.CurrentZone.Description.Trim(),
            bot.CurrentZone != null && asker != null && bot.CurrentZone == asker.CurrentZone, bot.Level, bot.CharacterClass?.Name ?? "adventurer", random);

    #region Questions with real answers (the talking update audit)

    /// <summary>What a bot knows about itself, for "r u 50 yet", "are u a healer", "do u have speed", "u got pots?".</summary>
    public static AutonomousChatQuestions.BotFacts FactsOf(GameBot bot)
    {
        int potions = 0, equipped = 0, crafted = 0, weaponQuality = 0;
        string weapon = null;
        try
        {
            potions = bot.Inventory?.AllItems.Count(item => item != null && item.SlotPosition >= (int)eInventorySlot.FirstBackpack &&
                                                          item.SlotPosition <= (int)eInventorySlot.LastBackpack &&
                                                          item.Name?.Contains("potion", StringComparison.OrdinalIgnoreCase) == true) ?? 0;
            // "whered u get that armor": worn pieces, and how many a crafter made (IsCrafted; Creator also holds the mob a drop came
            // from, review 2026-10-26).
            foreach (DbInventoryItem item in bot.Inventory?.EquippedItems ?? [])
            {
                if (item == null || item.SlotPosition is < (int)eInventorySlot.MinEquipable or > (int)eInventorySlot.MaxEquipable)
                    continue;
                equipped++;
                if (item.IsCrafted)
                    crafted++;
                // "what weapon is that" (Beta 1.1.2, round 3): the weapon in hand, two-handed first.
                if (item.SlotPosition is (int)eInventorySlot.TwoHandWeapon or (int)eInventorySlot.RightHandWeapon or (int)eInventorySlot.DistanceWeapon &&
                    (weapon == null || item.SlotPosition == (int)eInventorySlot.TwoHandWeapon) && !string.IsNullOrWhiteSpace(item.Name))
                {
                    weapon = item.Name;
                    weaponQuality = item.Quality;
                }
            }
        }
        catch (InvalidOperationException)
        {
        }
        bool speed = bot.Spells?.Any(spell => spell?.SpellType == eSpellType.SpeedEnhancement && spell.Level <= bot.Level) == true;
        return new AutonomousChatQuestions.BotFacts(bot.DatabaseID, bot.Level, bot.CharacterClass?.Name ?? bot.ClassName, bot.Realm,
            bot.RealmLevel, AutonomousBotPersonality.For(bot).Type, speed, potions, bot.Guild?.Name, equipped, crafted,
            bot.InCombat || BotGroupInvite.DutyOf(bot) != BotGroupInvite.Duty.None, bot.Name, bot.CurrentZone?.Description,
            (int)(bot.Group?.MemberCount ?? 1), bot.PersistentRecord?.TargetName, SpecText(bot), weapon, weaponQuality);
    }

    /// <summary>A bot's spec as a player says it: its two highest trained lines ("44 shield, 30 slash"), or null (Beta 1.1.2).</summary>
    public static string SpecText(GameBot bot)
    {
        try
        {
            if (bot?.BotSpec?.SpecLines == null)
                return null;
            var lines = bot.BotSpec.SpecLines.Select(line => (Name: line.Spec, Level: bot.GetBaseSpecLevel(line.Spec)))
                .Where(line => line.Level > 1 && !string.IsNullOrEmpty(line.Name)).OrderByDescending(line => line.Level).Take(2).ToArray();
            return lines.Length == 0 ? null : string.Join(", ", lines.Select(line => $"{line.Level} {line.Name.ToLowerInvariant()}"));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static readonly Dictionary<eRealm, (long At, AutonomousChatQuestions.WorldFacts Facts)> Worlds = new();

    /// <summary>What a realm knows of the world (who holds Darkness Falls, the relics, the keeps, the places), cached 10 s.</summary>
    public static AutonomousChatQuestions.WorldFacts WorldFor(eRealm realm)
    {
        long now = GameLoop.GameLoopTime;
        lock (Worlds)
            if (Worlds.TryGetValue(realm, out var cached) && now - cached.At < 10_000)
                return cached.Facts;
        var relics = new List<(string, eRealm, eRealm, bool)>();
        var keeps = new List<(string, eRealm)>();
        try
        {
            foreach (GameRelic relic in RelicMgr.GetRelics() ?? [])
                if (relic != null)
                    relics.Add((relic.Name, relic.Realm, relic.OriginalRealm, relic.IsMounted));
            foreach (var keep in GameServer.KeepManager?.GetAllKeeps() ?? [])
                if (keep != null && !keep.IsPortalKeep && !BattlegroundBrackets.IsBattlegroundRegion(keep.Region))
                    keeps.Add((keep.Name, keep.Realm));
        }
        catch (Exception)
        {
            // The world isn't up (tests): answer from places alone.
        }
        eRealm df = eRealm.None;
        try { df = DFEnterJumpPoint.DarknessFallOwner; } catch (Exception) { }
        var facts = new AutonomousChatQuestions.WorldFacts(df, relics, keeps, AutonomousChatPlaces.All);
        lock (Worlds)
            Worlds[realm] = (now, facts);
        return facts;
    }

    /// <summary>
    /// A bot's answer to a question it can answer truly: about itself when the question is said to it (<paramref name="addressed"/>:
    /// named, by tell, in its group), or about the world (place levels, Darkness Falls, relics, keeps). Null when it can't.
    /// </summary>
    public static string AnswerQuestion(GameBot bot, string text, bool addressed, Random random)
    {
        if (bot == null || string.IsNullOrWhiteSpace(text))
            return null;
        // "torvald u still a thane?": the bot's own name is not part of the question (the holdout check).
        string unnamed = AutonomousChatThreads.WithoutName(text, bot.Name);
        if (!string.IsNullOrWhiteSpace(unnamed))
            text = unnamed;
        eAutonomousChatIntent intent = AutonomousChatIntentModel.Predict(text);
        if (intent is eAutonomousChatIntent.BotCheck or eAutonomousChatIntent.Abuse)
            return null;
        string self = addressed ? AutonomousChatQuestions.SelfQuestion(text) : null;
        string answer = self != null
            ? AutonomousChatQuestions.AnswerSelf(self, text, FactsOf(bot), random)
            : AutonomousChatQuestions.AnswerWorld(text, bot.Realm, WorldFor(bot.Realm), random);
        return answer == null ? null : AutonomousBotVoices.StyleFor(bot, answer);
    }

    #endregion
}
