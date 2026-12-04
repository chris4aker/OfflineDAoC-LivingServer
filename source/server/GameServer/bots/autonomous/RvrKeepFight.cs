namespace DOL.GS;

/// <summary>
/// #600 steps 3-4 (owner 106A): the keep fight profiles. A committed siege fighter at the keep it attacks
/// (<see cref="RvrTacticsProfile.KeepAttack"/>) and a committed defender at its keep (<see cref="RvrTacticsProfile.KeepDefense"/>)
/// run the group plan of the open field: the assist train, crowd control with immunity, interrupts, peel. Period: a keep fell
/// to 1-3 groups with rams and its defenders fought from the walls (docs/rvr-audit-1.2.3/reference.md 5.2, 5.4, 5.5), and
/// those groups fought as eights did (3.2-3.7). What stays the keep's own:
/// <list type="bullet">
/// <item>A group at a keep fight fights on there (owner 101B): no stance retreat (<see cref="RvrDisengage.HoldsAtTheKeep"/>)
/// and no sight size-up fall-back (<see cref="SizesUpOnSight"/>).</item>
/// <item>The plan calls enemy people and pets only, never a guard, door or lord; a chase ends inside an enemy keep's guard
/// reach (<see cref="RvrChaseLeash.GuardReach"/>).</item>
/// </list>
/// Pure.
/// </summary>
public static class RvrKeepFight
{
    /// <summary>Whether a group of this profile sizes up the enemy on sight and may fall back from it: not at a keep fight.</summary>
    public static bool SizesUpOnSight(RvrTacticsProfile profile) =>
        profile is not (RvrTacticsProfile.KeepAttack or RvrTacticsProfile.KeepDefense);
}
