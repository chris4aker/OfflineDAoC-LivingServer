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

        private static Dictionary<string, string> Snapshot()
        {
            var result = new Dictionary<string, string>();
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public |
                                                         System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
            Type[] types;
            try { types = typeof(DOL.GS.GameServer).Assembly.GetTypes(); }
            catch (System.Reflection.ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
            foreach (Type type in types)
            {
                if (type.ContainsGenericParameters)
                    continue;
                System.Reflection.FieldInfo[] fields;
                try { fields = type.GetFields(flags); } catch { continue; }
                foreach (var field in fields)
                {
                    if (field.IsLiteral)
                        continue;
                    string text;
                    try { text = Describe(field.GetValue(null)); }
                    catch { continue; }
                    if (text != null)
                        result[type.FullName + "." + field.Name] = text;
                }
            }
            return result;
        }

        private static string Describe(object value)
        {
            switch (value)
            {
                case null: return "null";
                case string s: return s.Length > 120 ? s[..120] : s;
                case Enum or bool or byte or short or int or long or uint or ulong or ushort or double or float or decimal or DateTime or TimeSpan:
                    return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            }
            Type t = value.GetType();
            var count = t.GetProperty("Count", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
            if (count != null && count.GetIndexParameters().Length == 0 && value is System.Collections.IEnumerable items)
            {
                string c = Convert.ToString(count.GetValue(value));
                var keys = new List<string>();
                int n = 0;
                foreach (object item in items)
                {
                    if (++n > 400)
                        break;
                    object key = item;
                    var kp = item?.GetType().GetProperty("Key");
                    if (kp != null && item.GetType().IsGenericType && item.GetType().GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
                    {
                        key = kp.GetValue(item);
                        object v = item.GetType().GetProperty("Value").GetValue(item);
                        keys.Add(KeyText(key) + "=" + KeyText(v));
                        continue;
                    }
                    keys.Add(KeyText(key));
                }
                keys.Sort(StringComparer.Ordinal);
                string joined = string.Join(";", keys);
                return $"count={c} items={(joined.Length > 300 ? joined[..300] + "..." : joined)}";
            }
            return null;
        }

        private static string KeyText(object k) => k switch
        {
            null => "null",
            string or Enum or bool or byte or short or int or long or uint or ulong or ushort or double or float or DateTime => Convert.ToString(k, System.Globalization.CultureInfo.InvariantCulture),
            System.Runtime.CompilerServices.ITuple tuple => "(" + string.Join(",", Enumerable.Range(0, tuple.Length).Select(i => KeyText(tuple[i]))) + ")",
            DOL.GS.GameObject o => "obj:" + o.Name,
            _ => k.GetType().Name,
        };

        [Test]
        public void OpenFieldStaticDrift()
        {
            Dictionary<string, string> before = null;
            var rows = new List<string>();
            var traces = new List<IReadOnlyList<string>>();
            for (int i = 0; i < 8; i++)
            {
                var r = RvrFightRehearsal.OpenField(520);
                rows.Add(r.Row);
                traces.Add(r.Trace);
                Dictionary<string, string> after = Snapshot();
                if (before == null)
                {
                    before = after;
                    continue;
                }
                TestContext.Out.WriteLine($"=== after run {i}: trace vs run0 {(i == 0 ? "-" : RvrFightRecorder.FirstDifference(traces[0], r.Trace) ?? "same")}");
                foreach (var (key, value) in after.OrderBy(p => p.Key, StringComparer.Ordinal))
                    if (!before.TryGetValue(key, out string old) || old != value)
                        TestContext.Out.WriteLine($"  {key}: {(old == null ? "(new)" : old.Length > 200 ? old[..200] : old)}  ->  {(value.Length > 400 ? value[..400] : value)}");
                before = after;
            }
        }

        [Test]
        public void EveryRehearsalScenarioTenTimes()
        {
            var fixture = new UT_RvrFightRehearsal();
            var tests = typeof(UT_RvrFightRehearsal).GetMethods()
                .Where(m => m.GetCustomAttributes(typeof(TestAttribute), false).Length > 0).OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
            var failures = new List<string>();
            for (int round = 0; round < 10; round++)
                foreach (var test in tests)
                {
                    try
                    {
                        test.Invoke(fixture, null);
                        TestContext.Progress.WriteLine($"round {round} {test.Name}: pass");
                    }
                    catch (System.Reflection.TargetInvocationException e)
                    {
                        string message = e.InnerException?.Message ?? e.Message;
                        failures.Add($"round {round} {test.Name}: {(message.Length > 600 ? message[..600] : message)}");
                        TestContext.Progress.WriteLine($"round {round} {test.Name}: FAIL");
                    }
                }
            TestContext.Out.WriteLine(string.Join("\n", failures));
            Assert.That(failures, Is.Empty, $"{tests.Count} tests x 10 rounds");
        }
    }
}
