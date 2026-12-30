namespace Nebra;

/// <summary>A command as the help describes it.</summary>
/// <param name="Name">The word that calls it.</param>
/// <param name="Arguments">What follows the name, or an empty text for a command that takes nothing.</param>
/// <param name="Summary">What it does, in one line.</param>
/// <param name="Flags">Its flags and what they do.</param>
internal sealed record CommandDescription(string Name, string Arguments, string Summary, params (string Flag, string Effect)[] Flags);

/// <summary>The texts of <c>nebra help</c> and <c>nebra &lt;command&gt; --help</c>.</summary>
internal static class CommandHelp
{
    private const string Documentation = "https://nebra-lang.github.io/docs/toolchain/cli";

    private static readonly CommandDescription[] Commands =
    [
        new("init", "", "Create a new Nebra project in the current directory"),
        new("create", "<spec> [dir]", "Create a project from a template: a git repository, a setup script or a directory",
            ("--skip-setup", "Copy the template without running its setup script"),
            ("--offline", "Use only what is cached"),
            ("--no-cache", "Read the registry again")),
        new("build", "[files...]", "Compile the project, or the given .neb files, to Lua",
            ("--no-clean", "Keep the output of earlier builds that is not written again")),
        new("watch", "", "Compile the project whenever a .neb file or nebra.toml changes",
            ("--debounce <ms>", "Wait this long after a change (default 300)")),
        new("run", "[files...] [arguments...]", "Compile and run the project, or the given .neb files, with Lua 5.4. What follows them, or a --, is for the program"),
        new("test", "[files...] [filter]", "Run the tests whose name contains the filter, or all of them, of the project or the given .neb files",
            ("-q, --quiet", "Print only the summary and what failed")),
        new("repl", "", "Start an interactive session (:quit or Ctrl+D ends it)"),
        new("compile", "", "Bundle the project into a standalone binary",
            ("--out <path>", "Where to write the binary"),
            ("--name <name>", "Name of the program (default: the one in nebra.toml)"),
            ("--target <rid>", "Platform to build for, such as linux-x64, osx-arm64 or win-x64"),
            ("--aot", "Compile to native code (experimental)"),
            ("--keep-build", "Keep the temporary directory")),
        new("docs", "", "Generate the documentation of the project as Markdown and HTML",
            ("--out <dir>", "Where to write it (default docs)"),
            ("--no-html", "Write only Markdown"),
            ("--no-md", "Write only HTML")),
        new("install", "", "Install the dependencies in nebra.toml into nebra_modules/",
            ("--frozen", "Install exactly what nebra.lock names"),
            ("--offline", "Use only what is cached"),
            ("--no-dev, --production", "Leave out [dev_dependencies]"),
            ("--no-cache", "Read the registry again"),
            ("--allow-scripts[=names]", "Let all packages, or the named ones, run their install scripts")),
        new("add", "<spec>", "Add a dependency, such as @scope/name or github:owner/repo@v1, and install it",
            ("--dev", "Add it to [dev_dependencies]"),
            ("--peer", "Add it to [peer_dependencies]"),
            ("--no-cache", "Read the registry again"),
            ("--allow-scripts[=names]", "Let all packages, or the named ones, run their install scripts")),
        new("remove", "<name>", "Remove a dependency"),
        new("pm", "prune [spec] | update [names...] | refresh-registry", "Clear the package cache, update dependencies, or fetch the registry index"),
        new("publish", "", "Publish the project to the package registry as @scope/name",
            ("--scope <scope>", "The scope (default: your GitHub account)"),
            ("--description <text>", "What the registry shows with the package")),
        new("unpublish", "[package]", "Remove a package, by default the current project, from the registry",
            ("--scope <scope>", "The scope of the current project")),
        new("scope", "add-owner|remove-owner <scope> <user>", "Let another GitHub account publish to a scope, or take that right away"),
        new("login", "", "Log in to GitHub to publish packages"),
        new("logout", "", "Forget the GitHub login"),
        new("whoami", "", "Show the GitHub account you are logged in as"),
        new("lps", "", "Start the language server on stdin and stdout"),
        new("migrate", "[dir]", "Convert a project of the old lux toolchain to Nebra",
            ("-n, --dry-run", "Report what would change without writing anything"),
            ("--no-backup", "Skip the copy in .nebra-migrate-backup/")),
        new("use", "[path]", "Hand every call to another build (nebra, nebra.dll or its directory), or show which one"),
        new("unuse", "", "Go back to the installed version"),
        new("check", "", "Check whether a newer release is available"),
        new("upgrade", "", "Download and install the latest release",
            ("-f, --force", "Install it even when it is not newer")),
        new("version", "", "Print the version"),
        new("help", "[command]", "Show this overview, or the help of a command"),
    ];

    /// <summary>
    /// Commands that take nothing. The language server is not among them, as editors pass flags of
    /// their own to it, which it ignores.
    /// </summary>
    private static readonly HashSet<string> WithoutArguments = ["init", "login", "logout", "whoami", "unuse", "check", "version", "repl"];

    /// <summary>
    /// Answers a call that asks for help, gives arguments to a command that takes none or gives an
    /// empty one, and returns its exit code; <c>null</c> when the command is to be run.
    /// </summary>
    public static int? TryAnswer(string command, string[] arguments)
    {
        if (command is "help" or "--help" or "-h")
        {
            if (arguments.Length > 1) return Report($"unexpected argument '{arguments[1]}'. Usage: nebra help [command]");
            if (arguments.Length == 0 || arguments[0] is "--help" or "-h") return PrintOverview();
            if (Find(arguments[0]) is { } topic) return Print(topic);

            Console.Error.WriteLine($"Unknown command: {arguments[0]}");
            Console.Error.WriteLine("Run 'nebra help' for available commands.");
            return 1;
        }

        if (Find(command) is not { } description) return null;
        if (AsksForHelp(command, arguments)) return Print(description);
        if (arguments.Length > 0 && WithoutArguments.Contains(command)) return Report($"'nebra {command}' takes no arguments, but got '{arguments[0]}'.");

        var empty = EmptyArgument(command, arguments);
        if (empty < 0) return null;

        var place = empty > 0 ? $" after '{arguments[empty - 1]}'" : "";
        return Report($"'nebra {command}' got an empty argument{place}. Run 'nebra {command} --help' for what it takes.");
    }

    private static int Report(string error)
    {
        Console.Error.WriteLine($"error: {error}");
        return 1;
    }

    /// <summary>
    /// Whether the arguments ask what the command does. Those of <c>nebra run</c> may be for the
    /// program, except for the first one.
    /// </summary>
    private static bool AsksForHelp(string command, string[] arguments)
    {
        var own = command == "run" ? arguments.Take(1) : arguments.TakeWhile(argument => argument != "--");
        return own.Any(argument => argument is "--help" or "-h");
    }

    /// <summary>
    /// The position of an argument with nothing in it, as a variable of a script that was never set
    /// gives one, or -1. A program may have a use for one, so of <c>nebra run</c> only the first
    /// argument counts, and the filter of <c>nebra test</c> may be a space.
    /// </summary>
    private static int EmptyArgument(string command, string[] arguments) => command switch
    {
        "lps" => -1,
        "run" => arguments.Length > 0 && string.IsNullOrWhiteSpace(arguments[0]) ? 0 : -1,
        "test" => Array.IndexOf(arguments, ""),
        _ => Array.FindIndex(arguments, string.IsNullOrWhiteSpace),
    };

    private static CommandDescription? Find(string name)
    {
        var command = name.ToLowerInvariant() switch
        {
            "rm" => "remove",
            "registry" => "pm",
            var other => other,
        };
        return Commands.FirstOrDefault(description => description.Name == command);
    }

    private static int PrintOverview()
    {
        Console.WriteLine("Usage: nebra <command> [args]");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        PrintColumns(Commands.Select(command => (command.Name, command.Summary)));
        Console.WriteLine();
        Console.WriteLine("Run 'nebra <command> --help' for the arguments and flags of a command.");
        Console.WriteLine($"Documentation: {Documentation}");
        return 0;
    }

    private static int Print(CommandDescription command)
    {
        var flags = command.Flags.Length > 0 ? "[flags]" : "";
        Console.WriteLine("Usage: " + string.Join(' ', new[] { "nebra", command.Name, flags, command.Arguments }.Where(part => part.Length > 0)));
        Console.WriteLine();
        Console.WriteLine(command.Summary + ".");
        if (command.Flags.Length == 0) return 0;

        Console.WriteLine();
        Console.WriteLine("Flags:");
        PrintColumns(command.Flags);
        return 0;
    }

    private static void PrintColumns(IEnumerable<(string Left, string Right)> rows)
    {
        var lines = rows.ToList();
        var width = lines.Max(line => line.Left.Length);
        foreach (var (left, right) in lines) Console.WriteLine($"  {left.PadRight(width)}  {right}");
    }
}
