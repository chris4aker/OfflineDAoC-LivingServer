using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using DOL.Database;
using DOL.GS.Keeps;
using DOL.Logging;

namespace DOL.GS
{
	/// <summary>
	/// DoorMgr is manager of all door regular door and keep door
	/// </summary>
	public sealed class DoorMgr
	{
		private static readonly Logger log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

		private static readonly Lock Lock = new();

		private static Dictionary<int, GameDoorBase> m_doors = new();

		/// <summary>
		/// Doors the navmesh has no door polygons for (RegisterDoor failed). The mesh does not know whether they are shut:
		/// the six relic gates (door 02 of every relic keep) lie on open floor, so a planner must check them itself
		/// (relic audit 2026-10-31, B3; AutonomousKeepApproachNavigation).
		/// </summary>
		private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, GameDoorBase> m_unregisteredInNavmesh = new();
		public static ICollection<GameDoorBase> UnregisteredInNavmesh => m_unregisteredInNavmesh.Values;

		/// <summary>Whether the navmesh has no door polygons for this door (it is in <see cref="UnregisteredInNavmesh"/>).</summary>
		public static bool IsUnregisteredInNavmesh(GameDoorBase door) =>
			door != null && m_unregisteredInNavmesh.TryGetValue(door.DoorId, out GameDoorBase known) && known == door;

		/// <summary>Set once Init has loaded every door and widened the keep gates; later doors are widened as they register.</summary>
		private static bool m_keepGatesWidened;

		public const string WANT_TO_ADD_DOORS = "WantToAddDoors";

		/// <summary>
		/// this function load all door from DB
		/// </summary>
		public static bool Init()
		{
			var dbdoors = GameServer.Database.SelectAllObjects<DbDoor>();
			foreach (DbDoor door in dbdoors)
			{
				if (!LoadDoor(door))
				{
					log.Error("Unable to load door id " + door.ObjectId + ", correct your database");
					// continue loading, no need to stop server for one bad door!
				}
			}
			WidenKeepGates();
			return true;
		}

		/// <summary>
		/// Issue #924 (owner decision 130A): every sealed keep door takes the Door polygons across its whole gate, once all
		/// doors are known, so no door's search runs into the opening of a door loaded after it. One summary line at start-up.
		/// </summary>
		public static void WidenKeepGates()
		{
			int widened = 0, added = 0;
			List<GameDoorBase> doors;
			lock (Lock)
			{
				doors = new List<GameDoorBase>(m_doors.Values);
				m_keepGatesWidened = true;
			}
			if (PathfindingProvider.Instance is LocalPathfindingMgr local)
			{
				foreach (GameDoorBase door in doors)
				{
					int count = WidenKeepGate(local, door, doors);
					if (count <= 0)
						continue;
					widened++;
					added += count;
				}
			}
			lock (Lock)
			{
				UpdateCrossingDoors();
			}
			if (log.IsInfoEnabled)
				log.Info($"KEEP_GATE_SEAL on={ServerProperties.Properties.KEEP_GATE_SEAL} widened={widened} addedPolys={added} " +
					$"unregistered={m_unregisteredInNavmesh.Count} off=\"{ServerProperties.Properties.KEEP_GATE_SEAL_OFF}\"");
		}

		private static int WidenKeepGate(LocalPathfindingMgr local, GameDoorBase door, IReadOnlyCollection<GameDoorBase> doors)
		{
			if (door.CanBeOpenedViaInteraction || !KeepGateSeal.Seals(door))
				return 0;
			var others = new List<System.Numerics.Vector3>();
			foreach (GameDoorBase other in doors)
				if (other != door && other.CurrentRegionID == door.CurrentRegionID && door.IsWithinRadius(other, 1000))
					others.Add(new(other.X, other.Y, other.Z));
			int count = local.WidenDoor(door, others);
			// A door that had no polygons of its own and found some across its gate is registered now.
			if (count > 0)
				m_unregisteredInNavmesh.TryRemove(door.DoorId, out _);
			return count;
		}

		public static int SaveKeepDoors()
		{
			int count = 0;

			try
			{
				lock (Lock)
				{
					foreach (GameDoorBase door in m_doors.Values)
					{
						if (door.DbDoor != null &&
							door is GameKeepDoor keepDoor &&
							keepDoor.IsAttackableDoor)
						{
							keepDoor.SaveIntoDatabase();
							count++;
						}
					}
				}
			}
			catch (Exception e)
			{
				if (log.IsErrorEnabled)
					log.Error("Error saving keep doors.", e);
			}

			return count;
		}

		public static bool LoadDoor(DbDoor door)
		{
			GameDoorBase mydoor = null;
			ushort zone = (ushort)(door.InternalID / 1000000);

			Zone currentZone = WorldMgr.GetZone(zone);
			if (currentZone == null) return false;
			
			//check if the door is a keep door
			foreach (AbstractArea area in currentZone.GetAreasOfSpot(door.X, door.Y, door.Z))
			{
				if (area is KeepArea)
				{
					mydoor = new GameKeepDoor();
					mydoor.LoadFromDatabase(door);
					break;
				}
			}

			//if the door is not a keep door, create a standard door
			if (mydoor == null)
			{
				mydoor = new GameDoor();
				mydoor.LoadFromDatabase(door);
			}

			//add to the list of doors
			if (mydoor != null)
			{
				RegisterDoor(mydoor);
			}

			return true;
		}

		public static void RegisterDoor(GameDoorBase door)
		{
			lock (Lock)
			{
				if (m_doors.TryGetValue(door.DoorId, out GameDoorBase existingDoor))
				{
					if (door == existingDoor)
						return;
				}
				else
				{
					// Track doors that can't be opened via interaction, so they can be treated as obstacles.
					if (!door.CanBeOpenedViaInteraction && !PathfindingProvider.Instance.RegisterDoor(door))
						m_unregisteredInNavmesh[door.DoorId] = door;
					if (m_unregisteredInNavmesh.ContainsKey(door.DoorId) && log.IsErrorEnabled)
					{
						log.Error($"Failed to register door in pathfinding provider, possible navmesh/object location mismatch " +
							$"(Id: {door.DoorId}) " +
							$"(Name: {door.Name}) " +
							$"(Loc: {door.X},{door.Y},{door.Z}) " +
							$"(ZoneId: {door.CurrentZone?.ID}) " +
							$"(RegionId: {door.CurrentRegionID})");
					}
				}

				m_doors[door.DoorId] = door;

				if (m_keepGatesWidened)
				{
					if (PathfindingProvider.Instance is LocalPathfindingMgr local)
						WidenKeepGate(local, door, m_doors.Values);
					UpdateCrossingDoors();
				}
			}
		}

		/// <summary>The doors the #924 crossing rule covers (KeepGateSeal.CrossingDoors), from the doors known now. Under Lock.</summary>
		private static void UpdateCrossingDoors()
		{
			var doors = new List<GameDoorBase>();
			foreach (GameDoorBase door in m_doors.Values)
				if (KeepGateSeal.NeedsCrossingRule(door, IsUnregisteredInNavmesh(door)))
					doors.Add(door);
			KeepGateSeal.SetCrossingDoors(doors);
		}

		public static void UnregisterDoor(int doorID)
		{
			lock (Lock)
			{
				if (!m_doors.Remove(doorID, out GameDoorBase door))
					return;
				m_unregisteredInNavmesh.TryRemove(doorID, out _);
				// #924: its polygons go back to open doorway, and the crossing rule forgets it.
				if (PathfindingProvider.Instance is LocalPathfindingMgr local)
					local.UnregisterDoor(door);
				if (m_keepGatesWidened)
					UpdateCrossingDoors();
			}
		}

		/// <summary>
		/// This function get the door object by door index
		/// </summary>
		/// <returns>return the door with the index</returns>
		public static GameDoorBase GetDoorByID(int id)
		{
			return m_doors.TryGetValue(id, out GameDoorBase value) ? value : null;
		}
	}
}
