using DOL.Database;
using DOL.GS.ServerProperties;

namespace DOL.GS
{
    /// <summary>
    /// #569 step 7: which melee set a bot fights with, two-hander or weapon (and shield or off-hand). One rule for the
    /// brain's weapon choice
    /// (BotBrain.SwitchToUsableMeleeWeapon) and the attack start (GameNPC.StartAttack); before it the two used different
    /// "two-handed build" tests, so a staff caster or Friar carrying a one-hander could be switched one way by the brain
    /// and back by the attack start.
    ///
    /// In this order:
    /// 1. a set that is not usable is never chosen (the bot uses only weapons it already carries: nothing is created);
    /// 2. a hired companion keeps the melee set its player readied last in the companion window;
    /// 3. a party's only tank with Guard fights with weapon and shield when it carries a shield it has trained to half
    ///    its level (Prima's group chapter: the defensive Armsman, Warrior, Hero or Thane tanks and guards with a shield;
    ///    with another tank present the offensive one takes the two-hander);
    /// 4. the set it has trained more (both sets stay equipped): with a shield it trained to half its level, the
    ///    two-hander only when its line is trained above both the one-hand line and Shields; where the lines are close
    ///    (owner 92A, #879) a gamebot's two-handed build keeps its two-hander and a companion takes the shield;
    /// 5. its build, as before.
    /// With bot_weapon_set_rules off each call site keeps its old rule.
    ///
    /// Bot types: autonomous gamebots, hired companions and /bot companions alike (rule 2 only for hired companions).
    /// </summary>
    public static class BotWeaponSetPolicy
    {
        public const string PropertyKey = "bot_weapon_set_rules";

        public static bool On => Properties.BOT_WEAPON_SET_RULES;

        /// <summary>The rule before #569 step 7, kept for the switch off.</summary>
        public static bool OldRule(bool twoHandUsable, bool standardUsable, bool twoHandedBuild) =>
            twoHandUsable && (!standardUsable || twoHandedBuild);

        /// <summary>
        /// The two-handed build: the bot's spec template says two-hander, or it is a list caster (a staff), a Friar or a
        /// Valewalker. The same test for both call sites.
        /// </summary>
        public static bool TwoHandedBuild(GameBot bot) =>
            bot?.BotSpec?.Is2H == true ||
            bot?.CharacterClass != null && (bot.CharacterClass.ClassType == eClassType.ListCaster ||
                                            bot.CharacterClass.ID is (int)eCharacterClass.Friar or (int)eCharacterClass.Valewalker);

        /// <summary>The bot's choice: true for the two-handed slot.</summary>
        public static bool PreferTwoHanded(GameBot bot, bool twoHandUsable, bool standardUsable, bool twoHandedBuild)
        {
            if (!twoHandUsable)
                return false;
            if (!standardUsable)
                return true;
            bool hired = bot != null && HiredCompanions165.IsHired(bot);
            return Choose(hired ? bot.PlayerReadiedSlot : null, GuardDuty(bot), TrainedSet(bot, twoHandedBuild), twoHandedBuild);
        }

        /// <summary>
        /// Pure: with both sets usable, the player's readied set (a hired companion), then guard duty, then the set trained
        /// higher, then the build.
        /// </summary>
        public static bool Choose(eActiveWeaponSlot? playerReadied, bool guardDuty, bool? trainedTwoHand, bool twoHandedBuild)
        {
            if (playerReadied is eActiveWeaponSlot readied && readied != eActiveWeaponSlot.Distance)
                return readied == eActiveWeaponSlot.TwoHanded;
            if (guardDuty)
                return false;
            if (trainedTwoHand is bool trained)
                return trained;
            return twoHandedBuild;
        }

        /// <summary>
        /// The set the bot is trained in more: true for the two-hander, false for the right-hand weapon, null with no
        /// opinion (one set missing, a dual-wield set, or the same line trained alike with no trained shield: a Midgard
        /// two-handed and one-handed sword share Sword). #879: a shield in the left hand that the bot trained to half its
        /// level counts for the weapon-and-shield set (<see cref="TrainedSet(int, int, bool, bool, int, int, bool)"/>), so
        /// a tank specced for sword and shield no longer takes the two-hander on equal weapon lines or a two-hand line
        /// trained a little above its one-hander, while a two-handed build (<paramref name="twoHandedBuild"/>, the
        /// template's or era build's declared set) keeps its two-hander where the lines are close. Owner 92A: only an
        /// autonomous gamebot's build does; a companion (<see cref="IsCompanion"/>) follows what it trained.
        /// </summary>
        public static bool? TrainedSet(GameBot bot, bool twoHandedBuild)
        {
            if (bot?.Inventory == null)
                return null;
            DbInventoryItem twoHand = bot.Inventory.GetItem(eInventorySlot.TwoHandWeapon);
            DbInventoryItem rightHand = bot.Inventory.GetItem(eInventorySlot.RightHandWeapon);
            DbInventoryItem leftHand = bot.Inventory.GetItem(eInventorySlot.LeftHandWeapon);
            if (twoHand == null || rightHand == null)
                return null;
            bool shield = leftHand != null && leftHand.Object_Type == (int)eObjectType.Shield;
            return TrainedSet(TrainedSpec(bot, twoHand), TrainedSpec(bot, rightHand), leftHand != null && !shield,
                shield, shield ? bot.GetBaseSpecLevel(Specs.Shields) : 0, bot.Level, twoHandedBuild, IsCompanion(bot));
        }

        /// <summary>
        /// A companion: a /spawn or /raid helper or /bot companion (not a world bot), or a hired companion. Every other bot
        /// is an autonomous gamebot (the same split as the companions' spec lines, #879 91A).
        /// </summary>
        public static bool IsCompanion(GameBot bot) => bot != null && (!bot.IsAutonomousWorldBot || bot.IsHiredCompanion);

        /// <summary>Pure: the trained-set rule on the weapon lines alone (no trained shield).</summary>
        public static bool? TrainedSet(int twoHandSpec, int rightHandSpec, bool dualWieldSet) =>
            dualWieldSet || twoHandSpec == rightHandSpec ? null : twoHandSpec > rightHandSpec;

        /// <summary>
        /// Pure (#879): the trained-set rule with the left hand. With a shield trained to half the bot's level
        /// (<see cref="ShieldTrainedForGuard"/>), the bot is specced for weapon and shield unless its two-hand line is
        /// trained above both the one-hand line and Shields (an Armsman with Polearm 50, Slash 39, Shields 42 keeps
        /// the polearm; one with Polearm 44, Slash 39, Shields 50 takes the shield). A two-handed build keeps its declared
        /// two-hander while its two-hand line is at least its one-hand line and Shields is close to it
        /// (<see cref="ShieldCloseToTwoHand"/>): the era build paladin-chants-shld-2h, Two Handed 39, Slash 31, Shields 42.
        /// Owner 92A (2026-12-01): that is a gamebot's rule. A <paramref name="companion"/> follows what it trained: it
        /// takes the two-hander only when its two-hand line is above its one-hand line and Shields is clearly below the
        /// two-hand line (<see cref="ShieldClearlyBelowTwoHand"/>); with Shields close to it or above it, the shield
        /// (Shields 50 against Two Handed 44, or 42 against 44). Otherwise the weapon lines decide.
        /// </summary>
        public static bool? TrainedSet(int twoHandSpec, int rightHandSpec, bool dualWieldSet, bool shieldInLeftHand,
            int shieldSpec, int level, bool twoHandedBuild = false, bool companion = false)
        {
            if (!dualWieldSet && shieldInLeftHand && ShieldTrainedForGuard(shieldSpec, level))
            {
                if (companion)
                    return twoHandSpec > rightHandSpec && ShieldClearlyBelowTwoHand(shieldSpec, twoHandSpec);
                if (twoHandedBuild && twoHandSpec >= rightHandSpec && ShieldCloseToTwoHand(shieldSpec, twoHandSpec))
                    return true;
                return twoHandSpec > rightHandSpec && twoHandSpec > shieldSpec;
            }
            return TrainedSet(twoHandSpec, rightHandSpec, dualWieldSet);
        }

        /// <summary>
        /// Pure (#879): Shields is close to the two-hand line: at most a fifth above it, plus 2 for the rounding of a
        /// part-trained build. That covers paladin-chants-shld-2h (Shields 42, Two Handed 39) with the era builds' jitter
        /// (2 points moved between lower lines: 44 against 39, or 42 against 37) and at every level on its way to 50.
        /// Where it is close, a two-handed build's declared set decides; Shields 50 against Two Handed 30 is not close.
        /// </summary>
        public static bool ShieldCloseToTwoHand(int shieldSpec, int twoHandSpec) => shieldSpec * 5 <= twoHandSpec * 6 + 10;

        /// <summary>
        /// Pure (#879, owner 92A): Shields is clearly below the two-hand line, more than a tenth below it (42 against 50
        /// is; 42 against 44 and 50 against 44 are not). A companion takes the two-hander only then.
        /// </summary>
        public static bool ShieldClearlyBelowTwoHand(int shieldSpec, int twoHandSpec) => shieldSpec * 10 < twoHandSpec * 9;

        /// <summary>The points the bot trained in the weapon's line (base spec, without item bonuses).</summary>
        private static int TrainedSpec(GameBot bot, DbInventoryItem weapon)
        {
            string line = SkillBase.ObjectTypeToSpec((eObjectType)weapon.Object_Type);
            return string.IsNullOrWhiteSpace(line) ? 0 : bot.GetBaseSpecLevel(line);
        }

        /// <summary>
        /// Pure: a shield is worth guard duty only when the bot trained Shields to at least half its level. A
        /// two-hander Armsman, Paladin, Warrior or Thane is never swapped to a shield it never trained.
        /// </summary>
        public static bool ShieldTrainedForGuard(int shieldSpec, int level) => shieldSpec * 2 >= level;

        /// <summary>Pure: the guard-duty rule on its facts.</summary>
        public static bool GuardDuty(bool grouped, bool tank, bool hasGuard, bool shieldInLeftHand, int shieldSpec, int level,
            bool anotherLivingTank) =>
            grouped && tank && hasGuard && shieldInLeftHand && ShieldTrainedForGuard(shieldSpec, level) && !anotherLivingTank;

        /// <summary>Grouped, a tank class with Guard, a trained shield in the left hand, and no other living tank in the group.</summary>
        public static bool GuardDuty(GameBot bot)
        {
            if (bot?.Group == null || bot.Group.MemberCount < 2 || !BotPartyRoles.IsTank(bot) || !bot.HasAbility(Abilities.Guard) ||
                bot.Inventory?.GetItem(eInventorySlot.LeftHandWeapon) is not DbInventoryItem { Object_Type: (int)eObjectType.Shield })
                return false;
            bool anotherTank = false;
            foreach (GameLiving member in bot.Group.GetMembersInTheGroup())
            {
                if (member == null || member == bot || !member.IsAlive)
                    continue;
                if (member is GameBot other ? BotPartyRoles.IsTank(other) :
                    member is GamePlayer { CharacterClass: not null } player &&
                    BotPartyRoles.For((eCharacterClass)player.CharacterClass.ID) == BotPartyRole.Tank)
                {
                    anotherTank = true;
                    break;
                }
            }
            return GuardDuty(true, true, true, true, bot.GetBaseSpecLevel(Specs.Shields), bot.Level, anotherTank);
        }

        /// <summary>
        /// Pure (anti flip-flop): an archer goes back to its bow from melee only with endurance for
        /// three shots; at the bare cost of one it flipped bow and melee on every shot.
        /// </summary>
        public static bool EnduranceForBow(int endurance, int shotCost, bool onBow) =>
            endurance >= shotCost * (onBow ? 1 : 3);

        /// <summary>
        /// Pure (anti flip-flop): once in melee, a monster has to step this far past melee reach before the bow comes back.
        /// </summary>
        public static int MeleeHold(bool onBow) => onBow ? 0 : 150;
    }
}
