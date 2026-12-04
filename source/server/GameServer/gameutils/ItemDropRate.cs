using System;
using DOL.AI.Brain;
using DOL.GS.ServerProperties;

namespace DOL.GS
{
    /// <summary>
    /// The item drop rate (#1083, owner decisions 1A, 2B, 3A on 2026-12-04): the server property <c>item_drop_rate</c>
    /// multiplies the chance of every random item roll (<see cref="LootList.GetLoot(double)"/> and the generated items of
    /// <see cref="ROGMobGenerator"/>), capped at 100.
    /// <list type="bullet">
    /// <item>1A: the value is one of the steps 0.25, 0.5, 0.75, 1, 1.5, 2; anything else is clamped into 0.25-2 and taken
    /// to the nearest step.</item>
    /// <item>2B: it applies only to a kill whose loot goes to a real player or the player's group (a group with a player in
    /// it, gamebots and companions included). A gamebot's own kill, with no player in its group, keeps 1.0, so a low
    /// setting doesn't slow how gamebots earn their armor or shrink the Realm Exchange's supply.</item>
    /// <item>3A: fixed drops (100%, and anything rolled at 100 or more), named monsters, epic NPCs and bosses, and the
    /// high-end raid bosses keep 1.0. One-time drops (LootGeneratorOneTimeDrop) and timed drops (negative chance) never
    /// reach a roll this changes.</item>
    /// </list>
    /// Nothing here changes any monster: only the per-roll chance of an item.
    /// </summary>
    public static class ItemDropRate
    {
        public const double Min = 0.25;
        public const double Max = 2.0;

        /// <summary>The allowed settings, lowest first (owner decision 1A).</summary>
        public static readonly double[] Steps = { 0.25, 0.5, 0.75, 1.0, 1.5, 2.0 };

        /// <summary>The setting as used: clamped into 0.25-2, then the nearest step. A broken value is 1. Pure.</summary>
        public static double Normalize(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return 1.0;
            value = Math.Clamp(value, Min, Max);
            double best = Steps[0];
            foreach (double step in Steps)
            {
                if (Math.Abs(step - value) < Math.Abs(best - value))
                    best = step;
            }
            return best;
        }

        /// <summary>
        /// A roll's chance after the rate, capped at 100. A chance of 100 or more is a fixed drop and stays as it is, and
        /// so does a chance of 0 or less. Pure.
        /// </summary>
        public static int Scale(int chance, double rate)
        {
            if (chance >= 100 || chance <= 0 || rate == 1.0)
                return chance;
            double scaled = Math.Round(chance * rate, MidpointRounding.AwayFromZero);
            return (int)Math.Clamp(scaled, 1, 100);
        }

        /// <summary>The rate for this kill: the setting when the loot goes to a player or a player's group, else 1.</summary>
        public static double ForKill(GameNPC mob, GameObject killer) =>
            ForKill(mob, killer, Normalize(Properties.ITEM_DROP_RATE));

        public static double ForKill(GameNPC mob, GameObject killer, double rate)
        {
            if (rate == 1.0 || IsExempt(mob))
                return 1.0;
            return GoesToPlayer(killer) ? rate : 1.0;
        }

        /// <summary>
        /// Owner decision 3A: what the code already marks as named or a boss keeps its drops: an epic NPC or epic boss
        /// (<see cref="IGameEpicNpc"/>), a high-end raid boss (<see cref="AutonomousRealmRaid.RaidIdForBoss"/>) and a named
        /// monster (no realm, a name with a capital: <see cref="AutonomousPlayerDeeds.IsNamed"/>).
        /// </summary>
        public static bool IsExempt(GameNPC mob) =>
            mob == null || mob is IGameEpicNpc ||
            AutonomousRealmRaid.RaidIdForBoss(mob.GetType().Name) != null ||
            AutonomousPlayerDeeds.IsNamed(mob.Name, mob.Realm == eRealm.None, mob is GameBot);

        /// <summary>
        /// Owner decision 2B: the kill's loot goes to a real player or the player's group. The killer is followed through
        /// pets to its owner; a player, a player's /spawn helper, and any member of a group with a player in it count. A
        /// gamebot alone, or in a group of bots only, does not.
        /// </summary>
        public static bool GoesToPlayer(GameObject killer)
        {
            GameLiving owner = RootOwner(killer);
            if (owner is GamePlayer)
                return true;
            if (owner is GameBot bot)
            {
                if (bot.IsTemporaryGroupHelper && bot.Owner != null)
                    return true;
                if (bot.PlayerGroupLeader != null)
                    return true;
            }
            return owner?.Group is Group group && group.GetPlayersInTheGroup().Count > 0;
        }

        private static GameLiving RootOwner(GameObject killer)
        {
            GameObject current = killer;
            for (int depth = 0; depth < 8; depth++)
            {
                if (current is GamePlayer or GameBot)
                    return (GameLiving)current;
                if (current is GameNPC { Brain: IControlledBrain controlled })
                {
                    GameObject next = controlled.GetLivingOwner() ?? controlled.GetPlayerOwner();
                    if (next == null || next == current)
                        return null;
                    current = next;
                    continue;
                }
                return null;
            }
            return null;
        }
    }
}
