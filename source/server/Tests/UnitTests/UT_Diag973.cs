using System;
using System.Collections.Generic;
using System.Linq;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>#973 diagnostic (tmp branch only): each scenario many times in one process; where each run parts from the first.</summary>
    [TestFixture, NonParallelizable, Category("Rehearsal")]
    public sealed class UT_Diag973
    {
        private static int Runs => int.TryParse(Environment.GetEnvironmentVariable("DIAG973_RUNS"), out int n) ? n : 20;

        private static void Compare(string name, Func<(string Row, IReadOnlyList<string> Trace)> run, int runs, bool verbose)
        {
            RvrFightRecorder.Verbose = verbose;
            try
            {
                var first = run();
                int parted = 0;
                TestContext.Progress.WriteLine($"{name} run 0: {first.Trace.Count} lines");
                for (int i = 1; i < runs; i++)
                {
                    var again = run();
                    string diff = RvrFightRecorder.FirstDifference(first.Trace, again.Trace);
                    bool sameRow = again.Row == first.Row;
                    TestContext.Progress.WriteLine($"{name} run {i}: row {(sameRow ? "same" : "DIFFERS")} trace {(diff == null ? "same" : "PARTS")}");
                    if (diff == null && sameRow)
                        continue;
                    parted++;
                    TestContext.Out.WriteLine($"=== {name} run {i}: {diff}");
                    int count = Math.Min(first.Trace.Count, again.Trace.Count), at = 0;
                    while (at < count && first.Trace[at] == again.Trace[at])
                        at++;
                    for (int k = Math.Max(0, at - 60); k < Math.Min(count, at + 40); k++)
                        if (first.Trace[k] == again.Trace[k])
                            TestContext.Out.WriteLine($"  = {k}: {first.Trace[k]}");
                        else
                            TestContext.Out.WriteLine($"  1 {k}: {first.Trace[k]}\n  2 {k}: {again.Trace[k]}");
                    if (!sameRow)
                        TestContext.Out.WriteLine($"  row1 {first.Row}\n  row2 {again.Row}");
                }
                TestContext.Progress.WriteLine($"{name}: {parted} of {runs - 1} repeats parted");
                Assert.That(parted, Is.Zero, $"{name}: {parted} of {runs - 1} repeats parted");
            }
            finally
            {
                RvrFightRecorder.Verbose = false;
            }
        }

        [Test]
        public void OpenFieldVerbose() => Compare("open_field", () =>
        {
            var r = RvrFightRehearsal.OpenField(520);
            return (r.Row, r.Trace);
        }, Runs, true);

        [Test]
        public void OpenFieldPlain() => Compare("open_field_plain", () =>
        {
            var r = RvrFightRehearsal.OpenField(520);
            return (r.Row, r.Trace);
        }, Runs, false);

        [Test]
        public void StormVerbose() => Compare("storm", () =>
        {
            var r = RvrFightRehearsal.Storm(520);
            return (r.Row, r.Trace);
        }, Math.Max(2, Runs / 2), true);

        [Test]
        public void NoticePlain() => Compare("notice", () =>
        {
            var r = RvrFightRehearsal.PlayerNotice(520);
            return (r.Row, (IReadOnlyList<string>)new[] { r.Row });
        }, Math.Max(2, Runs / 2), false);
    }
}
