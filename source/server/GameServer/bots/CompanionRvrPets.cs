using System;
using DOL.AI.Brain;

namespace DOL.GS
{
    /// <summary>What an enemy is for the pet rules of #664 step 3b.</summary>
    public enum CompanionPetKind
    {
        /// <summary>Not a pet: a person (an enemy gamebot), or anything else.</summary>
        NotPet,
        /// <summary>A Necromancer's servant: the necro's body (the shade can't be attacked), so the group kills it.</summary>
        Necromancer,
        /// <summary>Any other class's pet (Theurgist, Animist, Bonedancer, Enchanter, Cabalist, Spiritmaster, Hunter, Druid...).</summary>
        Other,
    }

    /// <summary>Where the group's focus goes when an enemy hits one of the player's group (#664 step 3b).</summary>
    public enum CompanionPetThreatFocus
    {
        /// <summary>On the enemy that hit (a person, or a Necromancer's pet): as before 3b.</summary>
        Threat,
        /// <summary>On the pet's owner: he is in sight within the bound from the player.</summary>
        Owner,
        /// <summary>No focus from this hit: the group stays on its pick (the hit bot and the peeling tank fight the pet).</summary>
        None,
    }

    /// <summary>
    /// #664 step 3b: enemy pets, class by class, as in the period (owner decision 126C, recorded on #664 2026-12-01 12:40Z:
    /// "The group kills a Necromancer's pet (the pet is the necro's body). For every other pet class (Theurgist, Animist,
    /// Bonedancer, Enchanter, Cabalist, Spiritmaster, Hunter and the like), only the bot being hit and the tank's peel fight
    /// the pet. The group's focus goes to the pet's owner when he's in sight within the bound; otherwise it stays on its
    /// pick.").
    ///
    /// Applies where the group pick applies (CompanionRvrEngage.Applies: bot_companion_rvr_engage and a #663 place) to the
    /// player's whole group. Autonomous gamebots outside a player's group, PvE and the switch off are unchanged.
    /// Pure rules first; the world read below. Tests only until seen in a PC log.
    /// </summary>
    public static class CompanionRvrPets
    {
        /// <summary>The kind of an enemy: a pet of a Necromancer (its servant, or any pet whose owner is a Necromancer), another
        /// pet, or not a pet. Pure.</summary>
        public static CompanionPetKind Kind(bool isPet, bool necromancerServant, bool necromancerOwner) =>
            !isPet ? CompanionPetKind.NotPet :
            necromancerServant || necromancerOwner ? CompanionPetKind.Necromancer : CompanionPetKind.Other;

        /// <summary>The group as a whole may take it as its focus or its own pick (everything but another class's pet). Pure.</summary>
        public static bool GroupTakes(CompanionPetKind kind) => kind != CompanionPetKind.Other;

        /// <summary>
        /// A bot of the player's group may fight <paramref name="kind"/>: anything but another class's pet; such a pet only when
        /// it is hitting the bot (or the bot's pet), the bot is the tank peeling it, or the player himself is attacking it or
        /// ordered it attacked (the player is the group's main assist, #571 / #667). Pure.
        /// </summary>
        public static bool MayFight(CompanionPetKind kind, bool hitsMe, bool peeling, bool playersTarget) =>
            kind != CompanionPetKind.Other || hitsMe || peeling || playersTarget;

        /// <summary>
        /// Where the group's focus goes for an enemy that hit one of the group: the enemy itself unless it is another class's
        /// pet; for such a pet its owner when the group sees him (<paramref name="ownerSeen"/>) within <paramref name="bound"/>
        /// of the player, else no focus from it. Pure.
        /// </summary>
        /// <param name="mayGoFor">The owner is not in a safe or bind area and not under the cover of guards hostile to the
        /// player (CompanionRvrEngage.MayOpenOn, as the group's own pick: the guards would join). False: no focus from it.</param>
        /// <param name="held">The group's focus is already on this owner (a short hold, CompanionPvpEngagement.PetOwners): he is
        /// kept while out of sight, so the focus does not flip each time he steps behind cover.</param>
        public static CompanionPetThreatFocus ForThreat(CompanionPetKind kind, bool ownerSeen, int ownerFromPlayer, int bound,
            bool mayGoFor = true, bool held = false) =>
            kind != CompanionPetKind.Other ? CompanionPetThreatFocus.Threat :
            (ownerSeen || held) && ownerFromPlayer <= bound && mayGoFor ? CompanionPetThreatFocus.Owner : CompanionPetThreatFocus.None;

        /// <summary>The kill-order role of an enemy for the group pick: a Necromancer's pet is the necro (his class's role, a
        /// caster); another pet is a pet; a person his own role. Pure.</summary>
        public static RvrRole PickRole(CompanionPetKind kind, RvrRole ownerRole) =>
            kind == CompanionPetKind.Other ? RvrRole.Pet : ownerRole;

        // ---- the world read ------------------------------------------------------------------------------------------------

        /// <summary>
        /// The gamebot that owns <paramref name="target"/>, a pet, or null (not a pet, or not a gamebot's). First
        /// CompanionPvpEngagement.Character (registered pets, Bonedancer subpets, charmed pets); then, for the pets that are never
        /// registered with their owner (a Theurgist's pets, an Animist's fire-and-forget turrets, bombers and ambushers: their
        /// summon handlers leave the owner's ControlledBrain alone), the pet brain's owner. Local to the pet rules: Character and
        /// Enemy stay as they are for everything else.
        /// </summary>
        public static GameBot PetOwner(GameLiving target)
        {
            if (target == null) return null;
            GameLiving registered = CompanionPvpEngagement.Character(target);
            if (registered != null) return registered != target ? registered as GameBot : null;
            return null; // MUTATION
            GameLiving actor = target;
            for (int depth = 0; depth < 4 && actor is GameNPC { Brain: IControlledBrain brain }; depth++)
            {
                GameLiving next = brain.Owner;
                if (next == null || next == actor) return null;
                if (next is GameBot bot) return bot;
                actor = next;
            }
            return null;
        }

        /// <summary><paramref name="target"/> is a pet of an enemy-realm gamebot of <paramref name="leader"/> (<see cref="PetOwner"/>).</summary>
        public static bool EnemyPet(GamePlayer leader, GameLiving target) =>
            leader != null && PetOwner(target) is GameBot owner && owner.Realm != eRealm.None && owner.Realm != leader.Realm;

        /// <summary>
        /// An enemy-realm gamebot's pet that CompanionPvpEngagement.Enemy does not see (never registered with its owner: a
        /// Theurgist's pets, an Animist's turrets, bombers, ambushers), alive in the player's region.
        /// </summary>
        public static bool UnregisteredEnemyPet(GamePlayer leader, GameLiving target) =>
            target != null && target.IsAlive && target.ObjectState == GameObject.eObjectState.Active &&
            leader != null && target.CurrentRegionID == leader.CurrentRegionID &&
            CompanionPvpEngagement.Character(target) == null && EnemyPet(leader, target);

        /// <summary>The kind of <paramref name="target"/>: a pet when <see cref="PetOwner"/> finds its owner gamebot.</summary>
        public static CompanionPetKind Kind(GameLiving target)
        {
            GameBot owner = PetOwner(target);
            if (owner == null) return CompanionPetKind.NotPet;
            bool servant = target is NecromancerPet || (target as GameNPC)?.Brain is NecromancerPetBrain;
            bool necroOwner = owner.CharacterClass?.ID == (int)eCharacterClass.Necromancer;
            return Kind(true, servant, necroOwner);
        }

        /// <summary>The bot whose peel is choosing its target on this thread (BotBrain.TryCompanionRvrProtectionTarget): it may
        /// weigh a pet that hits a groupmate.</summary>
        [ThreadStatic] private static GameBot _choosingPeel;

        /// <summary>Marks <paramref name="bot"/> as choosing its peel on this thread until the returned scope ends.</summary>
        internal static PeelScope ChoosingPeel(GameBot bot)
        {
            GameBot previous = _choosingPeel;
            _choosingPeel = bot;
            return new PeelScope(previous);
        }

        internal readonly struct PeelScope : IDisposable
        {
            private readonly GameBot _previous;
            public PeelScope(GameBot previous) => _previous = previous;
            public void Dispose() => _choosingPeel = _previous;
        }

        /// <summary><paramref name="bot"/> is the tank peeling <paramref name="pet"/> off a groupmate (step 3a's peel chose it),
        /// or is choosing its peel now.</summary>
        public static bool Peels(GameBot bot, GameLiving pet) =>
            bot != null && (_choosingPeel == bot || bot.Brain is BotBrain brain && brain.CompanionPeelAttacker == pet);

        /// <summary>
        /// The group's focus for <paramref name="threat"/>, an enemy that hit one of the player's group: the enemy itself, the
        /// owner of another class's pet when the group sees him within the bound (<paramref name="defensive"/>: the player's
        /// /defensive) and he is not in a safe area or under hostile guards, or null. "Sees": noticed in the group's last look
        /// (CompanionRvrEngage.Knows), or in line of sight of the player and not stealthed; an owner the group is already on
        /// (<paramref name="held"/>) is kept out of sight.
        /// </summary>
        public static GameLiving FocusFor(GamePlayer leader, GameLiving threat, bool defensive, Func<GameLiving, bool> held = null) =>
            FocusFor(leader, threat, defensive, held, out _);

        /// <param name="ownerSeen">The owner was seen this time (not only held): the hold restarts from now.</param>
        public static GameLiving FocusFor(GamePlayer leader, GameLiving threat, bool defensive, Func<GameLiving, bool> held,
            out bool ownerSeen)
        {
            ownerSeen = false;
            CompanionPetKind kind = Kind(threat);
            if (kind != CompanionPetKind.Other) return threat;
            GameBot owner = PetOwner(threat);
            if (owner == null || !owner.IsAlive || owner.ObjectState != GameObject.eObjectState.Active ||
                owner.CurrentRegionID != leader.CurrentRegionID || !CompanionPvpEngagement.Enemy(leader, owner))
                return null;
            int fromPlayer = (int)leader.GetDistanceTo(owner);
            int bound = CompanionRvrEngage.Bound(defensive);
            if (fromPlayer > bound) return null;
            bool mayGoFor = CompanionRvrEngage.MayGoFor(leader, owner);
            if (!mayGoFor) return null;
            ownerSeen = CompanionRvrEngage.Knows(leader, owner) || !owner.IsStealthed && BotSiegeRuntime.Visible(leader, owner);
            bool keep = !ownerSeen && !owner.IsStealthed && held?.Invoke(owner) == true;
            return ForThreat(kind, ownerSeen, fromPlayer, bound, mayGoFor, keep) == CompanionPetThreatFocus.Owner ? owner : null;
        }
    }
}
