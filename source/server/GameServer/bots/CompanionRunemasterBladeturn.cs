using System;

namespace DOL.GS
{
    /// <summary>
    /// #879 / #571 step 4b: a Runemaster companion (or a gamebot in a real player's group) keeps its group's pulsing bladeturn chant up, in a fight too. The ordinary
    /// upkeep runs only out of combat, so a chant that ran out of power mid-fight stayed down until the fight ended, and a
    /// Runemaster specced for it seemed never to use it (issue #879, item 3).
    /// <list type="bullet">
    /// <item>Companions (<see cref="BotWeaponSetPolicy.IsCompanion"/>: <c>/spawn</c> and <c>/raid</c> helpers,
    /// <c>/bot</c> companions and hired companions) and, by owner decision 137B (#571), any bot under the player-group buff
    /// rules (<see cref="BotBuffTargetPolicy.UsesPlayerGroupRules(GameBot)"/>): an autonomous gamebot in a real player's
    /// group too. Autonomous gamebots outside a player's group keep the ordinary upkeep, unchanged.</item>
    /// <item>The hired companion's "Group bladeturn" row (<see cref="CompanionOptions165.KindRunemasterBladeturn"/>):
    /// Automatic keeps a fifth of the power pool back for other spells, Keep up when grouped spends down to three pulses,
    /// Off never casts it (and ends a running one). Every other companion reads Automatic.</item>
    /// <item>Never where a boss eats bladeturns (Legion: <c>EpicEncounterTactics.NoBladeturnHere</c>): a running chant ends
    /// there.</item>
    /// <item>#1051: a Theurgist companion (the Earth line's pulsing group bladeturn) too, companions only, always on
    /// Automatic: it starts the chant only with a third of its power pool to spare (<see cref="TheurgistReservePercent"/>),
    /// ends it when its power falls to a fifth of the pool or one pulse (<see cref="EndsForPower"/>), and leaves it to a
    /// groupmate in reach who already pulses one.</item>
    /// </list>
    /// Pure.
    /// </summary>
    public static class CompanionRunemasterBladeturn
    {
        /// <summary>The "Group bladeturn" row's stored choices.</summary>
        public const int Automatic = 0, KeepUpWhenGrouped = 1, Off = 2;

        /// <summary>The stored key of the "Group bladeturn" row.</summary>
        public const string OptionKey = "runempbt";

        /// <summary>On Automatic the chant leaves this share of the power pool for other spells.</summary>
        public const int AutomaticReservePercent = 20;

        /// <summary>Power for this many pulses stays back on every choice.</summary>
        public const int ReservePulses = 3;

        /// <summary>Within this range of the Runemaster (or the chant's range, if longer) a groupmate counts as covered.</summary>
        public const int MinimumReach = 350;

        /// <summary>After a cast (or a try) the chant is looked at again this much later, at the earliest.</summary>
        public const long MinimumRecheckMilliseconds = 1_750;

        /// <summary>The group pulsing bladeturn: a helpful bladeturn chant on the group.</summary>
        public static bool IsGroupBladeturnPulse(Spell spell) =>
            spell is { SpellType: eSpellType.Bladeturn, Target: eSpellTarget.GROUP, IsPulsing: true, IsHarmful: false };

        /// <summary>
        /// Whether this bot's group chant goes through this rule (and not through the ordinary upkeep): a Runemaster that is
        /// a companion, or that uses the player-group buff rules (#571 owner decision 137B: a gamebot in a real player's
        /// group). Both are kept, so every companion case stays managed as before, a lone one included.
        /// </summary>
        public static bool Manages(bool companion, bool playerGroupRules, eCharacterClass characterClass) =>
            (companion || playerGroupRules) && characterClass == eCharacterClass.Runemaster ||
            companion && characterClass == eCharacterClass.Theurgist;   // #1051: companions only

        /// <summary>#1051: a Theurgist starts the chant only with this share of its power pool left after the cast.</summary>
        public const int TheurgistReservePercent = 33;

        /// <summary>#1051: a Theurgist's running chant ends at or below this share of its power pool (or one pulse).</summary>
        public const int TheurgistEndPercent = 20;

        /// <summary>#1051: whether a Theurgist's running chant ends to save its power (pure). Runemasters keep theirs.</summary>
        public static bool EndsForPower(bool theurgist, int mana, int pulseCost, int maxMana) =>
            theurgist && mana <= Math.Max(pulseCost, maxMana * TheurgistEndPercent / 100);

        /// <summary>Live form of <see cref="Manages(bool, bool, eCharacterClass)"/>.</summary>
        public static bool Manages(GameBot bot) =>
            bot?.CharacterClass != null && Manages(BotWeaponSetPolicy.IsCompanion(bot), BotBuffTargetPolicy.UsesPlayerGroupRules(bot),
                (eCharacterClass)bot.CharacterClass.ID);

        /// <summary>A running chant is ended: the player chose Off, or a boss here eats bladeturns.</summary>
        public static bool ShouldEnd(int choice, bool bossFeeds) => choice == Off || bossFeeds;

        /// <summary>The power the chant leaves for everything else.</summary>
        public static int Reserve(int choice, int pulseCost, int maxMana) =>
            Math.Max(Math.Max(0, pulseCost) * ReservePulses, choice == Automatic ? maxMana * AutomaticReservePercent / 100 : 0);

        /// <summary>The power the chant leaves for everything else; #1051: a Theurgist keeps a third of its pool.</summary>
        public static int Reserve(int choice, int pulseCost, int maxMana, bool theurgist) =>
            theurgist ? Math.Max(Reserve(choice, pulseCost, maxMana), maxMana * TheurgistReservePercent / 100) : Reserve(choice, pulseCost, maxMana);

        /// <summary>
        /// Whether to start the chant now: not chosen Off, none running, a groupmate within reach to cover, no boss that eats
        /// it, the caster free to cast (<paramref name="busy"/>: casting, stunned, silenced, resting, on a route, raising the
        /// dead or on its recheck timer), not on the way somewhere out of a fight (a moving group isn't held for it), and the
        /// cast plus <see cref="Reserve"/> affordable.
        /// </summary>
        public static bool ShouldStart(int choice, bool running, bool groupmateInReach, bool bossFeeds, bool busy, bool fighting,
            bool traveling, int mana, int powerCost, int pulseCost, int maxMana, bool theurgist = false,
            bool groupmatePulsesOne = false) =>
            choice != Off && !running && groupmateInReach && !bossFeeds && !busy && (fighting || !traveling) &&
            !(theurgist && groupmatePulsesOne) &&   // #1051
            mana >= powerCost + Reserve(choice, pulseCost, maxMana, theurgist);

        /// <summary>When to look again after a cast or a try.</summary>
        public static long NextCheck(long now, int castTimeMilliseconds) =>
            now + Math.Max(MinimumRecheckMilliseconds, castTimeMilliseconds + 500L);
    }
}
