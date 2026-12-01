using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DOL.GS;

/// <summary>Why a gamebot doing PvE is not called to a keep defence (None: it may be).</summary>
public enum PvePullRefusal : byte
{
    None = 0,
    /// <summary>A companion, temporary helper or hired companion, or anything that is not an autonomous gamebot.</summary>
    NotAGamebot,
    /// <summary>Bots never play class 63.</summary>
    CustomClass,
    /// <summary>Another realm's bot.</summary>
    OtherRealm,
    /// <summary>Dead, or not in the world.</summary>
    NotInPlay,
    /// <summary>Already called to a defence.</summary>
    AlreadyPulled,
    /// <summary>Not on a PvE task (RvR bots answer the call the usual way; battleground tours are left alone).</summary>
    NotOnPve,
    /// <summary>Not the level a keep defence takes (the defence recruiting takes level 50 only).</summary>
    WrongLevel,
    /// <summary>In a player's group, or on a player's duty.</summary>
    PlayerGroup,
    /// <summary>On a realm raid, or reserved for one.</summary>
    RealmRaid,
    /// <summary>Leased to some other duty.</summary>
    OtherDuty,
    /// <summary>In a bot group: a PvE party mid-task (a camp, a dungeon pull).</summary>
    Grouped,
    /// <summary>A town beggar or role-play character.</summary>
    SpecialRole,
    /// <summary>The schedule is sending it home.</summary>
    LeavingSoon,
    /// <summary>In combat.</summary>
    InCombat,
    /// <summary>Crafting at a station in its task break, not yet done.</summary>
    Crafting,
    /// <summary>In the middle of a PvE task: only a natural task break is a moment to call it away.</summary>
    MidTask,
    /// <summary>More than <see cref="RvrPvePull.MaximumTravelMinutes"/> away, or no way there.</summary>
    TooFar,
}

/// <summary>Where a PvE gamebot is in its task: the PvE task model's natural breaks are the moments it may be called away.</summary>
public enum PveMoment : byte
{
    /// <summary>Working a task: a camp, a dungeon, travelling for it.</summary>
    MidTask,
    /// <summary>Between two tasks (AutonomousObjectiveAssignments.IsBetweenPveTasks): training, selling, town downtime.</summary>
    TaskBreak,
    /// <summary>A group task not started yet: waiting, ungrouped, for a party to form.</summary>
    AwaitingParty,
    /// <summary>No task assigned: the last one ended and the next allocation has not come.</summary>
    NoTask,
}

/// <summary>What <see cref="RvrPvePull.Refusal"/> needs to know about one gamebot, as plain values (AutonomousRvrPvePull.FactsOf
/// reads them from the game).</summary>
public readonly record struct PvePullFacts
{
    public bool AutonomousGamebot { get; init; }
    public bool Companion { get; init; }
    public eCharacterClass Class { get; init; }
    public bool SameRealm { get; init; }
    public bool InPlay { get; init; }
    public bool AlreadyPulled { get; init; }
    public eAutonomousObjectiveKind Objective { get; init; }
    public int Level { get; init; }
    public eDutyLeaseKind Duty { get; init; }
    public bool PlayerInGroup { get; init; }
    public bool Grouped { get; init; }
    public bool OnRealmRaid { get; init; }
    public bool SpecialRole { get; init; }
    public bool LeavingSoon { get; init; }
    public bool InCombat { get; init; }
    public bool Crafting { get; init; }
    public PveMoment Moment { get; init; }
    /// <summary>Estimated travel to where the call is (the keep, or the ice-bomb eight's border-keep meetup), in minutes.</summary>
    public double TravelMinutes { get; init; }

    /// <summary>A free level-50 Albion gamebot between two PvE tasks, 3 minutes away: the simplest bot that may be called.</summary>
    public static PvePullFacts FreeAtTaskBreak => new()
    {
        AutonomousGamebot = true, Class = eCharacterClass.Wizard, SameRealm = true, InPlay = true,
        Objective = eAutonomousObjectiveKind.SoloPve, Level = RvrPvePull.RequiredLevel, Moment = PveMoment.TaskBreak, TravelMinutes = 3,
    };
}

/// <summary>
/// #603, owner's answers 132B and 134A (2026-12-01): gamebots doing PvE are called to their realm's RvR defence in special
/// cases only. Pure rules; AutonomousRvrPvePull applies them to the game.
/// <list type="bullet">
/// <item>Triggers: every attack on a relic keep, and a keep defence where the attackers outnumber the defenders present
/// or heading there by 2 to 1 or more (<see cref="Triggers"/>).</item>
/// <item>Limits: at most a quarter of the realm's PvE bots (<see cref="Room"/>), nearest first, within
/// <see cref="MaximumTravelMinutes"/> of estimated travel. They walk or ride there, never teleport.</item>
/// <item>Busy bots are never called (<see cref="Refusal"/>), and a bot is taken only at a natural break of its PvE task
/// (AGENTS.md: selling only at natural task breaks).</item>
/// <item>When the defence ends, each goes back to the PvE task it left (<see cref="PveTaskSnapshot"/>).</item>
/// <item>The same pull may fill an ice-bomb eight forming for such a defence when the realm lacks RvR bots for it.</item>
/// </list>
/// Autonomous gamebots only: companions, hired companions and players are never called.
/// </summary>
public static class RvrPvePull
{
    /// <summary>The level the keep defence recruiting takes (AutonomousRvrEventLayer.PulseDefense: level 50 only).</summary>
    public const int RequiredLevel = 50;
    /// <summary>134A: the attackers outnumber the defenders by this many to one or more.</summary>
    public const int OutnumberedRatio = 2;
    /// <summary>134A: at most one in this many of the realm's PvE bots (a quarter).</summary>
    public const int RealmShareDivisor = 4;
    /// <summary>134A: within 8 minutes of estimated travel; the PvE recruiting budget, referred to so the two can't drift.</summary>
    public const double MaximumTravelMinutes = AutonomousBotGroupCoordinator.MaximumPveRecruitmentMinutes;
    /// <summary>The assignment id prefix of a PvE bot called to a defence.</summary>
    public const string AssignmentPrefix = "pve-defence-";

    /// <summary>
    /// Whether a keep defence calls the realm's PvE bots: always for a relic keep; otherwise when the attackers number at
    /// least <see cref="OutnumberedRatio"/> times the defenders present or heading there (any attackers against none).
    /// Pure.
    /// </summary>
    public static bool Triggers(bool relicKeep, int attackers, int defenders) =>
        relicKeep || attackers > 0 && attackers >= OutnumberedRatio * Math.Max(0, defenders);

    /// <summary>The most PvE bots the realm may have called at once: a quarter of its PvE bots, rounded down. Pure.</summary>
    public static int RealmCap(int realmPveBots) => Math.Max(0, realmPveBots) / RealmShareDivisor;

    /// <summary>
    /// How many more may be called now: <paramref name="onPve"/> bots of the realm still on PvE and
    /// <paramref name="calledNow"/> already called (who count toward the quarter, and toward the PvE bots it is a quarter of).
    /// Pure.
    /// </summary>
    public static int Room(int onPve, int calledNow) =>
        Math.Max(0, RealmCap(Math.Max(0, onPve) + Math.Max(0, calledNow)) - Math.Max(0, calledNow));

    /// <summary>Where a PvE bot is in its task (<see cref="PveMoment"/>). Pure.</summary>
    public static PveMoment MomentOf(eAutonomousObjectiveKind objective, string assignmentId, bool betweenTasks, bool grouped)
    {
        if (betweenTasks)
            return PveMoment.TaskBreak;
        if (string.IsNullOrWhiteSpace(assignmentId))
            return PveMoment.NoTask;
        if (objective == eAutonomousObjectiveKind.GroupPve && !grouped)
            return PveMoment.AwaitingParty;
        return PveMoment.MidTask;
    }

    /// <summary>Why this bot is not called, or <see cref="PvePullRefusal.None"/>. Pure.</summary>
    public static PvePullRefusal Refusal(in PvePullFacts facts)
    {
        if (!facts.AutonomousGamebot || facts.Companion)
            return PvePullRefusal.NotAGamebot;
        if (facts.Class == eCharacterClass.Sluaghbinder)
            return PvePullRefusal.CustomClass;
        if (!facts.SameRealm)
            return PvePullRefusal.OtherRealm;
        if (!facts.InPlay)
            return PvePullRefusal.NotInPlay;
        if (facts.AlreadyPulled)
            return PvePullRefusal.AlreadyPulled;
        if (facts.Objective is not (eAutonomousObjectiveKind.SoloPve or eAutonomousObjectiveKind.GroupPve))
            return PvePullRefusal.NotOnPve;
        if (facts.Level != RequiredLevel)
            return PvePullRefusal.WrongLevel;
        if (facts.PlayerInGroup || BotDutyLeaseRules.IsPlayerKind(facts.Duty))
            return PvePullRefusal.PlayerGroup;
        if (facts.OnRealmRaid || facts.Duty == eDutyLeaseKind.RealmRaid)
            return PvePullRefusal.RealmRaid;
        if (facts.Duty != eDutyLeaseKind.None)
            return PvePullRefusal.OtherDuty;
        if (facts.Grouped)
            return PvePullRefusal.Grouped;
        if (facts.SpecialRole)
            return PvePullRefusal.SpecialRole;
        if (facts.LeavingSoon)
            return PvePullRefusal.LeavingSoon;
        if (facts.InCombat)
            return PvePullRefusal.InCombat;
        if (facts.Crafting)
            return PvePullRefusal.Crafting;
        if (facts.Moment == PveMoment.MidTask)
            return PvePullRefusal.MidTask;
        if (double.IsNaN(facts.TravelMinutes) || facts.TravelMinutes > MaximumTravelMinutes)
            return PvePullRefusal.TooFar;
        return PvePullRefusal.None;
    }

    /// <summary>Whether this bot may be called. Pure.</summary>
    public static bool MayPull(in PvePullFacts facts) => Refusal(facts) == PvePullRefusal.None;

    /// <summary>
    /// The bots to call, nearest first: the indices of <paramref name="travelMinutes"/> (bots that
    /// <see cref="MayPull"/> already passed), at most <paramref name="room"/>. Pure.
    /// </summary>
    public static int[] Nearest(IReadOnlyList<double> travelMinutes, int room) =>
        room <= 0 || travelMinutes == null
            ? []
            : Enumerable.Range(0, travelMinutes.Count).OrderBy(i => travelMinutes[i]).ThenBy(i => i).Take(room).ToArray();

    /// <summary>
    /// The objective a called bot holds while it defends: an RvR task named for the defence, with a backstop expiry
    /// (<see cref="AutonomousObjectiveAssignments.MaximumRvrTenure"/>) in case the return never comes (a restart). The camp,
    /// target and destination of its PvE task are cleared; <see cref="PveTaskSnapshot"/> holds them for the return. Pure.
    /// </summary>
    public static void SwitchToDefence(OfflineWorldBotRecord record, string assignmentId, string place, DateTime utcNow)
    {
        if (record == null)
            return;
        record.ObjectiveKind = eAutonomousObjectiveKind.RvR.ToString();
        record.ObjectiveAssignmentId = assignmentId;
        record.ObjectiveAssignedUtc = utcNow.ToString("O");
        record.ObjectiveExpiresUtc = utcNow.Add(AutonomousObjectiveAssignments.MaximumRvrTenure).ToString("O");
        record.ObjectivePveMode = string.Empty;
        record.ObjectivePveKills = 0;
        record.ObjectivePveKillTarget = 0;
        record.ObjectivePhase = $"Called from PvE to defend {place}";
        record.ObjectiveProgress = "Back to the PvE task when the defence ends";
        record.CurrentCampId = string.Empty;
        record.TargetName = string.Empty;
        record.TravelDestination = string.Empty;
    }

    /// <summary>
    /// Whether a record's task is a defence call (<see cref="AssignmentPrefix"/>) that no live call holds any more: after a
    /// restart the PvE task it left is gone with the server's memory, so the call ends at once (the bot then draws a PvE task)
    /// instead of keeping the bot in RvR until its backstop expiry. Pure.
    /// </summary>
    public static bool IsOrphanedCall(string assignmentId, bool held) =>
        !held && assignmentId?.StartsWith(AssignmentPrefix, StringComparison.Ordinal) == true;

    /// <summary>A UTC time moved later by <paramref name="away"/> (unchanged when empty or unreadable). Pure.</summary>
    public static string Shifted(string utc, TimeSpan away)
    {
        if (string.IsNullOrWhiteSpace(utc) || away <= TimeSpan.Zero ||
            !DateTime.TryParse(utc, null, DateTimeStyles.RoundtripKind, out DateTime time))
            return utc;
        return time.ToUniversalTime().Add(away).ToString("O");
    }
}

/// <summary>
/// The PvE task a called bot left (132B, 134A: "they go back to their PvE task"), taken from its persistent record when it is
/// called and put back when the defence ends. The task's deadline moves on by the time spent away, so the bot gets back
/// the time it had left (a task break keeps its own 30-minute limit the same way).
/// </summary>
public sealed record PveTaskSnapshot(string Kind, string AssignmentId, string AssignedUtc, string ExpiresUtc,
    string RvrEligibleUtc, string Phase, string Progress, string PveMode, int PveKills, int PveKillTarget,
    string CampId, string TargetName, string TravelDestination)
{
    /// <summary>The record's PvE task now. Pure.</summary>
    public static PveTaskSnapshot Capture(OfflineWorldBotRecord record) => record == null ? null : new(
        record.ObjectiveKind, record.ObjectiveAssignmentId, record.ObjectiveAssignedUtc, record.ObjectiveExpiresUtc,
        record.ObjectiveRvrEligibleUtc, record.ObjectivePhase, record.ObjectiveProgress, record.ObjectivePveMode,
        record.ObjectivePveKills, record.ObjectivePveKillTarget, record.CurrentCampId, record.TargetName, record.TravelDestination);

    /// <summary>Puts the task back, its deadline moved on by <paramref name="away"/>. Pure.</summary>
    public void RestoreInto(OfflineWorldBotRecord record, TimeSpan away)
    {
        if (record == null)
            return;
        record.ObjectiveKind = Kind;
        record.ObjectiveAssignmentId = AssignmentId;
        record.ObjectiveAssignedUtc = RvrPvePull.Shifted(AssignedUtc, away);
        record.ObjectiveExpiresUtc = RvrPvePull.Shifted(ExpiresUtc, away);
        record.ObjectiveRvrEligibleUtc = RvrEligibleUtc;
        record.ObjectivePhase = Phase;
        record.ObjectiveProgress = Progress;
        record.ObjectivePveMode = PveMode;
        record.ObjectivePveKills = PveKills;
        record.ObjectivePveKillTarget = PveKillTarget;
        record.CurrentCampId = CampId;
        record.TargetName = TargetName;
        record.TravelDestination = TravelDestination;
    }
}
