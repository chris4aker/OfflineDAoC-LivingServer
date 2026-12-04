using System.Collections.Generic;
using DOL.AI.Brain;

namespace DOL.GS
{
    /// <summary>
    /// #667 step 3c, <c>/order rez</c> (owner answer 122A, 2026-12-01: "rez now, healers first, with a warning when enemies are
    /// within 1,500"):
    /// - every bot of the group with a resurrection raises the group's dead now, mid-fight too (the combat budget that keeps
    ///   half the healers healing doesn't apply: the player called it);
    /// - the dead healers first, then the rest, the nearest first (<see cref="RezBefore"/>); one rezzer per corpse
    ///   (<see cref="RezPick"/> skips a corpse another rezzer of the order holds, or one with a raise already offered);
    /// - the answering bot warns when an enemy is within <see cref="RezWarnRadius"/> of the player (owner answer 5: obey,
    ///   but say so);
    /// - nobody dead, or nobody can raise: one bot says so and nothing changes;
    /// - it ends when nobody of the group is left to raise, after <see cref="RezMilliseconds"/>, or at the next order (not
    ///   at the fight's end: raising after a fight is the point).
    ///
    /// Period: "Don't leave dead realm mates behind, rez and then move on" (FH Jan 2003); three Healers with Perfect
    /// Recovery meant "11 players rather than just 8" (FH Aug 2003): docs/research/rvr-field-1.2/ERA-RESEARCH.md 6,
    /// docs/rvr-audit-1.2.3/reference.md 3.7. Pure rules here; the brain side is BotBrain.GroupOrderRez. Tests only.
    /// </summary>
    public static partial class PlayerGroupOrders
    {
        /// <summary>122A: the warning is said when an enemy is within this of the player.</summary>
        public const int RezWarnRadius = 1_500;

        /// <summary>The rez order ends after this long even with someone still dead (out of reach, no power). A design value.</summary>
        public const long RezMilliseconds = 60_000;

        /// <summary>The answers when nobody is dead, or nobody can raise.</summary>
        public const string NobodyDeadLine = "Nobody to rez.";
        public const string NoRezzerLine = "None of us can rez.";

        /// <summary>The rez order's end: nobody left to raise, or <see cref="RezMilliseconds"/>. Pure.</summary>
        public static string RezEnds(bool noneLeft, long sinceGiven) =>
            noneLeft ? "done" : sinceGiven >= RezMilliseconds ? "timeout" : null;

        /// <summary>122A: warn when an enemy is within <see cref="RezWarnRadius"/>. Pure.</summary>
        public static bool RezWarns(int enemiesNear) => enemiesNear > 0;

        /// <summary>One corpse as the rez pick sees it.</summary>
        public readonly record struct RezCorpse(bool Healer, int Distance, bool HeldByOther, bool Offered);

        /// <summary>122A's order: a healer before anyone else, then the nearer. Pure.</summary>
        public static bool RezBefore(in RezCorpse a, in RezCorpse b) => a.Healer != b.Healer ? a.Healer : a.Distance < b.Distance;

        /// <summary>The corpse this rezzer takes: the first by <see cref="RezBefore"/> that no other rezzer of the order holds
        /// and that has no raise offered yet; -1: none. Pure.</summary>
        public static int RezPick(IReadOnlyList<RezCorpse> corpses)
        {
            int best = -1;
            for (int i = 0; i < corpses.Count; i++)
                if (!corpses[i].HeldByOther && !corpses[i].Offered && (best < 0 || RezBefore(corpses[i], corpses[best])))
                    best = i;
            return best;
        }

        // ---- the world side -------------------------------------------------------------------------------------------

        /// <summary>The corpse counts as a healer (its class heals the group: healers and hybrid healers).</summary>
        public static bool HealerCorpse(GameLiving corpse)
        {
            eCharacterClass characterClass = corpse switch
            {
                GameBot { CharacterClass: not null } bot => (eCharacterClass)bot.CharacterClass.ID,
                GamePlayer { CharacterClass: not null } player => (eCharacterClass)player.CharacterClass.ID,
                _ => eCharacterClass.Unknown,
            };
            RvrRole role = RvrRoles.For(characterClass);
            return role == RvrRole.Healer || RvrPositioning.CountsAsHealer(role, characterClass);
        }

        /// <summary>The dead of the player's group in his region (corpses still in the world).</summary>
        public static List<GameLiving> DeadOf(GamePlayer player)
        {
            var dead = new List<GameLiving>();
            if (player?.Group == null) return dead;
            foreach (GameLiving member in player.Group.GetMembersInTheGroup())
                if (member != null && !member.IsAlive && member.ObjectState == GameObject.eObjectState.Active &&
                    member.CurrentRegionID == player.CurrentRegionID)
                    dead.Add(member);
            return dead;
        }

        /// <summary>Enemy players, bots and their pets alive within <see cref="RezWarnRadius"/> of the player.</summary>
        public static int EnemiesNear(GamePlayer player)
        {
            int count = 0;
            foreach (GameNPC npc in player.GetNPCsInRadius(RezWarnRadius))
                if (npc.IsAlive && npc.Realm != player.Realm && npc.Realm != eRealm.None && BotPvpCrowdControl.PlayerLike(npc))
                    count++;
            foreach (GamePlayer other in player.GetPlayersInRadius(RezWarnRadius))
                if (other != player && other.IsAlive && other.Realm != player.Realm)
                    count++;
            return count;
        }

        /// <summary>The player whose rez order governs <paramref name="bot"/>, or null.</summary>
        public static GamePlayer RezLeader(GameBot bot)
        {
            GamePlayer leader = Commander(bot, out GroupOrder order, out _);
            return order == GroupOrder.Rez ? leader : null;
        }

        /// <summary>The corpse <paramref name="rezzer"/> raises under the player's order (its claim kept, or a new one), or null.</summary>
        public static GameLiving RezClaim(GamePlayer player, GameBot rezzer)
        {
            if (player == null || !States.TryGetValue(player, out State state)) return null;
            List<GameLiving> dead = DeadOf(player);
            lock (state)
            {
                state.RezClaims ??= new Dictionary<GameLiving, GameBot>();
                // Claims on the raised, the gone, or a rezzer no longer able are let go.
                foreach (GameLiving corpse in new List<GameLiving>(state.RezClaims.Keys))
                    if (!dead.Contains(corpse) || state.RezClaims[corpse] is not { IsAlive: true })
                        state.RezClaims.Remove(corpse);
                foreach (KeyValuePair<GameLiving, GameBot> claim in state.RezClaims)
                    if (claim.Value == rezzer)
                        return claim.Key;
                var corpses = new List<RezCorpse>(dead.Count);
                foreach (GameLiving corpse in dead)
                    corpses.Add(new RezCorpse(HealerCorpse(corpse), rezzer.GetDistanceTo(corpse), state.RezClaims.ContainsKey(corpse),
                        corpse.TempProperties.GetProperty<GameLiving>("RESURRECT_CASTER") != null));
                int chosen = RezPick(corpses);
                if (chosen < 0) return null;
                state.RezClaims[dead[chosen]] = rezzer;
                return dead[chosen];
            }
        }

        /// <summary>The rezzer lets its corpse go (the cast was refused).</summary>
        public static void RezRelease(GamePlayer player, GameBot rezzer)
        {
            if (player == null || !States.TryGetValue(player, out State state)) return;
            lock (state)
                if (state.RezClaims != null)
                    foreach (GameLiving corpse in new List<GameLiving>(state.RezClaims.Keys))
                        if (state.RezClaims[corpse] == rezzer)
                            state.RezClaims.Remove(corpse);
        }

        /// <summary>The bots of <paramref name="obeying"/> that can raise.</summary>
        private static List<GameBot> Rezzers(List<GameBot> obeying)
        {
            var rezzers = new List<GameBot>();
            foreach (GameBot bot in obeying)
                if (bot.ResurrectionSpell is { } spell && spell.Level <= bot.Level)
                    rezzers.Add(bot);
            return rezzers;
        }
    }
}
