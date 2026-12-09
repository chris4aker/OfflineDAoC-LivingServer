using System;
using System.IO;
using DOL.GS.Metrics;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #873: metrics failing to start (an older OpenTelemetry assembly beside GameServer.dll) turns them off for that run
    /// and lets the server keep starting, and the start-up line says which happened.
    /// </summary>
    [TestFixture]
    public class UT_MetricsStartFailSafe
    {
        [Test]
        public void AFailedStartKeepsTheServerRunningAndSaysSo()
        {
            bool keepRunning = MetricsStart.Start(true,
                () => throw new FileNotFoundException("Could not load file or assembly 'OpenTelemetry.Instrumentation.Runtime, Version=1.20.1.1508'"),
                out string state);

            Assert.That(keepRunning, Is.True, "a metrics failure must not stop the server (#873)");
            Assert.That(state, Is.EqualTo(MetricsStart.Failed), "the start-up line tells a failure from a start");
        }

        [Test]
        public void AWorkingStartIsReportedAsOn()
        {
            bool registered = false;
            bool keepRunning = MetricsStart.Start(true, () => registered = true, out string state);

            Assert.That(keepRunning, Is.True);
            Assert.That(registered, Is.True, "enabled metrics register their providers");
            Assert.That(state, Is.EqualTo(MetricsStart.On));
        }

        [Test]
        public void DisabledMetricsLoadNothing()
        {
            bool registered = false;
            bool keepRunning = MetricsStart.Start(false, () => registered = true, out string state);

            Assert.That(keepRunning, Is.True);
            Assert.That(registered, Is.False, "with MetricsEnabled=false nothing touches OpenTelemetry");
            Assert.That(state, Is.EqualTo(MetricsStart.Off));
        }
    }
}
