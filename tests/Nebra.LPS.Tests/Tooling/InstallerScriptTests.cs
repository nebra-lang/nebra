using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Nebra.LPS.Tests.Tooling;

/// <summary>
/// Runs the installers for bash and fish in a home of their own. The programs <c>curl</c>,
/// <c>uname</c> and <c>sysctl</c> they find are scripts of these tests, so nothing is downloaded.
/// </summary>
public sealed partial class InstallerScriptTests : IDisposable
{
    private const string NewBinary = "#!/bin/sh\necho installed\n";

    private static readonly string Repository = FindRepository();

    private readonly string _root = Directory.CreateTempSubdirectory("nebra-installer-test").FullName;

    public static TheoryData<string> Shells
    {
        get
        {
            var shells = new TheoryData<string>();
            foreach (var shell in new[] { "bash", "fish" })
                if (!OperatingSystem.IsWindows() && (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(directory => File.Exists(Path.Combine(directory, shell))))
                    shells.Add(shell);
            return shells;
        }
    }

    public InstallerScriptTests()
    {
        foreach (var directory in new[] { "home", "programs", "release" }) Directory.CreateDirectory(PathOf(directory));
        if (OperatingSystem.IsWindows()) return;

        WriteProgram("curl", """
            #!/bin/bash
            output=/dev/stdout
            fails=
            code=
            while [ $# -gt 0 ]; do
                case "$1" in
                    -o) output="$2"; shift ;;
                    -w) code=yes; shift ;;
                    -f*) fails=yes ;;
                    -*) ;;
                    *) url="$1" ;;
                esac
                shift
            done
            echo "$url" >> "$RELEASE/requests"
            file="$RELEASE/$(basename "$url")"
            [ ! -e "$file.broken" ] || { echo "curl: (56) connection reset" >&2; exit 56; }
            if [ ! -e "$file" ]; then
                [ -z "$fails" ] || { echo "curl: (22) The requested URL returned error: 404" >&2; exit 22; }
                echo "Not Found" > "$output"
                [ -z "$code" ] || printf 404
                exit 0
            fi
            if [ "$output" = /dev/stdout ]; then
                while IFS= read -r line; do printf '%s\n' "$line" || exit 23; sleep 0.02; done < "$file"
            else
                cp "$file" "$output"
            fi
            [ -z "$code" ] || printf 200
            """);
        SetPlatform("Linux", "x86_64");
        WriteRelease("nebra-linux-x64.tar.gz");
        File.WriteAllLines(PathOf("release/latest"), ["{", "  \"tag_name\": \"v9.8.7\",", .. Enumerable.Repeat("  \"body\": \"" + new string('x', 200) + "\",", 10), "  \"tag_name\": \"v1.0.0\"", "}"]);
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
            foreach (var directory in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories).ToList()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void TheNewestReleaseIsInstalled(string shell)
    {
        var result = Install(shell);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("nebra v9.8.7 installed.", result.Output);
        Assert.Contains("https://github.com/nebra-lang/nebra/releases/download/v9.8.7/nebra-linux-x64.tar.gz", Requests);
        Assert.Equal(NewBinary, Read("home/.nebra/nebra"));
        Assert.Equal(["LICENSE", "README.md", "nebra"], EntriesOf("home/.nebra"));
        foreach (var name in new[] { "nebra", "neb" }) Assert.Equal(PathOf("home/.nebra/nebra"), new FileInfo(PathOf("home/.local/bin/" + name)).LinkTarget);
        Assert.DoesNotContain("\e[", result.Output);
        Assert.Empty(EntriesOf("temporary"));
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void AVersionIsChosenBehindThePipe(string shell)
    {
        var start = StartOf("bash", ("INSTALLER", Script(shell)), ("SHELL_NAME", shell));
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("cat \"$INSTALLER\" | NEBRA_VERSION=v0.2.0 \"$SHELL_NAME\"");

        Assert.Equal(0, Run(start).ExitCode);
        Assert.Equal(["https://github.com/nebra-lang/nebra/releases/download/v0.2.0/nebra-linux-x64.tar.gz", "https://github.com/nebra-lang/nebra/releases/download/v0.2.0/nebra-linux-x64.tar.gz.sha256"], Requests);
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void AnExistingDirectoryKeepsItsFiles(string shell)
    {
        Write("tools/README.md", "mine");
        Write("tools/LICENSE", "mine");
        Write("tools/other/file.txt", "mine");
        Write("tools/nebra", "old");

        Assert.Equal(0, Install(shell, ("NEBRA_INSTALL_DIR", PathOf("tools")), ("NEBRA_BIN_DIR", PathOf("tools"))).ExitCode);

        Assert.Equal(["LICENSE", "README.md", "neb", "nebra", "other"], EntriesOf("tools"));
        foreach (var file in new[] { "README.md", "LICENSE", "other/file.txt" }) Assert.Equal("mine", Read("tools/" + file));
        Assert.Equal(NewBinary, Read("tools/nebra"));
        Assert.Null(new FileInfo(PathOf("tools/nebra")).LinkTarget);
        Assert.Equal(NewBinary, Read("tools/neb"));
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void ASecondInstallationReplacesTheFirst(string shell)
    {
        Assert.Equal(0, Install(shell).ExitCode);
        Write("home/.nebra/nebra", "old");
        Write("home/.nebra/credentials.json", "{}");

        Assert.Equal(0, Install(shell).ExitCode);

        Assert.Equal(NewBinary, Read("home/.nebra/nebra"));
        Assert.Equal("{}", Read("home/.nebra/credentials.json"));
        Assert.Equal(NewBinary, Read("home/.local/bin/neb"));
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void AnotherProgramNamedNebStays(string shell)
    {
        Write("home/.local/bin/neb", "another program");

        var result = Install(shell);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("neb belongs to another program and stays as it is.", result.Output);
        Assert.Equal("another program", Read("home/.local/bin/neb"));
        Assert.Equal(NewBinary, Read("home/.local/bin/nebra"));
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void ARelativeDirectoryIsLinkedAsAWhole(string shell)
    {
        Assert.Equal(0, Install(shell, ("NEBRA_INSTALL_DIR", "relative/tools")).ExitCode);

        Assert.Equal(NewBinary, Read("home/.local/bin/nebra"));
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void AFailureStopsTheInstallation(string shell)
    {
        Write("home/.nebra/nebra", "old");
        const string archive = "nebra-linux-x64.tar.gz";

        File.WriteAllText(PathOf("release/" + archive), "no archive");
        ExpectFailure(shell, $"error: The checksum of {archive} does not match the one of the release. Nothing was installed.");
        WriteChecksum(archive);
        ExpectFailure(shell, $"error: Could not extract {archive}. Nothing was installed.");
        WriteRelease(archive, binary: "other");
        ExpectFailure(shell, $"error: {archive} does not contain nebra. Nothing was installed.");
        Write("release/" + archive + ".sha256.broken", "");
        ExpectFailure(shell, "error: Could not download the checksum: ");
        File.Delete(PathOf("release/" + archive));
        ExpectFailure(shell, "error: Download failed: https://github.com/nebra-lang/nebra/releases/download/v9.8.7/" + archive);
        File.WriteAllText(PathOf("release/latest"), "{}");
        ExpectFailure(shell, "error: Could not determine latest release tag.");
        File.Delete(PathOf("release/latest"));
        ExpectFailure(shell, "error: Could not ask GitHub for the latest release.");
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void ADirectoryThatCannotBeWrittenStopsTheInstallation(string shell)
    {
        if (Environment.IsPrivilegedProcess || OperatingSystem.IsWindows()) return;

        Write("home/.nebra/nebra", "old");
        File.SetUnixFileMode(PathOf("home/.nebra"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        ExpectFailure(shell, $"error: Could not write {PathOf("home/.nebra/nebra")}.");

        File.SetUnixFileMode(PathOf("home/.nebra"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(PathOf("tools/nebra"));
        ExpectFailure(shell, $"error: {PathOf("tools/nebra")} is a directory. Choose another NEBRA_INSTALL_DIR.", ("NEBRA_INSTALL_DIR", PathOf("tools")));
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void AReleaseWithoutChecksumIsInstalledWithANote(string shell)
    {
        File.Delete(PathOf("release/nebra-linux-x64.tar.gz.sha256"));

        var result = Install(shell);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("The release has no checksum for nebra-linux-x64.tar.gz, so the download is not verified.", result.Output);
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public void OnlyWhatIsReleasedIsOffered(string shell)
    {
        var released = ReleasedPlatforms();
        foreach (var (system, name) in new[] { ("Linux", "linux"), ("Darwin", "osx") })
        foreach (var (machine, processor) in new[] { ("x86_64", "x64"), ("aarch64", "arm64") })
        {
            var archive = $"nebra-{name}-{processor}.tar.gz";
            WriteRelease(archive);
            SetPlatform(system, machine);

            var result = Install(shell);

            Assert.Equal(released.Contains($"{name}-{processor}"), result.ExitCode == 0);
            if (result.ExitCode != 0) Assert.Contains("error: There is no prebuilt nebra for Macs with an Intel processor. Build it from its sources: https://nebra-lang.github.io/docs/getting-started/installation#building-from-source", result.Errors);
        }

        WriteProgram("sysctl", "#!/bin/sh\necho 1\n");
        SetPlatform("Darwin", "x86_64");
        Assert.Equal(0, Install(shell).ExitCode);
        Assert.Contains("nebra-osx-arm64.tar.gz.sha256", Requests[^1]);
    }

    [Fact]
    public void TheUpgradeOffersWhatIsReleased()
    {
        var released = ReleasedPlatforms();
        foreach (var system in new[] { "linux", "osx", "win" })
        foreach (var processor in new[] { "x64", "arm64" })
        {
            var archive = $"nebra-{system}-{processor}{(system == "win" ? ".zip" : ".tar.gz")}";
            Assert.Equal(released.Contains($"{system}-{processor}") ? archive : null, Upgrader.AssetNameFor(system, processor));
        }

        Assert.Null(Upgrader.AssetNameFor("linux", "x86"));
    }

    /// <summary>There is no PowerShell to run it with, so this holds what must not come back.</summary>
    [Fact]
    public void TheInstallerForWindowsClosesNoShellAndClearsOnlyItsOwnDirectory()
    {
        var script = File.ReadAllText(Path.Combine(Repository, "scripts", "install.ps1"));

        Assert.DoesNotMatch(@"\bexit\b", script);
        Assert.Equal(["Remove-Item -LiteralPath $temporary -Recurse -Force -ErrorAction SilentlyContinue"], script.Split('\n').Select(line => line.Trim()).Where(line => line.Contains("-Recurse", StringComparison.Ordinal)));
    }

    private string[] Requests => File.ReadAllLines(PathOf("release/requests"));

    private void ExpectFailure(string shell, string message, params (string Name, string Value)[] environment)
    {
        var result = Install(shell, environment);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(message, result.Errors);
        Assert.DoesNotContain("installed.", result.Output);
        Assert.Equal("old", Read("home/.nebra/nebra"));
        Assert.Equal(["nebra"], EntriesOf("home/.nebra"));
        Assert.False(Directory.Exists(PathOf("home/.local/bin")));
        Assert.Empty(EntriesOf("temporary"));
    }

    private (int ExitCode, string Output, string Errors) Install(string shell, params (string Name, string Value)[] environment)
    {
        var start = StartOf(shell, environment);
        start.ArgumentList.Add(Script(shell));
        return Run(start);
    }

    private ProcessStartInfo StartOf(string program, params (string Name, string Value)[] environment)
    {
        Directory.CreateDirectory(PathOf("temporary"));
        var start = new ProcessStartInfo(program) { WorkingDirectory = _root, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("NEBRA_", StringComparison.Ordinal) || name.StartsWith("XDG_", StringComparison.Ordinal) || name == "ZDOTDIR").ToList()) start.Environment.Remove(name);
        start.Environment["HOME"] = PathOf("home");
        start.Environment["TMPDIR"] = PathOf("temporary");
        start.Environment["RELEASE"] = PathOf("release");
        start.Environment["PATH"] = PathOf("programs") + ":" + Environment.GetEnvironmentVariable("PATH");
        foreach (var (name, value) in environment) start.Environment[name] = value;
        return start;
    }

    private static (int ExitCode, string Output, string Errors) Run(ProcessStartInfo start)
    {
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, errors.Result);
    }

    private void SetPlatform(string system, string machine)
    {
        WriteProgram("uname", $"#!/bin/sh\nif [ \"$1\" = -m ]; then echo {machine}; else echo {system}; fi\n");
    }

    /// <summary>Packs an archive the way the release does it, with its checksum.</summary>
    private void WriteRelease(string archive, string binary = "nebra")
    {
        var stage = Directory.CreateDirectory(PathOf("stage-" + archive + binary)).FullName;
        File.WriteAllText(Path.Combine(stage, binary), NewBinary);
        File.WriteAllText(Path.Combine(stage, "LICENSE"), "of Nebra");
        File.WriteAllText(Path.Combine(stage, "README.md"), "of Nebra");
        using (var process = Process.Start("tar", ["-C", stage, "-czf", PathOf("release/" + archive), "."])) process.WaitForExit();
        WriteChecksum(archive);
    }

    private void WriteChecksum(string archive)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(PathOf("release/" + archive))));
        File.WriteAllText(PathOf($"release/{archive}.sha256"), $"{hash}  {archive}\n");
    }

    private void WriteProgram(string name, string content)
    {
        var path = PathOf("programs/" + name);
        File.WriteAllText(path, content);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(path))!);
        File.WriteAllText(PathOf(path), content);
    }

    private string Read(string path) => File.ReadAllText(PathOf(path));

    private string[] EntriesOf(string path) => [.. Directory.GetFileSystemEntries(PathOf(path)).Select(entry => Path.GetFileName(entry)!).Order(StringComparer.Ordinal)];

    private string PathOf(string path) => Path.Combine(_root, path);

    private static string Script(string shell) => Path.Combine(Repository, "scripts", shell == "bash" ? "install.sh" : "install.fish");

    private static HashSet<string> ReleasedPlatforms()
    {
        var workflow = File.ReadAllText(Path.Combine(Repository, ".github", "workflows", "release.yml"));
        return [.. PlatformOfRelease().Matches(workflow).Select(match => match.Groups[1].Value)];
    }

    private static string FindRepository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Nebra.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("The tests do not run in the repository.");
    }

    [GeneratedRegex(@"^\s+rid: (\S+)$", RegexOptions.Multiline)]
    private static partial Regex PlatformOfRelease();
}
