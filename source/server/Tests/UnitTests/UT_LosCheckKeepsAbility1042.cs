using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.Database;
using DOL.GS;
using DOL.GS.PacketHandler;
using NUnit.Framework;

namespace DOL.GS.Tests;

/// <summary>
/// #1042: a cast that waits for a client's line-of-sight answer keeps the ability it is cast from. The resumed cast used to
/// get no ability, so a realm ability that casts a spell never started its reuse when an NPC-side caster (gamebot,
/// companion, pet, monster) used it on or near a real player. Tests only.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class UT_LosCheckKeepsAbility1042
{
    // Game objects read the database when their type is first used: an empty one stands in (as in UT_BotQuietSongs).
    private static readonly IObjectDatabase EmptyDatabase =
        DispatchProxy.Create<IObjectDatabase, DOL.UnitTests.UT_UnobservedConcentration.EmptyReads>();

    private sealed class Server : GameServer
    {
        protected override IObjectDatabase DataBaseImpl => EmptyDatabase;
    }

    private GameServer _previous;

    [SetUp]
    public void Setup()
    {
        DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);
        _previous = GameServer.Instance;
        GameServer.LoadTestDouble((Server)RuntimeHelpers.GetUninitializedObject(typeof(Server)));
    }

    [TearDown]
    public void Cleanup() => GameServer.LoadTestDouble(_previous);

    private sealed class Recorder : NpcCastingComponent
    {
        public Recorder(GameNPC owner) : base(owner) { }
        public int Resumed;
        public ISpellCastingAbilityHandler ResumedAbility;

        protected override bool ResumeCastAfterLosCheck(Spell spell, SpellLine spellLine, ISpellCastingAbilityHandler ability,
            GameLiving target, GamePlayer losChecker)
        {
            Resumed++;
            ResumedAbility = ability;
            return true;
        }
    }

    public class Ability : DispatchProxy
    {
        protected override object Invoke(MethodInfo targetMethod, object[] args) => null;
    }

    private sealed class Checker : GamePlayer
    {
        private Checker() : base(null, null) { }
        public IPacketLib Sender;
        public override IPacketLib Out => Sender;
    }

    private static GamePlayer NewTarget()
    {
        var packets = (UT_CastingLosCheckGap121.Packets)(object)DispatchProxy.Create<IPacketLib, UT_CastingLosCheckGap121.Packets>();
        packets.Takes = true;
        var checker = (Checker)RuntimeHelpers.GetUninitializedObject(typeof(Checker));
        checker.Sender = (IPacketLib)(object)packets;
        checker.ObjectID = 30;
        return checker;
    }

    private static GameNPC Npc()
    {
        var npc = (GameNPC)RuntimeHelpers.GetUninitializedObject(typeof(GameNPC));
        npc.ObjectID = 10;
        return npc;
    }

    private static Spell Nuke() =>
        new(new DbSpell { Type = eSpellType.DirectDamage.ToString(), Target = "Enemy", Range = 1500 }, 20);

    private static SpellLine Line() => new("Test", "Test", "Test", false);

    [Test]
    public void ACastResumedAfterItsLineOfSightAnswerKeepsItsAbility()
    {
        var component = new Recorder(Npc());
        GamePlayer target = NewTarget();
        var ability = DispatchProxy.Create<ISpellCastingAbilityHandler, Ability>();

        Assert.That(component.RequestCastSpell(Nuke(), Line(), ability, target), Is.True);
        Assert.That(component.HasPendingLosCheckRequests, Is.True, "the cast waits for the client's answer");

        component.HandleLosCheckResponse(target, LosCheckResponse.True, target);

        Assert.Multiple(() =>
        {
            Assert.That(component.Resumed, Is.EqualTo(1));
            Assert.That(component.ResumedAbility, Is.SameAs(ability), "before #1042 the resumed cast had no ability, so no reuse began");
            Assert.That(component.HasPendingLosCheckRequests, Is.False);
        });
    }

    [Test]
    public void APlainSpellResumesWithNoAbility()
    {
        var component = new Recorder(Npc());
        GamePlayer target = NewTarget();

        Assert.That(component.RequestCastSpell(Nuke(), Line(), null, target), Is.True);
        component.HandleLosCheckResponse(target, LosCheckResponse.True, target);

        Assert.Multiple(() =>
        {
            Assert.That(component.Resumed, Is.EqualTo(1));
            Assert.That(component.ResumedAbility, Is.Null);
        });
    }
}
