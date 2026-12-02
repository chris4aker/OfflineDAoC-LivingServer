using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using DOL.AI.Brain;

namespace DOL.GS;

/// <summary>
/// #603, owner's answers 132B and 134A (2026-12-01): calls gamebots doing PvE to a keep defence and sends them back to their
/// PvE task when it ends (the rules are <see cref="RvrPvePull"/>). A called bot holds an RvR task for the defence while it is
/// away (<see cref="RvrPvePull.SwitchToDefence"/>), so the existing RvR travel and defence code moves it: it walks or rides
/// to the keep, never teleports. Its PvE task waits in memory (<see cref="PveTaskSnapshot"/>) until:
/// <list type="bullet">
/// <item>its defence force is released (AutonomousObjectiveAssignments.BeginSoloAfterGroupTask calls <see cref="TryReturn"/>);</item>
/// <item>or, in a bot group, the coordinator sees the defence is over (<see cref="ReturnDue"/>) and lets it go;</item>
/// <item>or, ungrouped, the defence is over or it serves no force any more (<see cref="Sweep"/>).</item>
/// </list>
/// After a restart the memory is gone; the defence task then ends at its backstop expiry and the bot draws a new task.
/// Autonomous gamebots only: companions, hired companions and players are never called.
/// </summary>
public static class AutonomousRvrPvePull
{
    private sealed record Pull(GameBot Bot, PveTaskSnapshot Saved, string AssignmentId, string EventId, long Tick, DateTime PulledUtc);

    private static readonly ConcurrentDictionary<long, Pull> Pulled = new();

    /// <summary>A called bot that serves no defence force for this long (an ice-bomb eight that didn't form) goes back.</summary>
    public const long UnusedGraceMilliseconds = 60_000;

    /// <summary>Whether any bot is called now (one read; lets the hot paths skip the rest).</summary>
    public static bool Any => !Pulled.IsEmpty;

    public static bool IsPulled(GameBot bot) => bot != null && Pulled.ContainsKey(bot.DatabaseID);

    /// <summary>How many of the realm's bots are called now.</summary>
    public static int CalledCount(eRealm realm) => Pulled.Values.Count(pull => pull.Bot.Realm == realm);

    /// <summary>How many bots were called to this keep event and are still away (RVR_EVENT_ENDED pveCalled=).</summary>
    public static int CalledTo(string eventId) => Pulled.Values.Count(pull => pull.EventId == eventId);

    /// <summary>The realm's online autonomous gamebots on a PvE task (any level): what the quarter is a quarter of.</summary>
    public static int OnPve(IEnumerable<GameBot> roster, eRealm realm) => roster.Count(bot =>
        bot != null && bot.Realm == realm && bot.IsAutonomousWorldBot && !bot.IsTemporaryGroupHelper &&
        AutonomousObjectiveAssignments.KindFor(bot) is eAutonomousObjectiveKind.SoloPve or eAutonomousObjectiveKind.GroupPve);

    /// <summary>
    /// One gamebot's facts for <see cref="RvrPvePull.Refusal"/>, with <paramref name="travelMinutes"/> as its estimated travel
    /// to the call. Reads the game; changes nothing.
    /// </summary>
    public static PvePullFacts FactsOf(GameBot bot, eRealm realm, double travelMinutes)
    {
        if (bot == null)
            return default;
        Group group = bot.Group;
        eAutonomousObjectiveKind kind = AutonomousObjectiveAssignments.KindFor(bot);
        bool between = AutonomousObjectiveAssignments.IsBetweenPveTasks(bot);
        return new PvePullFacts
        {
            AutonomousGamebot = bot.IsAutonomousWorldBot,
            Companion = bot.IsTemporaryGroupHelper || bot.IsHiredCompanion,
            Class = (eCharacterClass)(bot.CharacterClass?.ID ?? 0),
            SameRealm = bot.Realm == realm,
            InPlay = bot.IsAlive && bot.ObjectState == GameObject.eObjectState.Active && bot.CurrentRegion != null,
            AlreadyPulled = IsPulled(bot),
            Objective = kind,
            Level = bot.Level,
            Duty = BotDutyLeases.KindOf(bot),
            PlayerInGroup = bot.IsPlayerLedGroup || group != null && group.GetPlayersInTheGroup().Count > 0,
            Grouped = group != null,
            OnRealmRaid = AutonomousRealmRaid.IsReserved(bot) || group != null && AutonomousRealmRaid.GetView(group) != null,
            SpecialRole = AutonomousBeggars.Is(bot) || AutonomousRoleplayers.Is(bot),
            LeavingSoon = AutonomousBotSchedule.LeavingSoon(bot),
            InCombat = bot.InCombat || bot.IsAttacking || (bot.Brain as BotBrain)?.HasAggro == true,
            Crafting = between && !DOL.GS.CraftingEconomy.BotServiceSeams.BreakActivitiesDone(bot),
            Moment = RvrPvePull.MomentOf(kind, bot.PersistentRecord?.ObjectiveAssignmentId, between, group != null),
            TravelMinutes = travelMinutes,
        };
    }

    /// <summary>
    /// The realm's PvE gamebots that may be called to a point, nearest first, with their travel estimate. The cheap
    /// refusals first; the travel estimate only for the rest. <paramref name="filter"/> narrows the classes (the ice-bomb
    /// eight's). Reads the game.
    /// </summary>
    public static List<(GameBot Bot, double Minutes)> Candidates(IEnumerable<GameBot> roster, eRealm realm, ushort region, int x, int y,
        Func<GameBot, bool> filter = null)
    {
        var found = new List<(GameBot Bot, double Minutes)>();
        var crossings = new Dictionary<(eRealm Realm, ushort Region), DOL.Database.DbZonePoint>();
        foreach (GameBot bot in roster ?? [])
        {
            if (bot == null || bot.Realm != realm || bot.Level != RvrPvePull.RequiredLevel || filter?.Invoke(bot) == false)
                continue;
            if (!RvrPvePull.MayPull(FactsOf(bot, realm, 0)))
                continue;
            double minutes = AutonomousWorldBotController.EstimateTravelMinutes(bot, region, x, y, crossings);
            if (RvrPvePull.MayPull(FactsOf(bot, realm, minutes)))
                found.Add((bot, minutes));
        }
        return found.OrderBy(entry => entry.Minutes).ToList();
    }

    /// <summary>
    /// Calls one PvE gamebot to the keep event <paramref name="eventId"/> (at <paramref name="place"/>): keeps its PvE task
    /// and gives it the defence's RvR task. It does not check eligibility again: the caller chose the bot with
    /// <see cref="Candidates"/> in the same pass. False only when the bot has no record, no event is named, or it is already called.
    /// </summary>
    public static bool TryPull(GameBot bot, string eventId, string place, long now)
    {
        OfflineWorldBotRecord record = bot?.PersistentRecord;
        if (record == null || string.IsNullOrEmpty(eventId) || Pulled.ContainsKey(bot.DatabaseID))
            return false;
        PveTaskSnapshot saved = PveTaskSnapshot.Capture(record);
        string assignment = $"{RvrPvePull.AssignmentPrefix}{eventId}-{bot.DatabaseID}-{now}";
        DateTime utcNow = DateTime.UtcNow;
        if (!Pulled.TryAdd(bot.DatabaseID, new Pull(bot, saved, assignment, eventId, now, utcNow)))
            return false;
        RvrPvePull.SwitchToDefence(record, assignment, place, utcNow);
        bot.MarkAutonomousStateDirty();
        AutonomousBotStatusPersistence.Queue(bot);
        return true;
    }

    /// <summary>
    /// Sends a called bot back to the PvE task it left, its deadline moved on by the time away. False when the bot was not
    /// called (the caller then carries on as before). When something else has given the bot a new task meanwhile, that
    /// task stands and only the memory of the call is dropped.
    /// </summary>
    public static bool TryReturn(GameBot bot, string reason)
    {
        if (bot == null || Pulled.IsEmpty || !Pulled.TryRemove(bot.DatabaseID, out Pull pull))
            return false;
        OfflineWorldBotRecord record = bot.PersistentRecord;
        if (record == null || !string.Equals(record.ObjectiveAssignmentId, pull.AssignmentId, StringComparison.Ordinal))
            return false;
        bot.TempProperties.RemoveProperty("RvrEventForce");
        pull.Saved.RestoreInto(record, DateTime.UtcNow - pull.PulledUtc);
        AutonomousObjectiveAssignments.ResumeGroupWait(bot);
        bot.MarkAutonomousStateDirty();
        AutonomousBotStatusPersistence.Queue(bot);
        return true;
    }

    /// <summary>Whether a called bot in a bot group is due back: the keep event it was called to is over.</summary>
    public static bool ReturnDue(GameBot bot, long now) =>
        bot != null && !Pulled.IsEmpty && Pulled.TryGetValue(bot.DatabaseID, out Pull pull) &&
        !AutonomousRvrEventLayer.IsEventRunning(pull.EventId, now);

    /// <summary>
    /// Sends back the ungrouped called bots whose defence is over, or who serve no force after
    /// <see cref="UnusedGraceMilliseconds"/>. Bots in a group are left to the coordinator (<see cref="ReturnDue"/>). Called
    /// from the defence pulse, outside the event lock.
    /// </summary>
    public static void Sweep(long now)
    {
        if (Pulled.IsEmpty)
            return;
        foreach (Pull pull in Pulled.Values.ToArray())
        {
            GameBot bot = pull.Bot;
            if (bot.Group != null)
                continue;
            bool over = !AutonomousRvrEventLayer.IsEventRunning(pull.EventId, now);
            bool unused = now - pull.Tick >= UnusedGraceMilliseconds &&
                !AutonomousRvrEventLayer.IsForceCommitted($"rvr-{bot.DatabaseID}", now);
            if (over || unused)
            {
                // Out of its defence force first (as the controller does when a task changes), and its release taken here,
                // so the controller does not later read it as a fresh task break; then back to PvE.
                AutonomousRvrEventLayer.RemoveForce($"rvr-{bot.DatabaseID}");
                AutonomousRvrEventLayer.TryConsumeRelease($"rvr-{bot.DatabaseID}", now, out _);
                TryReturn(bot, over ? "The defence it was called to has ended" : "The defence call went unanswered");
            }
        }
    }
}
