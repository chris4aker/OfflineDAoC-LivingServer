using System;
using System.Collections.Generic;
using System.Linq;
using DOL.GS.Keeps;

namespace DOL.GS
{
    /// <summary>
    /// #921 step 2: crowd control on enemy keep guards while the group is on a closed door. Autonomous gamebot groups and
    /// companions in a group; players are unchanged. While a member of the bot's group hits a closed enemy keep door (melee,
    /// spells, or crewing a ram on it), add control (mez, stun; Bard mez; Shaman root) also takes enemy-realm keep guards
    /// that are attacking the group, never the lord and never a guard of the bot's own realm.
    /// Immunity: the server gives keep guards the monster rule (PvpRules.ImmunityTypeFor: a 60 s NPC mez or stun immunity
    /// counted from when the effect starts, and none after a root). That is short of the period rule, so these bots also
    /// keep the period rule themselves: a guard is not mezzed, stunned or rooted by them while one of the three is on it,
    /// nor until 60 s after the last one wore off (<see cref="ControlEndTimes"/>; any caster's effect counts). The server's
    /// own immunity is unchanged and still checked. A mezzed guard is left alone by the group's bots and their pets (melee,
    /// spells and area spells: the server rules' BotPvpCrowdControl.Protected) while the door fight holds, so the mez isn't
    /// broken at once. Outside door fights nothing changes. Guards, lords and doors keep every value they had.
    /// Period: reference.md 3.3 and the table in 8, a player or realm guard cannot be mezzed, stunned or rooted again until
    /// about 60 s after the last one wore off, RvR and guards only (Jan 2002); 3.3 and 7, any damage breaks a mez and
    /// breaking your own mez was a mocked mistake.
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

        /// <summary>The period crowd-control immunity: about 60 s after the last mez, stun or root wore off.</summary>
        public const long PeriodImmunityMilliseconds = 60_000;

        /// <summary>
        /// Pure: add control may take this NPC. A realm-less NPC (a monster, or a neutral battleground keep's guard) as
        /// before; otherwise only an enemy-realm keep guard that is not the lord, only during a door fight, and only when the
        /// period immunity allows it (<paramref name="periodImmune"/>: controlled now, or under 60 s since it wore off).
        /// </summary>
        public static bool AddEligible(bool realmless, bool keepGuard, bool lord, bool enemyRealm, bool doorFight,
            bool periodImmune) =>
            realmless || doorFight && keepGuard && !lord && enemyRealm && !periodImmune;

        /// <summary>Pure: under the period immunity <paramref name="endedAt"/> (when the last control wore off) still holds.</summary>
        public static bool PeriodImmune(long now, long endedAt) => now - endedAt < PeriodImmunityMilliseconds;

        /// <summary>Pure: an effect of this kind ending starts the period immunity: a mez, a stun, or a root (speed 99%+).</summary>
        public static bool EndsControl(eEffect type, double spellValue) =>
            type is eEffect.Mez or eEffect.Stun || type == eEffect.MovementSpeedDebuff && spellValue >= 99;

        /// <summary>
        /// When each enemy keep guard's last mez, stun or root wore off. Bounded: an entry goes once its 60 s pass (on a
        /// read, or on a prune), or when its guard is no longer alive; past <see cref="Capacity"/> the oldest go first.
        /// </summary>
        public sealed class ControlEndTimes
        {
            public const int Capacity = 512;
            /// <summary>A prune runs on a write once the table holds this many.</summary>
            public const int PruneFrom = 64;
            private readonly Dictionary<GameLiving, long> _endedAt = new();
            private readonly object _gate = new();
            private readonly Func<GameLiving, bool> _alive;

            public ControlEndTimes(Func<GameLiving, bool> alive = null) => _alive = alive ?? (living => living.IsAlive);

            public int Count { get { lock (_gate) return _endedAt.Count; } }

            public void NoteEnded(GameLiving guard, long now)
            {
                if (guard == null)
                    return;
                lock (_gate)
                {
                    if (_endedAt.Count >= PruneFrom)
                        PruneLocked(now);
                    if (_endedAt.Count >= Capacity && !_endedAt.ContainsKey(guard))
                        _endedAt.Remove(_endedAt.OrderBy(pair => pair.Value).First().Key);
                    _endedAt[guard] = now;
                }
            }

            /// <summary>The guard's last control wore off under 60 s ago.</summary>
            public bool Immune(GameLiving guard, long now)
            {
                if (guard == null)
                    return false;
                lock (_gate)
                {
                    if (!_endedAt.TryGetValue(guard, out long endedAt))
                        return false;
                    if (PeriodImmune(now, endedAt))
                        return true;
                    _endedAt.Remove(guard);
                    return false;
                }
            }

            public void Prune(long now)
            {
                lock (_gate)
                    PruneLocked(now);
            }

            private void PruneLocked(long now)
            {
                foreach (GameLiving guard in _endedAt.Where(pair => !PeriodImmune(now, pair.Value) || !_alive(pair.Key))
                             .Select(pair => pair.Key).ToArray())
                    _endedAt.Remove(guard);
            }
        }

        /// <summary>The live table, written when an effect ends (EffectListComponent) and read by the three add-control paths.</summary>
        public static readonly ControlEndTimes Guards = new();

        /// <summary>
        /// Called when any effect ends for good (EffectListComponent, beside the server's own immunity): an enemy-realm keep
        /// guard's mez, stun or root starts its period timer. Records only; it changes no immunity.
        /// </summary>
        public static void NoteEffectEnded(ECSGameEffect effect)
        {
            if (effect?.Owner is not GameKeepGuard guard || guard.Realm == eRealm.None)
                return;
            double value = effect is ECSGameSpellEffect spellEffect ? spellEffect.SpellHandler?.Spell?.Value ?? 0 : 0;
            if (EndsControl(effect.EffectType, value))
                Guards.NoteEnded(guard, GameLoop.GameLoopTime);
        }

        /// <summary>A mez, stun or root is on <paramref name="npc"/> now.</summary>
        private static bool ControlledNow(GameNPC npc) =>
            npc.IsMezzed || npc.IsStunned ||
            npc.effectListComponent != null &&
            EffectListService.GetEffectOnTarget(npc, eEffect.MovementSpeedDebuff) is ECSGameSpellEffect { SpellHandler.Spell.Value: >= 99 };

        /// <summary>
        /// Pure: a mezzed enemy keep guard (not the lord) is not hit by a bot or its pet while the bot's group is on the door,
        /// unless the bot's player is attacking that guard himself (his choice stands, as for mezzed players).
        /// </summary>
        public static bool MezzedGuardHeld(bool keepGuard, bool lord, bool enemyRealm, bool mezzed, bool attackerIsBot,
            bool playerAttacksIt, bool doorFight) =>
            keepGuard && !lord && enemyRealm && mezzed && attackerIsBot && !playerAttacksIt && doorFight;

        /// <summary>
        /// Add control's filter for <paramref name="npc"/>, seen from <paramref name="bot"/> (add control, Bard mez and Shaman
        /// root all call this). The period immunity is read only for an enemy keep guard in a door fight.
        /// </summary>
        public static bool AddEligible(GameLiving bot, GameNPC npc, bool doorFight, long now) =>
            AddEligible(bot, npc, doorFight, now, Guards);

        public static bool AddEligible(GameLiving bot, GameNPC npc, bool doorFight, long now, ControlEndTimes times)
        {
            if (npc == null || bot == null)
                return false;
            bool realmless = npc.Realm == eRealm.None;
            bool keepGuard = npc is GameKeepGuard;
            bool periodImmune = !realmless && doorFight && keepGuard && (ControlledNow(npc) || times.Immune(npc, now));
            return AddEligible(realmless, keepGuard, npc is GuardLord, npc.Realm != bot.Realm, doorFight, periodImmune);
        }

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
        public static bool Held(GameLiving attacker, GameKeepGuard guard) => Held(attacker, guard, InDoorFight);

        /// <summary>As above, with the door-fight check given (tests).</summary>
        public static bool Held(GameLiving attacker, GameKeepGuard guard, Func<GameLiving, bool> inDoorFight)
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
                playerAttacksIt, inDoorFight(bot));
        }
    }
}
