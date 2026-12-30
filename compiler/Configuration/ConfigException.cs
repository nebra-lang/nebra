namespace Nebra.Configuration;

/// <summary>A configuration file that cannot be used, named by <see cref="File"/>.</summary>
public sealed class ConfigException(string file, string message) : Exception(message)
{
    public string File { get; } = file;
}
