using System;
using System.IO;
using DAoCLivingServer.Configuration;

namespace DOL.GS;

public static class AutonomousBotGoalPolicy
{
    public static BotGoalSettings Settings { get; private set; } = BotGoalSettings.Defaults;
    public const string OverrideVariable = "OFFLINE_DAOC_BOT_GOALS";
    /// <summary>
    /// True when a goals file was loaded (the server's bot-goals.json, or the test override). Since 1.2.3 (#669; owner,
    /// 2026-11-26: no file means saved defaults) it changes no goal behaviour: a world without a file follows
    /// <see cref="Settings"/> (then <see cref="BotGoalSettings.Defaults"/>, as the launcher shows them) everywhere a
    /// world with a saved defaults file does, task breaks and the one-minute pass included. It only decides
    /// <see cref="Source"/> (the BOT_GOALS row's <c>source=</c>) and the logging. Don't branch goal logic on it.
    /// </summary>
    public static bool IsConfigured { get; private set; }
    /// <summary>Where <see cref="Settings"/> came from at the last Initialize: "file", "override" or "defaults".</summary>
    public static string Source { get; private set; } = "defaults";
    /// <summary>The server's own goals file (bot-goals.json), as the last Initialize found it; null before.</summary>
    public static string ServerFilePath { get; private set; }
    private static string _loadedPath;

    // One startup read only. Never poll settings or query the database on AI turns.
    public static void Initialize(string serverDirectory)
    {
        string path = Path.Combine(serverDirectory, BotGoalSettings.FileName);
        ServerFilePath = path;
        // Test runs may point at their own goals file so the owner's saved launcher setting
        // (bot-goals.json) is never edited for a test.
        string overridePath = Environment.GetEnvironmentVariable(OverrideVariable);
        bool overridden = false;
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
        {
            path = overridePath;
            overridden = true;
            try { DOL.Logging.LoggerManager.Create(typeof(AutonomousBotGoalPolicy)).Warn($"BOT_GOALS_OVERRIDE using {overridePath} instead of {BotGoalSettings.FileName}"); }
            catch (NullReferenceException) { /* no logger yet (unit tests): logging only */ }
        }
        _loadedPath = path;
        Settings = BotGoalSettings.Load(path); // Reject corruption rather than silently ignoring 0% exclusions.
        IsConfigured = File.Exists(path);
        Source = !IsConfigured ? "defaults" : overridden ? "override" : "file";
        LivingRows.Emit(BotGoalRows.Startup(Source, Settings, "start"));
    }

    /// <summary>
    /// 1.2.3 (#598, LivingServerSettingsUpgrade): the server's own bot-goals.json moves to the new default shares when it
    /// still holds exactly the 1.2.2 defaults, then the policy reloads it. A test override file is never touched, nor any
    /// file with other values (the player's own). Runs at start-up before any bot plays. True when the file was rewritten.
    /// </summary>
    public static bool UpgradeUntouchedDefaults()
    {
        if (ServerFilePath == null || !string.Equals(_loadedPath, ServerFilePath, StringComparison.Ordinal) ||
            !BotGoalSettings.UpgradeUntouchedDefaults(ServerFilePath))
            return false;
        Settings = BotGoalSettings.Load(ServerFilePath);
        IsConfigured = true;
        Source = "file";
        LivingRows.Emit(BotGoalRows.Startup(Source, Settings, "upgrade"));
        return true;
    }

    /// <summary>
    /// #857 (owner, 2026-12-01: "I feel like 45-49 should RvR, and 36-44 goes PvE"): the lowest level below 50 whose RvR
    /// share goes to the frontier. 36-44 play it as PvE; 20-35 in their battleground.
    /// </summary>
    public const int FrontierRvrMinimumLevel = 45;

    /// <summary>#857: a level with no battleground bracket below <see cref="FrontierRvrMinimumLevel"/> (36-44), whose RvR share is PvE.</summary>
    public static bool RvrShareIsPve(int level) =>
        level < FrontierRvrMinimumLevel && !BattlegroundBrackets.LevelHasBracket(level);

    /// <summary>
    /// The Bot Goals row as it applies at <paramref name="level"/>. #857 (owner decision 1B, 2026-11-29): a gamebot whose
    /// level has a battleground bracket (15-35) plays its row's RvR share in that bracket's battleground, not the frontier
    /// (rc.3: 480 deaths of level 20-24 bots in the frontiers, 470 of them to level 50s), so there the RvR share is added to
    /// the battleground share and RvR is 0. Owner, 2026-12-01: at 36-44 the RvR share is PvE, split by the row's solo/group
    /// shares (all solo when both are 0). 45-49 and 50 keep the row as saved: the frontier.
    /// </summary>
    public static BotGoalWeights WeightsForLevel(int level)
    {
        BotGoalWeights row = Settings.ForLevel(level);
        if (row.RvR <= 0) return row;
        if (BattlegroundBrackets.LevelHasBracket(level))
            return row with { RvR = 0, Battlegrounds = row.Battlegrounds + row.RvR };
        if (!RvrShareIsPve(level)) return row;
        int pve = row.SoloPve + row.GroupPve;
        int toSolo = pve == 0 ? row.RvR : (int)Math.Round(row.RvR * (double)row.SoloPve / pve, MidpointRounding.AwayFromZero);
        return row with { RvR = 0, SoloPve = row.SoloPve + toSolo, GroupPve = row.GroupPve + row.RvR - toSolo };
    }

    /// <summary>#857: may a gamebot of this level take the RvR goal, which always means the frontier? Only at 45-50.</summary>
    public static bool AllowsFrontierRvr(int level) => WeightsForLevel(level).RvR > 0;

    /// <summary>
    /// Draws a goal from the Bot Goals row as it applies at <paramref name="level"/>. Without <paramref name="random"/> the
    /// draw comes from <see cref="BotRandom"/> (#966): unseeded in game, as before; inside the fight rehearsal's seeded scope
    /// it follows the seed. Since #857 a level-35 gamebot loaded with the RvR goal draws here from its constructor
    /// (<see cref="ReconcileSavedAssignment"/>), so an unseeded draw gave the battleground storm's stormers other goals on
    /// each run of one seed.
    /// </summary>
    public static eAutonomousObjectiveKind Choose(int level, Random random = null, bool excludeGroup = false,
        bool excludeBattlegrounds = false) =>
        (eAutonomousObjectiveKind)WeightsForLevel(level).Choose((random ?? BotRandom.Current).NextDouble(), excludeGroup,
            excludeBattlegrounds || !BattlegroundBrackets.LevelHasBracket(level));

    // A battleground goal also needs a bracket for the level (15-35); level is the only battleground limit.
    // #857: below 45 RvR is never allowed (its share is the battleground's at 15-35, PvE at 36-44; WeightsForLevel).
    public static bool Allows(int level, eAutonomousObjectiveKind kind) =>
        WeightsForLevel(level).Allows((int)kind) &&
        (kind != eAutonomousObjectiveKind.Battleground || BattlegroundBrackets.LevelHasBracket(level));

    public static eAutonomousObjectiveKind EnsureAllowed(int level, eAutonomousObjectiveKind kind) =>
        Allows(level, kind) ? kind : Choose(level);

    // Called before an autonomous actor can enter the world. Keep inventory,
    // position, XP and valid saved task clocks; discard only a now-disabled task.
    // #669 (owner, 2026-11-26): with or without a file, the same path. Without one the defaults decide what is
    // disabled, and the RvR marker cleared here includes PveCompletionRequired, which a world that ran an earlier build
    // may still hold for a bot just off an RvR tour (nothing reads it any more; clearing it keeps the record clean).
    public static bool ReconcileSavedAssignment(OfflineWorldBotRecord record)
    {
        if (record == null) return false;
        bool changed = false;
        if (!string.IsNullOrEmpty(record.ObjectiveRvrEligibleUtc))
        {
            record.ObjectiveRvrEligibleUtc = string.Empty;
            changed = true;
        }
        if (!AutonomousObjectiveAssignments.IsBetweenPveTasks(record) &&
            !Allows(record.Level, AutonomousObjectiveAssignments.Parse(record.ObjectiveKind)))
        {
            record.ObjectiveKind = Choose(record.Level).ToString();
            record.ObjectiveAssignmentId = string.Empty;
            record.ObjectiveAssignedUtc = record.ObjectiveExpiresUtc = string.Empty;
            record.CurrentCampId = record.TargetName = record.TravelDestination = string.Empty;
            record.ObjectivePhase = "Choosing a goal using Bot Goals Setting";
            changed = true;
        }
        if (changed) record.Dirty = true;
        return changed;
    }
}
