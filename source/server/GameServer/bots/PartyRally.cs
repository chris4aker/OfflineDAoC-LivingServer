using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.Logging;

namespace DOL.GS
{
    /// <summary>
    /// #898 (owner decision 84A, 2026-11-30): <c>/order rally</c> (or <c>rally</c> alone in /group). It brings the player's
    /// party bots to him: every bot that takes his orders (PlayerGroupOrders.Obeys: /spawn and /raid helpers, hired and /bot
    /// companions, the gamebots in a group he leads). Autonomous gamebots outside his group are never looked at.
    ///
    /// Bots that can walk to him walk. A bot in another region or more than <see cref="WalkDistance"/> away is moved to his
    /// side at once, and a walking bot that made no headway after <see cref="StuckCheckMilliseconds"/> is moved then. A move
    /// happens only while the player is out of combat (84A: "It can't be used as a teleport mid-fight"), so the rally is
    /// refused in combat, and it has a <see cref="CooldownMilliseconds"/> cooldown.
    ///
    /// Why a rally order and not /follow: the original client has its own /follow ("Automatically follows the target",
    /// Camelot Herald slash command list), so /follow may never reach the server; and /follow is an everyday command a
    /// player gives mid-fight too, where a rally is refused. Log: GROUP_RALLY. Tests only until seen in a PC log.
    /// </summary>
    public static class PartyRally
    {
        /// <summary>Farther than this (the /spawn helpers' own recall distance) a bot is moved rather than walked. A design value.</summary>
        public const int WalkDistance = TemporaryCompanionRecovery.MaximumLeaderDistance;

        /// <summary>A walking bot is looked at again this long after the rally. A design value.</summary>
        public const int StuckCheckMilliseconds = 10_000;

        /// <summary>A bot within this of the player has arrived.</summary>
        public const int ArrivedRadius = 500;

        /// <summary>A walking bot that came less than this much closer in <see cref="StuckCheckMilliseconds"/> is stuck. A design value.</summary>
        public const int HeadwayUnits = 150;

        /// <summary>After a rally that ran, the next one waits this long. A design value (84A: "a short cooldown").</summary>
        public const long CooldownMilliseconds = 30_000;

        public enum Step : byte { Walk, Move, Ride, Fighting }

        private sealed class State
        {
            public long LastRally;
            public long Token;
            public long LastRefusedLog;
            public readonly List<(GameBot Bot, int StartDistance)> Walkers = new();
        }

        private static readonly ConditionalWeakTable<GamePlayer, State> States = new();
        private static readonly Logger Log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

        // ---- pure rules ----

        /// <summary>Why the rally is refused now (null: it runs): the player in combat, or the cooldown. Pure.</summary>
        public static string Refusal(bool inCombat, long now, long lastRally) =>
            inCombat ? "combat" : lastRally > 0 && now - lastRally < CooldownMilliseconds ? "cooldown" : null;

        /// <summary>
        /// What the rally does with one bot: a ride finishes; a bot in its own fight is never moved out of it (84A: no
        /// teleport mid-fight; it follows once its fight ends); another region or too far is moved; else it walks. Pure.
        /// </summary>
        public static Step Plan(bool riding, bool fighting, bool sameRegion, int distance) =>
            riding ? Step.Ride : fighting ? Step.Fighting : !sameRegion || distance > WalkDistance ? Step.Move : Step.Walk;

        /// <summary>A refused rally is logged at most this often per player (a spammed macro or /group word).</summary>
        public const long RefusedLogMilliseconds = 5_000;

        /// <summary>The bot is in a fight of its own: something on its aggro list, or in combat.</summary>
        public static bool Fighting(GameBot bot) => bot != null && (bot.Brain is BotBrain { HasAggro: true } || bot.InCombat);

        /// <summary>A walking bot is stuck after <see cref="StuckCheckMilliseconds"/>: not arrived and no headway, or out of the region. Pure.</summary>
        public static bool Stuck(bool sameRegion, int startDistance, int distanceNow) =>
            !sameRegion || distanceNow > ArrivedRadius && startDistance - distanceNow < HeadwayUnits;

        /// <summary>The player counts as in combat for the rally: in combat (hit or hitting lately) or attacking.</summary>
        public static bool InCombat(GamePlayer player) => player != null && (player.InCombat || player.IsAttacking);

        // ---- world side ----

        /// <summary>
        /// The player rallies his group. Returns the line for his window; <paramref name="rallied"/> is false when the rally
        /// was refused (switch off, no group, in combat, cooldown).
        /// </summary>
        public static string Rally(GamePlayer player, string via, out bool rallied)
        {
            rallied = false;
            if (player == null) return null;
            if (!PlayerGroupOrders.On) return "Group orders are turned off on this server (bot_group_orders).";
            if (player.Group == null) return "You have no group to rally.";
            if (BotLedGroups.BotLeadsMessageFor(player) is { } botLeads) return botLeads;
            if (!player.IsAlive) return "You can't rally your group while dead.";
            List<GameBot> obeying = PlayerGroupOrders.Obeying(player);
            if (obeying.Count == 0)
                return "No bot in your group takes your orders (a bot on /bot hold, /bot stay or passive keeps to that).";
            State state = States.GetOrCreateValue(player);
            long now = GameLoop.GameLoopTime;
            string refused;
            lock (state) refused = Refusal(InCombat(player), now, state.LastRally);
            if (refused != null)
            {
                bool log;
                lock (state)
                {
                    log = state.LastRefusedLog <= 0 || now - state.LastRefusedLog >= RefusedLogMilliseconds;
                    if (log) state.LastRefusedLog = now;
                }
                if (log) Note(player, "refused", via, 0, 0, refused);
                return refused == "combat"
                    ? "You can't rally in combat. Use /order regroup to call your group back in a fight."
                    : $"Your group was rallied moments ago. Wait {Math.Max(1, (CooldownMilliseconds - (now - state.LastRally) + 999) / 1000)} s.";
            }

            // Come to me: the camp and a running fight order end; everyone follows the player again.
            PartyCamp.End(player, "rally", via);
            if (PlayerGroupOrders.Current(player) != GroupOrder.None) PlayerGroupOrders.Cancel(player, "rally");

            int walked = 0, moved = 0, fighting = 0, ordinal = 0;
            var walkers = new List<(GameBot, int)>();
            foreach (GameBot bot in obeying)
            {
                bool sameRegion = bot.CurrentRegionID == player.CurrentRegionID;
                int distance = sameRegion ? (int)bot.GetDistanceTo(player) : int.MaxValue;
                switch (Plan(bot.IsOnStableMasterRoute, Fighting(bot), sameRegion, distance))
                {
                    case Step.Fighting:
                        fighting++;
                        break;
                    case Step.Move:
                        if (MoveBeside(bot, player, ordinal++)) moved++;
                        break;
                    case Step.Walk:
                        WalkBack(bot);
                        walkers.Add((bot, distance));
                        walked++;
                        break;
                }
            }
            long token;
            lock (state)
            {
                state.LastRally = now;
                token = ++state.Token;
                state.Walkers.Clear();
                state.Walkers.AddRange(walkers);
            }
            if (walkers.Count > 0)
                _ = new ECSGameTimer(player, _ =>
                {
                    CheckWalkers(player, token);
                    return 0;
                }, StuckCheckMilliseconds);
            rallied = true;
            Note(player, "rally", via, walked, moved, fighting > 0 ? $"fighting:{fighting}" : null);
            PlayerGroupOrders.SayInGroup(obeying, "Coming to you."); // promise: true (every bot walks to the player or is moved beside him)
            string fightingNote = fighting > 0 ? $" {fighting} still fighting, and they follow you once that fight is over." : string.Empty;
            return $"Your group: RALLY. {walked} walking to you, {moved} brought to your side.{fightingNote} One that is stuck in " +
                   $"{StuckCheckMilliseconds / 1000} s is brought to you too, if you are out of combat.";
        }

        /// <summary>
        /// The stuck check (the rally's timer calls it): every walking bot that made no headway is moved to the player, but
        /// only while he is out of combat. Returns how many were moved. <paramref name="token"/>: the rally it checks (0: the
        /// last one).
        /// </summary>
        public static int CheckWalkers(GamePlayer player, long token = 0)
        {
            if (player == null || !States.TryGetValue(player, out State state)) return 0;
            List<(GameBot Bot, int StartDistance)> walkers;
            lock (state)
            {
                if (token != 0 && token != state.Token) return 0;
                walkers = new(state.Walkers);
                state.Walkers.Clear();
            }
            if (walkers.Count == 0 || !player.IsAlive || player.ObjectState != GameObject.eObjectState.Active) return 0;
            if (InCombat(player))
            {
                Note(player, "stuck", "timer", walkers.Count, 0, "combat");
                return 0;
            }
            int moved = 0, ordinal = 0;
            foreach ((GameBot bot, int start) in walkers)
            {
                if (bot == null || !bot.IsAlive || bot.ObjectState != GameObject.eObjectState.Active ||
                    bot.IsOnStableMasterRoute || !PlayerGroupOrders.Obeys(bot, player))
                    continue;
                // A bot that got into a fight on its way is not stuck: it is never moved out of it (84A).
                if (Fighting(bot))
                    continue;
                bool sameRegion = bot.CurrentRegionID == player.CurrentRegionID;
                int distance = sameRegion ? (int)bot.GetDistanceTo(player) : int.MaxValue;
                if (Stuck(sameRegion, start, distance) && MoveBeside(bot, player, ordinal++))
                    moved++;
            }
            if (moved > 0) Note(player, "stuck", "timer", walkers.Count - moved, moved, null);
            return moved;
        }

        /// <summary>The player's last rally ran at this game time (0: none). For tests and the cooldown.</summary>
        public static long LastRally(GamePlayer player)
        {
            if (player == null || !States.TryGetValue(player, out State state)) return 0;
            lock (state) return state.LastRally;
        }

        private static void WalkBack(GameBot bot)
        {
            if (bot.IsRecoveryResting) bot.WakeRecoveryRest();
            if (bot.Brain is BotBrain brain)
            {
                // Out of combat: nothing to break off. FOLLOW walks the bot to its slot beside the player (BotBrain.FollowFormation).
                if (!brain.HasAggro) brain.FSM?.SetCurrentState(eFSMStateType.FOLLOW);
            }
        }

        /// <summary>Moves the bot (its pet with it, GameBot.MoveTo) to a formation spot beside the player, as the helpers' recall does.</summary>
        private static bool MoveBeside(GameBot bot, GamePlayer player, int ordinal)
        {
            if (player.CurrentZone == null) return false;
            Vector3 destination = TemporaryGroupStableTravel.FormationPoint(player,
                CompanionRaid.IsMember(bot) ? Math.Max(0, bot.GroupIndex - 1) : ordinal % 6);
            bot.StopCurrentSpellcast();
            bot.WakeRecoveryRest();
            (bot.Brain as BotBrain)?.PrepareForTankPull();
            bot.StopMoving();
            if (!bot.MoveTo(player.CurrentRegionID, (int)Math.Round(destination.X), (int)Math.Round(destination.Y),
                    (int)Math.Round(destination.Z), player.Heading))
                return false;
            if (bot.IsReturningAfterRelease) bot.EndReturnJourney();
            bot.Brain?.FSM?.SetCurrentState(eFSMStateType.FOLLOW);
            return true;
        }

        private static void Note(GamePlayer player, string call, string via, int walked, int moved, string why)
        {
            if (!Log.IsInfoEnabled) return;
            // The player's rally of his group (#898): ran, a stuck walker moved, or refused.
            Log.Info($"GROUP_RALLY leader=\"{player.Name}\" call={call} via={via ?? "-"} walked={walked} moved={moved} " +
                     $"why={why ?? "-"} region={player.CurrentRegionID}");
        }
    }
}
