using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using DOL.GS.PacketHandler;
using DOL.Logging;

namespace DOL.GS
{
    /// <summary>
    /// #862, owner decisions 1A and 2A (2026-11-29, handover flow confirmed 2026-11-30 as 81A): bots and a real player of
    /// their realm share a relic. 1A: gamebots leave a dropped relic to a nearby real player of their realm for 20 s, the
    /// same wait /raid companions keep. 2A: a player right-clicks a bot of their realm that carries a relic and the bot hands
    /// it over (the period's relay hand-off), then escorts the player.
    /// </summary>
    public static class RelicCourtesy
    {
        private static readonly Logger log = LoggerManager.Create(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>How long gamebots leave a dropped relic to a real player of their realm (the /raid companions' wait).</summary>
        public const int YieldMilliseconds = 20_000;
        /// <summary>How near the dropped relic that player must be.</summary>
        public const int YieldRadius = 1500;
        /// <summary>How near the carrying bot a player must stand to be handed the relic.</summary>
        public const int HandoverRadius = 250;
        /// <summary>The longest a bot escorts the player it handed a relic to.</summary>
        public const int EscortMilliseconds = 30 * 60_000;

        // ---------------------------------------------------------------- 1A: yield a dropped relic

        /// <summary>The rule: a relic on the ground (not on a shrine), a real player of the bot's realm near it, and the drop
        /// less than 20 s ago. After 20 s the bots take it, so a player who only walks past doesn't strand it.</summary>
        public static bool BotYields(bool mounted, bool playerOfRealmNear, long droppedAt, long now) =>
            !mounted && playerOfRealmNear && droppedAt > 0 && now >= droppedAt && now - droppedAt < YieldMilliseconds;

        /// <summary>Whether this gamebot leaves the dropped relic alone for now (a living, visible real player of its realm
        /// within YieldRadius of the relic).</summary>
        public static bool BotYieldsDroppedRelic(GameBot bot, GameRelic relic, long now) =>
            relic != null && !relic.IsMounted && relic.CurrentCarrier == null &&
            BotYieldsDroppedRelic(bot, relic, now, relic.GetPlayersInRadius(YieldRadius));

        /// <summary>The same, with the real players near the relic given (tests).</summary>
        public static bool BotYieldsDroppedRelic(GameBot bot, GameRelic relic, long now, IEnumerable<GamePlayer> playersNearRelic)
        {
            if (bot == null || relic == null || relic.IsMounted || relic.CurrentCarrier != null)
                return false;
            bool near = playersNearRelic?.Any(p => p != null && p.Realm == bot.Realm && p.IsAlive && !p.IsStealthed &&
                !GameRelic.IsPlayerCarryingRelic(p)) == true;
            return BotYields(relic.IsMounted, near, relic.DroppedAtTick, now);
        }

        // ---------------------------------------------------------------- 2A: the handover

        /// <summary>The bot's line as it hands the relic over: in-world words only (lore rules, tools/lore/fourth_wall.py).</summary>
        public static readonly string[] HandoverLines =
        [
            "Take it and run! I'll guard your back.",
            "Yours now. Get it home, I'm right behind you.",
            "Here, take it. Go, and I'll cover you.",
        ];

        /// <summary>How the bot speaks (its gated /say); tests replace it.</summary>
        public static Action<GameBot, string> Speak = (bot, line) => bot.Say(line);

        private sealed record Escort(GamePlayer Player, GameRelic Relic, long Until);
        private static readonly ConcurrentDictionary<GameBot, Escort> _escorts = new();

        /// <summary>
        /// Right-click on a bot (GameBot.Interact): when the bot carries a relic, the player asks for it. Returns false when
        /// the bot carries none (the ordinary interact goes on); true when the handover ran, given or refused. A refusal
        /// tells the player why in the system window.
        /// </summary>
        public static bool TryHandOver(GameBot bot, GamePlayer player)
        {
            GameRelic relic = bot?.TempProperties?.GetProperty<GameRelic>(GameRelic.PLAYER_CARRY_RELIC_WEAK);
            if (player == null || relic == null || relic.CurrentCarrier != bot)
                return false;
            if (!relic.HandOver(bot, player, HandoverRadius, out _))
                return true;
            _escorts[bot] = new Escort(player, relic, GameLoop.GameLoopTime + EscortMilliseconds);
            try { Speak?.Invoke(bot, HandoverLines[Util.Random(HandoverLines.Length - 1)]); }
            catch (Exception exception)
            {
                if (log.IsWarnEnabled)
                    log.Warn($"RELIC_HANDOVER_LINE_FAILED relic=\"{relic.Name}\"", exception);
            }
            return true;
        }

        /// <summary>The player this bot escorts after handing them a relic, while they still carry it; null when none.</summary>
        public static GamePlayer EscortedCarrier(GameBot bot, out GameRelic relic)
        {
            relic = null;
            if (bot == null || !_escorts.TryGetValue(bot, out Escort escort))
                return null;
            if (escort.Relic.CurrentCarrier != escort.Player || !escort.Player.IsAlive || GameLoop.GameLoopTime > escort.Until ||
                escort.Player.CurrentRegionID != bot.CurrentRegionID)
            {
                _escorts.TryRemove(bot, out _);
                return null;
            }
            relic = escort.Relic;
            return escort.Player;
        }

        /// <summary>Tests: forget every escort.</summary>
        public static void ResetForTests()
        {
            _escorts.Clear();
            _refusalLogged.Clear();
        }

        /// <summary>At most one RELIC_HANDOVER_REFUSED row per player in this long (an enemy clicking a carrier over and over
        /// writes one row, not one per click). The player still gets the refusal text every time.</summary>
        public const long RefusalLogMilliseconds = 5_000;

        private static readonly ConcurrentDictionary<string, long> _refusalLogged = new(StringComparer.Ordinal);

        /// <summary>Whether this player's handover refusal is logged now (one per <see cref="RefusalLogMilliseconds"/>).</summary>
        public static bool RefusalLogDue(string player, long now)
        {
            if (string.IsNullOrEmpty(player)) return false;
            if (_refusalLogged.TryGetValue(player, out long last) && now >= last && now - last < RefusalLogMilliseconds) return false;
            _refusalLogged[player] = now;
            return true;
        }

        /// <summary>The refusals the ordinary pickup already tells the player in the system window: a handover that fails
        /// inside it adds no second line (#862 review).</summary>
        public static bool PickupToldThePlayer(string refusal) => refusal is "already-carried" or "too-far" or "carrying-another" or
            "dead" or "stealthed" or "own-realm" or "own-relic-missing" or "too-few-on-pad" or "backpack-full";

        /// <summary>The system-window text for a handover refusal.</summary>
        public static string RefusalText(string refusal, GameLiving bot, GameRelic relic) => refusal switch
        {
            "other-realm" => $"{bot.Name} will only hand {relic.GetName(0, false)} to someone of their own realm.",
            "carrier-dead" => $"{bot.Name} is dead and cannot hand you {relic.GetName(0, false)}.",
            "too-far" => $"You are too far away: stand next to {bot.Name} to take {relic.GetName(0, false)}.",
            "dead" => $"You cannot pickup {relic.GetName(0, false)}. You are dead!",
            "carrying-another" => "You are already carrying a relic.",
            "stealthed" => "You cannot carry a relic while stealthed.",
            "backpack-full" => "You don't have enough space in your backpack to carry this.",
            "not-carrier" => $"{bot.Name} is not carrying {relic.GetName(0, false)}.",
            _ => $"{bot.Name} cannot hand you {relic.GetName(0, false)} now.",
        };
    }
}
