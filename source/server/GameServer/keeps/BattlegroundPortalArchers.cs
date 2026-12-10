using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.Database;

namespace DOL.GS.Keeps
{
	/// <summary>
	/// Issue #1150 (owner, 2026-12-09, decision 9A; asked by FarmVibes, 2026-12-06): archers on the walls of each realm's
	/// spawn (portal) keep in the four bracketed battlegrounds, Thidranki included, on top of the Master Wizards of #866.
	/// The central keeps get none.
	/// <para>A battleground's keep components load only their doors, so, as in <see cref="BattlegroundPortalGuards"/>, a
	/// spawn keep's archers are plain <c>mob</c> rows standing in its keep area: <see cref="GameKeepGuard.LoadFromDatabase"/>
	/// attaches a <see cref="GuardStaticArcher"/> there to the portal keep, which makes it a portal keep guard (level 255,
	/// named Bowman Commander, Master Ranger or the Midgard archer, 2,100 aggro range, never leaving its spot).</para>
	/// <para>This repair runs at start-up, before the world reads its mobs, once a world, under its own name in
	/// <c>living_server_world_repairs</c> (a world that already ran #866's repair still runs this one). For each spawn keep
	/// with no archer in its area it adds that realm's <see cref="Layout"/>, placed relative to the keep. It only adds
	/// rows; nothing is changed or removed, and archers a GM removes later stay removed.</para>
	/// <para><b>The layout</b> (owner, 2026-12-09, #1150 answer A): two archers beside each Master Wizard already standing on
	/// a wall of a realm's spawn keep, one on either side of it along the wall, at the wizard's own height. It is computed
	/// from <see cref="BattlegroundPortalGuards.Layout"/> by <see cref="Build"/>, so no coordinate is typed in. The wall's
	/// direction comes from the wizard's heading: the wall wizards face straight out from their wall (18 of the 19 headings
	/// are within 27 degrees of straight away from the keep, the last within 46), so the wall runs at a right angle to the
	/// heading. Where two wizards share a wall the line through them agrees. Cathal Valley's coordinates don't fit this map
	/// (findings on #1150), which is why the wizards' own spots are the start. The positions are derived, not measured: they
	/// need one look in a test build (a corner wizard whose side step leaves the wall cannot be told from here).</para>
	/// </summary>
	public static class BattlegroundPortalArchers
	{
		private static readonly Logging.Logger log = Logging.LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

		/// <summary>The name in <c>living_server_world_repairs</c>.</summary>
		public const string RepairName = "bg-portal-archers-1.3";

		public const string LogTag = "BG_PORTAL_ARCHERS_ADDED";

		/// <summary>The error line's tag: some rows of a keep could not be added, so the repair is not marked done (#1191).</summary>
		public const string FailedTag = "BG_PORTAL_ARCHERS_FAILED";

		public const string StaticArcher = "DOL.GS.Keeps.GuardStaticArcher";

		/// <summary>
		/// The archers at each realm's Cathal Valley portal keep in the base world data (<c>mob</c> rows, region 165, within
		/// 4,000 of the keep): the counts option A of #1150 names. A layout never has more than these.
		/// </summary>
		public static readonly IReadOnlyDictionary<eRealm, int> PeriodCounts = new Dictionary<eRealm, int>
		{
			[eRealm.Albion] = 16,
			[eRealm.Midgard] = 16,
			[eRealm.Hibernia] = 17,
		};

		/// <summary>
		/// The side step: how far, along the wall, an archer stands from its wizard (world units). One distance for every
		/// archer. Chosen against the wizards' own layout: the nearest two wall wizards are 446 apart and the nearest other
		/// guard (hastener, fighter, ground caster) is at least 262 from any archer, so at 100 an archer never lands on a
		/// wizard, an archer (the two of one wizard are 200 apart, those of different wizards at least 199) or a guard.
		/// </summary>
		public const int SideStep = 100;

		/// <summary>The least horizontal distance an archer keeps from every other placed guard and archer (under <see cref="SideStep"/>).</summary>
		public const int MinClearance = 90;

		/// <summary>A caster at or above this offset from the keep stands on a wall (the walls are +256 and up; the ground casters are within +/-100).</summary>
		public const int WallMinDz = 200;

		/// <summary>Whether a spawn is a Master Wizard on a wall. Pure.</summary>
		public static bool IsWallWizard(BattlegroundPortalGuards.Spawn spawn) =>
			spawn != null && spawn.ClassType == BattlegroundPortalGuards.StaticCaster && spawn.Dz >= WallMinDz;

		/// <summary>
		/// The archers beside the wall wizards of a guard layout, as offsets from the keep: for each wall wizard, one archer
		/// a <see cref="SideStep"/> to either side along the wall, at the wizard's height and heading. The wall runs at a right
		/// angle to the wizard's heading (a heading h faces (-sin, cos) of h * 2 pi / 4096, so the wall's direction is
		/// (cos, sin)); positions are rounded to whole units. Pure.
		/// </summary>
		public static Dictionary<eRealm, BattlegroundPortalGuards.Spawn[]> Build(IReadOnlyDictionary<eRealm, BattlegroundPortalGuards.Spawn[]> guards)
		{
			var layout = new Dictionary<eRealm, BattlegroundPortalGuards.Spawn[]>();
			foreach (var (realm, spawns) in guards)
			{
				var archers = new List<BattlegroundPortalGuards.Spawn>();
				foreach (BattlegroundPortalGuards.Spawn wizard in spawns.Where(IsWallWizard))
				{
					double angle = wizard.Heading * 2 * Math.PI / 4096;
					int stepX = (int)Math.Round(SideStep * Math.Cos(angle), MidpointRounding.AwayFromZero);
					int stepY = (int)Math.Round(SideStep * Math.Sin(angle), MidpointRounding.AwayFromZero);
					archers.Add(new(StaticArcher, wizard.Dx - stepX, wizard.Dy - stepY, wizard.Dz, wizard.Heading));
					archers.Add(new(StaticArcher, wizard.Dx + stepX, wizard.Dy + stepY, wizard.Dz, wizard.Heading));
				}
				layout[realm] = [.. archers];
			}
			return layout;
		}

		/// <summary>
		/// Each realm's archers as offsets from its spawn keep (the keep standing as in <see cref="BattlegroundPortalGuards.Anchors"/>):
		/// two beside each wall wizard of <see cref="BattlegroundPortalGuards.Layout"/>, so 14 Albion, 12 Midgard, 12 Hibernia.
		/// </summary>
		public static readonly IReadOnlyDictionary<eRealm, BattlegroundPortalGuards.Spawn[]> Layout = Build(BattlegroundPortalGuards.Layout);

		/// <summary>Whether a layout has archers for all three realms, so the repair has its whole job to do. Pure.</summary>
		public static bool IsReady(IReadOnlyDictionary<eRealm, BattlegroundPortalGuards.Spawn[]> layout) =>
			layout != null && PeriodCounts.Keys.All(realm => layout.TryGetValue(realm, out var spawns) && spawns is { Length: > 0 });

		/// <summary>Whether this world's repair list already has the repair. Pure.</summary>
		public static bool AlreadyRan(string repairs) =>
			(repairs ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Contains(RepairName, StringComparer.OrdinalIgnoreCase);

		/// <summary>The repair list with this repair added. Pure.</summary>
		public static string WithRepair(string repairs) =>
			AlreadyRan(repairs) ? repairs : string.IsNullOrWhiteSpace(repairs) ? RepairName : repairs.Trim() + "," + RepairName;

		/// <summary>Inside the keep's area, where a keep guard row is attached to the keep. Pure.</summary>
		public static bool InKeepArea(DbKeep keep, int x, int y) =>
			keep != null && (long)(x - keep.X) * (x - keep.X) + (long)(y - keep.Y) * (y - keep.Y) <=
			(long)BattlegroundPortalGuards.PortalKeepRadius * BattlegroundPortalGuards.PortalKeepRadius;

		/// <summary>An archer guard row (<c>GuardArcher</c> or <c>GuardStaticArcher</c>) inside the keep's area. Pure.</summary>
		public static bool IsArcherOf(DbKeep keep, DbMob mob) =>
			keep != null && mob != null && mob.Region == keep.Region &&
			(mob.ClassType is "DOL.GS.Keeps.GuardArcher" or StaticArcher) && InKeepArea(keep, mob.X, mob.Y);

		/// <summary>Whether a mob row stands exactly where this layout spawn puts an archer for this keep. Pure.</summary>
		public static bool IsPlacement(DbKeep keep, BattlegroundPortalGuards.Spawn spawn, DbMob mob) =>
			keep != null && spawn != null && mob != null && mob.Region == keep.Region &&
			mob.X == keep.X + spawn.Dx && mob.Y == keep.Y + spawn.Dy && mob.Z == keep.Z + spawn.Dz;

		/// <summary>Whether a mob row is one of this repair's own archers for this keep: a <c>GuardStaticArcher</c> standing at a
		/// position of the keep realm's <see cref="Layout"/> (<see cref="IsPlacement"/>). Pure.</summary>
		public static bool IsOwnArcher(DbKeep keep, DbMob mob) =>
			keep != null && mob != null && mob.ClassType == StaticArcher && Layout.TryGetValue((eRealm)keep.Realm, out var spawns) &&
			spawns.Any(spawn => IsPlacement(keep, spawn, mob));

		/// <summary>
		/// The archer rows to add for this keep, or none. Rows are added only for a battleground's realm spawn keep
		/// (<see cref="BattlegroundPortalGuards.IsSpawnKeep"/>: never a central keep, also when a realm holds it), standing
		/// with the heading the layout was taken at, that has no archer yet, or only archers standing at layout positions (a run
		/// of this repair that failed part-way: then only the missing positions get a row); the other guards it has (the Master Wizards)
		/// don't count. A layout spawn that would fall outside the keep's area is left out: it would not be the keep's guard.
		/// Pure.
		/// </summary>
		public static List<DbMob> MissingRows(DbKeep keep, IEnumerable<DbMob> regionMobs,
			IReadOnlyDictionary<eRealm, BattlegroundPortalGuards.Spawn[]> layout)
		{
			var rows = new List<DbMob>();
			if (!BattlegroundPortalGuards.IsSpawnKeep(keep) || layout == null ||
			    !BattlegroundPortalGuards.Anchors.TryGetValue((eRealm)keep.Realm, out BattlegroundPortalGuards.Anchor anchor) ||
			    keep.Heading != anchor.Heading || !layout.TryGetValue((eRealm)keep.Realm, out var spawns) || spawns == null)
				return rows;
			// An archer that stands anywhere but a layout position came from another source: the keep is left alone, as
			// before. When every archer there stands on a layout position, they are this repair's own rows from a run that
			// failed part-way (#1191), and only the layout positions without an archer get a row.
			var present = new HashSet<(int X, int Y, int Z)>();
			foreach (DbMob mob in (regionMobs ?? []).Where(m => IsArcherOf(keep, m)))
			{
				if (mob.ClassType != StaticArcher || !spawns.Any(sp => IsPlacement(keep, sp, mob)))
					return rows;
				present.Add((mob.X, mob.Y, mob.Z));
			}
			foreach (BattlegroundPortalGuards.Spawn spawn in spawns)
			{
				if (!InKeepArea(keep, keep.X + spawn.Dx, keep.Y + spawn.Dy))
					continue;
				if (present.Contains((keep.X + spawn.Dx, keep.Y + spawn.Dy, keep.Z + spawn.Dz)))
					continue;
				rows.Add(new DbMob
				{
					ClassType = StaticArcher,
					Name = "new mob", // the guard template names it (Bowman Commander and so on) from its keep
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
			"reason=no-spawn-archers";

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
					log.Error($"{FailedTag} repair={RepairName} an archer row at {row.X},{row.Y},{row.Z} in region {row.Region} could not be added", exception);
				}
			}
			return added;
		}

		/// <summary>From the server start, before the world reads its mobs. Never stops the start.</summary>
		public static bool Run()
		{
			try
			{
				if (!IsReady(Layout) || AlreadyRan(ServerProperties.Properties.LIVING_SERVER_WORLD_REPAIRS))
					return true;
				bool complete = true;
				foreach (ushort region in BattlegroundPortalGuards.Regions)
				{
					IList<DbKeep> keeps = DOLDB<DbKeep>.SelectObjects(DB.Column("Region").IsEqualTo(region));
					if (keeps.Count == 0)
						continue;
					IList<DbMob> mobs = DOLDB<DbMob>.SelectObjects(DB.Column("Region").IsEqualTo(region));
					foreach (DbKeep keep in keeps.Where(BattlegroundPortalGuards.IsSpawnKeep))
					{
						List<DbMob> rows = MissingRows(keep, mobs, Layout);
						if (rows.Count == 0)
						{
							log.Info($"{LogTag} keep=\"{keep.Name}\" id={keep.KeepID} region={region}: has its archers; nothing to do");
							continue;
						}
						int added = AddRows(rows);
						if (added < rows.Count)
						{
							complete = false;
							log.Error(FailedLine(keep, added, rows.Count - added));
						}
						if (added > 0)
							log.Info(AddedLine(keep, added));
					}
				}
				if (complete)
					MarkDone();
			}
			catch (Exception exception)
			{
				log.Error($"{LogTag} the battleground spawn keep archers could not be added; tried again next start", exception);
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
	}
}
