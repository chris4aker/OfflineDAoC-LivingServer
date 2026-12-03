using System;
using System.IO;
using System.Text.RegularExpressions;
using DOL.GS;
using NUnit.Framework;

namespace DOL.GS.Tests;

/// <summary>
/// #854, rc.5 diagnostic: the defence-to-defence breakoff never fired in 60 moments when a realm had two keeps under siege.
/// <see cref="RealmEventPolicy.DefenderBreakOffRefusal"/> names the condition that refused, for the
/// <c>RVR_DEFENSE_BREAKOFF_DECLINED</c> row. Pure, plus the row's wiring. Tests only.
/// </summary>
[TestFixture]
public class UT_DefenseBreakOffDeclined854
{
    private static string Why(bool sourceReaction = false, int relics = 0, bool targetReaction = false, bool started = true,
        int home = 0, int homeCap = 96, int source = 104, int sourceCap = 96, int size = 8) =>
        RealmEventPolicy.DefenderBreakOffRefusal(sourceReaction, relics, targetReaction, started, home, homeCap, source, sourceCap, size);

    [Test]
    public void EachConditionIsNamedInTheLayersOrder() => Assert.Multiple(() =>
    {
        Assert.That(Why(), Is.EqualTo("none"), "a full defence answers an empty one");
        Assert.That(Why(sourceReaction: true, relics: 1, targetReaction: true, started: false), Is.EqualTo("source-reaction"));
        Assert.That(Why(relics: 1, targetReaction: true, started: false), Is.EqualTo("source-holds-relic"));
        Assert.That(Why(targetReaction: true, started: false), Is.EqualTo("target-reaction"));
        Assert.That(Why(started: false, home: 60), Is.EqualTo("target-not-started"));
        Assert.That(Why(home: 48, source: 16), Is.EqualTo("target-held"), "at half its cap");
        Assert.That(Why(home: 47, source: 55), Is.EqualTo("source-thin"), "55 - 8 is under 48");
        Assert.That(Why(home: 47, source: 56), Is.EqualTo("none"), "56 - 8 keeps exactly half");
    });

    [Test]
    public void NoneExactlyWhenTheRuleMoves()
    {
        foreach (bool started in new[] { true, false })
        foreach (int relics in new[] { 0, 1 })
        foreach (int home in new[] { 0, 10, 23, 24, 47, 48, 90 })
        foreach (int homeCap in new[] { 8, 48, 96 })
        foreach (int source in new[] { 0, 8, 16, 40, 55, 56, 104, 180 })
        foreach (int sourceCap in new[] { 8, 48, 96 })
        foreach (int size in new[] { 1, 8 })
        {
            bool moves = started && relics == 0 &&
                         RealmEventPolicy.DefenderBreaksOffToDefend(home, homeCap, source, sourceCap, size);
            Assert.That(Why(relics: relics, started: started, home: home, homeCap: homeCap, source: source, sourceCap: sourceCap,
                size: size) == "none", Is.EqualTo(moves), $"started={started} relics={relics} {home}/{homeCap} {source}/{sourceCap} size={size}");
        }
    }

    [TestCase(104, 96, 52)]
    [TestCase(56, 96, 48)]
    [TestCase(16, 96, 48)]
    [TestCase(9, 8, 5)]
    public void TheSourceKeepsHalfOfTheLarger(int defenders, int cap, int keeps) =>
        Assert.That(RealmEventPolicy.SourceKeepsAtLeast(defenders, cap), Is.EqualTo(keeps));

    [Test]
    public void TheRowIsWrittenWhereTheBreakoffIsDeclined()
    {
        string root = TestContext.CurrentContext.TestDirectory;
        const string relative = "source/server/GameServer/bots/autonomous/AutonomousRvrEventLayer.cs";
        for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
            root = Path.GetDirectoryName(root);
        if (root == null || !File.Exists(Path.Combine(root, relative)))
            Assert.Fail($"{relative} not found above the test folder.");
        string source = Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("if (OtherDefenseTarget(defense, realm, memberCount) != null) return true; " +
                                             "LogDefenseBreakOffDeclined(groupId, defense, realm, memberCount, null); return false;"));
            Assert.That(source, Does.Contain("if (defense != null) LogDefenseBreakOffDeclined(force.GroupId, defense, force.Realm, force.MemberCount, home);"),
                "a target whose cap refuses the warband");
            Assert.That(source, Does.Contain("RvrLogBudget.Take(\"RVR_DEFENSE_BREAKOFF_DECLINED\", GameLoop.GameLoopTime, 6)"));
            Assert.That(source, Does.Contain("RealmEventPolicy.DefenderBreakOffRefusal(defense.DefenseReaction, relics, other.DefenseReaction, other.BattleStarted,"));
        });
    }
}
