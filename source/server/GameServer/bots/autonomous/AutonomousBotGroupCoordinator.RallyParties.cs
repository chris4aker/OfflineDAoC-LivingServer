using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace DOL.GS;

/// <summary>
/// #600 step 2, rc.5 (e3e9016370dd, Thidranki 2026-12-02): the muster parties (#530 step 5b) formed only at the wave's
/// muster, which stands only while a gate of the keep is shut. With every gate down the realm gathers at the keep rally
/// (<see cref="AutonomousBattlegroundKeepRally"/>) instead, and nothing grouped it there: all 43 BG_MUSTER_PARTY rows of the
/// evening fell in 17:52-18:22, 541 of 607 BG_WAVE_STATUS rows said going=gates-down, and the battleground fight boards
/// were single bots, so the group plan (assist, crowd control, peel) had nobody to call for. Now the gamebots holding at
/// their realm's keep rally are put into muster parties there, by the same rule as at the wave's muster
/// (<see cref="FormMusterParties"/>): same sizes, pet cap, eligibility, lifetime and log. A committed stormer is never
/// taken (<see cref="AutonomousBattlegroundKeepRally.IsRallying"/> is false for it). Autonomous gamebots only.
/// </summary>
public static partial class AutonomousBotGroupCoordinator
{
    /// <summary>
    /// Whether a bot stands at its realm's keep rally for a muster party: holding there (not a committed stormer) and within
    /// the muster's <see cref="AutonomousBattlegroundWave.GatheredRadius"/> of the rally point. Pure.
    /// </summary>
    public static bool AtRallyForParty(bool rallying, float toRallyPoint) =>
        rallying && toRallyPoint <= 2 * AutonomousBattlegroundWave.GatheredRadius;

    /// <summary>Forms the muster parties at each realm's standing keep rally (called with the wave's muster parties).</summary>
    private static void FormRallyParties(long now, DateTime utcNow, IReadOnlyCollection<GameBot> bots)
    {
        foreach (var rally in AutonomousBattlegroundKeepRally.StandingRallies(now))
        {
            List<GameBot> holders = bots.Where(bot => bot.CurrentRegionID == rally.Region && bot.Realm == rally.Realm &&
                    AtRallyForParty(AutonomousBattlegroundKeepRally.IsRallying(rally.Region, rally.Realm, bot.DatabaseID, out _),
                        Vector3.Distance(new(bot.X, bot.Y, bot.Z), rally.Point)))
                .ToList();
            if (holders.Count == 0) continue;
            FormMusterParties(AutonomousRvrEventLayer.BattlegroundObjectiveId(rally.KeepId), rally.Realm, rally.Point, holders,
                now, utcNow);
        }
    }
}
