using System;
using System.IO;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// Issue #1195 (owner, 2026-12-10, on #731): the gen2-collect.on test switch. Tests of the pure rule and of the interval
    /// reader; nothing here forces a real collection (it would be flaky). Tests only.
    /// </summary>
    [TestFixture]
    public class UT_Issue1195Gen2Collect
    {
        private static string Code()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null);
            return File.ReadAllText(Path.Combine(dir, "source", "server", "GameServer", "Managers", "GameLoop", "ServerMemoryDiagnostics.cs"));
        }

        [Test]
        public void Switch_off_is_never_due()
        {
            foreach (int since in new[] { 0, 30, 31, 10_000 })
                Assert.That(ServerMemoryDiagnostics.Gen2CollectDue(false, 30, since, 10_000), Is.False, $"since={since}");
        }

        [Test]
        public void Not_due_before_the_interval_and_due_at_it()
        {
            Assert.That(ServerMemoryDiagnostics.Gen2CollectDue(true, 30, 0, 1_000_000), Is.False);
            Assert.That(ServerMemoryDiagnostics.Gen2CollectDue(true, 30, 29, 1_000_000), Is.False);
            Assert.That(ServerMemoryDiagnostics.Gen2CollectDue(true, 30, 30, 1_000_000), Is.True);
            Assert.That(ServerMemoryDiagnostics.Gen2CollectDue(true, 30, 31, 1_000_000), Is.True);
            Assert.That(ServerMemoryDiagnostics.Gen2CollectDue(true, 5, 5, 1_000_000), Is.True);
        }

        [Test]
        public void Not_due_again_until_another_interval_has_passed_after_asking()
        {
            // Asked at minute 0 of the clock; the gen2 clock keeps running if the collection somehow did not count.
            for (int sinceAsked = 0; sinceAsked < 30; sinceAsked++)
                Assert.That(ServerMemoryDiagnostics.Gen2CollectDue(true, 30, 500, sinceAsked), Is.False, $"sinceAsked={sinceAsked}");
            Assert.That(ServerMemoryDiagnostics.Gen2CollectDue(true, 30, 500, 30), Is.True);
        }

        [Test]
        public void A_gen2_collection_that_happened_by_itself_restarts_the_clock()
        {
            // The caller resets minutesSinceGen2 to 0 when the collection count changes; the rule then waits a full interval.
            Assert.That(ServerMemoryDiagnostics.Gen2CollectDue(true, 30, 29, 1_000_000), Is.False);
            Assert.That(ServerMemoryDiagnostics.Gen2CollectDue(true, 30, 0, 1_000_000), Is.False);
            Assert.That(ServerMemoryDiagnostics.Gen2CollectDue(true, 30, 30, 1_000_000), Is.True);
        }

        [Test]
        public void Source_pin_the_clock_restarts_when_the_collection_count_changes()
        {
            string code = Code();
            Assert.That(code, Does.Contain("if (count != _gen2Seen) { _gen2Seen = count; _minutesSinceGen2 = 0; }"));
            Assert.That(code, Does.Contain("_minutesSinceAsked = 0;"));
        }

        [TestCase(null, 30)]
        [TestCase("", 30)]
        [TestCase("45", 45)]
        [TestCase("5", 5)]
        [TestCase("240", 240)]
        [TestCase("4", 30)]
        [TestCase("241", 30)]
        [TestCase("abc", 30)]
        [TestCase("30.5", 30)]
        [TestCase("   ", 30)]
        [TestCase("  60  ", 60)]
        [TestCase("60\r\n", 60)]
        [TestCase("-45", 30)]
        [TestCase("99999999999", 30)]
        public void The_interval_is_read_from_the_files_text(string text, int expected) =>
            Assert.That(ServerMemoryDiagnostics.Gen2CollectInterval(text), Is.EqualTo(expected));

        [Test]
        public void Source_pin_GC_Collect_is_only_asked_for_through_the_due_rule_and_never_blocks_or_compacts()
        {
            // The call cannot be observed without restructuring, so the source is pinned (a source pin, not a behaviour test).
            string code = Code();
            Assert.That(Regex.Matches(code, @"\bGC\.Collect\(").Count, Is.EqualTo(1), "one call in the whole file");
            Assert.That(code, Does.Contain("GC.Collect(2, GCCollectionMode.Forced, blocking: false);"));
            Assert.That(code, Does.Not.Contain("blocking: true"));
            Assert.That(code, Does.Not.Contain("GCCollectionMode.Optimized"));
            Assert.That(code, Does.Not.Contain("GCSettings.LargeObjectHeapCompactionMode ="));
            Assert.That(code, Does.Not.Contain("GCSettings.LatencyMode ="));
            int method = code.IndexOf("private static void Gen2CollectMinute(", StringComparison.Ordinal);
            int due = code.IndexOf("if (!Gen2CollectDue(_gen2CollectOn,", method, StringComparison.Ordinal);
            int call = code.IndexOf("GC.Collect(", StringComparison.Ordinal);
            Assert.That(method, Is.GreaterThan(0));
            Assert.That(due, Is.GreaterThan(method));
            Assert.That(call, Is.GreaterThan(due), "after the early return that the due rule gives");
            Assert.That(code.Substring(due, call - due), Does.Contain("return;"));
            Assert.That(code, Does.Contain("Gen2CollectMinute(info);"));
        }

        [Test]
        public void Source_pin_off_means_off_the_switch_follows_the_file_and_the_path_is_the_server_folder()
        {
            // A source pin (the minute step reads the real file system and cannot be pointed elsewhere without a seam).
            string code = Code();
            int method = code.IndexOf("private static void Gen2CollectMinute(", StringComparison.Ordinal);
            int present = code.IndexOf("bool present = File.Exists(Gen2CollectPath);", method, StringComparison.Ordinal);
            int on = code.IndexOf("_gen2CollectOn = present;", method, StringComparison.Ordinal);
            int due = code.IndexOf("if (!Gen2CollectDue(_gen2CollectOn,", method, StringComparison.Ordinal);
            Assert.That(method, Is.GreaterThan(0));
            Assert.That(present, Is.GreaterThan(method), "present comes from File.Exists");
            Assert.That(on, Is.GreaterThan(present));
            Assert.That(due, Is.GreaterThan(on), "the switch is set before the due check");
            Assert.That(code, Does.Contain("Gen2CollectPath = Path.Combine(AppContext.BaseDirectory, Gen2CollectEnableFileName);"));
            Assert.That(code, Does.Contain("_gen2CollectOn = File.Exists(Gen2CollectPath);"), "at start-up too");
        }

        [Test]
        public void The_switch_file_name_and_defaults()
        {
            Assert.That(ServerMemoryDiagnostics.Gen2CollectEnableFileName, Is.EqualTo("gen2-collect.on"));
            Assert.That(ServerMemoryDiagnostics.Gen2CollectDefaultMinutes, Is.EqualTo(30));
        }
    }
}
