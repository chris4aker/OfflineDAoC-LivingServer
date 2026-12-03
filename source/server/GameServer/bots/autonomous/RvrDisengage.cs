namespace DOL.GS;

/// <summary>#533 step 3: which way of leaving a fight <see cref="RvrDisengage.Decide"/> applied.</summary>
public enum RvrDisengageProfile : byte
{
    /// <summary>No flee rule applies (a group the stance planner has not called back): it fights on.</summary>
    None = 0,
    /// <summary>A PvE party calls RUN (veteran review M6; <see cref="BotGroupRetreat.ShouldRun"/>).</summary>
    PartyRun,
    /// <summary>The open-field stance's retreat (1.2 WP4): to the nearest friendly keep, portal keep or milegate (#533 step 2).</summary>
    FieldStance,
    /// <summary>A gamebot on its own leaves a fight it is losing, or a stealther whose opener lost its edge (#522).</summary>
    SoloBail,
    /// <summary>A relic carrier runs home (relic audit L4) unless it is held or cornered.</summary>
    CarrierRun,
    /// <summary>
    /// A group at a keep fight: a battleground stormer, a committed siege fighter or a keep defender. It never takes the
    /// stance's retreat and fights on at the keep until it dies (owner 101B, 2026-12-01: no fall-back to the siege camp).
    /// </summary>
    SiegeHold,
    /// <summary>
    /// #600 step 4 (owner 2026-12-02, #1000): a lone gamebot defending its own realm's keep, at that keep, that is losing
    /// fights on, like a group under 101B. A lone attacker at a keep still takes the solo bail.
    /// </summary>
    KeepHold,
}

/// <summary>What <see cref="RvrDisengage.Decide"/> decided: the profile it applied, whether the bot runs, and why.</summary>
public readonly record struct RvrDisengageDecision(RvrDisengageProfile Profile, bool Run, string Reason);

/// <summary>
/// The facts of one flee question, as plain values. Each caller fills the facts of its own question: the relic carrier's
/// controller the carrier facts, the PvE party check the party's, the stance hook the group's profile and the planner's
/// call, the brain's solo look the solo bot's own.
/// </summary>
public readonly record struct RvrDisengageFacts
{
    /// <summary>The bot's fight profile (<see cref="RvrTacticsScope.ProfileOf(GameBot)"/>): the bot's duty.</summary>
    public RvrTacticsProfile Profile { get; init; }
    /// <summary>The bot is in a group.</summary>
    public bool Grouped { get; init; }
    /// <summary>The group is a PvE party session (its RUN rule).</summary>
    public bool PveParty { get; init; }

    /// <summary>The bot carries a relic.</summary>
    public bool RelicCarrier { get; init; }
    /// <summary>The carrier is mezzed or stunned.</summary>
    public bool CarrierHeld { get; init; }
    /// <summary>The carrier has made no progress for a while with an enemy close by.</summary>
    public bool CarrierCornered { get; init; }

    /// <summary>The bot storms a battleground keep's lord.</summary>
    public bool Storming { get; init; }
    /// <summary>
    /// The group's stance planner called it back (an own retreat order is out). The planner weighs the contact odds, the
    /// wipes, the healers and the relays (<see cref="RvrEngagement.Decide"/>).
    /// </summary>
    public bool StanceRetreatCalled { get; init; }

    /// <summary>PvE party: uncontrolled monsters on the group.</summary>
    public int UncontrolledOnGroup { get; init; }
    /// <summary>PvE party: monsters on the group.</summary>
    public int MonstersOnGroup { get; init; }
    /// <summary>PvE party: living tanks.</summary>
    public int LivingTanks { get; init; }
    /// <summary>PvE party: living healers (not paladins).</summary>
    public int LivingHealers { get; init; }
    /// <summary>PvE party: the best healer's power, in percent.</summary>
    public int BestHealerPowerPercent { get; init; }
    /// <summary>PvE party: the lowest tank's health, in percent.</summary>
    public int LowestTankHealthPercent { get; init; }
    /// <summary>PvE party: a mezzer has a mez ready.</summary>
    public bool MezzerReady { get; init; }

    /// <summary>Solo: the bot's health, in percent.</summary>
    public int HealthPercent { get; init; }
    /// <summary>Solo: its target's health, in percent (0 when it has none).</summary>
    public int TargetHealthPercent { get; init; }
    /// <summary>Solo: how many attack it.</summary>
    public int Attackers { get; init; }
    /// <summary>Solo: a heal of its own is ready.</summary>
    public bool HealReady { get; init; }
    /// <summary>Solo: crowd control is ready.</summary>
    public bool ControlReady { get; init; }
    /// <summary>Solo: a stealther's edge is gone (<see cref="BotStealthEdge.Gone"/>: a failed opener or a second enemy).</summary>
    public bool EdgeGone { get; init; }
}

/// <summary>
/// #533 step 3 (docs/rvr-audit-1.2.3/structure.md piece F): one decision for when a gamebot leaves a fight. It replaces the
/// flee rules of structure.md 1.6 that each had their own trigger: the PvE party RUN, the field stance retreat, the solo
/// bail, the relic carrier run, and now a group at a keep's siege hold (owner 101B). The old rules keep their constants
/// and are called from here only (<see cref="BotGroupRetreat.ShouldRun"/>, <see cref="BotGroupRetreat.SoloShouldBail"/>,
/// <see cref="RvrBattlegroundProfile.HeedsStanceRetreat"/>), so a fight that ran before decides the same.
/// <para>
/// Not runs, and so not here: the PvP stalemate and unreachable breaks, the chase leash (#533 step 1) and the battleground
/// chase drop let go of one target; the siege "repel" ends an event by timer and moves no bot. Where to run is
/// <see cref="RvrRetreatPoint"/> (#533 step 2); Speed of Sound and Vanish fire as the run begins
/// (<see cref="RvrRealmActives.TrySpeedOfSoundOnRetreat"/>, <see cref="RvrRealmActives.TryVanishOnRetreat"/>).
/// Autonomous gamebots only: companions and the player's group never reach these callers' runs. Pure.
/// </para>
/// </summary>
public static class RvrDisengage
{
    public static RvrDisengageDecision Decide(in RvrDisengageFacts f)
    {
        if (f.RelicCarrier)
            return f.CarrierHeld ? new(RvrDisengageProfile.CarrierRun, false, "crowd-controlled")
                : f.CarrierCornered ? new(RvrDisengageProfile.CarrierRun, false, "blocked")
                : new(RvrDisengageProfile.CarrierRun, true, "carrier");
        if (f.PveParty)
            return new(RvrDisengageProfile.PartyRun, BotGroupRetreat.ShouldRun(f.UncontrolledOnGroup, f.MonstersOnGroup,
                f.LivingTanks, f.LivingHealers, f.BestHealerPowerPercent, f.LowestTankHealthPercent, f.MezzerReady), "party");
        if (f.Grouped)
        {
            if (!f.StanceRetreatCalled)
                return new(RvrDisengageProfile.None, false, "no call");
            if (HoldsAtTheKeep(f.Profile, f.Storming))
                return new(RvrDisengageProfile.SiegeHold, false, "fights on at the keep");
            return new(RvrDisengageProfile.FieldStance, true, "stance");
        }
        if (f.EdgeGone)
            return new(RvrDisengageProfile.SoloBail, true, "edge");
        if (DefendsItsKeep(f.Profile))
            return new(RvrDisengageProfile.KeepHold, false, "defends its keep");
        return new(RvrDisengageProfile.SoloBail, BotGroupRetreat.SoloShouldBail(f.HealthPercent, f.TargetHealthPercent,
            f.Attackers, f.HealReady, f.ControlReady), "losing");
    }

    /// <summary>
    /// #600 step 4 (owner 2026-12-02): a lone bot losing at a keep it defends (its own realm's, the KeepDefense profile)
    /// fights on; a lone attacker (KeepAttack) and everyone else keep the solo bail.
    /// </summary>
    public static bool DefendsItsKeep(RvrTacticsProfile profile) => profile is RvrTacticsProfile.KeepDefense or RvrTacticsProfile.KeepAttack;

    /// <summary>
    /// Owner 101B: a group fighting at a keep fights on there. A battleground stormer (#600 step 2), and a committed siege
    /// fighter or keep defender at its keep (the profiles #600 step 3 turns on), never take the stance's retreat.
    /// </summary>
    public static bool HoldsAtTheKeep(RvrTacticsProfile profile, bool storming) =>
        profile is RvrTacticsProfile.KeepAttack or RvrTacticsProfile.KeepDefense ||
        !RvrBattlegroundProfile.HeedsStanceRetreat(profile, storming);
}
