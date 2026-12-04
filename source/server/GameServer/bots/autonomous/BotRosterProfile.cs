using System;
using System.Collections.Generic;
using System.Globalization;
using DOL.Database;
using DOL.Database.Attributes;

namespace DOL.GS;

/// <summary>
/// #1084: one row per autonomous gamebot with its personality and skill tier, for the launcher's roster
/// (<see cref="BotRosterProfile"/>). Its own table, not columns on offline_world_bots: the launcher writes that table with
/// an explicit INSERT, so its columns stay as they are (UT_EconomySeamsDefaults).
/// </summary>
[DataTable(TableName = BotRosterProfile.TableName)]
public sealed class OfflineBotRosterProfileRecord : DataObject, ILivingServerRow
{
    public DataObject CopyForSave() => (OfflineBotRosterProfileRecord)MemberwiseClone();

    /// <summary>The gamebot's id (offline_world_bots.BotId).</summary>
    [DataElement(AllowDbNull = false, Unique = true)] public long BotId { get; set; }
    /// <summary>Leveler, Socialite, Daredevil, Explorer, Crafter or "No Lifer".</summary>
    [DataElement(AllowDbNull = false, Varchar = 16)] public string PersonalityType { get; set; } = string.Empty;
    /// <summary>"c,r,s,p,ch": Curiosity, Risk, Sociability, Patience, Chattiness, each 0-9 ("2,5,4,8,3").</summary>
    [DataElement(AllowDbNull = false, Varchar = 16)] public string PersonalityTraits { get; set; } = string.Empty;
    /// <summary>Casual, Average or Veteran.</summary>
    [DataElement(AllowDbNull = false, Varchar = 16)] public string SkillTier { get; set; } = string.Empty;
    /// <summary>When a value last changed (round-trip "O" UTC).</summary>
    [DataElement(AllowDbNull = false)] public string UpdatedUtc { get; set; } = string.Empty;
}

/// <summary>
/// #1084: a gamebot's personality and skill tier, kept in offline_bot_roster_profile (one row per gamebot, keyed by its id)
/// from the same save point as its status row (GameBot.PrepareAutonomousStateSnapshot), so the launcher's roster reads one
/// source of truth instead of copying the server's formulas.
/// <list type="bullet">
/// <item><c>PersonalityType</c>: <see cref="AutonomousBotPersonality.DisplayName"/> of <see cref="AutonomousBotPersonality.TypeFor"/>:
/// Leveler, Socialite, Daredevil, Explorer, Crafter or "No Lifer".</item>
/// <item><c>PersonalityTraits</c>: "curiosity,risk,sociability,patience,chattiness", each 0-9, from
/// <see cref="AutonomousBotPersonality.For(long)"/> (e.g. "2,5,4,8,3"; invariant digits, no spaces).</item>
/// <item><c>SkillTier</c>: Casual, Average or Veteran: the bot's current grown tier (<see cref="BotSkill.SavedTierOf"/>).</item>
/// <item><c>UpdatedUtc</c>: when a value last changed.</item>
/// </list>
/// Autonomous gamebots only (<see cref="BotPersonKey.Of(GameBot)"/>): a companion gets no row (one it had is removed), and
/// players are never here. A gamebot has no row until it is next saved. A row is queued only when a value changed, and the
/// Living Server flush writes it off the game loop. Nothing on the server reads the values back.
/// </summary>
public static class BotRosterProfile
{
    public const string TableName = "offline_bot_roster_profile";

    internal static LivingServerTable<long, OfflineBotRosterProfileRecord> Table = new("bot roster profiles", row => row.BotId);

    /// <summary>"c,r,s,p,ch". Pure.</summary>
    public static string TraitsText(BotPersonalityTraits traits) => string.Join(",",
        traits.Curiosity.ToString(CultureInfo.InvariantCulture), traits.Risk.ToString(CultureInfo.InvariantCulture),
        traits.Sociability.ToString(CultureInfo.InvariantCulture), traits.Patience.ToString(CultureInfo.InvariantCulture),
        traits.Chattiness.ToString(CultureInfo.InvariantCulture));

    /// <summary>The three values a gamebot's row holds. Pure.</summary>
    public static (string Type, string Traits, string Tier) Values(BotPersonality personality, RvrSkillTier tier) =>
        (AutonomousBotPersonality.DisplayName(personality.Type), TraitsText(personality.Traits), tier.ToString());

    /// <summary>Puts the values into a row; false (and the row untouched) when it already holds them. Pure.</summary>
    public static bool Fill(OfflineBotRosterProfileRecord row, BotPersonality personality, RvrSkillTier tier, string nowUtc)
    {
        if (row == null)
            return false;
        (string type, string traits, string tierText) = Values(personality, tier);
        if (row.PersonalityType == type && row.PersonalityTraits == traits && row.SkillTier == tierText)
            return false;
        row.PersonalityType = type;
        row.PersonalityTraits = traits;
        row.SkillTier = tierText;
        row.UpdatedUtc = nowUtc;
        return true;
    }

    /// <summary>
    /// The bot's values into its roster row, from its status save (GameBot.PrepareAutonomousStateSnapshot): queued only when
    /// a value changed. A companion's row is removed.
    /// </summary>
    public static void Write(GameBot bot)
    {
        if (bot == null || bot.DatabaseID <= 0)
            return;
        if (BotPersonKey.Of(bot).IsNone)
        {
            Table.Remove(bot.DatabaseID);
            return;
        }
        Write(bot.DatabaseID, AutonomousBotPersonality.For(bot.DatabaseID), BotSkill.SavedTierOf(bot));
    }

    /// <summary>One gamebot's values into its row (queued for the flush when a value changed).</summary>
    public static void Write(long botId, BotPersonality personality, RvrSkillTier tier)
    {
        if (botId <= 0)
            return;
        (string type, string traits, string tierText) = Values(personality, tier);
        if (Table.TryGet(botId, out OfflineBotRosterProfileRecord current) &&
            current.PersonalityType == type && current.PersonalityTraits == traits && current.SkillTier == tierText)
            return;
        string now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        Table.Change(botId, () => new OfflineBotRosterProfileRecord { BotId = botId }, row => Fill(row, personality, tier, now));
    }

    /// <summary>The row of a gamebot, if it has one (tests and tools).</summary>
    public static bool TryGet(long botId, out OfflineBotRosterProfileRecord row) => Table.TryGet(botId, out row);

    /// <summary>The saved rows (server start), so a save updates its row instead of adding a second one.</summary>
    public static void Load(IEnumerable<OfflineBotRosterProfileRecord> rows) => Table.Load(rows);

    /// <summary>Writes queued rows (the Living Server flush).</summary>
    public static void Flush(bool wait = false) => Table.Flush(wait);

    /// <summary>For tests: a fresh table that writes to <paramref name="database"/> (null: writes nothing).</summary>
    public static void ResetForTests(IObjectDatabase database = null) =>
        Table = new LivingServerTable<long, OfflineBotRosterProfileRecord>("bot roster profiles", row => row.BotId,
            database: () => database);
}
