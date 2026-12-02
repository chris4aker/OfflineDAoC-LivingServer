using System;
using System.Collections.Generic;
using System.Linq;

namespace DOL.GS
{
    /// <summary>
    /// #860 item 6 (owner decision 90A, 2026-12-01): the raid keeps its healers in power with its own classes, as the period
    /// raids did. On rc.3 healer power fell below 20% within 90-180 s on Myrddraxis and 30-75 s on Legion, and nothing in the
    /// raid AI managed it. Period: a raid's resurrection group carried "a minstrel or sorcerer for power (necromancer power
    /// transfer also used)" (docs/research/raid-sources/wayback-corpus.md, S1); a boss group "a sorcerer/minstrel for power"
    /// (web-albion-df.md, FreddysHouse 2003-04-29).
    /// <list type="bullet">
    /// <item>Triage: a healer under <see cref="TriageEnterBelowPercent"/> power heals only raiders under
    /// <see cref="TriagePatientBelowPercent"/> health until its power is back to <see cref="TriageRecoverAtPercent"/>.</item>
    /// <item>Songs: a Minstrel or Bard holds its power-regeneration song while a healer of its party is under
    /// <see cref="SongForHealerBelowPercent"/> power. The Skald has no power chant in the era lines.</item>
    /// <item>Power transfer: a Necromancer's Deathsight Gift (the only power transfer in the era lines) goes to the raid healer
    /// lowest on power, under <see cref="TransferToHealerBelowPercent"/>, while the giver keeps
    /// <see cref="GiverFloorPercent"/> of its own power.</item>
    /// </list>
    /// Only in a raid or epic fight (<see cref="RaidFight"/>). Who: every bot whose heals, songs and servant commands go through
    /// BotBrain: autonomous gamebots, and the companions of a player's raid (shared code, one rule). No boss and no size changes.
    /// </summary>
    public static class RaidHealerPower
    {
        public const int TriageEnterBelowPercent = 30;
        /// <summary>The recovery point: the line it heals to, which leaves room for a few big heals before it can drop back in, so
        /// the healer does not flicker in and out of triage at 30%.</summary>
        public const int TriageRecoverAtPercent = 50;
        public const int TriagePatientBelowPercent = 50;
        public const int SongForHealerBelowPercent = 90;
        public const int TransferToHealerBelowPercent = 60;
        public const int GiverFloorPercent = 30;
        /// <summary>The servant casts the Gift in 3 s: one Gift at a time.</summary>
        public const long TransferEveryMilliseconds = 3_500;
        public const int TransferRange = 1_500;

        /// <summary>A raid or epic fight: in combat, and in a realm raid or warband (shared support), in a player's companion
        /// raid, or against a boss with an epic tactic. Pure.</summary>
        public static bool RaidFight(bool inCombat, bool raidSupport, bool companionRaid, bool bossFight) =>
            inCombat && (raidSupport || companionRaid || bossFight);

        /// <summary>Whether a healer is in triage now: it enters under 30% power and leaves at 50%. Pure.</summary>
        public static bool InTriage(bool raidFight, bool wasInTriage, int powerPercent) =>
            raidFight && (wasInTriage ? powerPercent < TriageRecoverAtPercent : powerPercent < TriageEnterBelowPercent);

        /// <summary>Whether a healer may heal this patient: always outside triage, in triage only under 50% health. Pure.</summary>
        public static bool MayHeal(bool triage, int patientHealthPercent) => !triage || patientHealthPercent < TriagePatientBelowPercent;

        public enum TriageChoice { Pick, MostHurt, None }

        /// <summary>Whom a healer in triage heals this turn: the turn's pick when it is under 50%; else the most hurt patient in
        /// reach when that one is under 50% and no hold leaves it be (the Green Knight's, #412); else none. Pure.</summary>
        public static TriageChoice TriagePatient(int pickHealthPercent, int? mostHurtHealthPercent, bool mostHurtHeld) =>
            MayHeal(true, pickHealthPercent) ? TriageChoice.Pick :
            mostHurtHealthPercent is int hurt && MayHeal(true, hurt) && !mostHurtHeld ? TriageChoice.MostHurt :
            TriageChoice.None;

        /// <summary>The song a performer holds in a raid fight: its power-regeneration song while a healer of its party is short of
        /// power, else null (it keeps the song it holds). Pure.</summary>
        public static eSpellType? FightSong(bool raidFight, bool healerShortOfPower, ICollection<eSpellType> available) =>
            raidFight && healerShortOfPower && available.Contains(eSpellType.PowerRegenBuff) ? eSpellType.PowerRegenBuff : null;

        /// <summary>A healer of the song's audience under 90% power. Pure.</summary>
        public static bool HealerShortForSong(IEnumerable<(bool Healer, int PowerPercent)> audience) =>
            audience.Any(member => member.Healer && member.PowerPercent < SongForHealerBelowPercent);

        /// <summary>A raider who could take power: a healing class with power, alive, not the giver, within reach.</summary>
        public readonly record struct Receiver(long Id, bool Healer, bool Necromancer, bool Alive, int PowerPercent, bool InReach);

        /// <summary>The healer to give power to: the one lowest on power, under 60%, in reach; never the giver, a non-healer or
        /// another Necromancer. -1 when none. Pure.</summary>
        public static long PickReceiver(long giverId, IEnumerable<Receiver> raiders)
        {
            long best = -1;
            int bestPower = int.MaxValue;
            foreach (Receiver r in raiders)
            {
                if (r.Id == giverId || !r.Alive || !r.Healer || r.Necromancer || !r.InReach ||
                    r.PowerPercent >= TransferToHealerBelowPercent || r.PowerPercent >= bestPower)
                    continue;
                best = r.Id;
                bestPower = r.PowerPercent;
            }
            return best;
        }

        /// <summary>Whether the giver can pay for the Gift (the command's cost and the power it hands over) and keep 30% of its own
        /// power. Pure.</summary>
        public static bool GiverCanAfford(int mana, int maxMana, int commandCost, int transferValue) =>
            maxMana > 0 && mana - Math.Max(0, commandCost) - Math.Max(0, transferValue) >= maxMana * GiverFloorPercent / 100;
    }

    /// <summary>
    /// #860 item 6: the raid's power support in the log, summed per region and written once a minute at most
    /// (RAID_HEALER_POWER), so a 100-raider fight adds one line a minute. Logging only.
    /// </summary>
    public static class RaidHealerPowerLog
    {
        public const long WindowMilliseconds = 60_000;

        public sealed class Window
        {
            public long Start;
            public int Transfers, Power, Songs, TriageStarts, Held, TankHeld;
            public readonly HashSet<long> Givers = new();
            public readonly HashSet<long> Receivers = new();

            public bool Any => Transfers + Songs + TriageStarts + Held + TankHeld > 0;
            public bool Due(long now) => Any && now - Start >= WindowMilliseconds;

            public string Line(ushort region, long now) =>
                $"RAID_HEALER_POWER region={region} transfers={Transfers} power={Power} givers={Givers.Count} receivers={Receivers.Count} " +
                $"songs={Songs} triage={TriageStarts} held={Held} seconds={(now - Start) / 1000} tankHeld={TankHeld}";
        }

        private static readonly Dictionary<ushort, Window> Windows = new();

        public static void Transfer(GameLiving giver, GameLiving receiver, int power, long now) =>
            Note(giver, now, w => { w.Transfers++; w.Power += Math.Max(0, power); w.Givers.Add(giver.ObjectID); w.Receivers.Add(receiver?.ObjectID ?? 0); });

        public static void Song(GameLiving performer, long now) => Note(performer, now, w => w.Songs++);

        public static void TriageStart(GameLiving healer, long now) => Note(healer, now, w => w.TriageStarts++);

        /// <summary>A heal turn of a healer in triage whose pick was at 50% health or more (moved to a raider under 50%, or none).</summary>
        public static void Held(GameLiving healer, long now) => Note(healer, now, w => w.Held++);

        /// <summary>#828 step 4: a heal turn whose cast-time heal on a tank was held, another healer's heal already landing on
        /// him (RaidHealHold).</summary>
        public static void TankHeld(GameLiving healer, long now) => Note(healer, now, w => w.TankHeld++);

        private static void Note(GameLiving who, long now, Action<Window> add)
        {
            if (who == null) return;
            ushort region = who.CurrentRegionID;
            string line = null;
            lock (Windows)
            {
                if (!Windows.TryGetValue(region, out Window w))
                    Windows[region] = w = new Window { Start = now };
                add(w);
                if (w.Due(now))
                {
                    line = w.Line(region, now);
                    Windows.Remove(region);
                }
            }
            if (line != null) Log.Info(line);
        }

        private static readonly Logging.Logger Log = Logging.LoggerManager.Create(typeof(RaidHealerPowerLog));
    }
}
