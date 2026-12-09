using System;
using System.IO;
using System.Security.Cryptography;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>#1166: which installs log lean (a player install) and which log everything (a test build, or an override).</summary>
    [TestFixture]
    public class UT_LivingLogMode1166
    {
        private string _game;
        private string _server;

        [SetUp]
        public void SetUp()
        {
            _game = Path.Combine(Path.GetTempPath(), "ls-logmode-" + Guid.NewGuid().ToString("N"));
            _server = Path.Combine(_game, "runtime", "server");
            Directory.CreateDirectory(_server);
            Directory.CreateDirectory(Path.Combine(_game, "runtime", "updates"));
            File.WriteAllText(Path.Combine(_server, "GameServer.dll"), "the installed build");
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_game, true); } catch (IOException) { }
        }

        private string Sha(string text) =>
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

        private void Marker(string tag, string sha) =>
            File.WriteAllText(Path.Combine(_game, "runtime", "updates", LivingLogMode.TestBuildMarker),
                $"Tag={tag}{Environment.NewLine}GameServer.dll={sha}{Environment.NewLine}");

        [Test]
        public void APlayerInstallLogsLean()
        {
            Assert.That(LivingLogMode.Decide(_server), Is.EqualTo(new LivingLogMode.Decision(LivingLogMode.Lean, "player-install")));
        }

        [Test]
        public void AnInstalledTestBuildLogsEverything()
        {
            Marker("v1.2.3-rc.9", Sha("the installed build"));
            Assert.That(LivingLogMode.Decide(_server), Is.EqualTo(new LivingLogMode.Decision(LivingLogMode.Detailed, "test-build:v1.2.3-rc.9")));
        }

        [Test]
        public void AStaleMarkerLogsLean()
        {
            Marker("v1.2.3-rc.9", Sha("an earlier build"));
            Assert.That(LivingLogMode.Decide(_server).Mode, Is.EqualTo(LivingLogMode.Lean), "a later final update leaves the marker stale");
        }

        [Test]
        public void AFinalTagInTheMarkerLogsLean()
        {
            Marker("v1.2.3", Sha("the installed build"));
            Assert.That(LivingLogMode.Decide(_server).Mode, Is.EqualTo(LivingLogMode.Lean));
        }

        [Test]
        public void TheOverrideFilesWin()
        {
            File.WriteAllText(Path.Combine(_server, LivingLogMode.DetailedOnFile), "");
            Assert.That(LivingLogMode.Decide(_server), Is.EqualTo(new LivingLogMode.Decision(LivingLogMode.Detailed, LivingLogMode.DetailedOnFile)));

            Marker("v1.2.3-rc.9", Sha("the installed build"));
            File.WriteAllText(Path.Combine(_server, LivingLogMode.DetailedOffFile), "");
            Assert.That(LivingLogMode.Decide(_server), Is.EqualTo(new LivingLogMode.Decision(LivingLogMode.Lean, LivingLogMode.DetailedOffFile)),
                "off wins over a test build and over on");
        }

        [Test]
        public void TheStartupLineNamesTheModeAndWhy()
        {
            Assert.That(LivingLogMode.Describe(new LivingLogMode.Decision(LivingLogMode.Lean, "player-install")),
                Is.EqualTo("LOG_MODE mode=lean reason=player-install"));
        }
    }
}
