using System.Numerics;

namespace DOL.GS;

// #600 step 2 (owner 105A): what the battleground wave tells the group plan (RvrBattlegroundProfile). The rules are the
// wave's own, unchanged: the one gather-hold rule and the storm's.
public sealed partial class AutonomousWorldBotController
{
    /// <summary>
    /// Whether this bot's battleground hold lets the group plan send it at <paramref name="target"/>: true with no hold (not
    /// gathering, at a rally or storming), else the one gather-hold rule for a fight it answers (MusterAllowsFight, as the
    /// threat scan and the combat drop ask it).
    /// </summary>
    public bool BattlegroundPlanAllows(GameBot bot, GameLiving target)
    {
        if (bot == null || target == null || !BattlegroundBrackets.IsBattlegroundRegion(bot.CurrentRegionID))
            return true;
        AutonomousRvrEventLayer.MusterHold hold = BattlegroundMusterHold(bot, out Vector3 point);
        return MusterAllowsFight(bot, hold, point, target);
    }

    /// <summary>Whether this bot is one of its realm's stormers going up to a battleground keep's lord now.</summary>
    public bool BattlegroundStorming(GameBot bot) => bot != null && BattlegroundStormHold(bot);
}
