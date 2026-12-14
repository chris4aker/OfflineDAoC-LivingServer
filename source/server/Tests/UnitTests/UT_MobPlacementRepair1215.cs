using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DOL.Database;
using DOL.GS;
using NUnit.Framework;
using static DOL.GS.MobPlacementRepair;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1215: Smastein ("Gem of the Dwarven King") is stored 216 below the Delling Crater floor and spawns inside the ground.
    /// MobPlacementRepair raises it once, only while the row still holds the old spot. Tests only; not yet seen in a PC log.
    /// </summary>
    [TestFixture]
    public class UT_MobPlacementRepair1215
    {
        private static string Repo()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null);
            return dir;
        }

        private static Fix Smastein => Fixes.Single(f => f.Name == "Smastein");

        // Smastein's row as the 1.2.2 world and main hold it.
        private static DbMob Row(int z = 3699, int x = 362486, int y = 306489, ushort region = 151, string name = "Smastein") =>
            new() { Name = name, Region = region, X = x, Y = y, Z = z, Level = 37 };

        private sealed class Store : IStore
        {
            public readonly Dictionary<string, DbMob> Rows = new(StringComparer.OrdinalIgnoreCase);
            public readonly List<DbMob> Saved = new();
            public DbMob FindMob(string mobId) => Rows.TryGetValue(mobId, out var row) ? row : null;
            public void SaveMob(DbMob mob) => Saved.Add(mob);
        }

        [Test]
        public void Smastein_goes_up_onto_the_caldera_floor_and_nothing_else_moves()
        {
            Fix fix = Smastein;
            Assert.Multiple(() =>
            {
                Assert.That(fix.MobId, Is.EqualTo("3dbb5cb3-fc81-41bf-9599-be4d6f0293c4"));
                Assert.That(fix.Region, Is.EqualTo(151));
                Assert.That(fix.OldZ, Is.EqualTo(3699));
                // The floor beside it: pumice golems at 3912 (260 units) and 3935 (650 units); never lowered.
                Assert.That(fix.NewZ, Is.InRange(3912, 3935));
                Assert.That(fix.NewZ, Is.GreaterThan(fix.OldZ));
                Assert.That(Fixes.Select(f => f.MobId).Distinct().Count(), Is.EqualTo(Fixes.Length));
            });
        }

        [Test]
        public void Apply_moves_only_Z_and_a_second_run_changes_nothing()
        {
            var store = new Store();
            DbMob row = Row();
            store.Rows[Smastein.MobId] = row;

            List<Result> first = Apply(store);
            Assert.That(first.Single().Outcome, Is.EqualTo(Outcome.Corrected));
            Assert.That(store.Saved, Is.EqualTo(new[] { row }));
            Assert.Multiple(() =>
            {
                Assert.That(row.Z, Is.EqualTo(Smastein.NewZ));
                Assert.That((row.X, row.Y, row.Region, row.Name, row.Level), Is.EqualTo((362486, 306489, (ushort)151, "Smastein", (byte)37)));
            });

            store.Saved.Clear();
            Assert.That(Apply(store).Single().Outcome, Is.EqualTo(Outcome.AlreadyRight));
            Assert.That(store.Saved, Is.Empty);
        }

        [TestCase(4100, 362486, 306489, (ushort)151, "Smastein")] // a GM or a later update moved it up
        [TestCase(3699, 362600, 306489, (ushort)151, "Smastein")] // moved sideways
        [TestCase(3699, 362486, 306489, (ushort)152, "Smastein")] // another region
        [TestCase(3699, 362486, 306489, (ushort)151, "Klippe")]   // not the same mob
        public void A_row_not_at_the_old_spot_is_left_alone(int z, int x, int y, ushort region, string name)
        {
            var store = new Store();
            DbMob row = Row(z, x, y, region, name);
            store.Rows[Smastein.MobId] = row;
            Assert.That(Apply(store).Single().Outcome, Is.EqualTo(Outcome.Left));
            Assert.That(store.Saved, Is.Empty);
            Assert.That(row.Z, Is.EqualTo(z));
        }

        [Test]
        public void A_world_without_the_row_is_left_alone()
        {
            var store = new Store();
            Result result = Apply(store).Single();
            Assert.That(result.Outcome, Is.EqualTo(Outcome.Missing));
            Assert.That(Line(result), Does.StartWith(LogTag + " mob=\"Smastein\""));
            Assert.That(store.Saved, Is.Empty);
        }

        [Test]
        public void It_runs_once_per_world()
        {
            Assert.That(AlreadyRan(null), Is.False);
            Assert.That(AlreadyRan("item-data-1.2.3,craft-products-1.2.3"), Is.False);
            Assert.That(AlreadyRan("craft-products-1.2.3, " + RepairName), Is.True);
            Assert.That(WithRepair(""), Is.EqualTo(RepairName));
            Assert.That(WithRepair("craft-products-1.2.3"), Is.EqualTo("craft-products-1.2.3," + RepairName));
            Assert.That(WithRepair(RepairName), Is.EqualTo(RepairName));
        }

        [Test]
        public void It_runs_before_the_World_Manager_loads_the_mobs()
        {
            string server = File.ReadAllText(Path.Combine(Repo(), "source", "server", "GameServer", "GameServer.cs"));
            int repair = server.IndexOf("InitComponent(MobPlacementRepair.Run(), \"Mob placement repair\");", StringComparison.Ordinal);
            int world = server.IndexOf("InitComponent(WorldMgr.Init(regionsData), \"World Manager Initialization\")", StringComparison.Ordinal);
            Assert.That(repair, Is.GreaterThan(0));
            Assert.That(world, Is.GreaterThan(repair));
        }
    }
}
