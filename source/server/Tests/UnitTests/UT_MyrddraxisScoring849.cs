using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;
using Verdict = DOL.GS.RealmRaidDungeonRoute.AttemptVerdict;

namespace DOL.UnitTests
{
    /// <summary>
    /// #849: a Myrddraxis attempt in which every raider died scores as a wipe. Owner's PC, rc.3 (1226c04e, 2026-11-29):
    /// attempts dungeon-hibernia-fomor.6-.9 had died equal to engaged (64/64, 48/48, 57/57, 76/76) but were judged on
    /// fallen=14, 13, 20 and 21 and addsLowest=100, while the Second Head reached 58, 55, 40 and 12%: all four broke-off.
    /// The route fought the heads with a head as its target, and the attempt's notes (fallen, the heads' lows) were taken
    /// only by the muster's fight tick, which runs with the boss as the target. Now an attempt whose boss has ordered adds is
    /// noted every route turn (<see cref="RealmRaidDungeonRoute.NotesAttemptEveryTick"/>). Scoring rules unchanged. Tests only.
    /// </summary>
    [TestFixture]
    public class UT_MyrddraxisScoring849
    {
        private sealed class Raider
        {
            public bool Fallen;
        }

        private static readonly object Head2 = new(), Head3 = new(), Head4 = new(), Head5 = new();

        /// <summary>
        /// The fomor.9 attempt, replayed the way the route keeps its notes: 76 raiders pulled, the Second Head worn down to 12%
        /// over the fight while every raider dies (each is dead or walking back for a few turns, then back in), and by the time
        /// the heads leave combat everyone is alive again and the head has healed to full. <paramref name="notedEveryTurn"/>:
        /// whether the attempt's notes are taken during the head fight (#849), or only at the pull and the end (rc.3).
        /// </summary>
        private static (int Engaged, int Fallen, RaidOrderedAddProgress.Scored Judged) ReplayFomor9(bool notedEveryTurn)
        {
            const int engaged = 76;
            Raider[] raiders = Enumerable.Range(0, engaged).Select(_ => new Raider()).ToArray();
            var fellDuring = new HashSet<Raider>();
            var adds = new RaidOrderedAddProgress();
            adds.Begin(4);
            foreach (object head in new[] { Head2, Head3, Head4, Head5 }) adds.Note(head, true, 100);

            int head2 = 100;
            // 38 turns of head fight: two raiders fall each turn and are back two turns later; the head loses 2-3% a turn.
            for (int turn = 0; turn < 38; turn++)
            {
                foreach (Raider r in raiders) r.Fallen = false;
                for (int i = Math.Max(0, turn * 2 - 2); i < Math.Min(engaged, turn * 2 + 2); i++) raiders[i].Fallen = true;
                head2 = Math.Max(12, head2 - 3);
                if (RealmRaidDungeonRoute.NotesAttemptEveryTick(true, adds.Tracking) && notedEveryTurn)
                {
                    foreach (Raider r in raiders.Where(r => r.Fallen)) fellDuring.Add(r);
                    adds.Note(Head2, true, head2);
                }
            }
            // The heads leave combat: the released raiders are back and alive, the Second Head heals to full (02:17:22).
            foreach (Raider r in raiders) r.Fallen = false;
            int[] back = [100, 100, 100, 100];
            foreach (object head in new[] { Head2, Head3, Head4, Head5 }) adds.Note(head, true, 100);
            int fallen = RealmRaidDungeonRoute.AttemptFallen(raiders, fellDuring, r => r.Fallen);
            return (engaged, fallen, adds.Score(100, 99, back));
        }

        [Test]
        public void AMyrddraxisAttemptWhereEveryRaiderDiedScoresAWipe() => Assert.Multiple(() =>
        {
            var (engaged, fallen, judged) = ReplayFomor9(notedEveryTurn: true);
            Assert.That(fallen, Is.EqualTo(engaged), "every raider fell in the attempt");
            Assert.That(judged.AddsLowest, Is.EqualTo(12), "addsLowest: the Second Head's 12%");
            Assert.That(RealmRaidDungeonRoute.Judge(engaged, fallen, judged.Now, judged.Lowest, 96, 0), Is.EqualTo(Verdict.Wipe),
                "a try, which calls the Special Forces");
            Assert.That(RealmRaidDungeonRoute.Judge(engaged, fallen, judged.Now, judged.Lowest, 96, 1), Is.EqualTo(Verdict.Wipe),
                "a free reset never applies when most of the raid fell");
            Assert.That(AutonomousRealmRaid.WipeCallsSpecialForces(1), Is.True);
        });

        [Test]
        public void WithoutTheNotesDuringTheHeadFightTheSameAttemptBrokeOff() => Assert.Multiple(() =>
        {
            // rc.3: the notes were taken only at the pull and at the end, so nobody was seen fallen and the head never low.
            var (engaged, fallen, judged) = ReplayFomor9(notedEveryTurn: false);
            Assert.That(fallen, Is.LessThan(engaged / 2));
            Assert.That(judged.AddsLowest, Is.EqualTo(100));
            Assert.That(RealmRaidDungeonRoute.Judge(engaged, fallen, judged.Now, judged.Lowest, 96, 0), Is.EqualTo(Verdict.NoWipe),
                "the rc.3 broke-off");
        });

        [Test]
        public void TheHeadsAloneMakeATryWhenFewerThanHalfFell() => Assert.Multiple(() =>
        {
            // #773's rule still holds through the per-turn notes: 30 of 80 fell, the Second Head worn to 40% and healed.
            var adds = new RaidOrderedAddProgress();
            adds.Begin(4);
            foreach (object head in new[] { Head2, Head3, Head4, Head5 }) adds.Note(head, true, 100);
            foreach (int hp in new[] { 90, 70, 55, 40, 60, 100 }) adds.Note(Head2, true, hp);
            RaidOrderedAddProgress.Scored judged = adds.Score(100, 100, [100, 100, 100, 100]);
            Assert.That(judged.AddsLowest, Is.EqualTo(40));
            Assert.That(RealmRaidDungeonRoute.Judge(80, 30, judged.Now, judged.Lowest, 85, 0), Is.EqualTo(Verdict.Wipe));
            Assert.That(RealmRaidDungeonRoute.Judge(80, 10, judged.Now, judged.Lowest, 85, 0), Is.EqualTo(Verdict.FreeReset));
        });

        [Test]
        public void OnlyAnOpenAttemptOnABossWithOrderedAddsIsNotedEveryTurn() => Assert.Multiple(() =>
        {
            Assert.That(RealmRaidDungeonRoute.NotesAttemptEveryTick(true, true), Is.True);
            Assert.That(RealmRaidDungeonRoute.NotesAttemptEveryTick(false, true), Is.False, "no attempt open");
            Assert.That(RealmRaidDungeonRoute.NotesAttemptEveryTick(true, false), Is.False, "a boss without ordered adds: as before");
            Assert.That(RealmRaidDungeonRoute.NotesAttemptEveryTick(false, false), Is.False);
            // A boss without ordered adds never tracks any, so its attempt keeps the muster's notes only and the same verdicts.
            var none = new RaidOrderedAddProgress();
            none.Begin(0);
            Assert.That(none.Tracking, Is.False);
            Assert.That(RealmRaidDungeonRoute.NotesAttemptEveryTick(true, none.Tracking), Is.False);
            foreach (var (engaged, fallen, now, lowest, raid) in new[] { (80, 30, 100, 100, 85), (80, 40, 100, 100, 85), (80, 10, 100, 60, 85),
                         (80, 30, 100, 60, 85), (20, 15, 100, 100, 85), (54, 0, 100, 14, 0), (68, 2, 100, 68, 87), (80, 30, 50, 40, 85) })
            {
                RaidOrderedAddProgress.Scored judged = none.Score(now, lowest, []);
                Assert.That((judged.Now, judged.Lowest), Is.EqualTo((now, lowest)), "the boss's own health, untouched");
                bool wipe = RealmRaidDungeonRoute.IsWipe(engaged, fallen, now, lowest);
                Verdict before = !wipe ? Verdict.NoWipe
                    : RealmRaidDungeonRoute.IsResetWithRaidStanding(engaged, fallen, now, lowest) ? Verdict.FreeReset
                    : !RealmRaidDungeonRoute.IsWipe(engaged, fallen, now, lowest, raid) ? Verdict.Skirmish : Verdict.Wipe;
                Assert.That(RealmRaidDungeonRoute.Judge(engaged, fallen, judged.Now, judged.Lowest, raid, 0), Is.EqualTo(before),
                    $"{engaged}/{fallen} {now}/{lowest}");
            }
        });

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        [Test]
        public void TheRouteNotesTheAttemptEveryTurnAndLooksUpTheHeadsOnTheAttemptsBoss()
        {
            string route = Source("source/server/GameServer/bots/autonomous/RealmRaidDungeonRoute.cs");
            Assert.Multiple(() =>
            {
                Assert.That(route, Does.Contain(
                        "if (NotesAttemptEveryTick(_musterEngaged, _orderedAdds.Tracking)) { NoteFallen(); NoteOrderedAdds(); }"),
                    "every route turn notes an open ordered-adds attempt");
                Assert.That(Regex.Matches(route, @"NotesAttemptEveryTick\(_musterEngaged").Count, Is.EqualTo(1));
                Assert.That(route, Does.Contain("private void AdvanceCore("), "the hook's method");
                int core = route.IndexOf("private void AdvanceCore(", StringComparison.Ordinal);
                int hook = route.IndexOf("if (NotesAttemptEveryTick(_musterEngaged", StringComparison.Ordinal);
                int muster = route.IndexOf("MusterForFinal(participants, now)", core, StringComparison.Ordinal);
                Assert.That(hook, Is.GreaterThan(core).And.LessThan(muster),
                    "in AdvanceCore, before the target-dependent paths (the head is the target during the head fight)");
                Assert.That(route, Does.Contain("_orderedAddsBoss = _target; _attemptLowestPercent = _target.HealthPercent; _orderedAdds.Begin(LiveOrderedAdds().Length);"),
                    "the pull remembers the attempt's boss before it counts its heads");
                Assert.That(route, Does.Contain("EpicEncounterTactics.LiveRequiredAdds(_orderedAddsBoss, _live)"),
                    "the heads are looked up on the attempt's boss, not on the route's target");
                Assert.That(route, Does.Not.Contain("EpicEncounterTactics.LiveRequiredAdds(_target, _live) : []"));
            });
        }
    }
}
