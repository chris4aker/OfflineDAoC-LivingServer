// #667 step 3d: the player's sprint order (PlayerGroupOrders.Sprint). Turns the bot's sprint on while it moves under the
// order and off when it stands, the order ends or its endurance runs low; a sprint the bot started on its own (a retreat)
// is left alone. Tests only until seen in a PC log.
using DOL.GS;

namespace DOL.AI.Brain
{
    public partial class BotBrain
    {
        /// <summary>The sprint running now was started by the player's order.</summary>
        private bool _orderSprinting;

        /// <summary>Hook: Think, every turn. Cheap: the order is looked up only for a bot in a group.</summary>
        public void GroupOrderSprintTick()
        {
            GameBot bot = BotBody;
            if (bot == null || bot.Group == null && !_orderSprinting) return;
            bool ordered = bot.Group != null && bot.IsAlive && PlayerGroupOrders.SprintLeader(bot) != null;
            bool wanted = PlayerGroupOrders.SprintsNow(ordered, bot.IsMoving, bot.EndurancePercent);
            if (wanted && !bot.IsSprinting)
                _orderSprinting = bot.Sprint(true);
            else if (!wanted && _orderSprinting)
            {
                if (bot.IsSprinting)
                    bot.Sprint(false);
                _orderSprinting = false;
            }
        }
    }
}
