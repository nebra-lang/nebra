namespace Nebra.Configuration;

/// <summary>
/// What reading the configuration of a project gave.
/// </summary>
/// <param name="Config">The configuration, or <c>null</c> when one of the files cannot be used.</param>
/// <param name="Problems">What is wrong in the files, warnings included.</param>
/// <param name="Files">The files it was read from: the <c>nebra.toml</c> and those it extends.</param>
internal sealed record LoadedConfig(Config? Config, IReadOnlyList<ConfigProblem> Problems, IReadOnlyCollection<string> Files);
