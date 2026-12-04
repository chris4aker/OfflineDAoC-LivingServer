using System.Linq;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests;

/// <summary>
/// #775: the blast windows on Myrddraxis's seven breath thresholds (stunning breath 80/60/40/20, Breath of Annihilation
/// 75/50/25), against the 6% floor from Xanxicar (PC 1.2 test, 2026-11-07). The paired thresholds (80/75, 25/20) are 5 apart,
/// inside the floor, so each pair is one window, from 6% above the first to 9 s after the second; 60, 50 and 40 each open only
/// near themselves. Xanxicar's four windows (20 apart) are unchanged. No boss is changed. Tests only.
/// </summary>
[TestFixture]
public class UT_MyrddraxisBlastWindow775
{
    private static int[] Myrddraxis => EpicEncounterTactics.For("Myrddraxis").BlastThresholds;
    private static int[] Xanxicar => EpicEncounterTactics.For("Xanxicar").BlastThresholds;

    /// <summary>The health points (100 down to 1) at which the raid stands out, with no crossing in the last 9 s and no rate.</summary>
    private static int[] Window(int[] thresholds) =>
        Enumerable.Range(1, 100).Reverse().Where(hp => EpicEncounterTactics.InBlastWindow(thresholds, hp, -1)).ToArray();

    [Test]
    public void The_catalog_rows_are_the_scripts_thresholds()
    {
        Assert.That(Myrddraxis, Is.EqualTo(new[] { 80, 75, 60, 50, 40, 25, 20 }), "Myrddraxis.cs: HydraStun 80/60/40/20, HydraPBAOE 75/50/25");
        Assert.That(Xanxicar, Is.EqualTo(new[] { 80, 60, 40, 20 }));
        Assert.That(EpicEncounterTactics.BlastMinimumMarginPercent, Is.EqualTo(6), "Xanxicar's floor is kept");
    }

    [Test]
    public void Each_pair_is_one_window_and_the_single_thresholds_open_only_near_themselves()
    {
        int[] window = Window(Myrddraxis);
        Assert.Multiple(() =>
        {
            Assert.That(window.Where(hp => hp > 74), Is.EqualTo(Enumerable.Range(76, 11).Reverse()), "86 down to 76: the 80/75 pair, one window");
            Assert.That(window.Where(hp => hp is > 60 and <= 75), Is.EqualTo(new[] { 66, 65, 64, 63, 62, 61 }), "only 6% above 60");
            Assert.That(window.Where(hp => hp is > 50 and <= 60), Is.EqualTo(new[] { 56, 55, 54, 53, 52, 51 }), "only 6% above 50");
            Assert.That(window.Where(hp => hp is > 40 and <= 50), Is.EqualTo(new[] { 46, 45, 44, 43, 42, 41 }), "only 6% above 40");
            Assert.That(window.Where(hp => hp is > 20 and <= 40), Is.EqualTo(Enumerable.Range(21, 11).Reverse()), "31 down to 21: the 25/20 pair");
            Assert.That(window.Where(hp => hp <= 20), Is.Empty, "below the last threshold only the 9 s after it");
            Assert.That(window, Has.Length.EqualTo(40), "40 of his 100 points, all of them near a breath");
        });
    }

    [Test]
    public void The_9_seconds_after_a_crossing_still_hold()
    {
        Assert.That(EpicEncounterTactics.InBlastWindow(Myrddraxis, 70, 8_999), Is.True, "just after 75's Breath of Annihilation (6 s in)");
        Assert.That(EpicEncounterTactics.InBlastWindow(Myrddraxis, 70, 9_000), Is.False);
        Assert.That(EpicEncounterTactics.InBlastWindow(Myrddraxis, 19, 5_000), Is.True, "the last stunning breath, 5 s in");
    }

    [Test]
    public void Xanxicars_windows_are_unchanged()
    {
        Assert.That(Window(Xanxicar), Is.EqualTo(new[] { 86, 85, 84, 83, 82, 81, 66, 65, 64, 63, 62, 61, 46, 45, 44, 43, 42, 41, 26, 25, 24, 23, 22, 21 }));
        Assert.That(EpicEncounterTactics.InBlastWindow(Xanxicar, 89, -1, percentPerSecond: 1.0), Is.True, "the rate lead above the floor");
    }
}
