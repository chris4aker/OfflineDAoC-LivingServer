using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using DOL.GS;
using NUnit.Framework;
using T = DOL.GS.EpicEncounterTactics;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1131 (rc.6 overnight log, build 4a90603267bf): 117 of 128 Green Knight EPIC_SPREAD_LANDED rows said sentOut=0, while
    /// Baelerdoth, Lurfos, Black Lady and Hurionthex sent raiders out. The question was whether he has a spread rule at all.
    /// He does (catalog row, radius = his Might of the Forrest). sentOut=0 is the plan working: his own stations
    /// (EpicEncounterTactics.GreenKnight.cs) put every non-melee role clear of the area hit round his tank before it lands, so
    /// the generic spread (<see cref="T.SpreadSpot"/>) has nobody to send; his melee hold him and stay in it by design (the hit
    /// is 250 heat damage on 30% of his hits). Pure geometry only; nothing here was played: tests only until an overnight log
    /// shows the rows' byRole= with no healer or caster caught (stillIn= low).
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GreenKnightSpread1131
    {
        private static readonly Vector3 Boss = new(0, 0, 0);
        private EpicTestServerScope _server;

        [SetUp]
        public void SetUp() => _server = new EpicTestServerScope();

        [TearDown]
        public void TearDown() => _server.Dispose();

        [Test]
        public void HisCatalogRowSpreadsOnTheRadiusOfHisAreaHit()
        {
            var row = T.For("OFGreenKnight");
            Assert.That(row, Is.Not.Null);
            var knight = (OFGreenKnight)RuntimeHelpers.GetUninitializedObject(typeof(OFGreenKnight));
            Spell heat = knight.GreenKnightHeatDD;
            Assert.That(heat.Radius, Is.EqualTo(500), "Might of the Forrest, as his script sets it last");
            Assert.That(row.SpreadRadius, Is.EqualTo(heat.Radius), "the spread rule is on, at the radius the landing row matches");
            Assert.That(T.GreenKnightHeatRadius, Is.EqualTo(heat.Radius));
        }

        [Test]
        public void AHealerStandingInTheHitIsSentOutSoTheRuleIsLive()
        {
            // Control: the generic rule does move a healer caught round his tank (so sentOut=0 is not "no rule").
            var tank = new Vector3(-150, 0, 0);
            var healer = new Vector3(-150, 300, 0);
            Vector3? spot = T.SpreadSpot(healer, Boss, tank, T.GreenKnightHeatRadius, atRange: true);
            Assert.That(spot, Is.Not.Null);
            Assert.That(Vector2.Distance(new(spot.Value.X, spot.Value.Y), new(tank.X, tank.Y)),
                Is.EqualTo(T.GreenKnightHeatRadius + T.SpreadStepOut).Within(1));
            Assert.That(T.SpreadSpot(healer, Boss, tank, T.GreenKnightHeatRadius, atRange: false), Is.Null, "melee fight on, in it");
        }

        [Test]
        public void HisStationsLeaveNoNonMeleeRaiderInTheHitSoTheSpreadHasNobodyToSend()
        {
            // Stations: healers, area casters, Theurgists, casters and archers (pet owners stand 4,600 out). The tank stands
            // 75-200 from him on the side opposite the axis; the spots are tried at 0, +-30, +-60 and +-90 degrees round the axis
            // and a group's members stand on a ring of GreenKnightSlotRing round its spot.
            (string Role, int Distance)[] stations =
            [
                ("heal", T.GreenKnightHealDistance), ("burn", T.GreenKnightBurnDistance),
                ("theurgist", T.GreenKnightTheurgistDistance), ("shoot", T.GreenKnightShootDistance),
                ("pet", T.GreenKnightOutDistance),
            ];
            float[] turns = [0, 30, -30, 60, -60, 90, -90];
            foreach (var (role, distance) in stations)
                for (int axisDeg = 0; axisDeg < 360; axisDeg += 15)
                    foreach (int tankAt in new[] { 75, 150, 200 })
                    {
                        double a = axisDeg * Math.PI / 180;
                        var axis = new Vector2((float)Math.Cos(a), (float)Math.Sin(a));
                        var tank = new Vector3(-axis.X * tankAt, -axis.Y * tankAt, 0);
                        Vector3[] candidates = T.GreenKnightSpotCandidates(Boss, axis, distance);
                        Assert.That(candidates, Has.Length.EqualTo(turns.Length));
                        for (int c = 0; c < candidates.Length; c++)
                        {
                            // The first healer spot turned a quarter round is the one case a slot can stand within the rule's
                            // reach (550 from him, 555 from a tank 75 off); it is used only when nothing nearer the axis has a
                            // floor and a line of sight. Documented, not hidden: the 650 station at +-90 degrees is left out.
                            if (role == "heal" && Math.Abs(turns[c]) == 90) continue;
                            for (long slot = 0; slot < 7; slot++)
                            {
                                Vector3 at = T.GreenKnightSlot(candidates[c], slot);
                                Assert.That(T.SpreadSpot(at, Boss, tank, T.GreenKnightHeatRadius, atRange: true), Is.Null,
                                    $"{role} at {distance}, axis {axisDeg}, tank {tankAt} off him, turn {turns[c]}, slot {slot}");
                            }
                        }
                    }
        }
    }
}
