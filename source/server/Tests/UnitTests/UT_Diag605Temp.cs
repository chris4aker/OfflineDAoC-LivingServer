using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.GS;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// TEMPORARY (#605 diagnosis, removed before the pull request is ready): which statics a fight leaves changed, the
    /// state a second run of the same seed starts from. Fails on purpose so the CI log prints the list.
    /// </summary>
    [TestFixture, NonParallelizable, Category("Rehearsal")]
    public sealed class UT_Diag605Temp
    {
        private static Dictionary<string, string> Snapshot()
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            Type[] types;
            try { types = typeof(GameServer).Assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
            foreach (Type type in types)
            {
                if (type.ContainsGenericParameters)
                    continue;
                foreach (FieldInfo field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (field.IsLiteral)
                        continue;
                    object value;
                    try { value = field.GetValue(null); }
                    catch (Exception) { continue; }
                    string text = value switch
                    {
                        null => "null",
                        string s => s.Length > 40 ? s[..40] : s,
                        ICollection c => "count=" + c.Count,
                        _ when value.GetType().IsPrimitive || value.GetType().IsEnum => value.ToString(),
                        _ => CountOf(value),
                    };
                    if (text != null)
                        values[type.FullName + "." + field.Name] = text;
                }
            }
            return values;
        }

        private static string CountOf(object value)
        {
            PropertyInfo count = value.GetType().GetProperty("Count", BindingFlags.Instance | BindingFlags.Public);
            if (count != null && count.GetIndexParameters().Length == 0)
            {
                try { return "count=" + count.GetValue(value); }
                catch (Exception) { return null; }
            }
            return null;
        }

        [Test]
        public void PrintStaticsAFightChanges()
        {
            Dictionary<string, string> before = Snapshot();
            RvrFightRehearsal.OpenFieldResult first = RvrFightRehearsal.OpenField(520);
            Dictionary<string, string> after = Snapshot();
            RvrFightRehearsal.OpenFieldResult again = RvrFightRehearsal.OpenField(520);
            Dictionary<string, string> afterAgain = Snapshot();
            var changed = after.Where(pair => !before.TryGetValue(pair.Key, out string old) || old != pair.Value)
                .Select(pair => $"{pair.Key}: {(before.TryGetValue(pair.Key, out string old) ? old : "-")} -> {pair.Value} -> {afterAgain.GetValueOrDefault(pair.Key)}")
                .OrderBy(line => line, StringComparer.Ordinal).ToList();
            Assert.Fail($"DIAG605 statics changed by one fight ({changed.Count}); repeat={(first.Row == again.Row ? "same" : "differs")} " +
                        $"{RvrFightRecorder.FirstDifference(first.Trace, again.Trace)}\n" + string.Join("\n", changed));
        }
    }
}
