using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1199 (part of #1073): the counter table as a pure function (RvrBuildCounter). Tests only: nothing reads the table yet,
    /// so nothing here has been seen in a PC log. Every number is pinned as a literal, so a change to a design value is a
    /// deliberate one. The reads for StealthOverlay are made from real classes with the sightings memory, as the game makes them.
    /// </summary>
    [TestFixture]
    public class UT_RvrBuildCounter
    {
        private static readonly RvrGroupBuild[] AllBuilds = Enum.GetValues<RvrGroupBuild>();
        private static long _nextKey = 7_300_000_000;

        private static RvrCombatant Head(eCharacterClass characterClass, bool attacking = false, bool targetsGroup = false) => new()
        {
            Key = ++_nextKey, Realm = eRealm.Albion, Class = characterClass, Role = RvrRoles.For(characterClass), Level = 50,
            Attacking = attacking, TargetsGroup = targetsGroup,
        };

        private static List<RvrCombatant> Group(params eCharacterClass[] classes) => classes.Select(c => Head(c)).ToList();

        private static List<RvrCombatant> AlbionSkeleton() => Group(eCharacterClass.Cleric, eCharacterClass.Cleric,
            eCharacterClass.Sorcerer, eCharacterClass.Theurgist, eCharacterClass.Paladin, eCharacterClass.Minstrel,
            eCharacterClass.Mercenary, eCharacterClass.Mercenary);

        private static RvrBuildSeen Seen() => new() { OurHeads = 8 };

        private static IEnumerable<RvrGroupBuild> Others(params RvrGroupBuild[] listed) => AllBuilds.Where(b => !listed.Contains(b));

        /// <summary>Asserts every field of a plan; what a call leaves out is "as today".</summary>
        private static void AssertPlan(RvrCounterPlan plan, RvrCounterStance stance, string callout, string source,
            int watch = 100, double shift = 0, (RvrKitTag Tag, int Points)[] kill = null, int strikeKill = 0, int strikeHold = 0,
            int bombHold = 0, int bombInterrupt = 0, int spread = 0, int meleeLeash = 100, int otherLeash = 100, int peel = 0,
            bool trueSight = false, int meleeInterrupt = 0, int stealthTargetLeash = 100, int seenBomberKill = 0)
        {
            ImmutableDictionary<RvrKitTag, int> expected = (kill ?? Array.Empty<(RvrKitTag, int)>())
                .ToImmutableDictionary(k => k.Tag, k => k.Points);
            Assert.Multiple(() =>
            {
                Assert.That(plan.Stance, Is.EqualTo(stance), "Stance");
                Assert.That(plan.WatchScalePercent, Is.EqualTo(watch), "WatchScalePercent");
                Assert.That(plan.EngageOddsShift, Is.EqualTo(shift), "EngageOddsShift");
                Assert.That(plan.KillOrderBonus, Is.EquivalentTo(expected), "KillOrderBonus");
                Assert.That(plan.SeenBomberKillBonus, Is.EqualTo(seenBomberKill), "SeenBomberKillBonus");
                Assert.That(plan.StealthTargetLeashScalePercent, Is.EqualTo(stealthTargetLeash), "StealthTargetLeashScalePercent");
                Assert.That(plan.StrikingStealtherKillBonus, Is.EqualTo(strikeKill), "StrikingStealtherKillBonus");
                Assert.That(plan.StrikingStealtherHoldBonus, Is.EqualTo(strikeHold), "StrikingStealtherHoldBonus");
                Assert.That(plan.SeenBomberHoldBonus, Is.EqualTo(bombHold), "SeenBomberHoldBonus");
                Assert.That(plan.SeenBomberInterruptBonus, Is.EqualTo(bombInterrupt), "SeenBomberInterruptBonus");
                Assert.That(plan.BackLineSpread, Is.EqualTo(spread), "BackLineSpread");
                Assert.That(plan.MeleeLeashScalePercent, Is.EqualTo(meleeLeash), "MeleeLeashScalePercent");
                Assert.That(plan.OtherLeashScalePercent, Is.EqualTo(otherLeash), "OtherLeashScalePercent");
                Assert.That(plan.PeelCloseRadius, Is.EqualTo(peel), "PeelCloseRadius");
                Assert.That(plan.TrueSightWhileRead, Is.EqualTo(trueSight), "TrueSightWhileRead");
                Assert.That(plan.MeleeInterruptRange, Is.EqualTo(meleeInterrupt), "MeleeInterruptRange");
                Assert.That(plan.Callout, Is.EqualTo(callout), "Callout");
                Assert.That(plan.Source, Is.EqualTo(source), "Source");
            });
        }

        // ---- the cells (tests only) ------------------------------------------------------------------------------------------

        [Test]
        public void None_changes_nothing()
        {
            AssertPlan(RvrBuildCounter.None, RvrCounterStance.AsToday, "", "None");
        }

        [Test]
        public void Unknown_Balanced_and_Zerg_give_None_whatever_ours_is()
        {
            foreach (RvrGroupBuild theirs in new[] { RvrGroupBuild.Unknown, RvrGroupBuild.Balanced, RvrGroupBuild.Zerg })
                foreach (RvrGroupBuild ours in AllBuilds)
                    Assert.That(RvrBuildCounter.For(ours, theirs, false), Is.SameAs(RvrBuildCounter.None), $"{ours} against {theirs}");
        }

        [Test]
        public void Theirs_TankTrain_default()
        {
            foreach (RvrGroupBuild ours in Others(RvrGroupBuild.TankTrain))
                AssertPlan(RvrBuildCounter.For(ours, RvrGroupBuild.TankTrain, false), RvrCounterStance.HoldGround, "tank-train-kite",
                    "TankTrain/default", kill: new[] { (RvrKitTag.Singer, 20), (RvrKitTag.MainHealer, 10) },
                    meleeLeash: 50, otherLeash: 50);
        }

        [Test]
        public void Theirs_TankTrain_ours_TankTrain()
        {
            AssertPlan(RvrBuildCounter.For(RvrGroupBuild.TankTrain, RvrGroupBuild.TankTrain, false), RvrCounterStance.HoldGround,
                "tank-train-kill-healers", "TankTrain/ours TankTrain",
                kill: new[] { (RvrKitTag.Singer, 20), (RvrKitTag.MainHealer, 35) });
        }

        [Test]
        public void Theirs_BombGroup_default()
        {
            foreach (RvrGroupBuild ours in Others(RvrGroupBuild.TankTrain))
                AssertPlan(RvrBuildCounter.For(ours, RvrGroupBuild.BombGroup, false), RvrCounterStance.HoldGround, "bomb-spread",
                    "BombGroup/default", kill: new[] { (RvrKitTag.Bomber, 30) }, seenBomberKill: 30, bombHold: 30, bombInterrupt: 1_500, spread: 450,
                    meleeLeash: 50, otherLeash: 50);
        }

        [Test]
        public void Theirs_BombGroup_ours_TankTrain_pushes_in_with_the_full_leash()
        {
            AssertPlan(RvrBuildCounter.For(RvrGroupBuild.TankTrain, RvrGroupBuild.BombGroup, false), RvrCounterStance.Push,
                "bomb-spread-tanks-dive", "BombGroup/ours TankTrain", watch: 50, shift: -0.05,
                kill: new[] { (RvrKitTag.Bomber, 30) }, seenBomberKill: 30, bombHold: 30, bombInterrupt: 1_500, spread: 450,
                meleeLeash: 100, otherLeash: 100, meleeInterrupt: 400);
        }

        [Test]
        public void Theirs_RangedCasters_default()
        {
            foreach (RvrGroupBuild ours in Others(RvrGroupBuild.RangedCasters))
                AssertPlan(RvrBuildCounter.For(ours, RvrGroupBuild.RangedCasters, false), RvrCounterStance.Push, "caster-push",
                    "RangedCasters/default", watch: 50, shift: -0.05, meleeLeash: 150, otherLeash: 100);
        }

        [Test]
        public void Theirs_RangedCasters_ours_RangedCasters()
        {
            AssertPlan(RvrBuildCounter.For(RvrGroupBuild.RangedCasters, RvrGroupBuild.RangedCasters, false),
                RvrCounterStance.HoldGround, "caster-hold", "RangedCasters/ours RangedCasters");
        }

        [Test]
        public void Theirs_StealthGroup_is_the_same_whatever_ours_is()
        {
            foreach (RvrGroupBuild ours in AllBuilds)
                AssertPlan(RvrBuildCounter.For(ours, RvrGroupBuild.StealthGroup, false), RvrCounterStance.HoldGround,
                    "stealthers-stay-tight", "StealthGroup/default", strikeKill: 60, strikeHold: 35,
                    stealthTargetLeash: 50, peel: 450, trueSight: true);
        }

        [Test]
        public void Rows_where_ours_is_not_listed_take_the_row_default()
        {
            // Looped over every build, so a build added later is covered: only the listed ours differ from the default.
            foreach (RvrGroupBuild ours in Others(RvrGroupBuild.TankTrain))
            {
                Assert.That(RvrBuildCounter.For(ours, RvrGroupBuild.TankTrain, false).Source, Is.EqualTo("TankTrain/default"), ours.ToString());
                Assert.That(RvrBuildCounter.For(ours, RvrGroupBuild.BombGroup, false).Source, Is.EqualTo("BombGroup/default"), ours.ToString());
            }
            foreach (RvrGroupBuild ours in Others(RvrGroupBuild.RangedCasters))
                Assert.That(RvrBuildCounter.For(ours, RvrGroupBuild.RangedCasters, false).Source, Is.EqualTo("RangedCasters/default"), ours.ToString());
            foreach (RvrGroupBuild ours in AllBuilds)
                Assert.That(RvrBuildCounter.For(ours, RvrGroupBuild.StealthGroup, false).Source, Is.EqualTo("StealthGroup/default"), ours.ToString());
        }

        // ---- the stealth overlay ---------------------------------------------------------------------------------------------

        [Test]
        public void The_overlay_on_Theirs_TankTrain_keeps_the_row_and_adds_the_stealth_counters()
        {
            AssertPlan(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.TankTrain, true), RvrCounterStance.HoldGround,
                "tank-train-kite+stealthers-stay-tight", "TankTrain/default +stealth overlay",
                kill: new[] { (RvrKitTag.Singer, 20), (RvrKitTag.MainHealer, 10) }, strikeKill: 60, strikeHold: 35,
                meleeLeash: 50, otherLeash: 50, stealthTargetLeash: 50, peel: 450, trueSight: true);
            AssertPlan(RvrBuildCounter.For(RvrGroupBuild.TankTrain, RvrGroupBuild.TankTrain, true), RvrCounterStance.HoldGround,
                "tank-train-kill-healers+stealthers-stay-tight", "TankTrain/ours TankTrain +stealth overlay",
                kill: new[] { (RvrKitTag.Singer, 20), (RvrKitTag.MainHealer, 35) }, strikeKill: 60, strikeHold: 35,
                stealthTargetLeash: 50, peel: 450, trueSight: true);
        }

        [Test]
        public void The_overlay_on_Theirs_BombGroup_cancels_a_Push_and_leaves_the_rows_leashes()
        {
            AssertPlan(RvrBuildCounter.For(RvrGroupBuild.TankTrain, RvrGroupBuild.BombGroup, true), RvrCounterStance.HoldGround,
                "bomb-spread-tanks-dive+stealthers-stay-tight", "BombGroup/ours TankTrain +stealth overlay",
                kill: new[] { (RvrKitTag.Bomber, 30) }, seenBomberKill: 30, strikeKill: 60, strikeHold: 35, bombHold: 30,
                bombInterrupt: 1_500, spread: 450, meleeLeash: 100, otherLeash: 100, stealthTargetLeash: 50, peel: 450,
                trueSight: true, meleeInterrupt: 400);
            AssertPlan(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup, true), RvrCounterStance.HoldGround,
                "bomb-spread+stealthers-stay-tight", "BombGroup/default +stealth overlay",
                kill: new[] { (RvrKitTag.Bomber, 30) }, seenBomberKill: 30, strikeKill: 60, strikeHold: 35, bombHold: 30,
                bombInterrupt: 1_500, spread: 450, meleeLeash: 50, otherLeash: 50, stealthTargetLeash: 50, peel: 450,
                trueSight: true);
        }

        [Test]
        public void The_overlay_on_Theirs_RangedCasters_cancels_the_Push_and_the_melee_leash_goes_back_to_100()
        {
            AssertPlan(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.RangedCasters, true), RvrCounterStance.HoldGround,
                "caster-push+stealthers-stay-tight", "RangedCasters/default +stealth overlay", strikeKill: 60, strikeHold: 35,
                meleeLeash: 100, otherLeash: 100, stealthTargetLeash: 50, peel: 450, trueSight: true);
            AssertPlan(RvrBuildCounter.For(RvrGroupBuild.RangedCasters, RvrGroupBuild.RangedCasters, true), RvrCounterStance.HoldGround,
                "caster-hold+stealthers-stay-tight", "RangedCasters/ours RangedCasters +stealth overlay", strikeKill: 60,
                strikeHold: 35, stealthTargetLeash: 50, peel: 450, trueSight: true);
        }

        [Test]
        public void The_overlay_on_Theirs_StealthGroup_does_not_double_anything()
        {
            AssertPlan(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup, true), RvrCounterStance.HoldGround,
                "stealthers-stay-tight", "StealthGroup/default +stealth overlay", strikeKill: 60, strikeHold: 35,
                stealthTargetLeash: 50, peel: 450, trueSight: true);
        }

        [Test]
        public void The_overlay_on_None_applies_for_Unknown_Balanced_and_Zerg()
        {
            foreach (RvrGroupBuild theirs in new[] { RvrGroupBuild.Unknown, RvrGroupBuild.Balanced, RvrGroupBuild.Zerg })
                foreach (RvrGroupBuild ours in AllBuilds)
                    AssertPlan(RvrBuildCounter.For(ours, theirs, true), RvrCounterStance.HoldGround, "stealthers-stay-tight",
                        "None +stealth overlay", strikeKill: 60, strikeHold: 35, stealthTargetLeash: 50, peel: 450,
                        trueSight: true);
        }

        [Test]
        public void The_overlay_leaves_the_leashes_as_the_plan_has_them_except_a_cancelled_Push_melee_leash_which_goes_back_to_100_and_sets_the_stealth_target_leash()
        {
            // The leash is per target: only a target that has gone back into stealth gets the short one (#1201).
            foreach (RvrGroupBuild theirs in AllBuilds)
                foreach (RvrGroupBuild ours in AllBuilds)
                {
                    RvrCounterPlan plain = RvrBuildCounter.For(ours, theirs, false);
                    RvrCounterPlan overlaid = RvrBuildCounter.For(ours, theirs, true);
                    Assert.That(overlaid.MeleeLeashScalePercent,
                        Is.EqualTo(plain.Stance == RvrCounterStance.Push ? 100 : plain.MeleeLeashScalePercent), $"{ours} against {theirs}");
                    Assert.That(overlaid.OtherLeashScalePercent, Is.EqualTo(plain.OtherLeashScalePercent), $"{ours} against {theirs}");
                    Assert.That(overlaid.StealthTargetLeashScalePercent, Is.EqualTo(50), $"{ours} against {theirs}");
                    Assert.That(plain.StealthTargetLeashScalePercent, Is.EqualTo(theirs == RvrGroupBuild.StealthGroup ? 50 : 100), $"{ours} against {theirs}");
                    Assert.That(overlaid.WatchScalePercent, Is.EqualTo(plain.Stance == RvrCounterStance.Push ? 100 : plain.WatchScalePercent));
                }
        }

        [Test]
        public void The_16_cells_by_stance()
        {
            RvrGroupBuild[] oursColumns = { RvrGroupBuild.TankTrain, RvrGroupBuild.BombGroup, RvrGroupBuild.RangedCasters, RvrGroupBuild.Balanced };
            foreach (RvrGroupBuild ours in oursColumns)
            {
                string cell = $"ours {ours}";
                Assert.That(RvrBuildCounter.For(ours, RvrGroupBuild.TankTrain, false).Stance, Is.EqualTo(RvrCounterStance.HoldGround), "TankTrain row, " + cell);
                Assert.That(RvrBuildCounter.For(ours, RvrGroupBuild.BombGroup, false).Stance,
                    Is.EqualTo(ours == RvrGroupBuild.TankTrain ? RvrCounterStance.Push : RvrCounterStance.HoldGround), "BombGroup row, " + cell);
                Assert.That(RvrBuildCounter.For(ours, RvrGroupBuild.RangedCasters, false).Stance,
                    Is.EqualTo(ours == RvrGroupBuild.RangedCasters ? RvrCounterStance.HoldGround : RvrCounterStance.Push), "RangedCasters row, " + cell);
                Assert.That(RvrBuildCounter.For(ours, RvrGroupBuild.StealthGroup, false).Stance, Is.EqualTo(RvrCounterStance.HoldGround), "StealthGroup row, " + cell);
            }
        }

        [Test]
        public void SeenBomberKillBonus_is_30_in_both_BombGroup_cells_and_0_in_every_other_cell()
        {
            foreach (RvrGroupBuild theirs in AllBuilds)
                foreach (RvrGroupBuild ours in AllBuilds)
                    foreach (bool overlay in new[] { false, true })
                        Assert.That(RvrBuildCounter.For(ours, theirs, overlay).SeenBomberKillBonus, Is.EqualTo(theirs == RvrGroupBuild.BombGroup ? 30 : 0),
                            $"{ours} against {theirs}, overlay {overlay}");
        }

        // ---- StealthOverlay(read), from real classes ---------------------------------------------------------------------

        [Test]
        public void StealthOverlay_is_true_when_StealthGroup_is_the_primary_build()
        {
            RvrBuildRead read = RvrEnemyBuild.Read(Group(eCharacterClass.Nightshade, eCharacterClass.Nightshade,
                eCharacterClass.Nightshade, eCharacterClass.Cleric, eCharacterClass.Cleric, eCharacterClass.Cleric,
                eCharacterClass.Cleric, eCharacterClass.Cleric), Seen());
            Assert.Multiple(() =>
            {
                Assert.That(read.Build, Is.EqualTo(RvrGroupBuild.StealthGroup));
                Assert.That(RvrBuildCounter.StealthOverlay(read), Is.True);
            });
        }

        [Test]
        public void StealthOverlay_is_true_when_StealthGroup_is_a_secondary_match()
        {
            // Nine heads are a zerg (the primary build) and three of them are stealthers, so stealth matches second.
            RvrBuildRead read = RvrEnemyBuild.Read(Group(eCharacterClass.Infiltrator, eCharacterClass.Infiltrator,
                eCharacterClass.Infiltrator, eCharacterClass.Cleric, eCharacterClass.Cleric, eCharacterClass.Cleric,
                eCharacterClass.Cleric, eCharacterClass.Cleric, eCharacterClass.Cleric), Seen());
            Assert.Multiple(() =>
            {
                Assert.That(read.Build, Is.EqualTo(RvrGroupBuild.Zerg));
                Assert.That(read.Matches, Does.Contain(RvrGroupBuild.StealthGroup));
                Assert.That(read.Counts.Remembered, Is.Zero);
                Assert.That(RvrBuildCounter.StealthOverlay(read), Is.True);
            });
        }

        [Test]
        public void StealthOverlay_is_true_for_a_remembered_stealther_without_a_stealth_match()
        {
            // One Nightshade was on the board at 1,000 ms and is gone at 2,000 ms: remembered, and one of nine is no stealth group.
            RvrCombatant lurker = Head(eCharacterClass.Nightshade);
            List<RvrCombatant> board = AlbionSkeleton();
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(board.Append(lurker).ToList(), 1_000);
            RvrBuildRead read = RvrEnemyBuild.Read(board, memory.Note(board, 2_000).Recent(2_000, 8));
            Assert.Multiple(() =>
            {
                Assert.That(read.Counts.Remembered, Is.EqualTo(1));
                Assert.That(read.Matches, Does.Not.Contain(RvrGroupBuild.StealthGroup));
                Assert.That(RvrBuildCounter.StealthOverlay(read), Is.True);
            });
        }

        [Test]
        public void StealthOverlay_is_true_for_a_lone_strike_with_no_stealth_match_and_nothing_remembered()
        {
            // A stealther on the board swinging at a member: a strike is seen, but one of eight is no stealth group and
            // nothing is remembered (it is still on the board). The strike alone switches the overlay on (owner, 2026-12-10, #1073).
            RvrCombatant striker = Head(eCharacterClass.Infiltrator, attacking: true, targetsGroup: true);
            List<RvrCombatant> board = AlbionSkeleton().Take(7).Append(striker).ToList();
            RvrBuildSightings memory = RvrBuildSightings.Empty.Note(board, 1_000);
            RvrBuildRead read = RvrEnemyBuild.Read(board, memory.Recent(1_000, 8));
            Assert.Multiple(() =>
            {
                Assert.That(read.Counts.SeenStrikes, Is.EqualTo(1));
                Assert.That(read.Counts.Remembered, Is.Zero);
                Assert.That(read.Matches, Does.Not.Contain(RvrGroupBuild.StealthGroup));
                Assert.That(RvrBuildCounter.StealthOverlay(read), Is.True);
                Assert.That(RvrBuildCounter.OverlayTrigger(read), Is.EqualTo(RvrOverlayTrigger.Strike));
            });
        }

        [Test]
        public void OverlayTrigger_names_the_first_that_applies_in_the_order_group_remembered_strike()
        {
            // Group alone: three Nightshades on the board, none striking, none gone.
            RvrBuildRead group = RvrEnemyBuild.Read(Group(eCharacterClass.Nightshade, eCharacterClass.Nightshade,
                eCharacterClass.Nightshade, eCharacterClass.Cleric, eCharacterClass.Cleric, eCharacterClass.Cleric,
                eCharacterClass.Cleric, eCharacterClass.Cleric), Seen());
            // Remembered alone: one Nightshade seen at 1,000 ms and gone at 2,000 ms, never striking.
            RvrCombatant lurker = Head(eCharacterClass.Nightshade);
            List<RvrCombatant> skeleton = AlbionSkeleton();
            RvrBuildSightings lurked = RvrBuildSightings.Empty.Note(skeleton.Append(lurker).ToList(), 1_000).Note(skeleton, 2_000);
            RvrBuildRead remembered = RvrEnemyBuild.Read(skeleton, lurked.Recent(2_000, 8));
            // Strike alone: the striker is on the board.
            RvrCombatant striker = Head(eCharacterClass.Infiltrator, attacking: true, targetsGroup: true);
            List<RvrCombatant> board = AlbionSkeleton().Take(7).Append(striker).ToList();
            RvrBuildRead strike = RvrEnemyBuild.Read(board, RvrBuildSightings.Empty.Note(board, 1_000).Recent(1_000, 8));
            // Strike and remembered: the striker struck at 1,000 ms and is gone at 2,000 ms (alive, so remembered AND a strike).
            RvrBuildSightings struck = RvrBuildSightings.Empty.Note(board, 1_000).Note(AlbionSkeleton().Take(7).ToList(), 2_000);
            RvrBuildRead both = RvrEnemyBuild.Read(AlbionSkeleton().Take(7).ToList(), struck.Recent(2_000, 8));
            // Group and remembered and strike: three Nightshades, one striking, one gone.
            RvrCombatant a = Head(eCharacterClass.Nightshade, attacking: true, targetsGroup: true);
            List<RvrCombatant> three = Group(eCharacterClass.Nightshade, eCharacterClass.Nightshade, eCharacterClass.Cleric,
                eCharacterClass.Cleric, eCharacterClass.Cleric, eCharacterClass.Cleric).Append(a).ToList();
            RvrCombatant gone = Head(eCharacterClass.Shadowblade);
            RvrBuildSightings all = RvrBuildSightings.Empty.Note(three.Append(gone).ToList(), 1_000).Note(three, 2_000);
            RvrBuildRead everything = RvrEnemyBuild.Read(three, all.Recent(2_000, 8));
            // Nothing.
            RvrBuildRead nothing = RvrEnemyBuild.Read(AlbionSkeleton(), Seen());
            Assert.Multiple(() =>
            {
                Assert.That(RvrBuildCounter.OverlayTrigger(group), Is.EqualTo(RvrOverlayTrigger.Group));
                Assert.That(RvrBuildCounter.OverlayTrigger(remembered), Is.EqualTo(RvrOverlayTrigger.Remembered));
                Assert.That(RvrBuildCounter.OverlayTrigger(strike), Is.EqualTo(RvrOverlayTrigger.Strike));
                Assert.That(both.Counts.Remembered, Is.EqualTo(1), "the striker is gone");
                Assert.That(both.Counts.SeenStrikes, Is.EqualTo(1), "and was seen striking");
                Assert.That(RvrBuildCounter.OverlayTrigger(both), Is.EqualTo(RvrOverlayTrigger.Remembered), "remembered before strike");
                Assert.That(everything.Matches, Does.Contain(RvrGroupBuild.StealthGroup));
                Assert.That(everything.Counts.Remembered, Is.EqualTo(1));
                Assert.That(everything.Counts.SeenStrikes, Is.EqualTo(1));
                Assert.That(RvrBuildCounter.OverlayTrigger(everything), Is.EqualTo(RvrOverlayTrigger.Group), "group before remembered and strike");
                Assert.That(RvrBuildCounter.OverlayTrigger(nothing), Is.EqualTo(RvrOverlayTrigger.None));
                Assert.That(RvrBuildCounter.StealthOverlay(nothing), Is.False);
            });
        }

        [Test]
        public void OverlayTrigger_of_a_default_read_is_none()
        {
            Assert.That(RvrBuildCounter.OverlayTrigger(default), Is.EqualTo(RvrOverlayTrigger.None), "a default read has no matches (IsDefault) and no counts");
        }

        [Test]
        public void StealthOverlay_is_false_for_a_group_with_no_stealthers_and_for_nothing_seen()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrBuildCounter.StealthOverlay(RvrEnemyBuild.Read(AlbionSkeleton(), Seen())), Is.False);
                Assert.That(RvrBuildCounter.StealthOverlay(RvrEnemyBuild.Read(new List<RvrCombatant>(), Seen())), Is.False);
            });
        }

        // ---- the source pin -----------------------------------------------------------------------------------------------------

        private static readonly string[] CounterNames =
            ["RvrBuildCounter", "RvrCounterPlan", "RvrCounterRead", "RvrCounterBonus", "RvrCounterLedger", "RvrCounterStep"];

        private static IEnumerable<string> GameServerFiles(out string root)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "the repository root above the test directory");
            root = Path.Combine(dir, "source", "server", "GameServer");
            string sep = Path.DirectorySeparatorChar.ToString();
            return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(path => !path.Contains(sep + "obj" + sep) && !path.Contains(sep + "bin" + sep)).ToList();
        }

        /// <summary>
        /// A SOURCE PIN, not a behaviour test, in two parts, so the levers of the plan that no piece has wired yet (the melee interrupt range, the
        /// callout) cannot be wired unnoticed (each piece of #1073 that wires one relaxes this pin on purpose). #1234 wired the
        /// stance, the watch percent and the engage shift, in the stance engine (RvrEngagement.cs) only.
        /// 1. Only these files name the counter table or its plan: the table, the bonus functions and the runtime that works
        ///    the plan out and publishes it, the group state that holds it, and the three orders (kill: RvrTargetPriority,
        ///    RvrAssist and the call log in BotBrain.RvrTactics; hold: RvrCrowdControlPlan; interrupt: RvrInterruptPlan).
        /// 2. Outside the table and the bonus functions, none of them reads a lever of the plan.
        /// </summary>
        [Test]
        public void Source_pin_only_the_wired_files_name_the_counter_and_none_reads_an_unwired_lever()
        {
            List<string> files = GameServerFiles(out string root).ToList();
            string[] allowed =
            [
                "RvrBuildCounter.cs", "RvrCounterBonus.cs", "RvrEngagementRuntime.cs", "RvrGroupState.cs", "RvrTargetPriority.cs",
                "RvrAssist.cs", "RvrCrowdControlPlan.cs", "RvrInterruptPlan.cs", "BotBrain.RvrTactics.cs", "RvrChaseLeash.cs",
                "RvrEngagement.cs", "RvrPositioning.cs", "RvrPeelPlan.cs", "RvrRealmActives.cs",
            ];
            Assert.That(files, Does.Contain(Path.Combine(root, "bots", "autonomous", "RvrBuildCounter.cs")), "the pin does see the file");
            string[] naming = files.Where(path => CounterNames.Any(name => File.ReadAllText(path).Contains(name)))
                .Select(Path.GetFileName).Distinct().OrderBy(n => n).ToArray();
            Assert.That(naming, Is.EqualTo(allowed.OrderBy(n => n).ToArray()),
                "a file that names the counter is a new consumer of the table: wiring a lever is a later piece of #1073");
            var lever = new System.Text.RegularExpressions.Regex(
                @"\b(MeleeInterruptRange|StealthOverlay)\b|\.Callout\b");
            // #1234: the stance, the watch percent and the engage shift are wired, and only in the stance engine (RvrEngagement.cs).
            var stanceLevers = new System.Text.RegularExpressions.Regex(@"\b(WatchScalePercent|EngageOddsShift)\b|Counter[^;]*\.Stance\b");
            foreach (string path in files.Where(path => naming.Contains(Path.GetFileName(path)) &&
                         Path.GetFileName(path) is not ("RvrBuildCounter.cs" or "RvrCounterBonus.cs")))
            {
                Assert.That(lever.Matches(File.ReadAllText(path)).Select(m => m.Value), Is.Empty, Path.GetFileName(path) + " reads an unwired lever");
                if (Path.GetFileName(path) != "RvrEngagement.cs")
                    Assert.That(stanceLevers.Matches(File.ReadAllText(path)).Select(m => m.Value), Is.Empty,
                        Path.GetFileName(path) + " reads a stance lever outside the stance engine");
            }
            // #1237: the spread, the peel radius and True Sight are wired, each only in the file that wires it; no other file may read them.
            foreach ((string field, string owner) in new[] { ("BackLineSpread", "RvrPositioning.cs"), ("PeelCloseRadius", "RvrPeelPlan.cs"), ("TrueSightWhileRead", "RvrRealmActives.cs") })
            {
                var fieldRead = new System.Text.RegularExpressions.Regex(@"\b" + field + @"\b");
                foreach (string path in files.Where(path => Path.GetFileName(path) is not ("RvrBuildCounter.cs" or "RvrCounterBonus.cs") && Path.GetFileName(path) != owner))
                    Assert.That(fieldRead.Matches(File.ReadAllText(path)).Select(m => m.Value), Is.Empty, Path.GetFileName(path) + " reads " + field + " outside " + owner);
                Assert.That(fieldRead.IsMatch(File.ReadAllText(files.Single(path => Path.GetFileName(path) == owner))), Is.True, owner + " reads " + field);
            }
            string engine = File.ReadAllText(Path.Combine(root, "bots", "autonomous", "RvrEngagement.cs"));
            Assert.That(engine, Does.Contain("plan.Stance == RvrCounterStance.Push"), "the engine reads the stance, and only a Push changes it");
            Assert.That(new System.Text.RegularExpressions.Regex(@"\b(WatchScalePercent|EngageOddsShift)\b").Matches(engine).Select(m => m.Value).Distinct().OrderBy(n => n),
                Is.EqualTo(new[] { "EngageOddsShift", "WatchScalePercent" }), "the engine reads exactly the two numbers");
            // #1232: the three leash fields are wired, and only in the leash file (RvrChaseLeash.cs); no other file may read them.
            var leashFields = new System.Text.RegularExpressions.Regex(@"\b(MeleeLeashScalePercent|OtherLeashScalePercent|StealthTargetLeashScalePercent)\b");
            foreach (string path in files.Where(path => Path.GetFileName(path) is not ("RvrBuildCounter.cs" or "RvrCounterBonus.cs" or "RvrChaseLeash.cs")))
                Assert.That(leashFields.Matches(File.ReadAllText(path)).Select(m => m.Value), Is.Empty,
                    Path.GetFileName(path) + " reads a leash field outside the leash file");
            Assert.That(leashFields.Matches(File.ReadAllText(Path.Combine(root, "bots", "autonomous", "RvrChaseLeash.cs"))).Select(m => m.Value).Distinct().OrderBy(n => n),
                Is.EqualTo(new[] { "MeleeLeashScalePercent", "OtherLeashScalePercent", "StealthTargetLeashScalePercent" }), "the leash file reads exactly the three");
        }
    }
}
