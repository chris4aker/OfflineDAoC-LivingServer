using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.AI.Brain;
using DOL.Events;
using DOL.GS.Spells;

namespace DOL.GS.Tests.Rehearsal
{
    public sealed record RvrHit(long At, GameLiving Attacker, GameLiving Target, int Amount, AttackData.eAttackType Kind, bool OnCalledTarget);
    public sealed record RvrDeath(long At, GameLiving Victim, GameObject Killer);
    /// <summary>#531 step 2f: a point blank bomb's cast start, and how many enemies in its radius were mezzed and free then.</summary>
    /// <summary>#603 step 2: a crowd-control chain seen on <paramref name="Target"/>: held by <paramref name="From"/>, then by <paramref name="To"/>.</summary>
    public sealed record RvrChainSeen(long At, GameLiving Target, RvrControlKind From, RvrControlKind To);
    public sealed record RvrBombCast(long At, GameLiving Caster, int Mezzed, int Free);

    /// <summary>A mez cast that finished on a target: whether the target was mezzed after it, and the target's state then.</summary>
    public sealed class RvrMezAttempt
    {
        public long At { get; init; }
        public GameLiving Caster { get; init; }
        public GameLiving Target { get; init; }
        public int TargetHealthPercent { get; init; }
        public bool TargetIsPlayer => Target is GamePlayer;
        public bool? Landed { get; set; }
        public bool Refused => Landed == false;
        /// <summary>The mez spell's radius (0: a single mez).</summary>
        public int Radius { get; init; }
        /// <summary>#531 step 2a: an area mez that landed: how many of the caster's enemies were mezzed in its radius then.</summary>
        public int Caught { get; set; }
    }

    /// <summary>
    /// What a rehearsal saw, from the server's own events (GameLivingEvent.AttackedByEnemy, Dying, CastStarting and
    /// CastFinished) and from each tick's world state (mez, the groups' published plans). Nothing here changes the fight.
    /// </summary>
    public sealed class RvrFightRecorder : IDisposable
    {
        private readonly RvrFightWorld _world;
        private readonly List<RvrHit> _hits = new();
        private readonly List<RvrDeath> _deaths = new();
        private readonly List<RvrMezAttempt> _mezzes = new();
        private readonly Dictionary<GameLiving, long> _mezzedSince = new();
        private readonly List<(long At, GameLiving Target)> _firstControl = new();
        private readonly Dictionary<object, List<(long At, GameLiving Target)>> _calls = new();
        private readonly DOLEventHandler _onAttacked, _onDying, _onCastFinished, _onCastStarting;
        private int _castsStarted, _castsFinished;
        private readonly List<RvrBombCast> _bombs = new();
        private readonly HashSet<GameLiving> _bombing = new();
        private readonly List<(long At, GameLiving Bomber)> _bombWaits = new();
        private readonly HashSet<GameLiving> _waiting = new();
        private readonly List<(long At, GameLiving Bomber)> _bombHolds = new();
        private readonly HashSet<GameLiving> _holding = new();
        private readonly List<string> _trace = new();
        private long _nextPositionSample;
        private readonly Dictionary<GameLiving, RvrControlKind> _heldKind = new();
        private readonly Dictionary<GameLiving, (RvrControlKind Kind, long At)> _released = new();
        private readonly List<RvrChainSeen> _chains = new();

        /// <summary>#603 step 2: a hold seen followed by a later kind (mez, then stun, then root) within this time of its end.</summary>
        public const long ChainWindowMilliseconds = 5_000;

        /// <summary>#603 step 2: each crowd-control chain seen: a subject held by one kind, then by a later kind within the window.</summary>
        public IReadOnlyList<RvrChainSeen> Chains => _chains;

        public IReadOnlyList<RvrHit> Hits => _hits;
        public IReadOnlyList<RvrDeath> Deaths => _deaths;
        public IReadOnlyList<RvrMezAttempt> Mezzes => _mezzes;
        public IReadOnlyList<(long At, GameLiving Target)> ControlStarts => _firstControl;
        public int CastsStarted => _castsStarted;
        /// <summary>#531 step 2f: each point blank bomb started, and each time a lone bomber began waiting beside a pile.</summary>
        public IReadOnlyList<RvrBombCast> Bombs => _bombs;
        public IReadOnlyList<(long At, GameLiving Bomber)> BombWaits => _bombWaits;
        /// <summary>Each time a bomber of two or more began holding at a pile for the others.</summary>
        public IReadOnlyList<(long At, GameLiving Bomber)> BombHolds => _bombHolds;
        public int CastsFinished => _castsFinished;
        /// <summary>Each group's called targets in order, as its published plan named them.</summary>
        public IReadOnlyDictionary<object, List<(long At, GameLiving Target)>> Calls => _calls;

        /// <summary>
        /// #605: what happened, in order, by names and the world's own clock: each cast started (caster, spell, target), each
        /// hit, each death, and once a simulated second every living's spot, target and health. Two runs of one seed that
        /// repeat give the same trace; where they drift, <see cref="FirstDifference"/> says the first line that differs.
        /// </summary>
        public IReadOnlyList<string> Trace => _trace;

        public RvrFightRecorder(RvrFightWorld world)
        {
            _world = world;
            _onAttacked = OnAttacked;
            _onDying = OnDying;
            _onCastFinished = OnCastFinished;
            _onCastStarting = (e, sender, args) =>
            {
                if (!Ours(sender))
                    return;
                _castsStarted++;
                var caster = (GameLiving)sender;
                Spell spell = (args as CastingEventArgs)?.SpellHandler?.Spell;
                GameObject target = (args as CastingEventArgs)?.Target ?? caster.TargetObject;
                _trace.Add($"{_world.Now} cast {caster.Name} {spell?.Name ?? "?"} -> {target?.Name ?? "-"}");
            };
            GameEventMgr.AddHandler(GameLivingEvent.AttackedByEnemy, _onAttacked);
            GameEventMgr.AddHandler(GameLivingEvent.Dying, _onDying);
            GameEventMgr.AddHandler(GameLivingEvent.CastFinished, _onCastFinished);
            GameEventMgr.AddHandler(GameLivingEvent.CastStarting, _onCastStarting);
        }

        private bool Ours(object sender) => sender is GameLiving living && _world.Livings.Contains(living);

        private void OnAttacked(DOLEvent e, object sender, EventArgs args)
        {
            if (!Ours(sender) || args is not AttackedByEnemyEventArgs { AttackData: { } ad })
                return;
            int amount = ad.Damage + ad.CriticalDamage;
            if (amount <= 0 || ad.Attacker == null)
                return;
            GameLiving attacker = ad.Attacker is GameNPC { Brain: IControlledBrain pet } && pet.GetLivingOwner() is GameLiving owner ? owner : ad.Attacker;
            GameLiving called = RvrFightBoards.Peek(attacker)?.Plan?.CalledTarget;
            _hits.Add(new RvrHit(_world.Now, attacker, ad.Target, amount, ad.AttackType, called != null && called == ad.Target));
            _trace.Add($"{_world.Now} hit {attacker.Name} -> {ad.Target?.Name} {amount} {ad.AttackType}");
        }

        private void OnDying(DOLEvent e, object sender, EventArgs args)
        {
            if (!Ours(sender))
                return;
            _deaths.Add(new RvrDeath(_world.Now, (GameLiving)sender, (args as DyingEventArgs)?.Killer));
            _trace.Add($"{_world.Now} death {((GameLiving)sender).Name} by {(args as DyingEventArgs)?.Killer?.Name}");
        }

        private void OnCastFinished(DOLEvent e, object sender, EventArgs args)
        {
            if (!Ours(sender) || args is not CastingEventArgs { SpellHandler: { } handler } cast)
                return;
            _castsFinished++;
            if (handler.Spell?.SpellType != eSpellType.Mesmerize)
                return;
            GameLiving target = cast.Target ?? (sender as GameLiving)?.TargetObject as GameLiving;
            if (target == null)
                return;
            _mezzes.Add(new RvrMezAttempt
            {
                At = _world.Now, Caster = (GameLiving)sender, Target = target, TargetHealthPercent = target.HealthPercent,
                Radius = handler.Spell.Radius,
            });
        }

        /// <summary>Each tick: the mez outcomes of last tick's casts, who is newly controlled, and each group's called target.</summary>
        public void Observe()
        {
            long now = _world.Now;
            // #605: where the seeded streams stand each tick, read without drawing (the first line where two runs part)
            _trace.Add($"{now} rng util={Fold(UtilSeeded.GetValue(null), 0)} bot={Fold(BotRandom.Current, 0)}");
            if (now >= _nextPositionSample)
            {
                _nextPositionSample = now + 1_000;
                foreach (GameLiving living in _world.Livings)
                    _trace.Add($"{now} at {living.Name} {living.X},{living.Y} hp={living.Health} target={living.TargetObject?.Name ?? "-"}" +
                               (living.IsMezzed ? " mezzed" : string.Empty) + (living.IsAlive ? string.Empty : " dead"));
            }
            foreach (RvrMezAttempt attempt in _mezzes)
                if (attempt.Landed == null && now > attempt.At)
                {
                    attempt.Landed = attempt.Target.IsMezzed;
                    if (attempt.Landed == true && attempt.Radius > 0)
                        attempt.Caught = _world.Livings.Count(l => l.IsAlive && l.IsMezzed && l.Realm != attempt.Caster.Realm &&
                                                                   l.IsWithinRadius(attempt.Target, attempt.Radius));
                }
            foreach (GameLiving living in _world.Livings)
            {
                // #531 step 2f: a point blank bomb being cast, with the enemies it will reach; a bomber waiting by a pile
                if (living.IsAlive && living.IsCasting && living.CurrentSpellHandler?.Spell is { IsPBAoE: true, Damage: > 0 } bomb)
                {
                    if (_bombing.Add(living))
                    {
                        var reached = _world.Livings.Where(l => l.IsAlive && l.Realm != living.Realm && l.IsWithinRadius(living, bomb.Radius)).ToList();
                        _bombs.Add(new RvrBombCast(now, living, reached.Count(l => l.IsMezzed), reached.Count(l => !l.IsMezzed)));
                    }
                }
                else
                    _bombing.Remove(living);
                if (living is GameBot { Brain: BotBrain bomberBrain } && bomberBrain.RvrBombState == RvrBombAction.Wait)
                {
                    if (_waiting.Add(living))
                        _bombWaits.Add((now, living));
                }
                else
                    _waiting.Remove(living);
                if (living is GameBot { Brain: BotBrain holderBrain } && holderBrain.RvrBombHolding)
                {
                    if (_holding.Add(living))
                        _bombHolds.Add((now, living));
                }
                else
                    _holding.Remove(living);
                ObserveChain(living, now);
                bool controlled = living.IsAlive && (living.IsMezzed || living.IsStunned);
                if (controlled && !_mezzedSince.ContainsKey(living))
                {
                    _mezzedSince[living] = now;
                    _firstControl.Add((now, living));
                }
                else if (!controlled)
                    _mezzedSince.Remove(living);
                if (living.Group != null && living.Group.LivingLeader == living)
                {
                    GameLiving called = RvrFightBoards.Peek(living)?.Plan?.CalledTarget;
                    if (!_calls.TryGetValue(living.Group, out var list))
                        _calls[living.Group] = list = new List<(long, GameLiving)>();
                    if (called != null && (list.Count == 0 || list[^1].Target != called))
                        list.Add((now, called));
                }
            }
        }

        /// <summary>#603 step 2: the kind of crowd control holding <paramref name="living"/> now (mez, stun, a breakable root), or None.</summary>
        public static RvrControlKind HeldKind(GameLiving living) =>
            living == null || !living.IsAlive ? RvrControlKind.None
            : living.IsMezzed ? RvrControlKind.Mez
            : living.IsStunned ? RvrControlKind.Stun
            : BotBrain.IsBreakablyControlled(living) ? RvrControlKind.Root
            : RvrControlKind.None;

        /// <summary>
        /// Pure (#603 step 2): a hold of <paramref name="from"/> that ended at <paramref name="releasedAt"/> (or is ending
        /// now) followed by <paramref name="to"/> at <paramref name="now"/> is a chain: a later kind, within the window.
        /// </summary>
        public static bool IsChain(RvrControlKind from, long releasedAt, RvrControlKind to, long now) =>
            from is RvrControlKind.Mez or RvrControlKind.Stun && to > from && now - releasedAt <= ChainWindowMilliseconds;

        private void ObserveChain(GameLiving living, long now)
        {
            RvrControlKind kind = HeldKind(living);
            RvrControlKind before = _heldKind.TryGetValue(living, out RvrControlKind k) ? k : RvrControlKind.None;
            if (kind == before)
                return;
            _heldKind[living] = kind;
            if (kind == RvrControlKind.None)
            {
                if (before is RvrControlKind.Mez or RvrControlKind.Stun)
                    _released[living] = (before, now);
                return;
            }
            (RvrControlKind Kind, long At) released = before != RvrControlKind.None ? (before, now)
                : _released.TryGetValue(living, out var r) ? r : (RvrControlKind.None, 0);
            if (IsChain(released.Kind, released.At, kind, now))
            {
                _chains.Add(new RvrChainSeen(now, living, released.Kind, kind));
                _trace.Add($"{now} chain {living.Name} {released.Kind}->{kind}");
            }
            _released.Remove(living);
        }

        /// <summary>
        /// #605: null when the two traces are the same, else the first line where they part (its index, both lines) and how
        /// long each is.
        /// </summary>
        public static string FirstDifference(IReadOnlyList<string> first, IReadOnlyList<string> again)
        {
            int count = Math.Min(first.Count, again.Count);
            for (int i = 0; i < count; i++)
                if (!string.Equals(first[i], again[i], StringComparison.Ordinal))
                {
                    // the last few events both runs shared before they parted (spots and stream lines left out)
                    string before = string.Join(" | ", first.Take(i).Reverse().Where(line => !line.Contains(" at ") && !line.Contains(" rng "))
                        .Take(6).Reverse());
                    return $"trace line {i}: first [{first[i]}] again [{again[i]}] (lines {first.Count} and {again.Count}); after [{before}]";
                }
            return first.Count == again.Count ? null : $"trace lengths {first.Count} and {again.Count}, the same for {count} lines";
        }

        private static readonly FieldInfo UtilSeeded = typeof(Util).GetField("_seeded", BindingFlags.Static | BindingFlags.NonPublic);

        /// <summary>#605: a number for a generator's state, from its fields, without drawing from it.</summary>
        private static long Fold(object value, int depth)
        {
            unchecked
            {
                if (value == null || depth > 4)
                    return 17;
                switch (value)
                {
                    case int i: return i;
                    case long l: return l;
                    case uint u: return u;
                    case ulong ul: return (long)ul;
                    case bool b: return b ? 1 : 0;
                    case Array array:
                    {
                        long h = 3;
                        foreach (object item in array)
                            h = h * 31 + Fold(item, depth + 1);
                        return h;
                    }
                }
                Type type = value.GetType();
                if (type.IsPrimitive || type.IsEnum || value is string)
                    return value.GetHashCode();
                long hash = 7;
                foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    hash = hash * 31 + Fold(field.GetValue(value), depth + 1);
                return hash;
            }
        }

        public void Dispose()
        {
            GameEventMgr.RemoveHandler(GameLivingEvent.AttackedByEnemy, _onAttacked);
            GameEventMgr.RemoveHandler(GameLivingEvent.Dying, _onDying);
            GameEventMgr.RemoveHandler(GameLivingEvent.CastFinished, _onCastFinished);
            GameEventMgr.RemoveHandler(GameLivingEvent.CastStarting, _onCastStarting);
        }
    }
}
