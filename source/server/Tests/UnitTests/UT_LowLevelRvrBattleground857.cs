using System;
using System.IO;
using System.Linq;
using DAoCLivingServer.Configuration;
using DOL.GS;
using DOL.GS.Tests;
using NUnit.Framework;

/// <summary>
/// #857 (owner decision 1B, 2026-11-29): an autonomous gamebot whose level has a battleground bracket (15-35) and whose goal
/// would be RvR plays it in its own bracket's battleground, never in the frontiers (regions 1, 100, 200). The level-50 band
/// keeps the frontier, and 36-49 (no bracket) is unchanged. Evidence: rc.3 PC log, 480 deaths of level 20-24 bots in the
/// frontiers, 470 of them to level 50s (#709).
/// </summary>
[TestFixture, NonParallelizable]
public class UT_LowLevelRvrBattleground857
{
    private static readonly ushort[] Frontiers = { 1, 100, 200 };
    private string _directory;
    private string PathName => Path.Combine(_directory, BotGoalSettings.FileName);

    [SetUp]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "bot-goal-857-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        RvrEventTestState.Clear();
    }

    [TearDown]
    public void Cleanup()
    {
        File.Delete(PathName);
        AutonomousBotGoalPolicy.Initialize(_directory);
        Directory.Delete(_directory, true);
        RvrEventTestState.Clear();
    }

    /// <summary>Every bot below 50 and every level-50 bot on RvR only: whatever is drawn comes from the RvR share.</summary>
    private void RvrOnly()
    {
        (BotGoalSettings.Defaults with { Levels20To49 = new(0, 0, 100, 0), Level50 = new(0, 0, 100, 0) }).Save(PathName, () => true);
        AutonomousBotGoalPolicy.Initialize(_directory);
    }

    [TestCase(20, "Thidranki", (ushort)252)] [TestCase(22, "Thidranki", (ushort)252)] [TestCase(24, "Thidranki", (ushort)252)]
    [TestCase(27, "Murdaigean", (ushort)251)] [TestCase(35, "Caledonia", (ushort)250)]
    public void BracketLevelBotWhoseGoalIsRvrGetsItsBattlegroundNeverAFrontier(int level, string bracketName, ushort region)
    {
        RvrOnly();
        for (int seed = 0; seed < 500; seed++)
            Assert.That(AutonomousBotGoalPolicy.Choose(level, new Random(seed)), Is.EqualTo(eAutonomousObjectiveKind.Battleground));
        Assert.Multiple(() =>
        {
            Assert.That(AutonomousBotGoalPolicy.Allows(level, eAutonomousObjectiveKind.RvR), Is.False, "RvR (the frontier) is never allowed");
            Assert.That(AutonomousBotGoalPolicy.Allows(level, eAutonomousObjectiveKind.Battleground), Is.True);
            Assert.That(AutonomousBotGoalPolicy.AllowsFrontierRvr(level), Is.False);
            Assert.That(AutonomousObjectiveAssignments.IsRvrEligible(new OfflineWorldBotRecord { Level = level }, DateTime.UtcNow), Is.False,
                "never in the pass's RvR pool");
            // The battleground goal goes to the one bracket of the level (ExecuteBattleground: WorkingBattleground, BotArrival).
            BattlegroundBrackets.Bracket bracket = BattlegroundBrackets.ForLevel(level);
            Assert.That(bracket.Name, Is.EqualTo(bracketName));
            Assert.That(bracket.RegionId, Is.EqualTo(region));
            Assert.That(Frontiers, Does.Not.Contain(bracket.RegionId));
            foreach (eRealm realm in new[] { eRealm.Albion, eRealm.Midgard, eRealm.Hibernia })
                Assert.That(BattlegroundBrackets.BotArrival(bracket, realm).RegionID, Is.EqualTo(region));
            Assert.That(AutonomousBotGoalPolicy.WeightsForLevel(level), Is.EqualTo(new BotGoalWeights(0, 0, 0, 100)));
        });
    }

    [Test]
    public void Level22WithTheDefaultSharesNeverDrawsRvr_ItsShareIsTheBattlegrounds()
    {
        AutonomousBotGoalPolicy.Initialize(_directory); // no file: the defaults, 30/30/15/25
        var random = new Random(857);
        var counts = new int[4];
        for (int draw = 0; draw < 10_000; draw++)
            counts[(int)AutonomousObjectiveAssignments.TaskBreakGoal(() => AutonomousBotGoalPolicy.Choose(22, random))]++;
        Assert.Multiple(() =>
        {
            Assert.That(counts[(int)eAutonomousObjectiveKind.RvR], Is.Zero);
            Assert.That(counts[(int)eAutonomousObjectiveKind.Battleground] / 100.0, Is.EqualTo(40).Within(2), "25 + the RvR 15");
            Assert.That(counts[(int)eAutonomousObjectiveKind.SoloPve] / 100.0, Is.EqualTo(30).Within(2));
            Assert.That(counts[(int)eAutonomousObjectiveKind.GroupPve] / 100.0, Is.EqualTo(30).Within(2));
        });
    }

    [Test]
    public void Level50StillGoesToTheFrontier()
    {
        RvrOnly();
        for (int seed = 0; seed < 200; seed++)
            Assert.That(AutonomousBotGoalPolicy.Choose(50, new Random(seed)), Is.EqualTo(eAutonomousObjectiveKind.RvR));
        Assert.Multiple(() =>
        {
            Assert.That(AutonomousBotGoalPolicy.Allows(50, eAutonomousObjectiveKind.RvR), Is.True);
            Assert.That(AutonomousObjectiveAssignments.IsRvrEligible(new OfflineWorldBotRecord { Level = 50 }, DateTime.UtcNow), Is.True);
            Assert.That(BattlegroundBrackets.ForLevel(50), Is.Null);
            Assert.That(AutonomousBotGoalPolicy.WeightsForLevel(50), Is.EqualTo(new BotGoalWeights(0, 0, 100, 0)));
        });
    }

    [TestCase(36)] [TestCase(42)] [TestCase(49)]
    public void LevelsWithoutABracketAreUnchanged(int level)
    {
        RvrOnly();
        Assert.That(AutonomousBotGoalPolicy.Choose(level, new Random(1)), Is.EqualTo(eAutonomousObjectiveKind.RvR));
        Assert.That(AutonomousBotGoalPolicy.WeightsForLevel(level), Is.EqualTo(AutonomousBotGoalPolicy.Settings.ForLevel(level)));
    }

    [Test]
    public void BotOutLevellingItsBracketBehavesAsToday()
    {
        RvrOnly();
        // Past Caledonia (36): the tour ends (EndBattlegroundTour draws with the battleground shut) and RvR is drawn as before.
        Assert.That(AutonomousObjectiveAssignments.TaskBreakGoal(() => AutonomousBotGoalPolicy.Choose(36, new Random(3), excludeBattlegrounds: true)),
            Is.EqualTo(eAutonomousObjectiveKind.RvR));
        Assert.That(AutonomousBotGoalPolicy.Allows(36, eAutonomousObjectiveKind.Battleground), Is.False);
        // Within the brackets (24 -> 25) the next bracket is the bot's: Murdaigean, not Thidranki and not a frontier.
        Assert.That(BattlegroundBrackets.ForLevel(25).Name, Is.EqualTo("Murdaigean"));
        Assert.That(AutonomousBotGoalPolicy.Choose(25, new Random(4)), Is.EqualTo(eAutonomousObjectiveKind.Battleground));
        // A tour ended with the battleground shut (re-entry block, no teleporter) at a bracket level: never the frontier.
        AutonomousBotGoalPolicy.Initialize(_directory);
        File.Delete(PathName);
        AutonomousBotGoalPolicy.Initialize(_directory);
        for (int seed = 0; seed < 500; seed++)
            Assert.That(AutonomousBotGoalPolicy.Choose(22, new Random(seed), excludeBattlegrounds: true),
                Is.AnyOf(eAutonomousObjectiveKind.SoloPve, eAutonomousObjectiveKind.GroupPve));
    }

    [Test]
    public void SavedRvrTourOfABracketLevelBotIsReconciledAtLoad()
    {
        RvrOnly();
        var record = new OfflineWorldBotRecord { Level = 22, Experience = 4242, X = 9, ObjectiveKind = "RvR",
            ObjectiveAssignmentId = "albion-20-7-RvR", ObjectiveExpiresUtc = DateTime.UtcNow.AddHours(1).ToString("O") };
        Assert.That(AutonomousBotGoalPolicy.ReconcileSavedAssignment(record), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(record.ObjectiveKind, Is.EqualTo(nameof(eAutonomousObjectiveKind.Battleground)));
            Assert.That(record.ObjectiveAssignmentId, Is.Empty);
            Assert.That(record.Experience, Is.EqualTo(4242));
            Assert.That(record.X, Is.EqualTo(9));
        });
        var fifty = new OfflineWorldBotRecord { Level = 50, ObjectiveKind = "RvR", ObjectiveAssignmentId = "albion-50-7-RvR" };
        Assert.That(AutonomousBotGoalPolicy.ReconcileSavedAssignment(fifty), Is.False, "a level-50 tour is kept");
    }

    [Test]
    public void PassMovesTheBracketBotsRvrSlotsToTheirBattlegrounds()
    {
        AutonomousBotGoalPolicy.Initialize(_directory);
        // A realm's 20-49 band: 200 bots, 120 of them at 20-35 (all eligible for a battleground).
        var target = AutonomousObjectiveAssignments.TargetForPopulation(200, false);
        Assert.That(target, Is.EqualTo(new AutonomousObjectiveAssignments.Allocation(60, 60, 30, 50)));
        target = AutonomousObjectiveAssignments.LimitBattlegrounds(target, 120, 200);
        target = AutonomousObjectiveAssignments.BracketRvrToBattlegrounds(target, 120, 200);
        Assert.Multiple(() =>
        {
            Assert.That(target.RvR, Is.EqualTo(12), "the 80 bots at 36-49 keep their 15% of frontier RvR");
            Assert.That(target.Battlegrounds, Is.EqualTo(30 + 18), "the 120 bracket bots: 25% + their RvR 15%");
            Assert.That(target.SoloPve + target.GroupPve + target.RvR + target.Battlegrounds, Is.EqualTo(200));
        });
        var none = new AutonomousObjectiveAssignments.Allocation(60, 60, 30, 50);
        Assert.That(AutonomousObjectiveAssignments.BracketRvrToBattlegrounds(none, 0, 200), Is.EqualTo(none), "no bracket bot: unchanged");
        Assert.That(AutonomousObjectiveAssignments.BracketRvrToBattlegrounds(none, 200, 200),
            Is.EqualTo(new AutonomousObjectiveAssignments.Allocation(60, 60, 0, 80)), "all bracket bots: no frontier slot");
        var fiftyBand = AutonomousObjectiveAssignments.TargetForPopulation(100, true);
        Assert.That(AutonomousObjectiveAssignments.BracketRvrToBattlegrounds(fiftyBand, 0, 100), Is.EqualTo(fiftyBand), "level 50: unchanged");
    }

    [Test]
    public void MustersDoNotPickALowLevelForceForAFrontierSiegeOrDefence()
    {
        RvrOnly();
        // A level-22 gamebot never holds the RvR goal, which every frontier muster recruits from (the defence recruit and
        // the siege force both read AutonomousObjectiveAssignments.Is(bot, RvR)).
        Assert.That(AutonomousBotGoalPolicy.EnsureAllowed(22, eAutonomousObjectiveKind.RvR), Is.EqualTo(eAutonomousObjectiveKind.Battleground));
        // And even a force of level-22 bots in the frontier is never mustered for a keep siege or its defence.
        var keep = new AutonomousRvrEventLayer.LiveObjective("keep-857", "Dun Crauchon", AutonomousRvrEventLayer.Intent.AssaultKeep,
            eRealm.Hibernia, 163, 100, 100, 0, false, 0, 0, 2, 2);
        var roam = new AutonomousRvrEventLayer.LiveObjective("roam-857", "Patrol", AutonomousRvrEventLayer.Intent.Roam,
            eRealm.Hibernia, 163, 200, 200, 0, false, 0, 0, 0, 0);
        var opener = new AutonomousRvrEventLayer.Force("open-857", eRealm.Albion, 8, 50, 2);
        Assert.That(AutonomousRvrEventLayer.ChooseOrJoin(opener, new[] { keep, roam }, 1, 0).TargetId, Is.EqualTo("keep-857"), "a level-50 army opens it");
        foreach (eRealm realm in new[] { eRealm.Albion, eRealm.Hibernia, eRealm.Midgard })
        {
            var low = new AutonomousRvrEventLayer.Force($"low-857-{realm}", realm, 8, 22, 2, MinimumMemberLevel: 22);
            Assert.That(low.Strength.AtSiegeLevel, Is.False);
            AutonomousRvrEventLayer.Plan plan = AutonomousRvrEventLayer.ChooseOrJoin(low, new[] { keep, roam }, 2, 0);
            Assert.That(plan?.TargetId, Is.Not.EqualTo("keep-857"), $"{realm}: not mustered for the keep");
            Assert.That(plan?.IsSharedEvent ?? false, Is.False, $"{realm}: no shared event");
        }
    }
}
