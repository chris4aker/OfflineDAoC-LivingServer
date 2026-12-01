using System;
using System.Collections.Generic;
using System.Linq;
using DOL.AI.Brain;

namespace DOL.GS
{
    /// <summary>
    /// #828 step 2 (owner 128A, 2026-12-01): raid tanks hold every raid boss for the whole raid.
    /// <para>
    /// rc.2's 25 h run (build 4f5a2aaf, #709) had 6,037 boss target changes with healers the new holder 1,825 times and tanks
    /// 1,771. A raid tank only ever taunted for its own party (BotBrain.TryPriorityTaunt needs the boss's victim in the tank's
    /// own group), and only the 7 catalog bosses with <see cref="EpicEncounterTactics.Tactic.TanksTaunt"/> had a raid-wide
    /// taunt. Period raids kept one tank on the boss and taunted him back at once (docs/research/raid-sources: "keep a warrior
    /// constantly taunting"; the main aggro holder "constantly taunts" with the other tanks on standby; the 2006 method's "two
    /// cross-guarded paladins hold aggro").
    /// </para>
    /// For the boss of every live raid attempt (dungeon encounters, dragons, open-world bosses):
    /// <list type="bullet">
    /// <item>a <b>main tank</b> and an <b>off-tank</b> are picked from the attempt's tanks near him (shield tanks first, then
    /// level: <see cref="BotGroupRoles.RankTanks"/>). Both fight him. The main tank taunts him whenever he is not on it; the
    /// off-tank takes over as main tank when the main tank dies or leaves, and a new off-tank is picked.</item>
    /// <item>when his target is not a tank, the <b>nearest raid tank</b> within <see cref="Reach"/> taunts him back (taunt
    /// spell where its class has one, else its taunt style) and fights him, whatever party it is in.</item>
    /// </list>
    /// Picked once a second per boss. Bosses with their own taunt rule are left to it (<see cref="OwnRule"/>).
    /// <b>Autonomous gamebots in autonomous raids only:</b> companions, a player's own group and real players are never
    /// picked and never moved. No boss, hit point, damage, aggro or threat rule changes: only what the raid's tanks do.
    /// </summary>
    public static class RaidTanking
    {
        /// <summary>The nearest tank within this of the boss taunts him back off a non-tank (the catalog taunt's reach).</summary>
        public const int Reach = EpicEncounterTactics.TauntSearchRadius;

        /// <summary>The main tank and off-tank are picked from the attempt's tanks within this of the boss.</summary>
        public const int HoldRadius = 3_000;

        /// <summary>The picks are made again this often per boss.</summary>
        public const long PickMilliseconds = 1_000;

        /// <summary>A tank's turn on the boss counts as held this long (EpicEncounterTactics.TryHandle reads it the same turn).</summary>
        public const long HoldMemoryMilliseconds = 1_000;

        public enum Duty { None, Main, Off, Taunt }

        /// <summary>One boss's picks: his main tank and off-tank, and the tank that taunts him back now (null: none).</summary>
        public readonly record struct Pick(GameLiving Main, GameLiving Off, GameLiving Taunter);

        /// <summary>
        /// The bosses with their own taunt rule (type names), left to it: Legion (his taunter by health), Lord Gildas (the
        /// tank off a stunned one), the Soul Reckoner (his lead back to his room), and King Tuscar and Queen Kula (while she
        /// lives only the King's target fights him: TuscarMustNotHit). The catalog bosses with TanksTaunt keep theirs too
        /// (Govannon's form gate, Myrddraxis's heads, Aidon's illusions).
        /// </summary>
        public static readonly IReadOnlySet<string> OwnRuleTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "Legion", "LordGildas", "SoulReckoner", "KingTuscar", "QueenKula",
        };

        // ---- pure rules --------------------------------------------------------------------------------------------------

        /// <summary>The boss is left to his own taunt rule (pure, by type name and catalog tactic).</summary>
        public static bool OwnRule(string bossType, EpicEncounterTactics.Tactic tactic) =>
            tactic is { TanksTaunt: true } || bossType != null && OwnRuleTypes.Contains(bossType);

        public static bool OwnRule(GameNPC boss) => boss != null && OwnRule(boss.GetType().Name, EpicEncounterTactics.For(boss));

        /// <summary>A raider the rule may pick (pure): an autonomous gamebot tank outside a player's group.</summary>
        public static bool MayTank(bool autonomousWorldBot, bool playerLedGroup, bool tankClass) =>
            autonomousWorldBot && !playerLedGroup && tankClass;

        /// <summary>
        /// The main tank and off-tank (pure). <paramref name="ranked"/>: the tanks that may hold him now, best first. A main
        /// tank still among them keeps the job; when it is gone the off-tank takes over; the free jobs go down the ranking.
        /// </summary>
        public static (T Main, T Off) Assign<T>(T main, T off, IReadOnlyList<T> ranked) where T : class
        {
            ranked ??= [];
            bool Has(T t) => t != null && ranked.Contains(t);
            if (!Has(main))
            {
                main = Has(off) ? off : null;
                off = null;
            }
            if (!Has(off) || ReferenceEquals(off, main)) off = null;
            main ??= ranked.FirstOrDefault(t => !ReferenceEquals(t, off));
            off ??= ranked.FirstOrDefault(t => !ReferenceEquals(t, main));
            return (main, off);
        }

        /// <summary>The tank that taunts him back (pure): the nearest in reach when his target is a living that is not a tank.</summary>
        public static T Taunter<T>(T bossTarget, bool targetIsTank, IEnumerable<(T Tank, float Distance)> inReach) where T : class =>
            bossTarget == null || targetIsTank ? null
                : (inReach ?? []).Where(t => t.Tank != null && t.Distance <= Reach).OrderBy(t => t.Distance).Select(t => t.Tank).FirstOrDefault();

        /// <summary>The raider's job on the boss (pure): the taunter first, then main tank, then off-tank.</summary>
        public static Duty DutyOf(GameLiving raider, Pick pick) =>
            raider == null ? Duty.None :
            ReferenceEquals(raider, pick.Taunter) ? Duty.Taunt :
            ReferenceEquals(raider, pick.Main) ? Duty.Main :
            ReferenceEquals(raider, pick.Off) ? Duty.Off : Duty.None;

        /// <summary>
        /// The raider taunts now (pure): the taunter always; the main tank whenever he is not on it (it is the one that holds
        /// him: a tank that took him off a healer hands him back). The off-tank only as the taunter, so two tanks never pass
        /// him back and forth.
        /// </summary>
        public static bool Taunts(Duty duty, bool bossOnRaider) => duty == Duty.Taunt || duty == Duty.Main && !bossOnRaider;

        /// <summary>The duty's word in EPIC_TACTIC_TAUNT's rule field.</summary>
        public static string RuleName(Duty duty) => duty switch
        {
            Duty.Main => "raid-main",
            Duty.Off => "raid-off",
            Duty.Taunt => "raid-near",
            _ => "-",
        };

        // ---- the picks ---------------------------------------------------------------------------------------------------

        private static readonly Dictionary<GameNPC, (long Tick, Pick Pick)> Picks = new(ReferenceEqualityComparer.Instance);
        private static readonly Dictionary<GameLiving, (GameNPC Boss, long Tick)> Holds = new(ReferenceEqualityComparer.Instance);

        /// <summary>The boss's last picks (tests and diagnostics), or the empty pick.</summary>
        public static Pick PickOf(GameNPC boss)
        {
            lock (Picks) return boss != null && Picks.TryGetValue(boss, out var p) ? p.Pick : default;
        }

        public static void ResetForTests()
        {
            lock (Picks) Picks.Clear();
            lock (Holds) Holds.Clear();
        }

        /// <summary>The bot held <paramref name="boss"/> for the raid this turn (<see cref="Think"/>).</summary>
        public static bool Holding(GameLiving bot, GameNPC boss, long now)
        {
            if (bot == null || boss == null) return false;
            lock (Holds) return Holds.TryGetValue(bot, out var h) && ReferenceEquals(h.Boss, boss) && now - h.Tick < HoldMemoryMilliseconds;
        }

        private static bool CanHold(GameBot b, GameNPC boss) =>
            b != null && MayTank(b.IsAutonomousWorldBot, b.IsPlayerLedGroup, EpicEncounterTactics.IsTankLiving(b)) && b.IsAlive &&
            !b.IsReturningAfterRelease && b.CurrentRegionID == boss.CurrentRegionID && boss.IsWithinRadius(b, HoldRadius);

        private static Pick PickFor(RaidAttempt attempt, GameNPC boss, long now)
        {
            Pick previous = default;
            lock (Picks)
            {
                if (Picks.TryGetValue(boss, out var hit))
                {
                    if (now - hit.Tick < PickMilliseconds && now >= hit.Tick) return hit.Pick;
                    previous = hit.Pick;
                }
            }
            List<GameBot> tanks = attempt.Raiders.OfType<GameBot>().Where(b => CanHold(b, boss)).ToList();
            int[] order = BotGroupRoles.RankTanks(tanks.Select(b => BotGroupRoles.IsShieldTank(b)).ToArray(),
                tanks.Select(b => (int)b.Level).ToArray(), -1);
            GameLiving[] ranked = order.Select(i => (GameLiving)tanks[i]).ToArray();
            var (main, off) = Assign(previous.Main, previous.Off, ranked);
            GameLiving his = boss.TargetObject as GameLiving;
            GameLiving taunter = his is { IsAlive: true }
                ? Taunter<GameLiving>(his, EpicEncounterTactics.IsTankLiving(his), tanks.Select(b => ((GameLiving)b, (float)boss.GetDistanceTo(b))))
                : null;
            var pick = new Pick(main, off, taunter);
            lock (Picks)
            {
                if (Picks.Count > 64) Picks.Clear();
                Picks[boss] = (now, pick);
            }
            return pick;
        }

        // ---- the bot's turn ----------------------------------------------------------------------------------------------

        /// <summary>
        /// BotBrain.AttackMostWanted, after the target is chosen: when this autonomous tank is the main tank, the off-tank or the
        /// taunter of its raid attempt's boss, it turns to him (and taunts him when its duty says so). Returns the boss it holds,
        /// or null (nothing changed). Never throws.
        /// </summary>
        public static GameNPC Think(GameBot bot, long now)
        {
            try
            {
                if (bot == null || !RaidAttemptRows.AnyLive || !bot.IsAutonomousWorldBot || bot.IsPlayerLedGroup || !bot.IsAlive ||
                    bot.Brain is not BotBrain brain || !EpicEncounterTactics.IsTankLiving(bot))
                    return null;
                if (RaidAttempt.Of(bot) is not { Closed: false } attempt || attempt.Boss is not { } boss || !boss.IsAlive ||
                    boss.ObjectState != GameObject.eObjectState.Active || boss.CurrentRegionID != bot.CurrentRegionID || OwnRule(boss))
                    return null;
                // Only a boss in a fight: his target is a living (before the pull nobody walks in early).
                if (boss.TargetObject is not GameLiving { IsAlive: true } his || !CanHold(bot, boss)) return null;
                Duty duty = DutyOf(bot, PickFor(attempt, boss, now));
                if (duty == Duty.None) return null;
                if (bot.TargetObject != boss)
                {
                    bot.TargetObject = boss;
                    brain.AddToAggroList(boss, 1_000);
                }
                lock (Holds)
                {
                    if (Holds.Count > 1_024) Holds.Clear();
                    Holds[bot] = (boss, now);
                }
                if (Taunts(duty, ReferenceEquals(his, bot)))
                    EpicEncounterTactics.LogTaunt(bot, boss, brain.TauntForEncounter(boss), null, RuleName(duty));
                return boss;
            }
            catch
            {
                // A pick that fails leaves the bot's own choice.
                return null;
            }
        }
    }
}
