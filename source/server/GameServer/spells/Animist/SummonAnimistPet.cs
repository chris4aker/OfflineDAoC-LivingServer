using System;
using System.Numerics;
using DOL.AI.Brain;
using DOL.GS.PacketHandler;
using DOL.GS.ServerProperties;
using DOL.Language;

namespace DOL.GS.Spells
{
	/// <summary>
	/// Summon an animist pet.
	/// </summary>
	public abstract class SummonAnimistPet : SummonSpellHandler
	{
		protected SummonAnimistPet(GameLiving caster, Spell spell, SpellLine line) : base(caster, spell, line) { }

		// #1049: where the pet stands, found from the ground target when the cast begins and again when it ends.
		private int _summonX, _summonY, _summonZ;
		private bool _summonResolved;

		/// <summary>#1049: how a summon point is found from the ground target.</summary>
		public enum SummonPoint
		{
			/// <summary>At the ground target as set.</summary>
			AsSet,
			/// <summary>On the walkable surface nearest the ground target, within the snap distance.</summary>
			Snap,
			/// <summary>Nowhere: the summon fails.</summary>
			Nowhere
		}

		/// <summary>
		/// #1049: a player's ground target is no longer moved onto the ground when it is set (it may be in the air or on a wall),
		/// so a player's Animist pet finds its ground here: snapped within <paramref name="snapMaxDistance"/>, except where
		/// that is off (0), the zone has no navmesh or the point is under water. A bot Animist sets its own ground targets and
		/// summons there, as before. Pure.
		/// </summary>
		public static SummonPoint SummonPointRule(bool playerCaster, float snapMaxDistance, bool zoneKnown, bool pathfinding, bool underwater)
		{
			if (!playerCaster || snapMaxDistance <= 0)
				return SummonPoint.AsSet;

			if (!zoneKnown)
				return SummonPoint.Nowhere;

			return pathfinding && !underwater ? SummonPoint.Snap : SummonPoint.AsSet;
		}

		private bool ResolveSummonLocation()
		{
			int x = Caster.GroundTarget.X, y = Caster.GroundTarget.Y, z = Caster.GroundTarget.Z;
			Zone zone = Caster.CurrentRegion?.GetZone(x, y);
			float snapMaxDistance = Properties.GROUND_TARGET_SNAP_MAX_DISTANCE;
			SummonPoint rule = SummonPointRule(Caster is GamePlayer, snapMaxDistance, zone != null, zone?.IsPathfindingEnabled == true,
				zone?.IsUnderwater(x, y, z) == true);

			if (rule == SummonPoint.Snap)
			{
				Vector3 position = new(x, y, z);

				if (PathfindingProvider.Instance.TrySnapToMesh(zone, ref position, snapMaxDistance))
				{
					x = (int) Math.Round(position.X);
					y = (int) Math.Round(position.Y);
					z = (int) Math.Round(position.Z);
				}
				else
					rule = SummonPoint.Nowhere;
			}

			if (rule == SummonPoint.Nowhere)
			{
				MessageToCaster("There is no valid location near your ground target.", eChatType.CT_SpellResisted);
				_summonResolved = false;
				return false;
			}

			(_summonX, _summonY, _summonZ, _summonResolved) = (x, y, z, true);
			return true;
		}

		/// <summary>
		/// Check whether it's possible to summon a pet.
		/// </summary>
		/// <param name="selectedTarget"></param>
		/// <returns></returns>
		public override bool CheckBeginCast(GameLiving selectedTarget)
		{
			if (!Caster.GroundTarget.IsValid)
			{
				if (Caster is GamePlayer)
					MessageToCaster(LanguageMgr.GetTranslation((Caster as GamePlayer).Client, "SummonAnimistPet.CheckBeginCast.GroundTargetNull"), eChatType.CT_SpellResisted);
				return false;
			}

			if (!Caster.GroundTargetInView)
			{
				if (Caster is GamePlayer)
					MessageToCaster(LanguageMgr.GetTranslation((Caster as GamePlayer).Client, "SummonAnimistPet.CheckBeginCast.GroundTargetNotInView"), eChatType.CT_SpellResisted);
				return false;
			}

			if (!Caster.IsWithinRadius(Caster.GroundTarget, Spell.CalculateEffectiveRange(Caster)))
			{
				if (Caster is GamePlayer)
					MessageToCaster(LanguageMgr.GetTranslation((Caster as GamePlayer).Client, "SummonAnimistPet.CheckBeginCast.GroundTargetNotInSpellRange"), eChatType.CT_SpellResisted);
				return false;
			}

			if (!ResolveSummonLocation())
				return false;

			return base.CheckBeginCast(selectedTarget);
		}

		public override void FinishSpellCast(GameLiving target)
		{
			if (!Caster.GroundTarget.IsValid)
			{
				if (Caster is GamePlayer)
					MessageToCaster(LanguageMgr.GetTranslation((Caster as GamePlayer).Client, "SummonAnimistPet.CheckBeginCast.GroundTargetNull"), eChatType.CT_SpellResisted);
				return;
			}

			if (!Caster.GroundTargetInView)
			{
				if (Caster is GamePlayer)
					MessageToCaster(LanguageMgr.GetTranslation((Caster as GamePlayer).Client, "SummonAnimistPet.CheckBeginCast.GroundTargetNotInView"), eChatType.CT_SpellResisted);
				return;
			}

			if (!Caster.IsWithinRadius(Caster.GroundTarget, Spell.CalculateEffectiveRange(Caster)))
			{
				if (Caster is GamePlayer)
					MessageToCaster(LanguageMgr.GetTranslation((Caster as GamePlayer).Client, "SummonAnimistPet.CheckBeginCast.GroundTargetNotInSpellRange"), eChatType.CT_SpellResisted);
				return;
			}

			if (!ResolveSummonLocation())
				return;

			base.FinishSpellCast(target);
		}

		public override void ApplyEffectOnTarget(GameLiving target)
		{
			base.ApplyEffectOnTarget(target);

			//m_pet.Name = Spell.Name;

			if (m_pet is TurretPet)
			{
				//[Ganrod] Nidel: Set only one spell.
				if (m_pet.Spells != null && m_pet.Spells.Count > 0)
				{
					(m_pet as TurretPet).TurretSpell = m_pet.Spells[0] as Spell;
				}
			}
		}

		//[Ganrod] Nidel: use TurretPet
		protected override GameSummonedPet GetGamePet(INpcTemplate template)
		{
			return new TurretPet(template);
		}

		protected override IControlledBrain GetPetBrain(GameLiving owner)
		{
			return new TurretBrain(owner);
		}

		protected override void GetPetLocation(out int x, out int y, out int z, out ushort heading, out Region region)
		{
			x = _summonResolved ? _summonX : Caster.GroundTarget.X;
			y = _summonResolved ? _summonY : Caster.GroundTarget.Y;
			z = _summonResolved ? _summonZ : Caster.GroundTarget.Z;
			heading = Caster.Heading;
			region = Caster.CurrentRegion;
		}
		
		/// <summary>
		/// Do not trigger SubSpells
		/// </summary>
		/// <param name="target"></param>
		public override void CastSubSpells(GameLiving target)
		{
		}
	}
}
