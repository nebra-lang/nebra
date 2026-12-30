namespace Nebra.Diagnostics;

/// <summary>The codes of diagnostics as the command line and the language server show them, such as <c>E2001</c>.</summary>
public static class DiagnosticCodes
{
    private static readonly Dictionary<string, DiagnosticCode> ByText = Enum.GetValues<DiagnosticCode>().ToDictionary(Text, StringComparer.Ordinal);

    /// <summary>The text shown for <paramref name="code"/>.</summary>
    public static string Text(DiagnosticCode code) => $"E{(ushort)(int)code:X4}";

    /// <summary>The code shown as <paramref name="text"/>, or null when there is none.</summary>
    public static DiagnosticCode? Parse(string? text) => text != null && ByText.TryGetValue(text, out var code) ? code : null;
}
