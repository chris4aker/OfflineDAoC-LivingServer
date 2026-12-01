using System.Linq;
using DOL.AI.Brain;

namespace DOL.GS
{
    /// <summary>Ephemeral /spawn helpers only. Never changes persistent character recovery.</summary>
    public static class TemporaryCompanionRecovery
    {
        public const int MaximumLeaderDistance = 3000;
        public const int CheckIntervalMilliseconds = 2000;

        public static bool CanReleaseToOwner(bool temporary, bool active, bool sameGroup,
            bool ownerAlive, bool ownerActive, bool partyInCombat) =>
            temporary && active && sameGroup && ownerAlive && ownerActive && !partyInCombat;

        public static bool CanReleaseToOwner(GameBot companion)
        {
            GamePlayer owner = companion?.Owner;
            bool sameGroup = owner != null && companion.Group != null && companion.Group == owner.Group &&
                companion.Group.IsInTheGroup(companion) && companion.Group.IsInTheGroup(owner);
            return companion != null && CanReleaseToOwner(companion.IsTemporaryGroupHelper,
                companion.ObjectState == GameObject.eObjectState.Active, sameGroup,
                owner?.IsAlive == true, owner?.ObjectState == GameObject.eObjectState.Active,
                HasPartyCombat(companion) || HasCombatNearOwner(owner));
        }

        // The frontier raid aggro leash: a raid bot chasing an enemy gamebot far from the player (its own part of the
        // raid still busy) is recalled anyway once nothing is fighting near the player, so roamer chases never drag the
        // raid away. PvE fights keep the normal recall rules.
        // #664: the group pick (bot_companion_rvr_engage) gives every /spawn party the same leash in the #663 places.
        // #533 step 1: a chase the RvR chase rule ends (anchor, time limit, enemy guards: CompanionRvrEngage.ChaseStop) is
        // recalled too, even while the player's own area is still fighting.
        public static bool FrontierChaseLeash(GameBot companion) =>
            (CompanionRaid.IsMember(companion) && CompanionPvpEngagement.FrontierRaidAggro(companion.Owner) ||
             CompanionRvrEngage.Applies(companion?.Owner)) &&
            CompanionPvpEngagement.Enemy(companion.Owner, companion.TargetObject as GameLiving) &&
            (!HasCombatNearOwner(companion.Owner) ||
             CompanionRvrEngage.ChaseStop(companion, companion, companion.Owner, companion.TargetObject as GameLiving,
                 GameLoop.GameLoopTime) != RvrChaseStop.None);

        private static bool HasCombatNearOwner(GamePlayer owner) => owner?.Group != null &&
            owner.Group.GetMembersInTheGroup().Any(member => member.IsAlive &&
                member.CurrentRegionID == owner.CurrentRegionID && owner.IsWithinRadius(member, MaximumLeaderDistance) &&
                (member.InCombat || member.IsAttacking ||
                 member.ControlledBrain?.Body is { IsAlive: true, InCombat: true } ||
                 member is GameBot { Brain: BotBrain { HasAggro: true } }));

        public static bool ShouldRecall(bool temporary, bool alive, bool active, bool sameGroup,
            bool followsOwner, bool riding, bool ownerRiding, bool sameRegion, int distance, bool released) =>
            temporary && alive && active && sameGroup && followsOwner && !riding &&
            (released || !ownerRiding && (!sameRegion || distance > MaximumLeaderDistance));

        public static bool HasPartyCombat(GameBot companion)
        {
            if (companion?.Group == null) return false;
            return companion.Group.GetMembersInTheGroup().Any(member =>
                member.IsAlive && member.CurrentRegionID == companion.CurrentRegionID &&
                companion.IsWithinRadius(member, MaximumLeaderDistance) &&
                (member.InCombat || member.IsAttacking ||
                 member.ControlledBrain?.Body is { IsAlive: true, InCombat: true } ||
                 member is GameBot { Brain: BotBrain { HasAggro: true } }));
        }

        public static bool CanPrioritizeOwnerResurrection(bool temporary, bool companionAlive, bool ownerAlive,
            bool sameGroup, bool followsOwner, bool hasLearnedResurrection, bool partyInCombat) =>
            temporary && companionAlive && !ownerAlive && sameGroup && followsOwner &&
            hasLearnedResurrection && !partyInCombat;
    }
}
