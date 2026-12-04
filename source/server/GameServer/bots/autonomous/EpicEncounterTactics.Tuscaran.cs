using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace DOL.GS
{
    /// <summary>
    /// Tuscaran Glacier's raid rules (1.2, epic wave 2). See docs/encounters/EPIC-ENCOUNTERS.md for each encounter.
    /// <list type="bullet">
    /// <item>King Tuscar and Queen Kula: damage to one heals the other while it is hurt (AllowTuscarTwinHeal), so the raid
    /// kills Kula first (the catalog's "after") and only the King's own target fights him; nobody stands in Kula's frost
    /// circle by her throne (AllowPositionPuzzle), and casters and healers on Kula keep clear of the King's hammers (500
    /// around his target).</item>
    /// <item>Icelord Kvasir: cold heals him (AllowKvasirColdHeal), so no bot casts cold at him (nor an area spell that reaches
    /// him, nor a style with a cold proc), a bot whose weapon or armor proc deals cold fights his adds; when his primal scream is due,
    /// everyone but his target's party steps 1,050 away from his target (his mesmerize hits 800 around it).</item>
    /// <item>Jailer Vifil: the jail (AllowDisplacement) opens when his two tunnel guardians are dead, so once he has jailed a
    /// raider (#860: not at the pull) one or two parties go down the tunnel, kill them and come back; every raider jailed
    /// walks free.</item>
    /// <item>Fornfrusenen: each shard killed takes a quarter of his health while he is above 35%, so the shards die first;
    /// he takes damage only from within 200 and the shards only from within 400 of his spot, so everyone fights close.</item>
    /// <item>Council Vagn and Nokkvi: Vagn resists 90% of magic, Nokkvi 90% of melee: casters fight Nokkvi, everyone else Vagn.</item>
    /// </list>
    /// Icelord Hakr's and Hurika's throws need no rule: the thrown raider falls by the boss and the healers take it first
    /// (EncounterDisplacementRecovery).
    /// </summary>
    public static partial class EpicEncounterTactics
    {
        /// <summary>The middle of Queen Kula's frost circle and its radius (QueenKulaBrain.PlayerInCenter).</summary>
        public static readonly Vector3 KulaFrostPoint = new(34128, 56095, 11989);
        public const int KulaFrostRadius = 300;
        /// <summary>King Tuscar's hammers and Thor's Might hit 500 around his target.</summary>
        public const int TuscarHammerRadius = 500;
        /// <summary>Kvasir's mesmerize: 800 around his target, 2 s after his scream (KvasirBrain.PrepareMezz / CastMezz).</summary>
        public const int KvasirMezRadius = 800;
        /// <summary>Raiders step out this long before the scream is due, and stay out this long after it.</summary>
        public const int KvasirLeadMilliseconds = 3_000, KvasirAfterMilliseconds = 4_500;
        /// <summary>Fornfrusenen takes damage from within 200 of him; his shards from within 400 of his spot.</summary>
        public const int FornfrusenenReach = 200, FornShardReach = 400;
        public static readonly Vector3 FornShardPoint = new(49617, 32874, 10859);
        /// <summary>A shard's death takes a quarter of his health only above this.</summary>
        public const int FornShardDamageAbove = 35;
        /// <summary>Jailer Vifil's jail (where he sends the raider) and the spot between his two tunnel guardians.</summary>
        public static readonly Vector3 VifilJail = new(16631, 58683, 10858), VifilGuardSpot = new(16544, 58900, 10880);
        public const int VifilGuardSearch = 1_500;

        [DungeonRules]
        private static IEnumerable<DungeonRule> TuscaranRules() =>
        [
            new("KingTuscar", ["KingTuscar", "QueenKula"], TuscarAndKula)
            {
                Summary = "Twin heal: Kula first, only the King's target fights him; out of Kula's frost circle; casters clear of his hammers. " +
                          "No muster in her frost circle (it stood 288 from its middle, owner's PC 2026-11-16). While she lives no bot's " +
                          "pet touches him and no other bot's hit or area spell lands on him; once she is dead casters and healers " +
                          "keep clear of his hammers in his own fight. His target, a tank, holds him with its taunts (it must hit him to " +
                          "hold him: the heals on it give its healers threat on him).",
                MusterDangers = KulaFrostMusterDanger,
                NoPets = TuscarNoPets,
                MustNotHit = TuscarMustNotHit,
                // 1.2.2 (raid tactic audit finding 9): his target must hit him to hold him (below); a tank uses its taunts.
                Act = (bot, npc, _) =>
                {
                    if (TuscarTankTaunts(npc.TargetObject == bot, TwinHealGuardsKing(npc), IsTankLiving(bot)) && bot.Brain is DOL.AI.Brain.BotBrain brain)
                        brain.TauntForEncounter(npc);
                },
            },
            new("Kvasir", ["Kvasir"], c => KvasirScream(c) ?? KvasirColdCarrier(c))
            {
                Summary = "No cold at him (it heals him): no cold spell, area spell, style proc or cold weapon; a bot whose " +
                          "armor procs cold stays off him; out of 800 around his target when his scream is due.",
                Forbids = [eDamageType.Cold],
                ForbidsWhile = _ => EpicEncounterMechanics.AllowKvasirColdHeal,
                Act = (bot, boss, _) =>
                {
                    if (EpicEncounterMechanics.AllowKvasirColdHeal && IsMagicDealer(bot.CharacterClass?.ID ?? 0))
                        MechanicCall(bot, "epic_kvasir_cold", boss, null);
                },
            },
            new("Jailer", ["Jailer"], VifilJailRescue)
            {
                Summary = "Jail rescue: one or two parties kill the tunnel guardians, then every jailed raider walks free.",
                Act = StartVifilRescue,
            },
            new("Fornfrusenen", ["Fornfrusenen", "FornfrusenenShard"], FornfrusenenShards)
            {
                Summary = "Shards first while he is above 35% (each takes a quarter of his health); everyone fights from close by.",
            },
            new("Vagn", ["Vagn", "Nokkvi"], CouncilSplit)
            {
                Summary = "Casters on Nokkvi (90% melee resist), everyone else on Vagn (90% magic resist).",
            },
            new(nameof(Agmundr), [nameof(Agmundr)], AgmundrSpread)
            {
                Summary = "His linked hrimthursa (AgmundrBaf) die first, and again after a skirmish or a wipe before he is " +
                          "pulled (once he fights every living one joins him, with no tether and at speed 300); nothing standing " +
                          "in his aggro is pulled while he lives; in his fight everyone but his target's party keeps 500 off his " +
                          "target (his cold blast), melee from behind him, and steps out while he casts it.",
                ClearFirstOf = AgmundrBafClearsFirst,
                PullWait = AgmundrNeighbourWaits,
                // Owner's PC, build 5378dbe, 2026-11-17: after wipe 1 the raid regrouped for him and went in again at 23:18:22
                // with all six of his hrimthursa alive (89 of 90 fell, half of them to the pack; the raid was Defeated).
                ClearsAgainBeforePull = true,
            },
            // ---- Living Server 1.2: every big boss in (owner 2026-11-14) ----------------------------------------------
            new(nameof(Hakr), [nameof(Hakr)], null)
            {
                Summary = "His two Royal Iceweavers in the far room die before the pull; in his fight the two at his side die " +
                          "first (his toss only comes while an iceweaver lives), then he does.",
                ClearFirstOf = HakrFarIceweaversFirst,
            },
            new("BossRings", ["Hurika", "Torst", "Suttung"], c => RingAdvice(c, GlacierRings))
            {
                Summary = "Casters, archers and healers outside the boss's target's party keep out of its reach: Hurika 1,100 " +
                          "(her gust throws a raider within 1,000), Torst 650 (his eddies), Suttung 540 (his Ice Blast, 440).",
            },
            new(nameof(Hjalmar), [nameof(Hjalmar)], null)
            {
                Summary = "The raider he fights faces him (his back style hits a turned back with Strength 740, not 600).",
                Act = (bot, boss, _) =>
                {
                    if (boss.TargetObject == bot && !bot.IsCasting && TurnedAway(bot.GetAngle(boss)))
                    {
                        bot.TurnTo(boss);
                        MechanicCall(bot, "epic_face_him", boss, bot);
                    }
                },
            },
            new(nameof(Issorden), [nameof(Issorden)], null)
            {
                Summary = "His seven icebound skeletons (IssordenBaf) join him from anywhere in the glacier: they die first.",
                ClearFirstOf = IssordenBafClearsFirst,
            },
            new("Hord", ["Hord"], null)
            {
                Summary = "His aggro is 1,500 and Council Ozur stands 750 from him: nothing within 1,900 of him is pulled while " +
                          "he rests, so the council falls Hord, Ozur, Otrygg (the period's route).",
                PullWait = HordNeighbourWaits,
            },
            new(nameof(Otrygg), [nameof(Otrygg), "OtryggAdd"], OtryggPets)
            {
                Summary = "His eight pets come back as fast as they die while he fights (SpawnPetsMore) and die with him: " +
                          "everyone fights Otrygg, the route never sends the raid to a pet.",
                Route = OtryggPetRoute,
                RoutesInCombat = true,
            },
        ];

        // ---- rings: the raid's ranged keep out of a boss's own reach ---------------------------------------------------

        /// <summary>A boss whose own hit (or throw) reaches <paramref name="Radius"/> around it: casters, archers and healers
        /// outside its target's party stand further out (<see cref="SpreadStepOut"/> past it, still in spell range).</summary>
        public sealed record BossRing(string Boss, int Radius, string Why);

        /// <summary>Tuscaran Glacier's rings (TorstAndHurika.cs, ElderIcelordHjalmarAndSuttung.cs).</summary>
        public static readonly BossRing[] GlacierRings =
        [
            // HurikaBrain.Think: a raider within 1,000 of her is thrown 500-700 up every 15-20 s.
            new("Hurika", 1_100, "her gust throws a raider within 1,000 of her"),
            // TorstEddiesBrain: five eddies wander within 200 of him and cast Cold Snap (110, radius 300) every 5-12 s.
            new("Torst", 650, "his eddies freeze 300 around them, within 200 of him"),
            // SuttungBrain.Think: Hjalmar's Ice Blast, 450 cold to everyone within 440 of him, every 15 s.
            new("Suttung", 540, "his Ice Blast hits everyone within 440 of him"),
        ];

        /// <summary>The ring rule for one raider (pure): melee and the boss's target's party fight as usual; a caster, archer
        /// or healer inside the ring steps out to <see cref="SpreadStepOut"/> past it, away from the boss.</summary>
        public static Advice? RingAdvice(Vector3 at, Vector3 bossAt, GameNPC boss, BossRing ring, bool atRange, bool holds)
        {
            if (ring == null || !atRange || holds) return null;
            return AwayFrom(at, bossAt, ring.Radius) is Vector3 outside
                ? new(BotAction.Reposition, boss, outside, $"ring: casters and healers out of {ring.Radius} around \"{boss.Name}\" ({ring.Why})")
                : null;
        }

        private static Advice? RingAdvice(RuleContext c, BossRing[] rings)
        {
            // While the catalog's required adds shield it (Nosdoden's essence waves) the raid is on them, not here.
            if (!c.Target.InCombat || ShieldingAdds(c.Target, c.Live ?? []).Length > 0) return null;
            BossRing ring = null;
            for (Type t = c.Target.GetType(); ring == null && t != null && t != typeof(GameNPC); t = t.BaseType)
                ring = Array.Find(rings, r => r.Boss == t.Name);
            return RingAdvice(c.At, PosOf(c.Target), c.Target, ring, c.AtRange, c.Holds);
        }

        /// <summary>The living NPC of class <paramref name="type"/> (or a subclass) nearest <paramref name="near"/> within
        /// <see cref="AddSearchRadius"/>, or null.</summary>
        private static GameNPC NearestOfType(GameNPC near, IReadOnlyList<GameNPC> live, string type) =>
            near == null ? null : LiveOfType(live, type).Where(n => n.CurrentRegionID == near.CurrentRegionID && near.IsWithinRadius(n, AddSearchRadius))
                .OrderBy(n => near.GetDistanceTo(n)).FirstOrDefault();

        // ---- Icelord Hakr ---------------------------------------------------------------------------------------------

        /// <summary>His linked iceweavers (Hakr.SpawnSnakes: the two at his side carry this package and join his fight).</summary>
        public const string HakrLinkedPackage = "HakrBaf";

        /// <summary>
        /// Hakr.SpawnSnakes puts four Royal Iceweavers (20,000 health each) in the glacier: two at his side (HakrBaf, brought
        /// into his fight) and two in the room at 30,008,56,329, 4,700 from him, that nothing links. His toss
        /// (HakrBrain.TeleportPlayer) and its timer run only while one of the four lives, and "Magic barrier fades away from
        /// Icelord Hakr!" is said when the last dies. The far pair die before the pull; the near pair are his required adds.
        /// </summary>
        private static GameNPC HakrFarIceweaversFirst(GameNPC npc, IReadOnlyList<GameNPC> live)
        {
            if (npc == null || !IsOfType(npc, "HakrAdd") || npc.PackageID == HakrLinkedPackage) return null;
            return LiveOfType(live, nameof(Hakr)).FirstOrDefault(b => b.CurrentRegionID == npc.CurrentRegionID && !b.InCombat);
        }

        // ---- Issorden -------------------------------------------------------------------------------------------------

        /// <summary>His linked monsters (IssordenBrain.Think: every NPC of this package in the region joins once he fights).</summary>
        public const string IssordenLinkedPackage = "IssordenBaf";

        private static GameNPC IssordenBafClearsFirst(GameNPC npc, IReadOnlyList<GameNPC> live)
        {
            if (npc == null || npc is Issorden || npc.PackageID != IssordenLinkedPackage) return null;
            return LiveOfType(live, nameof(Issorden)).FirstOrDefault(b => b.CurrentRegionID == npc.CurrentRegionID);
        }

        // ---- Council Hord ---------------------------------------------------------------------------------------------

        /// <summary>His aggro range (HordBrain: 1,500, "so players cant just pass him"); a monster within it plus the margin
        /// waits for him.</summary>
        public const int HordAggro = 1_500, HordNeighbourMargin = 400;

        private static string HordNeighbourWaits(GameNPC target, IReadOnlyList<GameNPC> live, long now)
        {
            if (IsOfType(target, "Hord") || target.CurrentRegionID != 160) return null;
            GameNPC hord = LiveOfType(live, "Hord").FirstOrDefault(b => b.CurrentRegionID == target.CurrentRegionID);
            if (hord == null || hord.InCombat || !hord.IsWithinRadius(target, HordAggro + HordNeighbourMargin)) return null;
            return $"it stands {(int)hord.GetDistanceTo(target)} from Council Hord (aggro {HordAggro}): after him";
        }

        // ---- Council Otrygg -------------------------------------------------------------------------------------------

        /// <summary>A raider aimed at one of his pets fights him instead (OtryggBrain.Think: SpawnPetsMore while fewer than
        /// eight live, every 2 s; Otrygg.Die kills them all).</summary>
        private static Advice? OtryggPets(RuleContext c)
        {
            if (!IsOfType(c.Target, "OtryggAdd") || NearestOfType(c.Target, c.Live, nameof(Otrygg)) is not { } otrygg) return null;
            return new(BotAction.Retarget, otrygg, null, "otrygg: his pets come back as fast as they die; they die with him");
        }

        private static GameNPC OtryggPetRoute(GameNPC chosen, IReadOnlyList<GameNPC> live, out string reason)
        {
            reason = null;
            if (chosen == null || !IsOfType(chosen, "OtryggAdd")) return null;
            GameNPC otrygg = live?.OfType<Otrygg>().FirstOrDefault(o => Present(o) && o.CurrentRegionID == chosen.CurrentRegionID &&
                                                                      o.IsWithinRadius(chosen, AddSearchRadius));
            if (otrygg != null) reason = "his pets come back as fast as they die: fight Otrygg";
            return otrygg;
        }

        // ---- Icelord Agmundr -----------------------------------------------------------------------------------------

        /// <summary>His linked monsters (AgmundrBrain.Think: every one in the region joins once he fights, tether 0, speed 300).</summary>
        public const string AgmundrLinkedPackage = "AgmundrBaf";
        /// <summary>His cold blast (AgmundrBrain.AgmundrDD: spell 11744, 650 cold to everyone within 500 of his target, a
        /// 3 s cast he walks with and nobody interrupts; 15% of his attack turns, every 10-15 s at most).</summary>
        public const int AgmundrBlastSpellId = 11744, AgmundrBlastRadius = 500;
        /// <summary>His aggro range (AgmundrBrain: 600); a monster within this plus <see cref="AgmundrNeighbourMargin"/> of
        /// him is not pulled while he lives.</summary>
        public const int AgmundrAggro = 600, AgmundrNeighbourMargin = 400;
        /// <summary>Melee stand behind him so the line from his target puts them this far past his blast's radius.</summary>
        public const int AgmundrBehindMargin = 50;
        /// <summary>A melee raider this close to its spot behind him is there.</summary>
        public const int AgmundrBehindTolerance = 90;

        /// <summary>He is casting his cold blast. Settable for tests.</summary>
        public static Func<GameNPC, bool> AgmundrCasting = boss =>
            boss?.castingComponent?.SpellHandler?.Spell is { } s && (s.ID == AgmundrBlastSpellId || s.Radius == AgmundrBlastRadius && s.Damage == 650);

        /// <summary>
        /// PC log e3b8238 (08:03-08:06): 81 of 81 raiders died in 2.7 minutes and he never went under 58%; the raid took
        /// 119,000 damage from him in its first minute, nearly all of it his cold blast landing on a raid stacked around his
        /// target. His six linked hrimthursa (AgmundrBaf, 1,395-2,275 from his spawn; nothing in his script brings him when
        /// one of them is pulled, and a gamebot raid triggers no Bring-a-Friend) die before him.
        /// </summary>
        private static GameNPC AgmundrBafClearsFirst(GameNPC npc, IReadOnlyList<GameNPC> live)
        {
            if (npc == null || npc is Agmundr || npc.PackageID != AgmundrLinkedPackage) return null;
            return LiveOfType(live, nameof(Agmundr)).FirstOrDefault(b => b.CurrentRegionID == npc.CurrentRegionID);
        }

        /// <summary>A monster standing within his aggro (plus a margin) is not pulled while he lives and rests (PC log
        /// e3b8238, 08:34: the hrimthursa harrower's muster went 76 from his spawn; 80 raiders died to him, none of it
        /// counted as an attempt).</summary>
        private static string AgmundrNeighbourWaits(GameNPC target, IReadOnlyList<GameNPC> live, long now)
        {
            if (target is Agmundr || target.CurrentRegionID != 160) return null;
            GameNPC agmundr = LiveOfType(live, nameof(Agmundr)).FirstOrDefault(b => b.CurrentRegionID == target.CurrentRegionID);
            if (agmundr == null || agmundr.InCombat || !agmundr.IsWithinRadius(target, AgmundrAggro + AgmundrNeighbourMargin)) return null;
            return $"it stands {(int)agmundr.GetDistanceTo(target)} from Icelord Agmundr (aggro {AgmundrAggro}): after him";
        }

        /// <summary>
        /// His fight. His target's party fights as usual (and takes the blast, healed). Everyone else: while he casts the
        /// blast, out of 500 around his target and held out until it lands (it is a 3 s cast); otherwise casters, archers and
        /// healers keep 750 off his target, and melee fight him from behind, on the line from his target, as far as their
        /// reach allows (he hits from 350, so his target often stands far enough for them to clear it).
        /// </summary>
        private static Advice? AgmundrSpread(RuleContext c)
        {
            GameNPC boss = c.Target;
            if (!boss.InCombat || boss.TargetObject is not GameLiving anchor || SameParty(c.Raider, anchor)) return null;
            return AgmundrAdvice(c.At, PosOf(boss), PosOf(anchor), boss, anchor.Name, c.AtRange, AgmundrCasting(boss), c.Raider.ObjectID);
        }

        /// <summary>The Agmundr rule for a raider outside his target's party (pure but for the advice's target).</summary>
        public static Advice? AgmundrAdvice(Vector3 at, Vector3 bossAt, Vector3 anchorAt, GameNPC boss, string anchorName, bool atRange,
            bool casting, long fan)
        {
            if (casting)
            {
                if (StepOutOfArea(at, anchorAt, AgmundrBlastRadius, fan) is Vector3 outOfIt)
                    return new(BotAction.Reposition, boss, outOfIt, $"agmundr: out of his cold blast ({AgmundrBlastRadius} around \"{anchorName}\")");
                // Melee just outside would walk straight back in to swing: they hold until it has landed.
                if (!atRange && Flat(at, anchorAt) <= AgmundrBlastRadius + BehindReach)
                    return new(BotAction.Reposition, boss, at, "agmundr: hold out of his cold blast until it lands");
                return null;
            }
            if (atRange)
                return SpreadSpot(at, bossAt, anchorAt, AgmundrBlastRadius, true) is Vector3 clear
                    ? new(BotAction.Reposition, boss, clear, $"agmundr: casters and healers clear of {AgmundrBlastRadius} around \"{anchorName}\"")
                    : null;
            if (Flat(at, anchorAt) > AgmundrBlastRadius + AgmundrBehindMargin / 2) return null;
            float anchorToBoss = Flat(anchorAt, bossAt);
            float behind = Math.Clamp(AgmundrBlastRadius + AgmundrBehindMargin - anchorToBoss, BehindDistance, BehindReach);
            Vector3 spot = EncounterMeleeStations.BehindSpot(bossAt, anchorAt, behind, at.Z);
            return Flat(at, spot) <= AgmundrBehindTolerance ? null
                : new(BotAction.Reposition, boss, spot, $"agmundr: melee behind him, away from \"{anchorName}\"");
        }

        // ---- King Tuscar and Queen Kula ---------------------------------------------------------------------------------

        /// <summary>No muster stands within this of the middle of Kula's frost circle: her radius and the step-out a raider in it
        /// takes (<see cref="HazardStepOut"/>).</summary>
        public const int KulaFrostMusterRadius = KulaFrostRadius + HazardStepOut;

        /// <summary>
        /// Owner's PC, 2026-11-16 (build ccba364): the raid's muster for Queen Kula stood at 34116,55807, 288 from the middle of
        /// her frost circle (34128,56095; she mesmerizes or roots whoever stands in it during her fight, and her drag to the
        /// throne lands raiders there). Raiders gathering and healing there drew the twins to it, 1,395 from her spawn and 1,381
        /// from the King's. The frost circle is now a muster danger while she lives (RealmRaidDungeonRoute.GuardMuster).
        /// </summary>
        private static IEnumerable<(Vector3 At, float Radius)> KulaFrostMusterDanger(GameNPC npc, IReadOnlyList<GameNPC> live) =>
            IsOfType(npc, "QueenKula") && On(nameof(EpicEncounterMechanics.AllowPositionPuzzle), "QueenKula")
                ? [(KulaFrostPoint, KulaFrostMusterRadius)]
                : [];

        private static Advice? TuscarAndKula(RuleContext c)
        {
            GameNPC king = c.Find("KingTuscar"), queen = c.Find("QueenKula");
            if (queen != null && On(nameof(EpicEncounterMechanics.AllowPositionPuzzle), "QueenKula") &&
                HazardEscape(c.At, KulaFrostPoint, KulaFrostRadius) is Vector3 outOfCircle)
                return new(BotAction.Reposition, c.Target, outOfCircle, $"out of Kula's frost circle ({KulaFrostRadius})", "epic_frost_circle");
            if (c.Target == king && queen != null && EpicEncounterMechanics.AllowTuscarTwinHeal && king.TargetObject != c.Raider)
                return new(BotAction.Retarget, queen, null, "twin heal: damage to the King heals Kula; only his target fights him", "epic_twin_heal");
            if (c.Target == queen && king?.TargetObject is GameLiving kingTarget && !SameParty(c.Raider, kingTarget) &&
                SpreadSpot(c.At, PosOf(king), PosOf(kingTarget), TuscarHammerRadius, c.StandsBack) is Vector3 clear)
                return new(BotAction.Reposition, queen, clear, $"clear of the King's hammers ({TuscarHammerRadius} around \"{kingTarget.Name}\")");
            // Living Server 1.2.1 (#409): once Kula is dead his styles bring Mjolnir's Fury (600) and Thor's Might (350) after
            // them, 500 around his target, as well as the block and parry casts (KingTuscar.OnAttackEnemy). Casters, archers and
            // healers outside his target's party keep clear of it; melee fight on (they can't clear it) and are healed.
            if (queen == null && c.Target == king && king.InCombat && king.TargetObject is GameLiving anchor &&
                !SameParty(c.Raider, anchor) &&
                SpreadSpot(c.At, PosOf(king), PosOf(anchor), TuscarHammerRadius, c.StandsBack) is Vector3 away)
                return new(BotAction.Reposition, king, away,
                    $"king alone: clear of his hammers ({TuscarHammerRadius} around \"{anchor.Name}\"), Kula is dead");
            return default;
        }

        /// <summary>Queen Kula lives beside this King Tuscar (KingTuscar.IsQueenKulaUp). Settable for tests.</summary>
        public static Func<GameNPC, bool> KulaLivesBeside = king => king is KingTuscar real && real.IsQueenKulaUp();

        /// <summary>The twin heal leaks into Kula from <paramref name="npc"/>: it is King Tuscar, the heal is on and Kula lives.</summary>
        public static bool TwinHealGuardsKing(GameNPC npc) =>
            npc != null && IsOfType(npc, "KingTuscar") && EpicEncounterMechanics.AllowTuscarTwinHeal && KulaLivesBeside(npc);

        /// <summary>
        /// Living Server 1.2.1 (#409): while Kula lives every point dealt to the King heals her (KingTuscar.TakeDamage), so no
        /// bot's pet attacks him, takes him from its owner's orders or defends its owner against him (ControlledMobBrain asks
        /// <see cref="PetMustNotHit"/>). The period raid did the same: "Kill all pets, because pets can aggro the King and
        /// Queen" (CARNE-TG, Tuscaran Glacier guide, 2003; docs/research/raid-sources/web-midgard-hibernia.md).
        /// </summary>
        private static bool TuscarNoPets(GameNPC npc) => TwinHealGuardsKing(npc);

        /// <summary>
        /// Living Server 1.2.1 (#409): while Kula lives no bot but the King's own target hits him, area spells included
        /// (BotBrain refuses a blast at Kula that would reach him): "No AoE" (CARNE-TG). His target keeps him on itself.
        /// </summary>
        private static bool TuscarMustNotHit(GameBot bot, GameNPC npc) =>
            bot != null && TwinHealGuardsKing(npc) && npc.TargetObject != bot;

        /// <summary>
        /// His target, a tank, uses its taunts on him while Kula lives (pure; 1.2.2, raid tactic audit finding 9). Decided by
        /// his script: every point his target deals him heals Kula too (KingTuscar.TakeDamage), but his target must still hit
        /// him, because nothing else holds him. He fights whoever has the most threat on him (StandardMobBrain), and every heal
        /// on his target adds half its size to its healer's threat on him (HealSpellHandler): a target that never hit him
        /// would hand him to its own healers in a few heals, and he would walk through the raid after them (no bot but his
        /// target may hit him, so nobody could take him back). The server has no taunt without a hit: a taunt spell
        /// (Paladin chants) or a taunt style (every tank class) is the most threat a hit buys, so his tank uses those
        /// (BotBrain.TauntForEncounter) and the rest of its hits are accepted: one tank's damage is a small share of the
        /// raid's on Kula. Nobody else hits him.
        /// </summary>
        public static bool TuscarTankTaunts(bool isHisTarget, bool kulaLives, bool isTank) => isHisTarget && kulaLives && isTank;

        // ---- Icelord Kvasir ------------------------------------------------------------------------------------------

        /// <summary>When Kvasir's next scream is due (game time), or -1: his scream timer's tick (KvasirBrain stores it as
        /// "kvasir_prepareMezz"). Settable for tests.</summary>
        public static Func<GameNPC, long> KvasirScreamAt = boss =>
            boss?.TempProperties.GetProperty<ECSGameTimer>("kvasir_prepareMezz") is { } timer ? timer.NextTick : -1;

        /// <summary>The raid stands clear of his target from <see cref="KvasirLeadMilliseconds"/> before the scream to
        /// <see cref="KvasirAfterMilliseconds"/> after the mesmerize (2 s after the scream).</summary>
        public static bool InKvasirScreamWindow(long now, long screamAt) =>
            screamAt > 0 && now >= screamAt - KvasirLeadMilliseconds && now <= screamAt + 2_000 + KvasirAfterMilliseconds;

        private static Advice? KvasirScream(RuleContext c)
        {
            if (!InKvasirScreamWindow(c.Now, KvasirScreamAt(c.Target)) || c.Target.TargetObject is not GameLiving anchor ||
                SameParty(c.Raider, anchor))
                return default;
            Vector3? spot = AwayFrom(c.At, PosOf(anchor), KvasirMezRadius);
            // Out already: melee wait there (they would walk back in to swing), casters and healers fight on from range.
            if (spot == null && !c.AtRange) spot = c.At;
            return spot is Vector3 at
                ? new(BotAction.Reposition, c.Target, at, $"scream: out of {KvasirMezRadius} around \"{anchor.Name}\"", "epic_kvasir_scream")
                : default;
        }

        /// <summary>A healer whose armor procs cold stands this far from Kvasir (out of his reach) and heals from there.</summary>
        public const int KvasirColdStandOff = 1_000;

        /// <summary>
        /// A bot that would heal Kvasir without casting at him (1.2, PC log 1dc66b6, 2026-11-15: the Midgard raid held him at
        /// 81-99% for 18 minutes; the cast filter stopped only bots' cold spells): a melee bot whose weapon deals cold
        /// (<see cref="MeleeForbidden"/>: it found no clean weapon to switch to), or any bot whose armor's reactive proc casts
        /// cold at whoever hits it (<see cref="ArmorProcForbidden"/>). As a disciplined raid would: it fights his hrimthursa
        /// icetouch adds instead; with none left it stands off him, and a healer stands out of his reach and heals on.
        /// </summary>
        private static Advice? KvasirColdCarrier(RuleContext c)
        {
            if (!EpicEncounterMechanics.AllowKvasirColdHeal || c.Raider is not GameBot bot) return default;
            bool weapon = !c.AtRange && MeleeForbidden(bot, c.Target);
            bool armor = !weapon && ArmorProcForbidden(bot, c.Target);
            if (!weapon && !armor) return default;
            GameNPC add = c.All("HrimthursaIcetouch").FirstOrDefault(n => n.PackageID == "KvasirBaf" && n.InCombat);
            return KvasirColdAdvice(c.At, c.Target, weapon, armor, BotPartyRoles.IsHealingClass((eCharacterClass)c.ClassId), add);
        }

        /// <summary>The cold carrier's advice (pure): a healer whose armor procs cold heals from
        /// <see cref="KvasirColdStandOff"/> away; anyone else fights his add <paramref name="add"/>, or with none stands off him.</summary>
        public static Advice? KvasirColdAdvice(Vector3 at, GameNPC kvasir, bool weaponHeals, bool armorHeals, bool healer, GameNPC add)
        {
            if (!weaponHeals && !armorHeals) return default;
            string why = weaponHeals ? "kvasir-cold: its weapon deals cold" : "kvasir-cold: its armor procs cold";
            Vector3 boss = PosOf(kvasir);
            if (!weaponHeals && healer)
                return AwayFrom(at, boss, KvasirColdStandOff) is Vector3 away
                    ? new(BotAction.Reposition, kvasir, away, $"{why}; heals from out of his reach")
                    : default;
            if (add != null) return new(BotAction.Retarget, add, null, $"{why}; on his \"{add.Name}\" instead");
            return new(BotAction.StandOff, kvasir, Flat(at, boss) < KvasirColdStandOff - 100 ? PointAway(at, boss, KvasirColdStandOff) : null,
                $"{why}; stands off him");
        }

        // ---- Jailer Vifil ----------------------------------------------------------------------------------------------

        /// <summary>The living tunnel guardians at Vifil's jail. Settable for tests.</summary>
        public static Func<GameNPC, IEnumerable<GameNPC>> VifilGuardians = boss => GuardiansNear(boss, "JailerAdd", VifilGuardSpot, VifilGuardSearch);

        private static readonly ConcurrentDictionary<(GameNPC, string), (long Tick, GameNPC[] Npcs)> GuardianCache = new();

        private static GameNPC[] GuardiansNear(GameNPC boss, string type, Vector3 spot, int radius)
        {
            if (boss?.CurrentRegion == null) return [];
            long now = GameLoop.GameLoopTime;
            if (GuardianCache.TryGetValue((boss, type), out var hit) && now - hit.Tick < 2_000) return hit.Npcs;
            GameNPC[] found = WorldMgr.GetNPCsFromRegion(boss.CurrentRegionID)
                .Where(n => n != null && n.GetType().Name == type && Present(n) &&
                            Vector2.Distance(new(n.X, n.Y), Flat(spot)) <= radius).ToArray();
            if (GuardianCache.Count > 64) GuardianCache.Clear();
            GuardianCache[(boss, type)] = (now, found);
            return found;
        }

        /// <summary>The errand down Vifil's tunnel.</summary>
        public static readonly ErrandJob VifilRescue = new("vifil-jail", VifilGuardSpot, boss => VifilGuardians(boss), "epic_jail_team");

        /// <summary>How many parties go: none for a raid of fewer than four parties at the fight, one up to seven, else two.</summary>
        public static int RescueTeamsWanted(int partiesAtFight) => partiesAtFight < 4 ? 0 : partiesAtFight < 8 ? 1 : 2;

        public sealed class RescueClaim
        {
            public readonly List<Group> Teams = new();
            public long LastStart;
        }

        private static readonly ConcurrentDictionary<GameNPC, RescueClaim> Rescues = new();
        public static void ForgetRescues() => Rescues.Clear();

        /// <summary>A rescue that sent nobody back for this long after its teams finished, with guardians still alive, sends again.</summary>
        public const long RescueRetryMilliseconds = 60_000;

        /// <summary>
        /// Whether <paramref name="party"/> is (or now becomes) a rescue team for <paramref name="boss"/>: a party of bots
        /// (no real player in it), not the one the boss fights, while fewer than <see cref="RescueTeamsWanted"/> are claimed.
        /// <paramref name="teamBusy"/> says whether a claimed team still has a bot on the errand.
        /// </summary>
        public static bool ClaimRescue(RescueClaim claim, Group party, bool partyHasPlayer, bool holdsBoss, int partiesAtFight, long now,
            Func<Group, bool> teamBusy)
        {
            if (claim == null || party == null) return false;
            lock (claim)
            {
                if (claim.Teams.Contains(party)) return true;
                if (claim.Teams.Count > 0 && !claim.Teams.Any(teamBusy) && now - claim.LastStart >= RescueRetryMilliseconds)
                    claim.Teams.Clear();
                if (partyHasPlayer || holdsBoss || claim.Teams.Count >= RescueTeamsWanted(partiesAtFight)) return false;
                claim.Teams.Add(party);
                claim.LastStart = now;
                return true;
            }
        }

        private static bool JailOn(GameNPC boss) => EpicEncounterMechanics.AllowDisplacementFor(boss);

        /// <summary>The raid's parties at the fight: distinct parties of living bots of the raider's realm within 2,500.</summary>
        private static int PartiesAt(GameNPC boss, GameLiving raider, IReadOnlyList<GameNPC> live) =>
            live.OfType<GameBot>().Where(b => b.IsAlive && b.Group != null && b.Realm == raider.Realm && boss.IsWithinRadius(b, 2_500))
                .Select(b => b.Group).Distinct().Count();

        private static Advice? VifilJailRescue(RuleContext c)
        {
            if (!JailOn(c.Target) || c.Raider.Group == null || !Rescues.TryGetValue(c.Target, out RescueClaim claim)) return default;
            bool team;
            lock (claim) team = claim.Teams.Contains(c.Raider.Group);
            if (!team || !VifilGuardians(c.Target).Any()) return default;
            return new(BotAction.StandOff, c.Target, VifilGuardSpot, "jail rescue: down the tunnel for the guardians", "epic_jail_team");
        }

        private static void StartVifilRescue(GameBot bot, GameNPC boss, IReadOnlyList<GameNPC> live)
        {
            if (!JailOn(boss) || bot.Group == null || OnErrand(bot) ||
                !RescueDue(LastJailOf(boss), GameLoop.GameLoopTime, boss.InCombat, VifilGuardians(boss).Any()))
                return;
            RescueClaim claim = Rescues.GetOrAdd(boss, _ => new RescueClaim());
            if (EpicEncounterMechanics.FightIsOver(boss))
            {
                lock (claim) claim.Teams.Clear();
                return;
            }
            bool holds = Holds(bot, boss);
            if (!ClaimRescue(claim, bot.Group, AutonomousLivingServer.GroupHasPlayer(bot.Group), holds, PartiesAt(boss, bot, live),
                    GameLoop.GameLoopTime, g => g.GetMembersInTheGroup().OfType<GameBot>().Any(OnErrand)))
            {
                // The real player's party hears that a team went for the guards.
                lock (claim)
                    if (claim.Teams.Count > 0 && AutonomousLivingServer.GroupHasPlayer(bot.Group))
                        MechanicCall(bot, "epic_jail_team_away", boss, claim.Teams[0].LivingLeader);
                return;
            }
            if (StartErrand(bot.Group, boss, VifilRescue) > 0 && Log.IsInfoEnabled)
                Log.Info($"EPIC_TACTIC_RESCUE boss=\"{boss.Name}\" team=\"{bot.Group.LivingLeader?.Name}\" guardians={VifilGuardians(boss).Count()}");
        }

        // ---- Fornfrusenen ----------------------------------------------------------------------------------------------

        private static Advice? FornfrusenenShards(RuleContext c)
        {
            GameNPC boss = c.Find("Fornfrusenen");
            if (c.Target == boss)
            {
                GameNPC[] shards = c.All("FornfrusenenShard");
                if (boss.HealthPercent > FornShardDamageAbove && shards.Length > 0)
                {
                    GameNPC shard = shards.OrderBy(s => s.ObjectID).ElementAt(AssignedIndex(c.PartyIndex, shards.Length));
                    return new(BotAction.Retarget, shard, null, $"shards first: each takes a quarter of his health ({shards.Length} left)",
                        "epic_forn_shards");
                }
                return CloseIn(c.At, PosOf(boss), FornfrusenenReach) is Vector3 close
                    ? new(BotAction.Reposition, boss, close, $"close in: he takes damage only within {FornfrusenenReach}", "epic_close_in")
                    : default;
            }
            // A shard.
            if (boss != null && boss.HealthPercent <= FornShardDamageAbove)
                return new(BotAction.Retarget, boss, null, $"he is at {boss.HealthPercent}%: shards no longer hurt him, kill him");
            return CloseIn(c.At, FornShardPoint, FornShardReach) is Vector3 near
                ? new(BotAction.Reposition, c.Target, near, $"close in: shards take damage only within {FornShardReach} of his spot", "epic_close_in")
                : default;
        }

        // ---- Council Vagn and Nokkvi -------------------------------------------------------------------------------------

        private static Advice? CouncilSplit(RuleContext c)
        {
            if (c.ClassId <= 0) return default;
            bool magic = IsMagicDealer(c.ClassId);
            if (c.Target.GetType().Name == "Vagn" && magic && c.Find("Nokkvi") is { } nokkvi)
                return new(BotAction.Retarget, nokkvi, null, "Vagn resists 90% of magic: casters on Nokkvi", "epic_council_split");
            if (c.Target.GetType().Name == "Nokkvi" && !magic && c.Find("Vagn") is { } vagn)
                return new(BotAction.Retarget, vagn, null, "Nokkvi resists 90% of melee: melee on Vagn", "epic_council_split");
            return default;
        }
    }
}
