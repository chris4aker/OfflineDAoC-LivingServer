using NUnit.Framework;
using DAoCLivingServer.Launcher;

/// <summary>
/// #1111: the roster's column widths for the room the grid has (<see cref="RosterColumnFit"/>), and the selection kept across
/// a refresh (<see cref="RosterQuery.SameBot"/>).
/// </summary>
public class RosterColumnFitTests
{
    private static int Total((HashSet<string> Hidden, Dictionary<string, int> Widths) fit, double scale = 1.0) =>
        fit.Widths.Values.Sum() + (int)Math.Round(RosterColumnFit.ActivityMinimum * scale);

    [Test]
    public void WithRoomEveryColumnGetsItsPreferredWidth()
    {
        var fit = RosterColumnFit.Fit(2000);
        Assert.That(fit.Hidden, Is.Empty);
        foreach (var (column, (preferred, _)) in RosterColumnFit.Widths)
            Assert.That(fit.Widths[column], Is.EqualTo(preferred), column);
    }

    [TestCase(1300)]
    [TestCase(1000)]
    [TestCase(760)]
    [TestCase(610)]
    [TestCase(540)]
    public void TheShownColumnsAndActivityFit(int available)
    {
        var fit = RosterColumnFit.Fit(available);
        Assert.That(Total(fit), Is.LessThanOrEqualTo(available));
        foreach (string column in new[] { "Name", "ClassName", "Level", "TaskRemaining" })
            Assert.That(fit.Hidden, Does.Not.Contain(column));
        foreach (var (column, width) in fit.Widths)
            Assert.That(width, Is.InRange(RosterColumnFit.Widths[column].Minimum, RosterColumnFit.Widths[column].Preferred), column);
    }

    [Test]
    public void ColumnsHideInOrderAndOnlyWhenNeeded()
    {
        var narrow = RosterColumnFit.Fit(760);
        Assert.That(narrow.Hidden, Is.EquivalentTo(RosterColumnFit.HideOrder.Take(narrow.Hidden.Count)));
        Assert.That(narrow.Hidden, Is.Not.Empty);
        // One column fewer would not have fitted.
        var lessHidden = RosterColumnFit.HideOrder.Take(narrow.Hidden.Count - 1).ToHashSet();
        int minimum = RosterColumnFit.Widths.Where(w => !lessHidden.Contains(w.Key)).Sum(w => w.Value.Minimum) + RosterColumnFit.ActivityMinimum;
        Assert.That(minimum, Is.GreaterThan(760));
    }

    [Test]
    public void ScaleWidensEveryColumn()
    {
        var fit = RosterColumnFit.Fit(4000, 1.5);
        Assert.That(fit.Widths["Name"], Is.EqualTo(180));
        Assert.That(Total(fit, 1.5), Is.LessThanOrEqualTo(4000));
    }

    private sealed record Row(long? BotId, string Name) : IRosterRow
    {
        public string Realm => ""; public string RaceName => ""; public string Gender => ""; public string ClassName => "";
        public int Level => 1; public string ZoneName => ""; public string Activity => ""; public string State => "";
        public bool IsOnline => true; public long? RemainingMilliseconds => null;
        public string Personality => ""; public string Skill => ""; public string Guild => "";
    }

    [Test]
    public void TheSameBotIsFoundInTheNextSnapshot()
    {
        Assert.That(RosterQuery.SameBot(new Row(7, "Aaron"), new Row(7, "Aaron (renamed)")), Is.True);
        Assert.That(RosterQuery.SameBot(new Row(7, "Aaron"), new Row(8, "Aaron")), Is.False);
        Assert.That(RosterQuery.SameBot(new Row(null, "Pet"), new Row(null, "pet")), Is.True);
        Assert.That(RosterQuery.SameBot(new Row(null, "Pet"), new Row(3, "Pet")), Is.False);
    }
}
