using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DOL.Database;
using DOL.GS;
using NUnit.Framework;
using static DOL.GS.CraftProductTwinRepair;

namespace DOL.UnitTests
{
    /// <summary>
    /// #1006: the 38 statless "…2"/"…3" crafted products (rc.5: 38 ProductUnusable recipes) get their six stat fields from
    /// the unsuffixed twin the world already holds. The rules of CraftProductTwinRepair, the list against the recipe catalog
    /// fixture, and the wiring. Tests only; nothing here has been seen in a PC log.
    /// </summary>
    [TestFixture]
    public class UT_CraftProductTwinRepair1006
    {
        private static string Repo()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "source", "server", "GameServer")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null);
            return dir;
        }

        // wyvernskin_padded_vest2 and its twin as the 0.37b world holds them (cloth vest, item type 25, Midgard, model 245).
        private static DbItemTemplate Shell(string id = "wyvernskin_padded_vest2", int itemType = 25, int realm = 2, int model = 245) =>
            new() { Id_nb = id, Name = "wyvernskin padded vest", Item_Type = itemType, Realm = realm, Model = model, Weight = 20 };

        private static DbItemTemplate Twin(string id = "wyvernskin_padded_vest", int objectType = 32) =>
            new() { Id_nb = id, Name = "wyvernskin padded vest", Item_Type = 25, Realm = 2, Model = 245, Weight = 20, Level = 40, DPS_AF = 40,
                    Object_Type = objectType };

        private sealed class Store : IStore
        {
            public readonly Dictionary<string, DbItemTemplate> Rows = new(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> Saved = new();
            public DbItemTemplate FindItem(string id) => Rows.TryGetValue(id, out var row) ? row : null;
            public void SaveItem(DbItemTemplate template) => Saved.Add(template.Id_nb);
        }

        [Test]
        public void The_list_is_the_catalogs_unusable_products()
        {
            string path = Path.Combine(Repo(), "source", "server", "Tests", "Rehearsal", "fixtures", "recipes.json");
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            string[] unusable = doc.RootElement.GetProperty("recipes").EnumerateArray()
                .Where(r => r.TryGetProperty("hidden", out var h) && h.GetString() == "ProductUnusable")
                .Select(r => r.GetProperty("product").GetString()).ToArray();
            Assert.That(unusable, Has.Length.EqualTo(38), "rc.5: 38 ProductUnusable");
            Assert.That(Products, Is.EquivalentTo(unusable));
            Assert.That(Products.Distinct().Count(), Is.EqualTo(Products.Length));
            Assert.That(Products.All(p => TwinOf(p) != null));
        }

        [Test]
        public void The_twin_is_the_id_without_its_realm_digit()
        {
            Assert.That(TwinOf("wyvernskin_padded_vest2"), Is.EqualTo("wyvernskin_padded_vest"));
            Assert.That(TwinOf("arcanite_mace3"), Is.EqualTo("arcanite_mace"));
            Assert.That(TwinOf("arcanite_mace"), Is.Null);
            Assert.That(TwinOf("mace1"), Is.Null);
            Assert.That(TwinOf("2"), Is.Null);
            Assert.That(TwinOf(null), Is.Null);
        }

        [Test]
        public void Only_a_shell_with_a_matching_twin_is_corrected()
        {
            Assert.That(Plan(Shell(), Twin()), Is.EqualTo(Outcome.Corrected));
            Assert.That(Plan(null, Twin()), Is.EqualTo(Outcome.Missing));
            Assert.That(Plan(Shell(), null), Is.EqualTo(Outcome.Missing));
            DbItemTemplate done = Shell();
            done.Level = 40; done.DPS_AF = 40; done.Object_Type = 32;
            Assert.That(Plan(done, Twin()), Is.EqualTo(Outcome.AlreadyRight));
            foreach (Action<DbItemTemplate> touched in new Action<DbItemTemplate>[]
                     { t => t.Level = 1, t => t.DPS_AF = 1, t => t.SPD_ABS = 1, t => t.Hand = 1, t => t.Type_Damage = 1, t => t.Object_Type = 32 })
            {
                DbItemTemplate set = Shell();
                touched(set);
                Assert.That(Plan(set, Twin()), Is.EqualTo(Outcome.Left), "a field someone set is never overwritten");
            }
            Assert.That(Plan(Shell(itemType: 26), Twin()), Is.EqualTo(Outcome.Left), "another slot");
            Assert.That(Plan(Shell(realm: 3), Twin()), Is.EqualTo(Outcome.Left), "another realm");
            Assert.That(Plan(Shell(model: 246), Twin()), Is.EqualTo(Outcome.Left), "another model");
            Assert.That(Plan(Shell(), Twin(objectType: 0)), Is.EqualTo(Outcome.Left), "a twin that is a shell too");
        }

        [Test]
        public void Apply_copies_the_six_fields_and_the_recipe_is_usable_again()
        {
            var store = new Store();
            DbItemTemplate vest = Shell();
            store.Rows[vest.Id_nb] = vest;
            store.Rows["wyvernskin_padded_vest"] = Twin();
            DbItemTemplate mace = Shell("arcanite_mace3", 11, 3, 450);
            store.Rows[mace.Id_nb] = mace;
            store.Rows["arcanite_mace"] = new DbItemTemplate
            {
                Id_nb = "arcanite_mace", Item_Type = 11, Realm = 3, Model = 450, Level = 47, DPS_AF = 152, SPD_ABS = 32, Hand = 2,
                Type_Damage = 1, Object_Type = 20,
            };
            var thread = new DbItemTemplate { Id_nb = "wyvernskin_heavy_thread", Name = "wyvernskin heavy thread" };
            var ingredients = new List<(string, int, DbItemTemplate)> { ("wyvernskin_heavy_thread", 10, thread) };
            Assert.That(RecipeDB.FindProblem(vest, 11, ingredients, out _), Is.EqualTo(eRecipeProblem.ProductUnusable), "before");

            List<Result> results = Apply(store);

            Assert.That(results, Has.Count.EqualTo(Products.Length));
            Assert.That(results.Single(r => r.Product == "wyvernskin_padded_vest2").Outcome, Is.EqualTo(Outcome.Corrected));
            Assert.That(results.Count(r => r.Outcome == Outcome.Missing), Is.EqualTo(Products.Length - 2), "the rest are not in this store");
            Assert.That(store.Saved, Is.EquivalentTo(new[] { "wyvernskin_padded_vest2", "arcanite_mace3" }));
            Assert.That(Stats(vest), Is.EqualTo((40, 40, 0, 0, 0, 32)));
            Assert.That(Stats(mace), Is.EqualTo((47, 152, 32, 2, 1, 20)));
            Assert.That((vest.Item_Type, vest.Realm, vest.Model, vest.Weight), Is.EqualTo((25, 2, 245, 20)), "nothing else changes");
            Assert.That(RecipeDB.FindProblem(vest, 11, ingredients, out _), Is.EqualTo(eRecipeProblem.None), "after");
            Assert.That(Line(results.Single(r => r.Product == "arcanite_mace3")),
                Does.StartWith("CRAFT_PRODUCT_REPAIRED item=\"arcanite_mace3\" outcome=Corrected twin=arcanite_mace level=0->47"));

            store.Saved.Clear();
            Assert.That(Apply(store).Where(r => r.Outcome == Outcome.AlreadyRight).Select(r => r.Product),
                Is.EquivalentTo(new[] { "wyvernskin_padded_vest2", "arcanite_mace3" }), "a second run changes nothing");
            Assert.That(store.Saved, Is.Empty);
        }

        [Test]
        public void It_runs_once_per_world()
        {
            Assert.That(AlreadyRan(null), Is.False);
            Assert.That(AlreadyRan("keep-levels-1.2.2, item-data-1.2.3"), Is.False);
            Assert.That(AlreadyRan("item-data-1.2.3," + RepairName), Is.True);
            Assert.That(WithRepair(""), Is.EqualTo(RepairName));
            Assert.That(WithRepair("item-data-1.2.3"), Is.EqualTo("item-data-1.2.3," + RepairName));
            Assert.That(WithRepair(RepairName), Is.EqualTo(RepairName));
        }

        [Test]
        public void It_runs_before_the_crafting_managers_load()
        {
            string server = File.ReadAllText(Path.Combine(Repo(), "source", "server", "GameServer", "GameServer.cs"));
            int repair = server.IndexOf("InitComponent(CraftProductTwinRepair.Run(), \"Crafted product repair\");", StringComparison.Ordinal);
            int crafting = server.IndexOf("InitComponent(CraftingMgr.Init(), \"Crafting Managers\")", StringComparison.Ordinal);
            Assert.That(repair, Is.GreaterThan(0));
            Assert.That(crafting, Is.GreaterThan(repair));
        }
    }
}
