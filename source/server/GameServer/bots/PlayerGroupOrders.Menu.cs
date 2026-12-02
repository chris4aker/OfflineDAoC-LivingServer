using System.Collections.Generic;
using System.Linq;
using DOL.GS.PacketHandler;

namespace DOL.GS
{
    /// <summary>
    /// #667 step 4, the click menu (owner answer 124A, 2026-12-01: "interact with one of your own group's bots to get a
    /// clickable order window. Use macros in a fight."). The original client gets no new window, so the menu is the stock
    /// popup dialog with <c>[links]</c> (as the hire dialog, HireDialog165): right-click (or /interact) a bot of your group
    /// that takes your orders and its dialog lists every order and call; a click whispers the word back to the bot, which
    /// gives it as <c>/order</c> would (logged <c>via=menu</c>). Selecting your bot drops your enemy target, so the orders that
    /// work on your selected enemy (attack, pbaoe, cc) are named with their macro instead of a link. A hired companion's
    /// own dialog gets an <c>[orders]</c> link to the same menu.
    /// Pure text here; the hooks are GameBot.Interact / WhisperReceive. Tests only until seen in a PC log.
    /// </summary>
    public static partial class PlayerGroupOrders
    {
        /// <summary>The orders that work on the player's selected enemy: no link (selecting the bot drops that target).</summary>
        public static readonly IReadOnlyList<GroupOrder> TargetOrders = [GroupOrder.Attack, GroupOrder.Bomb, GroupOrder.Control];

        /// <summary>The menu's link that opens it from a hired companion's dialog.</summary>
        public const string MenuLink = "orders";

        /// <summary>The menu's text: one [link] per order that needs no selected enemy, the calls, and the macro line. Pure.</summary>
        public static string MenuText(string botName)
        {
            IEnumerable<string> orders = Help.Select(row => row.Word).Where(word => !TargetOrders.Contains(Parse(word)));
            IEnumerable<string> targeted = TargetOrders.Select(Word);
            return $"{botName} awaits your orders.\n" +
                   $"Orders: {string.Join(" ", orders.Select(word => $"[{word}]"))}\n" +
                   $"Calls: {string.Join(" ", CallHelp.Select(row => $"[{row.Word}]"))}\n" +
                   $"{string.Join(", ", targeted)} work on your selected enemy: in a fight use a macro, for example " +
                   "/macro Atk /order attack. /order alone lists every order.";
        }

        /// <summary>What a clicked link gives: an order word, a call word, or nothing (ordinary talk). Pure.</summary>
        public static (GroupOrder Order, PartyCall Call) MenuWord(string text)
        {
            PartyCall call = ParseCall(text);
            if (call != PartyCall.None) return (GroupOrder.None, call);
            GroupOrder order = Parse(text);
            return (order, PartyCall.None);
        }

        // ---- the world side -------------------------------------------------------------------------------------------

        /// <summary>The menu shows for <paramref name="player"/> on this bot: the switch is on and the bot obeys him.</summary>
        public static bool MenuFor(GameBot bot, GamePlayer player) => On && bot != null && player != null && Obeys(bot, player);

        /// <summary>Right-clicking a bot of the player's group that takes his orders: its dialog with the order links.</summary>
        public static bool ShowMenu(GameBot bot, GamePlayer player)
        {
            if (!MenuFor(bot, player) || !bot.IsWithinRadius(player, WorldMgr.VISIBILITY_DISTANCE)) return false;
            bot.SayTo(player, eChatLoc.CL_PopupWindow, MenuText(bot.Name), false);
            return true;
        }

        /// <summary>
        /// A link clicked in the menu (whispered to the bot): the order or call is given as <c>/order</c> would, and its reply
        /// goes to the player's window. False when the text is no order word (ordinary whispers go on as before).
        /// </summary>
        public static bool FromMenu(GameBot bot, GamePlayer player, string text)
        {
            if (!MenuFor(bot, player) || string.IsNullOrWhiteSpace(text)) return false;
            if (Normalize(text) == MenuLink)
                return ShowMenu(bot, player);
            (GroupOrder order, PartyCall call) = MenuWord(text);
            string reply;
            switch (call)
            {
                case PartyCall.Camp:
                    reply = PartyCamp.Make(player, "menu", out _);
                    break;
                case PartyCall.Follow:
                    reply = PartyCamp.Follow(player, "menu");
                    break;
                case PartyCall.Rally:
                    reply = PartyRally.Rally(player, "menu", out _);
                    break;
                default:
                    if (order == GroupOrder.None) return false;
                    reply = Give(player, order, "menu", out _);
                    break;
            }
            if (!string.IsNullOrEmpty(reply))
                player.Out?.SendMessage(reply, eChatType.CT_System, eChatLoc.CL_SystemWindow);
            return true;
        }
    }
}
