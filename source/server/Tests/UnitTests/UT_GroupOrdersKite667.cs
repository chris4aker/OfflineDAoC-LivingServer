using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using O = DOL.GS.PlayerGroupOrders;

namespace DOL.GS.Tests;

/// <summary>
/// #667 step 2b: kite back (owner answer 120A), the pure rules: the words, where it works, the formation it sets, its end,
/// who kites, the leg (length, direction, no mistakes) and the player's bound, and the melee screen. The world wiring is
/// UT_GroupOrdersKite667Harness. Tests only until seen in a PC log.
/// </summary>
[TestFixture]
public class UT_GroupOrdersKite667
{
    private static RvrCombatant Enemy(eCharacterClass characterClass, float x, float y, RvrControlState control = RvrControlState.None) =>
        new()
        {
            Class = characterClass, Role = RvrRoles.For(characterClass), Realm = eRealm.Midgard, X = (int)x, Y = (int)y,
            Control = control,
        };

    // The player at the origin, the enemy to the east (+X): front bearing 0, back is -X.
    private static readonly Vector2 Player = Vector2.Zero;

    private static RvrKiteStep Leg(Vector2 self, ImmutableArray<RvrCombatant> enemies, long id = 7, long step = 1) =>
        O.KiteLeg(self, Player, null, 0, enemies, new Vector2(800, 0), null, id, step, null);

    [TestCase("kite", GroupOrder.Kite)]
    [TestCase("Kite back!", GroupOrder.Kite)]
    [TestCase("back off", GroupOrder.Kite)]
    [TestCase("kite them", GroupOrder.Kite)]
    public void TheWordsAsTheWholeLine(string line, GroupOrder order) => Assert.That(O.Parse(line), Is.EqualTo(order));

    [TestCase("that hunter likes to kite")]
    [TestCase("please back off a bit from the edge")]
    public void TalkIsTalk(string line) => Assert.That(O.Parse(line), Is.EqualTo(GroupOrder.None));

    [Test]
    public void ListedWithAWordAndALine()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Word(GroupOrder.Kite), Is.EqualTo("kite"));
            Assert.That(O.Help.Any(row => row.Word == "kite"), Is.True);
            Assert.That(O.Line(GroupOrder.Kite, null, false), Is.Not.Empty);
        });
    }

    [Test]
    public void OnlyInTheWarZonesAndTheFormationIsOn()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.WorksHere(GroupOrder.Kite, warZone: true), Is.True);
            Assert.That(O.WorksHere(GroupOrder.Kite, warZone: false), Is.False, "120A: frontier, battlegrounds, DF, battle dungeons");
            Assert.That(O.Formation(GroupOrder.Kite), Is.True, "the backline needs its places");
        });
    }

    [Test]
    public void EndsWithTheFightOrNoFight()
    {
        Assert.Multiple(() =>
        {
            Assert.That(O.Ends(GroupOrder.Kite, new GroupOrderFacts(true, true, 0, 30_000, true, false)), Is.Null,
                "a gone target doesn't end it (it has none)");
            Assert.That(O.Ends(GroupOrder.Kite, new GroupOrderFacts(true, false, O.FightOverQuietMilliseconds, 30_000, false, false)),
                Is.EqualTo("fight"));
            Assert.That(O.Ends(GroupOrder.Kite, new GroupOrderFacts(false, false, 0, O.NoFightMilliseconds, false, false)),
                Is.EqualTo("timeout"));
        });
    }

    [TestCase(RvrStand.Back, true)]
    [TestCase(RvrStand.Front, false)]
    [TestCase(RvrStand.Side, false)]
    public void BackStandsKiteMeleeScreen(RvrStand stand, bool kites) => Assert.That(O.KitesBack(stand), Is.EqualTo(kites));

    [Test]
    public void StepsBackAwayFromTheNearestMeleeWithNoMistakes()
    {
        var enemies = ImmutableArray.Create(Enemy(eCharacterClass.Berserker, 300, 0), Enemy(eCharacterClass.Runemaster, 200, 50));
        // Over many step numbers and members: never late, never the wrong way, never an overrun (the group plays it straight).
        for (long id = 1; id < 40; id++)
            for (long step = 1; step < 20; step++)
            {
                RvrKiteStep leg = Leg(Vector2.Zero, enemies, id, step);
                Assert.That(leg.Spot, Is.Not.Null, $"member {id} step {step} steps");
                Assert.That(leg.Error, Is.EqualTo(RvrKiteError.None));
                Assert.That(leg.StandOff, Is.EqualTo(RvrPositioning.KiteStandOff));
                Assert.That(leg.Length, Is.InRange(RvrPositioning.KiteMinStep, RvrPositioning.KiteStepLength));
                Assert.That(leg.Spot.Value.X, Is.LessThan(0), "backwards, away from the enemy");
                Assert.That(Vector2.Distance(leg.Spot.Value, new Vector2(300, 0)), Is.GreaterThan(300f), "farther from the melee");
            }
    }

    [Test]
    public void ACasterIsNotKitedFromAndAMezzedMeleeIsNotChasing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Leg(Vector2.Zero, ImmutableArray.Create(Enemy(eCharacterClass.Runemaster, 200, 0))).Held, Is.EqualTo(RvrKiteHeld.NoMelee));
            Assert.That(Leg(Vector2.Zero, ImmutableArray.Create(Enemy(eCharacterClass.Berserker, 200, 0, RvrControlState.Mezzed))).Held,
                Is.EqualTo(RvrKiteHeld.NoMelee));
            Assert.That(Leg(Vector2.Zero, ImmutableArray.Create(Enemy(eCharacterClass.Berserker, 1_500, 0))).Held, Is.EqualTo(RvrKiteHeld.Clear),
                "past the stand-off it stands and casts");
        });
    }

    [Test]
    public void NoLegEndsPastThePlayersBound()
    {
        var enemies = ImmutableArray.Create(Enemy(eCharacterClass.Berserker, -700, 0));
        // At 950 behind the player, every leg back or sideways ends past the 1,000 bound or toward the melee.
        RvrKiteStep atBound = Leg(new Vector2(-950, 0), ImmutableArray.Create(Enemy(eCharacterClass.Berserker, -700, 0)));
        Assert.That(atBound.Spot, Is.Null, "it holds and fights at the bound");
        for (long id = 1; id < 30; id++)
        {
            RvrKiteStep leg = Leg(new Vector2(-500, 100), enemies, id);
            if (leg.Spot is Vector2 spot)
                Assert.That(Vector2.Distance(spot, Player), Is.LessThanOrEqualTo(O.KiteBound), $"member {id}");
        }
        Assert.That(O.KiteBound, Is.EqualTo(CompanionRvrFormation.PlayerBound));
    }

    [Test]
    public void ABlockedLegOnTheMeshIsNotWalked()
    {
        RvrKiteStep leg = O.KiteLeg(Vector2.Zero, Player, null, 0, ImmutableArray.Create(Enemy(eCharacterClass.Berserker, 300, 0)),
            new Vector2(300, 0), null, 3, 1, (_, _) => false);
        Assert.That(leg.Spot, Is.Null);
        Assert.That(leg.Held, Is.EqualTo(RvrKiteHeld.Blocked));
    }

    [Test]
    public void MeleeScreenTheBacklineAndFightWhatReachesIt()
    {
        var backline = new[] { new Vector2(-400, 100), new Vector2(-400, -100) };
        var enemy = new Vector2(800, 0);
        Assert.Multiple(() =>
        {
            (RvrKitePeel far, Vector2 spot) = O.KiteScreen(new Vector2(500, 0), new Vector2(800, 0), backline, enemy, hitInMelee: false);
            Assert.That(far, Is.EqualTo(RvrKitePeel.Screen), "walks back to the screen instead of chasing");
            Assert.That(spot.X, Is.EqualTo(-400 + RvrPositioning.KiteScreenDistance).Within(1f), "in front of the backline");
            Assert.That(O.KiteScreen(spot, new Vector2(800, 0), backline, enemy, false).Action, Is.EqualTo(RvrKitePeel.Stand));
            Assert.That(O.KiteScreen(spot, new Vector2(-300, 0), backline, enemy, false).Action, Is.EqualTo(RvrKitePeel.Fight),
                "its target reached the backline");
            Assert.That(O.KiteScreen(spot, new Vector2(800, 0), backline, enemy, true).Action, Is.EqualTo(RvrKitePeel.Fight),
                "hit in melee, it fights back");
        });
    }
}
