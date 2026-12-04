namespace DOL.GS;

/// <summary>
/// #600 step 5 (owner 107A, 2026-12-01): the player's-group fight profile (<see cref="RvrTacticsProfile.PlayerGroup"/>).
/// Autonomous gamebots in a group with a real player run the group plan with the player as main assist: "They take his
/// target, crowd-control the others, and cross-cover heals. They never override the player's choices, and a player who
/// stops attacking ends the call." Period: "Nominate a tank from your group as the main assist" and "/assist the main
/// assist" (Frontier Herald, Nov 2003; docs/rvr-audit-1.2.3/reference.md 3.2): in a group with a person in it, the
/// person is that main assist.
/// <list type="bullet">
/// <item>The call is the player's own target, while he attacks or casts at it (<see cref="Call"/>); the plan never picks a
/// target of its own, never takes a battlegroup's call, and a player who stops attacking ends the call
/// (<see cref="PlanAssist"/>).</item>
/// <item>Crowd control and interrupts run only while there is a call (<see cref="PlanRunsControl"/>): the bots never
/// start a fight the player did not start. The crowd-control plan already leaves the call alone.</item>
/// <item>The stance stays Engage (<see cref="RvrEngagement.PlanStance"/>): no size-up fall-back and no stance retreat;
/// the player retreats with the "retreat" order. No opener either (<see cref="RvrOpener"/>).</item>
/// <item>Peel, places, the companion formation, the first pick and the threat gate stay with the player's group's own
/// code (#663, #664, #665, #667: peel guards the player first, formation around him, his orders): <see cref="PlanMoves"/>
/// is false for this profile. The plan's own bomb too: the player's "pbaoe" order owns it (<see cref="PlanBombs"/>).</item>
/// <item>A group order the player gave (attack, focus, cc, kite, retreat ...) owns the targets while it lasts
/// (<see cref="DefersTo"/>).</item>
/// </list>
/// Companions (/spawn helpers, hired companions, /bot companions) are not in this profile; they are <see cref="RvrTacticsProfile.Off"/>.
/// Pure.
/// </summary>
public static class RvrPlayerGroupProfile
{
    /// <summary>
    /// The real player of the board's group: the group's leader when he is a player, else the first player member; null
    /// when no player is on the board (a bot-only group). Pure.
    /// </summary>
    public static RvrCombatant Player(RvrFightBoard board, RvrFieldFacts facts)
    {
        if (board == null)
            return null;
        facts ??= RvrFieldFacts.Empty;
        RvrCombatant first = null;
        foreach (RvrCombatant member in RvrAssist.Heads(board))
        {
            if (!member.IsPlayer)
                continue;
            if (facts.Member(member).IsLeader)
                return member;
            first ??= member;
        }
        return first;
    }

    /// <summary>Whether a real player is on the board's group (the plan then follows him). Pure.</summary>
    public static bool Leads(RvrFightBoard board) => Player(board, null) != null;

    /// <summary>
    /// The player's call: the enemy on the board he has targeted while he swings at it or casts, or null (he is not
    /// attacking, or his target is no listed enemy). His choice stands even on a mezzed or out-of-reach enemy. Pure.
    /// </summary>
    public static RvrCombatant Call(RvrCombatant player, RvrFightBoard board)
    {
        if (player?.Target == null || board == null || !(player.Attacking || player.Casting))
            return null;
        foreach (RvrCombatant enemy in board.Enemies)
            if (enemy != null && ReferenceEquals(enemy.Living, player.Target))
                return enemy;
        return null;
    }

    /// <summary>
    /// The assist step for a player's group: the player is main assist and his target is the call. A call already on
    /// that target keeps its time (the members' follow delays don't start again); no call when he is not attacking. Pure.
    /// </summary>
    public static RvrFightPlan PlanAssist(RvrFightPlan plan, RvrFightBoard board, RvrCombatant player, long now)
    {
        if (plan == null)
            return null;
        RvrCombatant call = Call(player, board);
        if (call == null)
        {
            // No call: the player is still the main assist, and nobody else's target is called.
            RvrFightPlan cleared = RvrAssist.Cleared(plan);
            return player?.Living == null ? cleared : cleared with { MainAssist = player.Living };
        }
        return ReferenceEquals(plan.CalledTarget, call.Living) && ReferenceEquals(plan.MainAssist, player.Living)
            ? plan with { CallFromBattlegroup = false }
            : plan with
            {
                MainAssist = player.Living,
                CalledTarget = call.Living,
                CalledAt = ReferenceEquals(plan.CalledTarget, call.Living) ? plan.CalledAt : now,
                CallFromBattlegroup = false,
            };
    }

    /// <summary>
    /// Whether the crowd-control and interrupt steps run for this board: always for a bot-only group; for a player's
    /// group only while the player has a call up (a player who stops attacking ends the bots' part of the fight). Pure.
    /// </summary>
    public static bool PlanRunsControl(RvrFightPlan plan, RvrFightBoard board) =>
        plan?.CalledTarget != null || !Leads(board);

    /// <summary>
    /// Whether the plan moves this bot itself (peel, protection, places, a healer's kite, the stance's threat gate, the
    /// sight size-up, the first pick): every profile but the player's group, whose own code moves the bots. Pure.
    /// </summary>
    public static bool PlanMoves(RvrTacticsProfile profile) => profile != RvrTacticsProfile.PlayerGroup;

    /// <summary>
    /// Whether the plan's own point-blank bomb (BotBrain.RvrBomb: the bomber walks in as the first mez wears off) runs:
    /// every profile but the player's group, where the player's "pbaoe" order (#667 step 2c) owns the bomb and its veto. Pure.
    /// </summary>
    public static bool PlanBombs(RvrTacticsProfile profile) => profile != RvrTacticsProfile.PlayerGroup;

    /// <summary>Whether the player's-group formation (#665) places this bot: when the plan is off for it, or it is in the player's group. Pure.</summary>
    public static bool KeepsPlayersFormation(RvrTacticsProfile profile) =>
        profile is RvrTacticsProfile.Off or RvrTacticsProfile.PlayerGroup;

    /// <summary>Whether a group order the player gave owns the bot's targets now (the plan's call waits until it ends). Pure.</summary>
    public static bool DefersTo(GroupOrder order) => order != GroupOrder.None;
}
