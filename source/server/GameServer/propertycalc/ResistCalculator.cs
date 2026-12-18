using System;

namespace DOL.GS.PropertyCalc
{
    [PropertyCalculator(eProperty.Resist_Natural)]
    [PropertyCalculator(eProperty.Resist_First, eProperty.Resist_Last)]
    public class ResistCalculator : PropertyCalculator
    {
        public ResistCalculator() { }

        public override int CalcValue(GameLiving living, eProperty property)
        {
            return CalcValueInternal(living, property, false);
        }

        public override int CalcValueBase(GameLiving living, eProperty property)
        {
            return CalcValueInternal(living, property, true);
        }

        private int CalcValueInternal(GameLiving living, eProperty property, bool forCrowdControlDuration)
        {
            // Necromancer pets receive resistances from Avoidance of Magic and other active RAs.
            GameLiving livingToCheck;

            if (living is NecromancerPet necroPet && necroPet.Owner is GamePlayer or IGamePlayer)
                livingToCheck = necroPet.Owner;
            else
                livingToCheck = living;

            int itemBonus = CalcValueFromItems(living, property);
            int abilityBonus = livingToCheck.AbilityBonus[property]; // Applied as secondary resists.

            // Ability bonuses are taken into account for crowd control duration unless they're put in `OtherBonus`.
            if (!forCrowdControlDuration)
                abilityBonus += livingToCheck.OtherBonus[property];

            int racialBonus = SkillBase.GetRaceResist(living.Race, (eResist) property);
            int buffBonus = CalcValueFromBuffs(living, property);

            int result = itemBonus + buffBonus; // Primary resists.
            result += (int) ((1 - result * 0.01) * abilityBonus); // Secondary resists.

            // Treat NPC resists from constitution buffs as another layer of resists for now.
            // Only magical resists, and not for crowd control duration (OpenDAoC-Core 58bc5cdff, 738f82fa1; owner's
            // decision on #506). Players never had this layer; GameNPCs, gamebots included, keep it for magic damage.
            if (AddsConstitutionResistLayer(living is GameNPC, property, forCrowdControlDuration))
            {
                double resistanceFromConstitution = StatCalculator.CalculateBuffContributionToAbsorbOrResist(living, eProperty.Constitution) / 8 * 100;
                result += (int) ((1 - result * 0.01) * resistanceFromConstitution);
            }

            // http://www.postcount.net/forum/showthread.php?192979-Primary-Secondary-and-Tertiary-resist-graphs-plus-racial-resist-oddities
            result += racialBonus;
            return Math.Min(result, HardCap);
        }

        public static bool AddsConstitutionResistLayer(bool isNpc, eProperty property, bool forCrowdControlDuration) =>
            isNpc && !forCrowdControlDuration && property is eProperty.Resist_Heat or eProperty.Resist_Cold or eProperty.Resist_Matter or
                eProperty.Resist_Energy or eProperty.Resist_Spirit or eProperty.Resist_Body;

        /// <summary>
        /// Calculate modified resists from buffs and debuffs.
        /// </summary>
        public override int CalcValueFromBuffs(GameLiving living, eProperty property)
        {
            GameLiving livingToCheck;

            if (living is NecromancerPet necroPet && necroPet.Owner is GamePlayer or IGamePlayer)
                livingToCheck = necroPet.Owner;
            else
                livingToCheck = living;

            int buff = living.BaseBuffBonusCategory[property] + living.SpecBuffBonusCategory[property];
            // A bot-owned servant has the same cap as a player-owned servant.
            // Do not change ordinary NPC or other bot-class calculations here.
            bool playerOwnedServant = living is NecromancerPet { Owner: GamePlayer or IGamePlayer };
            buff = UsesNpcResistRules(livingToCheck) && !playerOwnedServant ? buff : Math.Min(buff, BuffBonusCap);
            int debuff = Math.Abs(living.DebuffCategory[property]) + Math.Abs(living.SpecDebuffCategory[property]);
            buff -= debuff;

            if (buff < 0 && living is GamePlayer)
                buff /= 2;

            return buff;
        }

        /// <summary>
        /// Calculate modified resists from items only.
        /// </summary>
        public override int CalcValueFromItems(GameLiving living, eProperty property)
        {
            // Necromancer pets receive resistances from their owner's items.
            GameLiving livingToCheck;

            if (living is NecromancerPet necroPet && necroPet.Owner is GamePlayer or IGamePlayer)
                livingToCheck = necroPet.Owner;
            else
                livingToCheck = living;

            if (UsesNpcResistRules(livingToCheck) && living is not NecromancerPet { Owner: GamePlayer or IGamePlayer })
                return 0;

            int itemBonus = livingToCheck.ItemBonus[property];

            // Item bonus cap and cap increase from Mythirians.
            int itemBonusCap = ItemBonusCap(livingToCheck.Level);
            int itemBonusCapIncrease = GetItemBonusCapIncrease(livingToCheck, property);

            return Math.Min(itemBonus, itemBonusCap + itemBonusCapIncrease);
        }

        /// <summary>
        /// A monster's resist rules: no resists from items and no player cap on resist buffs. A gamebot or companion
        /// (IGamePlayer) is a GameNPC but wears a player's gear, so it takes the player's rules (#1176: a level 50 bot's
        /// 26% from armour counted as 0). The constitution layer is a separate decision (#506) and keeps reading GameNPC.
        /// </summary>
        public static bool UsesNpcResistRules(GameLiving living) => living is GameNPC && living is not IGamePlayer;

        /// <summary>The most resist a living of this level takes from its items (before any cap increase): half the level plus one,
        /// 26 at level 50. The one definition; the Epic Special Forces' reference gear reads it (<see cref="RaidReferenceGear"/>).</summary>
        public static int ItemBonusCap(int level) => level / 2 + 1;

        /// <summary>
        /// Returns the resist cap increase for the given living and the given
        /// resist type. It is hardcapped at 5% for the time being.
        /// </summary>
        public static int GetItemBonusCapIncrease(GameLiving living, eProperty property)
        {
            if (living == null)
                return 0;

            return Math.Min(living.ItemBonus[eProperty.ResCapBonus_First - eProperty.Resist_First + property], 5);
        }

        /// <summary>
        /// Cap for player cast resist buffs.
        /// </summary>
        public static int BuffBonusCap => 24;

        /// <summary>
        /// Hard cap for resists.
        /// </summary>
        public static int HardCap => 70;
    }
}
