using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace DOL.GS;

/// <summary>What an RvR party of gamebots is for (docs/RVR-FIELD-1.2.md, "Who is out there").</summary>
public enum RvrPartyKind : byte
{
    /// <summary>Today's warband: groups moving together on the main roads, sieges, defence calls.</summary>
    Warband,
    /// <summary>A role-built eight that walks a patrol circuit and checks its spots.</summary>
    Eight,
    /// <summary>A soloer, a duo or a stealther: chokepoints and camps.</summary>
    Small,
}

/// <summary>
/// #603, owner's answer 133A (2026-12-01): what the realm is calling its RvR gamebots to while an eight forms
/// (AutonomousRvrEventLayer.CallToArms). The ice-bomb roll's rate and its owed count follow it.
/// </summary>
public enum RvrEightScope : byte
{
    /// <summary>No keep event of the realm's: the eight roams the open field.</summary>
    OpenField,
    /// <summary>The realm is defending one of its keeps.</summary>
    KeepDefence,
    /// <summary>The realm is defending one of its relic keeps.</summary>
    RelicDefence,
    /// <summary>The realm is besieging an enemy keep.</summary>
    Siege,
}

/// <summary>The population split in percent (owner decision 2, 2026-11-16: 55/30/15), from rvr_roam_population_split.</summary>
public readonly record struct RvrRoamShares(int Warband, int Eight, int Small)
{
    public static readonly RvrRoamShares Default = new(55, 30, 15);

    public int Total => Warband + Eight + Small;

    /// <summary>"55/30/15" (any separator of / , ; or space). Anything else, negative or all zero, gives the default.</summary>
    public static RvrRoamShares Parse(string text)
    {
        string[] parts = (text ?? string.Empty).Split(['/', ',', ';', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || !int.TryParse(parts[0], out int warband) || !int.TryParse(parts[1], out int eight) ||
            !int.TryParse(parts[2], out int small) || warband < 0 || eight < 0 || small < 0 || warband + eight + small <= 0)
            return Default;
        return new(warband, eight, small);
    }

    public double Share(RvrPartyKind kind) => Total <= 0 ? 0 : kind switch
    {
        RvrPartyKind.Warband => Warband,
        RvrPartyKind.Eight => Eight,
        _ => Small,
    } / (double)Total;

    public override string ToString() => $"{Warband}/{Eight}/{Small}";
}

/// <summary>How many RvR gamebots of one realm, not in a siege, are in each kind now.</summary>
public readonly record struct RvrRoamCensus(int Warband, int Eight, int Small)
{
    public int Total => Warband + Eight + Small;

    public int Of(RvrPartyKind kind) => kind switch
    {
        RvrPartyKind.Warband => Warband,
        RvrPartyKind.Eight => Eight,
        _ => Small,
    };

    /// <summary>A party of <paramref name="members"/> formed from free (small) bots as <paramref name="kind"/>.</summary>
    public RvrRoamCensus Formed(RvrPartyKind kind, int members) => kind switch
    {
        RvrPartyKind.Warband => this with { Warband = Warband + members, Small = Math.Max(0, Small - members) },
        RvrPartyKind.Eight => this with { Eight = Eight + members, Small = Math.Max(0, Small - members) },
        _ => this,
    };
}

/// <summary>
/// The population split (work package 6, owner decision 2): of the RvR gamebots not in a siege, 55% roam in warbands,
/// 30% in role-built eights, 15% alone, in duos or in stealth. Each time a free bot could lead a new party, the kind
/// furthest below its share is chosen; a stealther leader stays small unless the small share is clearly over.
/// Siege parties form before this (FormSiegeParties) and are not counted. The split is an assumption the owner can
/// change with rvr_roam_population_split. Pure.
/// </summary>
public static class RvrRoamSplit
{
    /// <summary>Of the small formations, this share is a duo; the rest stay alone.</summary>
    public const double DuoShare = 1 / 3.0;
    /// <summary>A stealther leader stays small while the small share is no more than this far over its target.</summary>
    public const double StealtherSlack = 0.05;

    public static RvrPartyKind Choose(RvrRoamCensus census, RvrRoamShares shares, bool stealtherLeader, double roll)
    {
        int total = census.Total;
        if (total <= 0)
            return RvrPartyKind.Small; // nobody counted: nobody to form with
        double Deficit(RvrPartyKind kind) => shares.Share(kind) * total - census.Of(kind);
        double small = Deficit(RvrPartyKind.Small), warband = Deficit(RvrPartyKind.Warband), eight = Deficit(RvrPartyKind.Eight);
        if (stealtherLeader && small > -StealtherSlack * total)
            return RvrPartyKind.Small;
        // Half a bot of slack: on target, no new party.
        if (small >= warband - 0.5 && small >= eight - 0.5)
            return RvrPartyKind.Small;
        if (Math.Abs(warband - eight) < 0.5)
            return roll < shares.Share(RvrPartyKind.Warband) / Math.Max(1e-9, shares.Share(RvrPartyKind.Warband) + shares.Share(RvrPartyKind.Eight))
                ? RvrPartyKind.Warband : RvrPartyKind.Eight;
        return warband > eight ? RvrPartyKind.Warband : RvrPartyKind.Eight;
    }

    /// <summary>
    /// How long a realm waits for its free pool to fill an eight before a short eight forms as a warband after all
    /// (fix/rvr-quiet-frontier, owner's PC log 2026-11-17 on 19e7037: 27 eights against 235 warbands, 178 of them pairs).
    /// </summary>
    public const long ShortEightWaitMilliseconds = 5 * 60_000;

    /// <summary>
    /// What a leader chosen for an eight does when its roster found only <paramref name="found"/> members (leader
    /// included). Enough for an eight: <see cref="RvrPartyKind.Eight"/>. Short: it waits (null: no party this pass, the
    /// leader stays free and the realm's free pool fills as warbands end), unless the realm's eight share cannot hold a
    /// minimum eight at all, or the realm has waited <see cref="ShortEightWaitMilliseconds"/> since its first short eight
    /// in a row; then it forms as a warband, as before. Pure.
    /// </summary>
    public static RvrPartyKind? ShortEight(int found, RvrRoamCensus census, RvrRoamShares shares, long waitedMilliseconds)
    {
        if (found >= RvrRosterTemplates.MinimumEight)
            return RvrPartyKind.Eight;
        if (shares.Share(RvrPartyKind.Eight) * census.Total < RvrRosterTemplates.MinimumEight ||
            waitedMilliseconds >= ShortEightWaitMilliseconds)
            return RvrPartyKind.Warband;
        return null;
    }

    /// <summary>
    /// Whether a force may join a running keep event on this side. A roaming eight walks its circuits: it answers its
    /// realm's defence (the defender side), but is not drafted into another realm's keep as an attacker or third realm
    /// (owner's PC log 2026-11-17 on 19e7037: 18 of 27 eights ended "Siege in progress", 2 ever walked a circuit). Every
    /// other force joins as before. Pure.
    /// </summary>
    public static bool MayJoinKeepEvent(bool roamingEight, bool defenderSide) => !roamingEight || defenderSide;

    /// <summary>
    /// The party size for a chosen kind. <paramref name="rolled"/> is today's warband roll (1 means "alone"), kept for a
    /// warband when it is a real party; <paramref name="largestAllowed"/> is what the realm's reserve leaves.
    /// </summary>
    public static int Size(RvrPartyKind kind, int rolled, int largestAllowed, int leaderLevel, double roll)
    {
        int largest = Math.Clamp(largestAllowed, 1, 8);
        switch (kind)
        {
            case RvrPartyKind.Eight:
                return largest;
            case RvrPartyKind.Small:
                return roll < DuoShare && largest >= 2 ? 2 : 1;
            default:
                if (rolled >= 2)
                    return Math.Min(rolled, largest);
                if (largest < 2)
                    return 1;
                // Today's level 50 roll sends a quarter of leaders off alone; under the split the small share does that.
                return leaderLevel >= 50 && largest >= AutonomousRvrStaging.SiegeWarbandSize
                    ? AutonomousRvrStaging.RollWarbandSize(largest, AutonomousRvrStaging.LevelFiftySoloRoamerShare +
                        roll * (1 - AutonomousRvrStaging.LevelFiftySoloRoamerShare), leaderLevel)
                    : 2 + (int)(Math.Clamp(roll, 0, Math.BitDecrement(1d)) * (largest - 1));
        }
    }
}

/// <summary>A slot of the 2003 skeleton (docs/RVR-FIELD-1.2.md, "Realm playbooks").</summary>
public enum RvrRosterRole : byte
{
    MainHealer,
    CrowdControl,
    ShieldTank,
    Speed,
    /// <summary>The Shaman of a Midgard eight, the Theurgist of an Albion one.</summary>
    RealmExtra,
    CureMez,
    Damage,
    /// <summary>A point-blank bomber of the Albion ice-bomb eight (#603, 95A): an Ice Wizard, or for the third a Fire Wizard
    /// when no third Ice Wizard is free (97B).</summary>
    Bomber,
}

/// <summary>A bot the roster may take: its index in the pool, class, level, whether it knows a cure for mez, its era
/// build's role (BotSpec.EraRole: healer-cc, cc-mezzer, cc-root...; null or empty for a bot without an era build) and its
/// era build's id (BotSpec.EraBuildId, e.g. wizard-fire-earth; null or empty without one).</summary>
public readonly record struct RvrRosterCandidate(int Index, eCharacterClass Class, int Level, bool CanCureMez, string EraRole = null,
    string EraBuildId = null);

/// <summary>
/// #603, 100A: what the ice-bomb eight's realm-wide draw needs to know about one gamebot elsewhere in the realm, as plain
/// values (RvrRosterTemplates.MayDrawFromRealm). <see cref="Scope"/> is <see cref="RvrTacticsScope.FactsOf"/>; a siege
/// recruit is a bot committed to a keep event's force (AutonomousRvrEventLayer.IsForceCommitted); travel is the estimate to
/// the leader's border keep, in minutes.
/// </summary>
public readonly record struct RvrRealmDrawFacts(eCharacterClass Class, bool SameRealm, bool Grouped, bool Claimed, bool SiegeRecruit,
    bool InCombat, bool LevelsCompatible, double TravelMinutes, RvrScopeFacts Scope);

/// <summary>A built roster: the pool indices taken (in the order taken), each skeleton role filled, short or covered by
/// a next best fit.</summary>
public sealed record RvrRoster
{
    public string Template { get; init; } = string.Empty;
    public ImmutableArray<int> Picked { get; init; } = [];
    public ImmutableArray<(RvrRosterRole Role, eCharacterClass Class)> Filled { get; init; } = [];
    public ImmutableArray<RvrRosterRole> Missing { get; init; } = [];
    public ImmutableArray<RvrRosterRole> NextBest { get; init; } = [];
    /// <summary>The era build role of the member in the crowd-control slot (empty: none, or no era build).</summary>
    public string CrowdControlRole { get; init; } = string.Empty;

    /// <summary>The crowd controller for RVR_PARTY_FORMED: "Healer(healer-cc)", "Sorcerer" (no era build), or "none".</summary>
    public string CrowdControlLabel
    {
        get
        {
            foreach ((RvrRosterRole role, eCharacterClass cls) in Filled)
                if (role == RvrRosterRole.CrowdControl)
                    return string.IsNullOrEmpty(CrowdControlRole) ? cls.ToString() : $"{cls}({CrowdControlRole})";
            return "none";
        }
    }
}

/// <summary>
/// Role-built eights (work package 6). Every realm fills the same skeleton (retrospective Uthgard guide): two main
/// healers, one main crowd controller, one shield tank, a speed class, a Shaman (Midgard) or Theurgist (Albion), two who
/// can cure mez, and the rest damage, the realm's 2003 damage classes first. A role that the realm's own class is
/// missing for goes to the next best fit (a Friar or Shaman heals, a Spiritmaster mezzes, an off-tank guards); with
/// nothing that fits it stays empty and the group still forms. A member counts for crowd control, speed and cure mez on
/// top of its own slot when its class does that job (a Midgard Healer mezzes, a Bard is the Hibernian speed). The pet
/// cap (rvr_group_pet_cap) holds. Pure: classes come in, pool indices go out.
/// </summary>
public static class RvrRosterTemplates
{
    private sealed record Slot(RvrRosterRole Role, eCharacterClass[] Preferred, eCharacterClass[] NextBest, bool Overlaps);

    private static readonly Dictionary<eRealm, Slot[]> Skeletons = new()
    {
        [eRealm.Albion] =
        [
            new(RvrRosterRole.MainHealer, [eCharacterClass.Cleric], [eCharacterClass.Friar, eCharacterClass.Paladin], false),
            new(RvrRosterRole.MainHealer, [eCharacterClass.Cleric], [eCharacterClass.Friar, eCharacterClass.Paladin], false),
            new(RvrRosterRole.CrowdControl, [eCharacterClass.Sorcerer], [eCharacterClass.Minstrel], true),
            new(RvrRosterRole.ShieldTank, [eCharacterClass.Paladin, eCharacterClass.Armsman], [eCharacterClass.Reaver, eCharacterClass.Mercenary], false),
            new(RvrRosterRole.Speed, [eCharacterClass.Minstrel], [], true),
            new(RvrRosterRole.RealmExtra, [eCharacterClass.Theurgist], [], false),
        ],
        [eRealm.Midgard] =
        [
            new(RvrRosterRole.MainHealer, [eCharacterClass.Healer], [eCharacterClass.Shaman], false),
            new(RvrRosterRole.MainHealer, [eCharacterClass.Healer], [eCharacterClass.Shaman], false),
            new(RvrRosterRole.CrowdControl, [eCharacterClass.Healer], [eCharacterClass.Spiritmaster], true),
            new(RvrRosterRole.ShieldTank, [eCharacterClass.Warrior, eCharacterClass.Thane], [eCharacterClass.Berserker, eCharacterClass.Savage], false),
            new(RvrRosterRole.Speed, [eCharacterClass.Skald], [], true),
            new(RvrRosterRole.RealmExtra, [eCharacterClass.Shaman], [], false),
        ],
        [eRealm.Hibernia] =
        [
            new(RvrRosterRole.MainHealer, [eCharacterClass.Druid], [eCharacterClass.Warden], false),
            new(RvrRosterRole.MainHealer, [eCharacterClass.Druid], [eCharacterClass.Warden], false),
            new(RvrRosterRole.CrowdControl, [eCharacterClass.Bard], [eCharacterClass.Mentalist], true),
            new(RvrRosterRole.ShieldTank, [eCharacterClass.Hero, eCharacterClass.Champion, eCharacterClass.Warden], [eCharacterClass.Blademaster, eCharacterClass.Valewalker], false),
            new(RvrRosterRole.Speed, [eCharacterClass.Bard], [], true),
        ],
    };

    /// <summary>The realm's 2003 damage classes, best first (playbooks: two Mercenaries; Savage, Berserker, Runemaster;
    /// two point-blank casters and two tanks). Albion's Wizard is 5th, behind the Paladin (#603, owner's answer 96A,
    /// 2026-12-01: the posted Albion eights of 2002-2003 fill their damage slots with Mercenaries, Armsmen and a second
    /// Paladin, and Wizards almost never appear; the 79A scrape on #603).</summary>
    private static readonly Dictionary<eRealm, eCharacterClass[]> DamageOrder = new()
    {
        [eRealm.Albion] = [eCharacterClass.Mercenary, eCharacterClass.Armsman, eCharacterClass.Reaver, eCharacterClass.Paladin,
            eCharacterClass.Wizard, eCharacterClass.Cabalist, eCharacterClass.Scout, eCharacterClass.Necromancer, eCharacterClass.Heretic, eCharacterClass.Friar],
        [eRealm.Midgard] = [eCharacterClass.Savage, eCharacterClass.Berserker, eCharacterClass.Runemaster, eCharacterClass.Warrior,
            eCharacterClass.Thane, eCharacterClass.Spiritmaster, eCharacterClass.Hunter, eCharacterClass.Bonedancer, eCharacterClass.Warlock],
        [eRealm.Hibernia] = [eCharacterClass.Eldritch, eCharacterClass.Hero, eCharacterClass.Blademaster, eCharacterClass.Champion,
            eCharacterClass.Mentalist, eCharacterClass.Valewalker, eCharacterClass.Ranger, eCharacterClass.Enchanter, eCharacterClass.Animist, eCharacterClass.Bainshee],
    };

    /// <summary>
    /// Era builds 1.2, WP5 (owner's review D9): the era build roles that are a crowd-control build, which the crowd-control
    /// slot takes first when rvr_roster_build_roles is on: a Pacification Healer (healer-cc), a Mind Sorcerer or a Music
    /// Bard (cc-mezzer). The data's cc-root (the Cold Theurgist) is left out: the Theurgist is not one of any realm's
    /// crowd-control classes (it has Albion's own slot), so it could never fill this one.
    /// </summary>
    public static bool IsCrowdControlRole(string eraRole) => eraRole is "healer-cc" or "cc-mezzer";

    /// <summary>A realm's damage classes, best first (the order an eight fills its damage slots in).</summary>
    public static IReadOnlyList<eCharacterClass> DamageOrderOf(eRealm realm) =>
        DamageOrder.TryGetValue(realm, out eCharacterClass[] order) ? order : [];

    public const int CureMezWanted = 2;
    /// <summary>An eight that finds fewer members than this (leader included) forms as an ordinary warband instead.</summary>
    public const int MinimumEight = 4;

    /// <summary>
    /// #603, owner's answer 95A (2026-12-01): about 1 Albion eight in 10 rolls for the ice-bomb make-up. The owner raised it
    /// from the proposed 1 in 20. Period: a dedicated Albion RvR bomb eight of 2 Clerics, 3 Ice Wizards, a Body/Mind Sorcerer
    /// (AE mez, then AE root), a Paladin and a Minstrel (FreddysHouse "Pbaeo dedicated RvR group", 2004-01-19; "grouped with
    /// 2 other ice wizards", FreddysHouse "Lvl 50 ice wizards", 2003-11-11). Rare in the period, which the share keeps.
    /// </summary>
    public const double IceBombShare = 0.10;
    public const string IceBombTemplate = "ice-bomb-albion";
    /// <summary>The bombers of the ice-bomb eight: Ice Wizards, the third a Fire Wizard when no third Ice Wizard is free.</summary>
    public const int IceBombBombers = 3;
    /// <summary>
    /// #603, owner's answer 97B (2026-12-01): the fewest Ice Wizards the ice-bomb eight forms with. With only this many free,
    /// the last bomber slot takes a Fire Wizard from the same pool. A Fire Wizard at 50 casts the Cold Magic point-blank
    /// spell too (Liquifaction, Steaming Wind (Minor) at level 32: an autonomous gamebot's spec lines reach 75% of its
    /// level), so it counts as a bomber for RvrBombPlan (BotBrain.IsRvrBomber: it has a point-blank damage spell).
    /// </summary>
    public const int IceBombMinimumIce = 2;

    /// <summary>
    /// Whether an eight of <paramref name="realm"/> forming for a keep defence, a relic defence or a siege tries the ice-bomb
    /// make-up on this roll (<see cref="IceBombShare"/>): Albion only. Pure.
    /// </summary>
    public static bool RollsIceBomb(eRealm realm, double roll) => realm == eRealm.Albion && roll < IceBombShare;

    /// <summary>
    /// #603, owner's answer 133A (2026-12-01): the open-field chance of the ice-bomb make-up. The 10% roll
    /// (<see cref="IceBombShare"/>) is for Albion eights forming for a keep defence, a relic defence or a siege, where the
    /// period put Ice Wizards ("Ice wizard is best at keep defend", Allakhazam, 2002; weekly PBAoE keep-defence chances,
    /// FreddysHouse "Lvl 50 ice wizards", 2003-02-18); in the open field they were "rearly seen" (same thread, 2003-11-11),
    /// so an open-field eight is the ice-bomb make-up only occasionally. One constant, so it can be tuned.
    /// </summary>
    public const double IceBombOpenFieldShare = 0.02;

    /// <summary>The ice-bomb roll's chance for an eight forming in <paramref name="scope"/> (133A). Pure.</summary>
    public static double IceBombShareFor(RvrEightScope scope) =>
        scope == RvrEightScope.OpenField ? IceBombOpenFieldShare : IceBombShare;

    /// <summary>Whether an eight of <paramref name="realm"/> forming in <paramref name="scope"/> tries the ice-bomb make-up
    /// on this roll: Albion only, at <see cref="IceBombShareFor"/>. Pure.</summary>
    public static bool RollsIceBomb(eRealm realm, RvrEightScope scope, double roll) =>
        realm == eRealm.Albion && roll < IceBombShareFor(scope);

    /// <summary>
    /// 133A: each scope keeps its own owed count (131A). Keep defence, relic defence and siege share one count, the open
    /// field has the other, so a hit owed in a defence is never paid by an open-field eight, nor the other way. Pure.
    /// </summary>
    public static bool IsKeepEventScope(RvrEightScope scope) => scope != RvrEightScope.OpenField;

    /// <summary>Whether the leader can take a slot of the ice-bomb eight. Checked before the realm-wide scan (the #926
    /// review): about two Albion leaders in three fit none, and the scan would be wasted. Pure.</summary>
    public static bool LeaderFitsIceBomb(RvrRosterCandidate leader) =>
        Array.Exists(IceBombSlots, slot => FitsIceBombSlot(leader, slot.Class));

    /// <summary>
    /// #603, owner's answer 100A (2026-12-01): the most ice-bomb rolls a realm keeps owed. A roll that hits on a leader who
    /// fits none of the eight's slots, or while the realm can't fill it, is owed to the realm's next eight, so about 1
    /// formed Albion eight in 10 is the ice-bomb make-up (only about a third of Albion leaders fit a slot).
    /// </summary>
    public const int IceBombOwedCap = 3;

    /// <summary>Whether this Albion eight tries the ice-bomb make-up: its own roll hit, or the realm owes one. Pure.</summary>
    public static bool TriesIceBomb(eRealm realm, int owed, double roll) =>
        realm == eRealm.Albion && (owed > 0 || RollsIceBomb(realm, roll));

    /// <summary>
    /// The realm's owed ice-bomb rolls once an eight has formed: its own roll adds one when it hit, an ice-bomb eight settles
    /// one, and the count stays between 0 and <see cref="IceBombOwedCap"/>. Midgard and Hibernia never owe one. Pure.
    /// </summary>
    public static int IceBombOwedAfter(eRealm realm, int owed, bool rollHit, bool formedIceBomb) =>
        realm != eRealm.Albion ? 0 : Math.Clamp(owed + (rollHit ? 1 : 0) - (formedIceBomb ? 1 : 0), 0, IceBombOwedCap);

    /// <summary>
    /// #603, 100A: how far away a realm-wide member of the ice-bomb eight may be, as estimated travel to the leader's border
    /// keep (where an RvR party meets). The group-forming budget PvE already recruits from the whole realm with
    /// (<see cref="AutonomousBotGroupCoordinator.MaximumPveRecruitmentMinutes"/>, referred to so the two can't drift): the
    /// meetup brings members from afar within the 20-minute staging, on foot or by stablemaster route, never by teleport.
    /// </summary>
    public const double IceBombRealmTravelMinutes = AutonomousBotGroupCoordinator.MaximumPveRecruitmentMinutes;

    /// <summary>Whether a class has a slot in the ice-bomb eight.</summary>
    public static bool IsIceBombClass(eCharacterClass characterClass) =>
        Array.Exists(IceBombSlots, slot => slot.Class == characterClass);

    /// <summary>
    /// #603, 100A: whether the ice-bomb eight may draw this gamebot from elsewhere in the realm. Only a free bot: the
    /// leader's realm, an autonomous gamebot in the open-field profile (<see cref="RvrTacticsScope.AllowsField(in RvrScopeFacts)"/>: not on a
    /// realm raid or a battleground assault, not a keep defender or siege fighter at its keep, not a siege engine operator,
    /// not carrying a relic, not leased to a player or any other duty), in no group, not taken by another party this pass,
    /// not a siege recruit, not in combat, level-compatible, of one of the eight's classes and within
    /// <see cref="IceBombRealmTravelMinutes"/> of the meetup. Bots never play class 63, and none of the eight's classes is it. Pure.
    /// </summary>
    public static bool MayDrawFromRealm(in RvrRealmDrawFacts facts) =>
        facts.SameRealm && !facts.Grouped && !facts.Claimed && !facts.SiegeRecruit && !facts.InCombat && facts.LevelsCompatible &&
        facts.Class != eCharacterClass.Sluaghbinder && IsIceBombClass(facts.Class) &&
        facts.TravelMinutes <= IceBombRealmTravelMinutes && RvrTacticsScope.AllowsField(facts.Scope);

    /// <summary>
    /// #603, 100A: the ice-bomb eight for <paramref name="leader"/> from the leader's own pool and, after it, the realm's free
    /// gamebots (<paramref name="realmWide"/>, nearest first, already passed by <see cref="MayDrawFromRealm"/> and holding
    /// none of the leader's pool). The picked indices count into the two lists joined, the leader's pool first (a realm-wide
    /// bot's index is the pool's length plus its place in <paramref name="realmWide"/>). Null when even the realm can't fill
    /// it (the caller then builds the standard eight from the leader's pool alone). Pure.
    /// </summary>
    public static RvrRoster BuildIceBombFromRealm(RvrRosterCandidate leader, IReadOnlyList<RvrRosterCandidate> pool,
        IReadOnlyList<RvrRosterCandidate> realmWide, int take)
    {
        pool ??= [];
        realmWide ??= [];
        var joined = new List<RvrRosterCandidate>(pool.Count + realmWide.Count);
        for (int i = 0; i < pool.Count; i++)
            joined.Add(pool[i] with { Index = i });
        for (int i = 0; i < realmWide.Count; i++)
            joined.Add(realmWide[i] with { Index = pool.Count + i });
        return BuildIceBomb(leader, joined, take);
    }

    /// <summary>
    /// #603 (rc.5 diagnostic): what a pool holds for the ice-bomb eight, for <c>RVR_ICE_BOMB_TRY</c>. Ice and Fire Wizards as
    /// the build counts them (<see cref="RvrKeepFightWizards"/>: the era build's role or id), Wizards with no era build at all
    /// (never counted as either), and the support classes. Pure.
    /// </summary>
    public readonly record struct IceBombSupply(int Ice, int Fire, int WizardsNoBuild, int Clerics, int Sorcerers, int Minstrels,
        int Paladins);

    /// <summary>Counts <paramref name="pool"/> for <see cref="IceBombSupply"/>. Pure.</summary>
    public static IceBombSupply IceBombSupplyOf(IEnumerable<RvrRosterCandidate> pool)
    {
        int ice = 0, fire = 0, noBuild = 0, clerics = 0, sorcerers = 0, minstrels = 0, paladins = 0;
        foreach (RvrRosterCandidate c in pool ?? [])
        {
            switch (c.Class)
            {
                case eCharacterClass.Wizard when RvrKeepFightWizards.IsIceWizard(c.Class, c.EraRole):
                    ice++;
                    break;
                case eCharacterClass.Wizard when RvrKeepFightWizards.IsFireWizard(c.Class, c.EraBuildId):
                    fire++;
                    break;
                case eCharacterClass.Wizard when string.IsNullOrEmpty(c.EraRole) && string.IsNullOrEmpty(c.EraBuildId):
                    noBuild++;
                    break;
                case eCharacterClass.Cleric:
                    clerics++;
                    break;
                case eCharacterClass.Sorcerer:
                    sorcerers++;
                    break;
                case eCharacterClass.Minstrel:
                    minstrels++;
                    break;
                case eCharacterClass.Paladin:
                    paladins++;
                    break;
            }
        }
        return new IceBombSupply(ice, fire, noBuild, clerics, sorcerers, minstrels, paladins);
    }

    /// <summary>
    /// #603 (rc.5 diagnostic): why <see cref="BuildIceBombFromRealm"/> gave no eight, for <c>RVR_ICE_BOMB_TRY missing=</c>:
    /// <c>none</c> (it fills), <c>size</c> (fewer than 7 places besides the leader), <c>leader</c> (the leader fits no slot),
    /// or the first slot it could not fill, as <c>Role:Class</c> (the bombers as <c>Bomber:IceWizard</c>, the last one
    /// <c>Bomber:IceOrFireWizard</c>). Fills the slots in the build's own order, so it names the slot the build stopped at. Pure.
    /// </summary>
    public static string IceBombMissing(RvrRosterCandidate leader, IReadOnlyList<RvrRosterCandidate> pool,
        IReadOnlyList<RvrRosterCandidate> realmWide, int take)
    {
        if (take < IceBombSlots.Length - 1)
            return "size";
        int leaderSlot = Array.FindIndex(IceBombSlots, slot => FitsIceBombSlot(leader, slot.Class));
        if (leaderSlot < 0)
            return "leader";
        var joined = new List<RvrRosterCandidate>();
        foreach (RvrRosterCandidate c in pool ?? [])
            joined.Add(c with { Index = joined.Count });
        foreach (RvrRosterCandidate c in realmWide ?? [])
            joined.Add(c with { Index = joined.Count });
        var used = new HashSet<int>();
        for (int i = 0; i < IceBombSlots.Length; i++)
        {
            if (i == leaderSlot)
                continue;
            (RvrRosterRole role, eCharacterClass cls) = IceBombSlots[i];
            bool last = i == IceBombSlots.Length - 1 && role == RvrRosterRole.Bomber;
            int found = joined.FindIndex(c => !used.Contains(c.Index) &&
                (FitsIceBombSlot(c, cls) || last && RvrKeepFightWizards.IsFireWizard(c.Class, c.EraBuildId)));
            if (found < 0)
                return role == RvrRosterRole.Bomber ? (last ? "Bomber:IceOrFireWizard" : "Bomber:IceWizard") : $"{role}:{cls}";
            used.Add(joined[found].Index);
        }
        return "none";
    }

    /// <summary>The ice-bomb eight's slots, in fill order: 2 Clerics, a Sorcerer, a Minstrel, a Paladin and 3 Ice Wizards
    /// (the last of them a Fire Wizard when no third Ice Wizard is free, 97B).</summary>
    private static readonly (RvrRosterRole Role, eCharacterClass Class)[] IceBombSlots =
    [
        (RvrRosterRole.MainHealer, eCharacterClass.Cleric),
        (RvrRosterRole.MainHealer, eCharacterClass.Cleric),
        (RvrRosterRole.CrowdControl, eCharacterClass.Sorcerer),
        (RvrRosterRole.Speed, eCharacterClass.Minstrel),
        (RvrRosterRole.ShieldTank, eCharacterClass.Paladin),
        (RvrRosterRole.Bomber, eCharacterClass.Wizard),
        (RvrRosterRole.Bomber, eCharacterClass.Wizard),
        (RvrRosterRole.Bomber, eCharacterClass.Wizard),
    ];

    /// <summary>The ice-bomb eight's roles, in fill order.</summary>
    public static ImmutableArray<RvrRosterRole> IceBombSkeleton() => IceBombSlots.Select(slot => slot.Role).ToImmutableArray();

    private static bool FitsIceBombSlot(RvrRosterCandidate candidate, eCharacterClass slotClass) =>
        candidate.Class == slotClass &&
        (slotClass != eCharacterClass.Wizard || RvrKeepFightWizards.IsIceWizard(candidate.Class, candidate.EraRole));

    /// <summary>
    /// The Albion ice-bomb eight for <paramref name="leader"/> from <paramref name="pool"/>, or null when it cannot be filled
    /// whole: the leader must fit one of its slots, and the pool must fill the other seven (the Wizards on the Ice PBAE build,
    /// the Sorcerer on a crowd-control build first). The last bomber slot takes a Fire Wizard from the pool when no Ice Wizard
    /// is left for it (97B), so the eight forms with <see cref="IceBombMinimumIce"/> Ice Wizards and 1 Fire Wizard; a Fire
    /// Wizard leader still fits no slot (the Fire Wizard is taken only where a third Ice Wizard isn't free). Null sends the
    /// eight back to the standard template. None of its classes is a pet class, so the pet cap never binds. Pure.
    /// </summary>
    public static RvrRoster BuildIceBomb(RvrRosterCandidate leader, IReadOnlyList<RvrRosterCandidate> pool, int take)
    {
        if (pool == null || take < IceBombSlots.Length - 1)
            return null;
        int leaderSlot = Array.FindIndex(IceBombSlots, slot => FitsIceBombSlot(leader, slot.Class));
        if (leaderSlot < 0)
            return null;
        var used = new HashSet<int>();
        var picked = new List<int>();
        var filled = ImmutableArray.CreateBuilder<(RvrRosterRole, eCharacterClass)>();
        string crowdControlRole = string.Empty;
        for (int i = 0; i < IceBombSlots.Length; i++)
        {
            (RvrRosterRole role, eCharacterClass cls) = IceBombSlots[i];
            if (i == leaderSlot)
            {
                filled.Add((role, leader.Class));
                if (role == RvrRosterRole.CrowdControl)
                    crowdControlRole = leader.EraRole ?? string.Empty;
                continue;
            }
            RvrRosterCandidate? choice = pool.Where(c => !used.Contains(c.Index) && FitsIceBombSlot(c, cls))
                .OrderBy(c => role == RvrRosterRole.CrowdControl && IsCrowdControlRole(c.EraRole) ? 0 : 1)
                .Cast<RvrRosterCandidate?>().FirstOrDefault();
            // 97B: the last bomber slot (the third Wizard) takes a Fire Wizard when no Ice Wizard is free for it.
            if (choice == null && i == IceBombSlots.Length - 1 && role == RvrRosterRole.Bomber)
                choice = pool.Where(c => !used.Contains(c.Index) && RvrKeepFightWizards.IsFireWizard(c.Class, c.EraBuildId))
                    .Cast<RvrRosterCandidate?>().FirstOrDefault();
            if (choice == null)
                return null;
            used.Add(choice.Value.Index);
            picked.Add(choice.Value.Index);
            filled.Add((role, cls));
            if (role == RvrRosterRole.CrowdControl)
                crowdControlRole = choice.Value.EraRole ?? string.Empty;
        }
        return new RvrRoster
        {
            Template = IceBombTemplate,
            Picked = picked.ToImmutableArray(),
            Filled = filled.ToImmutable(),
            CrowdControlRole = crowdControlRole,
        };
    }

    public static string TemplateName(eRealm realm) => realm switch
    {
        eRealm.Albion => "eight-albion",
        eRealm.Midgard => "eight-midgard",
        eRealm.Hibernia => "eight-hibernia",
        _ => "eight",
    };

    /// <summary>The skeleton roles of a realm's eight, in fill order (two cure-mez slots after them; damage fills the rest).</summary>
    public static ImmutableArray<RvrRosterRole> Skeleton(eRealm realm) =>
        (Skeletons.TryGetValue(realm, out Slot[] slots) ? slots : Skeletons[eRealm.Albion]).Select(slot => slot.Role)
        .Append(RvrRosterRole.CureMez).Append(RvrRosterRole.CureMez).ToImmutableArray();

    /// <summary>
    /// Builds the eight for <paramref name="leader"/> from <paramref name="pool"/> (in the coordinator's order: guild,
    /// level, distance), taking at most <paramref name="take"/> members besides the leader and at most
    /// <paramref name="petCap"/> pet classes counting the leader (AutonomousRvrPetCap).
    /// </summary>
    /// <para>With <paramref name="buildRoles"/> (rvr_roster_build_roles, WP5) the crowd-control slot ranks a member or
    /// candidate of the slot's classes whose era build is a crowd-control build first (<see cref="IsCrowdControlRole"/>),
    /// then today's order; a leader of the slot's class without one leaves the slot to such a candidate and takes its
    /// next slot. Without any crowd-control build about, the roster is today's, member for member.</para>
    /// <para>#603 (95A, 97B): with <paramref name="iceBombRoll"/> under <see cref="IceBombShare"/> an Albion eight is the
    /// ice-bomb make-up when the pool can fill it whole, with 3 Ice Wizards or 2 and a Fire Wizard (<see cref="BuildIceBomb"/>);
    /// otherwise, and by default, the standard eight.</para>
    public static RvrRoster Build(eRealm realm, RvrRosterCandidate leader, IReadOnlyList<RvrRosterCandidate> pool, int take, int petCap,
        bool buildRoles = true, double iceBombRoll = 1d)
    {
        if (RollsIceBomb(realm, iceBombRoll) && BuildIceBomb(leader, pool, take) is { } iceBomb)
            return iceBomb;
        Slot[] slots = Skeletons.TryGetValue(realm, out Slot[] found) ? found : Skeletons[eRealm.Albion];
        eCharacterClass[] damage = DamageOrder.TryGetValue(realm, out eCharacterClass[] order) ? order : [];
        var members = new List<RvrRosterCandidate> { leader };
        var picked = new List<int>();
        var used = new HashSet<int>();
        var filled = ImmutableArray.CreateBuilder<(RvrRosterRole, eCharacterClass)>();
        var missing = ImmutableArray.CreateBuilder<RvrRosterRole>();
        var nextBest = ImmutableArray.CreateBuilder<RvrRosterRole>();
        int pets = AutonomousRvrPetCap.IsPetClass(leader.Class) ? 1 : 0;
        // Each member stands in one skeleton slot; a member can also cover an overlapping role its class does.
        bool leaderSlotted = false;
        string crowdControlRole = string.Empty;

        bool CanTake(RvrRosterCandidate candidate) => !used.Contains(candidate.Index) &&
            (!AutonomousRvrPetCap.IsPetClass(candidate.Class) || pets < petCap);

        void Take(RvrRosterCandidate candidate)
        {
            used.Add(candidate.Index);
            picked.Add(candidate.Index);
            members.Add(candidate);
            if (AutonomousRvrPetCap.IsPetClass(candidate.Class))
                pets++;
        }

        foreach (Slot slot in slots)
        {
            bool crowdControlBuilds = buildRoles && slot.Role == RvrRosterRole.CrowdControl;
            bool SlotClass(eCharacterClass cls) => slot.Preferred.Contains(cls) || slot.NextBest.Contains(cls);
            // WP5: a crowd-control build of the slot's classes first, a member already in the eight before a new one.
            if (crowdControlBuilds)
            {
                // The members include the leader.
                RvrRosterCandidate? member = members.Cast<RvrRosterCandidate?>()
                    .FirstOrDefault(m => IsCrowdControlRole(m.Value.EraRole) && SlotClass(m.Value.Class));
                if (member != null)
                {
                    if (member.Value.Index == leader.Index && !leaderSlotted && slot.Preferred.Contains(leader.Class))
                        leaderSlotted = true;
                    filled.Add((slot.Role, member.Value.Class));
                    crowdControlRole = member.Value.EraRole;
                    if (!slot.Preferred.Contains(member.Value.Class))
                        nextBest.Add(slot.Role);
                    continue;
                }
                RvrRosterCandidate? built = picked.Count >= take ? null : pool.Where(CanTake)
                    .Where(c => IsCrowdControlRole(c.EraRole) && SlotClass(c.Class))
                    .OrderBy(c => slot.Preferred.Contains(c.Class) ? 0 : 1).Cast<RvrRosterCandidate?>().FirstOrDefault();
                if (built != null)
                {
                    Take(built.Value);
                    filled.Add((slot.Role, built.Value.Class));
                    crowdControlRole = built.Value.EraRole;
                    if (!slot.Preferred.Contains(built.Value.Class))
                        nextBest.Add(slot.Role);
                    continue;
                }
            }
            // The leader takes the first slot its class is preferred for.
            if (!leaderSlotted && slot.Preferred.Contains(leader.Class))
            {
                leaderSlotted = true;
                filled.Add((slot.Role, leader.Class));
                if (slot.Role == RvrRosterRole.CrowdControl)
                    crowdControlRole = leader.EraRole ?? string.Empty;
                continue;
            }
            // An overlapping job (mez, speed) already done by a member whose class does it.
            if (slot.Overlaps && members.Any(member => slot.Preferred.Contains(member.Class)))
            {
                RvrRosterCandidate covering = members.First(member => slot.Preferred.Contains(member.Class));
                filled.Add((slot.Role, covering.Class));
                if (slot.Role == RvrRosterRole.CrowdControl)
                    crowdControlRole = covering.EraRole ?? string.Empty;
                continue;
            }
            if (picked.Count >= take)
            {
                missing.Add(slot.Role);
                continue;
            }
            RvrRosterCandidate? choice = pool.Where(CanTake).Cast<RvrRosterCandidate?>()
                .FirstOrDefault(candidate => slot.Preferred.Contains(candidate.Value.Class));
            bool fallback = false;
            if (choice == null)
            {
                // The next best fit, in the order the slot lists them; or, for an overlapping job, a member who does it.
                if (slot.Overlaps && members.Any(member => slot.NextBest.Contains(member.Class)))
                {
                    RvrRosterCandidate covering = members.First(member => slot.NextBest.Contains(member.Class));
                    filled.Add((slot.Role, covering.Class));
                    if (slot.Role == RvrRosterRole.CrowdControl)
                        crowdControlRole = covering.EraRole ?? string.Empty;
                    nextBest.Add(slot.Role);
                    continue;
                }
                choice = pool.Where(CanTake).Where(candidate => slot.NextBest.Contains(candidate.Class))
                    .OrderBy(candidate => Array.IndexOf(slot.NextBest, candidate.Class)).Cast<RvrRosterCandidate?>().FirstOrDefault();
                fallback = choice != null;
            }
            if (choice == null)
            {
                missing.Add(slot.Role);
                continue;
            }
            Take(choice.Value);
            filled.Add((slot.Role, choice.Value.Class));
            if (slot.Role == RvrRosterRole.CrowdControl)
                crowdControlRole = choice.Value.EraRole ?? string.Empty;
            if (fallback)
                nextBest.Add(slot.Role);
        }

        // Two who can cure mez: members who already can count; then the pool, healers and support first.
        int curers = members.Count(member => member.CanCureMez);
        for (int k = 0; k < CureMezWanted; k++)
        {
            if (k < curers)
            {
                filled.Add((RvrRosterRole.CureMez, members.Where(member => member.CanCureMez).ElementAt(k).Class));
                continue;
            }
            RvrRosterCandidate? curer = picked.Count >= take ? null : pool.Where(CanTake).Where(candidate => candidate.CanCureMez)
                .OrderBy(candidate => RvrRoles.For(candidate.Class) is RvrRole.Healer or RvrRole.Support ? 0 : 1)
                .Cast<RvrRosterCandidate?>().FirstOrDefault();
            if (curer == null)
            {
                missing.Add(RvrRosterRole.CureMez);
                continue;
            }
            Take(curer.Value);
            filled.Add((RvrRosterRole.CureMez, curer.Value.Class));
        }

        // The rest damage: the realm's 2003 damage classes first, then anyone (stealthers last: they camp alone). Among
        // Wizards, a Fire Wizard before an Ice one: the open field stays mostly fire (#603, 94A).
        int DamageRank(RvrRosterCandidate candidate)
        {
            int at = Array.IndexOf(damage, candidate.Class);
            if (at >= 0) return at;
            return RvrRoles.For(candidate.Class) == RvrRole.Stealther ? 200 : 100;
        }
        foreach (RvrRosterCandidate candidate in pool.Where(c => !used.Contains(c.Index)).OrderBy(DamageRank)
                     .ThenBy(c => RvrKeepFightWizards.OpenFieldRank(c.Class, c.EraRole)).ToArray())
        {
            if (picked.Count >= take)
                break;
            if (!CanTake(candidate))
                continue;
            Take(candidate);
            filled.Add((RvrRosterRole.Damage, candidate.Class));
        }
        if (!leaderSlotted)
            filled.Insert(0, (RvrRosterRole.Damage, leader.Class));

        return new RvrRoster
        {
            Template = TemplateName(realm),
            Picked = picked.ToImmutableArray(),
            Filled = filled.ToImmutable(),
            Missing = missing.ToImmutable(),
            NextBest = nextBest.ToImmutable(),
            CrowdControlRole = crowdControlRole ?? string.Empty,
        };
    }

    /// <summary>
    /// A duo's second: a stealther goes with another stealther (stealth groups, 2003), a healer with a fighter, anyone
    /// else with a healer or support class if one is free; otherwise the first in the pool. -1 for none. The pet cap of a
    /// small group (one pet class) holds.
    /// </summary>
    public static int DuoPartner(RvrRosterCandidate leader, IReadOnlyList<RvrRosterCandidate> pool, int petCap)
    {
        bool leaderPet = AutonomousRvrPetCap.IsPetClass(leader.Class);
        var free = pool.Where(candidate => !(leaderPet && AutonomousRvrPetCap.IsPetClass(candidate.Class) && petCap <= 1)).ToArray();
        if (free.Length == 0)
            return -1;
        RvrRole role = RvrRoles.For(leader.Class);
        RvrRosterCandidate? best = role switch
        {
            RvrRole.Stealther or RvrRole.Archer => free.Cast<RvrRosterCandidate?>().FirstOrDefault(c => RvrRoles.For(c.Value.Class) is RvrRole.Stealther or RvrRole.Archer),
            RvrRole.Healer => free.Cast<RvrRosterCandidate?>().FirstOrDefault(c => RvrRoles.For(c.Value.Class) is not (RvrRole.Healer or RvrRole.Support)),
            _ => free.Cast<RvrRosterCandidate?>().FirstOrDefault(c => RvrRoles.For(c.Value.Class) is RvrRole.Healer or RvrRole.Support),
        };
        return (best ?? free[0]).Index;
    }
}
