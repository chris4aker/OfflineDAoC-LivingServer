using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DOL.GS;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// TEMPORARY (#605, removed before the pull request is ready): the CI log shows a test's output only when it fails, so this
    /// one fails on purpose to print the rehearsal's rows with the old Repeatable settings (before) and the shipped settings
    /// (after), for the before and after numbers on the pull request.
    /// </summary>
    [TestFixture, NonParallelizable, Category("Rehearsal")]
    public sealed class UT_Diag605Temp
    {
        private static readonly int[] BombSeeds = [520, 521, 522, 523, 524, 525, 526, 527, 528, 529];

        private static string Bomb(string row) => Regex.Match(row, @"bomb=Alb:\[[^\]]*\]").Value;

        private static string Lone(IReadOnlyDictionary<string, object> settings)
        {
            var results = BombSeeds.Select(seed => RvrFightRehearsal.OpenField(seed, albionBombers: 1, settings: settings)).ToList();
            int ok = 0;
            foreach (var r in results)
            {
                var m = Regex.Match(r.Row, @"Alb:\[bombers=(\d+)(?: first=\S+ waited=(\S+) bombs=(\d+) on_mezzed=(\d+))?\]");
                if (m.Groups[2].Success && m.Groups[2].Value != "no" && int.Parse(m.Groups[4].Value) >= 1)
                    ok++;
            }
            return $"lone: waited_and_bombed_mezzed={ok}/10 errors={results.Sum(r => r.Errors)} | " +
                   string.Join(" | ", results.Select(r => Regex.Match(r.Row, @"seed=\d+").Value + " " + Bomb(r.Row)));
        }

        private static string Two(IReadOnlyDictionary<string, object> settings)
        {
            var results = BombSeeds.Select(seed => RvrFightRehearsal.OpenField(seed, albionBombers: 2, settings: settings)).ToList();
            long window = RvrBombPlan.SyncHoldMilliseconds + 1_000;
            int piles = 0, together = 0;
            foreach (var r in results)
            {
                var albion = r.Bombs.Where(b => b.Caster.Realm == eRealm.Albion).ToList();
                RvrBombCast pile = albion.FirstOrDefault(b => b.Mezzed >= RvrBombPlan.MinimumMezzed);
                if (pile == null)
                    continue;
                piles++;
                bool partner = albion.Any(b => b.Caster != pile.Caster && System.Math.Abs(b.At - pile.At) <= window);
                bool held = r.BombHolds.Any(h => h.Bomber.Realm == eRealm.Albion && h.At <= pile.At && pile.At - h.At <= window);
                if (partner || held)
                    together++;
            }
            return $"two: piles={piles} together={together} errors={results.Sum(r => r.Errors)} | " +
                   string.Join(" | ", results.Select(r => Regex.Match(r.Row, @"seed=\d+").Value + " " + Bomb(r.Row)));
        }

        [Test]
        public void PrintBeforeAndAfter()
        {
            var text = new StringBuilder();
            foreach ((string label, IReadOnlyDictionary<string, object> settings) in new[] { ("BEFORE", RvrFightRehearsal.Repeatable), ("AFTER", (IReadOnlyDictionary<string, object>)null) })
            {
                var a = RvrFightRehearsal.OpenField(520, settings: settings);
                var b = RvrFightRehearsal.OpenField(520, settings: settings);
                text.AppendLine($"{label} s1 {a.Row}");
                text.AppendLine($"{label} s1 repeat={(a.Row == b.Row ? "same" : "differs: " + b.Row)} {RvrFightRecorder.FirstDifference(a.Trace, b.Trace)}");
                text.AppendLine($"{label} s1 opening Alb={a.Albion} Mid={a.Midgard} errors={a.Errors + b.Errors}");
                var s = RvrFightRehearsal.Storm(520, settings: settings);
                var t = RvrFightRehearsal.Storm(520, settings: settings);
                text.AppendLine($"{label} s2 {s.Row}");
                text.AppendLine($"{label} s2 repeat={(s.Row == t.Row ? "same" : "differs: " + t.Row)} {RvrFightRecorder.FirstDifference(s.Trace, t.Trace)}");
                text.AppendLine($"{label} {Lone(settings)}");
                text.AppendLine($"{label} {Two(settings)}");
                var bg = RvrFightRehearsal.Battlegroup(520, settings: settings);
                text.AppendLine($"{label} s5 {bg.Row} errors={bg.Errors}");
                var z = RvrFightRehearsal.Zerg(520, settings: settings);
                text.AppendLine($"{label} s6 {z.Row} errors={z.Errors}");
                var bgbg = RvrFightRehearsal.BattlegroundBattlegroup(520, settings: settings);
                text.AppendLine($"{label} s7 {bgbg.Row} errors={bgbg.Errors}");
                var mu = RvrFightRehearsal.MusterGroups(520, settings);
                text.AppendLine($"{label} s4 {mu.Row} errors={mu.Errors}");
            }
            Assert.Fail("DIAG605 (temporary, prints the rows)\n" + text);
        }
    }
}
