namespace Nebra;

/// <summary>
/// The arguments of a command that takes a fixed set of flags. Anything else that looks like a
/// flag is an error, so that a typing mistake does not go unnoticed.
/// </summary>
internal sealed class CommandArguments
{
    private readonly HashSet<string> _switches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _options = new(StringComparer.Ordinal);
    private readonly List<string> _positional = [];

    /// <summary>The arguments that are no flags.</summary>
    public IReadOnlyList<string> Positional => _positional;

    public bool Has(string name) => _switches.Contains(name);

    public string? Value(string name) => _options.GetValueOrDefault(name);

    /// <summary>
    /// Reads <paramref name="arguments"/> with the flags <paramref name="syntax"/> allows. What is
    /// wrong with them is reported with <see cref="CommandSyntax.Usage"/>, and the result is <c>null</c> then.
    /// </summary>
    public static CommandArguments? Read(string[] arguments, CommandSyntax syntax)
    {
        var parsed = new CommandArguments();
        var error = parsed.Read(syntax, arguments);
        if (error == null) return parsed;

        Console.Error.WriteLine($"error: {error}");
        Console.Error.WriteLine($"Usage: {syntax.Usage}");
        return null;
    }

    private string? Read(CommandSyntax syntax, string[] arguments)
    {
        for (var i = 0; i < arguments.Length; i++)
        {
            var argument = arguments[i];
            var name = argument.Split('=', 2)[0];

            if (!argument.StartsWith('-'))
            {
                if (_positional.Count == syntax.MostPositional) return $"unexpected argument '{argument}'.";
                _positional.Add(argument);
            }
            else if (syntax.Switches.Contains(argument))
            {
                _switches.Add(argument);
            }
            else if (syntax.Options.Contains(argument))
            {
                if (i + 1 == arguments.Length || arguments[i + 1].StartsWith("--")) return $"{argument} needs a value.";
                _options[argument] = arguments[++i];
            }
            else if (name != argument && syntax.SwitchesWithList.Contains(name))
            {
                var list = argument[(name.Length + 1)..];
                if (list.All(character => character is ',' or ' ')) return $"{name}= needs a value, or leave out the '='.";
                _options[name] = list;
            }
            else
            {
                return $"unknown flag '{argument}'.";
            }
        }

        return _positional.Count < syntax.LeastPositional ? "not enough arguments." : null;
    }
}

/// <summary>The arguments a command takes.</summary>
internal sealed record CommandSyntax(string Usage)
{
    /// <summary>Flags that stand alone.</summary>
    public string[] Switches { get; init; } = [];

    /// <summary>Flags that are followed by a value.</summary>
    public string[] Options { get; init; } = [];

    /// <summary>Those of <see cref="Switches"/> that can also be written with a list, <c>--flag=one,two</c>.</summary>
    public string[] SwitchesWithList { get; init; } = [];

    public int LeastPositional { get; init; }

    public int MostPositional { get; init; }
}
