using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using Nebra.Configuration;
using Nebra.PackageManager;
using Nebra.Runtime;

namespace Nebra.Compiler;

/// <summary>What a standalone binary is made of.</summary>
/// <param name="Name">The name of the program and of its file, without an extension.</param>
/// <param name="Target">The .NET runtime identifier of the platform it is made for.</param>
/// <param name="IsAheadOfTime">Whether it is compiled to native code.</param>
/// <param name="Package">The name its own modules are loaded below with <c>import_path = "package"</c>, otherwise empty.</param>
/// <param name="LuaVersion">The version of Lua the project is compiled for, as <c>nebra.toml</c> writes it.</param>
internal sealed record BinaryOptions(string Name, string Target, bool IsAheadOfTime, string Package = "", string LuaVersion = "5.4")
{
    public string FileName => Target.StartsWith("win", StringComparison.OrdinalIgnoreCase) ? Name + ".exe" : Name;
}

/// <summary>
/// Makes a standalone binary: a small .NET program that carries the Lua files of a project and
/// the runtime, published by the .NET SDK. Everything is written below one working directory.
/// </summary>
internal sealed class BinaryBuilder(string workingDirectory)
{
    private const string OutputRoot = "out";
    private const string PackagesRoot = "nebra_modules";

    /// <summary>
    /// Runs when a signal ends this process while it publishes, once nothing writes to the working
    /// directory any more. Publishing takes a moment longer then, so that the signal ends the process
    /// and not the failure it causes; where the signal is ignored, publishing fails.
    /// </summary>
    public Action? Interrupted { get; init; }

    /// <summary>Where the output of the project belongs before <see cref="CollectFiles"/> is called.</summary>
    public string OutputDirectory { get; } = Path.Combine(workingDirectory, OutputRoot);

    /// <summary>
    /// The runtime identifier of this machine. The one .NET reports can be that of the Linux
    /// distribution it was built for, such as <c>arch-x64</c>, which nothing is published for.
    /// </summary>
    public static string CurrentTarget { get; } = PortableTarget(
        OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux", RuntimeInformation.RuntimeIdentifier, RuntimeInformation.OSArchitecture);

    internal static string PortableTarget(string system, string reported, Architecture architecture)
    {
        var usesMusl = system == "linux" && (reported.Contains("musl", StringComparison.Ordinal) || reported.StartsWith("alpine", StringComparison.Ordinal));
        return $"{system}{(usesMusl ? "-musl" : "")}-{architecture.ToString().ToLowerInvariant()}";
    }

    /// <summary>
    /// The path of the file the program starts with, relative to the output directory, or null
    /// when there is none: the same one <c>nebra run</c> starts.
    /// </summary>
    /// <param name="config">The settings of the project.</param>
    /// <param name="only">The output of the only source, if there is no more than one.</param>
    public string? FindEntry(Config config, string? only = null)
    {
        var written = Directory.EnumerateFiles(OutputDirectory, "*.lua", SearchOption.AllDirectories).ToHashSet(SourcePaths.Comparer);
        var entry = ProgramEntry.Find(config.Entry, OutputDirectory, written, only);
        return entry == null ? null : Path.GetRelativePath(OutputDirectory, entry).Replace('\\', '/');
    }

    /// <summary>
    /// Collects every Lua file <c>nebra run</c> could load: the output of the project, and what
    /// the installed packages in <paramref name="packagesDirectory"/> ship.
    /// </summary>
    /// <param name="sources">Returns the Nebra file and the source lines a file of the output was generated from.</param>
    public List<BundledFile> CollectFiles(string packagesDirectory, Func<string, (string Source, int[] Lines)?> sources)
    {
        var files = Directory.EnumerateFiles(OutputDirectory, "*.lua", SearchOption.AllDirectories).Select(path =>
        {
            var (source, lines) = sources(path) ?? ("", []);
            return new BundledFile(BundledPath(OutputRoot, OutputDirectory, path), File.ReadAllBytes(path), source, lines);
        });
        var packages = Directory.Exists(packagesDirectory)
            ? Directory.GetDirectories(packagesDirectory).SelectMany(package => InstalledPackages.EnumerateFilesSafely(package, "*.lua"))
            : [];
        return files.Concat(packages.Select(path => new BundledFile(BundledPath(PackagesRoot, packagesDirectory, path), File.ReadAllBytes(path), "", [])))
            .OrderBy(file => file.Path, StringComparer.Ordinal).ToList();
    }

    private static string BundledPath(string root, string directory, string path) => $"{root}/{Path.GetRelativePath(directory, path).Replace('\\', '/')}";

    /// <summary>
    /// Publishes the binary and returns its path followed by those of the native libraries it
    /// needs next to it, which only a binary compiled to native code has. Returns null when the
    /// .NET SDK reported a failure.
    /// </summary>
    public async Task<IReadOnlyList<string>?> PublishAsync(BinaryOptions options, string runtimeLibrary, string entry, List<BundledFile> files)
    {
        await using (var stream = File.Create(Path.Combine(workingDirectory, "bundle")))
            new NebraBundle(options.Name, $"{OutputRoot}/{entry.Replace('\\', '/')}", [OutputRoot, PackagesRoot], files, options.Package, options.LuaVersion).Save(stream);
        await File.WriteAllTextAsync(Path.Combine(workingDirectory, "Launcher.csproj"), Project(options, runtimeLibrary));
        await File.WriteAllTextAsync(Path.Combine(workingDirectory, "Program.cs"), """
            using var bundle = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("bundle")!;
            return Nebra.Runtime.NebraBundle.Load(bundle).Run(args, System.Console.Error);
            """);

        var published = Path.Combine(workingDirectory, "publish");
        var start = new ProcessStartInfo("dotnet", ["publish", "Launcher.csproj", "-c", "Release", "-r", options.Target, "-o", published, "--nologo", "-v", "quiet"])
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            Environment = { ["MSBUILDDISABLENODEREUSE"] = "1" },
        };
        using var process = Process.Start(start);
        if (process == null) return null;
        var isInterrupted = false;
        using var termination = new TerminationHandler(() =>
        {
            isInterrupted = true;
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Interrupted?.Invoke();
        });
        await process.WaitForExitAsync();
        if (isInterrupted) await Task.Delay(TimeSpan.FromSeconds(3));

        var binary = Path.Combine(published, options.FileName);
        if (process.ExitCode != 0 || !File.Exists(binary)) return null;

        return [binary, .. Directory.EnumerateFiles(published).Where(file => Path.GetExtension(file) is ".so" or ".dylib" or ".dll")];
    }

    private static string Project(BinaryOptions options, string runtimeLibrary)
    {
        var kind = options.IsAheadOfTime
            ? "<PublishAot>true</PublishAot>"
            : "<PublishSingleFile>true</PublishSingleFile><IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>";
        return $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <AssemblyName>{options.Name}</AssemblyName>
                <RuntimeIdentifier>{options.Target}</RuntimeIdentifier>
                <SelfContained>true</SelfContained>
                <InvariantGlobalization>true</InvariantGlobalization>
                <NuGetAudit>false</NuGetAudit>
                <JsonSerializerIsReflectionEnabledByDefault>true</JsonSerializerIsReflectionEnabledByDefault>
                <EnableDefaultItems>false</EnableDefaultItems>
                {kind}
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="Program.cs" />
                <EmbeddedResource Include="bundle" LogicalName="bundle" />
                <Reference Include="Nebra.Runtime"><HintPath>{SecurityElement.Escape(runtimeLibrary)}</HintPath></Reference>
                <PackageReference Include="KeraLua" Version="1.4.9" />
                <TrimmerRootAssembly Include="Nebra.Runtime" />
              </ItemGroup>
            </Project>
            """;
    }
}
