using System;
using System.Collections.Generic;
using System.Linq;
using DOL.GS.ServerProperties;
using static DOL.GS.IGameStaticItemOwner;

namespace DOL.GS
{
    /// <summary>
    /// The item drop rate (#1083, owner decisions 1A, 2B, 3A on 2026-12-04): the server property <c>item_drop_rate</c>
    /// multiplies the chance of every random item roll, capped at 100, at every roll site: the random rows of a loot table
    /// (<see cref="LootList.GetLoot(double)"/>), the generated items (<see cref="ROGMobGenerator"/>), Atlantean Glass,
    /// Aurulite, dragon scales, the Glowing Dreaded Seal and <see cref="LootGeneratorRandom"/>'s 10%.
    /// <list type="bullet">
    /// <item>1A: the value is one of the steps 0.25, 0.5, 0.75, 1, 1.5, 2; anything else is clamped into 0.25-2 and taken
    /// to the nearest step. Away from 1 the roll uses the exact fraction (a 1% row at 0.25 drops 0.25% of the time); at 1
    /// every roll is the same integer roll as before, with the same random draws.</item>
    /// <item>2B: it applies only when the kill's loot goes to a real player or the player's group: the loot owner is the
    /// first entry of the kill's item owners (AbstractServerRules.OnNpcKilled, the top damage dealer: battlegroup, group,
    /// player or gamebot), not the killing blow. A gamebot's own loot, alone or in a bots-only group, and a bot
    /// expedition's raid loot keep 1.0, so a low setting doesn't slow how gamebots earn their armor or shrink the Realm
    /// Exchange's supply.</item>
    /// <item>3A: fixed drops (100%, and anything rolled at 100 or more), named monsters, epic NPCs and bosses (dragons
    /// included), and the high-end raid bosses keep 1.0. One-time drops (LootGeneratorOneTimeDrop), timed drops (negative
    /// chance), keep lords' seals and the lore books (one copy, with a cooldown) never reach a roll this changes.</item>
    /// </list>
    /// The factor is worked out once per kill (<see cref="ForLoot(GameNPC, IEnumerable{ItemOwnerTotalDamagePair})"/>) and
    /// passed down through <see cref="LootMgr.GetLoot(GameNPC, GameObject, double)"/>. Nothing here changes any monster.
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
        /// A roll's chance in percent after the rate, capped at 100. A chance of 100 or more is a fixed drop and stays as it
        /// is, and so does a chance of 0 or less. Pure.
        /// </summary>
        public static double Scale(double chancePercent, double rate)
        {
            if (chancePercent >= 100 || chancePercent <= 0 || rate == 1.0)
                return chancePercent;
            return Math.Min(100, chancePercent * rate);
        }

        /// <summary>
        /// A loot-table row's roll: at 1 exactly today's <c>chance &gt;= Util.Random(1, 100)</c>; otherwise the scaled
        /// fraction against <see cref="Util.RandomDouble"/> (a row at 100 or more always drops, at 0 or less never).
        /// </summary>
        public static bool RollRow(int chance, double rate) =>
            rate == 1.0 ? chance >= Util.Random(1, 100) : Roll(chance, rate);

        /// <summary>A roll at <paramref name="chancePercent"/> scaled by <paramref name="rate"/>, as an exact fraction.</summary>
        public static bool Roll(double chancePercent, double rate)
        {
            if (chancePercent >= 100)
                return true;
            if (chancePercent <= 0)
                return false;
            return Util.Random(1, 100) <= Math.Max(1, (int)Math.Round(Scale(chancePercent, rate)));
        }

        /// <summary>The rate for this kill: the setting when the loot goes to a player or a player's group, else 1.</summary>
        public static double ForLoot(GameNPC mob, IEnumerable<ItemOwnerTotalDamagePair> itemOwners) =>
            ForLoot(mob, itemOwners, Normalize(Properties.ITEM_DROP_RATE));

        public static double ForLoot(GameNPC mob, IEnumerable<ItemOwnerTotalDamagePair> itemOwners, double rate)
        {
            if (rate == 1.0 || IsExempt(mob))
                return 1.0;
            return GoesToPlayer(itemOwners?.FirstOrDefault()?.Owner) ? rate : 1.0;
        }

        /// <summary>
        /// Owner decision 3A: what the code already marks as named or a boss keeps its drops: an epic NPC or epic boss
        /// (<see cref="IGameEpicNpc"/>, the dragons included), a high-end raid boss (<see cref="AutonomousRealmRaid.RaidIdForBoss"/>)
        /// and a named monster (no realm, a name with a capital: <see cref="AutonomousPlayerDeeds.IsNamed"/>).
        /// </summary>
        public static bool IsExempt(GameNPC mob) =>
            mob == null || mob is IGameEpicNpc ||
            AutonomousRealmRaid.RaidIdForBoss(mob.GetType().Name) != null ||
            AutonomousPlayerDeeds.IsNamed(mob.Name, mob.Realm == eRealm.None, mob is GameBot);

        /// <summary>
        /// Owner decision 2B: the loot owner is a real player or the player's group: a player, a battlegroup (players
        /// only), a group with a player in it, or a gamebot that is a player's /spawn helper, in a player-led group or in a
        /// group with a player. A gamebot alone, a bots-only group and a bot expedition (RealmRaidLootOwner) are not.
        /// </summary>
        public static bool GoesToPlayer(IGameStaticItemOwner owner) => owner switch
        {
            GamePlayer => true,
            BattleGroup => true,
            Group group => group.GetPlayersInTheGroup().Count > 0,
            GameBot bot => bot.IsTemporaryGroupHelper && bot.Owner != null || bot.PlayerGroupLeader != null ||
                           bot.Group is { } botGroup && botGroup.GetPlayersInTheGroup().Count > 0,
            _ => false,
        };
    }
}
