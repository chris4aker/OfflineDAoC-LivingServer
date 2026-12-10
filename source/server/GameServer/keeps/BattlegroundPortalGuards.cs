using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.Database;

namespace DOL.GS.Keeps
{
	/// <summary>
	/// Issue #866: the realms' spawn (portal) keeps in Abermenai, Murdaigean and Caledonia have no guards, so an enemy can
	/// walk up to a realm's spawn point and camp it (FarmVibes, 2026-11-30, in Murdaigean).
	/// <para>A battleground's keep components load only their doors (<see cref="GameKeepComponent.LoadPositions"/>,
	/// upstream DOL code), so a battleground portal keep's guards are plain <c>mob</c> rows standing in its keep area:
	/// <see cref="GameKeepGuard.LoadFromDatabase"/> attaches them to the portal keep, which makes them portal keep guards
	/// (level 255, the casters named Master Wizard with the lord-strength spells). The public OpenDAoC database our world
	/// comes from has those rows for Thidranki only (<c>opendaoc-db-core/mob.sql</c>, region 252); the other three
	/// bracketed battlegrounds share Thidranki's map, with every realm's portal keep at the same place and heading.</para>
	/// <para>This repair runs at start-up, before the world reads its mobs. For each battleground portal keep with no keep
	/// guard in its area it adds Thidranki's layout for that realm (<see cref="Layout"/>), placed relative to the keep. It
	/// runs once a world (<c>living_server_world_repairs</c>), so guards a GM removes later stay removed, and a keep that
	/// already has guards (Thidranki) is left as it is. It only adds rows; nothing is changed or removed.</para>
	/// </summary>
	public static class BattlegroundPortalGuards
	{
		private static readonly Logging.Logger log = Logging.LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

		/// <summary>The name in <c>living_server_world_repairs</c>.</summary>
		public const string RepairName = "bg-portal-guards-1.2.3";

		public const string LogTag = "BG_PORTAL_GUARDS_ADDED";

		/// <summary>The error line's tag: some rows of a keep could not be added, so the repair is not marked done (#1191).</summary>
		public const string FailedTag = "BG_PORTAL_GUARDS_FAILED";

		/// <summary>A portal keep's area radius (<c>KeepArea.PK_RADIUS</c>).</summary>
		public const int PortalKeepRadius = 4000;

		/// <summary>The bracketed battlegrounds that share Thidranki's map: Caledonia, Murdaigean, Thidranki, Abermenai.</summary>
		public static readonly ushort[] Regions = [250, 251, 252, 253];

		public const string StaticCaster = "DOL.GS.Keeps.GuardStaticCaster";
		public const string Fighter = "DOL.GS.Keeps.GuardFighter";
		public const string Hastener = "DOL.GS.Keeps.FrontierHastener";

		/// <summary>One spawn: its class and its offset from the portal keep's position, and its heading.</summary>
		public sealed record Spawn(string ClassType, int Dx, int Dy, int Dz, ushort Heading);

		/// <summary>Where a realm's portal keep stands in Thidranki, which the layout's offsets are taken from.</summary>
		public sealed record Anchor(int X, int Y, int Z, ushort Heading);

		public static readonly Dictionary<eRealm, Anchor> Anchors = new()
		{
			[eRealm.Albion] = new(37301, 52362, 3944, 2035),
			[eRealm.Midgard] = new(54053, 24680, 4320, 346),
			[eRealm.Hibernia] = new(18362, 18257, 4320, 3517),
		};

		/// <summary>
		/// Thidranki's spawn guards for each realm (OpenDAoC-Database master, <c>mob.sql</c>, region 252, the keep-guard rows
		/// within 4,000 of each portal keep), as offsets from that keep: Master Wizards on the walls, two guards on the ground
		/// and a hastener.
		/// </summary>
		public static readonly Dictionary<eRealm, Spawn[]> Layout = new()
		{
			[eRealm.Albion] =
			[
				new(Hastener, -105, -750, 4, 2009),
				new(Fighter, -730, -1282, 4, 1790),
				new(Fighter, 437, -1363, 0, 2136),
				new(StaticCaster, -1024, -874, 9, 1994),
				new(StaticCaster, -664, 1247, 418, 513),
				new(StaticCaster, -646, 605, 402, 1049),
				new(StaticCaster, -628, 159, 402, 1024),
				new(StaticCaster, 246, 1238, 402, 4076),
				new(StaticCaster, 299, -590, 386, 2050),
				new(StaticCaster, 541, -924, 0, 2086),
				new(StaticCaster, 714, 156, 402, 3092),
				new(StaticCaster, 757, -635, 418, 2561),
			],
			[eRealm.Midgard] =
			[
				new(Hastener, -735, 816, -27, 225),
				new(Fighter, -1358, 1151, -70, 434),
				new(Fighter, -459, 1825, -44, 309),
				new(StaticCaster, -1380, 759, -19, 375),
				new(StaticCaster, -1002, -509, 256, 1311),
				new(StaticCaster, -848, 490, 256, 615),
				new(StaticCaster, -767, -1219, 272, 1692),
				new(StaticCaster, 122, 762, 256, 3950),
				new(StaticCaster, 186, 1616, -24, 351),
				new(StaticCaster, 727, 117, 256, 3267),
				new(StaticCaster, 1021, -580, 272, 2846),
			],
			[eRealm.Hibernia] =
			[
				new(Hastener, 713, 778, 0, 3547),
				new(Fighter, 621, 1800, -240, 3493),
				new(Fighter, 1771, 530, -298, 3507),
				new(StaticCaster, -1611, 144, 416, 946),
				new(StaticCaster, -672, 962, 416, 519),
				new(StaticCaster, -293, -1373, 416, 1861),
				new(StaticCaster, -141, 1354, 416, 3882),
				new(StaticCaster, 79, 1831, -100, 3745),
				new(StaticCaster, 236, -937, 416, 2478),
				new(StaticCaster, 1159, -243, 416, 2979),
				new(StaticCaster, 1546, -23, -16, 3677),
			],
		};

		/// <summary>Whether this world's repair list already has the repair. Pure.</summary>
		public static bool AlreadyRan(string repairs) =>
			(repairs ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Contains(RepairName, StringComparer.OrdinalIgnoreCase);

		/// <summary>The repair list with this repair added. Pure.</summary>
		public static string WithRepair(string repairs) =>
			AlreadyRan(repairs) ? repairs : string.IsNullOrWhiteSpace(repairs) ? RepairName : repairs.Trim() + "," + RepairName;

		/// <summary>
		/// The "started, not finished" entry in <c>living_server_world_repairs</c> (#1191, owner 2026-12-10): the repair's name,
		/// <c>-started:</c> and the ids of the keeps it began inserting into and has not completed, joined by <c>+</c>, for
		/// example <c>bg-portal-guards-1.2.3-started:42+43</c>. Written before a keep's first insert and removed once all its
		/// rows are present; it is never equal to <see cref="RepairName"/>, so it cannot mark the repair done.
		/// </summary>
		public const string StartedPrefix = RepairName + "-started:";

		private static IEnumerable<string> Entries(string repairs) =>
			(repairs ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		/// <summary>The keep ids in the started entry of this world's repair list. Pure.</summary>
		public static HashSet<int> StartedKeeps(string repairs)
		{
			var ids = new HashSet<int>();
			foreach (string entry in Entries(repairs).Where(e => e.StartsWith(StartedPrefix, StringComparison.OrdinalIgnoreCase)))
				foreach (string id in entry[StartedPrefix.Length..].Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
					if (int.TryParse(id, out int keepId))
						ids.Add(keepId);
			return ids;
		}

		/// <summary>The repair list with the started entry replaced by these keep ids (removed when there are none). Pure.</summary>
		public static string WithStarted(string repairs, IEnumerable<int> keepIds)
		{
			List<string> entries = Entries(repairs).Where(e => !e.StartsWith(StartedPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
			int[] ids = keepIds.Distinct().OrderBy(id => id).ToArray();
			if (ids.Length > 0)
				entries.Add(StartedPrefix + string.Join("+", ids));
			return string.Join(",", entries);
		}

		/// <summary>A battleground's realm spawn keep: in a bracketed battleground, a portal keep, owned by a realm. Pure.</summary>
		public static bool IsSpawnKeep(DbKeep keep) =>
			keep != null && Regions.Contains(keep.Region) && keep.BaseLevel >= 100 &&
			keep.Realm is (byte)eRealm.Albion or (byte)eRealm.Midgard or (byte)eRealm.Hibernia;

		/// <summary>A guard (a keep guard, <c>DOL.GS.Keeps.Guard*</c>, or a plain <c>DOL.GS.GameGuard</c>) inside the keep's
		/// area. Pure.</summary>
		public static bool IsGuardOf(DbKeep keep, DbMob mob) =>
			keep != null && mob != null && mob.Region == keep.Region &&
			((mob.ClassType ?? string.Empty).StartsWith("DOL.GS.Keeps.Guard", StringComparison.Ordinal) ||
			 string.Equals(mob.ClassType, "DOL.GS.GameGuard", StringComparison.Ordinal)) &&
			(long)(mob.X - keep.X) * (mob.X - keep.X) + (long)(mob.Y - keep.Y) * (mob.Y - keep.Y) <=
			(long)PortalKeepRadius * PortalKeepRadius;

		/// <summary>
		/// The guard rows to add for this keep, or none: the keep's realm layout, when the keep stands with the heading the
		/// layout was taken at (a keep turned another way would put the guards off its walls) and has no guard yet. The
		/// archers repair's own rows (#1191: <see cref="BattlegroundPortalArchers.IsOwnArcher"/>) are not guards here: it
		/// runs in the same start and would otherwise hide a keep whose guard inserts failed. Pure.
		/// </summary>
		public static List<DbMob> MissingRows(DbKeep keep, IEnumerable<DbMob> regionMobs)
		{
			List<DbMob> rows = LayoutRows(keep);
			if (rows.Count > 0 && (regionMobs ?? []).Any(mob => IsGuardOf(keep, mob) && !BattlegroundPortalArchers.IsOwnArcher(keep, mob)))
				return [];
			return rows;
		}

		/// <summary>
		/// For a keep this repair itself started (#1191, <see cref="StartedKeeps"/>): the layout rows that no guard row of the
		/// same class stands at exactly, so a re-run adds only what is missing and never duplicates a row. Pure.
		/// </summary>
		public static List<DbMob> TopUpRows(DbKeep keep, IEnumerable<DbMob> regionMobs)
		{
			var present = new HashSet<(string, int, int, int)>(
				(regionMobs ?? []).Where(mob => mob != null && keep != null && mob.Region == keep.Region)
					.Select(mob => (mob.ClassType, mob.X, mob.Y, mob.Z)));
			return LayoutRows(keep).Where(row => !present.Contains((row.ClassType, row.X, row.Y, row.Z))).ToList();
		}

		/// <summary>The keep's whole layout as rows, or none when the keep is not a spawn keep the layout fits. Pure.</summary>
		private static List<DbMob> LayoutRows(DbKeep keep)
		{
			var rows = new List<DbMob>();
			if (!IsSpawnKeep(keep) || !Anchors.TryGetValue((eRealm)keep.Realm, out Anchor anchor) || keep.Heading != anchor.Heading)
				return rows;
			foreach (Spawn spawn in Layout[(eRealm)keep.Realm])
			{
				rows.Add(new DbMob
				{
					ClassType = spawn.ClassType,
					Name = "new mob", // the guard template names it (Master Wizard and so on) from its keep
					X = keep.X + spawn.Dx,
					Y = keep.Y + spawn.Dy,
					Z = keep.Z + spawn.Dz,
					Heading = spawn.Heading,
					Region = keep.Region,
					Speed = 200,
					Model = 408,
					Size = 50,
					Level = 1, // a portal keep guard is level 255 whatever the row says
					Realm = 0, // the keep's realm, from the guard template
					MeleeDamageType = 2,
					RespawnInterval = 0,
					VisibleWeaponSlots = 255,
				});
			}
			return rows;
		}

		public static string AddedLine(DbKeep keep, int added) =>
			$"{LogTag} keep=\"{keep.Name}\" id={keep.KeepID} region={keep.Region} realm={keep.Realm} added={added} " +
			"reason=no-spawn-guards";

		/// <summary>The error when some of a keep's rows could not be added (#1191): the repair then stays undone.</summary>
		public static string FailedLine(DbKeep keep, int added, int missing) =>
			$"{FailedTag} repair={RepairName} keep=\"{keep.Name}\" id={keep.KeepID} region={keep.Region} realm={keep.Realm} " +
			$"added={added} missing={missing}; not marked done, tried again next start";

		/// <summary>
		/// Adds the rows one at a time and returns how many were really added (#1191). A row whose insert returns false or
		/// throws is not counted and does not stop the others. Never throws.
		/// </summary>
		public static int AddRows(IEnumerable<DbMob> rows)
		{
			int added = 0;
			foreach (DbMob row in rows)
			{
				try
				{
					if (GameServer.Database.AddObject(row))
						added++;
				}
				catch (Exception exception)
				{
					log.Error($"{FailedTag} repair={RepairName} a guard row at {row.X},{row.Y},{row.Z} in region {row.Region} could not be added", exception);
				}
			}
			return added;
		}

		public static string TopUpLine(DbKeep keep, int added) =>
			$"{LogTag} keep=\"{keep.Name}\" id={keep.KeepID} region={keep.Region} realm={keep.Realm} added={added} " +
			"reason=top-up-after-failed-run";

		/// <summary>
		/// Writes the repair list with the started entry set to these keep ids (<see cref="StartedPrefix"/>), the same
		/// property row as the done marker. False, with the row and the memory unchanged, when it cannot be written. Never throws.
		/// </summary>
		private static bool SaveStarted(IEnumerable<int> keepIds)
		{
			try
			{
				string current = ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS;
				string value = WithStarted(current, keepIds);
				if (value == (current ?? string.Empty))
					return true;
				DbServerProperty row = DOLDB<DbServerProperty>.SelectObject(DB.Column("Key").IsEqualTo(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS_KEY));
				if (row == null)
					return false;
				string previous = row.Value;
				row.Value = value;
				if (!GameServer.Database.SaveObject(row))
				{
					row.Value = previous;
					return false;
				}
				ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS = value;
				return true;
			}
			catch (Exception exception)
			{
				log.Error($"{FailedTag} repair={RepairName} the started-keeps entry could not be saved", exception);
				return false;
			}
		}

		/// <summary>From the server start, before the world reads its mobs. Never stops the start.</summary>
		public static bool Run()
		{
			try
			{
				if (AlreadyRan(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS))
					return true;
				bool complete = true;
				HashSet<int> started = StartedKeeps(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS);
				foreach (ushort region in Regions)
				{
					IList<DbKeep> keeps = DOLDB<DbKeep>.SelectObjects(DB.Column("Region").IsEqualTo(region));
					if (keeps.Count == 0)
						continue;
					IList<DbMob> mobs = DOLDB<DbMob>.SelectObjects(DB.Column("Region").IsEqualTo(region));
					foreach (DbKeep keep in keeps.Where(IsSpawnKeep))
					{
						// A keep this repair started is topped up row by row; any other keep keeps the rule that a keep with
						// guards is left alone (a keep inserted into without a record could not be told apart later).
						bool topUp = started.Contains(keep.KeepID);
						List<DbMob> rows = topUp ? TopUpRows(keep, mobs) : MissingRows(keep, mobs);
						if (rows.Count == 0)
						{
							if (topUp)
							{
								started.Remove(keep.KeepID);
								if (SaveStarted(started))
									log.Info($"{LogTag} keep=\"{keep.Name}\" id={keep.KeepID} region={region}: top-up found every row present");
								else
								{
									started.Add(keep.KeepID);
									complete = false;
									log.Error($"{FailedTag} repair={RepairName} keep=\"{keep.Name}\" id={keep.KeepID} region={region}: the started entry could not be cleared; not marked done");
								}
							}
							else
								log.Info($"{LogTag} keep=\"{keep.Name}\" id={keep.KeepID} region={region}: has its guards; nothing to do");
							continue;
						}
						if (!topUp)
						{
							started.Add(keep.KeepID);
							if (!SaveStarted(started))
							{
								started.Remove(keep.KeepID);
								complete = false;
								log.Error($"{FailedTag} repair={RepairName} keep=\"{keep.Name}\" id={keep.KeepID} region={region}: the started entry could not be saved, so no row was added to this keep; not marked done");
								continue;
							}
						}
						int added = AddRows(rows);
						if (added < rows.Count)
						{
							complete = false;
							log.Error(FailedLine(keep, added, rows.Count - added));
						}
						else
						{
							started.Remove(keep.KeepID);
							if (!SaveStarted(started))
							{
								started.Add(keep.KeepID);
								complete = false;
								log.Error($"{FailedTag} repair={RepairName} keep=\"{keep.Name}\" id={keep.KeepID} region={region}: the started entry could not be cleared; not marked done");
							}
						}
						if (added > 0)
							log.Info(topUp ? TopUpLine(keep, added) : AddedLine(keep, added));
					}
				}
				if (complete && started.Count == 0)
					MarkDone();
			}
			catch (Exception exception)
			{
				log.Error($"{LogTag} the battleground spawn guards could not be added; tried again next start", exception);
			}
			return true;
		}

		private static void MarkDone()
		{
			string done = WithRepair(WithStarted(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS, []));
			DbServerProperty row = DOLDB<DbServerProperty>.SelectObject(DB.Column("Key").IsEqualTo(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS_KEY));
			if (row != null)
			{
				row.Value = done;
				GameServer.Database.SaveObject(row);
			}
			ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS = done;
		}
	}
}
