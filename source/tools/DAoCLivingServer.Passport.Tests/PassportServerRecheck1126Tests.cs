using NUnit.Framework;

namespace DAoCLivingServer.Passport.Tests;

/// <summary>#1126: the launcher's "server is stopped" check runs again just before the local write, not only before the network waits.</summary>
public partial class PassportRoundTripTests
{
    static void ServerStarted() => throw new PassportException("server_running", "Stop your server first. Nothing was changed.");

    [Test]
    public async Task Pending_AServerThatStartedMeanwhileStopsTheImportBeforeItWrites()
    {
        var desk = new FakeDesk(_host);
        await Bring(desk);
        string back = PassportEngine.Depart(_host, "Traveller", null, _out);
        string pending = Directory.CreateDirectory(Path.Combine(Folder, "pending")).FullName;
        File.Copy(back, Path.Combine(pending, Path.GetFileName(back)));

        PassportException refusal = Assert.Throws<PassportException>(() => PassportTravel.ImportPending(_home, Folder, ServerStarted))!;

        Assert.That(refusal.Code, Is.EqualTo("server_running"));
        Assert.That(LockedAtHome, Is.True, "nothing was written to the home world");
        Assert.That(Directory.GetFiles(pending), Has.Length.EqualTo(1), "the passport waits for the next import");

        Assert.That(PassportTravel.ImportPending(_home, Folder, () => { }), Is.EqualTo(new[] { "Traveller came home." }));
    }

    [Test]
    public async Task ComeHome_AServerThatStartedMeanwhileDefersTheImportAndKeepsThePassport()
    {
        var desk = new FakeDesk(_host);
        await Bring(desk);
        VisitorInfo visitor = (await Desk(desk).VisitorsAsync()).Single();

        IReadOnlyList<string> notes = await PassportTravel.ComeHomeAsync(_home, visitor, Desk(desk), Folder, beforeLocalWrite: ServerStarted);

        Assert.That(notes, Does.Contain(PassportTravel.ImportDeferredNote));
        Assert.That(LockedAtHome, Is.True, "the home world was not written");
        string pending = Path.Combine(Folder, "pending");
        Assert.That(Directory.GetFiles(pending, "*.odpassport"), Has.Length.EqualTo(1), "the passport is safe on this PC");

        Assert.That(PassportTravel.ImportPending(_home, Folder, () => { }), Is.EqualTo(new[] { "Traveller came home." }));
        Assert.That(LockedAtHome, Is.False);
    }

    [Test]
    public void Bring_AServerThatStartedDuringTheLoginCheckLocksNothing()
    {
        var desk = new FakeDesk(_host);

        PassportException refusal = Assert.ThrowsAsync<PassportException>(() =>
            PassportTravel.BringAsync(_home, "Traveller", "Friend's world", Desk(desk), Folder, beforeLocalWrite: ServerStarted))!;

        Assert.That(refusal.Code, Is.EqualTo("server_running"));
        Assert.That(LockedAtHome, Is.False, "the character was not locked or backed up");
        Assert.That(OnHost, Is.EqualTo(0));
    }
}
