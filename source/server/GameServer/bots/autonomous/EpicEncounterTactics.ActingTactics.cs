using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DOL.AI.Brain;

namespace DOL.GS
{
    /// <summary>
    /// #860 (rc.3 PC log, build 1226c04e6f56): three raid tactics that wrote their log rows but did not act.
    /// <list type="bullet">
    /// <item><b>Spread.</b> In all 110 EPIC_SPREAD_LANDED rows sentOut=0, with 109 raiders and pets inside Torst's 400 on
    /// average. The spread step ran only in <see cref="Decide"/>, which runs only for a raider whose own target is the boss,
    /// so his healers (their target is a friend) and the raiders on an add never stepped out; and sentOut counted only the
    /// raiders sent out of a cast with a name (<see cref="Tactic.StepOutOfCast"/>: Govannon alone). Now every autonomous
    /// healer, caster or archer near a spread boss, outside his target's party, steps out of the area around his target
    /// (<see cref="ThinkSpread"/>), and sentOut counts every raider the spread moved.</item>
    /// <item><b>Taunt.</b> 244 rows, Torst on a healer at 120 of his 171, and none for Myrddraxis, Roesia or Aidon (their
    /// healers held his threat 66%, 65% and 53% of the time). The taunt needed a spread and a tank already on him, and the
    /// chosen tank was then walked off him by the same turn's spread step (StopAttack), so its taunt style never swung. Now
    /// the taunt needs no spread, a tank on one of his adds counts, and the chosen tank stays on him (<see cref="TauntHolds"/>).</item>
    /// <item><b>Jail rescue.</b> Its 9 errands all started at the pull, before the first jail, and 0 of 29 cleared. Now it
    /// starts on a jail (<see cref="RescueDue"/>) and a stalled walk asks for a new path once before it gives up
    /// (<see cref="StepErrand"/>).</item>
    /// </list>
    /// Autonomous gamebots only. No boss changed.
    /// </summary>
    public static partial class EpicEncounterTactics
    {
        // ---- Taunt -----------------------------------------------------------------------------------------------------

        /// <summary>The boss's taunt is on (pure): <see cref="Tactic.TanksTaunt"/>, and for a spread that is on only in one form
        /// (Govannon's demon) only in that form.</summary>
        public static bool TauntOn(Tactic t, int model) =>
            t is { TanksTaunt: true } && !(t.SpreadRadius > 0 && t.SpreadWhileModel != 0 && model != t.SpreadWhileModel);

        /// <summary>A raider whose target is this counts as fighting <paramref name="boss"/> for his taunt (pure): the boss
        /// himself, or one of his catalog adds (Myrddraxis's heads, Aidon's illusions).</summary>
        public static bool FightsBossOrAdd(GameObject raiderTarget, GameNPC boss, Tactic t)
        {
            if (raiderTarget == null || boss == null) return false;
            if (raiderTarget == boss) return true;
            return raiderTarget is GameNPC add && t?.RequiredAdds is { Length: > 0 } adds && Array.IndexOf(adds, add.GetType().Name) >= 0;
        }

        /// <summary>The boss whose taunt a raider on <paramref name="target"/> may be asked for: the target when it has one, else
        /// the boss whose catalog add it is.</summary>
        public static GameNPC TauntBossOf(GameNPC target, IReadOnlyList<GameNPC> live)
        {
            if (target == null) return null;
            if (For(target) is { TanksTaunt: true }) return target;
            return live != null && RequiredAddOwner(target, live) is { } owner && For(owner) is { TanksTaunt: true } ? owner : null;
        }

        /// <summary>
        /// The taunting tank stays on <paramref name="boss"/> instead of this turn's tactic advice (pure): a move to another
        /// target (the raid's adds) or a spread step (melee behind him, his ring, clear of his target) would stop its swing, so
        /// the taunt it just queued would never land. A stand-off or a lead home (fight at home, a blast) still wins.
        /// </summary>
        public static bool TauntHolds(Advice advice, GameNPC boss) => advice.Action switch
        {
            BotAction.Retarget => advice.Target != boss,
            BotAction.Reposition => advice.Reason?.StartsWith("spread:", StringComparison.Ordinal) == true,
            _ => false,
        };

        // ---- Spread ----------------------------------------------------------------------------------------------------

        /// <summary>Spread bosses in a fight, and when a raider last fought one (<see cref="Decide"/>'s spread step).</summary>
        private static readonly ConcurrentDictionary<GameNPC, long> SpreadWatch = new();
        /// <summary>The raiders the spread moved, with the boss and when.</summary>
        private static readonly ConcurrentDictionary<GameBot, (GameNPC Boss, long At)> SpreadSent = new();

        /// <summary>A spread boss nobody fought for this long leaves the watch; a raider sent out counts as sent this long.</summary>
        public const long SpreadWatchMilliseconds = 10_000, SpreadSentMilliseconds = 10_000;
        /// <summary>Raiders within this of a spread boss are looked at (his target is within his reach of him).</summary>
        public const int SpreadWatchRadius = 3_000;

        public static void WatchSpread(GameNPC boss, long now)
        {
            if (boss == null || Probing) return;
            if (SpreadWatch.Count > 64) SpreadWatch.Clear();
            SpreadWatch[boss] = now;
        }

        public static void NoteSpreadSent(GameBot bot, GameNPC boss, long now)
        {
            if (bot == null || boss == null || Probing) return;
            if (SpreadSent.Count > 2_048) SpreadSent.Clear();
            SpreadSent[bot] = (boss, now);
        }

        /// <summary>The spread (or the cast step-out) sent <paramref name="bot"/> out of <paramref name="boss"/>'s area hit lately.</summary>
        public static bool WasSentOut(GameBot bot, GameNPC boss, long now) =>
            bot != null && (SentOutOfCast.TryGetValue(bot, out GameNPC of) && of == boss ||
                            SpreadSent.TryGetValue(bot, out var s) && s.Boss == boss && now - s.At <= SpreadSentMilliseconds);

        public static void ResetSpreadForTests()
        {
            SpreadWatch.Clear();
            SpreadSent.Clear();
            SentOutOfCast.Clear();
        }

        /// <summary>
        /// Where a raider that does not fight the spread boss stands clear of his area hit around his target (pure), or null:
        /// his target itself, its party (they hold him), melee (they can't: see <see cref="SpreadSpot"/>) and anyone already
        /// clear stay.
        /// </summary>
        public static Vector3? StandingSpreadSpot(Vector3 raider, Vector3 boss, Vector3 anchor, int radius, bool atRange, bool holdsBoss,
            bool isAnchor) =>
            isAnchor || holdsBoss || !atRange ? null : SpreadSpot(raider, boss, anchor, radius, true);

        /// <summary>
        /// BotBrain's early look (<see cref="ThinkBlast"/>): an autonomous healer, caster or archer near a spread boss in a
        /// fight, not on him (<see cref="Decide"/> steers those) and outside his target's party, walks out of his area hit
        /// around his target. A raider mid-cast finishes it first (moving would break it). True: turn used.
        /// </summary>
        private static bool ThinkSpread(GameBot bot, long now)
        {
            foreach (var (boss, seen) in SpreadWatch)
            {
                if (!Present(boss) || now - seen > SpreadWatchMilliseconds || EpicEncounterMechanics.FightIsOver(boss))
                {
                    SpreadWatch.TryRemove(boss, out _);
                    continue;
                }
                if (bot.TargetObject == boss || boss.CurrentRegionID != bot.CurrentRegionID || !boss.IsWithinRadius(bot, SpreadWatchRadius) ||
                    For(boss) is not { SpreadRadius: > 0 } st || st.SpreadWhileModel != 0 && boss.Model != st.SpreadWhileModel ||
                    boss.TargetObject is not GameLiving anchor || anchor.Realm != bot.Realm)
                    continue;
                int classId = EpicEncounterRestores.ClassId(bot);
                bool healer = classId > 0 && BotPartyRoles.IsHealingClass((eCharacterClass)classId);
                Vector3 at = new(bot.X, bot.Y, bot.Z), anchorAt = new(anchor.X, anchor.Y, anchor.Z);
                if (healer && st.HealersHoldInSpread &&
                    EncounterMeleeStations.AnyInReach(boss, anchorAt, BehindDistance, st.SpreadRadius, BehindMargin, now))
                    continue;
                if (StandingSpreadSpot(at, new(boss.X, boss.Y, boss.Z), anchorAt, st.SpreadRadius, healer || CanShootFlyers(bot),
                        Holds(bot, boss), bot == anchor) is not Vector3 spot)
                    continue;
                // A raider mid-cast finishes the cast first; it counts as sent out (sentOut=) once it really moves.
                if (bot.IsCasting) return false;
                NoteSpreadSent(bot, boss, now);
                if (bot.FollowTarget != null && bot.FollowTarget != anchor) bot.StopFollowing();
                var point = new Point3D((int)spot.X, (int)spot.Y, (int)spot.Z);
                if (!bot.IsMovingOnPath || !bot.IsWithinRadius(point, StandArrivalRadius))
                    bot.PathTo(point, bot.MaxSpeed);
                LogDecision(bot, boss, new(BotAction.Reposition, boss, spot,
                    $"spread: not on him, clear of {st.SpreadRadius} around \"{anchor.Name}\""));
                return true;
            }
            return false;
        }

        // ---- Jail rescue -----------------------------------------------------------------------------------------------

        /// <summary>When each jailer last jailed a raider (a bot or a real player; EncounterDisplacementRecovery.Observe).</summary>
        private static readonly ConcurrentDictionary<GameNPC, long> LastJail = new();

        /// <summary>A jail this recent calls the rescue (as long as a jailed bot waits before its recall).</summary>
        public const long JailRescueWindowMilliseconds = EncounterDisplacementRecovery.JailMaxMilliseconds;

        public static void NoteJail(GameNPC jailer, long at)
        {
            if (jailer == null || Probing) return;
            if (LastJail.Count > 64) LastJail.Clear();
            LastJail[jailer] = at;
        }

        public static long LastJailOf(GameNPC jailer) => jailer != null && LastJail.TryGetValue(jailer, out long at) ? at : 0;
        public static void ForgetJails() => LastJail.Clear();

        /// <summary>
        /// The rescue goes now (pure): the jailer fights, his guards live, and he jailed a raider within
        /// <see cref="JailRescueWindowMilliseconds"/>. #860: rc.3 started all 9 errands at the pull, before the first jail, and
        /// the team spent the fight walking (16 of 29 ended "the fight is over").
        /// </summary>
        public static bool RescueDue(long lastJail, long now, bool inCombat, bool guardsAlive) =>
            inCombat && guardsAlive && lastJail > 0 && now >= lastJail && now - lastJail <= JailRescueWindowMilliseconds;
    }
}
