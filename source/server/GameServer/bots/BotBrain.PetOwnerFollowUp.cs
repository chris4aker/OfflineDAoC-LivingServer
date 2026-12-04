using System;
using System.Collections;
using System.Collections.Generic;
using DOL.GS;

namespace DOL.AI.Brain
{
    /// <summary>
    /// #867: after a bot kills an enemy character's pet it goes on to the pet's owner (<see cref="PetOwnerFollowUp"/>).
    /// </summary>
    public partial class BotBrain
    {
        /// <summary>
        /// Moves the aggro of every dead or departed pet in the aggro list onto its living owner, and adds the owner of a
        /// dead pet the bot was still targeting. Run before the aggro list is read, so the owner is the next pick in the
        /// same AI turn. Each pet hands its aggro over once: it leaves the list as it does.
        /// </summary>
        private void FollowGonePetsToOwners()
        {
            // Cheap check first: this runs at every read of the aggro list.
            bool anyGone = Body.TargetObject is GameNPC targetNpc && PetOwnerFollowUp.IsGone(targetNpc);
            if (!anyGone)
                foreach (GameLiving living in AggroList.Keys)
                    if (living is GameNPC npc && PetOwnerFollowUp.IsGone(npc))
                    {
                        anyGone = true;
                        break;
                    }
            if (!anyGone)
                return;
            List<KeyValuePair<GameLiving, long>> held = new(AggroList.Count);
            foreach (KeyValuePair<GameLiving, AggroAmount> pair in AggroList)
                held.Add(new(pair.Key, pair.Value.Base));
            List<PetOwnerFollowUp.Handover> handovers = PetOwnerFollowUp.Plan(held, Body.TargetObject as GameLiving,
                PetOwnerFollowUp.IsGone, MayFinishPetOwner);
            if (handovers.Count == 0)
                return;
            bool removed = false;
            foreach (PetOwnerFollowUp.Handover handover in handovers)
            {
                AddToAggroList(handover.Owner, handover.Aggro);
                removed |= AggroList.TryRemove(handover.Pet, out _);
            }
            if (removed)
                lock (((ICollection)OrderedAggroList).SyncRoot)
                    OrderedAggroList.RemoveAll(entry => !AggroList.ContainsKey(entry.Item1));
        }

        /// <summary>The owner is alive, here, within the aggro list's reach and attackable by this bot (a safe area or a
        /// friendly realm says no through the server rules).</summary>
        private bool MayFinishPetOwner(GameLiving owner) =>
            owner != Body && owner.IsAlive && owner.ObjectState == GameObject.eObjectState.Active &&
            owner.CurrentRegion == Body.CurrentRegion && Body.IsWithinRadius(owner, MAX_AGGRO_LIST_DISTANCE) &&
            !IsUntargetableForMe(owner) && GameServer.ServerRules.IsAllowedToAttack(Body, owner, true);
    }

    /// <summary>
    /// #867 (FarmVibes, 2026-11-30): bots killed a Necromancer's pet and then left the Necromancer standing at 1 HP until a
    /// real player hit it. A group defending a member only takes the pet (the attacker) into its aggro list, and the shade
    /// could not be hit while the pet lived, so when the pet died the bots had nothing left to fight. Upstream monsters
    /// (StandardMobBrain) put a pet's owner on their list when the pet attacks; bots now do the equivalent at the moment
    /// it matters: a pet that died or left hands its aggro to its owner, a character (player or bot). The same holds for
    /// every pet class (Bonedancer, Spiritmaster, Theurgist, Enchanter, Animist, Cabalist, Druid, charmers). A monster's
    /// own summoned adds are left alone, so PvE encounters are unchanged.
    /// </summary>
    public static class PetOwnerFollowUp
    {
        public readonly record struct Handover(GameNPC Pet, GameLiving Owner, long Aggro);

        /// <summary>Aggro given to the owner of a dead pet the bot only had as its target (leader focus, a party's kill
        /// target): enough to keep the bot in the fight with nothing else on its list.</summary>
        public const long TargetOnlyAggro = 1;

        /// <summary>The pet died or left the world.</summary>
        public static bool IsGone(GameNPC pet) =>
            pet != null && (!pet.IsAlive || pet.ObjectState != GameObject.eObjectState.Active);

        /// <summary>A character the bots fight in person: a player or a bot, never a monster.</summary>
        public static bool IsCharacter(GameLiving living) => living is GamePlayer or GameBot;

        /// <summary>
        /// The living to go after once <paramref name="pet"/> is gone: its owner, or for a sub-pet whose commander is gone
        /// too, the commander's owner. Null when the pet isn't a pet, is a bot, or its line of owners ends in a monster.
        /// </summary>
        public static GameLiving OwnerOf(GameNPC pet, Func<GameNPC, bool> isGone)
        {
            if (pet == null || pet is GameBot || pet.Brain is not IControlledBrain brain)
                return null;
            GameLiving owner = brain.Owner;
            // A Bonedancer's sub-pet goes to its commander while the commander lives, to the Bonedancer once it doesn't.
            for (int depth = 0; depth < 4 && owner is GameNPC ownerPet && owner is not GameBot &&
                 ownerPet.Brain is IControlledBrain ownerBrain && isGone(ownerPet); depth++)
                owner = ownerBrain.Owner;
            GameLiving top = owner;
            for (int depth = 0; depth < 4 && top is GameNPC topPet && top is not GameBot &&
                 topPet.Brain is IControlledBrain topBrain; depth++)
                top = topBrain.Owner;
            return owner != null && IsCharacter(top) ? owner : null;
        }

        /// <summary>
        /// The handovers for one AI turn: every gone pet in <paramref name="aggro"/> whose owner the bot may finish gives
        /// the owner its aggro (at least 1); a gone pet that is only the bot's <paramref name="target"/> adds its owner,
        /// unless the owner is already on the list.
        /// </summary>
        public static List<Handover> Plan(IReadOnlyList<KeyValuePair<GameLiving, long>> aggro, GameLiving target,
            Func<GameNPC, bool> isGone, Func<GameLiving, bool> mayFinish)
        {
            List<Handover> handovers = [];
            HashSet<GameLiving> listed = [];
            foreach (KeyValuePair<GameLiving, long> pair in aggro)
                listed.Add(pair.Key);
            foreach (KeyValuePair<GameLiving, long> pair in aggro)
                if (pair.Key is GameNPC pet && isGone(pet) && OwnerOf(pet, isGone) is { } owner && mayFinish(owner))
                    handovers.Add(new(pet, owner, Math.Max(1, pair.Value)));
            if (target is GameNPC targetPet && !listed.Contains(targetPet) && isGone(targetPet) &&
                OwnerOf(targetPet, isGone) is { } targetOwner && !listed.Contains(targetOwner) &&
                !handovers.Exists(h => h.Owner == targetOwner) && mayFinish(targetOwner))
                handovers.Add(new(targetPet, targetOwner, TargetOnlyAggro));
            return handovers;
        }
    }
}
