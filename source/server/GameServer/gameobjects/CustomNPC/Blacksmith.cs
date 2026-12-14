using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DOL.Database;
using DOL.Events;
using DOL.GS.Crafting;
using DOL.GS.PacketHandler;
using DOL.Language;

namespace DOL.GS;

[NPCGuildScript("Smith")]
public class Blacksmith : GameNPC
{
    private const string REPAIR_ITEM_WEAK = "repair item";
    private const double REPAIR_ALL_TAX = 0.20;

    /// <summary>
    ///     Can accept any item
    /// </summary>
    public override bool CanTradeAnyItem => true;


    #region Examine Messages

    /// <summary>
    ///     Adds messages to array, which are all sent when the NPC is examined (i.e., clicked on) by a GamePlayer.
    /// </summary>
    /// <param name="player">The GamePlayer examining the NPC.</param>
    /// <returns>Returns the messages in the array and sends them all to the player.</returns>
    public override IList GetExamineMessages(GamePlayer player)
    {
        IList list = new ArrayList();
        // Message: You target [{0}].
        list.Add(LanguageMgr.GetTranslation(player.Client.Account.Language, "GameNPC.Blacksmith.YouTarget",
            GetName(0, false, player.Client.Account.Language, this)));
        // Message: You examine {0}. {1} is {2} and is a smith.
        list.Add(LanguageMgr.GetTranslation(player.Client.Account.Language, "GameNPC.Blacksmith.YouExamine",
            GetName(0, false, player.Client.Account.Language, this),
            GetPronoun(0, true, player.Client.Account.Language),
            GetAggroLevelString(player, false)));
        // Message: [Give {0} an item to be repaired]
        list.Add(LanguageMgr.GetTranslation(player.Client.Account.Language, "GameNPC.Blacksmith.GiveObject",
            GetPronoun(0, false, player.Client.Account.Language)));
        return list;
    }

    #endregion Examine Messages

    #region Interact Message

    /// <summary>
    ///     Behaviors that occur when a GamePlayer interacts with the NPC (e.g., facing player, send interact message, etc.).
    /// </summary>
    /// <param name="player">The GamePlayer interacting with the NPC.</param>
    /// <returns>If the interaction is prevented by the base class on GamePlayer.cs, then return 'false'.</returns>
    public override bool Interact(GamePlayer player)
    {
        // If the interaction is prevented by the base class on GamePlayer.cs, then return 'false'
        if (!base.Interact(player))
            return false;

        // NPC faces the player that just interacted with them for #### milliseconds
        TurnTo(player, 5000);

        // Check for ambient trigger messages for the NPC in the 'MobXAmbientBehaviour' table
        // var triggers = GameServer.Instance.NpcManager.AmbientBehaviour[base.Name];
        // // If the NPC has no ambient trigger message assigned, then return this message
        // if (triggers == null || triggers.Length == 0)

        // Message: {0} says, "I can repair weapons or armor for you. Just hand me the item you want repaired and I'll see what I can do, for a small fee."
        SayTo(player, eChatLoc.CL_PopupWindow,
            "I can repair weapons or armor for you. Just hand me the item you want repaired and I'll see what I can do, for a small fee.");
        SayTo(player, eChatLoc.CL_PopupWindow,
            $"If you're in a hurry, I can also [repair all] your items for an additional {REPAIR_ALL_TAX * 100}% fee.");

        // Hired companions: the companions with you get their worn gear repaired in one go (owner
        // 2026-10-30: never taking each piece off a companion), at the smith's price under player_upkeep.
        if (HiredCompanionsMode.IsOn && CompanionWindows165.WithPlayer(player) is { Count: > 0 } companions)
            CompanionWindows165.OfferRepair(player, companions);

        return true;
    }

    public override bool WhisperReceive(GameLiving source, string text)
    {
        if (!base.WhisperReceive(source, text) || !(source is GamePlayer player))
            return false;

        if (text.ToLower() != "repair all") return false;
        AskRepairAll(player);
        return true;
    }

    #endregion Interact Messages

    #region Receive Responses

    /// <summary>
    ///     Behaviors that occur when an NPC is given an item (primarily to repair, but also for XP item turn-in).
    /// </summary>
    /// <param name="source">The entity giving the item to the NPC (e.g., 'GamePlayer player').</param>
    /// ///
    /// <param name="item">The specific item being given to the NPC.</param>
    public override bool ReceiveItem(GameLiving source, DbInventoryItem item)
    {
        var player = source as GamePlayer;
        if (player == null || item == null)
            return false;

        if (DataQuestList.Count > 0)
            foreach (var quest in DataQuestList)
                quest.Notify(GameObjectEvent.ReceiveItem, this, new ReceiveItemEventArgs(source, this, item));

        if (item.Count != 1)
        {
            // Message: {0} doesn't want stacked items.
            ChatUtil.SendErrorMessage(player, "GameNPC.Blacksmith.StackedObjets", GetName(0, true));

            return false;
        }

        switch (item.Object_Type)
        {
            case (int) eObjectType.GenericItem:
            case (int) eObjectType.Magical:
            case (int) eObjectType.Instrument:
            case (int) eObjectType.Poison:
                // Message: {0} says, "I can't repair that."
                ChatUtil.SendSayMessage(player, "GameNPC.Blacksmith.CantRepairThat", GetName(0, true));

                return false;
        }

        if (item.Condition < item.MaxCondition)
        {
            if (item.Durability <= 0)
            {
                // Message: {0} says, "I can't repair that."
                ChatUtil.SendSayMessage(player, "GameNPC.Blacksmith.CantRepairThat", GetName(0, true));

                return false;
            }

            // #1222: the client rounds condition up, so wear under 1% still shows 100%. Say what the item is really at.
            SayTo(player, eChatLoc.CL_PopupWindow, ConditionLine(item));

            player.TempProperties.SetProperty(REPAIR_ITEM_WEAK, new WeakRef(item));
            // Pop-up dialog prompting repair with ACCEPT/DECLINE options
            // Message: It will cost {0} to repair {1}. Do you accept?
            player.Client.Out.SendCustomDialog(LanguageMgr.GetTranslation(player.Client.Account.Language,
                "GameNPC.Blacksmith.RepairCostAccept",
                Money.GetString(RepairCost(item)), item.GetName(0, false)), BlacksmithDialogResponse);
        }
        else
        {
            // Message: Your {0} is already in perfect condition.
            ChatUtil.SendErrorMessage(player, "GameNPC.Blacksmith.NoNeedRepair", item.Name);
        }


        return false;
    }

    #endregion Receive Responses

    #region Repair Responses

    /// <summary>
    ///     Responses that occur when an NPC attempts to repair an item given to them.
    /// </summary>
    /// <param name="player">The entity that originally gave the item to the NPC.</param>
    /// ///
    /// <param name="response">The player's response when prompted to initiate the repair (ACCEPT/DECLINE).</param>
    protected void BlacksmithDialogResponse(GamePlayer player, byte response)
    {
        var itemWeak = player.TempProperties.GetProperty<WeakReference>(REPAIR_ITEM_WEAK, new WeakRef(null));
        player.TempProperties.RemoveProperty(REPAIR_ITEM_WEAK);
        var item = (DbInventoryItem) itemWeak.Target;

        if (response != 0x01)
        {
            // Message: You decline to have your {0} repaired.
            ChatUtil.SendSystemMessage(player, "GameNPC.Blacksmith.AbortRepair", item.Name);

            return;
        }


        if (item == null || item.SlotPosition == (int) eInventorySlot.Ground
                         || item.OwnerID == null || item.OwnerID != player.InternalID)
        {
            // Message: {0} says, "I can't repair that."
            ChatUtil.SendSayMessage(player, "GameNPC.Blacksmith.CantRepairThat", GetName(0, true));

            return;
        }

        var ToRecoverCond = item.MaxCondition - item.Condition;
        long cost = RepairCost(item);

        if (!player.RemoveMoney(cost))
        {
            InventoryLogging.LogInventoryAction(player, this, eInventoryActionType.Merchant, cost);
            // Message: {0} says, "It costs {1} to repair {2}. You don't have that much."
            ChatUtil.SendSayMessage(player, "GameNPC.Blacksmith.NotEnoughMoney",
                GetName(0, true),
                Money.GetString(cost),
                item.GetName(0, false));

            return;
        }

        // Message: You pay {0} {1}.
        ChatUtil.SendSystemMessage(player, "GameNPC.Blacksmith.YouPay", GetName(0, false),
            Money.GetString(cost));

        Repair(item, player);
    }

    #endregion Repair Responses

    #region repair all

    private void AskRepairAll(GamePlayer player)
    {
        List<string> worn = [];
        long cost = 0;

        foreach (DbInventoryItem inventoryItem in player.Inventory.AllItems)
        {
            if (!CanBeRepaired(inventoryItem))
                continue;

            worn.Add(WornEntry(inventoryItem));
            cost += inventoryItem.RepairCost;
        }

        cost = PlayerCraftingRules.SmithCost((long) (cost * (1 + REPAIR_ALL_TAX)));

        if (worn.Count > 0)
        {
            // #1222: the client rounds condition up, so wear under 1% still shows 100%. List what the money is for.
            SayTo(player, eChatLoc.CL_PopupWindow, RepairAllListText(worn));
            player.Client.Out.SendCustomDialog($"It will cost {Money.GetString(cost)} to repair {worn.Count} item{(worn.Count == 1 ? "" : "s")}. Do you accept?", RepairAll);
        }
        else
            SayTo(player, eChatLoc.CL_PopupWindow, "All items are fully repaired already.");
    }

    /// <summary>
    /// #1222: an item's real condition as the smith says it, to one decimal and rounded down, so an item a few points
    /// short of full reads "99.9%" and never "100.0%". The client's own display (ConditionPercent) rounds up, which hides
    /// the first 1% of wear.
    /// </summary>
    public static string ExactCondition(int condition, int maxCondition)
    {
        if (maxCondition <= 0)
            return "0.0%";

        double tenths = Math.Floor(Math.Clamp((double) condition, 0, maxCondition) * 1000 / maxCondition);
        return (tenths / 10).ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>#1222: what the smith says before the cost prompt when handed one worn item.</summary>
    public static string ConditionLine(DbInventoryItem item) =>
        $"Your {item.Name} is at {ExactCondition(item.Condition, item.MaxCondition)} condition.";

    /// <summary>
    /// #1222: one item in the repair-all list, with its real condition. Repair all also covers the vault (the player
    /// inventory loads every slot up to LastVault), so a vault item says so: the player can't see it at the smith.
    /// </summary>
    public static string WornEntry(DbInventoryItem item)
    {
        bool inVault = item.SlotPosition >= (int) eInventorySlot.FirstVault && item.SlotPosition <= (int) eInventorySlot.LastVault;
        string condition = ExactCondition(item.Condition, item.MaxCondition);
        return inVault ? $"{item.Name} ({condition}, in your vault)" : $"{item.Name} ({condition})";
    }

    /// <summary>#1222: the most items the repair-all line names before it says how many more there are.</summary>
    public const int REPAIR_ALL_LIST_MAX = 10;

    /// <summary>#1222: the line before the repair-all prompt, naming each item it will repair and its real condition.</summary>
    public static string RepairAllListText(IReadOnlyList<string> worn)
    {
        string named = string.Join(", ", worn.Take(REPAIR_ALL_LIST_MAX));
        int more = worn.Count - REPAIR_ALL_LIST_MAX;
        return more > 0 ? $"These have some wear on them: {named}, and {more} more." : $"These have some wear on them: {named}.";
    }

    private static bool CanBeRepaired(DbInventoryItem item)
    {
        return item != null && item.Condition < item.MaxCondition && item.Durability > 0;
    }

    private void RepairAll(GamePlayer player, byte response)
    {
        if (response != 0x01)
        {
            player.Out.SendMessage(
                LanguageMgr.GetTranslation(player.Client.Account.Language,
                    "GameNPC.Blacksmith.AbortRepair", "inventory"), eChatType.CT_System,
                eChatLoc.CL_SystemWindow);
            return;
        }

        long cost = 0;

        foreach (DbInventoryItem inventoryItem in player.Inventory.AllItems)
        {
            if (!CanBeRepaired(inventoryItem))
                continue;

            cost += inventoryItem.RepairCost;
        }

        cost = PlayerCraftingRules.SmithCost((long) (cost * (1 + REPAIR_ALL_TAX)));

        if (!player.RemoveMoney(cost))
        {
            SayTo(player, eChatLoc.CL_PopupWindow,
                LanguageMgr.GetTranslation(player.Client.Account.Language,
                    "GameNPC.Blacksmith.NotEnoughMoney", Money.GetString(cost), "everything"));
            return;
        }

        InventoryLogging.LogInventoryAction(player, this, eInventoryActionType.Merchant, cost);

        ChatUtil.SendSystemMessage(player, "GameNPC.Blacksmith.YouPay", GetName(0, false),
            Money.GetString(cost));

        foreach (DbInventoryItem inventoryItem in player.Inventory.AllItems)
            Repair(inventoryItem, player);
    }

    /// <summary>
    /// Crafting 2.0 (WP3), player_upkeep: the smith's price for one item. Classic is the item's own repair cost; light (the
    /// default) half of it, rounded up; free nothing. The 20% "repair all" surcharge is added before the setting applies.
    /// </summary>
    private static long RepairCost(DbInventoryItem item) => PlayerCraftingRules.SmithCost(item.RepairCost);

    private void Repair(DbInventoryItem item, GamePlayer player)
    {
        // player_upkeep (WP1's Repair rule): classic spends durability equal to the condition restored, light and free none.
        if (!GS.Repair.ModifyConditionAndDurability(item))
            return;

        if (item.Durability <= 0)
            ChatUtil.SendSayMessage(player, "GameNPC.Blacksmith.ObjectRatherOld", GetName(0, true), item.GetName(0, false));
        else
            ChatUtil.SendSayMessage(player, "GameNPC.Blacksmith.ItsDone", GetName(0, true), item.GetName(0, false));

        player.Out.SendInventoryItemsUpdate([item]);
    }

    #endregion
}
