using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using DOL.GS;
using NUnit.Framework;
using static DOL.UnitTests.RvrFieldTestKit;

namespace DOL.UnitTests
{
    /// <summary>
    /// #604 step 1: the callable fight events (RvrFightVoice.Events) read from a pair of fight boards. Every event needs its
    /// fact on the boards (an enemy, a member, the plan's call or stance, or a death the builder saw); none is invented.
    /// Pure rules on boards of plain records, plus the log row's sampling and a source pin for the wiring. Tests only:
    /// nothing here has been seen in game.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class UT_RvrFightVoice604 : DutyLeaseFixture
    {
        private const long T0 = 100_000;
        private static readonly HashSet<long> NoDeaths = [];

        private static List<RvrVoiceEvent> Events(RvrFightBoard previous, RvrFightBoard board, IReadOnlySet<long> dead = null,
            IReadOnlyList<RvrFrontierPoi> spots = null) =>
            RvrFightVoice.Events(previous, board, dead ?? NoDeaths, spots ?? []).ToList();

        private static List<RvrCombatant> Us() =>
            [Head(eRealm.Albion, eCharacterClass.Armsman), Head(eRealm.Albion, eCharacterClass.Cleric, -200)];

        private static RvrCombatant Caster(int power) =>
            Head(eRealm.Albion, eCharacterClass.Sorcerer, -300) with { UsesPower = true, PowerPercent = power };

        private static RvrCombatant Pet(eRealm realm) =>
            Head(realm, eCharacterClass.Unknown, 500) with { IsPet = true, Role = RvrRole.Pet };

        private static RvrFrontierPoi Spot(string id, float x, float y, ushort region = 51) =>
            new() { Id = id, Label = id, Region = region, Position = new Vector3(x, y, 0), Kind = RvrSpotKind.Chokepoint };

        private static string Code(params string[] parts)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null);
            return File.ReadAllText(Path.Combine(new[] { dir, "source", "server", "GameServer" }.Concat(parts).ToArray())).Replace("\r\n", "\n");
        }

        // ---- inc ---------------------------------------------------------------------------------------------------------

        [Test]
        public void An_inc_names_the_realm_and_the_true_head_count_pets_left_out()
        {
            List<RvrCombatant> us = Us();
            RvrFightBoard before = Board(T0, us, []);
            RvrFightBoard after = Board(T0 + 1_000, us,
                [Foe(eRealm.Midgard, eCharacterClass.Warrior), Foe(eRealm.Midgard, eCharacterClass.Healer), Foe(eRealm.Midgard, eCharacterClass.Runemaster), Pet(eRealm.Midgard)]);
            List<RvrVoiceEvent> events = Events(before, after);
            Assert.That(events, Has.Count.EqualTo(1));
            Assert.That(events[0].Kind, Is.EqualTo(RvrVoiceKind.Inc));
            Assert.That(events[0].Realm, Is.EqualTo(eRealm.Midgard));
            Assert.That(events[0].Count, Is.EqualTo(3));
        }

        [Test]
        public void No_inc_without_an_enemy_on_the_board_or_for_a_realm_already_in_view()
        {
            List<RvrCombatant> us = Us();
            RvrFightBoard empty = Board(T0, us, []);
            Assert.That(Events(empty, Board(T0 + 1_000, us, [])), Is.Empty, "no enemy, no inc");
            Assert.That(Events(empty, Board(T0 + 1_000, us, [Pet(eRealm.Hibernia)])), Is.Empty, "a pet alone is not an inc");
            RvrFightBoard one = Board(T0, us, [Foe(eRealm.Midgard, eCharacterClass.Warrior)]);
            RvrFightBoard two = Board(T0 + 1_000, us, [Foe(eRealm.Midgard, eCharacterClass.Warrior), Foe(eRealm.Midgard, eCharacterClass.Skald)]);
            Assert.That(Events(one, two).Where(e => e.Kind == RvrVoiceKind.Inc), Is.Empty, "Midgard was already in view");
        }

        [Test]
        public void Each_new_realm_is_its_own_inc()
        {
            List<RvrCombatant> us = Us();
            RvrFightBoard before = Board(T0, us, [Foe(eRealm.Midgard, eCharacterClass.Warrior)]);
            RvrFightBoard after = Board(T0 + 1_000, us, [Foe(eRealm.Midgard, eCharacterClass.Warrior), Foe(eRealm.Hibernia, eCharacterClass.Hero), Foe(eRealm.Hibernia, eCharacterClass.Druid)]);
            List<RvrVoiceEvent> incs = Events(before, after).Where(e => e.Kind == RvrVoiceKind.Inc).ToList();
            Assert.That(incs, Has.Count.EqualTo(1));
            Assert.That(incs[0].Realm, Is.EqualTo(eRealm.Hibernia));
            Assert.That(incs[0].Count, Is.EqualTo(2));
        }

        [Test]
        public void An_inc_is_placed_at_the_nearest_check_spot_in_range_of_the_same_region()
        {
            List<RvrCombatant> us = Us();
            RvrFightBoard after = Board(T0, us, [Foe(eRealm.Midgard, eCharacterClass.Warrior, 1_000, 0)]);
            RvrFrontierPoi near = Spot("hw-mmg", 2_000, 0), far = Spot("hw-far", 1_000 + RvrFightVoice.PlaceRadius + 500, 0),
                elsewhere = Spot("ow-amg", 1_000, 0, region: 1);
            Assert.That(Events(null, after, spots: [far, near, elsewhere]).Single().Place, Is.SameAs(near));
            Assert.That(Events(null, after, spots: [far, elsewhere]).Single().Place, Is.Null, "no spot in range of that region: no place");
        }

        // ---- assist ------------------------------------------------------------------------------------------------------

        [Test]
        public void An_assist_is_the_main_assists_new_call_on_an_enemy_of_the_board()
        {
            List<RvrCombatant> us = Us();
            RvrCombatant warrior = Foe(eRealm.Midgard, eCharacterClass.Warrior), healer = Foe(eRealm.Midgard, eCharacterClass.Healer);
            RvrFightBoard before = Board(T0, us, [warrior, healer]);
            RvrFightBoard after = Board(T0 + 1_000, us, [warrior, healer]) with
            {
                Plan = RvrFightPlan.None with { MainAssist = us[0].Living, CalledTarget = healer.Living, CalledAt = T0 + 1_000 },
            };
            RvrVoiceEvent assist = Events(before, after).Single(e => e.Kind == RvrVoiceKind.Assist);
            Assert.That(assist.Subject.Key, Is.EqualTo(healer.Key));
            Assert.That(assist.Caller.Key, Is.EqualTo(us[0].Key));

            RvrFightBoard held = after with { BuiltAt = T0 + 2_000 };
            Assert.That(Events(after, held).Where(e => e.Kind == RvrVoiceKind.Assist), Is.Empty, "a held call is not called again");
        }

        [Test]
        public void No_assist_for_a_target_off_the_board_or_without_a_main_assist()
        {
            List<RvrCombatant> us = Us();
            RvrCombatant warrior = Foe(eRealm.Midgard, eCharacterClass.Warrior), gone = Foe(eRealm.Midgard, eCharacterClass.Healer);
            RvrFightBoard before = Board(T0, us, [warrior]);
            RvrFightBoard offBoard = Board(T0 + 1_000, us, [warrior]) with
            {
                Plan = RvrFightPlan.None with { MainAssist = us[0].Living, CalledTarget = gone.Living },
            };
            RvrFightBoard noAssist = Board(T0 + 1_000, us, [warrior]) with { Plan = RvrFightPlan.None with { CalledTarget = warrior.Living } };
            Assert.That(Events(before, offBoard).Where(e => e.Kind == RvrVoiceKind.Assist), Is.Empty);
            Assert.That(Events(before, noAssist).Where(e => e.Kind == RvrVoiceKind.Assist), Is.Empty);
        }

        // ---- deaths ------------------------------------------------------------------------------------------------------

        [Test]
        public void A_kill_is_a_fought_enemy_that_left_the_board_dead()
        {
            List<RvrCombatant> us = Us();
            RvrCombatant fought = Foe(eRealm.Midgard, eCharacterClass.Warrior);
            RvrCombatant watcher = Head(eRealm.Midgard, eCharacterClass.Hunter, 900);
            RvrCombatant hidden = Foe(eRealm.Midgard, eCharacterClass.Shadowblade);
            RvrFightBoard before = Board(T0, us, [fought, watcher, hidden]);
            RvrFightBoard after = Board(T0 + 1_000, us, []);
            List<RvrVoiceEvent> kills = Events(before, after, dead: new HashSet<long> { fought.Key, watcher.Key }).Where(e => e.Kind == RvrVoiceKind.Kill).ToList();
            Assert.That(kills.Select(e => e.Subject.Key), Is.EqualTo(new[] { fought.Key }),
                "the watcher was not fought, the stealther left alive");
        }

        [Test]
        public void A_rez_call_is_a_member_that_left_the_board_dead()
        {
            List<RvrCombatant> us = Us();
            RvrCombatant enemy = Foe(eRealm.Midgard, eCharacterClass.Warrior);
            RvrFightBoard before = Board(T0, us, [enemy]);
            RvrFightBoard after = Board(T0 + 1_000, [], [enemy]);
            List<RvrVoiceEvent> rez = Events(before, after, dead: new HashSet<long> { us[1].Key }).Where(e => e.Kind == RvrVoiceKind.NeedRez).ToList();
            Assert.That(rez.Select(e => e.Subject.Key), Is.EqualTo(new[] { us[1].Key }), "the tank left the board alive (another region)");
        }

        [Test]
        public void DeadOn_reads_the_live_objects_of_the_board_before()
        {
            List<RvrCombatant> us = Us();
            RvrCombatant enemy = Foe(eRealm.Midgard, eCharacterClass.Warrior);
            RvrFightBoard before = Board(T0, us, [enemy]);
            ((DutyLeaseTestKit.Bot)enemy.Living).Alive = false;
            ((DutyLeaseTestKit.Bot)us[1].Living).Alive = false;
            Assert.That(RvrFightVoice.DeadOn(before), Is.EquivalentTo(new[] { enemy.Key, us[1].Key }));
            Assert.That(RvrFightVoice.DeadOn(null), Is.Null);
        }

        // ---- control and power -------------------------------------------------------------------------------------------

        [Test]
        public void Control_taken_and_ended_on_a_member_are_events_with_its_kind()
        {
            RvrCombatant tank = Head(eRealm.Albion, eCharacterClass.Armsman), cleric = Head(eRealm.Albion, eCharacterClass.Cleric, -200);
            RvrCombatant enemy = Foe(eRealm.Midgard, eCharacterClass.Warrior);
            RvrFightBoard free = Board(T0, [tank, cleric], [enemy]);
            RvrFightBoard mezzed = Board(T0 + 1_000, [tank, cleric with { Control = RvrControlState.Mezzed }], [enemy]);
            RvrFightBoard freed = Board(T0 + 2_000, [tank, cleric], [enemy]);

            RvrVoiceEvent taken = Events(free, mezzed).Single();
            Assert.That(taken.Kind, Is.EqualTo(RvrVoiceKind.Controlled));
            Assert.That(taken.Control, Is.EqualTo(RvrControlState.Mezzed));
            Assert.That(taken.Subject.Key, Is.EqualTo(cleric.Key));

            RvrVoiceEvent ended = Events(mezzed, freed).Single();
            Assert.That(ended.Kind, Is.EqualTo(RvrVoiceKind.Freed));
            Assert.That(ended.Control, Is.EqualTo(RvrControlState.Mezzed));
            Assert.That(Events(mezzed, mezzed with { BuiltAt = T0 + 2_000 }), Is.Empty, "still mezzed: nothing new");
        }

        [Test]
        public void Oom_is_crossing_the_threshold_in_a_fight()
        {
            RvrCombatant tank = Head(eRealm.Albion, eCharacterClass.Armsman);
            RvrCombatant full = Caster(60);
            RvrCombatant enemy = Foe(eRealm.Midgard, eCharacterClass.Warrior);
            RvrCombatant low = full with { PowerPercent = RvrFightVoice.OomPercent - 1 };
            RvrFightBoard before = Board(T0, [tank, full], [enemy]);
            RvrFightBoard after = Board(T0 + 1_000, [tank, low], [enemy]);
            Assert.That(Events(before, after).Single().Kind, Is.EqualTo(RvrVoiceKind.Oom));
            Assert.That(Events(after, after with { BuiltAt = T0 + 2_000 }), Is.Empty, "already low: called once");
            Assert.That(Events(Board(T0, [tank, full], []), Board(T0 + 1_000, [tank, low], [])), Is.Empty, "no enemy in view: no oom");
        }

        // ---- stance ------------------------------------------------------------------------------------------------------

        [Test]
        public void Retreat_and_regroup_are_stance_changes_of_the_main_body()
        {
            List<RvrCombatant> us = Us();
            RvrFightBoard engaged = Board(T0, us, []);
            RvrFightBoard retreat = Board(T0 + 1_000, us, []) with { Plan = RvrFightPlan.None with { Stance = RvrStance.Retreat } };
            var rally = new Vector3(3_000, 0, 0);
            RvrFightBoard regroup = Board(T0 + 2_000, us, []) with
            {
                Plan = RvrFightPlan.None with { Stance = RvrStance.Regroup, RallyPoint = rally, RallyRegion = 51 },
            };
            RvrFrontierPoi gate = Spot("hw-mmg", 3_500, 0);

            Assert.That(Events(engaged, retreat).Single().Kind, Is.EqualTo(RvrVoiceKind.Retreat));
            Assert.That(Events(retreat, retreat with { BuiltAt = T0 + 1_500 }), Is.Empty, "the same stance is not called again");
            RvrVoiceEvent call = Events(retreat, regroup, spots: [gate]).Single();
            Assert.That(call.Kind, Is.EqualTo(RvrVoiceKind.Regroup));
            Assert.That(call.At, Is.EqualTo(rally));
            Assert.That(call.Place, Is.SameAs(gate));
            Assert.That(Events(engaged, retreat with { MainBody = false }), Is.Empty, "a split-off board has no stance");
        }

        // ---- stale pairs -------------------------------------------------------------------------------------------------

        [Test]
        public void A_stale_or_other_region_pair_is_not_compared_member_by_member()
        {
            RvrCombatant tank = Head(eRealm.Albion, eCharacterClass.Armsman), cleric = Head(eRealm.Albion, eCharacterClass.Cleric, -200);
            RvrCombatant enemy = Foe(eRealm.Midgard, eCharacterClass.Warrior);
            RvrFightBoard before = Board(T0, [tank, cleric], [enemy]);
            RvrFightBoard late = Board(T0 + RvrFightVoice.PairGapMilliseconds + 1, [tank], []);
            Assert.That(Events(before, late, dead: new HashSet<long> { cleric.Key, enemy.Key }), Is.Empty, "deaths across a gap are stale");

            RvrFightBoard otherRegion = RvrFightBoard.Build(T0 + 1_000, 1, eRealm.Albion, [tank, cleric], [enemy]);
            Assert.That(Events(before, otherRegion).Select(e => e.Kind), Is.EqualTo(new[] { RvrVoiceKind.Inc }),
                "a board of another region is a fresh start: its enemies are an inc");
        }

        // ---- the log row -------------------------------------------------------------------------------------------------

        [Test]
        public void The_row_is_sampled_per_kind_and_counts_what_it_skipped()
        {
            var holder = new RvrFightBoards.Holder();
            Assert.That(holder.TakeVoiceTurn(RvrVoiceKind.Inc, T0, out int skipped), Is.True);
            Assert.That(skipped, Is.Zero);
            Assert.That(holder.TakeVoiceTurn(RvrVoiceKind.Inc, T0 + 1_000, out _), Is.False);
            Assert.That(holder.TakeVoiceTurn(RvrVoiceKind.Inc, T0 + 2_000, out _), Is.False);
            Assert.That(holder.TakeVoiceTurn(RvrVoiceKind.Kill, T0 + 2_000, out _), Is.True, "each kind has its own clock");
            Assert.That(holder.TakeVoiceTurn(RvrVoiceKind.Inc, T0 + RvrFightBoards.VoiceLogGapMilliseconds, out skipped), Is.True);
            Assert.That(skipped, Is.EqualTo(2));
        }

        [Test]
        public void The_row_names_kinds_never_names()
        {
            RvrCombatant player = new()
            {
                Living = DutyLeaseTestKit.RealPlayer(eRealm.Midgard), Key = 42, Realm = eRealm.Midgard, Class = eCharacterClass.Healer,
                IsPlayer = true, TargetsGroup = true,
            };
            RvrFightBoard board = Board(T0, Us(), [player]);
            string row = RvrFightVoice.Describe(7, board, new RvrVoiceEvent(RvrVoiceKind.Kill) { Subject = player }, 3);
            Assert.That(row, Does.StartWith("RVR_VOICE_EVENT group=7 realm=Albion region=51 kind=Kill channel=group subject=player subjectId=0 class=Healer"));
            Assert.That(row, Does.Contain("skipped=3"));
            Assert.That(RvrFightVoice.ControlLabel(RvrControlState.Mezzed | RvrControlState.Stunned), Is.EqualTo("Mezzed+Stunned"));
            string describe = Code("bots", "autonomous", "RvrFightVoice.cs");
            Assert.That(describe, Does.Not.Contain(".Name"), "the row reads no names");
        }

        [Test]
        public void The_board_builder_publishes_the_events_and_Get_logs_them()
        {
            string code = Code("bots", "autonomous", "RvrFightBoards.cs");
            Assert.That(code, Does.Contain("Voice = RvrFightVoice.Events(previous, board, RvrFightVoice.DeadOn(previous), SpotsOf(board.RegionId))"));
            Assert.That(code, Does.Contain("holder.TakeVoiceTurn(voice.Kind, board.BuiltAt, out int skipped)"));
            Assert.That(code, Does.Contain("Log.Info(RvrFightVoice.Describe(groupId, board, voice, skipped, battlegroup != null ? \"bg\" : \"group\"))"));
        }
    }
}
