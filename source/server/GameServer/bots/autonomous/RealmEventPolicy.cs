using System;

namespace DOL.GS
{
    /// <summary>Population-independent event timing. Actual world combat decides outcomes.</summary>
    public static class RealmEventPolicy
    {
        public const int DragonAttackDamageLimit = 600;

        // Include criticals and resistance debuffs; never raise weaker hits.
        public static void CapDragonDamage(AttackData attack)
        {
            if (attack == null) return;
            attack.Damage = Math.Clamp(attack.Damage, 0, DragonAttackDamageLimit);
            attack.CriticalDamage = Math.Clamp(attack.CriticalDamage, 0, DragonAttackDamageLimit - attack.Damage);
        }
        public const long EarliestAssaultMilliseconds = 3 * 60_000L;

        public static long RecruitmentMilliseconds(double roll) =>
            60 * 60_000L;

        public static bool CanRecruitRealm(bool defender, bool attackObserved, int attackers, int defenders, int cap) =>
            attackObserved || (defender ? attackers >= Math.Max(8, cap / 8) :
                attackers >= cap / 4 && defenders >= cap / 4);

        // Dynamic sieges (owner, 2026-10-07): defenders rally once the attack actually lands; a third realm
        // intervenes only sometimes, a few minutes into the battle.
        public const double ThirdRealmChance = 0.5;
        public const long ThirdRealmDelayMilliseconds = 5 * 60_000L;

        /// <summary>
        /// #523 step 1 (d), owner 2026-11-27 (47A): after a player takes a keep, the realm that lost it comes back to retake it
        /// on a roll, not every time. The same even chance as the third realm's roll (<see cref="ThirdRealmChance"/>). When the
        /// roll fails the keep is left as after a bot capture: the usual cooldown, then the realms' normal siege choice.
        /// Period: a lost front keep was retaken by whoever was around and wanted it (reference.md 5.5, 5.6).
        /// </summary>
        public const double PlayerCaptureRetakeChance = 0.5;

        public static bool RetakeFollowsPlayerCapture(double roll) => roll < PlayerCaptureRetakeChance;

        /// <summary>
        /// #530 step 5c, the small strike (siege.md finding 1; owner direction 2026-11-05, docs/NIGHT-SIEGES-AND-MARFACH.md
        /// section 3: "small raiding parties or attacks are still realistic from time to time"). Period (reference.md 5.6): an
        /// undefended front keep fell to 1-3 full groups in 10-20 minutes. A strike is up to three eights.
        /// </summary>
        public const int StrikeAttackers = 24;

        /// <summary>A strike musters for four minutes (siege.md: 3-5), with no extension.</summary>
        public const long StrikeMusterMilliseconds = 4 * 60_000L;

        /// <summary>A keep is thinly held when at most one eight of its realm's gamebots stand inside its fighting ring.</summary>
        public const int StrikeThinDefenders = 8;

        /// <summary>
        /// The share of new automatic keep sieges on a thinly held keep (<see cref="StrikeThinDefenders"/>: at most eight of the
        /// keep realm's gamebots inside its fighting ring) that open as a strike: a 1-in-3 roll (owner 138A, 2026-12-04, #530).
        /// Strikes stay out of the siege balance (139A): their ledger kind is "Keep strike".
        /// </summary>
        public const double StrikeShare = 1.0 / 3.0;

        /// <summary>Whether a new automatic siege opens as a strike: never a relic keep; a thinly held keep on a passing roll. Pure.</summary>
        public static bool OpensStrike(bool relic, int defendersNear, double roll, double share) =>
            !relic && defendersNear >= 0 && defendersNear <= StrikeThinDefenders && roll < share;

        /// <summary>
        /// Whether a siege's defenders are called (#854): its attackers have been seen marching (or attacking), or its battle has
        /// begun. The one definition of the condition under which the keep's realm answers: <see cref="CanRespond"/> uses it for
        /// ordinary defenders and the event layer for a defending warband's breakoff to another defence. A siege whose army still
        /// gathers at its own border keep is not called. Pure.
        /// </summary>
        public static bool DefendersCalled(bool attackObserved, bool battleStarted) => attackObserved || battleStarted;

        public static bool CanRespond(bool defender, bool attackObserved, bool battleStarted, bool thirdRealmIntervenes,
            long sinceBattleMilliseconds) =>
            defender ? DefendersCalled(attackObserved, battleStarted)
                : thirdRealmIntervenes && battleStarted && sinceBattleMilliseconds >= ThirdRealmDelayMilliseconds;

        /// <summary>
        /// Dynamic siege sizes (owner, 2026-10-07 evening): a keep siege is up to 128 attackers against 64
        /// defenders, a relic siege 240 against 120. Attackers start with the edge (walls, doors and keep guards
        /// are the defenders' extra); the defenders gather as one quick rally and go in together instead of
        /// trickling. The third realm interferes half the time, with at most half the attackers (64 / 120).
        /// </summary>
        public const int KeepAttackers = 128;
        public const int RelicAttackers = 240;

        // 0.5 (owner, 2026-10-07) followed a run where defenders matched attackers and every siege failed. At 0.5 every
        // bot siege of 2026-10-19 fell (12-17 defenders against 42-53 attackers). The owner wants fights won about two
        // times in three, never guaranteed: 0.75 to start, then SiegeDefenseBalance steers by recent results.
        // New key: the stored rvr_siege_defense_ratio (0.5 on the owner's server since 2026-10-07) is no longer read, as
        // neutral_raid_encounter_level_cap replaced neutral_raid_encounter_level.
        [DOL.GS.ServerProperties.ServerProperty("autonomous", "rvr_siege_defense_share",
            "Bot defenders a siege may draw, as a share of its attacker cap (128 keep / 240 relic); walls, doors and keep guards are extra. Recent results move it up or down by up to 0.25 (SiegeDefenseBalance).", 0.75)]
        public static double DefenseRatio = 0.75;

        /// <summary>The ratio in use with no known defending realm: the setting, steered by the server-wide record.</summary>
        public static double EffectiveDefenseRatio => EffectiveDefenseRatioFor(eRealm.None);

        /// <summary>The ratio in use for a siege on this realm's keep: the setting, steered by that realm's own last sieges
        /// once it has three, by the server-wide record before that (#523, owner's answer to question 52).</summary>
        public static double EffectiveDefenseRatioFor(eRealm defender) => SiegeDefenseBalance.Ratio(DefenseRatio, defender);

        public static int AttackerCap(bool relic) => relic ? RelicAttackers : KeepAttackers;
        /// <summary>The attackers' cap in use against this defending realm: the full cap, trimmed by that realm's siege balance
        /// once its defenders' share is at its limit.</summary>
        public static int EffectiveAttackerCap(bool relic, eRealm defender = eRealm.None) =>
            SiegeDefenseBalance.AttackerCap(AttackerCap(relic), defender);
        /// <summary>
        /// Defenders a siege takes: the defense share of the attacking army, measured on its larger size, when it marched or
        /// now, at least 8 and at most the cap. 2026-10-19/20: the share was taken of the army that marched (10-60) while
        /// attacker reinforcements grew it to 70-105, so Dun Bolg's defense was capped at 25 against 89 and the attackers won
        /// every siege that finished.
        /// </summary>
        /// <summary>
        /// Home defense first (owner, 2026-10-20): an attacking warband breaks off to defend its own keep when the
        /// defense there is under half its cap, and only while the attack it leaves keeps at least half of the larger
        /// of its marched and current army.
        /// </summary>
        public static bool BreaksOffToDefend(int defenders, int defenderCap, int attackers, int marchedAttackers, int forceSize) =>
            defenders * 2 < defenderCap && attackers - forceSize >= (Math.Max(attackers, marchedAttackers) + 1) / 2;

        /// <summary>
        /// The same rule for a defending warband (#854): it leaves one defense of its realm for another whose attackers are
        /// marching or whose battle has begun (<see cref="DefendersCalled"/>) and that is under half its cap, only while the defense it leaves keeps at least half of the larger of its defenders and its cap.
        /// rc.3 PC log (build 1226c04e6f56): Dun Crauchon fell with 2 of 96 defenders while 89-121 Hibernians held Dun Bolg, and
        /// Caer Berkstead with 0 of 87 while Midgard held Fensalir Faste with 111 against 52.
        /// </summary>
        public static bool DefenderBreaksOffToDefend(int homeDefenders, int homeCap, int sourceDefenders, int sourceCap, int forceSize) =>
            BreaksOffToDefend(homeDefenders, homeCap, sourceDefenders, sourceCap, forceSize);

        /// <summary>
        /// Whether a defense may send its warbands to another of its realm's keeps (#854). A keep that holds a relic now
        /// (<paramref name="mountedRelics"/>: the relics mounted there at this moment) never does: it keeps its full defence,
        /// and only other keeps send help under DefenderBreaksOffToDefend. A relic keep whose relic has been taken sends help
        /// like any other keep. Any keep can still receive help. Owner, 2026-12-01 (89A: "a keep that holds a relic").
        /// </summary>
        public static bool DefenseSendsHelp(int mountedRelics) => mountedRelics <= 0;

        /// <summary>
        /// #854 (rc.5 diagnostic: no defence-to-defence breakoff in 60 second-siege moments): the first condition that keeps
        /// a warband defending one keep from answering another of its realm's defences, in the order the event layer checks
        /// them, or <c>none</c> when it would move (then exactly when <see cref="DefenderBreaksOffToDefend"/> holds with the
        /// gates open): <c>source-reaction</c> (the defence it holds answers a player attack), <c>source-holds-relic</c> (89A,
        /// <see cref="DefenseSendsHelp"/>), <c>target-reaction</c>, <c>target-not-marching</c> (that siege's attackers have not marched and its battle hasn't begun: its
        /// defenders are not called yet, <see cref="DefendersCalled"/>), <c>target-held</c> (the other defence has at least half its cap) and <c>source-thin</c> (leaving would put the
        /// source under <see cref="SourceKeepsAtLeast"/>). Pure; changes no threshold.
        /// </summary>
        public static string DefenderBreakOffRefusal(bool sourceReaction, int sourceMountedRelics, bool targetReaction,
            bool targetCalled, int homeDefenders, int homeCap, int sourceDefenders, int sourceCap, int forceSize)
        {
            if (sourceReaction) return "source-reaction";
            if (!DefenseSendsHelp(sourceMountedRelics)) return "source-holds-relic";
            if (targetReaction) return "target-reaction";
            if (!targetCalled) return "target-not-marching";
            if (homeDefenders * 2 >= homeCap) return "target-held";
            if (!DefenderBreaksOffToDefend(homeDefenders, homeCap, sourceDefenders, sourceCap, forceSize)) return "source-thin";
            return "none";
        }

        /// <summary>The defenders a defence must keep after a warband leaves it (#854): half of the larger of its defenders and
        /// its cap, rounded up, the source side of <see cref="BreaksOffToDefend"/>. Pure.</summary>
        public static int SourceKeepsAtLeast(int sourceDefenders, int sourceCap) => (Math.Max(sourceDefenders, sourceCap) + 1) / 2;

        /// <summary>How full a defense is: its defenders over its cap (#854: a free defender answers the emptiest first). Pure.</summary>
        public static double DefenseFill(int defenders, int cap) => defenders / (double)Math.Max(1, cap);

        /// <summary>
        /// Whether a bot siege calls its keep's realm when the attacking army marches (scouts see it leave its border keep), not
        /// when it reaches the walls (1.1.3, AutonomousRvrEventLayer.CallDefendersAtMarch). A player's attack keeps its own
        /// immediate defense, and the losing realm's one retake keeps its rules; the legacy unscheduled sieges are unchanged.
        /// </summary>
        public static bool DefendersCalledAtMarch(bool siegeScheduling, bool defenseReaction, bool retake) =>
            siegeScheduling && !defenseReaction && !retake;

        /// <summary>No defense muster once the battle is on and attackers are at the keep (owner, 2026-10-20).</summary>
        public static bool DefendersSkipMuster(bool battleStarted, int attackersPresent) => battleStarted && attackersPresent > 0;

        public static int DefendersFor(int marchedAttackers, int currentAttackers, double ratio, int cap) =>
            Math.Clamp((int)Math.Round(Math.Max(marchedAttackers, currentAttackers) * Math.Clamp(ratio, 0.25, 2.0)), 8, Math.Max(8, cap));

        public static int DefenderCap(bool relic, eRealm defender = eRealm.None) =>
            Math.Max(8, (int)Math.Round(AttackerCap(relic) * Math.Clamp(EffectiveDefenseRatioFor(defender), 0.25, 2.0)));
        public static int ThirdRealmCap(bool relic) => AttackerCap(relic) / 2;

        /// <summary>Attackers needed to start the battle: 85% of the cap at the posts, half of it on a strike or at the deadline.</summary>
        public static int DynamicStartThreshold(bool relic, bool deadline) =>
            deadline ? AttackerCap(relic) / 2 : AttackerCap(relic) * 85 / 100;

        public static bool SiegeReady(bool relic, bool deadline, int attackers, int defenders) =>
            attackers >= (deadline ? relic ? 48 : 32 : relic ? 170 : 108);

        public static bool AttackersReady(long started, long now, int assigned, int present) =>
            now >= started && now - started >= EarliestAssaultMilliseconds &&
            assigned > 0 && present >= assigned;

        public static bool CanReact(bool actualAttackObserved) => actualAttackObserved;
    }
}
