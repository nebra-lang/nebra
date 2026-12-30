using System.Runtime.CompilerServices;

namespace Nebra.LPS.Tests.Harness;

/// <summary>
/// Gives the test process a directory of its own for temporary files, which the programs it starts
/// use as well, and a Nebra home in it, so no test writes to the one of the user. Everything in it is
/// deleted at the end of the run, so a test does not have to remove what it creates.
/// </summary>
internal static class TestHome
{
    private static string _directory = "";

    [ModuleInitializer]
    internal static void Use()
    {
        _directory = Directory.CreateTempSubdirectory("nebra-tests-").FullName;
        foreach (var variable in new[] { "TMPDIR", "TMP", "TEMP" }) Environment.SetEnvironmentVariable(variable, _directory);
        Environment.SetEnvironmentVariable("NEBRA_HOME", Path.Combine(_directory, "nebra-test-home"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Delete();
    }

    /// <summary>Creates the directory again when an earlier run of this process has deleted it.</summary>
    internal static void Create() => Directory.CreateDirectory(_directory);

    internal static void Delete()
    {
        try
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
