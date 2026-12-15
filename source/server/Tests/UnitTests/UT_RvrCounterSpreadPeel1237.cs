using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Numerics;
using DOL.AI.Brain;
using DOL.GS;
using NUnit.Framework;
using static DOL.UnitTests.DutyLeaseTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1237 (part of #1073): the back-line spread, the peel's close radius and True Sight read the counter plan. Built from the
    /// real classes: real plans from <see cref="RvrBuildCounter.For"/>, real boards with real gamebots as their members, the real
    /// <see cref="RvrPositioning"/> layout, <see cref="RvrPeelPlan"/> and <see cref="RvrRealmActives"/> rules, and source pins on the
    /// call sites in the brain. Tests only: nothing here has been seen in a PC log.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrCounterSpreadPeel1237 : DutyLeaseFixture
    {
        private const long T0 = 1_000_000;
        private static long _nextKey = 7_700_000_000;

        private static readonly RvrTacticsProfile[] ScopedOut = [RvrTacticsProfile.Off, RvrTacticsProfile.PlayerGroup];

        private static RvrCombatant Head(eRealm realm, eCharacterClass characterClass, int x = 0, int y = 0, GameLiving target = null,
            bool fighting = false, RvrControlState control = RvrControlState.None) => new()
        {
            Living = Gamebot(realm: realm, objective: "RvR"),
            Key = System.Threading.Interlocked.Increment(ref _nextKey),
            Realm = realm, Class = characterClass, Role = RvrRoles.For(characterClass), Level = 50, X = x, Y = y,
            Target = target, TargetRealm = target?.Realm ?? eRealm.None, Fighting = fighting, Control = control,
        };

        private static RvrCounterRead Read(RvrCounterPlan plan, long at = T0) => new(plan, RvrBuildSeen.None, at);

        private static RvrFightBoard Board(IEnumerable<RvrCombatant> members, IEnumerable<RvrCombatant> enemies, RvrCounterRead counter,
            RvrTacticsProfile profile = RvrTacticsProfile.Field, long builtAt = T0) =>
            RvrFightBoard.Build(builtAt, 163, eRealm.Albion, members, enemies) with
            {
                Profile = profile, State = RvrGroupState.Empty with { Counter = counter ?? RvrCounterRead.None },
            };

        /// <summary>Every plan the table can give: each pair of builds, with and without the stealth overlay.</summary>
        private static IEnumerable<(string Name, RvrGroupBuild Ours, RvrGroupBuild Theirs, bool Overlay, RvrCounterPlan Plan)> AllPlans()
        {
            foreach (RvrGroupBuild ours in Enum.GetValues<RvrGroupBuild>())
                foreach (RvrGroupBuild theirs in Enum.GetValues<RvrGroupBuild>())
                    foreach (bool overlay in new[] { false, true })
                        yield return ($"{ours} vs {theirs}{(overlay ? " +overlay" : "")}", ours, theirs, overlay,
                            RvrBuildCounter.For(ours, theirs, overlay));
        }

        private static readonly RvrCounterPlan Bomb = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup, false);
        private static readonly RvrCounterPlan Stealth = RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.StealthGroup, false);

        // ---- the table says it ---------------------------------------------------------------------------------------------------

        [Test]
        public void Only_the_bomb_cells_set_a_spread_and_only_the_stealth_row_and_the_overlay_set_the_peel_radius_and_True_Sight()
        {
            Assert.Multiple(() =>
            {
                foreach ((string name, RvrGroupBuild ours, RvrGroupBuild theirs, bool overlay, RvrCounterPlan plan) in AllPlans())
                {
                    bool bomb = theirs == RvrGroupBuild.BombGroup;
                    bool stealth = theirs == RvrGroupBuild.StealthGroup || overlay;
                    Assert.That(plan.BackLineSpread, Is.EqualTo(bomb ? 450 : 0), name + ": spread");
                    Assert.That(plan.PeelCloseRadius, Is.EqualTo(stealth ? 450 : 0), name + ": peel radius");
                    Assert.That(plan.TrueSightWhileRead, Is.EqualTo(stealth), name + ": True Sight");
                    Assert.That(plan.PeelCloseRadius == 0 || plan.PeelCloseRadius >= RvrPeelPlan.CloseRadius && plan.PeelCloseRadius <= RvrPeelPlan.LeashRadius,
                        Is.True, name + ": the peel radius is 0 or between 300 and the leash radius");
                }
                Assert.That(RvrBuildCounter.None.BackLineSpread, Is.Zero);
                Assert.That(RvrBuildCounter.None.PeelCloseRadius, Is.Zero);
                Assert.That(RvrBuildCounter.None.TrueSightWhileRead, Is.False);
                Assert.That(RvrBuildCounter.BombGroupBackLineSpread, Is.EqualTo((int)RvrPositioning.ScatterSpread), "the plan's value is today's scatter");
                Assert.That(RvrBuildCounter.StealthPeelCloseRadius, Is.EqualTo(RvrPeelPlan.LeashRadius));
            });
        }

        // ================================ A. the spread ================================

        [Test]
        public void HeldSpread_is_the_plans_value_from_sight_into_contact_and_nothing_otherwise()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrPositioning.HeldSpread(450, incoming: true, inContact: false), Is.EqualTo(450f), "sight");
                Assert.That(RvrPositioning.HeldSpread(450, incoming: false, inContact: true), Is.EqualTo(450f), "contact: today drops it to the mez spread");
                Assert.That(RvrPositioning.HeldSpread(450, incoming: true, inContact: true), Is.EqualTo(450f));
                Assert.That(RvrPositioning.HeldSpread(450, incoming: false, inContact: false), Is.Zero, "no enemy near: today's mez spread");
                foreach (bool incoming in new[] { false, true })
                    foreach (bool contact in new[] { false, true })
                        Assert.That(RvrPositioning.HeldSpread(0, incoming, contact), Is.Zero, $"no plan value: today's ({incoming}, {contact})");
            });
        }

        [Test]
        public void The_spread_a_board_holds_is_read_from_its_own_plan_one_board_behind_and_only_for_a_gamebot_group()
        {
            List<RvrCombatant> ours = [Head(eRealm.Albion, eCharacterClass.Cleric), Head(eRealm.Albion, eCharacterClass.Armsman, 200)];
            List<RvrCombatant> theirs = [Head(eRealm.Midgard, eCharacterClass.Shaman, 1_500)];
            Assert.Multiple(() =>
            {
                foreach ((string name, RvrGroupBuild o, RvrGroupBuild t, bool overlay, RvrCounterPlan plan) in AllPlans())
                {
                    float expected = plan.BackLineSpread;
                    RvrFightBoard board = Board(ours, theirs, Read(plan));
                    Assert.That(RvrPositioning.HeldSpread(board, false, true), Is.EqualTo(expected), name + ": contact");
                    Assert.That(RvrPositioning.HeldSpread(board, true, false), Is.EqualTo(expected), name + ": sight");
                    Assert.That(RvrPositioning.HeldSpread(board, false, false), Is.Zero, name + ": neither");
                }
                Assert.That(RvrPositioning.HeldSpread(null, true, true), Is.Zero, "no board");
                Assert.That(RvrPositioning.HeldSpread(Board(ours, theirs, null), true, true), Is.Zero, "no plan");
                Assert.That(RvrPositioning.HeldSpread(Board(ours, theirs, Read(RvrBuildCounter.None)), true, true), Is.Zero, "None");
                Assert.That(RvrPositioning.HeldSpread(Board(ours, theirs, Read(Bomb), builtAt: T0 + RvrEnemyBuild.SeenMilliseconds), false, true), Is.EqualTo(450f),
                    "30 s old: still held");
                Assert.That(RvrPositioning.HeldSpread(Board(ours, theirs, Read(Bomb), builtAt: T0 + RvrEnemyBuild.SeenMilliseconds + 1), false, true), Is.Zero,
                    "a stale plan: the spread is released as today");
                foreach (RvrTacticsProfile profile in ScopedOut)
                    Assert.That(RvrPositioning.HeldSpread(Board(ours, theirs, Read(Bomb), profile), false, true), Is.Zero, profile.ToString());
            });
        }

        /// <summary>Two tanks 150 ahead and a back line of five standing close, an enemy 1,800 away.</summary>
        private static List<RvrPositioning.Placed> Group(out Vector2 enemy)
        {
            var members = new List<RvrPositioning.Placed>();
            void Add(eCharacterClass characterClass, int x, int y)
            {
                RvrCombatant member = Head(eRealm.Albion, characterClass, x, y);
                members.Add(new(member, RvrPositioning.StandFor(member.Role, member.Class)));
            }
            Add(eCharacterClass.Armsman, 150, 60);
            Add(eCharacterClass.Paladin, 150, -60);
            Add(eCharacterClass.Mercenary, 160, 0);
            Add(eCharacterClass.Cleric, 0, -60);
            Add(eCharacterClass.Cleric, 0, -20);
            Add(eCharacterClass.Sorcerer, 30, 20);
            Add(eCharacterClass.Theurgist, 0, 60);
            Add(eCharacterClass.Wizard, 30, 100);
            enemy = new Vector2(1_800, 0);
            return members;
        }

        private static float MinPair(IEnumerable<RvrSlot> slots)
        {
            RvrSlot[] back = slots.Where(s => s.Stand == RvrStand.Back).ToArray();
            float min = float.MaxValue;
            for (int i = 0; i < back.Length; i++)
                for (int j = i + 1; j < back.Length; j++)
                    min = Math.Min(min, Vector2.Distance(back[i].Spot, back[j].Spot));
            return min;
        }

        [Test]
        public void The_layout_in_contact_under_the_plan_is_the_scatter_where_today_gives_the_mez_spread_and_melee_are_not_moved()
        {
            List<RvrPositioning.Placed> members = Group(out Vector2 enemy);
            foreach (RvrSkillTier tier in Enum.GetValues<RvrSkillTier>())
            {
                ImmutableArray<RvrSlot> today = RvrPositioning.Layout(members, enemy, tier, false, 50_000, errors: false);
                ImmutableArray<RvrSlot> held = RvrPositioning.Layout(members, enemy, tier, false, 50_000, errors: false, heldSpread: 450);
                ImmutableArray<RvrSlot> scatter = RvrPositioning.Layout(members, enemy, tier, true, 50_000, errors: false);
                Assert.Multiple(() =>
                {
                    Assert.That(MinPair(today), Is.GreaterThan(RvrPositioning.MezSpread).And.LessThan(RvrPositioning.ScatterSpread),
                        $"{tier}: today in contact: more than 350 apart, no more than the scatter");
                    Assert.That(MinPair(held), Is.GreaterThan(RvrPositioning.ScatterSpread), $"{tier}: held: more than 450 apart");
                    Assert.That(held.Select(s => s.Spot), Is.EqualTo(scatter.Select(s => s.Spot)),
                        $"{tier}: the plan's value is today's scatter, margin on top, so the layout is the sight layout");
                    Assert.That(held.Where(s => s.Stand != RvrStand.Back).Select(s => s.Spot),
                        Is.EqualTo(members.Where(m => m.Stand != RvrStand.Back).Select(m => RvrPeelPlan.At(m.Member))), $"{tier}: melee are not moved");
                    Assert.That(held.Select(s => s.Stand), Is.EqualTo(today.Select(s => s.Stand)), $"{tier}: the same people are placed");
                    Assert.That(RvrPositioning.Layout(members, enemy, tier, false, 50_000, errors: false, heldSpread: 0).Select(s => s.Spot),
                        Is.EqualTo(today.Select(s => s.Spot)), $"{tier}: 0 is today's");
                    Assert.That(RvrPositioning.Layout(members, enemy, tier, true, 50_000, errors: false, heldSpread: 450).Select(s => s.Spot),
                        Is.EqualTo(scatter.Select(s => s.Spot)), $"{tier}: on sight the plan's value is the scatter too");
                });
            }
        }

        private static RvrSlot BackSlot(Vector2 spot, bool healer = false) => new(null, RvrStand.Back, spot, healer, RvrSlotError.None);

        [Test]
        public void A_back_line_member_inside_the_held_spread_walks_in_contact_where_today_it_stays_and_the_reason_is_unchanged()
        {
            // 370 from another caster: outside 0.85 x 350 (today in contact), inside 0.85 x 450 (the held spread).
            Vector2 self = new(0, 0);
            IReadOnlyList<(Vector2, bool)> others = [(new Vector2(0, 370), false)];
            RvrSlot mine = BackSlot(new Vector2(0, -200));
            Assert.Multiple(() =>
            {
                Assert.That(RvrPositioning.NeedsMove(self, mine, null, 0, false, others), Is.EqualTo(RvrMoveReason.None), "today in contact");
                Assert.That(RvrPositioning.NeedsMove(self, mine, null, 0, false, others, heldSpread: 450), Is.EqualTo(RvrMoveReason.Spread), "held into contact");
                Assert.That(RvrPositioning.NeedsMove(self, mine, null, 0, true, others), Is.EqualTo(RvrMoveReason.Incoming), "today on sight");
                Assert.That(RvrPositioning.NeedsMove(self, mine, null, 0, true, others, heldSpread: 450), Is.EqualTo(RvrMoveReason.Incoming), "on sight with the plan: the same");
                Assert.That(RvrPositioning.NeedsMove(self, mine, null, 0, false, others, heldSpread: 0), Is.EqualTo(RvrMoveReason.None), "0 is today's");
                IReadOnlyList<(Vector2, bool)> far = [(new Vector2(0, 400), false)];
                Assert.That(RvrPositioning.NeedsMove(self, mine, null, 0, false, far, heldSpread: 450), Is.EqualTo(RvrMoveReason.None), "400 is outside 0.85 x 450");
                Assert.That(RvrPositioning.NeedsMove(self, BackSlot(self), null, 0, false, others, heldSpread: 450), Is.EqualTo(RvrMoveReason.None), "on its place");
                Assert.That(RvrPositioning.NeedsMove(self, new RvrSlot(null, RvrStand.Front, new Vector2(0, -200), false, RvrSlotError.None),
                    null, 0, false, others, heldSpread: 450), Is.EqualTo(RvrMoveReason.None), "melee are never sent");
            });
        }

        [Test]
        public void A_healers_cover_step_keeps_the_held_spread_too()
        {
            Vector2 at = new(0, 0);
            IReadOnlyList<(Vector2, bool)> others = [(new Vector2(400, 0), false)];
            Assert.Multiple(() =>
            {
                Assert.That(RvrPositioning.CoverKeepsSpread(at, false, others), Is.True, "today in contact: 400 is outside 350");
                Assert.That(RvrPositioning.CoverKeepsSpread(at, false, others, heldSpread: 450), Is.False, "held: 400 is inside 450");
                Assert.That(RvrPositioning.CoverKeepsSpread(at, true, others), Is.False, "today on sight");
                Assert.That(RvrPositioning.CoverKeepsSpread(at, false, others, heldSpread: 0), Is.True, "0 is today's");
                Assert.That(RvrPositioning.CoverKeepsSpread(at, false, null, heldSpread: 450), Is.True, "nobody else");
            });
        }

        [Test]
        public void The_cover_pick_skips_a_place_inside_the_held_spread_and_keeps_its_own()
        {
            Vector2 line = new(0, 0), spot = new(0, -900);
            Vector3 caster = new(0, 1800, 0);
            Vector2[] candidates = RvrPositioning.CoverCandidates(spot, line);
            static bool Near(Vector3 a, Vector2 b) => Vector2.Distance(new Vector2(a.X, a.Y), b) < 1;
            bool HidesFirst(Vector3 from, Vector3 to) => Near(from, new Vector2(caster.X, caster.Y)) && Near(to, candidates[1]);
            IReadOnlyList<(Vector2, bool)> others = [(candidates[1] + new Vector2(400, 0), false)];
            Vector2 Pick(float held) =>
                BotBrain.RvrCoverPick(new DOL.GS.Tests.Rehearsal.FlatNavmesh(1) { SightBlocked = HidesFirst }, null, caster, 0, spot, line, false, others, held);
            Assert.Multiple(() =>
            {
                Assert.That(Pick(0), Is.EqualTo(candidates[1]), "today: 400 from the other is outside the mez spread, the hidden place is taken");
                Assert.That(Pick(450), Is.EqualTo(spot), "held: inside 450 of the other, the healer keeps its own place");
            });
        }

        [Test]
        public void The_brain_hands_the_held_spread_to_the_layout_the_move_test_and_the_cover_pick()
        {
            string brain = File.ReadAllText(Path.Combine(GameServerRoot(), "bots", "BotBrain.RvrPositioning.cs"));
            Assert.Multiple(() =>
            {
                Assert.That(brain, Does.Contain("float heldSpread = RvrPositioning.HeldSpread(board, incoming, targeted);"));
                Assert.That(brain, Does.Contain("RvrPositioning.Layout(placed, enemy, tier, incoming, now, heldSpread: heldSpread)"), "the layout");
                Assert.That(brain, Does.Contain("RvrPositioning.NeedsMove(self, mine, line, front, incoming, others, heldSpread)"), "the move test");
                Assert.That(brain, Does.Contain("RvrCoverSpot(bot, board, spot, coverLine, incoming, others, heldSpread)"), "the cover step");
                Assert.That(brain, Does.Contain("RvrCoverPick(nav, zone, new Vector3(caster.X, caster.Y, caster.Z), bot.Z, spot, line, incoming, others, heldSpread)"), "the cover pick");
                Assert.That(brain, Does.Contain("RvrPositioning.CoverKeepsSpread(candidates[i], incoming, others, heldSpread)"), "the cover check");
                string companions = File.ReadAllText(Path.Combine(GameServerRoot(), "bots", "CompanionRvrFormation.cs")) +
                                    File.ReadAllText(Path.Combine(GameServerRoot(), "bots", "BotBrain.CompanionFormation.cs"));
                Assert.That(companions, Does.Not.Contain("heldSpread").And.Not.Contain("HeldSpread"), "companions are today's");
            });
        }

        // ================================ B. the peel ================================

        /// <summary>A healer (the charge) with an enemy melee fighter <paramref name="distance"/> away, not yet swinging.</summary>
        private static (RvrFightBoard Board, RvrCombatant Charge, RvrCombatant Tank, RvrCombatant Enemy) PeelBoard(
            RvrCounterRead counter, int distance, RvrTacticsProfile profile = RvrTacticsProfile.Field, RvrCombatant enemy = null,
            eCharacterClass enemyClass = eCharacterClass.Berserker, long builtAt = T0)
        {
            RvrCombatant tank = Head(eRealm.Albion, eCharacterClass.Armsman, 600, 0);
            RvrCombatant charge = Head(eRealm.Albion, eCharacterClass.Cleric, 0, 0);
            enemy ??= Head(eRealm.Midgard, enemyClass, distance, 0);
            return (Board([tank, charge], [enemy], counter, profile, builtAt), charge, tank, enemy);
        }

        [Test]
        public void A_melee_fighter_400_from_a_charge_is_peeled_under_the_plan_and_not_today_and_460_is_not()
        {
            Assert.Multiple(() =>
            {
                foreach ((string name, RvrGroupBuild o, RvrGroupBuild t, bool overlay, RvrCounterPlan plan) in AllPlans())
                {
                    int radius = plan.PeelCloseRadius > 0 ? plan.PeelCloseRadius : RvrPeelPlan.CloseRadius;
                    Assert.That(RvrPeelPlan.CloseRadiusOf(Board([], [], Read(plan))), Is.EqualTo(radius), name + ": the radius");
                    foreach (int distance in new[] { 299, 300, 301, 400, 449, 450, 451, 460 })
                    {
                        var (board, charge, _, enemy) = PeelBoard(Read(plan), distance);
                        RvrCombatant peeled = RvrPeelPlan.AttackerFor(board, charge.Living);
                        Assert.That(peeled?.Living, distance <= radius ? Is.SameAs(enemy.Living) : Is.Null, $"{name}: at {distance}");
                    }
                }
                foreach (RvrCounterRead none in new RvrCounterRead[] { null, Read(RvrBuildCounter.None) })
                {
                    var (board, charge, _, enemy) = PeelBoard(none, 400);
                    Assert.That(RvrPeelPlan.AttackerFor(board, charge.Living), Is.Null, "None: 400 is outside 300");
                    (board, charge, _, enemy) = PeelBoard(none, 300);
                    Assert.That(RvrPeelPlan.AttackerFor(board, charge.Living)?.Living, Is.SameAs(enemy.Living), "None: 300 is peeled");
                }
            });
        }

        [Test]
        public void A_plan_radius_past_the_leash_radius_is_held_at_it()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RvrPeelPlan.CloseRadiusOf(Board([], [], Read(Stealth with { PeelCloseRadius = 600 }))), Is.EqualTo(RvrPeelPlan.LeashRadius));
                Assert.That(RvrPeelPlan.CloseRadiusOf(Board([], [], Read(Stealth with { PeelCloseRadius = 380 }))), Is.EqualTo(380));
                Assert.That(RvrPeelPlan.CloseRadiusOf(Board([], [], Read(Bomb))), Is.EqualTo(RvrPeelPlan.CloseRadius), "a plan with no radius: 300");
            });
        }

        [Test]
        public void A_stale_plan_a_companions_board_and_the_players_group_peel_at_300()
        {
            Assert.Multiple(() =>
            {
                var (board, charge, _, _) = PeelBoard(Read(Stealth), 400, builtAt: T0 + RvrEnemyBuild.SeenMilliseconds);
                Assert.That(RvrPeelPlan.AttackerFor(board, charge.Living)?.Living, Is.Not.Null, "30 s old: still held");
                (board, charge, _, _) = PeelBoard(Read(Stealth), 400, builtAt: T0 + RvrEnemyBuild.SeenMilliseconds + 1);
                Assert.That(RvrPeelPlan.AttackerFor(board, charge.Living), Is.Null, "stale");
                Assert.That(RvrPeelPlan.CloseRadiusOf(board), Is.EqualTo(RvrPeelPlan.CloseRadius));
                foreach (RvrTacticsProfile profile in ScopedOut)
                {
                    (board, charge, _, _) = PeelBoard(Read(Stealth), 400, profile);
                    Assert.That(RvrPeelPlan.AttackerFor(board, charge.Living), Is.Null, profile.ToString());
                    Assert.That(RvrPeelPlan.CloseRadiusOf(board), Is.EqualTo(RvrPeelPlan.CloseRadius), profile.ToString());
                }
                Assert.That(RvrPeelPlan.CloseRadiusOf(null), Is.EqualTo(RvrPeelPlan.CloseRadius), "no board");
                Assert.That(RvrPeelPlan.AttackerFor(null, null), Is.Null, "no board");
            });
        }

        [Test]
        public void The_wider_radius_changes_only_the_close_melee_rule_never_a_caster_a_mezzed_fighter_or_the_nearer_tiers()
        {
            RvrCounterRead stealth = Read(Stealth);
            Assert.Multiple(() =>
            {
                var (board, charge, _, _) = PeelBoard(stealth, 400, enemyClass: eCharacterClass.Sorcerer);
                Assert.That(RvrPeelPlan.AttackerFor(board, charge.Living), Is.Null, "a caster 400 away is not a melee fighter");
                (board, charge, _, _) = PeelBoard(stealth, 400, enemy: Head(eRealm.Midgard, eCharacterClass.Berserker, 400, 0, control: RvrControlState.Mezzed));
                Assert.That(RvrPeelPlan.AttackerFor(board, charge.Living), Is.Null, "a mezzed fighter is never peeled");
                (board, charge, _, _) = PeelBoard(stealth, 400, enemyClass: eCharacterClass.Shadowblade);
                Assert.That(RvrPeelPlan.AttackerFor(board, charge.Living)?.Living, Is.Not.Null, "a stealther is a melee kind");
                // one on the charge in melee comes before a closer passer-by, as today
                RvrCombatant chargeHead = Head(eRealm.Albion, eCharacterClass.Cleric, 0, 0);
                RvrCombatant passer = Head(eRealm.Midgard, eCharacterClass.Berserker, 350, 0);
                RvrCombatant hitter = Head(eRealm.Midgard, eCharacterClass.Warrior, 200, 0, target: chargeHead.Living, fighting: true);
                RvrFightBoard two = Board([chargeHead], [passer, hitter], stealth);
                Assert.That(RvrPeelPlan.AttackerFor(two, chargeHead.Living)?.Living, Is.SameAs(hitter.Living), "in melee on the charge first");
                RvrFightBoard farTarget = Board([chargeHead], [passer, Head(eRealm.Midgard, eCharacterClass.Runemaster, 1_500, 0, target: chargeHead.Living)], stealth);
                Assert.That(RvrPeelPlan.AttackerFor(farTarget, chargeHead.Living)?.Living, Is.Not.SameAs(passer.Living), "anyone targeting it comes before a passer-by");
            });
        }

        [Test]
        public void The_protection_target_of_a_tank_reads_the_plans_radius_and_the_assignments_do_not_change()
        {
            Assert.Multiple(() =>
            {
                foreach (RvrCounterRead counter in new[] { Read(Stealth), Read(RvrBuildCounter.For(RvrGroupBuild.Balanced, RvrGroupBuild.BombGroup, true)), null })
                {
                    var (board, charge, tank, enemy) = PeelBoard(counter, 400);
                    RvrFightPlan plan = RvrPeelPlan.Protect(RvrFightPlan.Neutral(T0, board.State), board, RvrTacticsSwitches.AllOn, T0);
                    Assert.That(RvrPeelPlan.ChargeOf(plan, tank.Living), Is.SameAs(charge.Living), "the tank guards the healer");
                    Assert.That(RvrPeelPlan.ProtectionTargetFor(plan, board, tank.Living),
                        counter == null ? Is.Null : Is.SameAs(enemy.Living), counter == null ? "today: nobody inside 300" : "the plan: 400 is inside 450");
                }
                // identical assignments with and without the plan, over a larger group
                RvrCombatant[] tanks = [Head(eRealm.Albion, eCharacterClass.Armsman, 0, 0), Head(eRealm.Albion, eCharacterClass.Paladin, 100, 0),
                    Head(eRealm.Albion, eCharacterClass.Armsman, 200, 0)];
                RvrCombatant[] back = [Head(eRealm.Albion, eCharacterClass.Cleric, -300, 0), Head(eRealm.Albion, eCharacterClass.Cleric, -300, 100),
                    Head(eRealm.Albion, eCharacterClass.Sorcerer, -300, 200), Head(eRealm.Albion, eCharacterClass.Wizard, -300, 300)];
                List<RvrCombatant> members = [.. tanks, .. back];
                List<RvrCombatant> foes = [Head(eRealm.Midgard, eCharacterClass.Berserker, 1_500, 0)];
                RvrFightBoard withPlan = Board(members, foes, Read(Stealth)), without = Board(members, foes, null);
                (GameLiving, GameLiving)[] Jobs(RvrFightBoard board) => RvrPeelPlan.Protect(RvrFightPlan.Neutral(T0, board.State), board, RvrTacticsSwitches.AllOn, T0)
                    .Protect.Select(a => (a.Member, a.Subject)).ToArray();
                Assert.That(Jobs(withPlan), Is.EqualTo(Jobs(without)), "the guard stays on his assigned caster: assignments are the same");
                Assert.That(Jobs(without).Select(j => j.Item1), Is.EquivalentTo(tanks.Select(t => t.Living)),
                    "today every tank already has a charge when the back line has at least as many members as there are tanks");
            });
        }

        [Test]
        public void The_guards_peel_turn_and_the_protection_target_both_ask_the_boards_radius()
        {
            string peel = File.ReadAllText(Path.Combine(GameServerRoot(), "bots", "BotBrain.TankPeel.cs"));
            string plan = File.ReadAllText(Path.Combine(GameServerRoot(), "bots", "autonomous", "RvrPeelPlan.cs"));
            Assert.Multiple(() =>
            {
                Assert.That(peel, Does.Contain("RvrPeelPlan.AttackerFor(board, charge)"), "the peel turn");
                Assert.That(peel, Does.Not.Contain("RvrPeelPlan.AttackerOf("), "no call that leaves the radius at 300");
                Assert.That(peel, Does.Contain("RvrPeelPlan.ProtectionTargetFor(plan, board, Body)"), "the protection target");
                Assert.That(plan, Does.Contain("return AttackerFor(board, charge)?.Living;"), "the protection target reads the board's radius");
                Assert.That(plan, Does.Contain("AttackerOf(Find(board.Members, charge), board.Enemies, CloseRadiusOf(board))"));
            });
        }

        // ================================ C. True Sight ================================

        [Test]
        public void True_Sight_fires_under_the_plan_without_an_assassin_never_while_running_and_today_only_on_an_assassin()
        {
            Assert.Multiple(() =>
            {
                foreach (int assassins in new[] { 0, 1, 2 })
                    foreach (bool whileRead in new[] { false, true })
                        foreach (bool running in new[] { false, true })
                            Assert.That(RvrRealmActives.TrueSightWanted(assassins, whileRead, running), Is.EqualTo((assassins >= 1 || whileRead) && !running),
                                $"assassins {assassins}, plan {whileRead}, running {running}");
                foreach (int assassins in new[] { 0, 1, 2 })
                    foreach (bool running in new[] { false, true })
                        Assert.That(RvrRealmActives.TrueSightWanted(assassins, running), Is.EqualTo(assassins >= 1 && !running), "the two-argument rule is today's");
            });
        }

        [Test]
        public void A_boards_True_Sight_follows_its_own_plan_one_board_behind_and_only_for_a_gamebot_group()
        {
            List<RvrCombatant> ours = [Head(eRealm.Albion, eCharacterClass.Ranger), Head(eRealm.Albion, eCharacterClass.Cleric, 100)];
            List<RvrCombatant> theirs = [Head(eRealm.Midgard, eCharacterClass.Shaman, 1_500)];
            Assert.Multiple(() =>
            {
                foreach ((string name, RvrGroupBuild o, RvrGroupBuild t, bool overlay, RvrCounterPlan plan) in AllPlans())
                {
                    RvrFightBoard board = Board(ours, theirs, Read(plan));
                    Assert.That(RvrRealmActives.TrueSightWantedOn(board, 0, false), Is.EqualTo(plan.TrueSightWhileRead), name + ": no assassin seen");
                    Assert.That(RvrRealmActives.TrueSightWantedOn(board, 1, false), Is.True, name + ": an assassin strikes: as today");
                    Assert.That(RvrRealmActives.TrueSightWantedOn(board, 0, true), Is.False, name + ": running");
                    Assert.That(RvrRealmActives.TrueSightWantedOn(board, 1, true), Is.False, name + ": running, assassin");
                }
                foreach (RvrFightBoard today in new[]
                         {
                             null, Board(ours, theirs, null), Board(ours, theirs, Read(RvrBuildCounter.None)),
                             Board(ours, theirs, Read(Stealth), builtAt: T0 + RvrEnemyBuild.SeenMilliseconds + 1),
                             Board(ours, theirs, Read(Stealth), RvrTacticsProfile.Off), Board(ours, theirs, Read(Stealth), RvrTacticsProfile.PlayerGroup),
                         })
                {
                    Assert.That(RvrRealmActives.TrueSightWantedOn(today, 0, false), Is.False, "today: no assassin, no True Sight");
                    Assert.That(RvrRealmActives.TrueSightWantedOn(today, 1, false), Is.True, "today: an assassin strikes");
                    Assert.That(RvrRealmActives.TrueSightWantedOn(today, 1, true), Is.False, "today: running");
                }
                Assert.That(RvrRealmActives.TrueSightWantedOn(Board(ours, theirs, Read(Stealth), builtAt: T0 + RvrEnemyBuild.SeenMilliseconds), 0, false), Is.True,
                    "30 s old: still held");
            });
        }

        [Test]
        public void The_realm_active_look_asks_the_boards_plan_and_the_reuse_timer_and_the_cast_path_are_as_today()
        {
            string actives = File.ReadAllText(Path.Combine(GameServerRoot(), "bots", "autonomous", "RvrRealmActives.cs"));
            string abilities = File.ReadAllText(Path.Combine(GameServerRoot(), "bots", "autonomous", "AutonomousBotRealmAbilities.cs"));
            string danger = File.ReadAllText(Path.Combine(GameServerRoot(), "bots", "BotFightDanger.cs"));
            Assert.Multiple(() =>
            {
                Assert.That(actives, Does.Contain("return TrueSightWantedOn(board, EnemyAssassinsOnGroup(bot), bot.effectListComponent.ContainsEffectForEffectType(eEffect.TrueSight));"));
                Assert.That(actives, Does.Contain("TrueSightMilliseconds = 60_000"), "its length is as today");
                Assert.That(actives, Does.Contain("ECSGameEffectFactory.Create(new(bot, TrueSightMilliseconds, 1)"), "the same effect");
                Assert.That(abilities, Does.Contain("if (bot.GetSkillDisabledDuration(ability) > 0 || !Wanted(bot, ability.KeyName)) continue;"), "not again inside its reuse timer");
                Assert.That(abilities, Does.Contain("BotFightDanger.KeepsOwnTrigger(ability.KeyName)"), "the danger rule is by ability, as today");
                Assert.That(danger, Does.Contain("RvrRealmActives.TrueSight or RvrRealmActives.Vanish or RvrRealmActives.PerfectRecovery;"));
            });
        }

        // ---- the source -----------------------------------------------------------------------------------------------------------

        private static string GameServerRoot()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "the repository root above the test directory");
            return Path.Combine(dir, "source", "server", "GameServer");
        }
    }
}
