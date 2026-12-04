using System;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using DOL.Logging;

namespace DOL.GS;

/// <summary>
/// Realism 3b (#486): a gamebot's "brb" is a promise with an act behind it. When an autonomous gamebot says "brb", "afk"
/// or "bio" in its own /group (or field) line, it stops where it is and does nothing for the time it named ("afk 5": five
/// minutes) or, when it named none, for 30 seconds to three minutes; its own "back" ends that at once. In a group with a real
/// player it stays on follow but takes no pulls, fights or casts (owner, 2026-12-04, #486 decision A: a player on /follow
/// when afk); elsewhere it stands still (<see cref="AwayKind"/>). A fight in its
/// group, being hit, or the group breaking up ends it too (as the linkdead pause does, AutonomousBotSchedule), so a bot
/// never stands idle while its group fights.
/// <list type="bullet">
/// <item>Only the bot's own /group line to a group with a real player starts it (AutonomousBotGroupChatter, where the player
/// sees it): a "brb" in /say or /faction field talk stays talk. A real player typing "brb" never idles a bot.</item>
/// <item>Only autonomous gamebots hold still (<see cref="Applies"/>): companions (/spawn helpers, hired companions,
/// /bot companions) and anything on a stablemaster route, a siege job, a relic or a realm event are never held.</item>
/// </list>
/// Log: BOT_BRB_IDLE when a bot steps away, BOT_BRB_RESUME when it is back (and why).
/// </summary>
public static class BotWordsWithActs
{
    private static readonly Logger Log = LoggerManager.Create(typeof(BotWordsWithActs));

    /// <summary>The shortest unnamed "brb": 30 seconds.</summary>
    public const long MinIdleMs = 30_000;

    /// <summary>The longest unnamed "brb": three minutes (then the bot is back on its own).</summary>
    public const long MaxUnnamedIdleMs = 3 * 60_000;

    /// <summary>The longest named one ("afk 30" is read as 15): the time a "back" still fits after a "brb" (AutonomousChatEngagement.AwayMs).</summary>
    public const long MaxIdleMs = AutonomousChatEngagement.AwayMs;

    // "afk 5", "brb 2 min", "afk 10m", "brb in 5", "brb 5 mins"
    private static readonly Regex NamedMinutes = new(
        @"\b(?:brb|afk|bio)\b\W*(?:in\s+|for\s+)?(\d{1,2})\s*(?:m|min|mins|minute|minutes)?\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Keyed by the bot's id, holding the bot object itself (as AutonomousBotSchedule's linkdead table does): a note made for
    // another object with the same id (a bot logged out and in again, a test world reusing ids) holds nobody.
    private static readonly ConcurrentDictionary<long, (GameBot Bot, long Until)> IdleUntil = new();

    /// <summary>
    /// How long a bot stays away after this line, or 0 when the line says no "brb": the minutes it named (1 to 15), or
    /// a roll of 30 s to 3 min seeded by the bot and the time. Pure.
    /// </summary>
    public static long IdleMilliseconds(string text, long botId, long now)
    {
        if (!AutonomousChatEngagement.SaysAway(text))
            return 0;
        Match named = NamedMinutes.Match(text);
        if (named.Success && int.TryParse(named.Groups[1].Value, out int minutes) && minutes > 0)
            return Math.Min(MaxIdleMs, minutes * 60_000L);
        ulong mixed = AutonomousBotPersonality.Mix(botId, (ulong)now);
        double roll = (mixed >> 11) / (double)(1UL << 53);
        return MinIdleMs + (long)(roll * (MaxUnnamedIdleMs - MinIdleMs));
    }

    /// <summary>
    /// A bot's own chat line: a "brb" starts its time away, a "back" ends it. Called only for lines a bot speaks.
    /// </summary>
    public static void NoteOwnLine(GameBot bot, string text, long now) => NoteOwnLine(bot?.DatabaseID ?? 0, text, now, bot);

    /// <summary>The same by id (tests, and the bot object when known): a note without the bot object holds nobody.</summary>
    public static void NoteOwnLine(long botId, string text, long now, GameBot bot = null)
    {
        if (botId <= 0 || string.IsNullOrWhiteSpace(text))
            return;
        long idle = IdleMilliseconds(text, botId, now);
        if (idle > 0)
        {
            if (IdleUntil.Count > 2_048)
                IdleUntil.Clear();
            IdleUntil[botId] = (bot, now + idle);
            if (Log.IsInfoEnabled) Log.Info($"BOT_BRB_IDLE id={botId} seconds={idle / 1000}");
        }
        else if (AutonomousChatEngagement.SaysBack(text) && IdleUntil.TryRemove(botId, out _))
            if (Log.IsInfoEnabled) Log.Info($"BOT_BRB_RESUME id={botId} reason=back");
    }

    /// <summary>Whether the bot's own "brb" holds it now, from plain values. Pure.</summary>
    public static bool Holds(long until, long now, bool groupFighting, bool hit) =>
        until > 0 && now < until && !groupFighting && !hit;

    /// <summary>Whether this kind of bot may be held by its "brb": an autonomous gamebot with nothing that can't wait. Pure.</summary>
    public static bool Applies(bool autonomousGamebot, bool companion, bool mustNotWait) =>
        autonomousGamebot && !companion && !mustNotWait;

    /// <summary>What a bot that said "brb" does while it is away.</summary>
    public enum AwayKind
    {
        /// <summary>Not away: the brain runs as usual.</summary>
        None,
        /// <summary>Away, outside a player's group: it stands still and does nothing.</summary>
        StandStill,
        /// <summary>
        /// Away in a group with a real player (owner, 2026-12-04, #486 decision A): it stays on follow, as a player on /follow
        /// did when afk, but takes no pulls, no fights and no casts.
        /// </summary>
        FollowOnly,
    }

    /// <summary>The kind of time away a bot has: follow only in a group with a real player, else stand still. Pure.</summary>
    public static AwayKind KindFor(bool inPlayersGroup) => inPlayersGroup ? AwayKind.FollowOnly : AwayKind.StandStill;

    /// <summary>
    /// The brain's question each think: whether the bot is away now, and how (<see cref="AwayKind"/>). Ends the time away when
    /// it ran out, the bot is hit, its group fights, or it is a bot this does not apply to.
    /// </summary>
    public static AwayKind Away(GameBot bot)
    {
        if (bot == null || IdleUntil.IsEmpty || !IdleUntil.TryGetValue(bot.DatabaseID, out var note) || !ReferenceEquals(note.Bot, bot))
            return AwayKind.None;
        long until = note.Until;
        long now = GameLoop.GameLoopTime;
        bool groupFighting = bot.Group?.GetMembersInTheGroup() is { } members &&
            System.Linq.Enumerable.Any(members, member => member.IsAlive && member.InCombat);
        bool applies = Applies(bot.IsAutonomousWorldBot, bot.IsPlayerCompanion || bot.IsTemporaryGroupHelper,
            bot.IsOnStableMasterRoute || BotSiegeRuntime.Assigned(bot) ||
            bot.TempProperties.GetProperty<GameRelic>(GameRelic.PLAYER_CARRY_RELIC_WEAK) != null);
        if (applies && Holds(until, now, groupFighting, bot.InCombat))
            return KindFor(bot.IsPlayerLedGroup || bot.Group != null && AutonomousLivingServer.GroupHasPlayer(bot.Group));
        if (IdleUntil.TryRemove(bot.DatabaseID, out _) && Log.IsInfoEnabled)
            Log.Info($"BOT_BRB_RESUME id={bot.DatabaseID} reason={(now >= until ? "time" : !applies ? "duty" : "fight")}");
        return AwayKind.None;
    }

    /// <summary>For tests: forget every bot's time away.</summary>
    public static void Clear() => IdleUntil.Clear();

    /// <summary>For tests: whether the bot's "brb" is noted.</summary>
    public static bool IsNoted(long botId) => IdleUntil.ContainsKey(botId);
}
