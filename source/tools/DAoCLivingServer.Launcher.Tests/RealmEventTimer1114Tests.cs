using DAoCLivingServer.Launcher;
using NUnit.Framework;

/// <summary>
/// #1114 (rc.6): World > Realm Events showed "Battle 15372286..." for a started Darkness Falls or Trollheim raid: the server
/// published its endless deadline (long.MaxValue - now). The server now publishes -1; the launcher also reads anything over a
/// day as no time limit, so a world still on an older server shows the right text.
/// </summary>
public class RealmEventTimer1114Tests
{
    [Test]
    public void AStartedRaidFromAnOlderServerShowsNoTimeLimit() =>
        Assert.That(MainForm.FormatPhaseRemaining("Battle", long.MaxValue - 1_000_000, 0), Is.EqualTo("Battle (no time limit)"));

    [Test]
    public void TheServersNoClockValueShowsNoTimeLimit() =>
        Assert.That(MainForm.FormatPhaseRemaining("Staging", -1, 5_000), Is.EqualTo("Staging (no time limit)"));

    [TestCase(1L)]
    [TestCase(365L)]
    public void AnythingOverADayShowsNoTimeLimit(long days) =>
        Assert.That(MainForm.FormatPhaseRemaining("Battle", (long)TimeSpan.FromDays(days).TotalMilliseconds + 1, 0),
            Is.EqualTo("Battle (no time limit)"));

    [Test]
    public void ARealClockStillCountsDown()
    {
        Assert.That(MainForm.FormatPhaseRemaining("Staging", 1_800_000, 60_000), Is.EqualTo("Staging 29:00"));
        Assert.That(MainForm.FormatPhaseRemaining("Battle", 14_400_000, 0), Is.EqualTo("Battle 240:00"));
        Assert.That(MainForm.FormatPhaseRemaining("Battle", (long)TimeSpan.FromDays(1).TotalMilliseconds, 0), Is.EqualTo("Battle 1440:00"));
        Assert.That(MainForm.FormatPhaseRemaining("Staging", 1_000, 5_000), Is.EqualTo("Waiting"));
    }
}
