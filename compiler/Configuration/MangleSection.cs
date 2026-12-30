namespace Nebra.Configuration;

public sealed class MangleSection
{
    public bool Enabled { get; set; } = false;

    public bool MangleLocals { get; set; } = true;

    public bool MangleParams { get; set; } = true;

    public bool MangleTopLevel { get; set; } = false;

    public bool KeepFunctionNames { get; set; } = true;
}
