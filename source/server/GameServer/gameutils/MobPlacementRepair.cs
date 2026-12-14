using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.Database;

namespace DOL.GS
{
	/// <summary>
	/// Issue #1215: Smastein, the first golem of the Midgard quest "Gem of the Dwarven King" (DataQuest 21255, step "Kill the
	/// golem Smastein."), spawns inside the ground of Delling Crater. Its Mob row (1.2.2 and main) stands at Z 3699 while the
	/// caldera floor around it is at 3910-3980: the pumice golems 260 and 650 units away are at 3912 and 3935, and the period
	/// sightings of the same floor (CapnBry, zone 153: pumice golem 3931, sulphur-stained skeletons 3930-3952) agree. The server
	/// places a database NPC at its stored Z, so players could neither see nor target it and the quest stalled.
	/// <para>It ships the 1.2.x way (<see cref="PeriodItemDataRepair"/>, <see cref="CraftProductTwinRepair"/>): a one-time
	/// repair at start, recorded as <see cref="RepairName"/> in <c>living_server_world_repairs</c>, before the World Manager
	/// loads the mobs, so this same start spawns the moved row. A row moves only while it still holds the exact old spot
	/// (Mob_ID, name, region, X, Y and the old Z); a row a GM or a later world update moved is left alone and logged. Only Z
	/// changes: X, Y, level, stats and loot are the world's own.</para>
	/// <para>Undoing it: the old Z is in <see cref="Fixes"/>; a GM can put it back with /mob, or copy the install's database
	/// backup over runtime\data with the game closed.</para>
	/// </summary>
	public static class MobPlacementRepair
	{
		private static readonly Logging.Logger log = Logging.LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

		/// <summary>The name in <c>living_server_world_repairs</c>.</summary>
		public const string RepairName = "mob-placement-1.3";

		public const string LogTag = "MOB_PLACEMENT_REPAIRED";

		/// <summary>One spawn row stored below the ground: where it is and the Z it goes to.</summary>
		public sealed record Fix(string MobId, string Name, ushort Region, int X, int Y, int OldZ, int NewZ, string Why);

		public static readonly Fix[] Fixes =
		[
			// #1215: the caldera floor beside it is 3912 (pumice golem 100020401, 260 units away) and 3935 (100021375).
			new("3dbb5cb3-fc81-41bf-9599-be4d6f0293c4", "Smastein", 151, 362486, 306489, 3699, 3915,
				"Gem of the Dwarven King golem stored 216 below the Delling Crater floor"),
		];

		public enum Outcome { Corrected, AlreadyRight, Left, Missing }

		public sealed record Result(Fix Fix, Outcome Outcome, string Detail);

		/// <summary>What the repair does with this row. Pure.</summary>
		public static Outcome Plan(Fix fix, DbMob mob)
		{
			if (fix == null || mob == null)
				return Outcome.Missing;
			bool samePlace = string.Equals(mob.Name, fix.Name, StringComparison.Ordinal) && mob.Region == fix.Region &&
			                 mob.X == fix.X && mob.Y == fix.Y;
			if (samePlace && mob.Z == fix.NewZ)
				return Outcome.AlreadyRight;
			return samePlace && mob.Z == fix.OldZ ? Outcome.Corrected : Outcome.Left;
		}

		public interface IStore
		{
			DbMob FindMob(string mobId);
			void SaveMob(DbMob mob);
		}

		public static List<Result> Apply(IStore store)
		{
			var results = new List<Result>(Fixes.Length);
			foreach (Fix fix in Fixes)
			{
				DbMob mob = store.FindMob(fix.MobId);
				Outcome outcome = Plan(fix, mob);
				string detail = mob == null ? "no such row" :
					$"region={mob.Region} x={mob.X} y={mob.Y} z={mob.Z}" + (outcome == Outcome.Corrected ? $"->{fix.NewZ}" : string.Empty);
				if (outcome == Outcome.Corrected)
				{
					mob.Z = fix.NewZ;
					store.SaveMob(mob);
				}
				results.Add(new(fix, outcome, detail));
			}
			return results;
		}

		public static string Line(Result result) =>
			$"{LogTag} mob=\"{result.Fix.Name}\" id={result.Fix.MobId} outcome={result.Outcome} {result.Detail} reason=\"{result.Fix.Why}\"";

		public static bool AlreadyRan(string repairs) =>
			(repairs ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Contains(RepairName, StringComparer.OrdinalIgnoreCase);

		public static string WithRepair(string repairs) =>
			AlreadyRan(repairs) ? repairs : string.IsNullOrWhiteSpace(repairs) ? RepairName : repairs.Trim() + "," + RepairName;

		/// <summary>At start, once per world, before the mobs load. Never stops the start; a failure is tried again at the next
		/// start.</summary>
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
				log.Error($"{LogTag} the mob rows could not be moved; tried again next start", exception);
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
			public DbMob FindMob(string mobId) => GameServer.Database.FindObjectByKey<DbMob>(mobId);
			public void SaveMob(DbMob mob) => GameServer.Database.SaveObject(mob);
		}
	}
}
