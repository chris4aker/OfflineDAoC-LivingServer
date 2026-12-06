using System.Collections.Generic;

namespace DOL.GS;

/// <summary>
/// #603, owner's answer 94A (2026-12-01): Ice Wizards have a keep-defence and siege role, and open-field groups stay
/// mostly fire. Period (the 79A scrape on #603): ice AE was "best at keep defend" (Allakhazam Cold Magic comments, Jan-Apr
/// 2002); FreddysHouse posters reported "more and more" PBAoE keep-defence chances each week after 1.59 (Feb 2003), while
/// in open-field RvR "most of the active RvR wizards are fire spec" (Mar 2003) and ice wizards were "rearly seen" (Nov 2003).
/// An Ice Wizard is a Wizard on the Ice PBAE era build (era-builds-165.json, wizard-cold-earth, role "pbae"; weight 0.15,
/// D8). Pure.
/// </summary>
public static class RvrKeepFightWizards
{
    /// <summary>The era build role of the Ice PBAE Wizard.</summary>
    public const string IceRole = "pbae";

    /// <summary>Whether a bot of this class and era build role is an Ice Wizard. Pure.</summary>
    public static bool IsIceWizard(eCharacterClass characterClass, string eraRole) =>
        characterClass == eCharacterClass.Wizard && eraRole == IceRole;

    /// <summary>The era build of the Fire Wizard (era-builds-165.json, wizard-fire-earth: Fire 50 / Earth 18 / Cold 9).</summary>
    public const string FireBuildId = "wizard-fire-earth";

    /// <summary>
    /// Whether a bot of this class and era build is a Fire Wizard (#603, owner's answer 97B, 2026-12-01: the ice-bomb eight's
    /// third bomber when no third Ice Wizard is free). The Earth build and a Wizard without an era build are not. Pure.
    /// </summary>
    public static bool IsFireWizard(eCharacterClass characterClass, string eraBuildId) =>
        characterClass == eCharacterClass.Wizard && eraBuildId == FireBuildId;

    /// <summary>
    /// A keep event's recruiting rank for a force (0 first): a force carrying an Ice Wizard comes before one without, so
    /// keep defence and sieges prefer the ice spec. Pure.
    /// </summary>
    public static int KeepFightRank(IEnumerable<(eCharacterClass Class, string EraRole)> members)
    {
        if (members == null)
            return 1;
        foreach ((eCharacterClass cls, string role) in members)
            if (IsIceWizard(cls, role))
                return 0;
        return 1;
    }

    /// <summary>
    /// The order a keep event recruits forces in (AutonomousRvrEventLayer.PulseDefense, for the defenders and, once the
    /// battle is on, the attackers and the third realm): a claiming bot guild's warbands first (docs/BOT-GUILDS.md, phase
    /// 4), then forces in the keep's region, among them one carrying an Ice Wizard (<see cref="KeepFightRank"/>), then the
    /// nearest. Without an Ice Wizard about, the order is the one before #603: claim, then distance (a force outside the
    /// region has the largest distance). Pure.
    /// </summary>
    public static (int Claim, int Region, int Ice, float Distance) RecruitKey(int claimRank, bool inKeepRegion, int keepFightRank,
        float distanceSquared) =>
        (claimRank, inKeepRegion ? 0 : 1, keepFightRank, distanceSquared);

    /// <summary>
    /// An open-field eight's tie-break among its damage picks: an Ice Wizard after the other Wizards, so the open field
    /// stays mostly fire. Every other class ranks 0. Pure.
    /// </summary>
    public static int OpenFieldRank(eCharacterClass characterClass, string eraRole) => IsIceWizard(characterClass, eraRole) ? 1 : 0;
}
