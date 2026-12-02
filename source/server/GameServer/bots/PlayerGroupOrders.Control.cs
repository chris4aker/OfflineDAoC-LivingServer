using System.Collections.Generic;
using DOL.AI.Brain;

namespace DOL.GS
{
    /// <summary>
    /// #667 step 3b, <c>/order cc</c> ("CC that target"; the planning comment's step 3b, no owner question). On the player's selected enemy:
    /// - one crowd-control bot of the group casts on it: a mez first, else a stun, else a root
    ///   (<see cref="ControlRank"/>), the nearest among equals; never a spell the target is immune to;
    /// - nothing changes when the target is already held, or when nobody can hold it (one bot says so);
    /// - while it is held, the group's damage dealers leave it alone (<see cref="Spares"/>): they switch off it;
    /// - the order ends when the hold wears off or breaks, when the target falls, at the fight's end or the next order, or
    ///   when the caster gave up (<see cref="ControlTries"/> casts that didn't hold it).
    ///
    /// Period: "Try to snare/slam/stun/mez people on your healers/nukers/tanks" (FH Jan 2003) and the mez-first order of the
    /// crowd-control plan (docs/research/rvr-field-1.2/ERA-RESEARCH.md 3-5, docs/rvr-audit-1.2.3/reference.md 3.2); an
    /// enemy a groupmate is hitting gets no mez (the existing rule, so the group switches off a held one). Pure rules here;
    /// the brain side is BotBrain.GroupOrderControl. Tests only until seen in a PC log.
    /// </summary>
    public static partial class PlayerGroupOrders
    {
        /// <summary>The answer when nobody of the group can hold the target.</summary>
        public const string NoControlLine = "None of us can hold that one.";

        /// <summary>The answer when the target is already held.</summary>
        public const string AlreadyHeldLine = "That one is already held.";

        /// <summary>The caster tries at most this many casts (a resist, an interrupt) before the order gives up. A design value.</summary>
        public const int ControlTries = 2;

        /// <summary>A cast that hasn't held the target after this long counts as missed, and the caster may try again. A design value.</summary>
        public const long ControlRetryMilliseconds = 5_000;

        /// <summary>The order of control kinds (the planning comment's step 3b: mez, else stun, else root); -1: not a hold. Pure.</summary>
        public static int ControlRank(BotControlSpells.ControlKind kind) => kind switch
        {
            BotControlSpells.ControlKind.Mez => 0,
            BotControlSpells.ControlKind.Stun => 1,
            BotControlSpells.ControlKind.Root => 2,
            _ => -1,
        };

        /// <summary>The caster among the offers (each bot's best hold: its rank, its distance to the target): the best rank,
        /// then the nearest. -1: nobody can. Pure.</summary>
        public static int PickController(IReadOnlyList<(int Rank, int Distance)> offers)
        {
            int best = -1;
            for (int i = 0; i < offers.Count; i++)
                if (offers[i].Rank >= 0 && (best < 0 || offers[i].Rank < offers[best].Rank ||
                    offers[i].Rank == offers[best].Rank && offers[i].Distance < offers[best].Distance))
                    best = i;
            return best;
        }

        /// <summary>The target is held: mezzed, stunned or rooted. Pure.</summary>
        public static bool Held(bool mezzed, bool stunned, bool rooted) => mezzed || stunned || rooted;

        /// <summary>The caster casts now: the target is not held, it has tries left, and no cast of its own is still landing
        /// (<see cref="ControlRetryMilliseconds"/> after the last). Pure.</summary>
        public static bool CastsNow(bool held, int tries, long sinceLastCast) =>
            !held && tries < ControlTries && (tries == 0 || sinceLastCast >= ControlRetryMilliseconds);

        /// <summary>The order gave up: every try is spent, the last long enough ago, and the target still isn't held. Pure.</summary>
        public static bool ControlFailed(bool held, int tries, long sinceLastCast) =>
            !held && tries >= ControlTries && sinceLastCast >= ControlRetryMilliseconds;

        /// <summary>Under the order a held target is spared: the group doesn't hit it (it switches off it). Pure.</summary>
        public static bool Spares(GroupOrder order, bool orderedTarget, bool held) => order == GroupOrder.Control && orderedTarget && held;

        // ---- the world side -------------------------------------------------------------------------------------------

        /// <summary>The living is held now (mezzed, stunned, or rooted by a root damage breaks).</summary>
        public static bool HeldNow(GameLiving living) =>
            living != null && Held(living.IsMezzed, living.IsStunned, !living.IsMezzed && BotBrain.IsBreakablyControlled(living));

        /// <summary>The control order spares <paramref name="target"/> for this bot or pet: it is the held target.</summary>
        public static bool ControlSpares(GameLiving actor, GameLiving target)
        {
            if (target == null) return false;
            GamePlayer leader = Commander(actor, out GroupOrder order, out GameLiving ordered);
            return leader != null && Spares(order, ordered == target, HeldNow(target));
        }

        /// <summary>The control order governs this bot or pet now (its brain drops what the order spares).</summary>
        public static bool Controls(GameLiving actor) =>
            Commander(actor, out GroupOrder order, out _) != null && order == GroupOrder.Control;

        /// <summary>The player whose control order names <paramref name="bot"/> its caster, with the target; or null.</summary>
        public static GamePlayer ControlLeader(GameBot bot, out GameLiving target)
        {
            GamePlayer leader = Commander(bot, out GroupOrder order, out target);
            if (order != GroupOrder.Control || leader == null || !States.TryGetValue(leader, out State state))
            {
                target = null;
                return null;
            }
            lock (state)
                if (state.Controller != bot)
                {
                    target = null;
                    return null;
                }
            return leader;
        }

        /// <summary>The caster of the player's control order now, or null.</summary>
        public static GameBot Controller(GamePlayer player)
        {
            if (Current(player) != GroupOrder.Control || !States.TryGetValue(player, out State state)) return null;
            lock (state) return state.Controller;
        }

        /// <summary>The caster began a cast on the order's target.</summary>
        internal static void ControlCast(GamePlayer player)
        {
            if (player == null || !States.TryGetValue(player, out State state)) return;
            lock (state)
            {
                state.ControlTries++;
                state.ControlCastAt = GameLoop.GameLoopTime;
            }
        }

        /// <summary>The caster's tries so far and how long since the last.</summary>
        internal static (int Tries, long Since) ControlProgress(GamePlayer player)
        {
            if (player == null || !States.TryGetValue(player, out State state)) return (0, 0);
            lock (state) return (state.ControlTries, GameLoop.GameLoopTime - state.ControlCastAt);
        }

        /// <summary>Picks the caster for <paramref name="target"/> among <paramref name="obeying"/> (null: nobody can).</summary>
        private static GameBot PickController(List<GameBot> obeying, GameLiving target)
        {
            var bots = new List<GameBot>();
            var offers = new List<(int, int)>();
            foreach (GameBot bot in obeying)
                if (bot.Brain is BotBrain brain && brain.BestOrderedHold(target) is { } spell)
                {
                    bots.Add(bot);
                    offers.Add((ControlRank(BotControlSpells.KindOfType(spell)), bot.GetDistanceTo(target)));
                }
            int chosen = PickController(offers);
            return chosen < 0 ? null : bots[chosen];
        }
    }
}
