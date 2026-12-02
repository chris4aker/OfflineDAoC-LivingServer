using System;
using System.Collections;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.Database;
using DOL.GS;
using DOL.GS.Tests;
using NUnit.Framework;

namespace DOL.UnitTests;

/// <summary>
/// #766 steps 2-3. The rc.3 log (1226c04e6f56, 25.8 h) joined to the navmesh-v1 meshes:
/// - cause 1: 5,923 of region 200's 7,776 route recoveries were aimed at a regroup rally or retreat point; 1,979 of the
///   2,004 regroup-only rallies (the members' mean) lay more than 512 above or below every floor of their column;
/// - cause 2: 860 recoveries in 14 minutes aimed at a march leader whose own keep route had failed where he stood;
/// - cause 3: 525 of region 200's 608 keep-route failures planned from a spot off the mesh (a keep wall, above or below
///   the floor).
/// Step 2 is the owner's capped hold (2026-11-27). Tests only.
/// </summary>
[TestFixture, NonParallelizable]
public class UT_RouteCauses766
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

    private static readonly IObjectDatabase EmptyDatabase =
        DispatchProxy.Create<IObjectDatabase, UT_UnobservedConcentration.EmptyReads>();
    private GameServer _previousServer;

    private sealed class InertServer : GameServer
    {
        protected override IObjectDatabase DataBaseImpl => EmptyDatabase;
    }

    [OneTimeSetUp]
    public void Setup()
    {
        DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);
        _previousServer = GameServer.Instance;
        GameServer.LoadTestDouble((InertServer)RuntimeHelpers.GetUninitializedObject(typeof(InertServer)));
    }

    [OneTimeTearDown]
    public void Restore() => GameServer.LoadTestDouble(_previousServer);

    // ---- cause 1: the regroup rally ----

    private static RvrCombatant Head(int x, int y, int z, bool pet = false) => new() { X = x, Y = y, Z = z, IsPet = pet };

    [Test]
    public void TheMainBodyIsWhereMostMembersStandNotTheMean()
    {
        // Deathsplitter's case: five members fighting near 436,835/368,198 and one released to the portal keep at 474,107/295,199.
        var side = ImmutableArray.Create(
            Head(436_800, 368_200, 3_400), Head(437_100, 368_000, 3_420), Head(436_500, 368_500, 3_380),
            Head(437_300, 368_600, 3_450), Head(436_900, 367_800, 3_410), Head(474_107, 295_199, 3_871));
        Vector3 mean = RvrFightBoard.Centroid(side)!.Value;
        Vector3 body = RvrFightBoard.MainBodySpot(side)!.Value;
        Assert.Multiple(() =>
        {
            Assert.That(Vector2.Distance(new(mean.X, mean.Y), new(436_800, 368_200)), Is.GreaterThan(5_000),
                "the mean lands far out between them");
            Assert.That(side.Any(h => h.X == (int)body.X && h.Y == (int)body.Y && h.Z == (int)body.Z), Is.True,
                "the main body is a member's own spot");
            Assert.That(Vector2.Distance(new(body.X, body.Y), new(436_800, 368_200)), Is.LessThan(RvrFightBoard.MainBodyRadius),
                "among the five, not at the portal keep");
            Assert.That(body, Is.EqualTo(new Vector3(436_900, 367_800, 3_410)), "a tie among the five goes to the one nearest the mean");
        });
    }

    [Test]
    public void TheMainBodyIgnoresPetsAndNeedsAHead()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RvrFightBoard.MainBodySpot(ImmutableArray<RvrCombatant>.Empty), Is.Null);
            Assert.That(RvrFightBoard.MainBodySpot(ImmutableArray.Create(Head(1, 1, 1, pet: true))), Is.Null);
            Assert.That(RvrFightBoard.MainBodySpot(ImmutableArray.Create(Head(100, 200, 300), Head(9_000, 9_000, 0, pet: true))),
                Is.EqualTo(new Vector3(100, 200, 300)), "a solo bot meets where it stands");
        });
    }

    [Test]
    public void APetAmongTheMembersIsNeverTheMeetingSpot()
    {
        // Four heads in a line 1,400 apart, and a pet in the middle of them: the pet has the most within 1,500 of it.
        var side = ImmutableArray.Create(Head(0, 0, 0), Head(1_400, 0, 0), Head(2_800, 0, 0), Head(4_200, 0, 0),
            Head(2_100, 0, 77, pet: true));
        Vector3 body = RvrFightBoard.MainBodySpot(side)!.Value;
        Assert.That(body.Z, Is.Not.EqualTo(77f), "a member's spot, never its pet's");
    }

    [Test]
    public void TheBoardCarriesTheMainBody()
    {
        var members = new[] { Head(1_000, 1_000, 10), Head(1_200, 1_000, 12), Head(40_000, 40_000, 900) };
        RvrFightBoard board = RvrFightBoard.Build(1, 200, eRealm.Midgard, members, []);
        Assert.That(board.FriendlyMainBody, Is.EqualTo(new Vector3(1_200, 1_000, 12)), "the pair, the one nearer the mean");
    }

    [Test]
    public void ARallyWithNoFloorOrNoWalkIsNotWalkedTo()
    {
        var rally = new Vector3(453_954, 323_890, 3_799);
        var floor = new Vector3(453_950, 323_880, 4_700);
        Assert.Multiple(() =>
        {
            Assert.That(RvrRegroupRally.Target(AutonomousGoalSnap.Outcome.OnMesh, rally, rally, true), Is.EqualTo((Vector3?)rally));
            Assert.That(RvrRegroupRally.Target(AutonomousGoalSnap.Outcome.Snapped, rally, floor, true), Is.EqualTo((Vector3?)floor),
                "its floor in the wider boxes, when walkable");
            Assert.That(RvrRegroupRally.Target(AutonomousGoalSnap.Outcome.Snapped, rally, floor, false), Is.Null,
                "a floor the bot can't walk to (a mountain top): rest where it stands");
            Assert.That(RvrRegroupRally.Target(AutonomousGoalSnap.Outcome.OnMesh, rally, rally, false), Is.Null);
            Assert.That(RvrRegroupRally.Target(AutonomousGoalSnap.Outcome.NoFloor, rally, rally, true), Is.Null,
                "no floor at all (rc.3: the raw point was pathed to every 3 s)");
            Assert.That(RvrRegroupRally.Target(AutonomousGoalSnap.Outcome.WrongFloor, rally, floor, true), Is.Null);
        });
    }

    [Test]
    public void TheRallyAnswerIsKeptBrieflyForTheSameRally()
    {
        var rally = new Vector3(10_000, 10_000, 0);
        Assert.Multiple(() =>
        {
            Assert.That(RvrRegroupRally.Keeps(rally, rally + new Vector3(200, 0, 0), 0, RvrRegroupRally.RecheckMilliseconds - 1), Is.True);
            Assert.That(RvrRegroupRally.Keeps(rally, rally + new Vector3(300, 0, 0), 0, 1), Is.False, "the rally moved");
            Assert.That(RvrRegroupRally.Keeps(rally, rally, 0, RvrRegroupRally.RecheckMilliseconds), Is.False, "checked again");
        });
    }

    // ---- cause 2: the march leader ----

    [Test]
    public void ALeaderWhoseRouteFailedStepsDown()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AutonomousRvrEventLayer.LeaderStepsDown(hasRoute: false, failedPlans: 1), Is.True);
            Assert.That(AutonomousRvrEventLayer.LeaderStepsDown(hasRoute: false, failedPlans: 0), Is.False, "still planning its first route");
            Assert.That(AutonomousRvrEventLayer.LeaderStepsDown(hasRoute: true, failedPlans: 0), Is.False, "walking its route");
            Assert.That(AutonomousRvrEventLayer.StepDownMarchLeader("rvr-keep-none", null, "test"), Is.False);
        });
    }

    [Test]
    public void AStrandedLeaderStepsDownForAMarcherWhoCanWalkAndIsNotPickedAgain()
    {
        RvrEventTestState.Clear();
        try
        {
            const string target = "rvr-keep-56";
            Stand a = Marcher(1, 600_379, 350_293), b = Marcher(2, 601_000, 351_000), c = Marcher(3, 602_000, 352_000);
            Seed(target, a, b, c);
            GameBot first = AutonomousRvrEventLayer.MarchLeader(target);
            Assert.That(first, Is.Not.Null);
            GameBot[] others = new GameBot[] { a, b, c }.Where(bot => bot != first).ToArray();
            // The marcher nearer the keep has a failing route too; the one further back can walk.
            AutonomousRvrEventLayer.ReportMarchLeading(target, first, routeFailing: true);
            AutonomousRvrEventLayer.ReportMarchLeading(target, others[0], routeFailing: false);
            AutonomousRvrEventLayer.ReportMarchLeading(target, others[1], routeFailing: true);

            Assert.That(AutonomousRvrEventLayer.StepDownMarchLeader(target, first, "keep route failed"), Is.True);
            // Its own route state resets (a key change clears the failures) while it still stands on its island: only the
            // stale list keeps it from being picked straight back.
            AutonomousRvrEventLayer.ReportMarchLeading(target, first, routeFailing: false);
            GameBot next = AutonomousRvrEventLayer.MarchLeader(target);
            Assert.Multiple(() =>
            {
                Assert.That(next, Is.Not.EqualTo(first), "the stranded leader is set aside, not picked again at once");
                Assert.That(next, Is.EqualTo(others[0]), "the marcher whose route works leads, though the other stands nearer the keep");
            });
        }
        finally { RvrEventTestState.Clear(); }
    }

    [Test]
    public void ALeaderStaysWhenEveryMarchersRouteFails()
    {
        RvrEventTestState.Clear();
        try
        {
            const string target = "rvr-keep-56";
            Stand a = Marcher(1, 600_379, 350_293), b = Marcher(2, 601_000, 351_000);
            Seed(target, a, b);
            GameBot first = AutonomousRvrEventLayer.MarchLeader(target);
            foreach (GameBot bot in new GameBot[] { a, b })
                AutonomousRvrEventLayer.ReportMarchLeading(target, bot, routeFailing: true);
            Assert.Multiple(() =>
            {
                Assert.That(AutonomousRvrEventLayer.StepDownMarchLeader(target, first, "keep route failed"), Is.False,
                    "no one to hand over to: the column isn't run through one leader at a time");
                Assert.That(AutonomousRvrEventLayer.MarchLeader(target), Is.EqualTo(first));
            });
        }
        finally { RvrEventTestState.Clear(); }
    }

    private static Stand Marcher(long id, int x, int y)
    {
        Stand bot = MakeBot(x, y);
        bot.DatabaseID = id;
        bot.TempProperties.SetProperty("RvrEventForce", $"rvr-{id}");
        return bot;
    }

    private static void Seed(string target, params Stand[] marchers)
    {
        Type type = typeof(AutonomousRvrEventLayer).GetNestedType("ActiveEvent", BindingFlags.NonPublic)!;
        object active = Activator.CreateInstance(type, nonPublic: true)!;
        void Set(string name, object value) => type.GetField(name)!.SetValue(active, value);
        Set("TargetId", target);
        Set("Target", new AutonomousRvrEventLayer.LiveObjective(target, "Caer Berkstead", AutonomousRvrEventLayer.Intent.AssaultKeep,
            eRealm.Albion, 0, 610_000, 360_000, 0, false, 0, 0, 0, 0));
        Set("AttackerRealm", eRealm.Hibernia);
        Set("DefenderRealm", eRealm.Albion);
        Set("ExpiresTick", long.MaxValue);
        Set("Marching", true);
        var mustered = (IDictionary)type.GetField("Mustered")!.GetValue(active)!;
        var attackers = (IDictionary)type.GetField("Attackers")!.GetValue(active)!;
        foreach (Stand bot in marchers)
        {
            mustered[bot.DatabaseID] = ($"rvr-{bot.DatabaseID}", 0L, (GameBot)bot, new Vector3(bot.X, bot.Y, bot.Z));
            attackers[$"rvr-{bot.DatabaseID}"] = 1;
        }
        var events = (IDictionary)typeof(AutonomousRvrEventLayer).GetField("Events", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        events[target] = active;
    }

    // ---- cause 3: the keep-route origin ----

    [Test]
    public void TheKeepRouteFloorStepTakesTheNearFloorThenTheWideOne()
    {
        var near = new Vector3(400_010, 368_960, 3_656);
        var wide = new Vector3(400_020, 368_971, 3_656);
        Assert.Multiple(() =>
        {
            Assert.That(KeepRouteFloorStep.Choose(near, wide, _ => false), Is.EqualTo((Vector3?)near), "the ordinary floor step first");
            Assert.That(KeepRouteFloorStep.Choose(null, wide, _ => true), Is.EqualTo((Vector3?)wide),
                "a wall top 1,070 above the floor (Dun Bolg, rc.3): the wider box");
            Assert.That(KeepRouteFloorStep.Choose(null, wide, _ => false), Is.Null, "a floor that doesn't lead on is no step");
            Assert.That(KeepRouteFloorStep.Choose(null, null, _ => true), Is.Null);
            Assert.That(KeepRouteFloorStep.Choose(null, new Vector3(float.NaN, 0, 0), _ => true), Is.Null);
            Assert.That(KeepRouteFloorStep.WideVertical, Is.EqualTo(AutonomousGoalSnap.WideBoxes[^1].Vertical), "never wider than the snap's widest box");
            Assert.That(KeepRouteFloorStep.WideHorizontal, Is.EqualTo(AutonomousGoalSnap.WideBoxes[^1].Horizontal));
        });
    }

    // ---- step 2: the capped hold ----

    [Test]
    public void TheCapFollowsTheTierWithJitterAndAHiddenStealtherWaitsLongest()
    {
        Assert.Multiple(() =>
        {
            foreach ((RvrSkillTier tier, long cap) in new[] { (RvrSkillTier.Casual, 120_000L), (RvrSkillTier.Average, 180_000L), (RvrSkillTier.Veteran, 240_000L) })
            {
                Assert.That(RvrSightSizeUp.HoldCapMilliseconds(tier, false, 0.5), Is.EqualTo(cap), $"{tier}: about its figure");
                Assert.That(RvrSightSizeUp.HoldCapMilliseconds(tier, false, 0), Is.EqualTo((long)(cap * 0.85)), $"{tier}: jitter down");
                Assert.That(RvrSightSizeUp.HoldCapMilliseconds(tier, false, 1), Is.EqualTo((long)(cap * 1.15)), $"{tier}: jitter up");
            }
            Assert.That(RvrSightSizeUp.HoldCapMilliseconds(RvrSkillTier.Casual, false, 1),
                Is.LessThan(RvrSightSizeUp.HoldCapMilliseconds(RvrSkillTier.Veteran, false, 0)), "a casual bot never outwaits a veteran");
            Assert.That(RvrSightSizeUp.HoldCapMilliseconds(RvrSkillTier.Veteran, true, 0), Is.EqualTo(300_000L), "a hidden stealther: up to 5 minutes");
            Assert.That(RvrSightSizeUp.HoldCapMilliseconds(RvrSkillTier.Casual, true, 1), Is.InRange(281_000L, 283_000L), "never past 5, a little jitter down");
            Assert.That(RvrSightSizeUp.HoldCapMilliseconds(RvrSkillTier.Veteran, false, 1),
                Is.LessThan(RvrSightSizeUp.HoldCapMilliseconds(RvrSkillTier.Veteran, true, 1)), "a hidden stealther outwaits the rest");
            Assert.That(RvrSightSizeUp.HoldCapMilliseconds(RvrSkillTier.Average, false, -3), Is.EqualTo((long)(180_000 * 0.85)), "the roll is clamped");
        });
    }

    [Test]
    public void TheCapCountsFromTheFirstFreshBackOff()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RvrSightSizeUp.CapReached(1_180_000, 1_000_000, 180_000), Is.True);
            Assert.That(RvrSightSizeUp.CapReached(1_179_999, 1_000_000, 180_000), Is.False);
            Assert.That(RvrSightSizeUp.CapReached(9_000_000, 0, 180_000), Is.False, "no fresh back-off, no cap");
        });
    }

    [Test]
    public void ARouteMeetsTheContactAtItOrThroughIt()
    {
        var contact = new Vector2(440_000, 300_000);
        var bot = new Vector2(436_000, 300_000);   // 4,000 west of the enemies, where its back-off left it
        Assert.Multiple(() =>
        {
            Assert.That(RvrSightSizeUp.RouteMeetsContact(bot, contact + new Vector2(1_000, 0), contact), Is.True, "the goal is at them");
            Assert.That(RvrSightSizeUp.RouteMeetsContact(bot, new Vector2(450_000, 300_500), contact), Is.True, "the way passes through them");
            Assert.That(RvrSightSizeUp.RouteMeetsContact(bot, new Vector2(426_000, 300_000), contact), Is.False, "the goal lies the other way");
            Assert.That(RvrSightSizeUp.RouteMeetsContact(bot, new Vector2(436_000, 290_000), contact), Is.False, "the way runs past at 4,000");
            Assert.That(RvrSightSizeUp.RouteMeetsContact(bot, bot, contact), Is.False, "standing still");
        });
    }

    [Test]
    public void AtTheCapARouteClearOfTheContactResumesAndARepeatNoLongerHolds()
    {
        var controller = new AutonomousWorldBotController();
        var bot = MakeBot(436_000, 300_000);
        var contact = new Vector2(440_000, 300_000);
        long fresh = 1_000_000, now = fresh + 200_000;
        Field("_sightContactCentre").SetValue(controller, (Vector2?)contact);
        Field("_sightContactEnemies").SetValue(controller, 3);
        Field("_sightContactTick").SetValue(controller, now - 1_000);
        Field("_sightFreshTick").SetValue(controller, fresh);
        Field("_sightHoldStarted").SetValue(controller, now - 20_000);
        Field("_sightHoldUntil").SetValue(controller, now + 10_000);
        Field("_issuedRouteDestination").SetValue(controller, (Vector3?)new Vector3(426_000, 300_000, 3_000));

        bool owns = (bool)typeof(AutonomousWorldBotController).GetMethod("CapSightHold", Hidden)!.Invoke(controller, [bot, now])!;
        Assert.Multiple(() =>
        {
            Assert.That(owns, Is.False, "no fall-back: it goes back to its route");
            Assert.That(Field("_sightHoldUntil").GetValue(controller), Is.EqualTo(0L), "the hold ended");
            Assert.That(Field("_sightCapped").GetValue(controller), Is.True);
            Assert.That(Field("_sightFallBack").GetValue(controller), Is.Null);
            Assert.That(Field("_issuedRouteDestination").GetValue(controller), Is.Not.Null, "its destination is kept");
        });

        // The same enemies are still in view: a repeat neither holds nor stops it now.
        int stops = bot.Stops;
        var enemies = new GameLiving[] { MakeBot(contact.X, contact.Y), MakeBot(contact.X + 200, contact.Y) };
        typeof(AutonomousWorldBotController).GetMethod("StartSightBackOff", Hidden)!.Invoke(controller, [bot, enemies, enemies[0], now + 2_000]);
        Assert.Multiple(() =>
        {
            Assert.That(Field("_sightHoldUntil").GetValue(controller), Is.EqualTo(0L), "no new hold");
            Assert.That(bot.Stops, Is.EqualTo(stops), "not stopped");
            Assert.That(Field("_sightContactTick").GetValue(controller), Is.EqualTo(now + 2_000), "the memory slides");
        });

        // New sight (more enemies) is a fresh back-off again, and the cap starts over.
        var more = enemies.Concat([MakeBot(contact.X, contact.Y + 200), MakeBot(contact.X + 200, contact.Y + 200)]).ToArray();
        typeof(AutonomousWorldBotController).GetMethod("StartSightBackOff", Hidden)!.Invoke(controller, [bot, more, more[0], now + 4_000]);
        Assert.Multiple(() =>
        {
            Assert.That(Field("_sightCapped").GetValue(controller), Is.False);
            Assert.That(Field("_sightFreshTick").GetValue(controller), Is.EqualTo(now + 4_000));
            Assert.That(Field("_sightHoldUntil").GetValue(controller), Is.EqualTo(now + 4_000 + RvrSightSizeUp.WaitMilliseconds));
        });
    }

    [Test]
    public void TheWholeRemainingRouteIsCheckedLegByLeg()
    {
        var contact = new Vector2(440_000, 300_000);
        var bot = new Vector2(436_000, 300_000);
        Assert.Multiple(() =>
        {
            Assert.That(RvrSightSizeUp.PathMeetsContact(bot, [new(433_000, 300_000), new(450_000, 300_000)], contact), Is.True,
                "the leg walked now is clear, the next one runs through them");
            Assert.That(RvrSightSizeUp.PathMeetsContact(bot, [new(433_000, 300_000), new(433_000, 290_000)], contact), Is.False);
            Assert.That(RvrSightSizeUp.PathMeetsContact(bot, [], contact), Is.False, "no route");
            Assert.That(RvrSightSizeUp.PathMeetsContact(bot, [new(433_000, 300_000), new(441_000, 299_000)], contact), Is.True,
                "the objective itself is at them");
        });
    }

    [Test]
    public void ACappedBotClosingOnTheContactIsStopped()
    {
        var contact = new Vector2(440_000, 300_000);
        Assert.Multiple(() =>
        {
            Assert.That(RvrSightSizeUp.ClosesOn(new(438_500, 300_000), new(445_000, 300_000), contact), Is.True,
                "inside the back-off distance, walking toward them");
            Assert.That(RvrSightSizeUp.ClosesOn(new(438_500, 300_000), new(430_000, 300_000), contact), Is.False, "walking away");
            Assert.That(RvrSightSizeUp.ClosesOn(new(436_000, 300_000), new(445_000, 300_000), contact), Is.False,
                "outside the back-off distance (its clear route keeps it there)");
            Assert.That(RvrSightSizeUp.ClosesOn(new(438_500, 300_000), null, contact), Is.False, "not walking");
        });
    }

    [Test]
    public void AtTheCapAKeepRouteThatCrossesTheEnemiesLaterGivesUpTheKeep()
    {
        var controller = new AutonomousWorldBotController();
        var bot = MakeBot(436_000, 300_000);
        var contact = new Vector2(440_000, 300_000);
        long now = 1_200_000;
        Capped(controller, contact, now);
        // Keep travel: the leg walked now (west) is clear; the next point lies beyond the enemies, and so does the keep.
        Field("_keepTravelPoints").SetValue(controller, new[] { new Vector3(433_000, 300_000, 3_000), new Vector3(450_000, 300_000, 3_000) });
        Field("_keepTravelIndex").SetValue(controller, 0);
        Field("_issuedRouteDestination").SetValue(controller, (Vector3?)new Vector3(433_000, 300_000, 3_000));
        // The keep's own place is in another region here, so only the keep route's remaining points can show the crossing.
        Field("_rvrDestination").SetValue(controller, Destination("rvr-keep-51", 1, 452_000, 300_000));
        Field("_sightRetreatChoice").SetValue(controller, (Func<GameBot, Vector3, Vector3, RvrRetreatChoice>)((_, here, _) =>
            new RvrRetreatChoice(RvrRetreatKind.Away, here, ImmutableArray<Vector3>.Empty, "", 0)));

        bool owns = Cap(controller, bot, now);
        Assert.Multiple(() =>
        {
            Assert.That(owns, Is.False, "no friendly place in reach: it picks anew");
            Assert.That(Field("_rvrDestination").GetValue(controller), Is.Null, "the keep itself is given up");
            Assert.That(Field("_keepTravelPoints").GetValue(controller), Is.Null, "and the route to it, so it isn't walked again");
            Assert.That(Field("_sightAvoidId").GetValue(controller), Is.EqualTo("rvr-keep-51"));
            Assert.That(Avoids(controller, "rvr-keep-51", 1, 452_000, 300_000, now + 60_000), Is.True, "kept out of its picks");
            Assert.That(Avoids(controller, "rvr-roam-51", 1, 452_000, 300_000, now + 60_000), Is.True, "a pick at the same place too");
            Assert.That(Avoids(controller, "rvr-keep-52", 1, 470_000, 300_000, now + 60_000), Is.False, "another keep is fine");
            Assert.That(Avoids(controller, "rvr-keep-51", 1, 452_000, 300_000, now + AutonomousFailedGoalMemory.CooldownMilliseconds), Is.False,
                "for the failed-goal cooldown only");
        });
    }

    [Test]
    public void AtTheCapAnObjectiveBeyondTheEnemiesIsGivenUpThoughTheLegIsClear()
    {
        var controller = new AutonomousWorldBotController();
        var bot = MakeBot(436_000, 300_000);
        long now = 1_200_000;
        Capped(controller, new Vector2(440_000, 300_000), now);
        Field("_issuedRouteDestination").SetValue(controller, (Vector3?)new Vector3(433_000, 300_000, 3_000));
        Field("_rvrDestination").SetValue(controller, Destination("rvr-camp-x", 0, 452_000, 300_000));
        Field("_sightRetreatChoice").SetValue(controller, (Func<GameBot, Vector3, Vector3, RvrRetreatChoice>)((_, here, _) =>
            new RvrRetreatChoice(RvrRetreatKind.Away, here, ImmutableArray<Vector3>.Empty, "", 0)));
        Cap(controller, bot, now);
        Assert.Multiple(() =>
        {
            Assert.That(Field("_rvrDestination").GetValue(controller), Is.Null, "the objective's own place lies past them");
            Assert.That(Field("_sightAvoidId").GetValue(controller), Is.EqualTo("rvr-camp-x"));
        });
    }

    [Test]
    public void AtTheCapTheFallBackWalksTowardAFriendlyPlaceWaypointByWaypoint()
    {
        var controller = new AutonomousWorldBotController();
        var bot = MakeBot(436_000, 300_000);
        var contact = new Vector2(440_000, 300_000);
        long now = 1_200_000;
        Capped(controller, contact, now);
        Field("_issuedRouteDestination").SetValue(controller, (Vector3?)new Vector3(450_000, 300_000, 3_000));
        var first = new Vector3(430_000, 300_000, 3_000);
        var keep = new Vector3(424_000, 301_000, 3_000);
        Field("_sightRetreatChoice").SetValue(controller, (Func<GameBot, Vector3, Vector3, RvrRetreatChoice>)((_, _, _) =>
            new RvrRetreatChoice(RvrRetreatKind.Keep, keep, ImmutableArray.Create(first, keep), "Dun Bolg", 1)));

        Assert.That(Cap(controller, bot, now), Is.True, "the fall-back owns the turn");
        Assert.That(Field("_sightFallBack").GetValue(controller), Is.EqualTo(new[] { first, keep }));

        var brain = (BotBrain)bot.Brain;
        Assert.That(FallBack(controller, bot, brain, now + 1_000), Is.True);
        Assert.That(bot.Paths, Is.EqualTo(new[] { first }), "to the first waypoint");
        bot.X = (int)first.X; bot.Y = (int)first.Y;
        Assert.That(FallBack(controller, bot, brain, now + 30_000), Is.True);
        Assert.That(bot.Paths[^1], Is.EqualTo(keep), "then on to the keep");
        bot.X = (int)keep.X; bot.Y = (int)keep.Y;
        Assert.Multiple(() =>
        {
            Assert.That(FallBack(controller, bot, brain, now + 60_000), Is.False, "arrived: it goes back to its own turn");
            Assert.That(Field("_sightFallBack").GetValue(controller), Is.Null);
        });

        // A fall-back that runs out of time ends too.
        Field("_sightFallBack").SetValue(controller, new[] { first, keep });
        Field("_sightFallBackIndex").SetValue(controller, 0);
        Field("_sightFallBackUntil").SetValue(controller, now);
        bot.X = 436_000; bot.Y = 300_000;
        Assert.That(FallBack(controller, bot, brain, now + 1), Is.False, "timed out");
    }

    [Test]
    public void ACappedBotClosingOnThemWithNowhereToFallBackHoldsWhereTheBrainSeesIt()
    {
        var controller = new AutonomousWorldBotController();
        var bot = MakeBot(438_500, 300_000);
        var contact = new Vector2(440_000, 300_000);
        long now = 1_200_000;
        Capped(controller, contact, now);
        Field("_sightHoldUntil").SetValue(controller, 0L);   // the capped hold already ended
        Field("_sightCapped").SetValue(controller, true);
        Field("_issuedRouteDestination").SetValue(controller, (Vector3?)new Vector3(445_000, 300_000, 3_000));
        NowhereToFallBack(controller);
        var enemies = new GameLiving[] { MakeBot(contact.X, contact.Y) };
        Gate(controller, bot, enemies, now + 1_000);
        long until = (long)Field("_sightHoldUntil").GetValue(controller)!;
        Assert.Multiple(() =>
        {
            Assert.That(bot.Stops, Is.EqualTo(1), "it stops");
            Assert.That(until, Is.EqualTo(now + 1_000 + RvrSightSizeUp.WaitMilliseconds), "and holds: the brain's hold owns the turn");
            Assert.That(Field("_sightHoldQuiet").GetValue(controller), Is.True);
            Assert.That(RvrSightSizeUp.HoldStep(now + 2_000, until, true, false, true), Is.Null, "still holding a think later");
            Assert.That(Field("_issuedRouteDestination").GetValue(controller), Is.Null, "its route order is cleared, not walked on");
        });
        // Its next think sees them again, its travel having ordered the old way once more: no second turn-away, and the
        // hold isn't re-armed (it ends after the wait).
        Field("_issuedRouteDestination").SetValue(controller, (Vector3?)new Vector3(445_000, 300_000, 3_000));
        Gate(controller, bot, enemies, now + 5_000);
        Assert.That(Field("_sightHoldUntil").GetValue(controller), Is.EqualTo(until));
    }

    [Test]
    public void ACappedBotWithANewDestinationPastThemNeverClosesInOverSeveralThinks()
    {
        var controller = new AutonomousWorldBotController();
        var bot = MakeBot(438_500, 300_000);   // inside the back-off distance of them
        var brain = (BotBrain)bot.Brain;
        brain.Body = bot;
        var contact = new Vector2(440_000, 300_000);
        long now = 1_200_000;
        Capped(controller, contact, now);
        Field("_sightHoldUntil").SetValue(controller, 0L);
        Field("_sightCapped").SetValue(controller, true);
        // A fresh pick after the cap: another keep, its route past the same enemies.
        Field("_rvrDestination").SetValue(controller, Destination("rvr-keep-52", 0, 455_000, 300_000));
        Field("_keepTravelPoints").SetValue(controller, new[] { new Vector3(442_000, 300_000, 3_000), new Vector3(455_000, 300_000, 3_000) });
        Field("_keepTravelIndex").SetValue(controller, 0);
        var keep = new Vector3(425_000, 300_000, 3_000);
        Field("_sightRetreatChoice").SetValue(controller, (Func<GameBot, Vector3, Vector3, RvrRetreatChoice>)((_, _, _) =>
            new RvrRetreatChoice(RvrRetreatKind.Keep, keep, ImmutableArray.Create(new Vector3(432_000, 300_000, 3_000), keep), "Dun Bolg", 1)));
        var enemies = new GameLiving[] { MakeBot(contact.X, contact.Y) };
        float start = Vector2.Distance(new(bot.X, bot.Y), contact);
        MethodInfo holds = typeof(AutonomousWorldBotController).GetMethod("HoldsForSightSizeUp", Hidden)!;
        for (int think = 0; think < 6; think++)
        {
            Gate(controller, bot, enemies, now + 1_000 + think * 3_000);   // the threat scan sees them every think
            Assert.That((bool)holds.Invoke(controller, [brain])!, Is.True, $"think {think}: the fall-back owns the turn");
            // The mover walks 300 toward the last order.
            Vector3 to = bot.Paths[^1];
            Vector2 step = Vector2.Normalize(new Vector2(to.X - bot.X, to.Y - bot.Y)) * 300;
            bot.X += (int)step.X; bot.Y += (int)step.Y;
            Assert.That(Vector2.Distance(new(bot.X, bot.Y), contact), Is.GreaterThan(start), $"think {think}: never closer to them");
        }
        Assert.Multiple(() =>
        {
            Assert.That(Field("_rvrDestination").GetValue(controller), Is.Null, "the keep past them is given up");
            Assert.That(Avoids(controller, "rvr-keep-52", 0, 455_000, 300_000, now + 60_000), Is.True);
            Assert.That(bot.Paths.TrueForAll(p => p.X < bot.X + 1), Is.True, "every order led away (west)");
        });
    }

    [Test]
    public void APickWhoseWayRunsThroughTheContactIsNotTaken()
    {
        var controller = new AutonomousWorldBotController();
        var bot = MakeBot(436_000, 300_000);
        var contact = new Vector2(440_000, 300_000);
        long now = 1_200_000;
        Capped(controller, contact, now);
        MethodInfo blocks = typeof(AutonomousWorldBotController).GetMethod("SightContactBlocks", Hidden)!;
        bool Blocks(int x, int y, long at) => (bool)blocks.Invoke(controller, [bot, (ushort)0, x, y, at])!;
        Assert.That(Blocks(455_000, 300_000, now), Is.False, "not capped yet: the hold itself keeps it back");
        Field("_sightCapped").SetValue(controller, true);
        Assert.Multiple(() =>
        {
            Assert.That(Blocks(455_000, 300_000, now), Is.True, "past them");
            Assert.That(Blocks(425_000, 300_000, now), Is.False, "the other way");
            Assert.That(Blocks(455_000, 300_000, now - 1_000 + RvrSightSizeUp.RepeatCooldownMilliseconds), Is.False,
                "once they haven't been seen for the cooldown");
        });
    }

    [Test]
    public void ACappedBotNearThemMayStillPickAWayAwayFromThem()
    {
        // The third review's probe (tmp/970r-nearpick): 1,500 west of them, where a turn-away leaves it.
        var controller = new AutonomousWorldBotController();
        var bot = MakeBot(438_500, 300_000);
        var contact = new Vector2(440_000, 300_000);
        long now = 1_200_000;
        Capped(controller, contact, now);
        Field("_sightCapped").SetValue(controller, true);
        MethodInfo blocks = typeof(AutonomousWorldBotController).GetMethod("SightContactBlocks", Hidden)!;
        bool Blocks(int x, int y) => (bool)blocks.Invoke(controller, [bot, (ushort)0, x, y, now])!;
        Assert.Multiple(() =>
        {
            Assert.That(Blocks(420_000, 300_000), Is.False, "a pick 18,500 the other way, away from them");
            Assert.That(Blocks(438_000, 320_000), Is.False, "a pick off to the side that never comes closer");
            Assert.That(Blocks(455_000, 300_000), Is.True, "a pick past them is still refused");
            Assert.That(Blocks(441_000, 300_500), Is.True, "and a pick at them");
        });
    }

    [Test]
    public void FromInsideTheRadiusOnlyAWayThatComesCloserMeetsThem()
    {
        var contact = new Vector2(440_000, 300_000);
        var near = new Vector2(438_500, 300_000);
        Assert.Multiple(() =>
        {
            Assert.That(RvrSightSizeUp.RouteMeetsContact(near, new(420_000, 300_000), contact), Is.False, "straight away");
            Assert.That(RvrSightSizeUp.RouteMeetsContact(near, new(455_000, 300_000), contact), Is.True, "through them");
            Assert.That(RvrSightSizeUp.PathMeetsContact(near, [new(430_000, 300_000), new(420_000, 300_000)], contact), Is.False,
                "a whole route leading off");
            Assert.That(RvrSightSizeUp.PathMeetsContact(near, [new(430_000, 300_000), new(450_000, 300_000)], contact), Is.True,
                "a route that turns back through them");
            Assert.That(RvrSightSizeUp.FallBackWorth(near, new(435_500, 300_000), contact), Is.True, "3,000 straight away");
            Assert.That(RvrSightSizeUp.FallBackWorth(near, near, contact), Is.False, "no walk at all");
            Assert.That(RvrSightSizeUp.FallBackWorth(near, new(441_000, 299_000), contact), Is.False, "toward them");
        });
    }

    [Test]
    public void ACappedBotWithNoFriendlyPlaceWalksAwayOverSeveralThinksAndMayPickAnewThere()
    {
        var controller = new AutonomousWorldBotController();
        var bot = MakeBot(438_500, 300_000);
        var brain = (BotBrain)bot.Brain;
        brain.Body = bot;
        var contact = new Vector2(440_000, 300_000);
        long now = 1_200_000;
        Capped(controller, contact, now);
        Field("_sightHoldUntil").SetValue(controller, 0L);
        Field("_sightCapped").SetValue(controller, true);
        Field("_issuedRouteDestination").SetValue(controller, (Vector3?)new Vector3(455_000, 300_000, 3_000));
        // Deep in enemy land: no friendly keep, portal keep or milegate in reach, only straight away (3,000).
        var away = new Vector3(435_500, 300_000, 3_000);
        Field("_sightRetreatChoice").SetValue(controller, (Func<GameBot, Vector3, Vector3, RvrRetreatChoice>)((_, _, _) =>
            new RvrRetreatChoice(RvrRetreatKind.Away, away, ImmutableArray<Vector3>.Empty, "", 0)));
        var enemies = new GameLiving[] { MakeBot(contact.X, contact.Y) };
        MethodInfo holds = typeof(AutonomousWorldBotController).GetMethod("HoldsForSightSizeUp", Hidden)!;
        float start = Vector2.Distance(new(bot.X, bot.Y), contact);
        bool owned = true;
        int think = 0;
        for (; think < 20 && owned; think++)
        {
            Gate(controller, bot, enemies, now + 1_000 + think * 3_000);
            owned = (bool)holds.Invoke(controller, [brain])!;
            if (!owned)
                break;
            Assert.That(Field("_sightHoldUntil").GetValue(controller), Is.EqualTo(0L), $"think {think}: walking, not standing in a hold");
            Vector3 to = bot.Paths[^1];
            Vector2 step = new Vector2(to.X - bot.X, to.Y - bot.Y);
            step = step.Length() > 300 ? Vector2.Normalize(step) * 300 : step;
            bot.X += (int)step.X; bot.Y += (int)step.Y;
            Assert.That(Vector2.Distance(new(bot.X, bot.Y), contact), Is.GreaterThan(start), $"think {think}: never closer");
        }
        MethodInfo blocks = typeof(AutonomousWorldBotController).GetMethod("SightContactBlocks", Hidden)!;
        Assert.Multiple(() =>
        {
            Assert.That(owned, Is.False, "the walk ends at the retreat point");
            Assert.That(Vector2.Distance(new(bot.X, bot.Y), new(away.X, away.Y)), Is.LessThanOrEqualTo(RvrRetreatPoint.WaypointReach));
            Assert.That((bool)blocks.Invoke(controller, [bot, (ushort)0, 420_000, 300_000, now + 60_000])!, Is.False,
                "from there it may pick a way off from them");
        });
    }

    private static void NowhereToFallBack(AutonomousWorldBotController controller) =>
        Field("_sightRetreatChoice").SetValue(controller, (Func<GameBot, Vector3, Vector3, RvrRetreatChoice>)((_, here, _) =>
            new RvrRetreatChoice(RvrRetreatKind.Away, here, ImmutableArray<Vector3>.Empty, "", 0)));

    private static void Gate(AutonomousWorldBotController controller, GameBot bot, GameLiving[] enemies, long now) =>
        typeof(AutonomousWorldBotController).GetMethod("StartSightBackOff", Hidden)!.Invoke(controller, [bot, enemies, enemies[0], now]);

    private static void Capped(AutonomousWorldBotController controller, Vector2 contact, long now)
    {
        Field("_sightContactCentre").SetValue(controller, (Vector2?)contact);
        Field("_sightContactEnemies").SetValue(controller, 3);
        Field("_sightContactTick").SetValue(controller, now - 1_000);
        Field("_sightFreshTick").SetValue(controller, now - 200_000);
        Field("_sightHoldStarted").SetValue(controller, now - 20_000);
        Field("_sightHoldUntil").SetValue(controller, now + 10_000);
    }

    private static bool Cap(AutonomousWorldBotController controller, GameBot bot, long now) =>
        (bool)typeof(AutonomousWorldBotController).GetMethod("CapSightHold", Hidden)!.Invoke(controller, [bot, now])!;

    private static bool FallBack(AutonomousWorldBotController controller, GameBot bot, BotBrain brain, long now) =>
        (bool)typeof(AutonomousWorldBotController).GetMethod("FollowSightFallBack", Hidden)!.Invoke(controller, [bot, brain, now])!;

    private static bool Avoids(AutonomousWorldBotController controller, string id, ushort region, int x, int y, long now) =>
        (bool)typeof(AutonomousWorldBotController).GetMethod("SightAvoids", Hidden)!.Invoke(controller, [id, region, x, y, now])!;

    private static object Destination(string id, ushort region, int x, int y)
    {
        Type type = typeof(AutonomousWorldBotController).GetNestedType("CampDestination", BindingFlags.NonPublic)!;
        ConstructorInfo ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        object[] args = ctor.GetParameters().Select(p => p.Name switch
        {
            "Id" => id, "MonsterName" => id, "ZoneName" => "", "RegionId" => region, "X" => x, "Y" => y, "Z" => 3_000,
            "LiveMobCount" => 1, "IsDungeon" => false, "IsFrontier" => true,
            _ => p.HasDefaultValue ? p.DefaultValue : (p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null),
        }).ToArray();
        return ctor.Invoke(args);
    }

    // ---- wiring ----

    [Test]
    public void TheFixesAreWiredWhereTheRowsCameFrom()
    {
        string regroup = Source("AutonomousWorldBotController.RvrEngagement.cs");
        string rally = Source("AutonomousWorldBotController.Rally.cs");
        string keep = Source("AutonomousWorldBotController.KeepTravel.cs");
        string sight = Source("AutonomousWorldBotController.SightSizeUp.cs");
        string runtime = Source("RvrEngagementRuntime.cs");
        int follow = rally.IndexOf("FollowKeepTravel(bot, _rvrDestination);\n            // #766", StringComparison.Ordinal);
        int stepDown = rally.IndexOf("AutonomousRvrEventLayer.StepDownMarchLeader(targetId, bot, \"keep route failed\")", StringComparison.Ordinal);
        int leading = rally.IndexOf("SetRvrStatus(bot, \"Leading the army\"", StringComparison.Ordinal);
        int floorStep = keep.IndexOf("if (TryKeepPlanFloorStep(bot, destination, current, now))", StringComparison.Ordinal);
        int origin = keep.IndexOf("_keepPlanningOrigin = current;", StringComparison.Ordinal);
        int hold = sight.IndexOf("string resume = RvrSightSizeUp.HoldStep(", StringComparison.Ordinal);
        int cap = sight.IndexOf("if (!_sightCapped && RvrSightSizeUp.CapReached(now, _sightFreshTick, SightHoldCap(bot)))", StringComparison.Ordinal);
        Assert.Multiple(() =>
        {
            Assert.That(regroup, Does.Contain(": board.FriendlyMainBody;"), "the regroup meets at the main body");
            Assert.That(regroup, Does.Not.Contain(": board.FriendlyCentroid;"), "not at the mean");
            Assert.That(regroup, Does.Contain("Vector3? walkTo = RvrStanceSnapRally(bot, rally, now);"));
            Assert.That(regroup, Does.Contain("if (walkTo is Vector3 to && distance > RvrEngagement.RallyArriveRadius)"),
                "no walk to a rally with no floor or no way there");
            Assert.That(regroup, Does.Contain("Zone zone = region?.GetZone((int)rally.X, (int)rally.Y);"), "snapped in the rally's own zone");
            Assert.That(regroup, Does.Contain("AutonomousGoalSnap.IsReachableFrom(nav, bot.CurrentZone == zone ? zone : null, current, floor)"));
            Assert.That(runtime, Does.Contain("Vector3 rally = plan.RallyPoint ?? board.FriendlyMainBody;"), "the row names the walked rally");
            Assert.That(follow, Is.GreaterThan(0));
            Assert.That(stepDown, Is.GreaterThan(follow), "the leader steps down right after its own route failed");
            Assert.That(leading, Is.GreaterThan(stepDown));
            Assert.That(floorStep, Is.GreaterThan(0));
            Assert.That(origin, Is.GreaterThan(floorStep), "the floor step comes before the plan takes its origin");
            Assert.That(keep, Does.Contain("RVR_KEEP_ROUTE_FLOOR_STEP bot="));
            Assert.That(keep, Does.Contain("if (!MayTryFloorStep(bot, current, goal))"), "the floor step's own budget");
            Assert.That(keep, Does.Contain("FloorEntersGatedKeep(bot, current, step)"), "never into a keep gated to it");
            Assert.That(keep, Does.Contain("AutonomousRvrUnseenMove.Holds(bot, step, \"keep_route_floor_step\")"), "not in a player's sight");
            Assert.That(cap, Is.GreaterThan(hold), "the cap is checked after the hold's own ends");
            Assert.That(sight, Does.Contain("EndSightHold(bot, \"cap\", now);"));
            Assert.That(sight, Does.Contain("(next != null ? $\" next={next}\" : string.Empty)"), "the resume row says what follows the cap");
            Assert.That(sight, Does.Contain("if (_sightFallBack != null)\n            return FollowSightFallBack(bot, brain, now);"));
        });
    }

    private static string Source(string file)
    {
        string dir = TestContext.CurrentContext.TestDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "source", "server", "GameServer", "bots", "BotBrain.cs")))
            dir = Path.GetDirectoryName(dir);
        Assert.That(dir, Is.Not.Null, "repository root");
        return File.ReadAllText(Path.Combine(dir, "source", "server", "GameServer", "bots", "autonomous", file)).Replace("\r\n", "\n");
    }

    private static FieldInfo Field(string name) => typeof(AutonomousWorldBotController).GetField(name, Hidden)
        ?? throw new AssertionException("AutonomousWorldBotController has no field " + name);

    private static Stand MakeBot(float x, float y)
    {
        var bot = (Stand)RuntimeHelpers.GetUninitializedObject(typeof(Stand));
        typeof(GameLiving).GetField("<TempProperties>k__BackingField", Hidden)!.SetValue(bot, new PropertyCollection());
        typeof(GameNPC).GetField("m_brains", Hidden)!.SetValue(bot, new ArrayList());
        typeof(GameNPC).GetField("m_ownBrain", Hidden)!.SetValue(bot, new BotBrain());
        bot.X = (int)x; bot.Y = (int)y; bot.Z = 3000;
        var mover = new NpcMovementComponent(bot);
        bot.movementComponent = mover;
        ((GameLiving)bot).movementComponent = mover;
        return bot;
    }

    private sealed class Stand : GameBot
    {
        public Stand() : base((OfflineWorldBotRecord)null) { }
        public int Stops;
        // Made with GetUninitializedObject: no field initializers run.
        private System.Collections.Generic.List<Vector3> _paths;
        public System.Collections.Generic.List<Vector3> Paths => _paths ??= new();
        public override bool IsAlive => true;
        public override short MaxSpeed => 200;
        public override bool IsMoving => false;
        public override GameObject.eObjectState ObjectState { get => GameObject.eObjectState.Active; set { } }
        public override void PathTo(Vector3 position, short speed) => Paths.Add(position);
        public override int X { get; set; }
        public override int Y { get; set; }
        public override int Z { get; set; }
        public override void StopAttack() { }
        public override void StopMoving() => Stops++;
        public override void StopMovingOnPath() { }
    }
}
