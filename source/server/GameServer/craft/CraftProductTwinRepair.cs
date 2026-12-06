using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.Database;

namespace DOL.GS
{
	/// <summary>
	/// Issue #1006: 38 crafted products of the world are statless shells, so their recipes are hidden at every start
	/// (<see cref="eRecipeProblem.ProductUnusable"/>, rc.5 <c>e3e9016370dd</c>: 38 of the 40 <c>CRAFT_RECIPE_BROKEN</c>).
	/// Each is a "<c>…2</c>" (Midgard) or "<c>…3</c>" (Hibernia) product template whose Level, DPS_AF, SPD_ABS, Hand,
	/// Type_Damage and Object_Type are all 0. The world also holds the same item without the suffix, the twin
	/// (<c>wyvernskin_padded_vest</c> for <c>wyvernskin_padded_vest2</c>): same name, item type, realm, model and weight,
	/// with those six fields set (level 40, AF 40, cloth). The repair copies the six fields from the twin.
	/// <para>It ships the 1.2.x way (<see cref="PeriodItemDataRepair"/>, <see cref="Keeps.FrontierKeepLevelRepair"/>): a
	/// one-time repair at start, recorded as <see cref="RepairName"/> in <c>living_server_world_repairs</c>, before the
	/// crafting managers load, so this same start's recipe audit reads the repaired rows. A row changes only while all six
	/// fields are still 0 and its twin has the same item type, realm and model and a real object type; anything else is
	/// left alone and logged.</para>
	/// <para>Undoing it: ROLLBACK.cmd does not touch the world database (rollback-server-build.ps1 leaves it as it is and only
	/// names the copy made before that install). The repair only fills fields that were all 0, from rows the same world holds,
	/// and an earlier server reads the filled rows as ordinary items, so nothing needs undoing after a rollback. To get the
	/// old rows back anyway, copy the install's database backup (its backup folder's data\) over runtime\data with the game
	/// closed; that also undoes all play since that install.</para>
	/// <para>No copy is held anywhere: the recipes were hidden, and the templates are not loot (CanDropAsLoot 0).</para>
	/// </summary>
	public static class CraftProductTwinRepair
	{
		private static readonly Logging.Logger log = Logging.LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

		/// <summary>The name in <c>living_server_world_repairs</c>.</summary>
		public const string RepairName = "craft-products-1.2.3";

		public const string LogTag = "CRAFT_PRODUCT_REPAIRED";

		/// <summary>The products of rc.5's 38 ProductUnusable recipes (#1006), by recipe id order.</summary>
		public static readonly string[] Products =
		[
			"adamantium_svarkedja_hauberk2", "asterite_svarkedja_hauberk2", "netherium_svarkedja_hauberk2", "arcanium_svarkedja_hauberk2",
			"adamantium_svarkedja_leggings2", "asterite_svarkedja_leggings2", "netherium_svarkedja_leggings2", "arcanium_svarkedja_leggings2",
			"adamantium_svarkedja_boots2", "asterite_svarkedja_boots2", "netherium_svarkedja_boots2", "arcanium_svarkedja_boots2",
			"adamantium_svarkedja_gloves2", "asterite_svarkedja_gloves2", "netherium_svarkedja_gloves2", "arcanium_svarkedja_gloves2",
			"asterite_starkakedja_boots2",
			"wyvernskin_padded_vest2", "sylvan_thick_padded_vest2", "wyvernskin_thick_padded_vest2", "wyvernskin_thick_padded_sleeves2",
			"sylvan_superior_padded_steeple_hat2", "seamist_superior_padded_steeple_hat2", "nightshade_superior_padded_steeple_hat2",
			"wyvernskin_superior_padded_steeple_hat2",
			"fine_alloy_dwarven_great_sword2", "mithril_dwarven_great_sword2", "adamantium_dwarven_great_sword2",
			"asterite_dwarven_great_sword2", "netherium_dwarven_great_sword2", "arcanium_dwarven_great_sword2",
			"netherium_moon_claw2", "netherium_bladed_moon_claw2",
			"arcanite_mace3", "copper_barbed_spear3", "copper_spiked_mace3", "arcanite_barbed_mace3", "arcanite_fortified_mace3",
		];

		/// <summary>The twin's id: the product's without its realm digit ("wyvernskin_padded_vest2" -> "wyvernskin_padded_vest"). Pure.</summary>
		public static string TwinOf(string product) =>
			product is { Length: > 1 } && product[^1] is '2' or '3' ? product[..^1] : null;

		public enum Outcome { Corrected, AlreadyRight, Left, Missing }

		public sealed record Result(string Product, Outcome Outcome, string Detail);

		/// <summary>The six fields copied, as (Level, DPS_AF, SPD_ABS, Hand, Type_Damage, Object_Type). Pure.</summary>
		public static (int, int, int, int, int, int) Stats(DbItemTemplate t) =>
			(t.Level, t.DPS_AF, t.SPD_ABS, t.Hand, t.Type_Damage, t.Object_Type);

		/// <summary>What the repair does with a product and its twin. Pure.</summary>
		public static Outcome Plan(DbItemTemplate product, DbItemTemplate twin)
		{
			if (product == null || twin == null)
				return Outcome.Missing;
			if (Stats(product) == Stats(twin))
				return Outcome.AlreadyRight;
			bool shell = Stats(product) == (0, 0, 0, 0, 0, 0);
			bool same = twin.Item_Type == product.Item_Type && twin.Realm == product.Realm && twin.Model == product.Model &&
			            twin.Object_Type != (int)eObjectType.GenericItem;
			return shell && same ? Outcome.Corrected : Outcome.Left;
		}

		public interface IStore
		{
			DbItemTemplate FindItem(string id);
			void SaveItem(DbItemTemplate template);
		}

		public static List<Result> Apply(IStore store)
		{
			var results = new List<Result>(Products.Length);
			foreach (string id in Products)
			{
				string twinId = TwinOf(id);
				DbItemTemplate product = store.FindItem(id), twin = twinId == null ? null : store.FindItem(twinId);
				Outcome outcome = Plan(product, twin);
				string detail = product == null ? "no such product" : twin == null ? $"no twin {twinId}" :
					$"twin={twinId} level={product.Level}->{twin.Level} af={product.DPS_AF}->{twin.DPS_AF} spd={product.SPD_ABS}->{twin.SPD_ABS} " +
					$"hand={product.Hand}->{twin.Hand} damage={product.Type_Damage}->{twin.Type_Damage} object={product.Object_Type}->{twin.Object_Type}";
				if (outcome == Outcome.Corrected)
				{
					product.Level = twin.Level;
					product.DPS_AF = twin.DPS_AF;
					product.SPD_ABS = twin.SPD_ABS;
					product.Hand = twin.Hand;
					product.Type_Damage = twin.Type_Damage;
					product.Object_Type = twin.Object_Type;
					store.SaveItem(product);
				}
				results.Add(new(id, outcome, detail));
			}
			return results;
		}

		public static string Line(Result result) => $"{LogTag} item=\"{result.Product}\" outcome={result.Outcome} {result.Detail}";

		public static bool AlreadyRan(string repairs) =>
			(repairs ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Contains(RepairName, StringComparer.OrdinalIgnoreCase);

		public static string WithRepair(string repairs) =>
			AlreadyRan(repairs) ? repairs : string.IsNullOrWhiteSpace(repairs) ? RepairName : repairs.Trim() + "," + RepairName;

		/// <summary>At start, once per world. Never stops the start; a failure is tried again at the next start.</summary>
		public static bool Run()
		{
			try
			{
				if (AlreadyRan(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS))
					return true;
				List<Result> results = Apply(new WorldStore());
				foreach (Result result in results)
					log.Info(Line(result));
				log.Info($"{LogTag} done corrected={results.Count(r => r.Outcome == Outcome.Corrected)} " +
					$"alreadyRight={results.Count(r => r.Outcome == Outcome.AlreadyRight)} " +
					$"left={results.Count(r => r.Outcome == Outcome.Left)} missing={results.Count(r => r.Outcome == Outcome.Missing)}");
				MarkDone();
			}
			catch (Exception exception)
			{
				log.Error($"{LogTag} the crafted products could not be repaired; tried again next start", exception);
			}
			return true;
		}

		private static void MarkDone()
		{
			string done = WithRepair(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS);
			DbServerProperty row = DOLDB<DbServerProperty>.SelectObject(DB.Column("Key").IsEqualTo(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS_KEY));
			if (row != null)
			{
				row.Value = done;
				GameServer.Database.SaveObject(row);
			}
			ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS = done;
		}

		private sealed class WorldStore : IStore
		{
			public DbItemTemplate FindItem(string id) => GameServer.Database.FindObjectByKey<DbItemTemplate>(id);
			public void SaveItem(DbItemTemplate template) => GameServer.Database.SaveObject(template);
		}
	}
}
