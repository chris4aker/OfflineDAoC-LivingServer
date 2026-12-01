using System.Linq;
using DOL.GS.Keeps;

namespace DOL.GS
{
    /// <summary>
    /// #921 step 2: crowd control on enemy keep guards while the group is on a closed door. Autonomous gamebot groups and
    /// companions in a group; players are unchanged. While a member of the bot's group hits a closed enemy keep door (melee,
    /// spells, or crewing a ram on it), add control (mez, stun; Bard mez; Shaman root) also takes enemy-realm keep guards
    /// that are attacking the group, never the lord and never a guard of the bot's own realm. The server's immunity
    /// (ImmunityEffectSpellHandler: guards get the RvR immunity after a mez, stun or root) is respected by the same checks
    /// add control uses for monsters. A mezzed guard is left alone by the group's bots and their pets (melee, spells and
    /// area spells: the server rules' BotPvpCrowdControl.Protected) while the door fight holds, so the mez isn't broken at
    /// once. Outside door fights nothing changes. Guards, lords and doors keep every value they had.
    /// Period: reference.md 3.3, the RvR crowd-control immunity applied to players and realm guards (Jan 2002); 3.3 and 7,
    /// any damage breaks a mez and breaking your own mez was a mocked mistake.
    /// </summary>
    public static class KeepDoorGuardControl
    {
        /// <summary>A groupmate this far from the bot can still be on the same door (a keep gate and its yard).</summary>
        public const int DoorFightRadius = 3_000;

        /// <summary>
        /// Pure: the door being hit makes a door fight: it is an enemy keep door that can be attacked, closed and standing,
        /// and a groupmate is hitting it (attacking or casting at it) or crewing a ram aimed at it.
        /// </summary>
        public static bool DoorFightHolds(bool enemyDoor, bool attackable, bool closed, bool standing, bool hitting, bool crewsRam) =>
            enemyDoor && attackable && closed && standing && (hitting || crewsRam);

        /// <summary>
        /// Pure: add control may take this NPC. A realm-less NPC (a monster, or a neutral battleground keep's guard) as
        /// before; otherwise only an enemy-realm keep guard that is not the lord, and only during a door fight.
        /// </summary>
        public static bool AddEligible(bool realmless, bool keepGuard, bool lord, bool enemyRealm, bool doorFight) =>
            realmless || doorFight && keepGuard && !lord && enemyRealm;

        /// <summary>
        /// Pure: a mezzed enemy keep guard (not the lord) is not hit by a bot or its pet while the bot's group is on the door,
        /// unless the bot's player is attacking that guard himself (his choice stands, as for mezzed players).
        /// </summary>
        public static bool MezzedGuardHeld(bool keepGuard, bool lord, bool enemyRealm, bool mezzed, bool attackerIsBot,
            bool playerAttacksIt, bool doorFight) =>
            keepGuard && !lord && enemyRealm && mezzed && attackerIsBot && !playerAttacksIt && doorFight;

        /// <summary>Add control's filter for <paramref name="npc"/>, seen from <paramref name="bot"/>.</summary>
        public static bool AddEligible(GameLiving bot, GameNPC npc, bool doorFight) =>
            npc != null && bot != null &&
            AddEligible(npc.Realm == eRealm.None, npc is GameKeepGuard, npc is GuardLord, npc.Realm != bot.Realm, doorFight);

        /// <summary>A member of <paramref name="bot"/>'s group (the bot included) is on a closed enemy keep door nearby.</summary>
        public static bool InDoorFight(GameLiving bot)
        {
            Group group = bot?.Group;
            if (group == null || !bot.IsAlive)
                return false;
            foreach (GameLiving member in group.GetMembersInTheGroup())
                if (OnDoor(bot, member) != null)
                    return true;
            return false;
        }

        /// <summary>The closed enemy keep door <paramref name="member"/> is on, or null.</summary>
        public static GameKeepDoor OnDoor(GameLiving bot, GameLiving member)
        {
            if (member is not { IsAlive: true } || member.CurrentRegion != bot.CurrentRegion ||
                member.TargetObject is not GameKeepDoor door || !bot.IsWithinRadius(door, DoorFightRadius))
                return null;
            bool crewsRam = member is GamePlayer player
                ? player.SiegeWeapon is GameSiegeRam { IsAlive: true }
                : member is GameBot gameBot && AutonomousSiegeOwnership.All(gameBot).Any(weapon => weapon is GameSiegeRam);
            bool enemyDoor = door.Realm != member.Realm && door.Realm != eRealm.None;
            return DoorFightHolds(enemyDoor, door.IsAttackableDoor, door.State == eDoorState.Closed,
                door.IsAlive && door.Health > 0, member.IsAttacking || member.IsCasting, crewsRam) ? door : null;
        }

        /// <summary>
        /// The server rules' check (BotPvpCrowdControl.Protected): <paramref name="attacker"/> (a bot or a bot's pet) leaves
        /// the mezzed keep guard <paramref name="guard"/> alone while its group is on the door.
        /// </summary>
        public static bool Held(GameLiving attacker, GameKeepGuard guard)
        {
            if (guard == null || attacker == null || !guard.IsMezzed || guard is GuardLord)
                return false;
            GameBot bot = attacker as GameBot;
            if (bot == null && attacker is GameNPC { Brain: DOL.AI.Brain.IControlledBrain pet })
                bot = pet.GetLivingOwner() as GameBot;
            if (bot == null)
                return false;
            bool playerAttacksIt = bot.Owner is GamePlayer owner && owner.IsAttacking && owner.TargetObject == guard;
            return MezzedGuardHeld(true, false, guard.Realm != bot.Realm && guard.Realm != eRealm.None, true, true,
                playerAttacksIt, InDoorFight(bot));
        }
    }
}
