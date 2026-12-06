using DAoCLivingServer.Launcher;
using NUnit.Framework;

/// <summary>
/// #1118 (owner decision 1A, 2026-12-04): a bot listing's 24 h counts only while the server runs. The launcher's "Expires /
/// remaining" matches the server: while the world is stopped (its Exchange clock is older than two minutes) the time left
/// stands still; while it runs it counts down; an expired listing is hidden and counted in the note.
/// </summary>
public class ExchangePause1118Tests
{
    private static readonly DateTime Stopped = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    public void AStoppedWorldsListingKeepsItsTimeLeft()
    {
        (DateTime now, bool paused) = MainForm.ExchangeClockNow(Stopped, Stopped.AddHours(48));
        Assert.That(paused, Is.True);
        Assert.That(now, Is.EqualTo(Stopped));
        (string text, bool expired) = MainForm.ExchangeExpiryText(Stopped.AddHours(-20), now, paused);
        Assert.That(expired, Is.False);
        Assert.That(text, Is.EqualTo("4h 00m • paused while the server is stopped"));
    }

    [Test]
    public void AListingThatExpiredBeforeTheStopStillShowsExpired()
    {
        (DateTime now, bool paused) = MainForm.ExchangeClockNow(Stopped, Stopped.AddHours(48));
        Assert.That(MainForm.ExchangeExpiryText(Stopped.AddHours(-30), now, paused), Is.EqualTo(("Expired - removing", true)));
    }

    [Test]
    public void ARunningWorldCountsDown()
    {
        DateTime utcNow = Stopped.AddSeconds(50);
        (DateTime now, bool paused) = MainForm.ExchangeClockNow(Stopped, utcNow);
        Assert.That(paused, Is.False);
        Assert.That(now, Is.EqualTo(utcNow));
        Assert.That(MainForm.ExchangeExpiryText(Stopped.AddHours(-20), now, paused).Text, Does.StartWith("3h 59m • "));
        Assert.That(MainForm.ExchangeClockNow(null, utcNow), Is.EqualTo((utcNow, false)), "a world without a clock counts real time");
    }

    [Test]
    public void TheNoteSaysHowManyExpiredListingsAreHidden()
    {
        Assert.That(MainForm.ExchangeNoteText(0), Does.Not.Contain("hidden"));
        Assert.That(MainForm.ExchangeNoteText(1), Does.EndWith("1 expired listing hidden (the server removes them)"));
        Assert.That(MainForm.ExchangeNoteText(12), Does.EndWith("12 expired listings hidden (the server removes them)"));
    }
}
