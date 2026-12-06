namespace DOL.GS;

/// <summary>
/// #600 step 2 (owner 105A, 2026-12-01): the battleground fight profile. Autonomous gamebots in a battleground keep
/// assault (gathering for the wave, holding at the keep rally, storming; <see cref="RvrTacticsProfile.Battleground"/>) run
/// the group plan of the open field: the assist train, crowd control with immunity, interrupts, peel, positioning, the
/// stance with its retreat to the guards (#533). Period: a battleground was a small frontier whose keep was taken like a
/// small frontier keep, by groups (docs/rvr-audit-1.2.3/reference.md 1.9, 5.2), and its groups fought as eights did
/// (3.2-3.7). Two things stay the wave's own:
/// <list type="bullet">
/// <item>What a held bot may fight: the one gather-hold rule (AutonomousRvrEventLayer.MusterAllowsFight). A gatherer or
/// rally holder fights only what comes at the muster or what its rally posted, a stormer by the storm's rule. The plan's
/// call, interrupt and crowd-control subjects and its opener are taken only on an enemy the hold allows, so the plan never
/// pulls a bot off its muster and the combat drop never has to undo the plan.</item>
/// <item>The storm: its gate and lord targeting stay with the storm controller (the plan calls only enemy people and pets),
/// and a stormer does not take the stance's retreat; it fights on, as a losing siege does (owner 101B, #533).</item>
/// </list>
/// Pure.
/// </summary>
public static class RvrBattlegroundProfile
{
    /// <summary>
    /// Whether the plan may send a bot of <paramref name="profile"/> at an enemy: <paramref name="holdAllows"/> is the gather
    /// hold's answer for this bot and enemy (null: no controller to ask, as for a test bot). Only the battleground profile is
    /// bound by the hold; the field plan decides alone, as before.
    /// </summary>
    public static bool PlanMayGoFor(RvrTacticsProfile profile, bool? holdAllows) =>
        profile != RvrTacticsProfile.Battleground || holdAllows != false;

    /// <summary>Whether a bot of <paramref name="profile"/> takes its group stance's own retreat order: not a battleground stormer.</summary>
    public static bool HeedsStanceRetreat(RvrTacticsProfile profile, bool storming) =>
        !(profile == RvrTacticsProfile.Battleground && storming);
}
