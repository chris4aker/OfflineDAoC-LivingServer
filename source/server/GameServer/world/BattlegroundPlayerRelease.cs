namespace DOL.GS
{
	/// <summary>
	/// Issue #1149 (owner, 2026-12-09, decision 8A): where a real player who dies in a battleground releases.
	/// <para>With <c>bg_release_to_portal_keep</c> on (the default since 1.3) a player who is not above the battleground's
	/// level cap releases at their realm's spawn (portal) keep there, with no bind, so they don't have to port back in.
	/// Gamebots have done so since #878 (<see cref="BotGroupRelease.PortalKeepApplies"/>, which doesn't read the switch).
	/// No bindstone is added: the battlegrounds have no bind points.</para>
	/// <para>A character above the cap keeps the normal release to its bind, which is outside the battleground, and the
	/// level check on leaving the world still sends an outgrown character out.</para>
	/// <para>Period note: on a 1.65 server a release in a battleground went to the bind outside (sources on #1149). This is
	/// the owner's convenience on top of that rule; the switch off gives the period release back.</para>
	/// </summary>
	public static class BattlegroundPlayerRelease
	{
		/// <summary>
		/// Pure rule: a normal release becomes a release at the realm's battleground spawn keep when the switch is on, the
		/// player is in a battleground and is not above its level cap. Otherwise it is a release to the bind.
		/// </summary>
		public static bool ToSpawnKeep(bool switchOn, bool inBattleground, int level, int maxLevel) =>
			switchOn && inBattleground && level <= maxLevel;
	}
}
