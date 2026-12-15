using System.Collections.Immutable;

namespace DOL.GS;

/// <summary>#1199 (part of #1073): how a bot group stands against an enemy group's build.</summary>
public enum RvrCounterStance : byte
{
    /// <summary>The stance the group would take without the table (today's rules). Only <see cref="RvrBuildCounter.None"/> uses it: every counter cell says HoldGround or Push (KiteMelee, today's rule against a melee-heavy enemy, still runs first beside the table and is not expressed in it).</summary>
    AsToday,
    /// <summary>Engage on the odds, never push, never chase in.</summary>
    HoldGround,
    /// <summary>Go in: watch distance and engage threshold are cut (<see cref="RvrBuildCounter.PushWatchScalePercent"/>, <see cref="RvrBuildCounter.PushEngageOddsShift"/>).</summary>
    Push,
}

/// <summary>
/// #1230 (part of #1073): what switches the stealth overlay on, for the log (RVR_COUNTER_PLAN <c>overlay=</c>). The first
/// that applies, in this order.
/// </summary>
public enum RvrOverlayTrigger : byte
{
    /// <summary>No trigger holds: the overlay is off.</summary>
    None,
    /// <summary><see cref="RvrGroupBuild.StealthGroup"/> is anywhere in the read's matches.</summary>
    Group,
    /// <summary>A stealth-class enemy seen within the window is no longer on the board (and is not known dead).</summary>
    Remembered,
    /// <summary>An assassin (Infiltrator, Shadowblade, Nightshade: a stealther that is not an archer) was seen striking a member within the window (and is not known dead): one assassin's opening strike is enough (owner, 2026-12-10).</summary>
    Strike,
}

/// <summary>
/// #1199, #1201: what the counter table says for one pair of builds. Immutable. Every "0 = as today" and "100 = as today"
/// field changes nothing at that value.
/// The kill, hold and interrupt orders read a plan (<see cref="RvrCounterBonus"/>, #1203); the pieces that wire it into the
/// stance, the leash, the spread, the peel and True Sight follow (#1073).
/// </summary>
public sealed record RvrCounterPlan
{
    public RvrCounterStance Stance { get; init; } = RvrCounterStance.AsToday;
    /// <summary>Percent of today's watch distance (100 = as today).</summary>
    public int WatchScalePercent { get; init; } = RvrBuildCounter.FullPercent;
    /// <summary>Added to the engage odds threshold (0 = as today).</summary>
    public double EngageOddsShift { get; init; }
    /// <summary>Kill-order points added for a head carrying the tag.</summary>
    public ImmutableDictionary<RvrKitTag, int> KillOrderBonus { get; init; } = ImmutableDictionary<RvrKitTag, int>.Empty;
    /// <summary>
    /// Kill-order points for an enemy seen casting a point-blank spell (0 = none). A head gets the bomber bonus once,
    /// whether it carries the Bomber tag (<see cref="KillOrderBonus"/>), was seen, or both: never both summed.
    /// </summary>
    public int SeenBomberKillBonus { get; init; }
    /// <summary>Kill-order points added for an assassin (Infiltrator, Shadowblade, Nightshade; not an archer) seen striking a member (#1234).</summary>
    public int StrikingStealtherKillBonus { get; init; }
    /// <summary>Hold-order (crowd control) points added for an assassin (not an archer) seen striking a member (#1234).</summary>
    public int StrikingStealtherHoldBonus { get; init; }
    /// <summary>Hold-order (crowd control) points added for a bomber seen casting a point-blank spell.</summary>
    public int SeenBomberHoldBonus { get; init; }
    /// <summary>Interrupt-order points added for a bomber seen casting a point-blank spell.</summary>
    public int SeenBomberInterruptBonus { get; init; }
    /// <summary>The back line's spread distance (0 = as today).</summary>
    public int BackLineSpread { get; init; }
    /// <summary>Percent of today's chase leash for melee heads (100 = as today).</summary>
    public int MeleeLeashScalePercent { get; init; } = RvrBuildCounter.FullPercent;
    /// <summary>Percent of today's chase leash for everyone else (100 = as today).</summary>
    public int OtherLeashScalePercent { get; init; } = RvrBuildCounter.FullPercent;
    /// <summary>
    /// Percent of today's chase leash, distance and time, when the target being chased is an enemy that has gone back into
    /// stealth (100 = as today).
    /// </summary>
    public int StealthTargetLeashScalePercent { get; init; } = RvrBuildCounter.FullPercent;
    /// <summary>Distance within which a peel treats an attacker as close (0 = as today).</summary>
    public int PeelCloseRadius { get; init; }
    /// <summary>True Sight is used while the read stands (its length stays as today).</summary>
    public bool TrueSightWhileRead { get; init; }
    /// <summary>A melee head this close to a seen bomber counts as its interrupter (0 = as today).</summary>
    public int MeleeInterruptRange { get; init; }
    /// <summary>The callout as a key (no chat text here); empty: none.</summary>
    public string Callout { get; init; } = "";
    /// <summary>The table row and cell this plan came from, for log rows.</summary>
    public string Source { get; init; } = "";
}

/// <summary>
/// #1199 (part of #1073): the counter table, as one pure function: our group's build against the enemy's build gives how
/// our group should fight. The owner approved the table on 2026-12-10 (#1073, #1201). The kill, hold and
/// interrupt orders read it (#1203). EVERY NUMBER BELOW IS A DESIGN VALUE approved by the owner on 2026-12-10; the period sources give
/// directions, not numbers. KiteMelee (today's rule against a melee-heavy enemy) runs first, beside the table, and is not expressed here (so the TankTrain row says HoldGround: "kite when KiteMelee fires, else hold ground, no Push").
/// </summary>
public static class RvrBuildCounter
{
    // ---- design values (approved by the owner on 2026-12-10, #1073, #1201) -----------------------------------------------
    /// <summary>The scale of a lever left as today: 100 percent (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int FullPercent = 100;
    /// <summary>Watch distance scale while pushing (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int PushWatchScalePercent = 50;
    /// <summary>Engage odds threshold shift while pushing (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const double PushEngageOddsShift = -0.05;
    /// <summary>The short chase leash, in percent: for the BombGroup default and TankTrain default cells, and for a stealth target (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int ShortLeashPercent = 50;
    /// <summary>Melee chase leash against ranged casters (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int CasterPushMeleeLeashPercent = 150;
    /// <summary>Kill-order bonus for a Singer against a tank train (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int TankTrainSingerKill = 20;
    /// <summary>Kill-order bonus for a main healer against a tank train (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int TankTrainMainHealerKill = 10;
    /// <summary>Kill-order bonus for a main healer when our group is a tank train too (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int TankTrainMirrorMainHealerKill = 35;
    /// <summary>Kill-order bonus for a bomber against a bomb group (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int BombGroupBomberKill = 30;
    /// <summary>Hold-order bonus for a seen bomber (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int SeenBomberHold = 30;
    /// <summary>Interrupt-order bonus for a seen bomber (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int SeenBomberInterrupt = 1_500;
    /// <summary>Back-line spread against a bomb group (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int BombGroupBackLineSpread = 450;
    /// <summary>Melee interrupt range when our tanks dive a bomb group (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int TanksDiveMeleeInterruptRange = 400;
    /// <summary>Kill-order bonus for a stealther seen striking a member (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int StrikingStealtherKill = 60;
    /// <summary>Hold-order bonus for a stealther seen striking a member (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int StrikingStealtherHold = 35;
    /// <summary>Peel close radius against stealthers (design value approved by the owner on 2026-12-10, #1073, #1201).</summary>
    public const int StealthPeelCloseRadius = 450;

    // ---- callout keys (the later voice piece turns them into chat) --------------------------------------------------------
    public const string CalloutTankTrainKite = "tank-train-kite";
    public const string CalloutTankTrainKillHealers = "tank-train-kill-healers";
    public const string CalloutBombSpread = "bomb-spread";
    public const string CalloutBombSpreadTanksDive = "bomb-spread-tanks-dive";
    public const string CalloutCasterPush = "caster-push";
    public const string CalloutCasterHold = "caster-hold";
    public const string CalloutStealthersStayTight = "stealthers-stay-tight";
    /// <summary>What the overlay adds to a callout key that does not already say it.</summary>
    public const string OverlayMarker = "+" + CalloutStealthersStayTight;
    /// <summary>What the overlay adds to a Source.</summary>
    public const string OverlaySourceMarker = "+stealth overlay";

    /// <summary>The plan that changes nothing.</summary>
    public static RvrCounterPlan None { get; } = new() { Source = "None" };

    /// <summary>
    /// How a group of build <paramref name="ours"/> should fight a group of build <paramref name="theirs"/>; with
    /// <paramref name="stealthOverlay"/> (<see cref="StealthOverlay"/>) the stealth counters are laid on top. Unknown,
    /// Balanced and Zerg (the odds rules) give <see cref="None"/>. Pure.
    /// </summary>
    public static RvrCounterPlan For(RvrGroupBuild ours, RvrGroupBuild theirs, bool stealthOverlay)
    {
        RvrCounterPlan plan = theirs switch
        {
            RvrGroupBuild.TankTrain => ours == RvrGroupBuild.TankTrain ? TankTrainMirror : TankTrainDefault,
            RvrGroupBuild.BombGroup => ours == RvrGroupBuild.TankTrain ? BombGroupTanksDive : BombGroupDefault,
            RvrGroupBuild.RangedCasters => ours == RvrGroupBuild.RangedCasters ? CastersHold : CastersPush,
            RvrGroupBuild.StealthGroup => StealthRow,
            _ => None,
        };
        return stealthOverlay ? WithStealthOverlay(plan) : plan;
    }

    /// <summary>
    /// Whether the stealth counters apply on top of the primary read's plan: any of the three triggers of
    /// <see cref="OverlayTrigger"/> (owner, 2026-12-10, #1073: a lone assassin strike switches the overlay on; #1230). It ends
    /// when none holds any longer, that is after the sightings window (<see cref="RvrEnemyBuild.SeenMilliseconds"/>) with
    /// nothing new. Pure.
    /// </summary>
    public static bool StealthOverlay(RvrBuildRead read) => OverlayTrigger(read) != RvrOverlayTrigger.None;

    /// <summary>
    /// Which trigger holds, the first that applies in the order group, remembered, strike: <see cref="RvrGroupBuild.StealthGroup"/>
    /// anywhere in the read's matches; stealthers seen and gone from the board (<see cref="RvrBuildCounts.Remembered"/>);
    /// an assassin seen striking a member (<see cref="RvrBuildCounts.SeenAssassinStrikes"/>; an archer's shot is not one). An enemy known dead counts for
    /// neither of the last two (<see cref="RvrBuildSightings.Recent"/>). <see cref="RvrOverlayTrigger.None"/> otherwise. Pure.
    /// </summary>
    public static RvrOverlayTrigger OverlayTrigger(RvrBuildRead read) =>
        !read.Matches.IsDefault && read.Matches.Contains(RvrGroupBuild.StealthGroup) ? RvrOverlayTrigger.Group :
        read.Counts.Remembered > 0 ? RvrOverlayTrigger.Remembered :
        read.Counts.SeenAssassinStrikes > 0 ? RvrOverlayTrigger.Strike : RvrOverlayTrigger.None;

    /// <summary>The stealth counters laid on a plan: hold ground (a Push is cancelled, and with it the push's melee leash goes back to 100 percent: owner, 2026-12-10, #1073, #1203), the striking-stealther bonuses (set, not summed: the StealthGroup row already has them, and a second layer must not double them), the short leash on a target that has gone back into stealth (the plan's own melee and other leashes are left as they are, except a cancelled Push's melee leash), the peel radius, True Sight.</summary>
    private static RvrCounterPlan WithStealthOverlay(RvrCounterPlan plan)
    {
        bool push = plan.Stance == RvrCounterStance.Push;
        return plan with
        {
            Stance = RvrCounterStance.HoldGround,
            WatchScalePercent = push ? FullPercent : plan.WatchScalePercent,
            EngageOddsShift = push ? 0 : plan.EngageOddsShift,
            // The caster-push row's melee 150 belongs to the push: with the push cancelled it goes back to today's chase.
            MeleeLeashScalePercent = push ? FullPercent : plan.MeleeLeashScalePercent,
            StrikingStealtherKillBonus = StrikingStealtherKill,
            StrikingStealtherHoldBonus = StrikingStealtherHold,
            StealthTargetLeashScalePercent = ShortLeashPercent,
            PeelCloseRadius = StealthPeelCloseRadius,
            TrueSightWhileRead = true,
            Callout = plan.Callout.Contains(CalloutStealthersStayTight) ? plan.Callout :
                plan.Callout.Length == 0 ? CalloutStealthersStayTight : plan.Callout + OverlayMarker,
            Source = plan.Source + " " + OverlaySourceMarker,
        };
    }

    // ---- the cells ---------------------------------------------------------------------------------------------------------

    private static readonly RvrCounterPlan TankTrainDefault = new()
    {
        Stance = RvrCounterStance.HoldGround,
        KillOrderBonus = ImmutableDictionary<RvrKitTag, int>.Empty
            .Add(RvrKitTag.Singer, TankTrainSingerKill).Add(RvrKitTag.MainHealer, TankTrainMainHealerKill),
        MeleeLeashScalePercent = ShortLeashPercent,
        OtherLeashScalePercent = ShortLeashPercent,
        Callout = CalloutTankTrainKite,
        Source = "TankTrain/default",
    };

    private static readonly RvrCounterPlan TankTrainMirror = new()
    {
        Stance = RvrCounterStance.HoldGround,
        KillOrderBonus = ImmutableDictionary<RvrKitTag, int>.Empty
            .Add(RvrKitTag.Singer, TankTrainSingerKill).Add(RvrKitTag.MainHealer, TankTrainMirrorMainHealerKill),
        Callout = CalloutTankTrainKillHealers,
        Source = "TankTrain/ours TankTrain",
    };

    private static readonly RvrCounterPlan BombGroupDefault = new()
    {
        Stance = RvrCounterStance.HoldGround,
        KillOrderBonus = ImmutableDictionary<RvrKitTag, int>.Empty.Add(RvrKitTag.Bomber, BombGroupBomberKill),
        SeenBomberKillBonus = BombGroupBomberKill,
        SeenBomberHoldBonus = SeenBomberHold,
        SeenBomberInterruptBonus = SeenBomberInterrupt,
        BackLineSpread = BombGroupBackLineSpread,
        MeleeLeashScalePercent = ShortLeashPercent,
        OtherLeashScalePercent = ShortLeashPercent,
        Callout = CalloutBombSpread,
        Source = "BombGroup/default",
    };

    private static readonly RvrCounterPlan BombGroupTanksDive = BombGroupDefault with
    {
        Stance = RvrCounterStance.Push,
        WatchScalePercent = PushWatchScalePercent,
        EngageOddsShift = PushEngageOddsShift,
        MeleeLeashScalePercent = FullPercent,
        OtherLeashScalePercent = FullPercent,
        MeleeInterruptRange = TanksDiveMeleeInterruptRange,
        Callout = CalloutBombSpreadTanksDive,
        Source = "BombGroup/ours TankTrain",
    };

    private static readonly RvrCounterPlan CastersPush = new()
    {
        Stance = RvrCounterStance.Push,
        WatchScalePercent = PushWatchScalePercent,
        EngageOddsShift = PushEngageOddsShift,
        MeleeLeashScalePercent = CasterPushMeleeLeashPercent,
        Callout = CalloutCasterPush,
        Source = "RangedCasters/default",
    };

    private static readonly RvrCounterPlan CastersHold = new()
    {
        Stance = RvrCounterStance.HoldGround,
        Callout = CalloutCasterHold,
        Source = "RangedCasters/ours RangedCasters",
    };

    private static readonly RvrCounterPlan StealthRow = new()
    {
        Stance = RvrCounterStance.HoldGround,
        StrikingStealtherKillBonus = StrikingStealtherKill,
        StrikingStealtherHoldBonus = StrikingStealtherHold,
        StealthTargetLeashScalePercent = ShortLeashPercent,
        PeelCloseRadius = StealthPeelCloseRadius,
        TrueSightWhileRead = true,
        Callout = CalloutStealthersStayTight,
        Source = "StealthGroup/default",
    };
}
