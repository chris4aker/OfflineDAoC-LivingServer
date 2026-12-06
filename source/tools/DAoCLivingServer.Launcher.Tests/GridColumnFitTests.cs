using DAoCLivingServer.Launcher;
using NUnit.Framework;

/// <summary>#1115: <see cref="GridColumnFit.Share"/>, the widths of a fitted grid's columns.</summary>
public class GridColumnFitTests
{
    private static readonly (string Name, int Weight, int Minimum)[] Rvr =
    [
        ("Name", 135, 140), ("Realm", 70, 79), ("Class", 95, 70), ("Lvl", 45, 58), ("Zone", 100, 90),
        ("Formation", 100, 107), ("Phase", 85, 75), ("Task", 90, 94), ("Objective", 260, 160),
    ];

    [TestCase(1819)]
    [TestCase(1000)]
    [TestCase(873)]
    public void EveryColumnHasItsMinimumAndTheTotalFits(int available)
    {
        var widths = GridColumnFit.Share(Rvr, available);
        foreach (var column in Rvr)
            Assert.That(widths[column.Name], Is.GreaterThanOrEqualTo(column.Minimum), column.Name);
        Assert.That(widths.Values.Sum(), Is.LessThanOrEqualTo(available));
    }

    [Test]
    public void ExtraRoomFollowsTheWeights()
    {
        var widths = GridColumnFit.Share(Rvr, 1819);
        Assert.That(widths["Objective"], Is.GreaterThan(widths["Name"]));
        Assert.That(widths["Zone"], Is.GreaterThan(150), "Zone widens with the window");
        Assert.That(widths.Values.Sum(), Is.GreaterThan(1819 - Rvr.Length), "the room is used");
    }
}
