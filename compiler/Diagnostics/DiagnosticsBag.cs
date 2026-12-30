using System.Collections.Concurrent;

namespace Nebra.Diagnostics;

/// <summary>
/// The diagnostics bag is a collection of diagnostics that can be used to report errors, warnings, and informational messages during the compilation process.
/// It allows the compiler to collect diagnostics from various stages of the compilation process and report them to the user in a consistent manner.
/// </summary>
public sealed class DiagnosticsBag
{
    internal static IDictionary<DiagnosticCode, DiagnosticData> DiagnosticToData { get; } =
        new ConcurrentDictionary<DiagnosticCode, DiagnosticData>();

    static DiagnosticsBag()
    {
        var codeType = typeof(DiagnosticCode);
        var fields = codeType.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        foreach (var field in fields)
        {
            var code = (DiagnosticCode)field.GetValue(null)!;
            if (field.GetCustomAttributes(typeof(CategoryAttribute), false).FirstOrDefault() is not CategoryAttribute
                    categoryAttribute ||
                field.GetCustomAttributes(typeof(LevelAttribute), false).FirstOrDefault() is not LevelAttribute
                    levelAttribute ||
                field.GetCustomAttributes(typeof(FormatAttribute), false).FirstOrDefault() is not FormatAttribute
                    messageAttribute)
            {
                throw new InvalidOperationException($"Diagnostic code {code} is missing required attributes.");
            }

            var helpAttribute = field.GetCustomAttributes(typeof(HelpAttribute), false).FirstOrDefault() as HelpAttribute;
            DiagnosticToData[code] = new DiagnosticData(code, categoryAttribute.Category, levelAttribute.Level, messageAttribute.Format, helpAttribute?.Help);
        }
    }
    
    private readonly ConcurrentQueue<Diagnostic> _diagnostics = [];

    /// <summary>What is reported already, since several passes may come across the same mistake.</summary>
    private readonly ConcurrentDictionary<(DiagnosticCode Code, string? File, int Line, int Column, string Message), Diagnostic> _reported = new();

    /// <summary>Tells which diagnostics are not taken in, because nobody who builds the project can do anything about them.</summary>
    internal Func<Diagnostic, bool>? IsLeftOut { get; set; }

    private readonly int[] _counts = new int[Enum.GetValues<DiagnosticLevel>().Length];

    /// <summary>
    /// Gets the diagnostics in the bag in the order of the source: by file, then by position. The
    /// first error of a file is often the cause of the ones after it.
    /// </summary>
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics
        .OrderBy(diagnostic => diagnostic.Span.File, StringComparer.Ordinal)
        .ThenBy(diagnostic => diagnostic.Span.StartLn)
        .ThenBy(diagnostic => diagnostic.Span.StartCol)
        .ToList();

    /// <summary>
    /// Gets a value indicating whether the bag contains any diagnostics with a level of <see cref="DiagnosticLevel.Error"/>.
    /// This is used to determine whether the compilation process should be aborted due to errors.
    /// </summary>
    public bool HasErrors => ErrorCount > 0;

    /// <summary>
    /// Gets the number of diagnostics in the bag with a level of <see cref="DiagnosticLevel.Error"/>.
    /// </summary>
    public int ErrorCount => _counts[(int)DiagnosticLevel.Error];

    /// <summary>The number of diagnostics in the bag.</summary>
    public int Count => _diagnostics.Count;

    /// <summary>Takes back every diagnostic reported since the bag had <paramref name="count"/> of them.</summary>
    public void TakeBack(int count)
    {
        if (_diagnostics.Count <= count) return;

        var reported = _diagnostics.ToList();
        _diagnostics.Clear();
        foreach (var diagnostic in reported.Take(count)) _diagnostics.Enqueue(diagnostic);
        foreach (var diagnostic in reported.Skip(count))
        {
            _reported.TryRemove(KeyOf(diagnostic), out _);
            Interlocked.Decrement(ref _counts[(int)diagnostic.Level]);
        }
    }

    /// <summary>
    /// Reports a diagnostic to the bag. This is used to add a diagnostic to the bag, which can then be retrieved later using the <see cref="Diagnostics"/> property.
    /// </summary>
    public void Report(TextSpan span, DiagnosticCode code, params object[] args)
        => ReportCore(span, code, null, null, args);

    /// <summary>
    /// Reports a diagnostic with an instance-specific <paramref name="help"/> line (and optional
    /// <paramref name="notes"/>) that override the code's static <c>[Help]</c>. Used where the
    /// guidance depends on the situation, e.g. translated parser errors.
    /// </summary>
    public void ReportWithHelp(TextSpan span, DiagnosticCode code, string? help, IReadOnlyList<string>? notes, params object[] args)
        => ReportCore(span, code, help, notes, args);

    /// <summary>Adds every diagnostic of <paramref name="other"/> in the order they were reported.</summary>
    public void AddRange(DiagnosticsBag other)
    {
        foreach (var diagnostic in other._diagnostics) Add(diagnostic);
    }

    private void ReportCore(TextSpan span, DiagnosticCode code, string? helpOverride, IReadOnlyList<string>? notes, object[] args)
    {
        if (!DiagnosticToData.TryGetValue(code, out var data))
        {
            throw new InvalidOperationException($"Diagnostic code {code} is not registered in the diagnostics bag.");
        }

        var message = string.Format(data.Format, args);
        var help = helpOverride ?? (data.Help != null ? string.Format(data.Help, args) : null);
        Add(new Diagnostic(data.Level, data.Category, code, message, span, help, notes));
    }

    /// <summary>Adds a diagnostic another bag collected.</summary>
    public void Add(Diagnostic diagnostic)
    {
        if (IsLeftOut?.Invoke(diagnostic) == true) return;

        if (!_reported.TryAdd(KeyOf(diagnostic), diagnostic)) return;

        _diagnostics.Enqueue(diagnostic);
        Interlocked.Increment(ref _counts[(int)diagnostic.Level]);
    }

    private static (DiagnosticCode Code, string? File, int Line, int Column, string Message) KeyOf(Diagnostic diagnostic) =>
        (diagnostic.Code, diagnostic.Span.File, diagnostic.Span.StartLn, diagnostic.Span.StartCol, diagnostic.Message);
}