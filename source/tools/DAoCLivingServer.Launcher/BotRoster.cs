using System.Data.SQLite;
using System.Globalization;

namespace DAoCLivingServer.Launcher;

/// <summary>A row of the Active Population roster, as the sorting and the search read it.</summary>
internal interface IRosterRow
{
    long? BotId { get; }
    string Name { get; }
    string Realm { get; }
    string RaceName { get; }
    string Gender { get; }
    string ClassName { get; }
    int Level { get; }
    string ZoneName { get; }
    string Activity { get; }
    string State { get; }
    bool IsOnline { get; }
    long? RemainingMilliseconds { get; }
    /// <summary>The personality type in words, or "—".</summary>
    string Personality { get; }
    /// <summary>The skill tier, or "—".</summary>
    string Skill { get; }
    /// <summary>The guild name, or "—".</summary>
    string Guild { get; }
}

/// <summary>The roster's filter, search and sort (Active Population, #1084: every column sorts by its heading).</summary>
internal static class RosterQuery
{
    /// <summary>The bound property of each column, in column order.</summary>
    public static readonly string[] Columns =
        ["Name", "Realm", "RaceName", "Gender", "ClassName", "Level", "ZoneName", "TaskRemaining", "Activity", "State", "Personality", "Skill", "Guild"];

    /// <summary>
    /// The rows a realm filter, the search box and ONLINE ONLY leave. The search matches the name, realm, race, gender, class,
    /// zone and activity as before, and now also the personality, skill tier and guild.
    /// </summary>
    public static IEnumerable<T> Filter<T>(IEnumerable<T> bots, string realm, string search, bool onlineOnly) where T : IRosterRow
    {
        string text = search.Trim();
        return bots.Where(bot =>
            (!onlineOnly || bot.IsOnline) &&
            (realm == "All realms" || bot.Realm == realm) &&
            (text.Length == 0 || $"{bot.Name} {bot.Realm} {bot.RaceName} {bot.Gender} {bot.ClassName} {bot.ZoneName} {bot.Activity} {bot.Personality} {bot.Skill} {bot.Guild}"
                .Contains(text, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The same bot in two snapshots: the same gamebot id, or for a companion (no id) the same name.</summary>
    public static bool SameBot(IRosterRow a, IRosterRow b) =>
        a.BotId is long id ? b.BotId == id : b.BotId == null && a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Sorted by a column's property, then by name. Level and task left sort as numbers; "—" sorts after any value.</summary>
    public static IEnumerable<T> Sort<T>(IEnumerable<T> bots, string property, bool ascending) where T : IRosterRow
    {
        IOrderedEnumerable<T> Text(Func<T, string> selector)
        {
            // A missing value ("—") goes last either way, so a sort by guild shows the guilded bots first.
            var ordered = bots.OrderBy(bot => selector(bot) == BotProfileText.Missing ? 1 : 0);
            return ascending
                ? ordered.ThenBy(selector, StringComparer.OrdinalIgnoreCase)
                : ordered.ThenByDescending(selector, StringComparer.OrdinalIgnoreCase);
        }
        IOrderedEnumerable<T> sorted = property switch
        {
            "TaskRemaining" => ascending
                ? bots.OrderBy(bot => bot.RemainingMilliseconds ?? long.MaxValue)
                : bots.OrderByDescending(bot => bot.RemainingMilliseconds ?? -1),
            "Level" => ascending ? bots.OrderBy(bot => bot.Level) : bots.OrderByDescending(bot => bot.Level),
            "BotId" => ascending ? bots.OrderBy(bot => bot.BotId) : bots.OrderByDescending(bot => bot.BotId),
            "Skill" => ascending
                ? bots.OrderBy(bot => BotProfileText.SkillRank(bot.Skill))
                : bots.OrderByDescending(bot => BotProfileText.SkillRank(bot.Skill) is int rank and >= 0 ? rank : int.MinValue),
            "State" => Text(bot => bot.State),
            "Realm" => Text(bot => bot.Realm),
            "RaceName" => Text(bot => bot.RaceName),
            "Gender" => Text(bot => bot.Gender),
            "ClassName" => Text(bot => bot.ClassName),
            "ZoneName" => Text(bot => bot.ZoneName),
            "Activity" => Text(bot => bot.Activity),
            "Personality" => Text(bot => bot.Personality),
            "Guild" => Text(bot => bot.Guild),
            _ => ascending
                ? bots.OrderBy(bot => bot.Name, StringComparer.OrdinalIgnoreCase)
                : bots.OrderByDescending(bot => bot.Name, StringComparer.OrdinalIgnoreCase),
        };
        return sorted.ThenBy(bot => bot.Name, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The words for a bot's personality, traits and skill tier. Type, traits and tier come from the server's
/// offline_bot_roster_profile table (PersonalityType, PersonalityTraits "c,r,s,p,ch", SkillTier; the #1087 server change),
/// joined on BotId; a world without the table, a bot without a row, or a NULL shows "—".
/// </summary>
internal static class BotProfileText
{
    public const string Missing = "—";

    public static readonly string[] TraitNames = ["Curiosity", "Risk", "Sociability", "Patience", "Chattiness"];

    /// <summary>
    /// The hover line of each trait, as the #1084 server change posted them after checking each against the code that reads
    /// the trait (issue #1084, comment 7413469761, main 94792d13e). Every effect needs bot_personalities_enabled on.
    /// </summary>
    public static readonly string[] TraitHints =
    [
        "Higher curiosity makes the bot prefer hunting grounds it hasn't visited lately.",
        "Higher risk makes the bot pick tougher camps, react faster when attacked and stand its ground longer in realm fights, but stand in harmful areas and miss raid calls more often.",
        "Higher sociability makes the bot take town breaks more often and more willing to come and help when asked.",
        "Higher patience makes the bot better at positioning, pulling and managing its power, makes a realm-war group it leads watch longer before it commits, and helps it answer raid calls sooner.",
        "Higher chattiness makes the bot talk more and share its milestones more often, but more likely to let a buff run out.",
    ];

    private static readonly string[] Types = ["Leveler", "Socialite", "Daredevil", "Explorer", "Crafter", "No Lifer"];

    // docs/BOT-PERSONALITIES.md, section 2.1 (what each type tilts).
    private static readonly Dictionary<string, string> TypeText = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Leveler"] = "Grinds: short town breaks, likes full camps, often goes solo.",
        ["Socialite"] = "Here for the people: long town breaks, wants groups, talks a lot.",
        ["Daredevil"] = "Takes risks: dungeons and the harder cons of its range, first to answer an attack.",
        ["Explorer"] = "Goes to see new zones and prefers to go solo.",
        ["Crafter"] = "Long town breaks at the stations, avoids RvR, picks easy camps.",
        ["No Lifer"] = "Barely stops: wants groups and dungeons, and may run a buffbot.",
    };

    private static readonly string[] Tiers = ["Casual", "Average", "Veteran"];

    private static readonly Dictionary<string, string> TierText = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Casual"] = "Pulls an add, reacts late or lets a buff run out now and then. Grows with play.",
        ["Average"] = "Steady, with the odd slip. Grows with play.",
        ["Veteran"] = "Plays tight and rarely slips. The top tier.",
    };

    /// <summary>The type in words ("NoLifer" and 5 read as "No Lifer"), or "—".</summary>
    public static string Personality(string? stored)
    {
        string text = stored?.Trim() ?? "";
        if (text.Length == 0) return Missing;
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
            return index >= 0 && index < Types.Length ? Types[index] : Missing;
        string squashed = text.Replace(" ", "", StringComparison.Ordinal);
        return Types.FirstOrDefault(type => type.Replace(" ", "", StringComparison.Ordinal).Equals(squashed, StringComparison.OrdinalIgnoreCase)) ?? text;
    }

    public static string PersonalityDescription(string personality) => TypeText.GetValueOrDefault(personality, "");

    /// <summary>The tier in words (0-2 read as Casual, Average, Veteran), or "—".</summary>
    public static string Skill(string? stored)
    {
        string text = stored?.Trim() ?? "";
        if (text.Length == 0) return Missing;
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
            return index >= 0 && index < Tiers.Length ? Tiers[index] : Missing;
        return Tiers.FirstOrDefault(tier => tier.Equals(text, StringComparison.OrdinalIgnoreCase)) ?? text;
    }

    public static string SkillDescription(string skill) => TierText.GetValueOrDefault(skill, "");

    /// <summary>Casual 0, Average 1, Veteran 2, anything else -1 (sorts first ascending, last descending).</summary>
    public static int SkillRank(string skill) => Array.FindIndex(Tiers, tier => tier.Equals(skill, StringComparison.OrdinalIgnoreCase));

    /// <summary>The five traits from "c,r,s,p,ch", each 0-9, or null when missing or unreadable.</summary>
    public static int[]? Traits(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;
        string[] parts = stored.Split(',');
        if (parts.Length != TraitNames.Length) return null;
        var values = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]) || values[i] is < 0 or > 9)
                return null;
        }
        return values;
    }

    /// <summary>Coin as gold, silver and copper ("18g 40s 2c"; "0c" for nothing).</summary>
    public static string Money(long copper)
    {
        if (copper <= 0) return "0c";
        long gold = copper / 10_000, silver = copper / 100 % 100, rest = copper % 100;
        var parts = new List<string>();
        if (gold > 0) parts.Add(gold.ToString("N0", CultureInfo.InvariantCulture) + "g");
        if (silver > 0) parts.Add(silver + "s");
        if (rest > 0) parts.Add(rest + "c");
        return string.Join(" ", parts);
    }
}

/// <summary>
/// A gamebot's standing for the roster's detail panel, read on demand (read only): its bot friends (offline_bot_bonds rows
/// whose score is a friend's, AutonomousBotBonds.Score and FriendScore) and its nemesis (offline_bot_nemesis, the killer
/// with the most kills from the second on, AutonomousLivingServer.NemesisKills).
/// </summary>
internal static class BotStanding
{
    public const int FriendScore = 5;   // AutonomousBotBonds.FriendScore
    public const int NemesisKills = 2;  // AutonomousLivingServer.NemesisKills

    public sealed record Result(int? Friends, string Nemesis);

    public static Result Read(SQLiteConnection connection, long botId)
    {
        int? friends = null;
        if (TableExists(connection, "offline_bot_bonds"))
        {
            using var command = connection.CreateCommand();
            // AutonomousBotBonds.Score: 2 x good + min(grouped, 5) - wipes - 2 x flaked, each count at least 0.
            command.CommandText = """
                SELECT COUNT(*) FROM offline_bot_bonds
                WHERE BotId=@bot AND (2 * MAX(Good, 0) + MIN(MAX(Grouped, 0), 5) - MAX(Wipes, 0) - 2 * MAX(Flaked, 0)) >= @friend
                """;
            command.Parameters.AddWithValue("@bot", botId);
            command.Parameters.AddWithValue("@friend", FriendScore);
            friends = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        string nemesis = BotProfileText.Missing;
        if (TableExists(connection, "offline_bot_nemesis"))
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT KillerName, KillerRealm, Kills FROM offline_bot_nemesis
                WHERE BotId=@bot AND Kills >= @kills ORDER BY Kills DESC, LastUtc DESC LIMIT 1
                """;
            command.Parameters.AddWithValue("@bot", botId);
            command.Parameters.AddWithValue("@kills", NemesisKills);
            using var reader = command.ExecuteReader();
            nemesis = reader.Read()
                ? $"{reader.GetString(0)} ({RealmShort(reader.GetInt32(1))}, {reader.GetInt32(2)} kills)"
                : "None";
        }
        return new Result(friends, nemesis);
    }

    private static string RealmShort(int realm) => realm switch { 1 => "Alb", 2 => "Mid", 3 => "Hib", _ => "?" };

    private static bool TableExists(SQLiteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name=@name";
        command.Parameters.AddWithValue("@name", table);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }
}

/// <summary>What the roster's detail panel shows for one bot (#1084); "—" wherever the world has nothing.</summary>
internal sealed record BotDetails(string Name, string Heading, string ActivityLine, string TaskLine, string Personality,
    string PersonalityText, int[]? Traits, string Skill, string SkillText, IReadOnlyList<(string Label, string Value)> Standing)
{
    public static BotDetails For(IRosterRow bot, string taskLeft, string groupId, string groupRole, string groupLeader,
        string traits, long moneyCopper, long realmPoints, int deaths, BotStanding.Result? standing)
    {
        string group = !bot.IsOnline ? "Offline"
            : groupId.Length == 0 ? "Solo"
            : "In a group" + (groupRole.Length > 0 ? " · " + groupRole.ToLowerInvariant() : "") +
              (groupLeader.Length == 0 ? "" : groupLeader.Equals(bot.Name, StringComparison.OrdinalIgnoreCase) ? " · leader" : " · leader " + groupLeader);
        bool gamebot = bot.BotId.HasValue;
        string Number(long value) => gamebot ? value.ToString("N0", CultureInfo.InvariantCulture) : BotProfileText.Missing;
        return new BotDetails(
            bot.Name,
            $"Level {bot.Level} {bot.ClassName} · {bot.Realm} · {bot.RaceName} {bot.Gender}",
            $"{bot.Activity} · {bot.ZoneName}",
            $"Task left {taskLeft} · {group}",
            bot.Personality,
            BotProfileText.PersonalityDescription(bot.Personality),
            BotProfileText.Traits(traits),
            bot.Skill,
            BotProfileText.SkillDescription(bot.Skill),
            [
                ("Guild", bot.Guild),
                ("Gold", gamebot ? BotProfileText.Money(moneyCopper) : BotProfileText.Missing),
                ("Realm points", Number(realmPoints)),
                ("Deaths", gamebot ? deaths.ToString("N0", CultureInfo.InvariantCulture) : BotProfileText.Missing),
                ("Bot friends", standing?.Friends is int friends ? friends.ToString(CultureInfo.InvariantCulture) : BotProfileText.Missing),
                ("Nemesis", standing?.Nemesis ?? BotProfileText.Missing),
            ]);
    }
}

/// <summary>
/// The roster's column widths for the space the grid has (#1111). Every column but Activity has a preferred and a minimum
/// width; Activity fills what is left and never gets less than <see cref="ActivityMinimum"/>. When the columns don't fit
/// even at their minimums, the ones the details panel already shows are hidden first (gender, race, guild, skill,
/// personality, state), then realm and zone. Name, class, level, task left and activity always stay. Widths are 96-DPI
/// pixels times <c>scale</c>. Pure.
/// </summary>
internal static class RosterColumnFit
{
    public const string Activity = "Activity";
    public const int ActivityMinimum = 220;

    /// <summary>Each column but Activity: its preferred and its minimum width (96 DPI).</summary>
    public static readonly IReadOnlyDictionary<string, (int Preferred, int Minimum)> Widths = new Dictionary<string, (int, int)>
    {
        ["Name"] = (120, 100), ["Realm"] = (70, 60), ["RaceName"] = (85, 70), ["Gender"] = (60, 52), ["ClassName"] = (105, 86),
        ["Level"] = (45, 34), ["ZoneName"] = (110, 90), ["TaskRemaining"] = (95, 86), ["State"] = (65, 56),
        ["Personality"] = (90, 76), ["Skill"] = (70, 56), ["Guild"] = (130, 80),
    };

    /// <summary>The order columns are hidden in when the grid is too narrow.</summary>
    public static readonly string[] HideOrder = ["Gender", "RaceName", "Guild", "Skill", "Personality", "State", "Realm", "ZoneName"];

    /// <summary>
    /// The columns to hide and the width of each shown column but Activity, for <paramref name="available"/> pixels.
    /// #1115: <paramref name="headerMinimums"/> (pixels at the grid's scale, <see cref="GridHeaderWidth"/>) raise a column's
    /// minimum to its heading's width with the sort arrow, so a sort always shows (Personality hid its arrow).
    /// </summary>
    public static (HashSet<string> Hidden, Dictionary<string, int> Widths) Fit(int available, double scale = 1.0,
        IReadOnlyDictionary<string, int>? headerMinimums = null)
    {
        int Scaled(int pixels) => (int)Math.Round(pixels * scale);
        int Header(string column) => headerMinimums != null && headerMinimums.TryGetValue(column, out int width) ? width : 0;
        int Low(string column) => Math.Max(Scaled(Widths[column].Minimum), Header(column));
        int High(string column) => Math.Max(Scaled(Widths[column].Preferred), Low(column));
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        int activity = Math.Max(Scaled(ActivityMinimum), Header(Activity));
        int MinimumSum() => Widths.Keys.Where(c => !hidden.Contains(c)).Sum(Low) + activity;
        foreach (string column in HideOrder)
        {
            if (MinimumSum() <= available) break;
            hidden.Add(column);
        }
        var shown = Widths.Keys.Where(c => !hidden.Contains(c)).ToList();
        int preferred = shown.Sum(High), minimum = shown.Sum(Low);
        int room = Math.Max(minimum, available - activity);
        var widths = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string column in shown)
        {
            int low = Low(column), high = High(column);
            widths[column] = room >= preferred || preferred == minimum
                ? high
                : low + (int)((long)(high - low) * (room - minimum) / (preferred - minimum));
        }
        return (hidden, widths);
    }
}
