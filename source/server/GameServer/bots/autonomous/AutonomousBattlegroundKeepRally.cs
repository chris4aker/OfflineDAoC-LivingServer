using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DOL.GS.Keeps;
using DOL.Logging;

namespace DOL.GS;

/// <summary>
/// The lord of a battleground keep is taken together. Playtest 2026-11-04 (Thidranki, 210 level-22 bots, 45 minutes):
/// both gates fell, but every stormer walked to the lord on its own, one at a time, from wherever its last fight or its
/// release left it. In nine keep samples no attacker ever stood on the lord's floor, the lord stayed at 100% and the
/// only bots that reached him died to him alone. On live servers the realm rallied inside the breach, cleared what
/// came at it and went up to the lord as one group once enough were there.
///
/// Once the lord is exposed (no main gate stands closed, <see cref="GuardLord.ShieldedFromBots"/> false), a realm's
/// assaulting gamebots rally outside the breach (see below). They go up together when enough are there to win
/// against the lord and the guards with him, worked out from their real levels and health (<see cref="NeededAttackers"/>).
/// An attempt ends like a raid's: half its stormers fell, the lord healed back, or nothing happened to him for three
/// minutes; then the survivors rally again. A bot that died rejoins the rally instead of running back to him alone, and
/// bots that gather at the rally while an attempt runs go up in batches (<see cref="ReinforcementBatch"/>). The lord,
/// his guards and their respawns are untouched: only the bots decide better when to go.
///
/// Owner's PC, build 3b808b4 (Thidranki 2026-11-15, 10:12-10:58): all six doors of Thidranki Faste down, 30-46 bots of
/// each attacking realm inside, and in all eleven BG_KEEP_STATUS samples both rallies read "rallying 0/31-34"; no rally
/// ever went up. The point stood just inside the keep door (32475,38224,3728), under the lord's floor and 1,680 past the
/// outer gate: every bot crossed the courtyard alone, within the guards' reach (fighters and wizards 1,000), and 276
/// Midgard and Hibernian bots died to the keep's guards meanwhile. Only bots within 4,000 of the lord took the rally at
/// all, and nothing held them out of field fights. Now the rally stands outside the breach (the outermost broken main
/// gate), clear of the guards' posts (<see cref="RallyGuardClearance"/>); every assaulting bot of the realm goes there and
/// fights only what comes at the rally, as a wave's gatherers do; "enough" is never more than a wave of the realm
/// (<see cref="RallyNeeded"/>); a realm goes with half of that while the other attacking realm is storming (as #247's
/// waves cue each other); and the stormers keep the wave's discipline, fighting the guards that attack the group.
/// BG_RALLY_STATUS logs each realm's rally once a minute.
///
/// Owner's PC, build d64d005 (Thidranki 2026-11-15, 12:55-13:02): all six doors of Thidranki Faste down, Albion holding it,
/// 33-43 bots of each attacking realm inside. Both attacking realms rallied on one spot: every BG_RALLY_STATUS of both read
/// point=36133,38275,3368 gate=252000301, because the point depended only on the keep and the gate, and both realms take
/// the same breach. Midgard went up with 15 at 12:59:49 and regrouped after 1.0 minute, "half the stormers fell", with the
/// lord at 100% and nobody on his floor: of its ten deaths in that minute seven were to Hibernian bots, most of them
/// within 1,000 of the shared point (Unclesnore to Dawncaller at 36107,38242), one to a guard at the gate and two to Albion
/// bots. Now each realm's rally stands apart from the other attacking realm's (<see cref="RallySeparation"/>): the
/// candidates also lie 30° and 60° either side of the outward side, the realm prefers the ones toward its own arrival
/// (<see cref="RallyPreference"/>), and one too near the other realm's rally is passed over (the earlier rally keeps its
/// spot, the later one moves); with nothing apart, clear and walkable the rally stands where it did before
/// (<see cref="PlanRally"/>). There is no truce: realms that meet still fight. BG_RALLY_STATUS logs the rally's bearing
/// and its distance to the other realm's rally (apart=).
///
/// Owner's PC, builds 0026378 and ef76db3 (Thidranki 2026-11-15; ef76db3 has the separate rallies and the launcher's
/// starter gear): 41 and 8 attempts, every one "half the stormers fell" after 0.5-2.6 minutes with the lord at 100% and
/// onLordFloor=0. On ef76db3 the attacking realm lost 110 bots during its 8 attempts: 106 died "Fighting ..." and 4
/// "Storming the keep"; 53 within 1,300 of the realm's own rally, 37 elsewhere in the field, 17 at the gate, 3 inside;
/// to Albion's bots 43, the keep's guards 37 (most of the deaths at the gate to Wizards), the other attacking realm 26.
/// At 16:07:26, both realms storming, BG_KEEP_STATUS read "Fighting:43" and the nearest bot "Storming" stood 3,562 from the
/// lord. So the stormers did not fail at the lord or on his stairs: they never left their rally's skirmishes. A stormer took
/// any enemy within 700 and any within 1,500 firing on a realm-mate within 1,000 (the gatherers' rule), and helped against
/// any guard hitting a neighbour; and in its fight turn the controller stood it still for as long as its ten-second combat
/// timer ran, even with nothing it would fight. Albion's holders (a third on the walls, the rest roaming the field around
/// the keep) and the other realm's bots passing by kept every stormer in combat at the rally. Now the stormers keep a
/// zerg's discipline (<see cref="StormerMayEngage"/>): on the way up they fight only what is on them, near and on their
/// floor, and run past everything else (aggro from what they leave alone is not taken: the controller's IgnoresAggro), and
/// a stormer with nothing it may fight goes on up at once; beside the lord they fight everything in his fight. BG_STORM_TRACE
/// samples the stormers (step=storm, every 10 s per realm) and BG_RALLY_REGROUP says where the attempt's stormers fell, to
/// what (<see cref="SummariseFallen"/>), how many got past the gate and how near the lord any came.
///
/// Owner's PC, build c165c90 (Thidranki 2026-11-15 17:23-18:02): Midgard stormed five times (up to 11 past the gate, 2 at
/// the lord) but nobody stood on Lady Thidranki's floor (4,592) and she stayed at 100%; Hibernia never stormed. The tower's
/// stair is on the navmesh (bots of 0026378 and d64d005 died beside her and on its flights at 4,423-4,524), but the
/// controller's combat turn stopped a marching stormer on every turn its combat timer ran, and a target above it (the lord
/// 539 over Conyff on the stair) stopped its walk for a fight it could not reach. Now a stormer fights from where it stands
/// only on its target's floor (<see cref="StrikesFromHere"/>) and walks on up otherwise, and BG_LORD_PATH logs where the walk
/// to the lord ends. Both realms rallied at gate 252000301 and the realm placed first took its own side (Midgard, -30),
/// leaving Hibernia only +60, the far side from its arrival: its rally drew 0-4 for 23 minutes. Now the two attacking
/// realms' rallies are planned as a pair (<see cref="RallyPairs"/>), and a rally that draws nobody moves
/// (<see cref="IsBarren"/>).
///
/// Owner's PC, build 0acc99b (Thidranki 2026-11-15 20:43-21:02): Thidranki Faste has one way in, outer gate 252000301 (the
/// keep door 252000302 stands inside the walls, the other four doors are not attackable), and both attacking realms arrive on its
/// south side. In the near ring the only pair 2,250 apart was +60 and -30, so one realm always rallied across the gate front:
/// Midgard at +60 drew 5 in 5 minutes, the swap put Hibernia there and it drew 5, and that re-plan put both realms on
/// 36133,38275 (apart=0). Midgard stormed three times with 8-16. Now the far ring (<see cref="FarStandOffs"/>) gives each
/// realm a spot on its own side, a re-plan keeps a separated spot rather than take one on another rally or one that already
/// gathered nobody (<see cref="KeepsSpot"/>), a moved rally gathers afresh, and BG_RALLY_CANDIDATES lists every spot tried.
///
/// Owner's PC, build 95af6fd (Thidranki 2026-11-15 22:37-23:00): 17 storms; the stormers reached Lady Thidranki's floor
/// (bestToLord=0) but one or two at a time, 30-60 s into the attempt, and died there to her and her room's guards (her
/// lowest 97%). 107 of the 122 that fell did so before her floor, every attempt ended "half the stormers fell" after
/// 0.4-2.0 minutes, and 9 of the 17 storms were tails of 8-12 sent 0.0-0.6 minutes after the realm's last attempt because
/// the other realm was still storming. Now the wave waits at the foot of her tower and climbs together
/// (<see cref="TowerFootIndex"/>, <see cref="ClimbGoes"/>), an attempt with stormers up her tower or her health going
/// down goes on (<see cref="AttemptOver"/>), the two realms go up together (<see cref="JoinsOtherStorm"/>,
/// <see cref="HoldsForOtherRealm"/>), on her floor casters and healers strike her and melee the guard on them
/// (<see cref="StrikesLordFirst"/>), and BG_RALLY_REGROUP says when each stormer reached her floor.
///
/// Owner's PC, builds 4d48f42 and c3cd93c (Thidranki and Murdaigean 2026-11-16 05:39-08:25): 111 attempts, the lord never
/// below 96%, no battleground keep changed hands. The storms went with about half the realm (going 8-17, median 10, of
/// 11-26 inside), all but one attempt ended "half the stormers fell" or "no progress" after a median 1.2 minutes, and the
/// stormers died before or at the gate (outside 315, gate 215, inside 174, lordFloor 14 of 718), mostly to the keep's guards
/// (471), each alone against a GuardFighter at the gate, the march strung out over 1,500-2,700. A Thidranki zerg went with
/// everyone, pulled the gate's guards and killed them together, healers behind, and then poured in. Now a rally waits for the
/// full muster (<see cref="MusterSharePercent"/>), the storm marches as a pack (<see cref="MarchHolds"/>), clears the gate's
/// guards one called guard at a time (<see cref="CallGateGuard"/>, <see cref="ClearAction"/>, <see cref="ClearHolds"/>),
/// storming healers heal the stormers (BotBrain), and a storm that kills guards goes on (<see cref="AttemptOver"/>).
/// BG_GATE_CLEAR logs each clear; BG_RALLY_STORM adds share= and rule=; BG_RALLY_REGROUP adds the strength, the guards
/// killed, the clear, the march holds, the heals and the guards that killed stormers by kind.
/// </summary>
public static class AutonomousBattlegroundKeepRally
{
    private static readonly Logger Log = LoggerManager.Create(typeof(AutonomousBattlegroundKeepRally));

    /// <summary>A bot this close to the rally point counts as rallied.</summary>
    public const float RallyRadius = 1_000f;
    /// <summary>...and no more than this above or below it (the field outside a gate slopes: 3,720 at Thidranki Faste's
    /// outer gate, 3,550 some 1,200 east of it).</summary>
    public const float RallyFloorHeight = 400f;
    /// <summary>A rallying bot stops walking this close to the rally point.</summary>
    public const float RallyHoldRadius = 250f;
    /// <summary>How far out from the breach the rally may stand, nearest first (<see cref="ChooseRallyCandidate"/>).</summary>
    public static readonly IReadOnlyList<float> BreachStandOffs = new[] { 900f, 1_200f, 1_500f, 1_800f };
    /// <summary>
    /// The rally keeps this far from every guard's post: a keep guard's aggro range is 1,000 (GameKeepGuard.SetAggression;
    /// the Armsmen and Wizards that killed the stormers of 3b808b4), plus the few steps one takes before it turns back.
    /// </summary>
    public const float RallyGuardClearance = 1_300f;
    /// <summary>A rally point must have a complete walk to the gate's front, this far out from it (as
    /// AutonomousWorldBotController.DoorFrontDistance); with no farther candidate the rally stands there.</summary>
    public const float BreachFrontDistance = 230f;
    /// <summary>Guards this close to the lord, and on his floor, fight beside him.</summary>
    public const float LordRoomRadius = 1_200f;
    public const float LordFloorHeight = 300f;
    /// <summary>A stormer this near the lord (flat) stands in his tower, for BG_RALLY_REGROUP's bestBelowLord= and
    /// BG_LORD_PATH's tower sample (Thidranki Faste's stair winds within 160 of him).</summary>
    public const float TowerRadius = 400f;
    /// <summary>A bot this close to the lord during an attempt is already in that fight.</summary>
    public const float InTheFightRadius = 900f;

    public const long CountMilliseconds = 5_000;
    /// <summary>After this long gathering, a rally goes up with <see cref="PatientSharePercent"/> of what it needs.</summary>
    public const long RallyPatienceMilliseconds = 4 * 60_000;
    /// <summary>
    /// The share of what it needs a rally goes up with after <see cref="RallyPatienceMilliseconds"/>, or at once to go with
    /// the other attacking realm's storm. Was 50 (of a need that was itself 60% of the realm): on the owner's PC (build
    /// 4d48f42, 2026-11-16 05:39-07:56) the 107 storms went with 8-17 of 11-26 inside (going median 10), about half the
    /// realm, against 19-27 guards of level 28-33, and none ever took the lord below 96%.
    /// </summary>
    public const int PatientSharePercent = 80;
    /// <summary>After this long, a rally goes up with <see cref="LastCallSharePercent"/> of what it needs (at least
    /// <see cref="MinimumRally"/>): the owner wants failures to come from the fight, not from the gathering
    /// (RealmRaidRecruitmentPolicy). Was whoever was there after 6 minutes.</summary>
    public const long RallyLastCallMilliseconds = 7 * 60_000;
    public const int LastCallSharePercent = 60;
    /// <summary>
    /// A rally waits for this share of the realm's gamebots in the battleground: essentially everyone, as a Thidranki or
    /// Murdaigean zerg went (owner, 2026-11-16: "storm with essentially everyone the realm has in the battleground"). The rest
    /// are the stragglers still walking in from a release; <see cref="PatientSharePercent"/> and
    /// <see cref="LastCallSharePercent"/> stop the rally waiting on them for ever.
    /// </summary>
    public const int MusterSharePercent = 85;
    public const int MinimumRally = AutonomousBattlegroundWave.MinimumWave;
    public const int MaximumRally = 60;
    /// <summary>An attempt in which the lord lost nothing for this long is over.</summary>
    public const long NoProgressMilliseconds = 3 * 60_000;

    // The strength model (NeededAttackers). Every number is from the base game unless marked as a model choice.
    /// <summary>Base miss chance 18%, 1.33% per level of difference (AttackComponent.GetMissChance).</summary>
    public const double BaseHitChance = 0.82, HitPerLevel = 1.0 / 75;
    /// <summary>Weapon skill moves 1% per level of difference (AttackComponent.CalculateDefensePenetration).</summary>
    public const double SpecPerLevel = 0.01;
    /// <summary>The lord: 40% resist to every damage type (GameKeepGuard.SetResists), +5% absorb (GuardLord.GetArmorAbsorb),
    /// and block/parry/evade against melee (GuardLord.SetBlockEvadeParryChance, about 15% overall for a mixed realm: a model
    /// choice).</summary>
    public const double LordTakes = 0.60 * 0.95 * 0.85;
    /// <summary>A keep guard below level 50: level/2+1 percent resists (GameKeepGuard.SetResists).</summary>
    public static double GuardTakes(int guardLevel) => 1 - Math.Clamp(guardLevel / 2 + 1, 0, 50) / 100.0;
    /// <summary>Square law: the attempt may lose this share of its stormers before the lord falls (the raid's wipe line).</summary>
    public const double AcceptableLosses = 0.5;
    /// <summary>Model choice: no safety margin on top of the square law. The owner wants keeps attempted more often and
    /// accepts that more attempts fail (2026-11-04; the first cut was 1.25).</summary>
    public const double Margin = 1.0;

    /// <summary>A real player at the rally counts as this many gamebots (owner, 2026-11-04).</summary>
    public const int PlayerWeight = 2;

    /// <summary>What the rally counts as present: its gamebots plus <see cref="PlayerWeight"/> per real player. Pure.</summary>
    public static int RallyStrength(int bots, int players) => Math.Max(0, bots) + Math.Max(0, players) * PlayerWeight;

    /// <summary>The reference weapon DPS of a level (BotWeaponStats.NormalDps, in tenths there).</summary>
    public static double WeaponDps(int level) => BotWeaponStats.NormalDps(level) / 10.0;

    /// <summary>Damage per second one fighter of <paramref name="attackerLevel"/> deals to a defender of
    /// <paramref name="defenderLevel"/>, before the defender's resists (same units for everyone: only ratios matter).</summary>
    public static double DamageRate(int attackerLevel, int defenderLevel)
    {
        int gap = attackerLevel - defenderLevel;
        double hit = Math.Clamp(BaseHitChance + gap * HitPerLevel, 0.25, 0.99);
        double spec = Math.Clamp(1 + gap * SpecPerLevel, 0.5, 1.5);
        return WeaponDps(attackerLevel) * hit * spec;
    }

    /// <summary>
    /// How many attackers of this average level and health it takes to kill the lord (and the guards fighting beside him)
    /// while losing at most half of them. Lanchester's square law for one strong defender against many: N attackers
    /// dealing d each must deal H (the defenders' health) before the defenders, dealing D, have killed N/2 of health h,
    /// which needs N &gt;= sqrt(H·D / (d·h·f(1 - f/2))) with f the acceptable losses. Pure.
    /// </summary>
    public static int NeededAttackers(int lordLevel, long lordHealth, int attackerLevel, int attackerHealth,
        int guards = 0, int guardLevel = 0, long guardHealthEach = 0)
    {
        if (lordHealth <= 0 || attackerLevel <= 0) return MinimumRally;
        attackerHealth = Math.Max(1, attackerHealth);
        // Seconds of one attacker's damage that the lord and his guards can absorb.
        double toKill = lordHealth / (DamageRate(attackerLevel, lordLevel) * LordTakes);
        double incoming = DamageRate(lordLevel, attackerLevel);
        if (guards > 0 && guardLevel > 0)
        {
            toKill += guards * Math.Max(0, guardHealthEach) / (DamageRate(attackerLevel, guardLevel) * GuardTakes(guardLevel));
            incoming += guards * DamageRate(guardLevel, attackerLevel);
        }
        double f = AcceptableLosses * (1 - AcceptableLosses / 2);
        double needed = Math.Sqrt(toKill * incoming / (attackerHealth * f)) * Margin;
        return Math.Clamp((int)Math.Ceiling(needed), MinimumRally, MaximumRally);
    }

    /// <summary>
    /// Whether a gathering rally goes up now: enough are there, or half of enough after the patience time or at once while
    /// another attacking realm storms the same lord (his guards are busy with them: AutonomousBattlegroundWave.WaveGoes), or
    /// whoever is there (at least <see cref="MinimumRally"/>) at the last call. Pure.
    /// </summary>
    public static bool ShouldStorm(int rallied, int needed, long gatheringMilliseconds, bool otherRealmStorming = false) =>
        StormRule(rallied, needed, gatheringMilliseconds, otherRealmStorming) != null;

    /// <summary>
    /// Which rule sends a gathering rally up (BG_RALLY_STORM's rule=): "full" (everything it needs is there), "joined" (the
    /// other attacking realm storms or waits for it, with <see cref="PatientSharePercent"/>), "patient" (the same share after
    /// <see cref="RallyPatienceMilliseconds"/>) or "lastcall" (<see cref="LastCallSharePercent"/> after
    /// <see cref="RallyLastCallMilliseconds"/>); null while it gathers on. Never fewer than <see cref="MinimumRally"/>. Pure.
    /// </summary>
    public static string StormRule(int rallied, int needed, long gatheringMilliseconds, bool otherRealmStorming = false)
    {
        if (rallied >= needed) return "full";
        bool share(int percent) => rallied >= Math.Max(MinimumRally, (needed * percent + 99) / 100);
        if (otherRealmStorming && share(PatientSharePercent)) return "joined";
        if (gatheringMilliseconds >= RallyPatienceMilliseconds && share(PatientSharePercent)) return "patient";
        if (gatheringMilliseconds >= RallyLastCallMilliseconds && share(LastCallSharePercent)) return "lastcall";
        return null;
    }

    /// <summary>
    /// What a rally waits for: <see cref="MusterSharePercent"/> of the realm's gamebots in the battleground, the full muster
    /// (at least <see cref="MinimumRally"/>). Was the strength model's number capped at a wave of the realm (60%), so a rally
    /// went with about half the realm (owner's PC, build 4d48f42: going median 10 of about 20 inside; BG_WAVE_STATUS
    /// needed=9-14 of inside=15-24), and the gate's guards killed them before or at the gate (fell outside 298, gate 204,
    /// inside 173, lordFloor 14 of 689; guards 447 of the killers). The model (<paramref name="modelled"/>, 18-30 there) is
    /// still worked out and logged, but it no longer lowers the muster: the realm goes in with everyone it has. Pure.
    /// </summary>
    public static int RallyNeeded(int modelled, int realmInside) =>
        Math.Clamp((Math.Max(0, realmInside) * MusterSharePercent + 99) / 100, MinimumRally, MaximumRally);

    /// <summary>
    /// The breach a realm rallies at: a broken (or open) main door, never a postern; the lowest door number first (the
    /// outer gate, 01, before the keep door behind it), then the one farther from the keep's centre, then the one nearer the
    /// realm's own arrival. -1 when no main door is down. Thidranki Faste: gate 252000301 (east, 1,244 from the centre), not
    /// keep door 252000302 under the lord, where the rally of 3b808b4 stood. Pure.
    /// </summary>
    public static int BreachIndex(
        IReadOnlyList<(int Number, bool PosternLike, bool Down, float FromCentre, float FromArrival)> doors)
    {
        int best = -1;
        for (int i = 0; i < doors.Count; i++)
        {
            var door = doors[i];
            if (!door.Down || door.PosternLike) continue;
            if (best < 0) { best = i; continue; }
            var held = doors[best];
            if (door.Number != held.Number ? door.Number < held.Number
                : door.FromCentre != held.FromCentre ? door.FromCentre > held.FromCentre
                : door.FromArrival < held.FromArrival)
                best = i;
        }
        return best;
    }

    /// <summary>A rally candidate <paramref name="standOff"/> out from the breach along its outward side, at the gate's height. Pure.</summary>
    public static Vector3 BreachAnchor(Vector3 gate, Vector2 outward, float standOff) =>
        new(gate.X + outward.X * standOff, gate.Y + outward.Y * standOff, gate.Z);

    /// <summary>
    /// Which of the walkable candidates (nearest the breach first) the rally takes: the first that keeps
    /// <see cref="RallyGuardClearance"/> from every guard's post, otherwise the one farthest from them. -1 when none. Pure.
    /// </summary>
    public static int ChooseRallyCandidate(IReadOnlyList<float> guardClearance)
    {
        int clearest = -1;
        for (int i = 0; i < guardClearance.Count; i++)
        {
            if (guardClearance[i] >= RallyGuardClearance) return i;
            if (clearest < 0 || guardClearance[i] > guardClearance[clearest]) clearest = i;
        }
        return clearest;
    }

    /// <summary>
    /// The directions the rally may stand in, in degrees off the breach's outward side (positive turns from the outward
    /// side toward its left, as <see cref="RallyDirection"/>), straight out first. 60° at the farthest stand-off is still
    /// 900 out from the wall; past that a candidate runs along the wall under its towers.
    /// </summary>
    public static readonly IReadOnlyList<float> RallyBearings = new[] { 0f, 30f, -30f, 60f, -60f };

    /// <summary>
    /// The far ring, tried after the near one (<see cref="BreachStandOffs"/> x <see cref="RallyBearings"/>): farther out, and
    /// round to the walls' line (±90°), which only lies clear of the walls past their corner. Owner's PC, build 0acc99b
    /// (Thidranki 2026-11-15 20:43-21:02): both attacking realms arrive on the south side of Thidranki Faste's one gate
    /// (Midgard -33, Hibernia -127), and in the near ring the only two spots 2,250 apart were +60 and -30 (-60 at 1,800
    /// stands by the wall's corner). Whichever realm got +60, the far side of the gate front, gathered 5 in 5 minutes,
    /// Midgard first and then Hibernia. Out here a pair stands on the south side: -30 at 1,800 and -90 at 2,700.
    /// </summary>
    public static readonly IReadOnlyList<float> FarStandOffs = new[] { 2_100f, 2_400f, 2_700f };
    public static readonly IReadOnlyList<float> FarBearings = new[] { 0f, 30f, -30f, 60f, -60f, 90f, -90f };
    /// <summary>A far-ring candidate stands at least this much farther from the keep's centre than the breach does (outside
    /// the walls, not along them).</summary>
    public const float FarWallClearance = 600f;

    /// <summary>
    /// Two attacking realms' rallies stand at least this far apart: twice <see cref="RallyRadius"/>, so no bot is ever at
    /// both rallies, plus <see cref="RallyHoldRadius"/>, so a realm's holders (within that of their own point) stand
    /// 2,000 or more from the other point: beyond the 1,500 within which holders fire back at an enemy firing on them
    /// (AutonomousBattlegroundWave.GatherDefendRadius) and the 700 within which they fight whoever walks in
    /// (GatherCloseRadius). On d64d005 both realms' points were the same.
    /// </summary>
    public const float RallySeparation = 2 * RallyRadius + RallyHoldRadius;

    /// <summary>A placed rally candidate: its bearing (<see cref="RallyBearings"/>), stand-off, distance to the nearest guard
    /// post, distance to the nearest other attacking realm's rally (float.MaxValue with none), and whether it is in the far
    /// ring (<see cref="FarStandOffs"/>).</summary>
    public readonly record struct RallyCandidate(float Bearing, float StandOff, float GuardClearance, float FromOtherRally, bool Far = false);

    /// <summary>A rally this far round from the realm's arrival stands across the gate's front from it: its bots walk past the
    /// breach (and the other realm's rally) to gather there.</summary>
    public const float FarSide = 90f;

    /// <summary><paramref name="outward"/> turned by <paramref name="bearingDegrees"/> toward its left. Pure.</summary>
    public static Vector2 RallyDirection(Vector2 outward, float bearingDegrees)
    {
        double radians = bearingDegrees * Math.PI / 180;
        float c = (float)Math.Cos(radians), s = (float)Math.Sin(radians);
        return new(outward.X * c - outward.Y * s, outward.X * s + outward.Y * c);
    }

    /// <summary>The realm's arrival as seen from the breach, in degrees off its outward side (the sense of
    /// <see cref="RallyDirection"/>), -180..180; 0 with no arrival. Pure.</summary>
    public static float ArrivalBearing(Vector3 gate, Vector2 outward, Vector3? arrival)
    {
        if (arrival is not { } at) return 0;
        Vector2 toward = new(at.X - gate.X, at.Y - gate.Y);
        if (toward.LengthSquared() < 1 || outward.LengthSquared() < 1e-6f) return 0;
        double cross = outward.X * toward.Y - outward.Y * toward.X;
        double dot = outward.X * toward.X + outward.Y * toward.Y;
        return (float)(Math.Atan2(cross, dot) * 180 / Math.PI);
    }

    /// <summary>The angle between two bearings, 0..180. Pure.</summary>
    public static float BearingGap(float a, float b)
    {
        float gap = Math.Abs(a - b) % 360;
        return gap > 180 ? 360 - gap : gap;
    }

    /// <summary>The flat distance from <paramref name="at"/> to the nearest of <paramref name="others"/>; float.MaxValue
    /// with none. Pure.</summary>
    public static float NearestOtherRally(Vector3 at, IReadOnlyList<Vector3> others)
    {
        float nearest = float.MaxValue;
        foreach (Vector3 other in others)
            nearest = Math.Min(nearest, Vector2.Distance(new(at.X, at.Y), new(other.X, other.Y)));
        return nearest;
    }

    /// <summary>
    /// The candidates a realm's rally may take, best first: only those <see cref="RallySeparation"/> from every other
    /// attacking realm's rally and <see cref="RallyGuardClearance"/> from every guard post; those within <see cref="FarSide"/>
    /// of the realm's own arrival first (the near ring before the far one), then the rest (near ring first); within each,
    /// nearest the arrival bearing, then nearest the breach. Empty when none qualifies (<see cref="PlanRally"/> then falls
    /// back). Pure.
    /// </summary>
    public static IReadOnlyList<int> RallyPreference(IReadOnlyList<RallyCandidate> candidates, float arrivalBearing) =>
        Enumerable.Range(0, candidates.Count)
            .Where(i => candidates[i].FromOtherRally >= RallySeparation && candidates[i].GuardClearance >= RallyGuardClearance)
            .OrderBy(i => BearingGap(candidates[i].Bearing, arrivalBearing) > FarSide)
            .ThenBy(i => candidates[i].Far)
            .ThenBy(i => BearingGap(candidates[i].Bearing, arrivalBearing))
            .ThenBy(i => candidates[i].StandOff)
            .ThenBy(i => i)
            .ToArray();

    /// <summary>Where <see cref="PlanRally"/> put a rally: the point (null when nothing outside the breach is walkable), its
    /// guard clearance, its bearing, its distance to the nearest other attacking realm's rally (float.MaxValue with none),
    /// and whether it is <see cref="RallySeparation"/> from them. <see cref="UsedBarren"/>: nothing better was left than a spot
    /// where a rally gathered nobody (<see cref="IsBarren"/>); <see cref="Candidates"/> is BG_RALLY_CANDIDATES' summary.</summary>
    public readonly record struct RallyPlan(Vector3? Point, float GuardClear, float Bearing, float FromOtherRally, Vector3? Partner = null)
    {
        public bool Apart => FromOtherRally >= RallySeparation;
        public bool UsedBarren { get; init; }
        public string Candidates { get; init; }
    }

    /// <summary>A candidate this near a point where the realm's rally gathered nobody (<see cref="IsBarren"/>) is passed over.</summary>
    public const float BarrenRadius = 300f;

    /// <summary>Whether <paramref name="at"/> stands within <paramref name="radius"/> (flat) of any of <paramref name="points"/>. Pure.</summary>
    public static bool IsNearAny(Vector3 at, IReadOnlyList<Vector3> points, float radius) =>
        points != null && points.Any(point => Vector2.DistanceSquared(new(at.X, at.Y), new(point.X, point.Y)) <= radius * radius);

    /// <summary>
    /// The pairs of candidates two attacking realms' rallies may take together, best first: both clear of the guards' posts,
    /// <see cref="RallySeparation"/> apart; a pair with a spot where that realm's rally gathered nobody only after every
    /// pair without one (build 0acc99b: with them left out, nothing apart was left and both realms took one spot, apart=0);
    /// then the pair whose worse side is nearer its realm's own arrival first (then the two gaps together, then the nearer
    /// the breach, then by index, the lower realm's spot first: <paramref name="partnerFirst"/> says the partner is the lower realm). Both realms
    /// work out the same list from their own side, so each takes its half and the two never race for one spot. Owner's PC,
    /// build c165c90 (Thidranki 2026-11-15 17:37): Midgard placed 4 s before Hibernia and took -30, its own side; the only
    /// candidate 2,250 from it was +60, the far side of the gate from Hibernia's arrival (-128). For 23 minutes Hibernia's
    /// rally read 0-4 of 19-20 while its bots walked round the keep past Midgard's rally and Albion's holders (187 of them
    /// died; Midgard stormed five times). Midgard at +30 and Hibernia at -60 (68° and 63° off their arrivals, 2,546 apart)
    /// is the pair this gives. Pure.
    /// </summary>
    public static IReadOnlyList<(int Mine, int Partner)> RallyPairs(IReadOnlyList<RallyCandidate> candidates,
        IReadOnlyList<Vector3> points, float arrivalBearing, float partnerBearing, bool partnerFirst,
        IReadOnlyList<bool> barren = null, IReadOnlyList<bool> partnerBarren = null)
    {
        var pairs = new List<(int Mine, int Partner)>();
        bool Clear(int i) => candidates[i].GuardClearance >= RallyGuardClearance;
        for (int i = 0; i < candidates.Count; i++)
        {
            if (!Clear(i)) continue;
            for (int j = 0; j < candidates.Count; j++)
            {
                if (j == i || !Clear(j)) continue;
                if (Vector2.Distance(new(points[i].X, points[i].Y), new(points[j].X, points[j].Y)) < RallySeparation) continue;
                pairs.Add((i, j));
            }
        }
        float Mine((int Mine, int Partner) pair) => BearingGap(candidates[pair.Mine].Bearing, arrivalBearing);
        float Theirs((int Mine, int Partner) pair) => BearingGap(candidates[pair.Partner].Bearing, partnerBearing);
        int Barren((int Mine, int Partner) pair) =>
            (barren != null && barren[pair.Mine] ? 1 : 0) + (partnerBarren != null && partnerBarren[pair.Partner] ? 1 : 0);
        return pairs
            .OrderBy(Barren)
            .ThenBy(pair => Math.Max(Mine(pair), Theirs(pair)))
            .ThenBy(pair => Mine(pair) + Theirs(pair))
            .ThenBy(pair => candidates[pair.Mine].StandOff + candidates[pair.Partner].StandOff)
            .ThenBy(pair => partnerFirst ? pair.Partner : pair.Mine)
            .ThenBy(pair => partnerFirst ? pair.Mine : pair.Partner)
            .ToArray();
    }

    /// <summary>
    /// The rally point outside the breach at <paramref name="gate"/>: every bearing and stand-off of the near ring and the far
    /// ring (<see cref="FarStandOffs"/>; with <paramref name="centre"/>, the keep's, only well outside the walls) is placed with
    /// <paramref name="floor"/> (the navmesh floor under a raw point, null when there is none to stand on); the first
    /// of <see cref="RallyPreference"/> with a complete walk to the gate's front (<paramref name="reachesGate"/>, asked
    /// lazily: an unreachable point is the most expensive query) is the rally. With none, as before d64d005: straight out
    /// only, the nearest clear of the guards or the clearest (<see cref="ChooseRallyCandidate"/>), even on another realm's
    /// rally. With the other attacking realm in the battleground (<paramref name="partnerArrival"/>, its arrival) the two
    /// rallies are planned as a pair (<see cref="RallyPairs"/>): the plan's <see cref="RallyPlan.Partner"/> is the spot left to
    /// the other realm, and the placed <paramref name="otherRallies"/> only count when no pair can be walked. Candidates
    /// near <paramref name="barren"/> (and the partner's near <paramref name="partnerBarren"/>) come after every other spot
    /// apart from the other rallies, never after one on top of them (<see cref="RallyPlan.UsedBarren"/> says one was taken).
    /// Pure but for the delegates.
    /// </summary>
    public static RallyPlan PlanRally(Vector3 gate, Vector2 outward, Vector3? arrival, IReadOnlyList<Vector3> otherRallies,
        Func<Vector3, Vector3?> floor, Func<Vector3, bool> reachesGate, Func<Vector3, float> clearance,
        Vector3? partnerArrival = null, bool partnerFirst = false,
        IReadOnlyList<Vector3> barren = null, IReadOnlyList<Vector3> partnerBarren = null, Vector2? centre = null)
    {
        float arrivalBearing = ArrivalBearing(gate, outward, arrival);
        var points = new List<Vector3>();
        var candidates = new List<RallyCandidate>();
        float gateFromCentre = centre is { } c ? Vector2.Distance(new(gate.X, gate.Y), c) : 0;
        void Add(float bearing, float standOff, bool far)
        {
            Vector3 raw = BreachAnchor(gate, RallyDirection(outward, bearing), standOff);
            // The far ring runs round to the walls' line: only past their corner (well outside the walls) does it count.
            if (far && centre is { } middle && Vector2.Distance(new(raw.X, raw.Y), middle) < gateFromCentre + FarWallClearance) return;
            if (floor(raw) is not { } at) return;
            points.Add(at);
            candidates.Add(new RallyCandidate(bearing, standOff, clearance(at), NearestOtherRally(at, otherRallies), far));
        }
        foreach (float bearing in RallyBearings)
            foreach (float standOff in BreachStandOffs)
                Add(bearing, standOff, far: false);
        foreach (float bearing in FarBearings)
            foreach (float standOff in FarStandOffs)
                Add(bearing, standOff, far: true);
        var walkable = new Dictionary<int, bool>();
        bool Reaches(int i)
        {
            if (!walkable.TryGetValue(i, out bool ok)) walkable[i] = ok = reachesGate(points[i]);
            return ok;
        }
        bool[] mineBarren = points.Select(point => IsNearAny(point, barren, BarrenRadius)).ToArray();
        bool[] theirBarren = points.Select(point => IsNearAny(point, partnerBarren, BarrenRadius)).ToArray();
        // BG_RALLY_CANDIDATES: bearing/stand-off=guard clearance, then x under a guard, + or - walk checked, b barren here,
        // p barren for the partner, * taken, ^ left to the partner.
        string Summary(int taken, int partner) => string.Join(" ", Enumerable.Range(0, candidates.Count).Select(i =>
            $"{candidates[i].Bearing:0}/{candidates[i].StandOff:0}={Math.Min(candidates[i].GuardClearance, 99_999f):0}" +
            (candidates[i].GuardClearance < RallyGuardClearance ? "x" : "") +
            (walkable.TryGetValue(i, out bool ok) ? ok ? "+" : "-" : "") +
            (mineBarren[i] ? "b" : "") + (theirBarren[i] ? "p" : "") + (i == taken ? "*" : "") + (i == partner ? "^" : "")));
        RallyPlan Plan(int i, int partner = -1) => new RallyPlan(points[i], candidates[i].GuardClearance, candidates[i].Bearing,
            candidates[i].FromOtherRally)
        {
            UsedBarren = mineBarren[i] || partner >= 0 && theirBarren[partner],
            Candidates = Summary(i, partner),
        };
        if (partnerArrival != null)
        {
            foreach (var (mine, partner) in RallyPairs(candidates, points, arrivalBearing,
                         ArrivalBearing(gate, outward, partnerArrival), partnerFirst, mineBarren, theirBarren))
                if (Reaches(mine) && Reaches(partner))
                    return Plan(mine, partner) with
                    {
                        Partner = points[partner],
                        FromOtherRally = Vector2.Distance(new(points[mine].X, points[mine].Y), new(points[partner].X, points[partner].Y)),
                    };
        }
        IReadOnlyList<int> preference = RallyPreference(candidates, arrivalBearing);
        foreach (int i in preference)
            if (!mineBarren[i] && Reaches(i)) return Plan(i);
        // A spot that gathered nobody, but apart from the other realms' rallies, before any spot on top of one (0acc99b).
        foreach (int i in preference)
            if (mineBarren[i] && Reaches(i)) return Plan(i);
        int[] straight = Enumerable.Range(0, candidates.Count).Where(i => !candidates[i].Far && candidates[i].Bearing == 0 && Reaches(i)).ToArray();
        int pick = ChooseRallyCandidate(straight.Select(i => candidates[i].GuardClearance).ToArray());
        return pick >= 0 ? Plan(straight[pick]) : new RallyPlan(null, 0, 0, float.MaxValue) { Candidates = Summary(-1, -1) };
    }

    /// <summary>
    /// A gathering rally that stands too near another attacking realm's moves when the other was placed first (the earlier
    /// realm keeps its spot; equal times: the lower realm number keeps it), unless it already avoided that very point when it
    /// was placed (nothing apart could be found then). Pure.
    /// </summary>
    public static bool YieldsTo(float apart, long mineResolvedAt, eRealm mine, long otherResolvedAt, eRealm other, bool alreadyAvoided) =>
        apart < RallySeparation && !alreadyAvoided &&
        (otherResolvedAt < mineResolvedAt || otherResolvedAt == mineResolvedAt && other < mine);

    /// <summary>
    /// The keep fight is disciplined (a guard only when near or firing on the realm, AutonomousBattlegroundWave.WaveTakesGuard)
    /// while a door stands, and with the doors down while the realm rallies or storms. On 3b808b4 the gates-down storm took
    /// any guard in sight up to 5,000 away: 103 deaths "Fighting Armsman". Pure.
    /// </summary>
    public static bool DisciplinedKeepFight(bool gatesShut, Step step) => gatesShut || step != Step.None;

    /// <summary>
    /// A bot fights the guard hitting one of its own nearby (the going wave's rule) while a door stands, and a stormer once it
    /// is in the lord's fight (<paramref name="inLordFight"/>: on his floor, beside him), where the guards with him are part of
    /// the kill. On the way up a stormer no longer turns to help (ef76db3: see <see cref="StormerMayEngage"/>). Pure.
    /// </summary>
    public static bool AssistsAgainstGuards(bool gatesShut, Step step, bool inLordFight = false) =>
        gatesShut || step == Step.Storm && inLordFight;

    /// <summary>A stormer hits back at an enemy that is on it this close (a melee swing, or a caster or archer standing in
    /// the bot's face)...</summary>
    public const float StormerHitBackRadius = 500f;
    /// <summary>...and on its floor: not an archer or wizard up on the wall or the tower above it.</summary>
    public const float StormerHitBackHeight = 150f;

    /// <summary>
    /// The zerg's discipline: once a stormer has gone up it fights the lord, everything in the lord's fight once it stands
    /// beside him (<paramref name="inLordFight"/>), and on the way only an enemy (guard, bot, player or pet) that is attacking
    /// this very bot from within <see cref="StormerHitBackRadius"/> on its floor; everything else, a wall caster, a passing
    /// enemy, a fight a realm-mate is in, is run past. Owner's PC, build ef76db3 (Thidranki 2026-11-15, 16:02-16:24): eight
    /// attempts, every one over in 0.8-2.6 minutes with "half the stormers fell", lord 100%, nobody on his floor; of the
    /// attacking realm's 110 deaths during them, 106 were "Fighting ..." and 4 "Storming the keep", 53 within 1,300 of the
    /// realm's own rally, 37 elsewhere in the field, 17 at the gate and 3 inside, killed by Albion's bots (43), the keep's
    /// guards (37) and the other attacking realm (26), mostly with one or two attackers on them. At 16:07:26, with both realms
    /// storming, BG_KEEP_STATUS read "Fighting:43" and the nearest bot "Storming" was 3,562 from the lord. The old rule (the
    /// gatherers' rule with the bot as the staging point: anything within 700, or anything within 1,500 firing on a
    /// realm-mate within 1,000) held every stormer in the skirmishes at its own rally, and a stormer under fire it could not
    /// answer stood still for the ten seconds its combat timer ran. Live servers' battleground lord rushes ran past the
    /// courtyard to the lord and fought him.
    /// In the lord's fight an enemy of the other attacking realm (<paramref name="otherAttacker"/>: not the holder's, not a
    /// guard) is fought only when it is on this bot: the realms stay enemies, but a stormer beside the lord takes the keep's
    /// side first. Owner's PC, build 4d48f42 (2026-11-16 05:39-06:27): with both realms storming together (19 of 28 storms
    /// withOtherRealm=True) 32 of the 154 stormers that fell were killed by the other attacking realm. Pure.
    /// The gate guard the storm has called (<paramref name="calledGuard"/>, <see cref="CallGateGuard"/>) is fought too: the
    /// storm clears the gate before it pours in.
    /// </summary>
    public static bool StormerMayEngage(bool isLord, bool inLordFight, bool onThisBot, float targetToBot, float heightGap,
        bool otherAttacker = false, bool calledGuard = false) =>
        isLord || calledGuard || inLordFight && (!otherAttacker || onThisBot) ||
        onThisBot && targetToBot <= StormerHitBackRadius && heightGap <= StormerHitBackHeight;

    /// <summary>Beside the lord and on his floor: in his fight (a rally right under his room is not). Pure.</summary>
    public static bool InLordFight(float toLord, float heightToLord) =>
        heightToLord <= LordFloorHeight && toLord <= InTheFightRadius;

    /// <summary>A stormer strikes from where it stands only this near its target's height: on its floor.</summary>
    public const float StrikeFloorHeight = 150f;

    /// <summary>
    /// Whether a stormer fights its target from where it stands (stops and swings or casts) or walks on up toward the lord:
    /// only on the target's floor (<see cref="StrikeFloorHeight"/>), and the lord only within the controller's strike radius.
    /// We have no line-of-sight test for a bot's cast, so being on the floor stands in for it. Owner's PC, build c165c90
    /// (Thidranki 2026-11-15, 17:58:57): Conyff stood on the tower stair at 32285,38215,4053, 539 under Lady Thidranki
    /// (4592), with the lord as its target, attacking=False and moving=False: a target in reach of the 900 strike radius
    /// stopped its walk, and neither a swing nor the brain's chase climbs a stair. The stair goes on up: on builds 0026378
    /// and d64d005 Hibernian bots died beside him at 4592 and on its flights at 4423-4524. Pure.
    /// </summary>
    public static bool StrikesFromHere(bool isLord, float toTarget, float heightGap) =>
        StrikesFromHere(isLord, toTarget, heightGap, keep: true, standsBack: true);

    /// <summary>
    /// As above, for a caster, archer or healer (<paramref name="standsBack"/>) at a keep's lord or (<paramref name="keep"/>
    /// false) a tower's: 1.2.2, raid tactic audit finding 10, one reach for the battleground storm and the frontier
    /// (<see cref="RvrLordReach.For"/>: 350 in a keep, 250 in a tower; a tower's lord takes nothing from beyond 300). Melee
    /// and tanks keep v1.2's strike radius (<see cref="AutonomousWorldBotController.BattlegroundLordStrike"/>, 900): they
    /// close in by their own chase, and Caer Caledon was taken with it (43c43aa; 1.2.2 regression audit, item 3). Pure.
    /// </summary>
    public static bool StrikesFromHere(bool isLord, float toTarget, float heightGap, bool keep, bool standsBack) =>
        heightGap <= StrikeFloorHeight &&
        (!isLord || (standsBack ? RvrLordReach.InReach(keep, toTarget) : toTarget <= AutonomousWorldBotController.BattlegroundLordStrike));

    /// <summary>The lord's strike reach for a bot of this role (pure): <see cref="LordDamageReachFor(GameKeepGuard)"/> for one
    /// that stands back, v1.2's 900 for melee and tanks.</summary>
    public static float LordStrikeReach(GameKeepGuard lord, bool standsBack) =>
        standsBack ? LordDamageReachFor(lord) : AutonomousWorldBotController.BattlegroundLordStrike;

    /// <summary>The lord's strike reach (<see cref="RvrLordReach.For"/>): a keep's or a tower's.</summary>
    public static float LordDamageReachFor(GameKeepGuard lord) => RvrLordReach.For(IsKeepLord(lord));

    /// <summary>The lord stands in a keep (not a tower): his damage radius is the keep's (Keeps.GuardLord.DamageRadiusFor).</summary>
    public static bool IsKeepLord(GameKeepGuard lord) => lord?.Component?.Keep is GameKeep;

    /// <summary>
    /// #416: how near the lord a stormer strikes him from, melee, caster, archer or healer alike. A keep's lord takes no
    /// damage from an attacker (or its pet) farther than <see cref="Keeps.GuardLord.KeepDamageRadius"/> (400; GuardLord.TakeDamage,
    /// "immune to damage from this range"), but stormers struck him from up to 900
    /// (<see cref="AutonomousWorldBotController.BattlegroundLordStrike"/>), so casters and archers on his floor cast and shot
    /// for nothing. Owner's PC, build 43c43aa (Caer Caledon): storms reached the lord (atLord 1-5 within 800) and he lost
    /// 1-3% (his lowest 97%). 50 inside his radius, for the bot's step and the 3D distance. A stormer beyond it walks on to him.
    /// </summary>
    public const float LordDamageReach = Keeps.GuardLord.KeepDamageRadius - RvrLordReach.Margin;

    /// <summary>A gathering rally that drew fewer than <see cref="MinimumRally"/> for this long, with that many of the realm in
    /// the battleground, is re-placed (<see cref="IsBarren"/>).</summary>
    public const long BarrenMilliseconds = 5 * 60_000;
    /// <summary>The spots a realm's rally left as barren that are remembered for the keep (the oldest goes first).</summary>
    public const int MaximumBarren = 4;

    /// <summary>
    /// A gathering rally that never drew <see cref="MinimumRally"/> (its peak, <paramref name="peakRallied"/>) in
    /// <see cref="BarrenMilliseconds"/> while at least that many of the realm are in the battleground stands where the realm
    /// cannot gather (c165c90: Hibernia's rally at +60 read 0-4 for 23 minutes with 22-36 Hibernians inside). Pure.
    /// </summary>
    public static bool IsBarren(long gatheringMilliseconds, int peakRallied, int inside) =>
        gatheringMilliseconds >= BarrenMilliseconds && peakRallied < MinimumRally && inside >= MinimumRally;

    /// <summary>
    /// A gathering rally re-planned (barren, or the other realm's re-plan) stays where it is when its spot is still
    /// <see cref="RallySeparation"/> from the other realms' rallies (<paramref name="currentFromOthers"/>) and the new plan
    /// is not (<paramref name="plannedApart"/>), or the new plan only found a spot that already gathered nobody
    /// (<paramref name="plannedBarren"/>). Owner's PC, build 0acc99b (Thidranki 2026-11-15 20:53): Hibernia's barren re-plan
    /// put it on Midgard's side, 932 from Midgard's rally, and Midgard's re-plan then put both on 36133,38275 (apart=0). Pure.
    /// </summary>
    public static bool KeepsSpot(float currentFromOthers, bool plannedApart, bool plannedBarren) =>
        currentFromOthers >= RallySeparation && (!plannedApart || plannedBarren);

    /// <summary>Two plans agree on a rally spot when it lies this near (flat).</summary>
    public const float SameSpotSlack = 50f;

    /// <summary><see cref="InLordFight(float, float)"/> for a living and the lord.</summary>
    public static bool InLordFight(GameLiving living, GameLiving lord) =>
        living != null && lord != null && living.CurrentRegionID == lord.CurrentRegionID &&
        InLordFight(living.GetDistanceTo(lord), Math.Abs(living.Z - lord.Z));

    /// <summary>Within this of the breach a stormer counts as at the gate (BG_RALLY_REGROUP's fell=).</summary>
    public const float GateZoneRadius = 700f;

    /// <summary>
    /// Where a stormer fell, for BG_RALLY_REGROUP: "lordFloor" (in his fight), "gate" (within <see cref="GateZoneRadius"/> of
    /// the breach), "inside" (nearer the lord than the breach is: through the gate, in the courtyard or the keep) or
    /// "outside" (the field and the rally). Pure.
    /// </summary>
    public static string DeathPlace(float toGate, float toLord, float gateToLord, float heightToLord) =>
        InLordFight(toLord, heightToLord) ? "lordFloor"
        : toGate <= GateZoneRadius ? "gate"
        : toLord < gateToLord ? "inside"
        : "outside";

    /// <summary>What killed a stormer, for BG_RALLY_REGROUP.</summary>
    public enum KillerKind { Guard, Lord, Holder, OtherAttacker, Other }

    /// <summary>The kind of a stormer's killer: the keep's guards and lord, the holder's bots, players and pets, the other
    /// attacking realm, or anything else (a monster). Pure.</summary>
    public static KillerKind KillerOf(bool keepGuard, bool lord, eRealm killerRealm, eRealm holder, eRealm victim) =>
        lord ? KillerKind.Lord
        : keepGuard ? KillerKind.Guard
        : killerRealm == eRealm.None || killerRealm == victim ? KillerKind.Other
        : killerRealm == holder ? KillerKind.Holder
        : KillerKind.OtherAttacker;

    /// <summary>A stormer that fell during an attempt: where (<see cref="DeathPlace"/>), to what, and how far from the gate and the lord.</summary>
    public readonly record struct FallenStormer(string Place, KillerKind Killer, float ToGate, float ToLord);

    private static readonly string[] Places = { "outside", "gate", "inside", "lordFloor" };

    /// <summary>
    /// BG_RALLY_REGROUP's account of the attempt's fallen: "fell=outside:5,gate:2,inside:0,lordFloor:0
    /// killers=guard:3,lord:0,holder:4,otherAttacker:1,other:0 fellMedianToGate=1500 fellMedianToLord=3400" (-1 with none). Pure.
    /// </summary>
    public static string SummariseFallen(IReadOnlyCollection<FallenStormer> fallen)
    {
        string places = string.Join(",", Places.Select(place => $"{place}:{fallen.Count(f => f.Place == place)}"));
        string killers = string.Join(",", Enum.GetValues<KillerKind>().Select(kind =>
            $"{char.ToLowerInvariant(kind.ToString()[0])}{kind.ToString()[1..]}:{fallen.Count(f => f.Killer == kind)}"));
        return $"fell={places} killers={killers} fellMedianToGate={Median(fallen.Select(f => f.ToGate))} " +
               $"fellMedianToLord={Median(fallen.Select(f => f.ToLord))}";

        static int Median(IEnumerable<float> values)
        {
            float[] sorted = values.OrderBy(v => v).ToArray();
            return sorted.Length == 0 ? -1 : (int)sorted[sorted.Length / 2];
        }
    }

    /// <summary>While an attempt runs, rallied bots go up in groups at least this big (never one at a time). Pure.</summary>
    public static int ReinforcementBatch(int needed) => Math.Max(4, (needed + 3) / 4);

    /// <summary>A rally nobody asked about for this long (the lord shielded again, or the realm away) starts over.</summary>
    public const long LapseMilliseconds = 60_000;
    public static bool IsLapsed(long lastAsked, long now) => lastAsked > 0 && now - lastAsked > LapseMilliseconds;

    /// <summary>Half the stormers fallen ends an attempt only once the lord has lost nothing for this long.</summary>
    public const long ProgressGraceMilliseconds = 30_000;

    /// <summary>
    /// Why an attempt is over (null while it goes on). Half the stormers fallen ends it only while none of them is up the
    /// lord's tower (<paramref name="upTheTower"/>: climbing his stair or on his floor) and he has lost nothing for
    /// <see cref="ProgressGraceMilliseconds"/>; the fallen come back as reinforcements meanwhile. Owner's PC, build 95af6fd
    /// (Thidranki 2026-11-15 22:37-23:00): 15 attempts all ended "half the stormers fell" after 0.4-2.0 minutes; the two
    /// that reached Lady Thidranki in numbers (lordFloor:7 and :3, her lowest 97%) ended 1.5-1.6 minutes in, while stormers were
    /// still arriving on her floor, and their 13 and 9 still standing walked back out to the rally.
    /// A storm that is killing the keep's guards is working too (<paramref name="sinceGuardKillMilliseconds"/>: since a guard of
    /// the keep last fell): half fallen ends it only <see cref="GuardProgressGraceMilliseconds"/> after the last guard kill, and
    /// a guard kill counts as progress against "no progress". Owner's PC, build 4d48f42 (2026-11-16 05:39-07:56): 105 of 106
    /// attempts ended "half the stormers fell" after a median 1.2 minutes (at most 3.2) while the gate's guards stood at
    /// 14-19 of 19 (Thidranki) and 17-27 of 27 (Murdaigean); the 5 of c3cd93c ended so after 0.8-3.1 minutes with
    /// passedGate 0-2. Guards stay dead 5-25 minutes (guard_respawn 15 +/- 10), so a storm that kills them makes the next
    /// one easier. Pure.
    /// </summary>
    public static string AttemptOver(int engaged, int alive, int lordPercent, int lowestLordPercent, long sinceProgressMilliseconds,
        int upTheTower = 0, long sinceGuardKillMilliseconds = long.MaxValue)
    {
        if (engaged > 0 && alive == 0) return "every stormer fell";
        if (engaged > 0 && alive * 2 <= engaged && upTheTower == 0 && sinceProgressMilliseconds >= ProgressGraceMilliseconds &&
            sinceGuardKillMilliseconds >= GuardProgressGraceMilliseconds)
            return "half the stormers fell";
        if (lowestLordPercent <= 85 && lordPercent >= 95) return "the lord healed back";
        if (Math.Min(sinceProgressMilliseconds, sinceGuardKillMilliseconds) >= NoProgressMilliseconds) return "no progress on the lord";
        return null;
    }

    /// <summary>Half the stormers fallen ends an attempt only once no guard of the keep has fallen for this long.</summary>
    public const long GuardProgressGraceMilliseconds = 45_000;

    // ---- Clearing the gate (owner, 2026-11-16: "make the attack work the way a real Thidranki/Murdaigean zerg did") ----
    // Players pulled the gate's guards from outside and killed them one at a time, every one of them on the same guard, the
    // healers behind and the casters at range, and only then poured in. Owner's PC, build 4d48f42: in all 140 stormer fight
    // samples a GuardFighter (128) or GuardCommander (11) was on the bot, 62-75 from it, 218-798 from the gate (median 485),
    // with the bot alone against it; the march samples at seconds 0-49 of the attempt stood 1,514-2,697 from the gate, so
    // the stormers came to the gate strung out, ran past the live guards and fought them one by one.

    /// <summary>A keep guard this near the breach (flat) and on its floor stands at the gate: the storm clears it first.</summary>
    public const float GateGuardRadius = 1_100f;
    /// <summary>...on the gate's floor: not a guard up on the wall or the tower above it.</summary>
    public const float GateGuardHeight = 250f;

    /// <summary>A guard at the gate (<see cref="GateGuardRadius"/>, <see cref="GateGuardHeight"/>); never the lord, and never
    /// a keep guard that can't be fought (<paramref name="canBeFought"/> false: see <see cref="CanBeFought"/>). Pure.</summary>
    public static bool IsGateGuard(bool isLord, float flatToGate, float heightToGate, bool canBeFought = true) =>
        !isLord && canBeFought && flatToGate <= GateGuardRadius && Math.Abs(heightToGate) <= GateGuardHeight;

    /// <summary>
    /// A keep guard the storm can fight: not a peaceful or untargetable one (<see cref="GameNPC.eFlags.PEACE"/>,
    /// <see cref="GameNPC.eFlags.CANTTARGET"/>). #855, rc.3 build 1226c04e6f56
    /// (Thidranki 2026-11-28/29): Thidranki Faste's guards include a FrontierHastener (Keeps.FrontierHastener, a GameKeepGuard
    /// flagged PEACE) 210 from outer gate 252000301, on its floor, nearer than any of its seven fighters (419-1,099). Counted as a
    /// gate guard it could never fall, so all 215 clears ended "stalled" (40 of 707 gate guards killed), and whenever no fighter
    /// was on a stormer it was the called guard, which nobody can attack, so the storm walked past the live fighters.
    /// </summary>
    public static bool CanBeFought(GameKeepGuard guard) => guard != null && (guard.Flags & (GameNPC.eFlags.PEACE | GameNPC.eFlags.CANTTARGET)) == 0;

    /// <summary>A keep guard's post the rally and the tower's foot keep clear of: a guard that can be fought, not the lord.</summary>
    private static bool IsThreatPost(GameKeepGuard guard) => guard is not GuardLord && guard.SpawnPoint != null && CanBeFought(guard);

    /// <summary>A gate guard as <see cref="CallGateGuard"/> sees it: its id, its flat distance to the breach, and whether it
    /// is fighting one of the storm's own.</summary>
    public readonly record struct GateGuardFact(int Id, float ToGate, bool OnStormer);

    /// <summary>
    /// The gate guard the whole storm fights (index into <paramref name="guards"/>, -1 with none): the one already called
    /// while it stands, else the one on a stormer nearest the gate, else the nearest the gate. Everyone on one guard, as a
    /// zerg's assist train did. Pure.
    /// </summary>
    public static int CallGateGuard(IReadOnlyList<GateGuardFact> guards, int current)
    {
        int best = -1;
        for (int i = 0; i < guards.Count; i++)
        {
            if (current != 0 && guards[i].Id == current) return i;
            bool better = best < 0 ||
                          (guards[i].OnStormer != guards[best].OnStormer
                              ? guards[i].OnStormer
                              : guards[i].ToGate < guards[best].ToGate);
            if (better) best = i;
        }
        return best;
    }

    /// <summary>A stormer this near the breach (flat), not yet through it, is at the gate: it clears it with the others.</summary>
    public const float ClearZoneRadius = 1_600f;
    /// <summary>A clear that killed no gate guard for this long (since it began or since the last kill) is given up: the
    /// storm goes on in, as before.</summary>
    public const long ClearStallMilliseconds = 45_000;

    /// <summary>Whether the clear still holds the storm at the gate: a gate guard stands and the clear has not stalled. Pure.</summary>
    public static bool ClearHolds(int gateGuardsAlive, long sinceClearProgressMilliseconds) =>
        gateGuardsAlive > 0 && sinceClearProgressMilliseconds < ClearStallMilliseconds;

    /// <summary>Whether a stormer is at the gate for the clear: not through it, and within <see cref="ClearZoneRadius"/>. Pure.</summary>
    public static bool InClearZone(float flatToGate, bool gatePassed) => !gatePassed && flatToGate <= ClearZoneRadius;

    /// <summary>What a stormer does in the clear: strike the called guard, walk nearer to it, or stand back (a healer).</summary>
    public enum ClearStep { Strike, Approach, StandBack }

    /// <summary>
    /// A caster or archer strikes the called guard from this far, and walks nearer from farther. #1001, rc.5 e3e9016370dd
    /// (Thidranki 2026-12-02): at 1,350 every ranged stormer in the clear's strike step stood 824-1,150 from the called guard
    /// with attacking=False and casting=False (7 samples), while those that shot it stood 287-690 from it.
    /// </summary>
    public const float ClearRangedReach = 750f;
    /// <summary>
    /// A melee stormer strikes the called guard from this near, and walks to it from farther. #1001, rc.5 e3e9016370dd: with
    /// no reach (a melee bot "walks to it in the fight") the strike step stopped the bot every turn, and all 8 melee samples
    /// of it stood 438-1,180 from the called guard (most on the gate point itself), attacking=False and moving=False; melee
    /// stormers that hit it stood 24-80 from it.
    /// </summary>
    public const float ClearMeleeReach = 200f;
    /// <summary>A healer stands back from the called guard but within this of it (a heal reaches 2,000 on the gate's floor).</summary>
    public const float ClearHealerReach = 1_200f;

    /// <summary>
    /// Each role's step in the clear: melee bots strike the called guard once within <see cref="ClearMeleeReach"/>, casters and
    /// archers strike it from where they stand once within <see cref="ClearRangedReach"/>, and both walk to it from farther
    /// (#1001: the strike step stops the bot, so a strike out of reach stood still), healers stand back within
    /// <see cref="ClearHealerReach"/> and heal the stormers (BotBrain's battleground heal). A melee bot, caster or archer whose
    /// called guard stands off its floor (<paramref name="heightGap"/> over <see cref="StrikeFloorHeight"/>) walks to it first:
    /// #855, the stormer's fight turn drops a target off its floor (<see cref="StrikesFromHere"/>), so a strike from there only
    /// stopped the bot, turn after turn, and it never reached the guard (gate guards count out to
    /// <see cref="GateGuardHeight"/>, and the field outside Thidranki Faste's gate falls from 3,720 to about 3,550). Pure.
    /// </summary>
    public static ClearStep ClearAction(bool healer, bool ranged, float toGuard, float heightGap = 0) =>
        healer ? toGuard > ClearHealerReach ? ClearStep.Approach : ClearStep.StandBack
        : Math.Abs(heightGap) > StrikeFloorHeight ? ClearStep.Approach
        : toGuard > (ranged ? ClearRangedReach : ClearMeleeReach) ? ClearStep.Approach
        : ClearStep.Strike;

    /// <summary>A stormer this much nearer the gate than the middle of its pack waits for the pack on the march...</summary>
    public const float MarchSpread = 450f;
    /// <summary>...only in the attempt's first this long (nothing waits for ever on a straggler).</summary>
    public const long MarchWindowMilliseconds = 75_000;

    /// <summary>
    /// Whether a stormer on the march from the rally waits for its pack: it is more than <see cref="MarchSpread"/> ahead of
    /// the pack's median distance to the gate (<paramref name="packToGate"/>, -1 with none), still outside the gate's zone,
    /// not in a fight, and the attempt is young. The pack reaches the gate's guards together instead of one by one. Pure.
    /// </summary>
    public static bool MarchHolds(float toGate, float packToGate, bool inFight, long attemptMilliseconds) =>
        !inFight && attemptMilliseconds < MarchWindowMilliseconds && packToGate > 0 && toGate > ClearZoneRadius &&
        packToGate - toGate > MarchSpread;

    /// <summary>The median of <paramref name="values"/> (-1 with none). Pure.</summary>
    public static float Median(IReadOnlyCollection<float> values)
    {
        if (values.Count == 0) return -1;
        float[] sorted = values.OrderBy(v => v).ToArray();
        return sorted[sorted.Length / 2];
    }

    /// <summary>A healer storming heals a fellow stormer of its realm below this health, within this range.</summary>
    public const int StormerHealBelowPercent = 85;
    public const float StormerHealRadius = 2_000f;

    public enum Step { None, Rally, Storm }

    /// <summary>A bot's order: its step, the rally point, the progress text; for a stormer also the foot of the lord's tower
    /// (<see cref="TowerFootIndex"/>, null with none), whether the climb from it is open, and the attempt it belongs to.</summary>
    public readonly record struct Order(Step Step, Vector3 Point, string Progress, Vector3? Foot = null, bool ClimbOpen = true,
        long Attempt = 0, Vector3? Gate = null, float PackToGate = -1)
    {
        public bool Hold => Step == Step.Rally;
    }

    /// <summary>
    /// The foot of the lord's tower: the last point of the walk from the breach to him that stands at least this far below
    /// him (the ground floor; Thidranki Faste's ground is 864-872 under Lady Thidranki, her stair's first flights 539 and less).
    /// </summary>
    public const float FootDrop = 600f;
    /// <summary>A stormer this near the foot (flat, and on its floor) waits there for the climb.</summary>
    public const float FootRadius = 300f;
    public const float FootRise = 150f;
    /// <summary>The foot keeps this far (3D) from every guard's post on the way, stepping back along the walk if it must.</summary>
    public const float FootGuardClearance = 600f;
    /// <summary>The climb goes once this share of the standing stormers inside the walls has reached the foot...</summary>
    public const int FootShare = 70;
    /// <summary>...or this long after the first of them reached it (was 25 s of one waiter's unbroken wait on 4d48f42).</summary>
    public const long FootWaitMilliseconds = 12_000;
    /// <summary>A climb, once called, stays open this long, and for as long as anyone of it is still up the tower: everyone at
    /// the foot (and arriving) goes up in it.</summary>
    public const long ClimbWindowMilliseconds = 10_000;

    /// <summary>
    /// Which point of the walk from the breach to the lord (<paramref name="path"/>, its corners in order) is the foot of his
    /// tower: the last at least <see cref="FootDrop"/> below him, never the walk's end; stepped back along the walk while a
    /// guard's post stands within <see cref="FootGuardClearance"/> of it (<paramref name="guardClearance"/>, 3D) and the point
    /// before is still on the ground floor. -1 with none (a lord less than <see cref="FootDrop"/> above the ground, or no point
    /// of the walk clear of the guards' posts: the stormers walk straight at him, as before #280). Owner's PC, build 95af6fd
    /// (Thidranki 2026-11-15 22:37-23:00): of 122 stormers fallen in 15 attempts, 107 fell before her floor; the 15 that fell
    /// on it reached it one or two at a time, 30-60 s into the attempt. Build 4d48f42 (2026-11-16 05:39-06:27): Dun
    /// Murdaigean's walk had no point clear (BG_TOWER_FOOT guardClear=188, 4,314 up its ramp, beside a guard's post) and the
    /// first choice stood; no stormer of 11 attempts ever reached it (footPeak=0, bestToLord 885-3,316). Pure.
    /// </summary>
    public static int TowerFootIndex(IReadOnlyList<Vector3> path, Vector3 lord, Func<Vector3, float> guardClearance)
    {
        if (path == null || path.Count < 2) return -1;
        int foot = -1;
        for (int i = 0; i < path.Count - 1; i++)
            if (lord.Z - path[i].Z >= FootDrop) foot = i;
        if (foot < 0) return -1;
        int pick = foot;
        while (pick > 0 && guardClearance(path[pick]) < FootGuardClearance && lord.Z - path[pick - 1].Z >= FootDrop) pick--;
        return guardClearance(path[pick]) >= FootGuardClearance ? pick : -1;
    }

    /// <summary>
    /// Whether the climb from the foot goes now: someone is there (<paramref name="atFoot"/>) and either nobody else is on the
    /// way inside the walls (<paramref name="comingInside"/>: standing stormers through the gate, neither at the foot nor up the
    /// tower), or <see cref="FootShare"/> of those inside are there, or the first reached it
    /// <see cref="FootWaitMilliseconds"/> ago (<paramref name="footHeldMilliseconds"/>). The wave goes up the stair together,
    /// as players' zergs did. Stormers still outside (fighting at the gate or back at the rally) are not waited for: on
    /// 4d48f42 every standing stormer counted, most were still outside or dead before the gate (fell outside 78, gate 51,
    /// inside 25 of 154), at most 2 ever stood at the foot (footPeak), and no climb went in any of 25 attempts (climbs=-). Pure.
    /// </summary>
    public static bool ClimbGoes(int atFoot, int comingInside, long footHeldMilliseconds) =>
        atFoot > 0 && (comingInside <= 0 || atFoot * 100 >= FootShare * (atFoot + comingInside) ||
                       footHeldMilliseconds >= FootWaitMilliseconds);

    /// <summary>The climb from the foot in one attempt: since when its first stormer stands there (0 with none since the last
    /// climb), until when the climb is open, and whether one went.</summary>
    public readonly record struct FootClimb(long FootFirstAt, long OpenUntil, bool Climbed)
    {
        public bool IsOpen(long now) => now < OpenUntil;
    }

    /// <summary>
    /// One count of the foot (every <see cref="CountMilliseconds"/>): a climb that went stays open while any stormer is up the
    /// tower (<paramref name="upTheTower"/>), so the ones arriving join a climb that is working instead of waiting below it;
    /// a shut foot starts its clock at the first arrival and keeps it when that one falls (4d48f42 reset it whenever the foot
    /// stood empty, so a lone waiter under the keep's guards never saw its 25 s); the climb goes when
    /// <see cref="ClimbGoes"/> says. <paramref name="wentNow"/>: a climb was called by this count. Pure.
    /// </summary>
    public static FootClimb NextClimb(FootClimb climb, int atFoot, int comingInside, int upTheTower, long now, out bool wentNow)
    {
        wentNow = false;
        if (climb.Climbed && upTheTower > 0)
            climb = climb with { OpenUntil = Math.Max(climb.OpenUntil, now + ClimbWindowMilliseconds) };
        if (climb.IsOpen(now)) return climb;
        if (atFoot > 0 && climb.FootFirstAt == 0) climb = climb with { FootFirstAt = now };
        if (!ClimbGoes(atFoot, comingInside, climb.FootFirstAt == 0 ? 0 : now - climb.FootFirstAt)) return climb;
        wentNow = true;
        return new FootClimb(0, now + ClimbWindowMilliseconds, true);
    }

    /// <summary>A stormer through the gate: nearer the lord (flat) than the breach is, as BG_RALLY_REGROUP's passedGate. Pure.</summary>
    public static bool ThroughTheGate(float flatToLord, float gateToLord) => flatToLord < gateToLord;

    /// <summary>
    /// In the lord's fight, whom a stormer strikes: casters, archers and healers (<paramref name="rangedOrHealer"/>) the lord;
    /// a melee bot the guard (or defender) on it (<paramref name="enemyOnMe"/>), else the lord. Before, everyone in his fight
    /// took the nearest guard hitting a realm-mate first (95af6fd: on her floor the stormers fought her Scouts, Armsmen and
    /// Albion's bots, and she never went below 97%). Pure.
    /// </summary>
    public static bool StrikesLordFirst(bool rangedOrHealer, bool enemyOnMe) => rangedOrHealer || !enemyOnMe;

    /// <summary>The other attacking realm's storm is joined (with half of what is needed, <see cref="ShouldStorm"/>) only this
    /// soon after it went up: its push, not its tail. On 95af6fd 9 of the 17 storms went 0.0-0.6 minutes after the realm's
    /// previous attempt ended, with 8-12 of 12-16, because the other realm was still storming; together they put one
    /// stormer on her floor.</summary>
    public const long JoinWindowMilliseconds = 45_000;
    public static bool JoinsOtherStorm(long? otherStormAgeMilliseconds) =>
        otherStormAgeMilliseconds is { } age && age <= JoinWindowMilliseconds;

    /// <summary>A rally ready to go waits up to this long for the other attacking realm's (was 45 s: the other realm now
    /// joins with <see cref="PatientSharePercent"/> of its need, not half, and needs longer to get there)...</summary>
    public const long PartnerWaitMilliseconds = 90_000;
    /// <summary>...while that one gathers and has this share of what it needs (it then goes with <see cref="PatientSharePercent"/>,
    /// as it would join a storm).</summary>
    public const int PartnerReadyShare = 40;

    /// <summary>
    /// Whether a realm's ready rally holds for the other attacking realm's, so the two go up together and the holder's guards
    /// and defenders split between them (95af6fd: the two storms that went together within 5 s, 22:46:45/50 and 22:51:53/54,
    /// put 14 of the 15 stormers that fell on her floor there and took her to 97-98%). Only for
    /// <see cref="PartnerWaitMilliseconds"/>, and only while the other gathers with <see cref="PartnerReadyShare"/> and is not
    /// yet ready itself. Pure.
    /// </summary>
    public static bool HoldsForOtherRealm(long waitedMilliseconds, bool otherGathering, int otherRallied, int otherNeeded) =>
        waitedMilliseconds < PartnerWaitMilliseconds && otherGathering && otherNeeded > 0 && otherRallied < otherNeeded &&
        otherRallied * 100 >= PartnerReadyShare * otherNeeded;

    /// <summary>
    /// BG_RALLY_REGROUP's account of arrivals on the lord's floor: how many stormers reached it, the seconds into the attempt
    /// each first stood there, the spread from first to last, when the climbs from the foot went, and the most that waited at
    /// the foot at once: "floorArrivals=3 arrivalSeconds=35,40,40 arrivalSpread=5 climbs=30 footPeak=14". Pure.
    /// </summary>
    public static string SummariseArrivals(IReadOnlyList<int> arrivalSeconds, IReadOnlyList<int> climbSeconds, int footPeak)
    {
        int[] sorted = arrivalSeconds.OrderBy(second => second).ToArray();
        return $"floorArrivals={sorted.Length} arrivalSeconds={(sorted.Length == 0 ? "-" : string.Join(",", sorted))} " +
               $"arrivalSpread={(sorted.Length == 0 ? -1 : sorted[^1] - sorted[0])} " +
               $"climbs={(climbSeconds.Count == 0 ? "-" : string.Join(",", climbSeconds))} footPeak={footPeak}";
    }

    private sealed class Rally
    {
        public ushort Region;
        public eRealm Realm;
        public int KeepId;
        public eRealm KeepRealm;
        public int GateId;
        public Vector3? Point;
        public bool Storming;
        public long GatherSince, AttemptSince, LastProgress, NextCount, LastAsked, NextStatusLog;
        public int Rallied, RalliedPlayers, Needed, Modelled, Inside, Engaged, LowestPercent, OnLordFloor, AtLord, InLordReach, PeakInLordReach;
        /// <summary>The rally point's distance to the nearest guard post (<see cref="RallyGuardClearance"/>).</summary>
        public float GuardClear;
        /// <summary>The rally point's bearing off the breach's outward side (<see cref="RallyBearings"/>).</summary>
        public float Bearing;
        /// <summary>When the point was placed, and the other attacking realms' rally points it was placed away from.</summary>
        public long ResolvedAt;
        public Vector3[] Avoided = Array.Empty<Vector3>();
        /// <summary>Placed as a pair with the other attacking realm's rally (<see cref="RallyPairs"/>), and at which of the keep's
        /// plan generations (a newer one re-places a gathering rally).</summary>
        public bool Joint;
        public int PlacedGeneration;
        /// <summary>Since when the rally has gathered at its spot, and the most it drew there (<see cref="IsBarren"/>).</summary>
        public long BarrenSince;
        public int PeakRallied;
        /// <summary>This attempt: the least height under the lord of a stormer near his tower, and whether its lord path and
        /// tower climb were logged (BG_LORD_PATH, once each per attempt).</summary>
        public float BestBelowLord = float.MaxValue;
        public bool LordPathLogged, TowerPathLogged;
        // Since the last BG_RALLY_STATUS: the realm's deaths here, and the fights its holders and stormers left alone.
        public int DiedToGuards, DiedOther, Refused, Dropped;
        /// <summary>The breach and the lord as last counted (for where the stormers fell and how far they got).</summary>
        public Vector3? GatePoint, LordPoint;
        /// <summary>This attempt: the stormers that fell and where, the ones that got nearer the lord than the breach is, and
        /// the nearest any stormer came to him.</summary>
        public readonly List<FallenStormer> Fallen = new();
        public readonly HashSet<long> PassedGate = new();
        public float BestToLord = float.MaxValue;
        /// <summary>The gamebots that went up. Each also holds a battleground-wave duty lease for this rally (docs/DUTY-LEASE.md).</summary>
        public readonly HashSet<long> Committed = new();
        /// <summary>This attempt: the foot of the lord's tower (null with none), its climb (<see cref="NextClimb"/>), the
        /// climbs' seconds into the attempt, the most at the foot at once, and each stormer's first second on the lord's
        /// floor.</summary>
        public Vector3? Foot;
        public FootClimb Climb;
        public readonly List<int> Climbs = new();
        public int FootPeak;
        /// <summary>The most stormers up the lord's tower at once in this attempt (BG_RALLY_REGROUP's upPeak=; #855: BG_TOWER_CLIMB's
        /// upTheTower= is counted as the climb is called, before anyone has gone up, so it always read 0).</summary>
        public int UpPeak;
        public readonly List<int> FloorArrivals = new();
        public readonly HashSet<long> OnFloorSeen = new();
        /// <summary>Since when the gathering rally has been ready to go (0 while not), for <see cref="HoldsForOtherRealm"/>.</summary>
        public long ReadySince;
        /// <summary>This attempt's clear of the gate: the gate guards standing (at the first count, and now), how many fell,
        /// since when a stormer stood at the gate (0 before), the last gate-guard kill, whether the clear is over (and why),
        /// the guard called, the peak of stormers at the gate; the keep's guards as last counted and since when none fell; the
        /// pack's median distance to the gate on the march; the march holds and heals on stormers; and what killed stormers
        /// among the guards (their kinds).</summary>
        public int GateGuardsAtStart = -1, GateGuardsAlive, GateGuardsKilled, CalledGuard, ClearPeak, GuardsAlivePrev = -1, GuardsKilled,
            MarchHoldTurns, HealPicks, GoingAtStorm, InsideAtStorm;
        public long ClearSince, LastClearProgress, LastGuardKill;
        public string ClearEnded;
        public float PackToGate = -1;
        public readonly Dictionary<string, int> GuardKillerKinds = new();
        public string LeaseOwner = string.Empty, KeepName = string.Empty;
    }

    /// <summary>The duty lease owner of a realm's rally in a battleground.</summary>
    public static string RallyLeaseOwner(ushort region, eRealm realm) => $"bg-rally:{region}:{(int)realm}";

    /// <summary>A gamebot goes up with the rally: it is committed, and its time is the rally's until the attempt ends or it dies.
    /// Real players are never leased; they only add weight to the count (PlayersAtRally).</summary>
    private static bool CommitBot(Rally rally, GameBot bot)
    {
        if (!rally.Committed.Add(bot.DatabaseID)) return false;
        BotDutyLeases.Claim(bot, eDutyLeaseKind.BattlegroundWave, rally.LeaseOwner, DutyLeaseReason.BattlegroundRally, rally.KeepName);
        return true;
    }

    private static readonly ConcurrentDictionary<(ushort Region, eRealm Realm), Rally> Rallies = new();

    // When each realm's rally was last seen storming, per region; read without the rallies' locks (no lock order between
    // realms). A storm not seen for 30 s (the attempt ended, or the realm left) no longer counts.
    private static readonly ConcurrentDictionary<(ushort Region, eRealm Realm), long> StormingSeen = new();
    public const long StormSeenMilliseconds = 30_000;
    public const long StatusLogMilliseconds = 60_000;

    private static bool OtherRealmStorming(ushort region, eRealm realm, eRealm holder, long now) =>
        StormingSeen.Any(pair => pair.Key.Region == region && pair.Key.Realm != realm && pair.Key.Realm != holder &&
                                 now - pair.Value <= StormSeenMilliseconds);

    // When each realm's current attempt went up, per region (read without the rallies' locks, as StormingSeen).
    private static readonly ConcurrentDictionary<(ushort Region, eRealm Realm), long> StormStartedAt = new();

    /// <summary>How long ago the youngest storm of another attacking realm went up (null with none going).</summary>
    private static long? OtherStormAge(ushort region, eRealm realm, eRealm holder, long now)
    {
        long? youngest = null;
        foreach (var pair in StormStartedAt)
        {
            if (pair.Key.Region != region || pair.Key.Realm == realm || pair.Key.Realm == holder) continue;
            if (!StormingSeen.TryGetValue(pair.Key, out long seen) || now - seen > StormSeenMilliseconds) continue;
            long age = Math.Max(0, now - pair.Value);
            if (youngest == null || age < youngest) youngest = age;
        }
        return youngest;
    }

    // Each realm's gathering state, per region, as last counted (read without the rallies' locks): what it has and needs,
    // whether it gathers, and since when it has been ready (0 while not).
    private readonly record struct Readiness(int Rallied, int Needed, bool Gathering, long ReadySince, long Seen);
    private static readonly ConcurrentDictionary<(ushort Region, eRealm Realm), Readiness> Readinesses = new();
    public const long ReadinessSeenMilliseconds = 15_000;

    /// <summary>The other attacking realm's gathering state (the one nearest ready with several), null with none fresh.</summary>
    private static Readiness? OtherReadiness(ushort region, eRealm realm, eRealm holder, long now)
    {
        Readiness? best = null;
        foreach (var pair in Readinesses)
        {
            if (pair.Key.Region != region || pair.Key.Realm == realm || pair.Key.Realm == holder) continue;
            if (now - pair.Value.Seen > ReadinessSeenMilliseconds) continue;
            if (best is not { } held || pair.Value.Rallied * held.Needed > held.Rallied * pair.Value.Needed) best = pair.Value;
        }
        return best;
    }

    // Each realm's rally point, per region, as last seen by Decide; read without the rallies' locks, as StormingSeen. A
    // point not asked about for LapseMilliseconds (the rally lapsed) no longer counts.
    private readonly record struct PlacedRally(int KeepId, Vector3 Point, long ResolvedAt, long Seen);
    private static readonly ConcurrentDictionary<(ushort Region, eRealm Realm), PlacedRally> RallyPoints = new();

    /// <summary>The other attacking realms' current rally points at this keep (not the holder's, not this realm's).</summary>
    private static List<(eRealm Realm, PlacedRally Placed)> OtherRallies(ushort region, eRealm realm, AbstractGameKeep keep, long now) =>
        RallyPoints.Where(pair => pair.Key.Region == region && pair.Key.Realm != realm && pair.Key.Realm != keep.Realm &&
                                  pair.Value.KeepId == keep.KeepID && now - pair.Value.Seen <= LapseMilliseconds)
            .Select(pair => (pair.Key.Realm, pair.Value)).ToList();

    /// <summary>
    /// This bot of the realm holds at its rally (not one of an attempt's stormers): <paramref name="point"/> is where. The
    /// controller's fight turn uses it to keep the holders out of fights that are not theirs.
    /// </summary>
    public static bool IsRallying(ushort region, eRealm realm, long botId, out Vector3 point)
    {
        point = default;
        if (!Rallies.TryGetValue((region, realm), out Rally rally)) return false;
        lock (rally)
        {
            if (rally.Point is not { } at || IsLapsed(rally.LastAsked, GameLoop.GameLoopTime) ||
                rally.Storming && rally.Committed.Contains(botId)) return false;
            point = at;
            return true;
        }
    }

    /// <summary>
    /// #600 step 2 (rc.5): every realm's keep rally that stands now (placed and asked about within
    /// <see cref="LapseMilliseconds"/>), with its keep and point, for the muster parties formed at the rally
    /// (AutonomousBotGroupCoordinator.FormRallyParties).
    /// </summary>
    public static List<(ushort Region, eRealm Realm, int KeepId, Vector3 Point)> StandingRallies(long now)
    {
        var standing = new List<(ushort, eRealm, int, Vector3)>();
        foreach (Rally rally in Rallies.Values)
            lock (rally)
                if (rally.Point is { } at && rally.KeepId > 0 && !IsLapsed(rally.LastAsked, now))
                    standing.Add((rally.Region, rally.Realm, rally.KeepId, at));
        return standing;
    }

    /// <summary>This bot is one of its realm's stormers on the way up to the lord.</summary>
    public static bool IsStorming(ushort region, eRealm realm, long botId)
    {
        if (!Rallies.TryGetValue((region, realm), out Rally rally)) return false;
        lock (rally)
            return rally.Storming && rally.Committed.Contains(botId) && !IsLapsed(rally.LastAsked, GameLoop.GameLoopTime);
    }

    /// <summary>
    /// Counts a death of the realm's bot in a battleground with a rally, for BG_RALLY_STATUS; a stormer's death during an
    /// attempt is also kept with where it fell and to what, for BG_RALLY_REGROUP (<see cref="SummariseFallen"/>).
    /// </summary>
    public static void NoteDeath(GameBot bot, GameObject killer)
    {
        if (bot == null || !Rallies.TryGetValue((bot.CurrentRegionID, bot.Realm), out Rally rally)) return;
        bool guard = killer is GameKeepGuard;
        lock (rally)
        {
            if (rally.Point == null || IsLapsed(rally.LastAsked, GameLoop.GameLoopTime)) return;
            if (guard) rally.DiedToGuards++;
            else rally.DiedOther++;
            if (!rally.Storming || !rally.Committed.Contains(bot.DatabaseID) ||
                rally.GatePoint is not { } gate || rally.LordPoint is not { } lord) return;
            Vector2 at = new(bot.X, bot.Y);
            float toGate = Vector2.Distance(at, new(gate.X, gate.Y)), toLord = Vector2.Distance(at, new(lord.X, lord.Y));
            float gateToLord = Vector2.Distance(new(gate.X, gate.Y), new(lord.X, lord.Y));
            // A pet's realm is its owner's.
            eRealm killerRealm = (killer as GameLiving)?.Realm ?? eRealm.None;
            rally.Fallen.Add(new FallenStormer(DeathPlace(toGate, toLord, gateToLord, Math.Abs(bot.Z - lord.Z)),
                KillerOf(guard, killer is GuardLord, killerRealm, rally.KeepRealm, bot.Realm), toGate, toLord));
            // Which of the keep's guards kill the stormers (4d48f42: guard 447 of 689, but nothing said whether wall archers
            // or the gate's fighters).
            if (guard && killer is not GuardLord)
            {
                string kind = killer.GetType().Name;
                rally.GuardKillerKinds[kind] = rally.GuardKillerKinds.GetValueOrDefault(kind) + 1;
            }
        }
    }

    /// <summary>The realm's attempt as BG_STORM_TRACE logs it: "engaged/standing/seconds/passedGate", or "-" with none.</summary>
    public static string AttemptState(ushort region, eRealm realm)
    {
        if (!Rallies.TryGetValue((region, realm), out Rally rally)) return "-";
        lock (rally)
            return rally.Storming
                ? $"{rally.Engaged}/{rally.Committed.Count}/{(GameLoop.GameLoopTime - rally.AttemptSince) / 1000}s/{rally.PassedGate.Count}"
                : "-";
    }

    /// <summary>Counts a fight a rally holder or stormer left alone (or broke off), for BG_RALLY_STATUS.</summary>
    public static void NoteHeldBack(ushort region, eRealm realm, bool dropped)
    {
        if (!Rallies.TryGetValue((region, realm), out Rally rally)) return;
        lock (rally)
        {
            if (dropped) rally.Dropped++;
            else rally.Refused++;
        }
    }

    /// <summary>
    /// What this assaulting bot does at an exposed lord: rally (hold at <see cref="Order.Point"/>) or storm him.
    /// <see cref="Step.None"/> when no rally point could be found (the ordinary storm then runs, as before).
    /// </summary>
    public static Order Decide(GameBot bot, BattlegroundBrackets.Bracket bracket, AbstractGameKeep keep, GameKeepGuard lord)
    {
        long now = GameLoop.GameLoopTime;
        Rally rally = Rallies.GetOrAdd((bracket.RegionId, bot.Realm),
            _ => new Rally { Region = bracket.RegionId, Realm = bot.Realm, GatherSince = now, BarrenSince = now,
                LeaseOwner = RallyLeaseOwner(bracket.RegionId, bot.Realm) });
        lock (rally)
        {
            if (rally.KeepId != keep.KeepID || rally.KeepRealm != keep.Realm)
            {
                // A new keep holder: everything starts over.
                Reset(rally, now);
                rally.KeepId = keep.KeepID;
                rally.KeepRealm = keep.Realm;
                rally.KeepName = keep.Name ?? string.Empty;
                rally.Point = null;
            }
            else if (IsLapsed(rally.LastAsked, now))
                Reset(rally, now); // the gates were rebuilt (or nobody was here) meanwhile: a fresh rally, a fresh clock
            rally.LastAsked = now;
            GameLocation arrival = BattlegroundBrackets.BotArrival(bracket, bot.Realm);
            GameKeepDoor gate = Breach(keep, arrival);
            if (gate == null) return default;
            rally.GatePoint = new Vector3(gate.X, gate.Y, gate.Z);
            var others = OtherRallies(bracket.RegionId, bot.Realm, keep, now);
            int generation = PlanGenerations.GetValueOrDefault((bracket.RegionId, keep.KeepID));
            string reason = rally.Point == null ? "new" : rally.GateId != gate.DoorId ? "gate" : null;
            if (reason == null && !rally.Storming && rally.Point is { } placed)
            {
                // Two realms placed alone at once (or the other moved onto this one): the later of the two moves (d64d005).
                if (!rally.Joint && others.Any(other => YieldsTo(Vector2.Distance(new(placed.X, placed.Y), new(other.Placed.Point.X, other.Placed.Point.Y)),
                        rally.ResolvedAt, bot.Realm, other.Placed.ResolvedAt, other.Realm, rally.Avoided.Contains(other.Placed.Point))))
                    reason = "yield";
                // The other realm's pair placement (or a barren rally) asked for a new plan.
                else if (rally.PlacedGeneration != generation)
                    reason = "replan";
                else if (IsBarren(now - rally.BarrenSince, rally.PeakRallied, rally.Inside))
                {
                    reason = "barren";
                    AddBarren(bracket.RegionId, keep, bot.Realm, placed);
                    generation = BumpGeneration(bracket.RegionId, keep.KeepID);
                    Log.Info($"BG_RALLY_BARREN battleground={bracket.Name} realm={GlobalConstants.RealmToName(bot.Realm)} keep=\"{keep.Name}\" " +
                             $"point={placed.X:0},{placed.Y:0},{placed.Z:0} bearing={rally.Bearing:0} minutes={(now - rally.BarrenSince) / 60_000.0:0.0} " +
                             $"peakRallied={rally.PeakRallied} needed={rally.Needed} inside={rally.Inside} joint={rally.Joint} " +
                             $"barren={Barren(bracket.RegionId, keep, bot.Realm).Length}");
                }
            }
            if (reason != null)
            {
                rally.GateId = gate.DoorId;
                rally.Avoided = others.Select(other => other.Placed.Point).ToArray();
                // The other attacking realm's rally is planned with this one as a pair (c165c90: whoever placed first took
                // its own side, and the later realm got the far side of the gate from its arrival).
                RallyPartner? partner = PartnerOf(bracket, keep, bot.Realm, others, now);
                Vector3[] barren = Barren(bracket.RegionId, keep, bot.Realm);
                RallyPlan plan = ResolvePoint(bracket.RegionId, keep, gate, arrival, rally.Avoided, partner?.Arrival,
                    partner is { } first && first.Realm < bot.Realm, barren,
                    partner is { } p ? Barren(bracket.RegionId, keep, p.Realm) : null);
                string pairing = partner == null ? "alone" : "pair";
                bool partnerElsewhere = plan.Partner is { } spot && partner is { Placed: { } theirs } &&
                    Vector2.Distance(new(theirs.X, theirs.Y), new(spot.X, spot.Y)) > SameSpotSlack;
                if (partnerElsewhere && partner is { Storming: true })
                {
                    // The other realm is on its way up and its rally can't move now: placed away from it, alone.
                    plan = ResolvePoint(bracket.RegionId, keep, gate, arrival, rally.Avoided, null, false, barren, null);
                    pairing = "alone-other-storming";
                    partnerElsewhere = false;
                }
                // A re-plan never trades a spot apart from the other rallies for one on top of them, nor moves only to a spot
                // that already gathered nobody (owner's PC, build 0acc99b, 20:53: Hibernia's barren re-plan put both realms on
                // 36133,38275, apart=0; the realms would otherwise trade the one far-side spot every five minutes).
                bool kept = rally.Point is { } current && (reason == "barren" || reason == "replan") &&
                    KeepsSpot(NearestOtherRally(current, others.Select(entry => entry.Placed.Point).ToArray()), plan.Apart, plan.UsedBarren);
                if (kept)
                {
                    Vector3 here = rally.Point.Value;
                    rally.PlacedGeneration = generation;
                    rally.BarrenSince = now;
                    rally.PeakRallied = 0;
                    Log.Info($"BG_RALLY_KEPT battleground={bracket.Name} realm={GlobalConstants.RealmToName(bot.Realm)} keep=\"{keep.Name}\" " +
                             $"point={here.X:0},{here.Y:0},{here.Z:0} bearing={rally.Bearing:0} reason={reason} " +
                             $"why={(plan.Apart ? "only-barren-left" : "not-separated")} " +
                             $"planned={(plan.Point is { } np ? $"{np.X:0},{np.Y:0}" : "-")} " +
                             $"plannedApart={(plan.FromOtherRally >= float.MaxValue ? "none" : $"{plan.FromOtherRally:0}")} " +
                             $"generation={generation} candidates=\"{plan.Candidates}\"");
                }
                else
                {
                    if (partnerElsewhere)
                    {
                        // The other realm's gathering rally moves to its half of the pair on its next turn.
                        generation = BumpGeneration(bracket.RegionId, keep.KeepID);
                        pairing = "pair-moves-other";
                    }
                    bool moved = rally.Point is not { } before || plan.Point is not { } after ||
                                 Vector2.Distance(new(before.X, before.Y), new(after.X, after.Y)) > SameSpotSlack;
                    (rally.Point, rally.GuardClear, rally.Bearing) = (plan.Point, plan.GuardClear, plan.Bearing);
                    rally.Joint = plan.Partner != null;
                    rally.PlacedGeneration = generation;
                    rally.ResolvedAt = rally.BarrenSince = now;
                    rally.PeakRallied = 0;
                    // The realm gathers afresh at the new spot: the patience and last call count from now (0acc99b, 20:49:
                    // Midgard went up with 9 of 13, 56 s after its rally moved, on the six-minute last call of the spot it left).
                    if (moved && reason != "new" && !rally.Storming) rally.GatherSince = now;
                    if (plan.Point is { } at)
                        Log.Info($"BG_RALLY_PLACED battleground={bracket.Name} realm={GlobalConstants.RealmToName(bot.Realm)} keep=\"{keep.Name}\" " +
                                 $"point={at.X:0},{at.Y:0},{at.Z:0} gate={rally.GateId} bearing={plan.Bearing:0} " +
                                 $"arrivalBearing={ArrivalBearing(rally.GatePoint.Value, RallyOutward(keep, gate), arrival == null ? null : new Vector3(arrival.X, arrival.Y, arrival.Z)):0} " +
                                 $"apart={(plan.FromOtherRally >= float.MaxValue ? "none" : $"{plan.FromOtherRally:0}")} " +
                                 $"separated={plan.Apart} reason={reason} plan={pairing} generation={generation} barren={barren.Length} " +
                                 $"usedBarren={plan.UsedBarren} restartedGathering={moved && reason != "new" && !rally.Storming} " +
                                 $"partner={(partner is { } q ? $"{GlobalConstants.RealmToName(q.Realm)}@{(plan.Partner is { } s ? $"{s.X:0},{s.Y:0}" : "-")}" : "-")} " +
                                 $"others={string.Join(";", others.Select(entry => $"{GlobalConstants.RealmToName(entry.Realm)}@{entry.Placed.Point.X:0},{entry.Placed.Point.Y:0}"))}");
                    Log.Info($"BG_RALLY_CANDIDATES battleground={bracket.Name} realm={GlobalConstants.RealmToName(bot.Realm)} keep=\"{keep.Name}\" " +
                             $"gate={rally.GateId} reason={reason} candidates=\"{plan.Candidates}\"");
                }
            }
            if (rally.Point is not { } point)
            {
                RallyPoints.TryRemove((bracket.RegionId, bot.Realm), out _);
                return default;
            }
            RallyPoints[(bracket.RegionId, bot.Realm)] = new PlacedRally(keep.KeepID, point, rally.ResolvedAt, now);
            if (now >= rally.NextCount)
            {
                rally.NextCount = now + CountMilliseconds;
                Count(rally, bot.Realm, bracket, keep, lord, point, now);
            }
            if (rally.Storming) StormingSeen[(bracket.RegionId, bot.Realm)] = now;
            if (rally.Storming && rally.Committed.Contains(bot.DatabaseID))
                return StormOrder(rally, point, lord, now);
            if (rally.Storming && OnLordFloor(bot, lord))
            {
                // Already beside him (resurrected there, or fought its way up): it stays in the fight.
                CommitBot(rally, bot);
                rally.Engaged++;
                return StormOrder(rally, point, lord, now);
            }
            bool atRally = AtRally(bot, point);
            if (rally.Storming)
            {
                if (atRally && rally.Rallied >= ReinforcementBatch(rally.Needed))
                {
                    int joined = Commit(rally, bot.Realm, bracket.RegionId, point);
                    Log.Info($"BG_RALLY_REINFORCE battleground={bracket.Name} realm={GlobalConstants.RealmToName(bot.Realm)} keep=\"{keep.Name}\" " +
                             $"joined={joined} engaged={rally.Engaged} lord={lord.HealthPercent}%");
                    if (rally.Committed.Contains(bot.DatabaseID))
                        return StormOrder(rally, point, lord, now);
                }
                return new Order(Step.Rally, point,
                    $"{rally.Rallied} rallied, the next group goes up at {ReinforcementBatch(rally.Needed)}");
            }
            // Both attacking realms go up together (95af6fd): another realm's storm is joined with half of what is needed only
            // in its first JoinWindowMilliseconds, a realm that holds for this one (ready, waiting) is joined the same way, and
            // a ready realm holds for the other while that one gathers and is near ready.
            long? otherAge = OtherStormAge(bracket.RegionId, bot.Realm, keep.Realm, now);
            Readiness? other = OtherReadiness(bracket.RegionId, bot.Realm, keep.Realm, now);
            bool joining = JoinsOtherStorm(otherAge);
            bool otherWaiting = other is { Gathering: true, ReadySince: > 0 };
            string rule = StormRule(rally.Rallied, rally.Needed, now - rally.GatherSince, joining || otherWaiting);
            bool ready = rule != null;
            if (!ready) rally.ReadySince = 0;
            else if (rally.ReadySince == 0) rally.ReadySince = now;
            bool holding = ready && !joining && !otherWaiting && other is { } otherRally &&
                           HoldsForOtherRealm(now - rally.ReadySince, otherRally.Gathering, otherRally.Rallied, otherRally.Needed);
            if (atRally && ready && !holding)
            {
                long held = now - rally.ReadySince;
                rally.Storming = true;
                StormingSeen[(bracket.RegionId, bot.Realm)] = now;
                StormStartedAt[(bracket.RegionId, bot.Realm)] = now;
                rally.AttemptSince = rally.LastProgress = now;
                rally.LowestPercent = lord.HealthPercent;
                rally.Engaged = 0;
                ClearAttemptRecord(rally);
                rally.Foot = ResolveFoot(bracket, keep, gate, lord, bot.Realm);
                int going = Commit(rally, bot.Realm, bracket.RegionId, point);
                int players = rally.RalliedPlayers;
                rally.GoingAtStorm = going;
                rally.InsideAtStorm = rally.Inside;
                Log.Info($"BG_RALLY_STORM battleground={bracket.Name} realm={GlobalConstants.RealmToName(bot.Realm)} keep=\"{keep.Name}\" " +
                         $"going={going} players={players} needed={rally.Needed} modelled={rally.Modelled} inside={rally.Inside} " +
                         // How much of the realm went, and by which rule (4d48f42: about half of it, every time).
                         $"share={(rally.Inside == 0 ? 0 : going * 100 / rally.Inside)}% rule={rule} " +
                         $"lordLevel={lord.Level} lord={lord.HealthPercent}% minutes={(now - rally.GatherSince) / 60_000.0:0.0} " +
                         $"withOtherRealm={joining || otherWaiting} otherStormSeconds={(otherAge is { } age ? $"{age / 1000}" : "-")} " +
                         $"otherWaiting={otherWaiting} heldSeconds={held / 1000} " +
                         $"foot={(rally.Foot is { } f ? $"{f.X:0},{f.Y:0},{f.Z:0}" : "-")} rally={point.X:0},{point.Y:0},{point.Z:0} gate={rally.GateId}");
                if (rally.Committed.Contains(bot.DatabaseID))
                    return StormOrder(rally, point, lord, now);
            }
            return new Order(Step.Rally, point, holding
                ? $"{rally.Rallied}/{rally.Needed} rallied, waiting for the other realm"
                : $"{rally.Rallied}/{rally.Needed} rallied");
        }
    }

    /// <summary>A stormer's order: up for the lord, by way of the foot of his tower while its climb is shut.</summary>
    private static Order StormOrder(Rally rally, Vector3 point, GameKeepGuard lord, long now) =>
        new(Step.Storm, point, $"{rally.Engaged} went up for {lord.Name}", rally.Foot,
            rally.Foot == null || rally.Climb.IsOpen(now), rally.AttemptSince, rally.GatePoint, rally.PackToGate);

    /// <summary>
    /// The foot of the lord's tower for this attempt (<see cref="TowerFootIndex"/>) on the navmesh walk from the breach's
    /// front to him, logged as BG_TOWER_FOOT; null without a navmesh, a walk or a foot.
    /// </summary>
    private static Vector3? ResolveFoot(BattlegroundBrackets.Bracket bracket, AbstractGameKeep keep, GameKeepDoor gate,
        GameKeepGuard lord, eRealm realm)
    {
        Region here = WorldMgr.GetRegion(bracket.RegionId);
        Zone zone = here?.GetZone(lord.X, lord.Y);
        IPathfindingMgr nav = PathfindingProvider.Instance;
        if (zone == null || here.GetZone(gate.X, gate.Y) != zone || !nav.IsAvailable || !nav.HasNavmesh(zone)) return null;
        Vector3 gatePoint = new(gate.X, gate.Y, gate.Z), lordAt = new(lord.X, lord.Y, lord.Z);
        Vector3 front = nav.GetClosestPoint(zone, BreachAnchor(gatePoint, RallyOutward(keep, gate), BreachFrontDistance), 120, 120, 256,
            nav.DefaultFilters) ?? gatePoint;
        var nodes = new WrappedPathfindingNode[512];
        PathfindingResult result = nav.GetPathStraight(zone, front, lordAt, nav.DefaultFilters, nodes);
        int count = Math.Min(result.NodeCount, nodes.Length);
        Vector3[] path = nodes.Take(count).Select(node => node.Position).ToArray();
        Vector3[] posts = keep.Guards.Values.Where(IsThreatPost)
            .Select(guard => new Vector3(guard.SpawnPoint.X, guard.SpawnPoint.Y, guard.SpawnPoint.Z)).ToArray();
        float Clearance(Vector3 at) => posts.Length == 0 ? float.MaxValue : posts.Min(post => Vector3.Distance(post, at));
        int index = result.Status == PathfindingStatus.PathFound ? TowerFootIndex(path, lordAt, Clearance) : -1;
        Log.Info($"BG_TOWER_FOOT battleground={bracket.Name} realm={GlobalConstants.RealmToName(realm)} keep=\"{keep.Name}\" " +
                 $"status={result.Status} nodes={result.NodeCount} footIndex={index} " +
                 $"foot={(index >= 0 ? $"{path[index].X:0},{path[index].Y:0},{path[index].Z:0}" : "-")} " +
                 $"belowLord={(index >= 0 ? $"{lord.Z - path[index].Z:0}" : "-")} " +
                 $"guardClear={(index >= 0 ? $"{Math.Min(Clearance(path[index]), 99_999f):0}" : "-")} " +
                 $"path=\"{string.Join(" ", path.Select(at => $"{at.X:0},{at.Y:0},{at.Z:0}"))}\"");
        return index >= 0 ? path[index] : null;
    }

    /// <summary>One line per realm with a rally in this battleground, for BG_KEEP_STATUS.</summary>
    public static string Describe(ushort region)
    {
        var parts = new List<string>();
        foreach (eRealm realm in new[] { eRealm.Albion, eRealm.Midgard, eRealm.Hibernia })
        {
            if (!Rallies.TryGetValue((region, realm), out Rally rally) || rally.Point == null) continue;
            lock (rally)
                parts.Add(rally.Storming
                    ? $"{GlobalConstants.RealmToName(realm)}:storming {rally.Committed.Count}/{rally.Engaged} rallied={rally.Rallied}"
                    : $"{GlobalConstants.RealmToName(realm)}:rallying {rally.Rallied}/{rally.Needed}");
        }
        return string.Join(";", parts);
    }

    private static void Reset(Rally rally, long now)
    {
        if (rally.Storming) StormingSeen.TryRemove((rally.Region, rally.Realm), out _);
        StormStartedAt.TryRemove((rally.Region, rally.Realm), out _);
        rally.Storming = false;
        rally.ReadySince = 0;
        rally.GatherSince = rally.BarrenSince = now;
        rally.PeakRallied = 0;
        rally.Committed.Clear();
        BotDutyLeases.ReleaseOwner(eDutyLeaseKind.BattlegroundWave, rally.LeaseOwner);
        rally.Engaged = 0;
        rally.NextCount = 0;
        ClearAttemptRecord(rally);
    }

    private static void ClearAttemptRecord(Rally rally)
    {
        rally.Foot = null;
        rally.Climb = default;
        rally.Climbs.Clear();
        rally.FootPeak = 0;
        rally.UpPeak = 0;
        rally.PeakInLordReach = 0;
        rally.FloorArrivals.Clear();
        rally.OnFloorSeen.Clear();
        rally.Fallen.Clear();
        rally.PassedGate.Clear();
        rally.BestToLord = float.MaxValue;
        rally.BestBelowLord = float.MaxValue;
        rally.LordPathLogged = rally.TowerPathLogged = false;
        rally.GateGuardsAtStart = -1;
        rally.GateGuardsAlive = rally.GateGuardsKilled = rally.CalledGuard = rally.ClearPeak = rally.GuardsKilled = 0;
        rally.MarchHoldTurns = rally.HealPicks = 0;
        rally.GuardsAlivePrev = -1;
        rally.ClearSince = rally.LastClearProgress = rally.LastGuardKill = 0;
        rally.ClearEnded = null;
        rally.PackToGate = -1;
        rally.GuardKillerKinds.Clear();
    }

    /// <summary>
    /// The first stormer of the realm's attempt to take the walk to the lord (<paramref name="tower"/> false) or to stand in
    /// his tower below his floor (true) logs that walk (BG_LORD_PATH): true once per attempt for each.
    /// </summary>
    public static bool ClaimLordPathLog(ushort region, eRealm realm, bool tower)
    {
        if (!Rallies.TryGetValue((region, realm), out Rally rally)) return false;
        lock (rally)
        {
            if (!rally.Storming) return false;
            if (tower ? rally.TowerPathLogged : rally.LordPathLogged) return false;
            if (tower) rally.TowerPathLogged = true;
            else rally.LordPathLogged = true;
            return true;
        }
    }

    // The keep's plan generation, per region: a pair placement that leaves the other realm's gathering rally on the wrong
    // spot, or a barren rally, starts a new one, and each gathering rally re-places once on its next turn.
    private static readonly ConcurrentDictionary<(ushort Region, int KeepId), int> PlanGenerations = new();
    // Where each realm's rally gathered nobody, per keep and holder (shared, so both realms plan their pair alike).
    private static readonly ConcurrentDictionary<(ushort Region, int KeepId, eRealm Holder, eRealm Realm), Vector3[]> BarrenSpots = new();

    private static int BumpGeneration(ushort region, int keepId) =>
        PlanGenerations.AddOrUpdate((region, keepId), 1, (_, generation) => generation + 1);

    private static Vector3[] Barren(ushort region, AbstractGameKeep keep, eRealm realm) =>
        BarrenSpots.TryGetValue((region, keep.KeepID, keep.Realm, realm), out Vector3[] spots) ? spots : Array.Empty<Vector3>();

    private static void AddBarren(ushort region, AbstractGameKeep keep, eRealm realm, Vector3 spot) =>
        BarrenSpots.AddOrUpdate((region, keep.KeepID, keep.Realm, realm), _ => new[] { spot },
            (_, spots) => spots.Append(spot).TakeLast(MaximumBarren).ToArray());

    /// <summary>The other attacking realm whose rally is planned as a pair with this one: the one realm neither this nor the
    /// holder, with a rally placed or gamebots here; null with none or two (a neutral keep's three attackers plan alone).</summary>
    private readonly record struct RallyPartner(eRealm Realm, Vector3 Arrival, Vector3? Placed, bool Storming);

    private static RallyPartner? PartnerOf(BattlegroundBrackets.Bracket bracket, AbstractGameKeep keep, eRealm realm,
        List<(eRealm Realm, PlacedRally Placed)> others, long now)
    {
        var present = new List<RallyPartner>();
        foreach (eRealm other in new[] { eRealm.Albion, eRealm.Midgard, eRealm.Hibernia })
        {
            if (other == realm || other == keep.Realm) continue;
            Vector3? placed = others.Where(entry => entry.Realm == other).Select(entry => (Vector3?)entry.Placed.Point).FirstOrDefault();
            if (placed == null && !AutonomousBotRegistry.Snapshot().Any(bot => IsMember(bot, other, bracket.RegionId))) continue;
            if (BattlegroundBrackets.BotArrival(bracket, other) is not { } arrival) continue;
            bool storming = StormingSeen.TryGetValue((bracket.RegionId, other), out long seen) && now - seen <= StormSeenMilliseconds;
            present.Add(new RallyPartner(other, new Vector3(arrival.X, arrival.Y, arrival.Z), placed, storming));
        }
        return present.Count == 1 ? present[0] : null;
    }

    /// <summary>A living gamebot of the realm on its own battleground tour here (a player's group follows the player).</summary>
    private static bool IsMember(GameBot other, eRealm realm, ushort region) =>
        other.IsAlive && other.Realm == realm && other.CurrentRegionID == region && !BotDutyLeases.IsSpokenForByPlayer(other) &&
        AutonomousObjectiveAssignments.Is(other, eAutonomousObjectiveKind.Battleground);

    /// <summary>At the rally: near the point and on its floor (not up on the walls above it).</summary>
    private static bool AtRally(GameLiving living, Vector3 point) =>
        Math.Abs(living.Z - point.Z) <= RallyFloorHeight &&
        Vector2.DistanceSquared(new(living.X, living.Y), new(point.X, point.Y)) <= RallyRadius * RallyRadius;

    /// <summary>Beside the lord, on his floor (a rally right under his room is not in his fight).</summary>
    private static bool OnLordFloor(GameLiving living, GameLiving lord) =>
        Math.Abs(living.Z - lord.Z) <= LordFloorHeight && living.IsWithinRadius(lord, (int)InTheFightRadius);

    /// <summary>At the foot of the lord's tower: near it and on its floor.</summary>
    private static bool AtFoot(GameLiving living, Vector3 foot) =>
        Math.Abs(living.Z - foot.Z) <= FootRise &&
        Vector2.DistanceSquared(new(living.X, living.Y), new(foot.X, foot.Y)) <= FootRadius * FootRadius;

    /// <summary>Up the lord's tower: on his floor, or on his stair above its foot (without a foot, within
    /// <see cref="FootDrop"/> of his height).</summary>
    private static bool UpTheTower(GameLiving living, GameLiving lord, Vector3? foot) =>
        OnLordFloor(living, lord) ||
        living.CurrentRegionID == lord.CurrentRegionID &&
        Vector2.DistanceSquared(new(living.X, living.Y), new(lord.X, lord.Y)) <= InTheFightRadius * InTheFightRadius &&
        living.Z > (foot is { } f ? f.Z + FootRise : lord.Z - FootDrop) && living.Z <= lord.Z + LordFloorHeight;

    /// <summary>Every rallied bot of the realm joins the attempt.</summary>
    private static int Commit(Rally rally, eRealm realm, ushort region, Vector3 point)
    {
        int joined = 0;
        foreach (GameBot other in AutonomousBotRegistry.Snapshot())
        {
            if (!IsMember(other, realm, region) || !AtRally(other, point)) continue;
            if (CommitBot(rally, other)) joined++;
        }
        rally.Engaged += joined;
        rally.Rallied = 0;
        rally.RalliedPlayers = 0;
        return joined;
    }

    private static void Count(Rally rally, eRealm realm, BattlegroundBrackets.Bracket bracket, AbstractGameKeep keep,
        GameKeepGuard lord, Vector3 point, long now)
    {
        GameBot[] realmBots = AutonomousBotRegistry.Snapshot()
            .Where(other => IsMember(other, realm, bracket.RegionId)).ToArray();
        rally.LordPoint = new Vector3(lord.X, lord.Y, lord.Z);
        if (rally.Storming)
        {
            // How far the attempt got: stormers nearer the lord than the breach is (through the gate), and the nearest.
            if (rally.GatePoint is { } gatePoint)
            {
                float gateToLord = Vector2.Distance(new(gatePoint.X, gatePoint.Y), new(lord.X, lord.Y));
                foreach (GameBot stormer in realmBots)
                {
                    if (!rally.Committed.Contains(stormer.DatabaseID)) continue;
                    float toLord = stormer.GetDistanceTo(lord);
                    rally.BestToLord = Math.Min(rally.BestToLord, toLord);
                    // How high up his tower it got (c165c90: the nearest stood 539 under him on the stair).
                    if (Vector2.Distance(new(stormer.X, stormer.Y), new(lord.X, lord.Y)) <= TowerRadius)
                        rally.BestBelowLord = Math.Min(rally.BestBelowLord, Math.Max(0, lord.Z - stormer.Z));
                    if (Vector2.Distance(new(stormer.X, stormer.Y), new(lord.X, lord.Y)) < gateToLord)
                        rally.PassedGate.Add(stormer.DatabaseID);
                }
            }
            // The dead (and the released, gone to their bind point) leave the attempt; they rejoin the rally when back.
            var alive = new HashSet<long>(realmBots.Select(other => other.DatabaseID));
            rally.Committed.RemoveWhere(id => !alive.Contains(id));
            foreach (GameBot gone in BotDutyLeases.HoldersOf(eDutyLeaseKind.BattlegroundWave, rally.LeaseOwner))
                if (!alive.Contains(gone.DatabaseID))
                    BotDutyLeases.Release(gone, eDutyLeaseKind.BattlegroundWave, rally.LeaseOwner);
            if (lord.HealthPercent < rally.LowestPercent)
            {
                rally.LowestPercent = lord.HealthPercent;
                rally.LastProgress = now;
            }
            // Up his tower, at its foot, and still on the way; each stormer's first second on his floor; and the climb.
            GameBot[] stormers = realmBots.Where(other => rally.Committed.Contains(other.DatabaseID)).ToArray();
            int second = (int)((now - rally.AttemptSince) / 1000);
            int upTheTower = 0, atFoot = 0, comingInside = 0;
            float breachToLord = rally.GatePoint is { } breach
                ? Vector2.Distance(new(breach.X, breach.Y), new(lord.X, lord.Y))
                : float.MaxValue;
            foreach (GameBot stormer in stormers)
            {
                if (OnLordFloor(stormer, lord) && rally.OnFloorSeen.Add(stormer.DatabaseID)) rally.FloorArrivals.Add(second);
                if (UpTheTower(stormer, lord, rally.Foot)) upTheTower++;
                else if (rally.Foot is { } foot && AtFoot(stormer, foot)) atFoot++;
                else if (ThroughTheGate(Vector2.Distance(new(stormer.X, stormer.Y), new(lord.X, lord.Y)), breachToLord)) comingInside++;
            }
            rally.UpPeak = Math.Max(rally.UpPeak, upTheTower);
            if (rally.Foot != null)
            {
                rally.FootPeak = Math.Max(rally.FootPeak, atFoot);
                long heldSince = rally.Climb.FootFirstAt;
                rally.Climb = NextClimb(rally.Climb, atFoot, comingInside, upTheTower, now, out bool went);
                if (went)
                {
                    rally.Climbs.Add(second);
                    // Who went up and why (4d48f42: no climb in 25 attempts, and nothing said what the foot was waiting for).
                    Log.Info($"BG_TOWER_CLIMB battleground={bracket.Name} realm={GlobalConstants.RealmToName(realm)} keep=\"{keep.Name}\" " +
                             $"second={second} atFoot={atFoot} comingInside={comingInside} upTheTower={upTheTower} " +
                             $"standing={stormers.Length} footHeldSeconds={(heldSince == 0 ? 0 : (now - heldSince) / 1000)} " +
                             $"climb={rally.Climbs.Count} lord={lord.HealthPercent}%");
                }
            }
            CountGate(rally, bracket, keep, lord, realm, stormers, now);
            string over = AttemptOver(rally.Engaged, rally.Committed.Count, lord.HealthPercent, rally.LowestPercent, now - rally.LastProgress,
                upTheTower, rally.LastGuardKill == 0 ? long.MaxValue : now - rally.LastGuardKill);
            if (over != null)
            {
                Log.Info($"BG_RALLY_REGROUP battleground={bracket.Name} realm={GlobalConstants.RealmToName(realm)} keep=\"{keep.Name}\" " +
                         $"reason=\"{over}\" engaged={rally.Engaged} standing={rally.Committed.Count} lord={lord.HealthPercent}% " +
                         $"lowest={rally.LowestPercent}% minutes={(now - rally.AttemptSince) / 60_000.0:0.0} " +
                         // Where the attempt's stormers fell and to what, and how far it got (ef76db3: 8 attempts, nothing
                         // in the log to say whether a stormer ever got past the gate).
                         $"{SummariseFallen(rally.Fallen)} passedGate={rally.PassedGate.Count} " +
                         $"bestToLord={(rally.BestToLord >= float.MaxValue ? -1 : (int)rally.BestToLord)} " +
                         $"bestBelowLord={(rally.BestBelowLord >= float.MaxValue ? -1 : (int)rally.BestBelowLord)} " +
                         $"onLordFloor={rally.OnLordFloor} atLord={rally.AtLord} peakInLordReach={rally.PeakInLordReach} " +
                         // How together they reached her floor (95af6fd: one or two at a time, 30-60 s in).
                         $"{SummariseArrivals(rally.FloorArrivals, rally.Climbs, rally.FootPeak)} upPeak={rally.UpPeak} " +
                         // How much of the realm went, what the storm killed and how the clear of the gate went.
                         $"{SummariseClear(rally, now)}");
                Reset(rally, now);
            }
        }
        GameBot[] rallied = realmBots.Where(other => !rally.Committed.Contains(other.DatabaseID) && AtRally(other, point)).ToArray();
        rally.Inside = realmBots.Length;
        // BG_KEEP_STATUS's own measures (attackersAtLord, attackersOnLordFloor), for this realm.
        rally.AtLord = realmBots.Count(other => other.IsWithinRadius(lord, 800));
        rally.OnLordFloor = realmBots.Count(other => other.IsWithinRadius(lord, 800) && Math.Abs(other.Z - lord.Z) < 200);
        // #416: the ones near enough that their hits count (GuardLord.KeepDamageRadius); atLord counts out to 800.
        int lordRadius = Keeps.GuardLord.DamageRadiusFor(IsKeepLord(lord));
        rally.InLordReach = realmBots.Count(other => other.IsWithinRadius(lord, lordRadius) &&
                                                     Math.Abs(other.Z - lord.Z) <= StrikeFloorHeight);
        if (rally.Storming) rally.PeakInLordReach = Math.Max(rally.PeakInLordReach, rally.InLordReach);
        rally.RalliedPlayers = PlayersAtRally(realm, bracket.RegionId, point);
        rally.Rallied = RallyStrength(rallied.Length, rally.RalliedPlayers);
        if (!rally.Storming) rally.PeakRallied = Math.Max(rally.PeakRallied, rally.Rallied);
        // "Enough" is worked out from the attackers who are there (or, before anyone is, the realm's bots in the battleground).
        GameBot[] sample = rallied.Length > 0 ? rallied : realmBots;
        int attackerLevel = sample.Length == 0 ? bracket.MaxLevel : (int)Math.Round(sample.Average(other => (double)other.Level));
        int attackerHealth = sample.Length == 0 ? 0 : (int)sample.Average(other => (double)other.MaxHealth);
        GameKeepGuard[] withLord = keep.Guards.Values.Where(guard => guard != lord && guard.IsAlive && guard is not GuardLord &&
            guard.CurrentRegionID == lord.CurrentRegionID && guard.IsWithinRadius(lord, (int)LordRoomRadius) &&
            Math.Abs(guard.Z - lord.Z) <= LordFloorHeight).ToArray();
        rally.Modelled = NeededAttackers(lord.Level, lord.Health, attackerLevel, attackerHealth, withLord.Length,
            withLord.Length == 0 ? 0 : (int)Math.Round(withLord.Average(guard => (double)guard.Level)),
            withLord.Length == 0 ? 0 : (long)withLord.Average(guard => (double)guard.MaxHealth));
        rally.Needed = RallyNeeded(rally.Modelled, rally.Inside);
        Readinesses[(bracket.RegionId, realm)] = new Readiness(rally.Rallied, rally.Needed, !rally.Storming, rally.ReadySince, now);
        if (now >= rally.NextStatusLog)
        {
            rally.NextStatusLog = now + StatusLogMilliseconds;
            // How far the other attacking realm's rally stands (d64d005: both at one point).
            float apart = NearestOtherRally(point, OtherRallies(bracket.RegionId, realm, keep, now).Select(other => other.Placed.Point).ToArray());
            // Once a minute per realm (3b808b4: 46 minutes of "rallying 0/32" and nothing to say where the rally stood).
            Log.Info($"BG_RALLY_STATUS battleground={bracket.Name} realm={GlobalConstants.RealmToName(realm)} keep=\"{keep.Name}\" " +
                     $"state={(rally.Storming ? "storming" : "gathering")} rallying={rally.Rallied} players={rally.RalliedPlayers} " +
                     $"needed={rally.Needed} modelled={rally.Modelled} inside={rally.Inside} " +
                     $"point={point.X:0},{point.Y:0},{point.Z:0} gate={rally.GateId} guardClear={(rally.GuardClear >= float.MaxValue ? "none" : $"{rally.GuardClear:0}")} " +
                     $"bearing={rally.Bearing:0} apart={(apart >= float.MaxValue ? "none" : $"{apart:0}")} " +
                     $"waitedSeconds={(rally.Storming ? 0 : (now - rally.GatherSince) / 1000)} " +
                     $"otherStorming={OtherRealmStorming(bracket.RegionId, realm, keep.Realm, now)} " +
                     $"committed={rally.Committed.Count} engaged={rally.Engaged} onLordFloor={rally.OnLordFloor} atLord={rally.AtLord} " +
                     $"inLordReach={rally.InLordReach} passedGate={rally.PassedGate.Count} bestToLord={(rally.BestToLord >= float.MaxValue ? -1 : (int)rally.BestToLord)} " +
                     $"bestBelowLord={(rally.BestBelowLord >= float.MaxValue ? -1 : (int)rally.BestBelowLord)} " +
                     $"peakRallied={rally.PeakRallied} plan={(rally.Joint ? "pair" : "alone")} " +
                     $"readySeconds={(rally.ReadySince == 0 ? -1 : (now - rally.ReadySince) / 1000)} floorArrivals={rally.FloorArrivals.Count} " +
                     $"climbs={rally.Climbs.Count} climbOpen={rally.Climb.IsOpen(now)} " +
                     $"musterNeeded={rally.Needed} share={(rally.Inside == 0 ? 0 : rally.Rallied * 100 / rally.Inside)}% " +
                     $"gateGuards={(rally.Storming ? rally.GateGuardsAlive.ToString() : "-")} clear={(rally.Storming ? rally.ClearEnded ?? (rally.ClearSince > 0 ? "on" : "march") : "-")} " +
                     $"lord={lord.HealthPercent}% diedToGuards={rally.DiedToGuards} diedOther={rally.DiedOther} " +
                     $"fightsRefused={rally.Refused} chasesDropped={rally.Dropped}");
            rally.DiedToGuards = rally.DiedOther = rally.Refused = rally.Dropped = 0;
        }
    }

    /// <summary>
    /// One count of the attempt's gate (under the rally's lock): the keep's guards (a fall in their number is a kill, for
    /// <see cref="AttemptOver"/>), the guards at the gate by their posts (<see cref="IsGateGuard"/>) and the one the storm
    /// fights (<see cref="CallGateGuard"/>), the pack's median distance to the gate (<see cref="MarchHolds"/>), and when the
    /// clear is over (<see cref="ClearHolds"/>, logged as BG_GATE_CLEAR).
    /// </summary>
    private static void CountGate(Rally rally, BattlegroundBrackets.Bracket bracket, AbstractGameKeep keep, GameKeepGuard lord,
        eRealm realm, GameBot[] stormers, long now)
    {
        if (rally.GatePoint is not { } gate) return;
        Vector2 gateFlat = new(gate.X, gate.Y);
        float gateToLord = Vector2.Distance(gateFlat, new(lord.X, lord.Y));
        int alive = 0;
        var facts = new List<GateGuardFact>();
        foreach (GameKeepGuard guard in keep.Guards.Values)
        {
            if (guard is GuardLord || !guard.IsAlive || guard.CurrentRegionID != lord.CurrentRegionID) continue;
            alive++;
            if (!IsGateGuardOf(guard, gate)) continue;
            bool onStormer = guard.TargetObject is GameBot victim && victim.Realm == realm && rally.Committed.Contains(victim.DatabaseID);
            facts.Add(new GateGuardFact(guard.ObjectID, Vector2.Distance(gateFlat, new(guard.X, guard.Y)), onStormer));
        }
        if (rally.GuardsAlivePrev >= 0 && alive < rally.GuardsAlivePrev)
        {
            rally.GuardsKilled += rally.GuardsAlivePrev - alive;
            rally.LastGuardKill = now;
        }
        rally.GuardsAlivePrev = alive;
        if (rally.GateGuardsAtStart < 0) rally.GateGuardsAtStart = facts.Count;
        else if (facts.Count < rally.GateGuardsAlive)
        {
            rally.GateGuardsKilled += rally.GateGuardsAlive - facts.Count;
            rally.LastClearProgress = now;
        }
        rally.GateGuardsAlive = facts.Count;
        float[] outside = stormers
            .Where(stormer => !ThroughTheGate(Vector2.Distance(new(stormer.X, stormer.Y), new(lord.X, lord.Y)), gateToLord))
            .Select(stormer => Vector2.Distance(new(stormer.X, stormer.Y), gateFlat)).ToArray();
        rally.PackToGate = Median(outside);
        int atGate = outside.Count(toGate => toGate <= ClearZoneRadius);
        rally.ClearPeak = Math.Max(rally.ClearPeak, atGate);
        if (rally.ClearEnded == null)
        {
            if (rally.ClearSince == 0 && atGate > 0) rally.ClearSince = now;
            long since = now - Math.Max(rally.ClearSince, rally.LastClearProgress);
            if (facts.Count == 0 || rally.ClearSince > 0 && !ClearHolds(facts.Count, since))
            {
                rally.ClearEnded = facts.Count > 0 ? "stalled" : rally.GateGuardsAtStart > 0 ? "cleared" : "none";
                Log.Info($"BG_GATE_CLEAR battleground={bracket.Name} realm={GlobalConstants.RealmToName(realm)} keep=\"{keep.Name}\" " +
                         $"result={rally.ClearEnded} second={(now - rally.AttemptSince) / 1000} " +
                         $"clearSeconds={(rally.ClearSince == 0 ? 0 : (now - rally.ClearSince) / 1000)} " +
                         $"gateGuardsAtStart={rally.GateGuardsAtStart} gateGuardsKilled={rally.GateGuardsKilled} gateGuardsLeft={facts.Count} " +
                         $"guardsKilled={rally.GuardsKilled} atGate={atGate} clearPeak={rally.ClearPeak} standing={stormers.Length} " +
                         $"engaged={rally.Engaged} lord={lord.HealthPercent}%");
            }
        }
        int called = rally.ClearEnded == null ? CallGateGuard(facts, rally.CalledGuard) : -1;
        rally.CalledGuard = called >= 0 ? facts[called].Id : 0;
    }

    /// <summary>A guard posted at the gate (<see cref="IsGateGuard"/> by its post, so one chasing a stormer out stays one).</summary>
    private static bool IsGateGuardOf(GameKeepGuard guard, Vector3 gate)
    {
        float x = guard.SpawnPoint?.X ?? guard.X, y = guard.SpawnPoint?.Y ?? guard.Y, z = guard.SpawnPoint?.Z ?? guard.Z;
        return IsGateGuard(guard is GuardLord, Vector2.Distance(new(gate.X, gate.Y), new(x, y)), z - gate.Z, CanBeFought(guard));
    }

    /// <summary>BG_RALLY_REGROUP's account of the strength and the clear: how many went of how many inside, the keep's guards
    /// the attempt saw fall, the gate's guards at the start and at the end, how the clear went and for how long, the most at
    /// the gate at once, the turns stormers waited for their pack, heals picked on stormers, and the guards that killed
    /// stormers by kind. Under the rally's lock.</summary>
    private static string SummariseClear(Rally rally, long now) =>
        $"going={rally.GoingAtStorm} insideAtStorm={rally.InsideAtStorm} " +
        $"goneShare={(rally.InsideAtStorm == 0 ? 0 : rally.Engaged * 100 / rally.InsideAtStorm)}% " +
        $"guardsKilled={rally.GuardsKilled} gateGuards={Math.Max(0, rally.GateGuardsAtStart)}->{rally.GateGuardsAlive} " +
        $"gateGuardsKilled={rally.GateGuardsKilled} clear={rally.ClearEnded ?? (rally.ClearSince > 0 ? "on" : "not-reached")} " +
        $"clearSeconds={(rally.ClearSince == 0 ? 0 : (now - rally.ClearSince) / 1000)} clearPeak={rally.ClearPeak} " +
        $"marchHoldTurns={rally.MarchHoldTurns} healPicks={rally.HealPicks} " +
        $"guardKillers={(rally.GuardKillerKinds.Count == 0 ? "-" : string.Join(",", rally.GuardKillerKinds.OrderByDescending(kind => kind.Value).Select(kind => $"{kind.Key}:{kind.Value}")))}";

    /// <summary>
    /// The gate guard this realm's storm fights now (<paramref name="called"/>), true while the clear holds the storm at the
    /// gate. A called guard that fell is replaced at once by the gate guard nearest the gate (the count every 5 s then
    /// prefers one that is on a stormer), so the storm never waits for the next count with nothing to hit.
    /// </summary>
    public static bool GateClear(ushort region, eRealm realm, AbstractGameKeep keep, out GameKeepGuard called)
    {
        called = null;
        if (keep == null || !Rallies.TryGetValue((region, realm), out Rally rally)) return false;
        lock (rally)
        {
            if (!rally.Storming || rally.ClearEnded != null || rally.GatePoint is not { } gate ||
                IsLapsed(rally.LastAsked, GameLoop.GameLoopTime)) return false;
            GameKeepGuard nearest = null;
            float nearestToGate = float.MaxValue;
            foreach (GameKeepGuard guard in keep.Guards.Values)
            {
                if (guard is GuardLord || !guard.IsAlive || guard.CurrentRegionID != region || !IsGateGuardOf(guard, gate)) continue;
                if (guard.ObjectID == rally.CalledGuard)
                {
                    called = guard;
                    return true;
                }
                float toGate = Vector2.Distance(new(gate.X, gate.Y), new(guard.X, guard.Y));
                if (toGate < nearestToGate) (nearest, nearestToGate) = (guard, toGate);
            }
            rally.CalledGuard = nearest?.ObjectID ?? 0;
            called = nearest;
            return nearest != null;
        }
    }

    /// <summary>This guard is the one the realm's storm has called at the gate (it is fought: <see cref="StormerMayEngage"/>).</summary>
    public static bool IsCalledGuard(ushort region, eRealm realm, int objectId)
    {
        if (objectId == 0 || !Rallies.TryGetValue((region, realm), out Rally rally)) return false;
        lock (rally)
            return rally.Storming && rally.ClearEnded == null && rally.CalledGuard == objectId;
    }

    /// <summary>Counts a turn a stormer waited for its pack on the march (BG_RALLY_REGROUP's marchHoldTurns=).</summary>
    public static void NoteMarchHold(ushort region, eRealm realm)
    {
        if (!Rallies.TryGetValue((region, realm), out Rally rally)) return;
        lock (rally) rally.MarchHoldTurns++;
    }

    /// <summary>Counts a heal a storming healer picked on a fellow stormer (BG_RALLY_REGROUP's healPicks=).</summary>
    public static void NoteStormerHeal(ushort region, eRealm realm)
    {
        if (!Rallies.TryGetValue((region, realm), out Rally rally)) return;
        lock (rally) rally.HealPicks++;
    }

    /// <summary>Living real players of the realm standing at the rally (any privilege level, so a tester's GM character counts).</summary>
    private static int PlayersAtRally(eRealm realm, ushort region, Vector3 point)
    {
        Region here = WorldMgr.GetRegion(region);
        if (here == null) return 0;
        return ClientService.Instance.GetPlayersOfRegionAndRealm(here, realm)
            .Count(player => player != null && player.IsAlive && AtRally(player, point));
    }

    /// <summary>The breach the realm rallies at (<see cref="BreachIndex"/>).</summary>
    private static GameKeepDoor Breach(AbstractGameKeep keep, GameLocation arrival)
    {
        GameKeepDoor[] doors = keep.Doors.Values.Where(door => door.IsAttackableDoor).ToArray();
        var facts = new (int Number, bool PosternLike, bool Down, float FromCentre, float FromArrival)[doors.Length];
        for (int i = 0; i < doors.Length; i++)
        {
            GameKeepDoor door = doors[i];
            facts[i] = (AutonomousWorldBotController.SiegeDoorNumber(door), AutonomousWorldBotController.PosternLike(keep, door),
                !door.IsAlive || door.State == eDoorState.Open,
                Vector2.Distance(new(door.X, door.Y), new(keep.X, keep.Y)),
                arrival == null ? 0 : Vector2.Distance(new(door.X, door.Y), new(arrival.X, arrival.Y)));
        }
        int index = BreachIndex(facts);
        return index < 0 ? null : doors[index];
    }

    /// <summary>The breach's outward side: a door behind the outer gate faces that gate, any other door faces out (as
    /// AutonomousWorldBotController.DoorFront).</summary>
    private static Vector2 RallyOutward(AbstractGameKeep keep, GameKeepDoor gate)
    {
        Vector2 centre = new(keep.X, keep.Y);
        Vector2? approach = AutonomousWorldBotController.InnerDoorApproach(keep, gate) is { } outer &&
            Vector2.Distance(outer, centre) > Vector2.Distance(new(gate.X, gate.Y), centre) ? outer : null;
        return SiegePlacement.OutwardNormal(new(gate.X, gate.Y), gate.Heading, centre, approach);
    }

    /// <summary>
    /// The rally point outside the breach, on the navmesh, with a complete walk from it to the gate's front, clear of the
    /// guards' posts where it can be and apart from the other attacking realms' rallies (<see cref="PlanRally"/>). Null
    /// when nothing outside the breach can be walked to.
    /// </summary>
    private static RallyPlan ResolvePoint(ushort region, AbstractGameKeep keep, GameKeepDoor gate, GameLocation arrival,
        IReadOnlyList<Vector3> otherRallies, Vector3? partnerArrival = null, bool partnerFirst = false,
        IReadOnlyList<Vector3> barren = null, IReadOnlyList<Vector3> partnerBarren = null)
    {
        Vector3 gatePoint = new(gate.X, gate.Y, gate.Z);
        Vector2 outward = RallyOutward(keep, gate);
        Region here = WorldMgr.GetRegion(region);
        Zone zone = here?.GetZone(gate.X, gate.Y);
        IPathfindingMgr nav = PathfindingProvider.Instance;
        var none = new RallyPlan(null, 0, 0, float.MaxValue);
        if (zone == null || !nav.IsAvailable || !nav.HasNavmesh(zone)) return none;
        Vector2[] posts = keep.Guards.Values.Where(IsThreatPost)
            .Select(guard => new Vector2(guard.SpawnPoint.X, guard.SpawnPoint.Y)).ToArray();
        float Clearance(Vector3 at) => posts.Length == 0 ? float.MaxValue
            : posts.Min(post => Vector2.Distance(post, new(at.X, at.Y)));
        Vector3 front = nav.GetClosestPoint(zone, BreachAnchor(gatePoint, outward, BreachFrontDistance), 120, 120, 256, nav.DefaultFilters)
                        ?? gatePoint;
        Vector3? Floor(Vector3 raw)
        {
            if (here.GetZone((int)raw.X, (int)raw.Y) != zone) return null;
            if (nav.GetClosestPoint(zone, raw, 200, 200, 600, nav.DefaultFilters) is not { } floor ||
                Vector2.Distance(new(floor.X, floor.Y), new(raw.X, raw.Y)) > 300 || Math.Abs(floor.Z - gate.Z) > 600)
                return null;
            return floor;
        }
        RallyPlan plan = PlanRally(gatePoint, outward, arrival == null ? null : new Vector3(arrival.X, arrival.Y, arrival.Z),
            otherRallies, Floor, at => AutonomousZoneItinerary.HasCompleteCorridor(nav, zone, at, front), Clearance,
            partnerArrival, partnerFirst, barren, partnerBarren, new Vector2(keep.X, keep.Y));
        if (plan.Point != null) return plan;
        // Nothing farther out can be walked to: right at the breach.
        return Math.Abs(front.Z - gate.Z) <= 200
            ? new RallyPlan(front, Clearance(front), 0, NearestOtherRally(front, otherRallies)) { Candidates = plan.Candidates }
            : none with { Candidates = plan.Candidates };
    }
}
