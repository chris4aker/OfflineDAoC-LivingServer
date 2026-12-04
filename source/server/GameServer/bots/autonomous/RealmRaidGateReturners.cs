namespace DOL.GS
{
    /// <summary>
    /// #852: whose #850 hold (the tether hold, and 82A's five minutes without a new low) applies to the raid's returners.
    /// </summary>
    public static class RealmRaidGateReturners
    {
        /// <summary>
        /// Whether the raid's returners are held, from the route that is the raid's fight now (pure): a gate fought on the way
        /// (<paramref name="gateFought"/>: RealmRaidRouteGate, <c>raid.Transit</c>) decides by its own attempt; otherwise the
        /// dungeon's route, as before. rc.5 PC log (build e3e9016370dd, 2026-12-03): Aidon the Archwizard, a gate in the Hall of
        /// the Corrupt on the walk to Summoner's Hall, ran one attempt for 2,270 s (<c>engaged=64 fallen=64 deaths=526
        /// rezzed=73 lowest=82</c>): the gate's hold was worked out but never read, so every release walked back into him and
        /// he never left combat.
        /// </summary>
        public static bool HeldBy(bool gateFought, bool gateHeld, bool routeHeld) => gateFought ? gateHeld : routeHeld;
    }
}
