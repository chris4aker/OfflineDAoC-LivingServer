namespace DOL.GS;

/// <summary>
/// #600 step 4 (owner 106A): the keep-defence profile. A committed defender at its own realm's keep runs the group plan's
/// assist train, crowd control, interrupts and peel on the attackers in range, from the post the keep defence gave it
/// (AutonomousWorldBotController.HoldDefensiveKeepPost: walls, gate, interior). Period: defenders fought from the walls with
/// bows and spells and casters held the lord's door (docs/rvr-audit-1.2.3/reference.md 5.5). The plan's positioning moves
/// (backline, spread, escort, kite) are open-field steps and would walk a defender off its post, so a defender takes none.
/// A group at its keep fights on (101B, <see cref="RvrDisengage.HoldsAtTheKeep"/>), and so does a lone defender (owner
/// 2026-12-02, <see cref="RvrDisengage.DefendsItsKeep"/>). Pure.
/// </summary>
public static class RvrKeepDefense
{
    /// <summary>Whether a bot of this profile takes the plan's positioning moves: not a keep defender at its keep.</summary>
    public static bool TakesPlaceMoves(RvrTacticsProfile profile) => profile != RvrTacticsProfile.KeepDefense;
}
