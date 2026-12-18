using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.Database;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// A test class that makes bots, NPCs or players without a running server derives from this (#1255).
    /// <c>GameObject</c>'s type initializer reads <c>GameServer.Database</c>; without a fake server the first bot made
    /// throws there, the failure is cached for the whole test process, and the class passes in the full suite only
    /// because an earlier class set a server up. The fake server has an empty database.
    /// </summary>
    public abstract class FakeGameServerFixture
    {
        private static readonly IObjectDatabase EmptyDatabase = DispatchProxy.Create<IObjectDatabase, UT_UnobservedConcentration.EmptyReads>();

        private sealed class FakeServer : GameServer
        {
            protected override IObjectDatabase DataBaseImpl => EmptyDatabase;
        }

        private GameServer _previousServer;

        [OneTimeSetUp]
        public void InitializeFakeServerLogging() => DOL.Logging.LoggerManager.InitializeWithExplicitLibrary(null, DOL.Logging.LogLibrary.None);

        [SetUp]
        public void InstallFakeServer()
        {
            _previousServer = GameServer.Instance;
            GameServer.LoadTestDouble((FakeServer)RuntimeHelpers.GetUninitializedObject(typeof(FakeServer)));
        }

        [TearDown]
        public void RemoveFakeServer() => GameServer.LoadTestDouble(_previousServer);
    }
}
