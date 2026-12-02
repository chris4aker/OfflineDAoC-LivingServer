using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text;
using DOL.AI.Brain;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;
using F = DOL.GS.CompanionRvrFormation;

namespace DOL.GS.Tests
{
    /// <summary>#972 temporary diagnostic: the kite harness case 30 times in one process, after the other group-order fixtures.</summary>
    [TestFixture, NonParallelizable]
    public sealed class UT_GroupOrdersKite667HarnessZDiag972
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const int X = 30_000, Y = 30_000;
        private static readonly eCharacterClass[] Classes =
        [
            eCharacterClass.Armsman, eCharacterClass.Mercenary, eCharacterClass.Cleric, eCharacterClass.Wizard,
            eCharacterClass.Theurgist,
        ];

        private static object Get(object o, string name)
        {
            for (Type t = o.GetType(); t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(name, Hidden | BindingFlags.Public);
                if (f != null) return f.GetValue(o);
            }
            return "?";
        }

        private static string Line(int tick, RvrFightWorld world, StandInPlayer player, List<GameBot> group, GameBot melee)
        {
            var sb = new StringBuilder();
            sb.Append($"t{tick} now={GameLoop.GameLoopTime}");
            var fight = F.Read(player, GameLoop.GameLoopTime);
            sb.Append($" fight={(fight == null ? "null" : fight.Foes.Length.ToString())} p.hp={player.HealthPercent}");
            foreach (GameBot bot in group)
            {
                var brain = bot.Brain as BotBrain;
                object leader = brain == null ? null : typeof(BotBrain).GetMethod("CompanionFormationLeader", Hidden)?.Invoke(brain, null);
                sb.Append($" | {bot.Name} ({bot.X},{bot.Y}) hp={bot.HealthPercent} mv={bot.IsMoving} cast={bot.IsCasting}:{bot.CurrentSpellHandler?.Spell?.Name}" +
                          $" tgt={bot.TargetObject?.Name} atk={bot.IsAttacking} spd={bot.MaxSpeed} inc={bot.IsIncapacitated} cc={bot.IsCrowdControlled}" +
                          $" kite={PlayerGroupOrders.Kites(bot)} fl={(leader == null ? "null" : "P")} tac={brain?.RvrTacticsActive()}" +
                          $" w={Get(brain, "_rvrPlaceWalk")} st={Get(brain, "_groupOrderKiteSteps")} nc={Get(brain, "_groupOrderKiteNextCheck")}" +
                          $" un={Get(brain, "_rvrPlaceUntil")} cm={Get(brain, "_rvrKiteCastMilliseconds")} to={Get(brain, "_rvrPlaceTo")}" +
                          $" slot={(fight == null ? "-" : fight.SlotOf(bot).Stand + "@" + fight.SlotOf(bot).Spot)} br={brain?.IsActive}");
            }
            return sb.ToString();
        }

        [Test]
        public void Loop()
        {
            DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);
            var report = new StringBuilder();
            report.AppendLine($"hash(\"abc\")={"abc".GetHashCode()} pid={Environment.ProcessId} thread={Environment.CurrentManagedThreadId}");
            List<string> first = null;
            int fails = 0, diverged = 0;
            for (int run = 0; run < 30; run++)
            {
                var roll = CompanionRvrEngage.Roll;
                CompanionRvrEngage.Roll = () => 0.0;
                PlayerGroupOrders.KiteKeeps = _ => [];
                F.ProveWalk = (bot, spot) =>
                {
                    var from = new Vector2(bot.X, bot.Y);
                    float length = Vector2.Distance(from, spot);
                    if (length < RvrPositioning.SlotTolerance) return null;
                    Vector2 to = length > RvrPositioning.MaxWalk ? from + (spot - from) / length * RvrPositioning.MaxWalk : spot;
                    return new Vector3(to.X, to.Y, 0);
                };
                var trace = new List<string>();
                try
                {
                    using var world = new RvrFightWorld(6672);
                    Region region = world.AddRegion(252, 252, "#667 kite field (rehearsal)");
                    var player = StandInPlayer.Make(region, eRealm.Albion, eCharacterClass.Armsman, 22, "Leader");
                    Assert.That(player.Enter(region, X, Y), Is.True);
                    world.Track(player);
                    var group = new Group(player);
                    var members = (List<GameLiving>)typeof(Group).GetField("_groupMembers", Hidden).GetValue(group);
                    members.Add(player);
                    player.Group = group;
                    var bots = new List<GameBot>();
                    for (int i = 0; i < Classes.Length; i++)
                    {
                        GameBot bot = world.NewBot(eRealm.Albion, Classes[i], 22, $"Companion{i}", "GroupPve");
                        double angle = 2 * Math.PI * i / Classes.Length;
                        Assert.That(world.Place(bot, region, X + (int)(80 * Math.Cos(angle)), Y + (int)(80 * Math.Sin(angle))), Is.True);
                        members.Add(bot);
                        bot.Group = group;
                        Assert.That(bot.EnterPlayerLedGroup(player), Is.True);
                        bots.Add(bot);
                    }
                    GameBot melee = world.NewBot(eRealm.Midgard, eCharacterClass.Berserker, 22, "Berserk", "RvR");
                    Assert.That(world.Place(melee, region, X + 500, Y), Is.True);
                    trace.Add("pre " + Line(-1, world, player, bots, melee));
                    world.Tick();
                    melee.Brain?.Stop();
                    trace.Add("made " + Line(0, world, player, bots, melee));
                    GameBot wizard = bots[3], cleric = bots[2];
                    int wb = wizard.GetDistanceTo(melee), cb = cleric.GetDistanceTo(melee);
                    PlayerGroupOrders.Give(player, GroupOrder.Kite, "command", out bool given);
                    trace.Add($"given={given}");
                    foreach (GameBot bot in bots) bot.Brain?.Stop();
                    for (int i = 0; i < 12 * RvrFightWorld.TicksPerSecond; i++)
                    {
                        world.Tick();
                        foreach (GameBot bot in bots)
                        {
                            CompanionPvpEngagement.Observe(bot);
                            if (bot.Brain is BotBrain brain && !brain.TryCompanionFormationMove(melee))
                                brain.TryCompanionFormationSupport();
                        }
                        trace.Add(Line(i + 1, world, player, bots, melee));
                    }
                    int wa = wizard.GetDistanceTo(melee), ca = cleric.GetDistanceTo(melee);
                    bool ok = wa > wb + 150 && ca > cb + 150;
                    if (!ok) fails++;
                    report.AppendLine($"run {run}: wizard {wb}->{wa} cleric {cb}->{ca} {(ok ? "PASS" : "FAIL")} errors={world.Errors.Count} {string.Join(" / ", world.Errors.Take(3))}");
                }
                catch (Exception e)
                {
                    report.AppendLine($"run {run}: threw {e.GetType().Name}: {e.Message}");
                }
                finally
                {
                    CompanionRvrEngage.Roll = roll;
                    F.ProveWalk = null;
                    PlayerGroupOrders.KiteKeeps = null;
                }
                if (first == null)
                {
                    first = trace;
                    for (int k = 0; k < trace.Count; k++)
                        if (k < 4 || k % 15 == 0 || k == trace.Count - 1)
                            report.AppendLine($"   0[{k}] {trace[k]}");
                    continue;
                }
                int at = Enumerable.Range(0, Math.Min(first.Count, trace.Count)).FirstOrDefault(k => first[k] != trace[k], -1);
                if (at < 0 && first.Count == trace.Count) continue;
                diverged++;
                if (diverged <= 4)
                {
                    report.AppendLine($"  run {run} parts from run 0 at line {at}:");
                    for (int k = Math.Max(0, at - 2); k < Math.Min(trace.Count, at + 4); k++)
                        report.AppendLine($"   0[{k}] {(k < first.Count ? first[k] : "")}\n   {run}[{k}] {trace[k]}");
                }
            }
            report.AppendLine($"fails={fails} diverged={diverged}");
            TestContext.Out.WriteLine(report.ToString());
            if (fails > 0 || diverged > 0)
                Assert.Fail(report.ToString());
            Assert.Pass(report.ToString());
        }
    }
}
