using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using DOL.GS;
using NUnit.Framework;
using static DOL.UnitTests.DutyLeaseTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1234 (part of #1073): the stance engine reads the counter plan. Built from the real classes: real plans from
    /// <see cref="RvrBuildCounter.For"/>, real boards, the real <see cref="RvrEngagement.WatchMilliseconds(RvrEngagementFacts, RvrSkillTier, long, RvrStancePush)"/>,
    /// <see cref="RvrEngagement.EngageThreshold(int, double, double)"/>, <see cref="RvrEngagement.Decide(RvrStance, long, in RvrSizeUp, RvrEngagementFacts, RvrGroupState, RvrEngagementOptions, RvrSkillTier, long, RvrStancePush)"/>
    /// and <see cref="RvrEngagement.PlanStance"/>. Tests only: nothing here has been seen in a PC log.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrCounterStance1234 : DutyLeaseFixture
    {
        private const long T0 = 1_000_000;
        private static long _nextKey = 7_400_000_000;

        private static readonly RvrSkillTier[] Tiers = [RvrSkillTier.Casual, RvrSkillTier.Average, RvrSkillTier.Veteran];

        private static RvrCombatant Head(eRealm realm, eCharacterClass characterClass, int x = 0, int y = 0, bool striking = false) => new()
        {
            Living = AsClass(Gamebot(realm: realm, objective: "RvR"), characterClass),
            Key = System.Threading.Interlocked.Increment(ref _nextKey),
            Realm = realm, Class = characterClass, Role = RvrRoles.For(characterClass), Level = 50, X = x, Y = y,
            TargetsGroup = striking, Attacking = striking,
        };

        /// <summary>An Albion eight, as UT_RvrEngagement's.</summary>
        private static List<RvrCombatant> Eight() =>
        [
            Head(eRealm.Albion, eCharacterClass.Cleric, 0, 0), Head(eRealm.Albion, eCharacterClass.Cleric, 100, 0),
            Head(eRealm.Albion, eCharacterClass.Sorcerer, 0, 100), Head(eRealm.Albion, eCharacterClass.Theurgist, 100, 100),
            Head(eRealm.Albion, eCharacterClass.Paladin, -100, 0), Head(eRealm.Albion, eCharacterClass.Minstrel, 0, -100),
            Head(eRealm.Albion, eCharacterClass.Mercenary, -100, 100), Head(eRealm.Albion, eCharacterClass.Mercenary, 100, -100),
        ];

        private static List<RvrCombatant> Shamans(int count) =>
            Enumerable.Range(0, count).Select(i => Head(eRealm.Midgard, eCharacterClass.Shaman, 3_000 + i % 10 * 50, i / 10 * 50)).ToList();

        private static RvrEngagementFacts Facts(long noticed, double boldness = 0.5, int patience = 5) => new()
        {
            GroupKey = 4242, GroupSize = 8, Patience = patience, Boldness = boldness, LastNoticedAt = noticed, EncounterSince = T0,
        };

        private static RvrGroupState State(RvrEngagementFacts facts, RvrCounterRead counter = null, RvrSkillTier tier = RvrSkillTier.Average) =>
            RvrGroupState.Empty with { Engagement = facts, SkillTier = tier, Counter = counter ?? RvrCounterRead.None };

        private static RvrCounterRead Read(RvrCounterPlan plan, long at) => new(plan, RvrBuildSeen.None, at);

        private static RvrFightBoard Board(long now, RvrCounterRead counter, RvrTacticsProfile profile = RvrTacticsProfile.Field) =>
            RvrFightBoard.Build(now, 163, eRealm.Albion, Eight(), Shamans(6)) with
            {
                Profile = profile, State = RvrGroupState.Empty with { Counter = counter ?? RvrCounterRead.None },
            };

        private static RvrStrength Strength(int count, int healers) => new()
        {
            Count = count, Healers = healers, TotalLevels = 50 * count, HighestLevel = 50, HealthPercent = 100,
            PowerUsers = count / 2, PowerPercent = 100,
        };

        /// <summary>A size-up of a watched enemy group not in contact, with the odds the group reads set by hand.</summary>
        private static RvrSizeUp Sized(double perceivedOdds, bool kiteMelee = false, bool contact = false) => new()
        {
            Friendly = Strength(8, 2), Side = Strength(8, 2), Enemy = Strength(6, 1), Odds = perceivedOdds, PerceivedOdds = perceivedOdds,
            EnemyInView = true, InContact = contact, KiteMelee = kiteMelee, Cohesion = 1, StrungOut = false, EnemyDistance = 2_000,
            FriendlyCentre = Vector3.Zero, EnemyCentre = new Vector3(2_000, 0, 0),
        };

        private static readonly RvrStancePush Push = RvrEngagement.PushOf(
            Board(T0, Read(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, false), T0)));

        private static RvrStanceDecision Today(double odds, long elapsed, double boldness = 0.5, int wipes = 0, bool kiteMelee = false,
            RvrSkillTier tier = RvrSkillTier.Average) => Step(odds, elapsed, default, boldness, wipes, kiteMelee, tier);

        private static RvrStanceDecision Pushed(double odds, long elapsed, double boldness = 0.5, int wipes = 0, bool kiteMelee = false,
            RvrSkillTier tier = RvrSkillTier.Average) => Step(odds, elapsed, Push, boldness, wipes, kiteMelee, tier);

        /// <summary>One real <see cref="RvrEngagement.Decide"/> step of a group that began watching at <see cref="T0"/>.</summary>
        private static RvrStanceDecision Step(double odds, long elapsed, RvrStancePush push, double boldness, int wipes, bool kiteMelee,
            RvrSkillTier tier)
        {
            long now = T0 + elapsed;
            RvrEngagementFacts facts = Facts(now, boldness);
            RvrGroupState state = State(facts, null, tier);
            for (int i = 0; i < wipes; i++)
                state = state.WithWipe(now - 1_000 - i);
            return RvrEngagement.Decide(RvrStance.Observe, T0, Sized(odds, kiteMelee), facts, state, RvrEngagementOptions.AllOn, tier, now, push);
        }

        private static long Watch(RvrStancePush push, RvrSkillTier tier = RvrSkillTier.Average, double boldness = 0.5) =>
            RvrEngagement.WatchMilliseconds(Facts(T0, boldness), tier, T0, push);

        // ---- which cells push --------------------------------------------------------------------------------------------------

        [Test]
        public void Only_the_two_Push_cells_give_a_push_and_every_other_cell_and_the_overlay_on_a_Push_cell_give_todays_engine()
        {
            Assert.Multiple(() =>
            {
                foreach (RvrGroupBuild ours in Enum.GetValues<RvrGroupBuild>())
                    foreach (RvrGroupBuild theirs in Enum.GetValues<RvrGroupBuild>())
                        foreach (bool overlay in new[] { false, true })
                        {
                            RvrCounterPlan plan = RvrBuildCounter.For(ours, theirs, overlay);
                            RvrStancePush push = RvrEngagement.PushOf(Board(T0, Read(plan, T0)));
                            bool expectPush = !overlay &&
                                (theirs == RvrGroupBuild.RangedCasters && ours != RvrGroupBuild.RangedCasters ||
                                 theirs == RvrGroupBuild.BombGroup && ours == RvrGroupBuild.TankTrain);
                            string why = $"{ours} against {theirs}, overlay {overlay}: {plan.Source}";
                            if (expectPush)
                                Assert.That(push, Is.EqualTo(new RvrStancePush(50, -0.05)), why);
                            else
                                Assert.That(push, Is.EqualTo(default(RvrStancePush)), why);
                        }
            });
        }

        [Test]
        public void None_no_counter_a_stale_plan_and_a_companions_or_players_board_give_todays_engine()
        {
            RvrCounterPlan pushing = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, false);
            Assert.Multiple(() =>
            {
                Assert.That(RvrEngagement.PushOf(null), Is.EqualTo(default(RvrStancePush)), "no board");
                Assert.That(RvrEngagement.PushOf(Board(T0, null)), Is.EqualTo(default(RvrStancePush)), "no counter");
                Assert.That(RvrEngagement.PushOf(Board(T0, new RvrCounterRead(RvrBuildCounter.None, RvrBuildSeen.None, T0))), Is.EqualTo(default(RvrStancePush)), "None");
                Assert.That(RvrEngagement.PushOf(Board(T0 + RvrEnemyBuild.SeenMilliseconds, Read(pushing, T0))), Is.EqualTo(new RvrStancePush(50, -0.05)), "30 s old: still held");
                Assert.That(RvrEngagement.PushOf(Board(T0 + RvrEnemyBuild.SeenMilliseconds + 1, Read(pushing, T0))), Is.EqualTo(default(RvrStancePush)), "stale");
                foreach (RvrTacticsProfile profile in new[] { RvrTacticsProfile.Off, RvrTacticsProfile.PlayerGroup })
                    Assert.That(RvrEngagement.PushOf(Board(T0, Read(pushing, T0), profile)), Is.EqualTo(default(RvrStancePush)), profile.ToString());
                foreach (RvrTacticsProfile profile in new[] { RvrTacticsProfile.Field, RvrTacticsProfile.Battleground, RvrTacticsProfile.KeepAttack, RvrTacticsProfile.KeepDefense })
                    Assert.That(RvrEngagement.PushOf(Board(T0, Read(pushing, T0), profile)), Is.EqualTo(new RvrStancePush(50, -0.05)), profile.ToString());
            });
        }

        [Test]
        public void A_low_confidence_read_pushes_like_any_other()
        {
            List<RvrCombatant> three = Enumerable.Range(0, 3).Select(i => Head(eRealm.Albion, eCharacterClass.Wizard, 3_000 + i * 50)).ToList();
            RvrBuildRead read = RvrEnemyBuild.Read(three, RvrBuildSeen.None);
            RvrCounterStep step = RvrCounterBonus.Track(RvrCounterLedger.Empty, read, RvrGroupBuild.Balanced, T0);
            Assert.Multiple(() =>
            {
                Assert.That(read.Build, Is.EqualTo(RvrGroupBuild.RangedCasters));
                Assert.That(read.Confidence, Is.EqualTo(RvrBuildConfidence.Low), "three heads seen, no signature: a Low read");
                Assert.That(RvrEngagement.PushOf(Board(T0, Read(step.Next.Plan, T0))), Is.EqualTo(new RvrStancePush(50, -0.05)));
            });
        }

        // ---- the watch ------------------------------------------------------------------------------------------------------

        [Test]
        public void A_pushed_watch_is_half_of_todays_for_every_tier_patience_and_roll_with_the_cap_applied_first()
        {
            Assert.Multiple(() =>
            {
                foreach (RvrSkillTier tier in Tiers)
                    foreach (int patience in new[] { 0, 3, 5, 9 })
                        foreach (double roll in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
                        {
                            long today = RvrEngagement.WatchMilliseconds(tier, patience, roll);
                            Assert.That(RvrEngagement.WatchMilliseconds(tier, patience, roll, 100), Is.EqualTo(today), "100 percent is today's value");
                            Assert.That(RvrEngagement.WatchMilliseconds(tier, patience, roll, 0), Is.EqualTo(today), "a percent under 1 is today's value");
                            Assert.That(RvrEngagement.WatchMilliseconds(tier, patience, roll, 50), Is.EqualTo((long)Math.Round(today * 0.5)),
                                $"{tier} patience {patience} roll {roll}");
                            Assert.That(RvrEngagement.WatchMilliseconds(tier, patience, roll, 50), Is.LessThanOrEqualTo(today / 2 + 1));
                        }
                // The cap: a Veteran of the highest patience on the highest roll is capped at 20 s today and watches 10 s pushed.
                Assert.That(RvrEngagement.WatchMilliseconds(RvrSkillTier.Veteran, 9, 1.0), Is.EqualTo(RvrEngagement.MaxWatchMilliseconds));
                Assert.That(RvrEngagement.WatchMilliseconds(RvrSkillTier.Veteran, 9, 1.0, 50), Is.EqualTo(RvrEngagement.MaxWatchMilliseconds / 2),
                    "the cap holds first, then half: exactly half of today's");
                Assert.That(RvrEngagement.WatchMilliseconds(RvrSkillTier.Veteran, 9, 1.0, 50), Is.LessThanOrEqualTo(RvrEngagement.MaxWatchMilliseconds));
                Assert.That(RvrEngagement.ScaleWatch(12_345, 100), Is.EqualTo(12_345));
                Assert.That(RvrEngagement.ScaleWatch(12_345, 50), Is.EqualTo(6_172), "Math.Round, as the watch itself is rounded (half to even)");
            });
        }

        [Test]
        public void The_groups_watch_is_scaled_by_its_push_and_is_todays_without_one()
        {
            Assert.Multiple(() =>
            {
                foreach (RvrSkillTier tier in Tiers)
                    foreach (double boldness in new[] { 0.0, 0.5, 1.0 })
                    {
                        long today = RvrEngagement.WatchMilliseconds(Facts(T0, boldness), tier, T0);
                        Assert.That(Watch(default, tier, boldness), Is.EqualTo(today), "default is today's");
                        Assert.That(Watch(new RvrStancePush(100, 0), tier, boldness), Is.EqualTo(today), "100 percent is today's");
                        Assert.That(Watch(Push, tier, boldness), Is.EqualTo((long)Math.Round(today * 0.5)), tier.ToString());
                        Assert.That(Watch(Push, tier, boldness), Is.LessThan(today));
                    }
                Assert.That(RvrEngagement.WatchMilliseconds((RvrEngagementFacts)null, RvrSkillTier.Average, T0),
                    Is.EqualTo(RvrEngagement.WatchMilliseconds(RvrEngagementFacts.Empty, RvrSkillTier.Average, T0, default)), "no facts");
            });
        }

        // ---- the threshold -----------------------------------------------------------------------------------------------------

        [Test]
        public void The_shift_goes_on_the_base_and_wipe_caution_and_boldness_are_added_on_top_as_today()
        {
            Assert.Multiple(() =>
            {
                for (int wipes = 0; wipes <= 4; wipes++)
                    foreach (double boldness in new[] { 0.0, 0.25, 0.5, 1.0 })
                    {
                        double today = RvrEngagement.EngageThreshold(wipes, boldness);
                        Assert.That(RvrEngagement.EngageThreshold(wipes, boldness, -0.05), Is.EqualTo(today - 0.05).Within(1e-12), $"wipes {wipes} boldness {boldness}");
                    }
                Assert.That(RvrEngagement.EngageThreshold(0, 0.5, -0.05), Is.EqualTo(0.40).Within(1e-12), "0.40 before the terms");
                Assert.That(RvrEngagement.EngageThreshold(2, 0.5, -0.05), Is.EqualTo(0.40 + 2 * RvrEngagement.WipeCaution).Within(1e-12), "wipe caution still added");
                Assert.That(RvrEngagement.EngageThreshold(0, 1.0, -0.05), Is.EqualTo(0.40 - RvrEngagement.BoldEngageSwing).Within(1e-12), "boldness still applied");
            });
        }

        // ---- the real Decide ---------------------------------------------------------------------------------------------------

        [Test]
        public void A_group_that_would_still_watch_engages_under_Push_at_odds_between_040_and_045_through_Decide()
        {
            long pushed = Watch(Push);
            long full = Watch(default);
            long mid = Math.Max(pushed, RvrEngagement.MinStanceMilliseconds);
            Assert.That(pushed, Is.LessThan(full), "the push shortens the watch");
            Assert.That(mid, Is.LessThan(full), "a moment after the pushed watch (and the stance's own minimum), before today's watch ends");
            Assert.Multiple(() =>
            {
                foreach (double odds in new[] { 0.41, 0.42, 0.43, 0.44, 0.449, 0.50, 0.70 })
                {
                    RvrStanceDecision today = Today(odds, mid);
                    RvrStanceDecision pushing = Pushed(odds, mid);
                    Assert.That(today.Stance, Is.EqualTo(RvrStance.Observe), $"today still watches at odds {odds}");
                    Assert.That(today.Reason, Is.EqualTo("watching"));
                    Assert.That(pushing.Stance, Is.EqualTo(RvrStance.Engage), $"the push has sized up and goes in at odds {odds}");
                    Assert.That(pushing.Reason, Is.EqualTo("watched: fair odds"));
                }
                foreach (double odds in new[] { 0.41, 0.42, 0.43, 0.44, 0.449 })
                {
                    Assert.That(Today(odds, full).Stance, Is.EqualTo(RvrStance.Kite), $"today kites below 0.45 even after the watch, odds {odds}");
                    Assert.That(Pushed(odds, full).Stance, Is.EqualTo(RvrStance.Engage), $"the push engages at odds {odds} after today's watch too");
                }
                Assert.That(Pushed(0.39, mid).Stance, Is.EqualTo(RvrStance.Kite), "below 0.40 the push kites");
                Assert.That(Pushed(0.39, full).Stance, Is.EqualTo(RvrStance.Kite));
            });
        }

        [Test]
        public void Under_Push_wipe_caution_and_boldness_still_raise_and_lower_the_threshold_by_today_s_amounts()
        {
            long full = Watch(default);
            Assert.Multiple(() =>
            {
                // One recent wipe: 0.40 + 0.04 = 0.44 pushed (today 0.49).
                Assert.That(Pushed(0.43, full, wipes: 1).Stance, Is.EqualTo(RvrStance.Kite), "0.43 is under 0.44");
                Assert.That(Pushed(0.45, full, wipes: 1).Stance, Is.EqualTo(RvrStance.Engage), "0.45 is over 0.44");
                Assert.That(Today(0.45, full, wipes: 1).Stance, Is.EqualTo(RvrStance.Kite), "today 0.45 is under 0.49");
                // Three wipes: 0.40 + 0.12 = 0.52 pushed (today 0.57).
                Assert.That(Pushed(0.51, full, wipes: 3).Stance, Is.EqualTo(RvrStance.Kite));
                Assert.That(Pushed(0.53, full, wipes: 3).Stance, Is.EqualTo(RvrStance.Engage));
                Assert.That(Today(0.53, full, wipes: 3).Stance, Is.EqualTo(RvrStance.Kite));
                // The boldest leader: 0.40 - 0.06 = 0.34 pushed (today 0.39). The most timid: 0.46 pushed (today 0.51).
                Assert.That(Pushed(0.33, full, boldness: 1.0).Stance, Is.EqualTo(RvrStance.Kite));
                Assert.That(Pushed(0.36, full, boldness: 1.0).Stance, Is.EqualTo(RvrStance.Engage));
                Assert.That(Today(0.36, full, boldness: 1.0).Stance, Is.EqualTo(RvrStance.Kite));
                Assert.That(Pushed(0.45, full, boldness: 0.0).Stance, Is.EqualTo(RvrStance.Kite));
                Assert.That(Pushed(0.47, full, boldness: 0.0).Stance, Is.EqualTo(RvrStance.Engage));
                Assert.That(Today(0.47, full, boldness: 0.0).Stance, Is.EqualTo(RvrStance.Kite));
            });
        }

        [Test]
        public void The_push_changes_nothing_below_the_pushed_threshold_for_retreat_kite_and_the_melee_kite_rule()
        {
            long full = Watch(default);
            Assert.Multiple(() =>
            {
                foreach (double odds in new[] { 0.05, 0.20, 0.29, 0.31, 0.35, 0.39 })
                    foreach (long elapsed in new[] { full, full + 10_000 })
                    {
                        RvrStanceDecision today = Today(odds, elapsed);
                        RvrStanceDecision pushing = Pushed(odds, elapsed);
                        Assert.That(pushing.Stance, Is.EqualTo(today.Stance), $"odds {odds} at {elapsed}");
                        Assert.That(pushing.Reason, Is.EqualTo(today.Reason), $"odds {odds} at {elapsed}");
                        Assert.That(pushing.Relays, Is.EqualTo(today.Relays));
                    }
                Assert.That(Pushed(0.29, full).Stance, Is.EqualTo(RvrStance.Retreat), "the retreat threshold is untouched");
                Assert.That(Pushed(0.31, full).Stance, Is.EqualTo(RvrStance.Kite));
                // KiteMelee runs first, beside the table: a push does not turn the melee-heavy kite into an engage.
                Assert.That(Pushed(0.60, full, kiteMelee: true).Stance, Is.EqualTo(RvrStance.Kite));
                Assert.That(Pushed(0.60, full, kiteMelee: true).Reason, Is.EqualTo(Today(0.60, full, kiteMelee: true).Reason));
                Assert.That(Pushed(0.75, full, kiteMelee: true).Stance, Is.EqualTo(RvrStance.Engage), "a clearly weaker melee group is simply fought, as today");
            });
        }

        [Test]
        public void A_push_of_100_and_0_decides_like_no_push_over_a_sweep_and_today_has_the_stated_absolute_values()
        {
            Assert.Multiple(() =>
            {
                foreach (RvrSkillTier tier in Tiers)
                    foreach (double odds in new[] { 0.10, 0.28, 0.33, 0.41, 0.44, 0.46, 0.60, 0.90 })
                        foreach (long elapsed in new[] { 0L, 3_000L, 6_000L, 9_000L, 15_000L, 30_000L })
                            foreach (int wipes in new[] { 0, 2 })
                            {
                                long now = T0 + elapsed;
                                RvrEngagementFacts facts = Facts(now);
                                RvrGroupState state = State(facts, null, tier);
                                for (int i = 0; i < wipes; i++)
                                    state = state.WithWipe(now - 1_000 - i);
                                RvrSizeUp size = Sized(odds);
                                foreach (RvrStance current in new[] { RvrStance.Engage, RvrStance.Observe, RvrStance.Hold, RvrStance.Kite })
                                    Assert.That(RvrEngagement.Decide(current, T0, size, facts, state, RvrEngagementOptions.AllOn, tier, now, new RvrStancePush(100, 0)),
                                        Is.EqualTo(RvrEngagement.Decide(current, T0, size, facts, state, RvrEngagementOptions.AllOn, tier, now, default)),
                                        $"{tier} odds {odds} +{elapsed} wipes {wipes} from {current}");
                            }
                // Main's numbers, written out (not derived from the code under test): the threshold 0.45 + 0.04 per wipe (three at most)
                // - 0.06 x (2 x boldness - 1), and the watch tier base x (0.5 + patience / 9) x (0.8 + 0.4 roll), rounded.
                Assert.That(RvrEngagement.EngageThreshold(0, 0.5), Is.EqualTo(0.45).Within(1e-12));
                Assert.That(RvrEngagement.EngageThreshold(1, 0.5), Is.EqualTo(0.49).Within(1e-12));
                Assert.That(RvrEngagement.EngageThreshold(0, 1.0), Is.EqualTo(0.39).Within(1e-12));
                Assert.That(RvrEngagement.EngageThreshold(3, 0.0), Is.EqualTo(0.63).Within(1e-12));
                Assert.That(RvrEngagement.EngageThreshold(9, 0.0), Is.EqualTo(0.63).Within(1e-12), "three wipes at most");
                Assert.That(RvrEngagement.EngageThreshold(0, 0.5, 0), Is.EqualTo(0.45).Within(1e-12));
                Assert.That(RvrEngagement.EngageThreshold(1, 0.5, 0), Is.EqualTo(0.49).Within(1e-12));
                Assert.That(RvrEngagement.EngageThreshold(0, 1.0, 0), Is.EqualTo(0.39).Within(1e-12));
                Assert.That(RvrEngagement.EngageThreshold(0, 0.5, -0.05), Is.EqualTo(0.40).Within(1e-12));
                Assert.That(RvrEngagement.EngageThreshold(1, 0.5, -0.05), Is.EqualTo(0.44).Within(1e-12));
                Assert.That(RvrEngagement.EngageThreshold(0, 1.0, -0.05), Is.EqualTo(0.34).Within(1e-12));
                Assert.That(RvrEngagement.WatchMilliseconds(RvrSkillTier.Casual, 5, 0.5), Is.EqualTo(6_333));
                Assert.That(RvrEngagement.WatchMilliseconds(RvrSkillTier.Average, 5, 0.5), Is.EqualTo(9_500));
                Assert.That(RvrEngagement.WatchMilliseconds(RvrSkillTier.Veteran, 5, 0.5), Is.EqualTo(12_667));
                Assert.That(RvrEngagement.WatchMilliseconds(RvrSkillTier.Average, 0, 0.0), Is.EqualTo(3_600), "9000 x 0.5 x 0.8");
                Assert.That(RvrEngagement.WatchMilliseconds(RvrSkillTier.Casual, 5, 0.5, 50), Is.EqualTo(3_166));
                Assert.That(RvrEngagement.WatchMilliseconds(RvrSkillTier.Average, 5, 0.5, 50), Is.EqualTo(4_750));
                Assert.That(RvrEngagement.WatchMilliseconds(RvrSkillTier.Veteran, 5, 0.5, 50), Is.EqualTo(6_334));
            });
        }

        // ---- the shift at the in-fight Fight calls (the review of #1235, finding 1) ------------------------------------------------

        private static RvrStanceDecision InFight(RvrStance current, bool contact, RvrStancePush push, double odds = 0.42, bool cooling = false)
        {
            long since = T0 + 1_000;                 // after the encounter began: the stance was chosen, not the neutral start
            long now = since + 6_000;                // past the 5 s minimum stance time
            RvrEngagementFacts facts = Facts(now) with { LastContactAt = now };
            if (cooling)
                facts = facts with { LastRetreatAt = now - 1_000 };
            RvrGroupState state = State(facts);
            return RvrEngagement.Decide(current, since, Sized(odds, contact: contact), facts, state, RvrEngagementOptions.AllOn,
                RvrSkillTier.Average, now, push);
        }

        [Test]
        public void In_contact_with_the_stance_already_chosen_today_kites_at_042_and_a_push_engages()
        {
            RvrStanceDecision today = InFight(RvrStance.Engage, contact: true, default);
            RvrStanceDecision pushing = InFight(RvrStance.Engage, contact: true, Push);
            Assert.Multiple(() =>
            {
                Assert.That(today.Stance, Is.EqualTo(RvrStance.Kite));
                Assert.That(today.Reason, Is.EqualTo("in contact: odds below fair"));
                Assert.That(pushing.Stance, Is.EqualTo(RvrStance.Engage));
                Assert.That(pushing.Reason, Is.EqualTo("in contact: fair odds"));
                Assert.That(InFight(RvrStance.Engage, contact: true, Push, odds: 0.39).Stance, Is.EqualTo(RvrStance.Kite), "below 0.40 the push kites");
            });
        }

        [Test]
        public void Not_in_contact_a_group_that_kites_stays_kiting_at_042_today_and_a_push_engages()
        {
            RvrStanceDecision today = InFight(RvrStance.Kite, contact: false, default);
            RvrStanceDecision pushing = InFight(RvrStance.Kite, contact: false, Push);
            Assert.Multiple(() =>
            {
                Assert.That(today.Stance, Is.EqualTo(RvrStance.Kite));
                Assert.That(today.Reason, Is.EqualTo("sized up: odds below fair"));
                Assert.That(pushing.Stance, Is.EqualTo(RvrStance.Engage));
                Assert.That(pushing.Reason, Is.EqualTo("sized up: fair odds"));
                Assert.That(InFight(RvrStance.Kite, contact: false, Push, odds: 0.39).Stance, Is.EqualTo(RvrStance.Kite));
            });
        }

        [Test]
        public void A_regrouping_group_caught_in_contact_during_the_retreat_cooldown_kites_at_042_today_and_a_push_engages_at_once()
        {
            RvrStanceDecision today = InFight(RvrStance.Regroup, contact: true, default, cooling: true);
            RvrStanceDecision pushing = InFight(RvrStance.Regroup, contact: true, Push, cooling: true);
            Assert.Multiple(() =>
            {
                Assert.That(today.Stance, Is.EqualTo(RvrStance.Kite));
                Assert.That(today.Reason, Is.EqualTo("contact while regrouping: odds below fair"));
                Assert.That(pushing.Stance, Is.EqualTo(RvrStance.Engage));
                Assert.That(pushing.Reason, Is.EqualTo("contact while regrouping: fair odds"));
                Assert.That(InFight(RvrStance.Regroup, contact: true, Push, odds: 0.39, cooling: true).Stance, Is.EqualTo(RvrStance.Kite));
            });
        }

        // ---- through PlanStance, the board and its plan ------------------------------------------------------------------------

        private static RvrFightPlan Observing(RvrEngagementFacts facts) =>
            RvrFightPlan.Neutral(T0 - 60_000, State(facts)) with { Stance = RvrStance.Observe, StanceSince = T0, SkillTier = RvrSkillTier.Average };

        private static RvrFightPlan Plan(long now, RvrCounterRead counter, RvrTacticsProfile profile = RvrTacticsProfile.Field)
        {
            RvrEngagementFacts facts = Facts(now);
            return RvrEngagement.PlanStance(Observing(facts), Board(now, counter, profile), State(facts, counter), RvrTacticsSwitches.AllOn, now, true);
        }

        [Test]
        public void The_real_plan_step_engages_a_pushing_group_after_the_pushed_watch_and_leaves_every_other_group_watching()
        {
            long now = T0 + Math.Max(Watch(Push), RvrEngagement.MinStanceMilliseconds);
            Assert.That(now - T0, Is.LessThan(Watch(default)), "between the pushed and today's watch");
            RvrCounterRead push = Read(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, false), now);
            RvrFightPlan pushing = Plan(now, push);
            Assert.Multiple(() =>
            {
                Assert.That(pushing.Stance, Is.EqualTo(RvrStance.Engage), "a Push cell: ranged casters against our balanced group");
                Assert.That(pushing.StanceReason, Is.EqualTo("watched: fair odds"));
                Assert.That(Plan(now, Read(RvrBuildCounter.For(RvrGroupBuild.TankTrain, RvrGroupBuild.BombGroup, false), now)).Stance, Is.EqualTo(RvrStance.Engage),
                    "the other Push cell: our tank train against a bomb group (the dive)");
                // Every group that is not a Push: today's watch, still going.
                foreach ((string name, RvrCounterRead counter, RvrTacticsProfile profile) in new (string, RvrCounterRead, RvrTacticsProfile)[]
                         {
                             ("no counter", null, RvrTacticsProfile.Field),
                             ("None", new RvrCounterRead(RvrBuildCounter.None, RvrBuildSeen.None, now), RvrTacticsProfile.Field),
                             ("hold ground: casters against casters", Read(RvrBuildCounter.For(RvrGroupBuild.RangedCasters, RvrGroupBuild.RangedCasters, false), now), RvrTacticsProfile.Field),
                             ("hold ground: a tank train", Read(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.TankTrain, false), now), RvrTacticsProfile.Field),
                             ("hold ground: a bomb group", Read(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup, false), now), RvrTacticsProfile.Field),
                             ("hold ground: stealthers", Read(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup, false), now), RvrTacticsProfile.Field),
                             ("the stealth overlay on the caster push", Read(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, true), now), RvrTacticsProfile.Field),
                             ("the stealth overlay on the dive", Read(RvrBuildCounter.For(RvrGroupBuild.TankTrain, RvrGroupBuild.BombGroup, true), now), RvrTacticsProfile.Field),
                             ("a stale plan", Read(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, false), now - RvrEnemyBuild.SeenMilliseconds - 1), RvrTacticsProfile.Field),
                             ("a companion's board", push, RvrTacticsProfile.Off),
                             ("the player's group", push, RvrTacticsProfile.PlayerGroup),
                         })
                {
                    RvrFightPlan plan = Plan(now, counter, profile);
                    Assert.That(plan.Stance, Is.EqualTo(RvrStance.Observe), name);
                    Assert.That(plan.StanceSince, Is.EqualTo(T0), name + ": the watch keeps its start");
                }
            });
        }

        [Test]
        public void A_plan_that_arrives_one_board_into_the_watch_shortens_it_from_its_start_and_does_not_restart_it()
        {
            long now = T0 + Math.Max(Watch(Push), RvrEngagement.MinStanceMilliseconds);
            RvrEngagementFacts facts = Facts(now);
            RvrFightPlan before = RvrEngagement.PlanStance(Observing(facts), Board(now - 1_000, null), State(facts), RvrTacticsSwitches.AllOn, now - 1_000, true);
            Assert.That(before.Stance, Is.EqualTo(RvrStance.Observe), "no plan yet: still watching");
            Assert.That(before.StanceSince, Is.EqualTo(T0));
            RvrCounterRead push = Read(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, false), now);
            RvrFightPlan after = RvrEngagement.PlanStance(before, Board(now, push), State(facts, push), RvrTacticsSwitches.AllOn, now, true);
            Assert.That(after.Stance, Is.EqualTo(RvrStance.Engage), "the next board carries the plan: the watch ends, counted from its original start");
            // And the other way: a plan that goes away puts today's full watch back, counted from the same start.
            RvrFightPlan lapsed = RvrEngagement.PlanStance(Observing(facts), Board(now, null), State(facts), RvrTacticsSwitches.AllOn, now, true);
            Assert.That(lapsed.Stance, Is.EqualTo(RvrStance.Observe));
            Assert.That(lapsed.StanceSince, Is.EqualTo(T0));
        }

        // ---- the runtime's wiring (the review of #1235, finding 2) ---------------------------------------------------------------

        private static RvrFightBoard RuntimeBoard(long now, RvrEngagementFacts facts, RvrCounterRead counter) =>
            RvrFightBoard.Build(now, 163, eRealm.Albion, Eight(), Shamans(6)) with
            {
                Profile = RvrTacticsProfile.Field, State = State(facts, counter ?? RvrCounterRead.None),
            };

        [Test]
        public void The_runtime_recomputes_a_missing_reason_with_the_boards_push()
        {
            long now = T0 + Math.Max(Watch(Push), RvrEngagement.MinStanceMilliseconds);
            RvrEngagementFacts facts = Facts(now);
            RvrFightPlan plan = Observing(facts) with { Stance = RvrStance.Engage, StanceSince = now, StanceReason = "" };
            RvrCounterRead push = Read(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, false), now);
            RvrCounterRead hold = Read(RvrBuildCounter.For(RvrGroupBuild.RangedCasters, RvrGroupBuild.RangedCasters, false), now);
            RvrSizeUp size = Sized(0.42);
            Assert.Multiple(() =>
            {
                Assert.That(RvrEngagementRuntime.StanceReasonOf(RvrStance.Observe, T0, plan, RuntimeBoard(now, facts, push), size, RvrEngagementOptions.AllOn),
                    Is.EqualTo("watched: fair odds"), "a pushing group has finished its watch");
                Assert.That(RvrEngagementRuntime.StanceReasonOf(RvrStance.Observe, T0, plan, RuntimeBoard(now, facts, hold), size, RvrEngagementOptions.AllOn),
                    Is.EqualTo("watching"), "hold ground: today's watch is still running");
                Assert.That(RvrEngagementRuntime.StanceReasonOf(RvrStance.Observe, T0, plan, RuntimeBoard(now, facts, null), size, RvrEngagementOptions.AllOn),
                    Is.EqualTo("watching"), "no plan");
                Assert.That(RvrEngagementRuntime.StanceReasonOf(RvrStance.Observe, T0, plan with { StanceReason = "kept" }, RuntimeBoard(now, facts, push), size, RvrEngagementOptions.AllOn),
                    Is.EqualTo("kept"), "the planner's own reason is used as it is");
            });
        }

        [Test]
        public void The_runtimes_watch_row_for_a_pushing_group_carries_the_applied_percent_shift_and_watch()
        {
            long now = T0 + 7_000;
            RvrEngagementFacts facts = Facts(now);
            RvrFightPlan plan = Observing(facts);
            RvrCounterRead push = Read(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, false), now);
            RvrCounterRead hold = Read(RvrBuildCounter.For(RvrGroupBuild.RangedCasters, RvrGroupBuild.RangedCasters, false), now);
            RvrSizeUp size = Sized(0.60);
            string pushing = RvrEngagementRuntime.WatchRowOf("g1", RuntimeBoard(now, facts, push), size, plan);
            string holding = RvrEngagementRuntime.WatchRowOf("g1", RuntimeBoard(now, facts, hold), size, plan);
            string none = RvrEngagementRuntime.WatchRowOf("g1", RuntimeBoard(now, facts, null), size, plan);
            Assert.Multiple(() =>
            {
                Assert.That(pushing, Does.StartWith("RVR_WATCH group=g1 realm=Albion region=163 "));
                Assert.That(pushing, Does.EndWith("watchPct=50 oddsShift=-0.05"));
                Assert.That(pushing, Does.Contain($"watchMs={Watch(Push)} "));
                Assert.That(holding, Does.EndWith("watchPct=100 oddsShift=0.00"));
                Assert.That(holding, Does.Contain($"watchMs={Watch(default)} "));
                Assert.That(none, Does.EndWith("watchPct=100 oddsShift=0.00"));
            });
        }

        // ---- the log row ---------------------------------------------------------------------------------------------------------

        [Test]
        public void The_watch_row_reports_the_applied_watch_the_percent_and_the_shift_and_today_for_a_group_without_a_push()
        {
            RvrEngagementFacts facts = Facts(T0);
            RvrSizeUp size = Sized(0.60);
            string today = RvrEngagementRuntime.WatchRow("g1", "Albion", 163, size, facts, RvrSkillTier.Average, T0, default);
            string pushing = RvrEngagementRuntime.WatchRow("g1", "Albion", 163, size, facts, RvrSkillTier.Average, T0, Push);
            Assert.Multiple(() =>
            {
                Assert.That(today, Does.StartWith("RVR_WATCH group=g1 realm=Albion region=163 enemies=6 "));
                Assert.That(today, Does.Contain($"watchMs={Watch(default)} "));
                Assert.That(today, Does.EndWith("watchPct=100 oddsShift=0.00"));
                Assert.That(pushing, Does.Contain($"watchMs={Watch(Push)} "));
                Assert.That(pushing, Does.Contain("odds=0.60"));
                Assert.That(pushing, Does.EndWith("watchPct=50 oddsShift=-0.05"));
                Assert.That(Watch(Push), Is.LessThan(Watch(default)));
            });
        }

        // ---- item 7: the striking-stealther bonuses go to assassins only -------------------------------------------------------

        [Test]
        public void An_archer_that_shot_a_member_gets_no_striking_bonus_in_kill_or_hold_order_and_an_assassin_that_struck_does()
        {
            RvrCounterPlan stealth = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup, false);
            RvrCounterPlan overlaid = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup, true);
            Assert.Multiple(() =>
            {
                foreach (eCharacterClass archerClass in new[] { eCharacterClass.Scout, eCharacterClass.Hunter, eCharacterClass.Ranger })
                    foreach (RvrCounterPlan plan in new[] { stealth, overlaid })
                    {
                        RvrCombatant archer = Head(eRealm.Albion, archerClass, 3_200, striking: true);
                        List<RvrCombatant> board = Shamans(3).Append(archer).ToList();
                        RvrBuildSeen seen = RvrBuildSightings.Empty.Note(board, 1_000).Recent(1_000, 8);
                        Assert.That(seen.StealthStrikes, Is.EquivalentTo(new[] { archer.Key }), archerClass + ": the shot is noted as a stealth strike");
                        Assert.That(seen.AssassinStrikes, Is.Empty, archerClass + ": but it is no assassin strike");
                        Assert.That(RvrCounterBonus.Kill(plan, archer, seen), Is.EqualTo(RvrCounterBonus.Kill(plan, archer, RvrBuildSeen.None)), archerClass + " kill");
                        Assert.That(RvrCounterBonus.Hold(plan, archer, seen), Is.Zero, archerClass + " hold");
                    }
                foreach (eCharacterClass assassinClass in new[] { eCharacterClass.Infiltrator, eCharacterClass.Shadowblade, eCharacterClass.Nightshade })
                    foreach (RvrCounterPlan plan in new[] { stealth, overlaid })
                    {
                        RvrCombatant assassin = Head(eRealm.Albion, assassinClass, 3_200, striking: true);
                        List<RvrCombatant> board = Shamans(3).Append(assassin).ToList();
                        RvrBuildSeen seen = RvrBuildSightings.Empty.Note(board, 1_000).Recent(1_000, 8);
                        Assert.That(seen.AssassinStrikes, Is.EquivalentTo(new[] { assassin.Key }), assassinClass.ToString());
                        Assert.That(RvrCounterBonus.Kill(plan, assassin, seen) - RvrCounterBonus.Kill(plan, assassin, RvrBuildSeen.None),
                            Is.EqualTo(RvrBuildCounter.StrikingStealtherKill), assassinClass + " kill");
                        Assert.That(RvrCounterBonus.Hold(plan, assassin, seen), Is.EqualTo(RvrBuildCounter.StrikingStealtherHold), assassinClass + " hold");
                    }
            });
        }

        [Test]
        public void A_dead_assassin_gets_no_striking_bonus_in_kill_or_hold_order_under_a_plan_that_carries_it()
        {
            RvrCounterPlan stealth = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup, false);
            Assert.That(stealth.StrikingStealtherKillBonus, Is.EqualTo(60), "the plan does carry the bonus");
            RvrCombatant dead = Head(eRealm.Albion, eCharacterClass.Infiltrator, 3_200, striking: true);
            RvrCombatant living = Head(eRealm.Albion, eCharacterClass.Nightshade, 3_250, striking: true);
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note([dead, living], 1_000);
            ((Bot)dead.Living).Alive = false;
            RvrBuildSeen seen = memory.Recent(1_500, 8);
            Assert.Multiple(() =>
            {
                Assert.That(seen.AssassinStrikes, Is.EquivalentTo(new[] { living.Key }), "the dead one is left out");
                Assert.That(RvrCounterBonus.Kill(stealth, dead, seen), Is.EqualTo(RvrCounterBonus.Kill(stealth, dead, RvrBuildSeen.None)), "no kill bonus for the dead");
                Assert.That(RvrCounterBonus.Hold(stealth, dead, seen), Is.Zero, "no hold bonus for the dead");
                Assert.That(RvrCounterBonus.Kill(stealth, living, seen) - RvrCounterBonus.Kill(stealth, living, RvrBuildSeen.None), Is.EqualTo(60), "the living one beside it keeps it");
                Assert.That(RvrCounterBonus.Hold(stealth, living, seen), Is.EqualTo(35));
            });
        }

        [Test]
        public void The_overlay_trigger_still_reads_assassin_strikes_only()
        {
            RvrCombatant ranger = Head(eRealm.Hibernia, eCharacterClass.Ranger, 3_200, striking: true);
            RvrCombatant nightshade = Head(eRealm.Hibernia, eCharacterClass.Nightshade, 3_250, striking: true);
            RvrBuildRead archerRead = RvrEnemyBuild.Read(Shamans(7).Append(ranger).ToList(), RvrBuildSightings.Empty.Note(Shamans(7).Append(ranger).ToList(), 1_000).Recent(1_000, 8));
            RvrBuildRead assassinRead = RvrEnemyBuild.Read(Shamans(7).Append(nightshade).ToList(), RvrBuildSightings.Empty.Note(Shamans(7).Append(nightshade).ToList(), 1_000).Recent(1_000, 8));
            Assert.Multiple(() =>
            {
                Assert.That(archerRead.Counts.SeenAssassinStrikes, Is.Zero);
                Assert.That(RvrBuildCounter.OverlayTrigger(archerRead), Is.Not.EqualTo(RvrOverlayTrigger.Strike));
                Assert.That(assassinRead.Counts.SeenAssassinStrikes, Is.EqualTo(1));
                Assert.That(RvrBuildCounter.OverlayTrigger(assassinRead), Is.EqualTo(RvrOverlayTrigger.Strike));
            });
        }
    }
}
