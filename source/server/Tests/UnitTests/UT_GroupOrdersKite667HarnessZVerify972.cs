using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;

namespace DOL.GS.Tests
{
    /// <summary>#972 temporary check (not for merge): the real kite harness case 30 times in one process (after the other
    /// group-order fixtures), and a digest of the whole 12-second scene to compare between processes.</summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GroupOrdersKite667HarnessZVerify972
    {
        private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        [Test]
        public void ThirtyInARowAndTheSameSceneInEveryProcess()
        {
            var report = new StringBuilder();
            report.AppendLine($"hash(\"abc\")={"abc".GetHashCode()} pid={Environment.ProcessId}");
            Type h = typeof(UT_GroupOrdersKite667Harness);
            int passed = 0;
            for (int run = 0; run < 30; run++)
            {
                var harness = new UT_GroupOrdersKite667Harness();
                harness.CertainRolls();
                try
                {
                    harness.CastersAndHealersOpenTheGapWithinTheBoundAndMeleeScreen();
                    passed++;
                }
                catch (Exception e)
                {
                    report.AppendLine($"run {run} FAILED: {e.Message}");
                }
                finally
                {
                    harness.RestoreRolls();
                }
            }
            report.AppendLine($"passed {passed} of 30");

            var digests = new List<string>();
            for (int run = 0; run < 3; run++)
            {
                var harness = new UT_GroupOrdersKite667Harness();
                harness.CertainRolls();
                var lines = new StringBuilder();
                object scene = h.GetMethod("Make", Any).Invoke(null, new object[] { (ushort)252, true });
                try
                {
                    var group = (IEnumerable)scene.GetType().GetField("Group").GetValue(scene);
                    var player = (GamePlayer)scene.GetType().GetField("Player").GetValue(scene);
                    PlayerGroupOrders.Give(player, GroupOrder.Kite, "command", out _);
                    Action<object> each = _ =>
                    {
                        foreach (GameBot bot in group) lines.Append($"{bot.Name}:{bot.X},{bot.Y};");
                        lines.Append('\n');
                    };
                    var typed = (Delegate)typeof(UT_GroupOrdersKite667HarnessZVerify972).GetMethod(nameof(Wrap), Any)
                        .MakeGenericMethod(scene.GetType()).Invoke(null, new object[] { each });
                    h.GetMethod("Turns", Any).Invoke(null, new object[] { scene, 12.0, typed });
                }
                finally
                {
                    ((IDisposable)scene).Dispose();
                    harness.RestoreRolls();
                }
                string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lines.ToString())))[..16];
                digests.Add(digest);
                report.AppendLine($"scene digest {run}: {digest} last: {lines.ToString().TrimEnd().Split('\n').Last()}");
            }
            TestContext.Out.WriteLine(report.ToString());
            Assert.That(passed, Is.EqualTo(30), report.ToString());
            Assert.That(digests.Distinct().Count(), Is.EqualTo(1), report.ToString());
        }

        private static Action<T> Wrap<T>(Action<object> each) => s => each(s);
    }
}
