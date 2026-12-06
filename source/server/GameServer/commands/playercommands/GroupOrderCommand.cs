using System.Linq;

namespace DOL.GS.Commands
{
    /// <summary>
    /// #667 step 1: <c>/order &lt;word&gt;</c>, the player's fight order to his group (PlayerGroupOrders). One word per order,
    /// so a client macro holds it (<c>/macro Atk /order attack</c>); <c>/order</c> alone lists them.
    /// </summary>
    [CmdAttribute("&order", ePrivLevel.Player, "Order your group: attack, assist, hold, regroup, spread, stack, kite, pbaoe, focus, cc, rez, sprint, retreat, camp, follow or rally", "/order <attack|assist|hold|regroup|spread|stack|kite|pbaoe|focus|cc|rez|sprint|retreat|camp|follow|rally>")]
    public class GroupOrderCommand : AbstractCommandHandler, ICommandHandler
    {
        public void OnCommand(GameClient client, string[] args)
        {
            GamePlayer player = client?.Player;
            if (player == null) return;
            if (args.Length < 2)
            {
                DisplayMessage(client, "Order your group (your helpers, companions and the gamebots in a group you lead). " +
                    "The fight orders (attack, assist, hold, regroup, spread, stack, kite, pbaoe, focus) last until your next order or the end of the fight; camp lasts until " +
                    "follow, regroup or rally. You can also say the word alone in /group.");
                foreach ((string word, string does) in PlayerGroupOrders.Help.Concat(PlayerGroupOrders.CallHelp))
                    DisplayMessage(client, $"  /order {word} - {does}");
                return;
            }
            if (IsSpammingCommand(player, "order", 250))
                return;
            string words = string.Join(" ", args.Skip(1));
            // #846 / #898: the calls that move the group (camp, follow, rally).
            string moved = PlayerGroupOrders.ParseCall(words) switch
            {
                PartyCall.Camp => PartyCamp.Make(player, "command", out _),
                PartyCall.Follow => PartyCamp.Follow(player, "command"),
                PartyCall.Rally => PartyRally.Rally(player, "command", out _),
                _ => null,
            };
            if (moved != null)
            {
                DisplayMessage(client, moved);
                return;
            }
            GroupOrder order = PlayerGroupOrders.Parse(words);
            if (order == GroupOrder.None)
            {
                DisplayMessage(client, "Unknown order. /order alone lists them.");
                return;
            }
            string reply = PlayerGroupOrders.Give(player, order, "command", out _);
            if (!string.IsNullOrEmpty(reply))
                DisplayMessage(client, reply);
        }
    }
}
