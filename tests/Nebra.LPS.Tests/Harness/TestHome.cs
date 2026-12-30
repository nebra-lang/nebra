using System.Runtime.CompilerServices;

namespace Nebra.LPS.Tests.Harness;

/// <summary>Gives the test process a Nebra home of its own, so no test writes to the one of the user.</summary>
internal static class TestHome
{
    [ModuleInitializer]
    internal static void Use() => Environment.SetEnvironmentVariable("NEBRA_HOME", Directory.CreateTempSubdirectory("nebra-test-home").FullName);
}
