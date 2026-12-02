namespace DOL.GS
{
    /// <summary>
    /// #828 step 4: raid healers stop stacking heals on a tank who is already being healed. On rc.2's 25 h run (build 4f5a2aaf,
    /// #709) 44% of heal output was overheal, and healers held boss aggro about as often as tanks: each healer chose its
    /// patient alone, so a tank with one big heal already landing drew the next healer's big heal as well. The overheal costs
    /// power (#860 item 6); the effective part of every heal is boss threat on the healer (HealSpellHandler: half the effective
    /// heal on every monster attacking the healed raider). Period: "healers then use only the smallest baseline single heal"
    /// once the raid is set (docs/research/raid-sources/web-midgard-hibernia.md, FH-GJALP).
    /// <para>
    /// The hold (<see cref="Holds"/>): a cast-time single heal on a tank waits while the tank is at
    /// <see cref="TankAtOrAbovePercent"/> health or more and another healer's heal already landing on him brings him to
    /// <see cref="ProjectedEnoughPercent"/>. The held healer heals the most hurt other patient under
    /// <see cref="NextPatientBelowPercent"/> instead (<see cref="NextPatient"/>), else nothing this turn.
    /// </para>
    /// Only autonomous gamebots in a raid or epic fight (<see cref="Applies"/>): companions and players heal as before. No heal
    /// number, boss or raid size changes. Pure.
    /// </summary>
    public static class RaidHealHold
    {
        /// <summary>Under this a tank's heals still stack: the triage patient line (#860, 90A), above the 40% emergency band.</summary>
        public const int TankAtOrAbovePercent = RaidHealerPower.TriagePatientBelowPercent;

        /// <summary>The raid reservation's own line: nobody at 80% or more is healed (BotGroupSupport.ReserveHeal).</summary>
        public const int ProjectedEnoughPercent = 80;

        /// <summary>The held healer's other patient must be under this (the same line).</summary>
        public const int NextPatientBelowPercent = 80;

        /// <summary>An autonomous gamebot healer outside a player's group, in a raid or epic fight (RaidHealerPower.RaidFight).</summary>
        public static bool Applies(bool autonomousGamebot, bool inPlayersGroup, bool healer, bool raidFight) =>
            autonomousGamebot && !inPlayersGroup && healer && raidFight;

        /// <summary>
        /// Whether a cast-time single heal on this patient waits: the rule applies, the patient is a tank at 50% health or more,
        /// another healer's heal is already landing on him, and his health with it reaches 80%.
        /// </summary>
        public static bool Holds(bool applies, bool patientIsTank, int patientHealthPercent, double incomingFromOthers,
            double projectedPercent) =>
            applies && patientIsTank && patientHealthPercent >= TankAtOrAbovePercent && incomingFromOthers > 0 &&
            projectedPercent >= ProjectedEnoughPercent;

        /// <summary>
        /// Whether the held healer heals this other patient instead: alive, not the held tank, under 80%, not left be by the
        /// Green Knight's hold (#412), and under 50% when the healer is in power triage (#860 item 6).
        /// </summary>
        public static bool NextPatient(bool alive, bool isTheHeldTank, int healthPercent, bool greenKnightHolds, bool powerTriage) =>
            alive && !isTheHeldTank && healthPercent < NextPatientBelowPercent && !greenKnightHolds &&
            RaidHealerPower.MayHeal(powerTriage, healthPercent);
    }
}
