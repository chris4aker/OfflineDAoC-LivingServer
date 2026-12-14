using System;
using System.Linq;
using DOL.Database;

namespace DOL.GS
{
    public static class BotStarterInstruments
    {
        public static bool Applies(eCharacterClass characterClass) =>
            characterClass is eCharacterClass.Bard or eCharacterClass.Minstrel;

        public static int ModelFor(eInstrumentType type) => type switch
        {
            eInstrumentType.Drum => 228,
            eInstrumentType.Lute => 227,
            eInstrumentType.Flute => 325,
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };

        /// <summary>
        /// Whether an instrument can play a song that asks for <paramref name="requiredInstrument"/>.
        /// A harp plays every song (#1198), as the server's older instrument rule allowed
        /// (<c>SpellHandler.CheckInstrument</c>); drums, lutes and flutes play their own songs.
        /// </summary>
        public static bool PlaysSong(DbInventoryItem item, int requiredInstrument) =>
            item?.Object_Type == (int)eObjectType.Instrument &&
            (requiredInstrument <= 0 || item.DPS_AF == requiredInstrument || item.DPS_AF == (int)eInstrumentType.Harp);

        /// <summary>
        /// Whether a song twist ends the previous song's pulse: only when the instrument now held can't play it
        /// (a harp keeps playing a drum song when the twist moves to a lute song).
        /// </summary>
        public static bool EndsPreviousSong(DbInventoryItem active, int previousRequirement) =>
            !PlaysSong(active, previousRequirement);

        /// <summary>One of the free training instruments this class makes; any other instrument was bought, looted or given.</summary>
        public static bool IsTraining(DbInventoryItem item) =>
            item?.Id_nb?.StartsWith("bot_starter_instrument_", StringComparison.Ordinal) == true ||
            item?.Creator == nameof(BotStarterInstruments);

        private static bool Carried(DbInventoryItem item) =>
            item.SlotPosition == Slot.RANGED || item.SlotPosition == Slot.TWOHAND ||
            item.SlotPosition >= (int)eInventorySlot.FirstBackpack && item.SlotPosition <= (int)eInventorySlot.LastBackpack;

        public static bool Ensure(GameBot bot)
        {
            if (bot?.Inventory == null || bot.CharacterClass == null ||
                !Applies((eCharacterClass)bot.CharacterClass.ID)) return false;
            // A carried harp plays every song, so no training instrument is needed (#1198).
            if (bot.Inventory.AllItems.Any(item => item.Object_Type == (int)eObjectType.Instrument &&
                    item.DPS_AF == (int)eInstrumentType.Harp && item.Model > 0 && Carried(item)))
                return false;
            bool added = false;
            foreach (eInstrumentType type in new[] { eInstrumentType.Drum, eInstrumentType.Flute, eInstrumentType.Lute })
            {
                if (bot.Inventory.AllItems.Any(item => item.Object_Type == (int)eObjectType.Instrument &&
                    item.DPS_AF == (int)type && item.Model > 0 && Carried(item))) continue;

                eInventorySlot preferred = type == eInstrumentType.Drum ? eInventorySlot.DistanceWeapon : eInventorySlot.TwoHandWeapon;
                eInventorySlot alternate = preferred == eInventorySlot.DistanceWeapon ? eInventorySlot.TwoHandWeapon : eInventorySlot.DistanceWeapon;
                eInventorySlot slot = bot.Inventory.GetItem(preferred) == null ? preferred :
                    bot.Inventory.GetItem(alternate) == null ? alternate :
                    bot.Inventory.FindFirstEmptySlot(eInventorySlot.FirstBackpack, eInventorySlot.LastBackpack);
                if (slot == eInventorySlot.Invalid) continue; // Never overwrite earned loot in a full bag.
                var template = new DbItemUnique(new DbItemTemplate
                {
                    Id_nb = $"bot_starter_instrument_{bot.Realm}_{type}", Name = $"training {type.ToString().ToLowerInvariant()}",
                    Object_Type = (int)eObjectType.Instrument, Item_Type = Slot.TWOHAND,
                    DPS_AF = (int)type, Model = ModelFor(type), Level = 1, LevelRequirement = 1,
                    Realm = (int)bot.Realm, Quality = 100, Condition = 50000, MaxCondition = 50000,
                    Durability = 50000, MaxDurability = 50000, MaxCount = 1,
                    IsPickable = true, IsDropable = false, IsTradable = false,
                });
                var item = GameInventoryItem.Create(template);
                item.Creator = nameof(BotStarterInstruments);
                added |= bot.Inventory.AddItem(slot, item);
            }
            return added;
        }
    }
}
