using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.UnitTests
{
    // #605 diagnosis only (tmp branch): never merged.
    [TestFixture, NonParallelizable, Category("Rehearsal")]
    public sealed class UT_Diag605
    {
        private static readonly BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static T Field<T>(object o, string name) => (T)typeof(BotBrain).GetField(name, Hidden)!.GetValue(o);
        private static bool Call(object o, string name) => (bool)typeof(BotBrain).GetMethod(name, Hidden, Type.EmptyTypes)!.Invoke(o, null);
        private static string N(GameLiving l) => l == null ? "-" : l.Name;

        private static void Bg(IReadOnlyDictionary<string, object> settings, string label)
        {
            var lines = new List<string>();
            RvrFightRehearsal.DiagBg = (w, lead, follower) =>
            {
                if (lines.Count >= 60)
                    return;
                GameBot la = lead.FirstOrDefault(b => b.IsAlive), fa = follower.FirstOrDefault(b => b.IsAlive);
                RvrFightBoard lb = la == null ? null : RvrFightBoards.Peek(la), fb = fa == null ? null : RvrFightBoards.Peek(fa);
                GameLiving call = lb?.Plan?.CalledTarget;
                bool onBoard = call != null && fb != null && fb.Enemies.Any(e => ReferenceEquals(e.Living, call));
                double dist = call == null || fb == null ? -1 : Vector2.Distance(new(call.X, call.Y), new(fb.FriendlyCentroid.X, fb.FriendlyCentroid.Y));
                lines.Add($"{RvrFightRehearsal.S(w.Now)} leadCall={N(call)} leadEnemies={lb?.Enemies.Length} fbBgCall={N(fb?.BattlegroupCall)} " +
                          $"onFollowerBoard={onBoard} followerEnemies={fb?.Enemies.Length} fromContacts={fb?.FromContacts} dist={dist:0} " +
                          $"followerCall={N(fb?.Plan?.CalledTarget)} fromBg={fb?.Plan?.CallFromBattlegroup} stance={fb?.Plan?.Stance} inContact={fb?.InContact} " +
                          $"followerHeads={follower.Count(b => b.IsAlive)} leadAlive={lead.Count(b => b.IsAlive)} leadStance={lb?.Plan?.Stance} " +
                          $"leadMezzed={lb?.Enemies.Count(e => (e.Control & RvrControlState.Mezzed) != 0)} followerMezzed={fb?.Enemies.Count(e => (e.Control & RvrControlState.Mezzed) != 0)} " +
                          $"leadInContact={lb?.InContact} leadMembers={lb?.Friendly.Count} followerMembers={fb?.Friendly.Count}");
            };
            try
            {
                var r = RvrFightRehearsal.BattlegroundBattlegroup(520, settings: settings);
                TestContext.Out.WriteLine($"=== bg {label}: {r.Row}");
                foreach (string l in r.Detail.Take(30))
                    TestContext.Out.WriteLine("  d " + l);
                foreach (string l in lines)
                    TestContext.Out.WriteLine("  p " + l);
            }
            finally
            {
                RvrFightRehearsal.DiagBg = null;
            }
        }

        [Test]
        public void BgShipped() => Bg(null, "shipped");

        [Test]
        public void BgRepeatable() => Bg(RvrFightRehearsal.Repeatable, "repeatable");

        private static void Bombs(int bombers, IReadOnlyDictionary<string, object> settings, string label)
        {
            foreach (int seed in new[] { 520, 521, 522, 523, 524, 525, 526, 527, 528, 529 })
            {
                var lines = new List<string>();
                long next = 0;
                RvrFightRehearsal.DiagOpen = (w, albion, midgard) =>
                {
                    if (w.Now < next || lines.Count >= 45)
                        return;
                    next = w.Now + 500;
                    var mezzed = midgard.Where(m => m.IsAlive && m.IsMezzed).ToList();
                    var all = midgard.Where(m => m.IsAlive).Select(RvrFightBoards.EnemySnapshot).ToList();
                    foreach (GameBot bot in albion.Where(b => b.Spells?.Any(s => s.ID == RvrFightKits.BombId) == true))
                    {
                        var brain = bot.Brain as BotBrain;
                        if (brain == null)
                            continue;
                        Spell spell = bot.Spells.OfType<Spell>().First(s => s.ID == RvrFightKits.BombId);
                        RvrFightBoard board = RvrFightBoards.Peek(bot);
                        if (mezzed.Count == 0 && brain.RvrBombState == RvrBombAction.None)
                            continue;
                        var at = new Vector2(bot.X, bot.Y);
                        var pb = board == null ? default : RvrBombPlan.Choose(board.Enemies, at, spell.Radius);
                        var pa = RvrBombPlan.Choose(all, at, spell.Radius);
                        int mezOnBoard = board?.Enemies.Count(e => e.Living is { IsAlive: true, IsMezzed: true }) ?? -1;
                        double near = mezzed.Count == 0 ? -1 : mezzed.Min(m => Vector2.Distance(at, new(m.X, m.Y)));
                        lines.Add($"{RvrFightRehearsal.S(w.Now)} {bot.Name} alive={bot.IsAlive} bomb={brain.RvrBombState} tactics={brain.RvrTacticsActive()} " +
                                  $"onCaster={(bot.IsAlive && Call(brain, "EnemyOnCaster"))} interrupted={bot.IsBeingInterrupted} backoff={Field<long>(brain, "_pointBlankBackoffUntil") - w.Now} " +
                                  $"habitLegs={Field<Vector3[]>(brain, "_habitLegs")?.Length ?? 0} moving={bot.IsMoving} casting={bot.IsCasting} target={N(bot.TargetObject as GameLiving)} " +
                                  $"mana={bot.ManaPercent} mezWorld={mezzed.Count} mezBoard={mezOnBoard} boardEnemies={board?.Enemies.Length ?? -1} near={near:0} " +
                                  $"pileBoard={N(pb.Centre?.Living)}:{pb.Mezzed}m{pb.Free}f pileAll={N(pa.Centre?.Living)}:{pa.Mezzed}m{pa.Free}f radius={spell.Radius}");
                    }
                };
                try
                {
                    var r = RvrFightRehearsal.OpenField(seed, albionBombers: bombers, settings: settings);
                    TestContext.Out.WriteLine($"=== bombs{bombers} {label} seed={seed}: " + System.Text.RegularExpressions.Regex.Match(r.Row, @"bomb=Alb:\[[^\]]*\]").Value);
                    foreach (string l in r.Detail.Where(d => d.StartsWith("mez ") || d.StartsWith("death ") || d.StartsWith("error")).Take(25))
                        TestContext.Out.WriteLine("  d " + l);
                    foreach (var b in r.Bombs)
                        TestContext.Out.WriteLine($"  bomb {RvrFightRehearsal.S(b.At)} {b.Caster.Name} {b.Mezzed}m{b.Free}f");
                    foreach (string l in lines)
                        TestContext.Out.WriteLine("  p " + l);
                }
                finally
                {
                    RvrFightRehearsal.DiagOpen = null;
                }
            }
        }

        [Test]
        public void LoneShipped() => Bombs(1, null, "shipped");

        [Test]
        public void LoneRepeatable() => Bombs(1, RvrFightRehearsal.Repeatable, "repeatable");

        [Test]
        public void TwoShipped() => Bombs(2, null, "shipped");

        [Test]
        public void TwoRepeatable() => Bombs(2, RvrFightRehearsal.Repeatable, "repeatable");
        private static void Trans(int bombers, IReadOnlyDictionary<string, object> settings, string label)
        {
            foreach (int seed in new[] { 520, 521, 522, 524, 525, 526 })
            {
                var lines = new List<string>();
                var last = new Dictionary<GameBot, string>();
                RvrFightRehearsal.DiagOpen = (w, albion, midgard) =>
                {
                    if (lines.Count >= 90)
                        return;
                    foreach (GameBot bot in albion.Where(b => b.Spells?.Any(s => s.ID == RvrFightKits.BombId) == true))
                    {
                        if (bot.Brain is not BotBrain brain)
                            continue;
                        Spell spell = bot.Spells.OfType<Spell>().First(s => s.ID == RvrFightKits.BombId);
                        string casting = bot.IsCasting ? bot.CurrentSpellHandler?.Spell?.Name ?? "?" : "-";
                        string key = $"{brain.RvrBombState}|hold={brain.RvrBombHolding}|cast={casting}|alive={bot.IsAlive}";
                        last.TryGetValue(bot, out string before);
                        if (key == before)
                            continue;
                        last[bot] = key;
                        string blast = "";
                        if (bot.IsAlive)
                        {
                            var f = typeof(BotBrain).GetField("_rvrBombLiftsMez", Hidden)!;
                            bool was = (bool)f.GetValue(brain);
                            f.SetValue(brain, true);
                            object b = typeof(BotBrain).GetMethod("EvaluateBlast", Hidden)!.Invoke(brain, new object[] { bot, spell, 0 });
                            f.SetValue(brain, was);
                            bool ready = (bool)typeof(BotBrain).GetMethod("PointBlankReady", Hidden)!.Invoke(brain, new object[] { spell });
                            var centre = Field<GameLiving>(brain, "_rvrBombCentre");
                            var near = bot.GetNPCsInRadius(500).OfType<GameLiving>().Where(l => l != bot && l.IsAlive)
                                .Select(l => $"{l.Name}:{(int)bot.GetDistanceTo(l)}{(l.IsMezzed ? "z" : "")}{(l.Realm == bot.Realm ? "a" : "")}");
                            blast = $"blastLift={b} ready={ready} mana={bot.Mana}/{spell.Power} disabled={bot.GetSkillDisabledDuration(spell)} " +
                                    $"centre={N(centre)}:{(centre == null ? -1 : (int)bot.GetDistanceTo(centre))} byOther={bot.IsBeingInterruptedByOther} " +
                                    $"onCaster={Call(brain, "EnemyOnCaster")} target={N(bot.TargetObject as GameLiving)} near=[{string.Join(" ", near)}]";
                        }
                        lines.Add($"{RvrFightRehearsal.S(w.Now)} {bot.Name} {before} -> {key} {blast}");
                    }
                };
                try
                {
                    var r = RvrFightRehearsal.OpenField(seed, albionBombers: bombers, settings: settings);
                    TestContext.Out.WriteLine($"=== trans{bombers} {label} seed={seed}: " + System.Text.RegularExpressions.Regex.Match(r.Row, @"bomb=Alb:\[[^\]]*\]").Value);
                    foreach (var b in r.Bombs)
                        TestContext.Out.WriteLine($"  bomb {RvrFightRehearsal.S(b.At)} {b.Caster.Name} {b.Mezzed}m{b.Free}f");
                    foreach (string l in lines)
                        TestContext.Out.WriteLine("  t " + l);
                }
                finally
                {
                    RvrFightRehearsal.DiagOpen = null;
                }
            }
        }

        [Test]
        public void TransShipped() => Trans(2, null, "shipped");

        [Test]
        public void TransRepeatable() => Trans(2, RvrFightRehearsal.Repeatable, "repeatable");
    }
}
