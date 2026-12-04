using System;
using System.Collections.Generic;
using System.Numerics;

namespace DOL.GS
{
    /// <summary>
    /// #868 (owner FarmVibes, 2026-11-30): "the necro bot should try to run away until it has enough mana to cast another
    /// pet. it should seek shelter away from enemies as it does this to maximize survivability. this also lets players know
    /// the bot is still alive". When a Necromancer bot's pet dies it leaves shade at 1 HP (GameBot.ReleasePet) and, short of
    /// power for a new summon, used to stand still like a corpse. Period: on Uthgard (classic 1.65) "the mobs will directly
    /// aggro the owner as the pet dies" (tracker #789), so a petless Necromancer is hunted.
    ///
    /// The brain side is BotBrain.Retreat (personal retreat kind "necro"); these are its pure rules. Gamebots, companions and
    /// /spawn helpers alike; real players are never moved.
    /// </summary>
    public static class NecromancerPetlessFlee
    {
        /// <summary>An attacker this close (or the place the pet fell, this close and recently) means it is hunted.</summary>
        public const int ThreatRadius = 2_000;
        /// <summary>For this long after the pet dies the spot where it fell counts as where the enemy is.</summary>
        public const long PetLossThreatMilliseconds = 10_000;
        /// <summary>It runs at least this long after the pet dies, even with the power in hand (it breaks contact first).</summary>
        public const long BreakContactMilliseconds = 4_000;
        /// <summary>One plan lasts at most this long; a bot still hunted and short of power then plans again from where it is.</summary>
        public const long PlanMilliseconds = 10_000;
        /// <summary>How far a fresh shelter point is when no group member, bindstone or camp safe spot fits.</summary>
        public const int ShelterDistance = 1_500;
        /// <summary>A group member farther than this is no shelter to run to.</summary>
        public const int GroupShelterReach = 3_000;

        /// <summary>The fan of directions tried for a spot out of the enemy's sight: straight away first, then wider.</summary>
        private static readonly float[] ShelterAngles = [0f, 30f, -30f, 60f, -60f, 90f, -90f];

        /// <summary>Pure: it is hunted - an attacker close by, or its pet fell close by moments ago.</summary>
        public static bool Hunted(int nearestAttackerDistance, long sincePetLost, int distanceToPetLoss) =>
            nearestAttackerDistance <= ThreatRadius ||
            sincePetLost >= 0 && sincePetLost < PetLossThreatMilliseconds && distanceToPetLoss <= ThreatRadius;

        /// <summary>
        /// Pure: a petless Necromancer bot starts running when it is hunted and either cannot summon yet (short of power) or
        /// its pet has only just died and it has not yet run from this loss.
        /// </summary>
        public static bool Starts(bool petless, bool hunted, bool canSummon, long sincePetLost, bool ranFromThisLoss) =>
            petless && hunted &&
            (!canSummon || sincePetLost >= 0 && sincePetLost < BreakContactMilliseconds && !ranFromThisLoss);

        /// <summary>
        /// Pure: the run is over once a pet is back, the plan's time is up, or - after breaking contact - it can summon
        /// again or nobody is hunting it any more (normal pet upkeep then resummons).
        /// </summary>
        public static bool Over(long now, long earliestEnd, long until, bool petBack, bool canSummon, bool hunted) =>
            petBack || now >= until || now >= earliestEnd && (canSummon || !hunted);

        public enum Shelter
        {
            Group,
            SafeSpot,
            OutOfSight,
            Away,
        }

        /// <summary>
        /// Pure: where it runs. First a living group member it can reach (within <see cref="GroupShelterReach"/>) whose way
        /// leads away from the enemy; else a friendly bindstone or the camp's safe spot (<see cref="BotGroupRetreat.SafePoint"/>);
        /// else a spot <see cref="ShelterDistance"/> away that the enemy cannot see (<paramref name="enemySees"/>), trying
        /// straight away first and then wider angles; else straight away.
        /// </summary>
        public static (Vector3 Point, Shelter Kind) ShelterPoint(Vector3 here, Vector3 enemy, IEnumerable<Vector3> groupMates,
            Vector3? bind, Vector3? campSafe, Func<Vector3, Vector3, bool> enemySees)
        {
            Vector3? bestMate = null;
            float bestDistance = float.MaxValue;
            foreach (Vector3 mate in groupMates ?? [])
            {
                float distance = Vector2.Distance(Flat(here), Flat(mate));
                if (distance <= GroupShelterReach && distance < bestDistance && distance >= 1 &&
                    BotGroupRetreat.LeadsAway(here, mate, enemy))
                {
                    bestMate = mate;
                    bestDistance = distance;
                }
            }
            if (bestMate is { } m)
                return (m, Shelter.Group);

            Vector3 away = BotGroupRetreat.RetreatPoint(here, null, enemy, ShelterDistance);
            Vector3 safe = BotGroupRetreat.SafePoint(here, bind, campSafe, enemy, away);
            if (safe != away)
                return (safe, Shelter.SafeSpot);

            Vector2 direction = Flat(here) - Flat(enemy);
            if (direction.LengthSquared() < 1)
                direction = new Vector2(1, 0);
            direction = Vector2.Normalize(direction);
            if (enemySees != null)
                foreach (float degrees in ShelterAngles)
                {
                    float radians = degrees * MathF.PI / 180f;
                    Vector2 turned = new(direction.X * MathF.Cos(radians) - direction.Y * MathF.Sin(radians),
                        direction.X * MathF.Sin(radians) + direction.Y * MathF.Cos(radians));
                    Vector2 spot = Flat(here) + turned * ShelterDistance;
                    Vector3 candidate = new(spot.X, spot.Y, here.Z);
                    if (!enemySees(enemy, candidate))
                        return (candidate, Shelter.OutOfSight);
                }
            return (away, Shelter.Away);
        }

        private static Vector2 Flat(Vector3 v) => new(v.X, v.Y);
    }
}
