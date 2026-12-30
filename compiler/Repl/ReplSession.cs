using System.Text.RegularExpressions;
using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Nebra.Runtime;
using Nebra.Syntax;

namespace Nebra.Repl;

/// <summary>What an input of the REPL gave.</summary>
/// <param name="Values">The text of the values to show, empty when there is nothing to show.</param>
/// <param name="Errors">The errors that kept the input from running to its end, ready to print.</param>
internal sealed record ReplResult(IReadOnlyList<string> Values, IReadOnlyList<string> Errors)
{
    public static readonly ReplResult Nothing = new([], []);
}

/// <summary>
/// The state of a REPL: a Lua state every input runs in, and the declarations of the inputs so far.
/// Each input is compiled as a module of its own. Its classes, enums, interfaces and extensions are
/// exported, and a later input that names one imports it, so the compiler knows its type and the
/// running program keeps one and the same class.
/// </summary>
internal sealed partial class ReplSession : IDisposable
{
    /// <summary>
    /// An input that declared something later inputs can use.
    /// </summary>
    /// <param name="Text">The source as it is compiled.</param>
    /// <param name="Imports">The inputs it imports names from itself.</param>
    /// <param name="Label">How errors name it.</param>
    /// <param name="Globals">The names in it that were globals with a value when it was compiled.</param>
    private sealed record DeclaringInput(string Path, string Text, IReadOnlyList<NameImport> Imports, string Label, IReadOnlySet<string> Globals)
    {
        public bool HasExtensions { get; init; }
    }

    private sealed record NameImport(string Path, IReadOnlyList<string> Names);

    /// <summary>A <c>declare</c> of an input, which every later one sees.</summary>
    /// <param name="Uses">The names of the session in it, such as the class a variable is declared with.</param>
    private sealed record SessionDeclaration(string Text, IReadOnlyList<string> Uses);

    private sealed record CompiledInput(NebraCompiler Compiler, PreparsedFile? File, DeclaringInput Input, bool Succeeded);

    private readonly Config _config;
    private readonly string _directory;
    private readonly string _declarationsPath;
    private readonly Action<string> _reportModuleError;
    private OrderedDictionary<string, DeclaringInput> _inputs = new(StringComparer.Ordinal);
    private Dictionary<string, string> _declaredIn = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SessionDeclaration> _declarations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _requiredAs = new(StringComparer.Ordinal);
    private readonly List<string> _searchDirectories = [];
    private SourceLocations _locations = new();
    private NebraRuntime _runtime;
    private int _count;
    private int _replacedFiles;

    /// <param name="config">The configuration of the project the REPL is started in.</param>
    /// <param name="directory">The directory relative imports of typed inputs are resolved against.</param>
    /// <param name="reportModuleError">Receives the compile errors of a project module that is loaded while an input runs.</param>
    public ReplSession(Config config, string directory, Action<string>? reportModuleError = null)
    {
        _config = config;
        _directory = Path.GetFullPath(directory);
        _declarationsPath = Path.Combine(_directory, "nebra-repl.d.neb");
        _reportModuleError = reportModuleError ?? (_ => { });
        _runtime = CreateRuntime();
    }

    /// <summary>Forgets every global and declaration and starts over with a new Lua state.</summary>
    public void Reset()
    {
        _runtime.Dispose();
        _inputs.Clear();
        _declaredIn.Clear();
        _declarations.Clear();
        _requiredAs.Clear();
        _searchDirectories.Clear();
        _locations = new SourceLocations();
        _runtime = CreateRuntime();
    }

    /// <summary>Runs an input and returns the values of the expressions it consists of, if it does.</summary>
    public ReplResult Evaluate(string source)
    {
        var path = Path.Combine(_directory, $"nebra-repl-{++_count}.neb");
        var label = $"<input {_count}>";
        if (!ReplInput.IsExpression(source)) return RunStatements(source, path, label);

        var expression = Compile(ReplInput.ExpressionPrefix + source, path, label);
        if (expression.Succeeded) return Run(expression, lineOffset: 1);

        return ReplInput.IsStatements(source)
            ? RunStatements(source, path, label)
            : new ReplResult([], ErrorsOf(expression, source, lineOffset: 1));
    }

    /// <summary>
    /// Runs the file at <paramref name="path"/> in the session. What it imports is resolved
    /// against its own directory, and the classes it declares are known afterwards. When it was loaded
    /// before, it takes the place of what it declared then, unless it fails.
    /// </summary>
    public ReplResult Load(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        if (!_searchDirectories.Contains(directory)) _searchDirectories.Add(directory);

        ForgetModule(fullPath);
        var (inputs, declaredIn) = (_inputs, _declaredIn);
        SetAside(fullPath);
        var result = RunStatements(SourceEncoding.Read(fullPath), fullPath, path);
        if (result.Errors.Count > 0) (_inputs, _declaredIn) = (inputs, declaredIn);
        return result with { Values = [] };
    }

    public void Dispose() => _runtime.Dispose();

    private ReplResult RunStatements(string source, string path, string label)
    {
        var compiled = Compile(source, path, label);
        return compiled.Succeeded ? Run(compiled, lineOffset: 0) : new ReplResult([], ErrorsOf(compiled, source, lineOffset: 0));
    }

    #region Compiling

    private CompiledInput Compile(string text, string path, string label)
    {
        var overrides = new Dictionary<string, string>();
        var config = CompilerConfig(overrides);
        config.ReplMode = true;
        var compiler = new NebraCompiler { Config = config, Layout = OutputLayout.InPlace(config) };

        var file = AddSource(compiler, path, text);
        if (file == null) return new CompiledInput(compiler, null, new DeclaringInput(path, text, [], label, new HashSet<string>()), false);

        KeepReturnedCalls(file, compiler);
        var declared = DeclaredNames(file).ToHashSet(StringComparer.Ordinal);
        var names = NamesIn(text);
        var input = new DeclaringInput(path, text, ImportsFor(names, path, declared), label, names.Where(_runtime.HasGlobal).ToHashSet(StringComparer.Ordinal))
        {
            HasExtensions = file.Hir.Body.OfType<ExtendDecl>().Any(),
        };
        AddImports(file, input.Imports, compiler);
        ExportDeclarations(file, compiler);
        var declarations = DeclarationsBeside(declared);
        var declarationImports = ImportsOf(declarations.SelectMany(declaration => declaration.Uses).Distinct());
        var earlierInputs = Reachable(input, declarationImports).ToList();
        foreach (var earlier in earlierInputs) AddEarlierInput(compiler, earlier, overrides);
        config.SessionGlobals = earlierInputs.Append(input).ToDictionary(used => used.Path, used => used.Globals, StringComparer.Ordinal);

        if (declarations.Count > 0)
        {
            overrides[_declarationsPath] = string.Join('\n', declarationImports.Select(ImportText).Concat(declarations.Select(declaration => declaration.Text)));
            config.Globals.Add(_declarationsPath);
        }

        return new CompiledInput(compiler, file, input, compiler.Compile() && file.GeneratedLua != null);
    }

    /// <summary>
    /// The project's configuration for code that runs right here: in the embedded Lua 5.4, loaded
    /// with <c>require</c>, and with every name as it is written, since later inputs refer to them.
    /// </summary>
    private Config CompilerConfig(IReadOnlyDictionary<string, string> sourceOverrides)
    {
        var defaults = new CodeSection();
        var config = _config.RunHere();
        config.Target = LuaVersion.Lua54;
        config.TypesOnly = false;
        config.Minify = false;
        config.GenerateDeclarations = false;
        config.Mangle = new MangleSection();
        config.Code.ImportPath = defaults.ImportPath;
        config.Code.StripUnused = false;
        config.SourceOverrides = sourceOverrides;
        return config;
    }

    private static PreparsedFile? AddSource(NebraCompiler compiler, string path, string text)
    {
        compiler.AddSource(path, text);
        return compiler.Packages.GetValueOrDefault(path)?.Files[0];
    }

    /// <summary>
    /// Adds an input that ran before, for its types. The names it declares without a value reach
    /// it the way they reach every other input, through the declarations all of them share.
    /// </summary>
    private static void AddEarlierInput(NebraCompiler compiler, DeclaringInput input, Dictionary<string, string> overrides)
    {
        overrides[input.Path] = input.Text;
        if (AddSource(compiler, input.Path, input.Text) is not { } file) return;

        file.Hir.Body.RemoveAll(IsDeclarationOnly);
        AddImports(file, input.Imports, compiler);
        ExportDeclarations(file, compiler);
    }

    /// <summary>The inputs <paramref name="input"/> and <paramref name="shared"/> import from, directly or through others.</summary>
    private IEnumerable<DeclaringInput> Reachable(DeclaringInput input, IReadOnlyList<NameImport> shared)
    {
        var found = new Dictionary<string, DeclaringInput>(StringComparer.Ordinal);
        var pending = new Queue<DeclaringInput>([input with { Imports = [.. input.Imports, .. shared] }]);
        while (pending.TryDequeue(out var current))
        {
            foreach (var import in current.Imports)
            {
                if (import.Path == input.Path || !_inputs.TryGetValue(import.Path, out var target)) continue;
                if (found.TryAdd(import.Path, target)) pending.Enqueue(target);
            }
        }

        return found.Values;
    }

    /// <summary>
    /// The earlier inputs an input with <paramref name="used"/> needs: those declaring one of these
    /// names that it does not declare itself, and all with extensions, which are used without being named. They are in
    /// the order they ran in, since the later one of two extension members that are the same counts.
    /// </summary>
    private List<NameImport> ImportsFor(IReadOnlyList<string> used, string path, HashSet<string> declared)
    {
        var names = used
            .Where(name => _declaredIn.ContainsKey(name) && !declared.Contains(name))
            .ToLookup(name => _declaredIn[name]);

        return _inputs.Values
            .Where(input => input.Path != path && (input.HasExtensions || names.Contains(input.Path)))
            .Select(input => new NameImport(input.Path, names[input.Path].ToList()))
            .ToList();
    }

    /// <summary>
    /// The declarations of the session for an input that declares <paramref name="declared"/> itself. One is left out
    /// once a name it is written with means nothing any more, as a class a function took the place of.
    /// </summary>
    private List<SessionDeclaration> DeclarationsBeside(HashSet<string> declared)
    {
        var usable = _declarations.Where(entry => !declared.Contains(entry.Key)).ToDictionary(StringComparer.Ordinal);
        while (usable.Where(entry => !entry.Value.Uses.All(name => usable.ContainsKey(name) || _declaredIn.ContainsKey(name))).Select(entry => entry.Key).ToList() is { Count: > 0 } broken)
            broken.ForEach(name => usable.Remove(name));
        return [.. usable.Values];
    }

    /// <summary>The imports that give <paramref name="names"/> the types they have in the session.</summary>
    private List<NameImport> ImportsOf(IEnumerable<string> names) => names
        .Where(_declaredIn.ContainsKey)
        .GroupBy(name => _declaredIn[name])
        .Select(input => new NameImport(input.Key, input.ToList()))
        .ToList();

    private static string ImportText(NameImport import) =>
        $"import type {{ {string.Join(", ", import.Names)} }} from {LuaText(Path.ChangeExtension(import.Path, null))}";

    private bool IsKnown(string name) => _declaredIn.ContainsKey(name) || _declarations.ContainsKey(name);

    private static List<string> NamesIn(string text) => Identifier().Matches(text).Select(match => match.Value).Distinct().ToList();

    [GeneratedRegex("[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Identifier();

    private static void AddImports(PreparsedFile file, IReadOnlyList<NameImport> imports, NebraCompiler compiler)
    {
        var span = new TextSpan(file.Filename, 1, 1, 1, 1);
        file.Hir.Body.InsertRange(0, imports.Select(import =>
            new ImportStmt(compiler.NodeAlloc.Next(), span, ImportKind.Named, new NameRef(Path.ChangeExtension(import.Path, null), span))
            {
                Specifiers = import.Names.Select(name => new ImportSpecifier(compiler.NodeAlloc.Next(), new NameRef(name, span), null, span)).ToList(),
                IsEarlierInput = true,
            }));
    }

    private static void ExportDeclarations(PreparsedFile file, NebraCompiler compiler)
    {
        var body = file.Hir.Body;
        for (var index = 0; index < body.Count; index++)
        {
            switch (body[index])
            {
                case ExtendDecl { IsDeclare: false } extension:
                    extension.IsExported = true;
                    break;
                case ClassDecl { IsDeclare: false } or EnumDecl { IsDeclare: false } or InterfaceDecl { IsDeclare: false }:
                    var declaration = (Decl)body[index];
                    body[index] = new ExportStmt(compiler.NodeAlloc.Next(), declaration.Span, declaration);
                    break;
            }
        }
    }

    /// <summary>
    /// Turns the calls a file with declarations returns into statements. A module returns its
    /// exports only when it has no <c>return</c> of its own.
    /// </summary>
    private static void KeepReturnedCalls(PreparsedFile file, NebraCompiler compiler)
    {
        if (file.Hir.Return is not { } returned || !file.Hir.Body.Any(IsExportable)) return;

        file.Hir.Body.AddRange(returned.Values
            .Where(value => value is FunctionCallExpr or MethodCallExpr)
            .Select(value => new ExprStmt(compiler.NodeAlloc.Next(), value.Span, value)));
        file.Hir.Return = null;
    }

    private static bool IsExportable(Stmt statement) => statement is ExportStmt
        or ExtendDecl { IsDeclare: false } or ClassDecl { IsDeclare: false } or EnumDecl { IsDeclare: false } or InterfaceDecl { IsDeclare: false };

    private static bool IsDeclarationOnly(Stmt statement) => statement is DeclareFunctionDecl or DeclareVariableDecl or DeclareModuleDecl
        or ExtendDecl { IsDeclare: true } or ClassDecl { IsDeclare: true } or EnumDecl { IsDeclare: true } or InterfaceDecl { IsDeclare: true };

    /// <summary>Every name the top level of <paramref name="file"/> gives a meaning to.</summary>
    private static IEnumerable<string> DeclaredNames(PreparsedFile file) => file.Hir.Body.SelectMany(NamesOf);

    private static IEnumerable<string> NamesOf(Stmt statement) => statement switch
    {
        ExportStmt export => NamesOf(export.Declaration),
        LocalDecl local => local.Variables.Select(variable => variable.Name.Name),
        LocalFunctionDecl function => [function.Name.Name],
        FunctionDecl { NamePath: [var name], MethodName: null } => [name.Name],
        ClassDecl declaration => [declaration.Name.Name],
        EnumDecl enumeration => [enumeration.Name.Name],
        InterfaceDecl declaration => [declaration.Name.Name],
        DeclareVariableDecl variable => [variable.Name.Name],
        DeclareFunctionDecl { NamePath: [var name], MethodName: null } => [name.Name],
        DeclareModuleDecl module => [module.ModuleName.Name],
        ImportStmt { Alias: { } alias } => [alias.Name],
        ImportStmt import => import.Specifiers.Select(specifier => (specifier.Alias ?? specifier.Name).Name),
        _ => [],
    };

    #endregion

    #region Running

    private ReplResult Run(CompiledInput compiled, int lineOffset)
    {
        var (file, input) = (compiled.File!, compiled.Input);
        var chunk = ChunkName(input.Path);
        _locations.Add(chunk, input.Label, WithOffset(file.GeneratedLineSources ?? [], lineOffset));

        var isModule = file.Hir.Return == null;
        var evaluation = _runtime.Evaluate(file.GeneratedLua!, "@" + chunk, isModule ? input.Path : null);
        _runtime.FinishOutput();
        if (evaluation.Error != null) return new ReplResult([], ["error: " + _locations.Translate(evaluation.Error)]);

        Remember(file, input);
        return isModule || evaluation.IsNil ? ReplResult.Nothing : new ReplResult(evaluation.Values, []);
    }

    private static int[] WithOffset(int[] lines, int offset) => lines.Select(line => line == 0 ? 0 : Math.Max(1, line - offset)).ToArray();

    /// <summary>
    /// Makes what an input declared known to the following ones, both to the compiler and, as
    /// globals, to functions that were defined before it.
    /// </summary>
    private void Remember(PreparsedFile file, DeclaringInput input)
    {
        foreach (var name in _declaredIn.Where(entry => entry.Value == input.Path).Select(entry => entry.Key).ToList())
            _declaredIn.Remove(name);

        var declaredHere = new HashSet<string>(StringComparer.Ordinal);
        Stmt? previous = null;
        foreach (var statement in file.Hir.Body)
        {
            foreach (var name in NamesOf(statement))
            {
                if (IsExportable(statement) && statement is not ExportStmt { Declaration: FunctionDecl or LocalFunctionDecl or LocalDecl })
                    _declaredIn[name] = input.Path;
                else if (statement is FunctionDecl or ExportStmt || IsDeclarationOnly(statement))
                    _declaredIn.Remove(name);

                if (IsDeclarationOnly(statement))
                {
                    var text = TextOf(statement, previous, input.Text);
                    _declarations[name] = new SessionDeclaration(declaredHere.Add(name) ? text : _declarations[name].Text + text, []);
                }
                else if (statement is not (LocalDecl or LocalFunctionDecl or ImportStmt)) _declarations.Remove(name);
            }

            previous = statement;
        }

        foreach (var name in declaredHere.Where(_declarations.ContainsKey))
            _declarations[name] = _declarations[name] with { Uses = NamesIn(_declarations[name].Text).Where(IsKnown).ToList() };

        if (!file.Hir.Body.Any(IsExportable)) return;

        _inputs.Remove(input.Path);
        _inputs.Add(input.Path, input);
        _runtime.Evaluate($$"""
            local exports = package.loaded[{{LuaText(input.Path)}}]
            if type(exports) == "table" then
                for name, value in pairs(exports) do rawset(_G, name, value) end
            end
            """, "=globals");
    }

    /// <summary>
    /// Keeps what the file at <paramref name="path"/> declared when it was loaded before under a path of its own, for
    /// the inputs that use it. Later inputs do not see it any more.
    /// </summary>
    private void SetAside(string path)
    {
        if (!_inputs.ContainsKey(path)) return;

        var aside = Path.Combine(Path.GetDirectoryName(path)!, $"nebra-repl-{Path.GetFileNameWithoutExtension(path)}-{++_replacedFiles}.neb");
        _declaredIn = new Dictionary<string, string>(_declaredIn.Where(entry => entry.Value != path), StringComparer.Ordinal);
        _inputs = new OrderedDictionary<string, DeclaringInput>(_inputs.Values.Select(Moved).Select(input => KeyValuePair.Create(input.Path, input)), StringComparer.Ordinal);

        DeclaringInput Moved(DeclaringInput input)
        {
            var imports = input.Imports.Select(import => import.Path == path ? import with { Path = aside } : import).ToList();
            return input.Path == path
                ? input with { Path = aside, Imports = imports, HasExtensions = false }
                : input with { Imports = imports };
        }
    }

    /// <summary>
    /// The text of a statement, from the end of the one before it, so the <c>declare</c> and the
    /// annotations in front of a declaration are part of it.
    /// </summary>
    private static string TextOf(Stmt statement, Stmt? previous, string source)
    {
        var lines = source.Split('\n');
        var end = Offset(lines, statement.Span.EndLn, statement.Span.EndCol);
        var start = previous == null ? 0 : Offset(lines, previous.Span.EndLn, previous.Span.EndCol);
        return source[start..end];
    }

    private static int Offset(string[] lines, int line, int column) => lines.Take(line - 1).Sum(text => text.Length + 1) + column - 1;

    private static string LuaText(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";

    #endregion

    #region Modules

    private NebraRuntime CreateRuntime()
    {
        var runtime = new NebraRuntime();
        var packages = Path.Combine(_config.ProjectRoot, "nebra_modules");
        if (Directory.Exists(packages)) runtime.AddPackagePath(packages);
        runtime.AddModuleLoader(FindModule);
        return runtime;
    }

    /// <summary>
    /// Finds the module <c>require</c> asks for among the inputs, then among the sources of the
    /// project, which are compiled when they are first needed. Anything else is left to the
    /// search in <c>package.path</c>, where the installed packages are.
    /// </summary>
    private LuaModule? FindModule(string name)
    {
        if (SourceOf(name) is not { } path) return null;

        if (!_requiredAs.TryGetValue(path, out var names)) _requiredAs[path] = names = [];
        names.Add(name);

        return _inputs.ContainsKey(path)
            ? new LuaModule($"return package.loaded[{LuaText(path)}]", "=input")
            : CompileModule(path);
    }

    private string? SourceOf(string name)
    {
        string[] directories = [_directory, .._searchDirectories, Path.Combine(_config.ProjectRoot, _config.Source)];
        string[] spellings = name.Contains('/') ? [name] : [name, name.Replace('.', '/')];
        return directories
            .SelectMany(directory => spellings.Select(spelling => Path.GetFullPath(Path.Combine(directory, spelling))))
            .SelectMany(path => new[] { path + ".neb", Path.Combine(path, "init.neb") })
            .FirstOrDefault(path => _inputs.ContainsKey(path) || File.Exists(path));
    }

    private LuaModule CompileModule(string path)
    {
        var config = CompilerConfig(new Dictionary<string, string>());
        var compiler = new NebraCompiler { Config = config, Layout = OutputLayout.InPlace(config) };
        compiler.AddSource(path);
        var succeeded = compiler.Compile();
        var chunk = ChunkName(path);
        if (!succeeded || compiler.Packages.GetValueOrDefault(path)?.Files[0] is not { GeneratedLua: { } lua } file)
        {
            foreach (var error in Errors(compiler)) _reportModuleError(DiagnosticRenderer.Render(error));
            return new LuaModule($"error({LuaText(Path.GetRelativePath(_directory, path) + " has errors")}, 0)", "@" + chunk);
        }

        _locations.Add(chunk, Path.GetRelativePath(_directory, path), file.GeneratedLineSources ?? []);
        return new LuaModule(lua, "@" + chunk);
    }

    /// <summary>Lets the next <c>require</c> of the file at <paramref name="path"/> load it again.</summary>
    private void ForgetModule(string path)
    {
        if (!_requiredAs.Remove(path, out var names)) return;

        foreach (var name in names) _runtime.Evaluate($"package.loaded[{LuaText(name)}] = nil", "=reload");
    }

    #endregion

    #region Errors

    /// <summary>The name a runtime error gives the code of the file at <paramref name="path"/>, until it is translated.</summary>
    private string ChunkName(string path) => Path.ChangeExtension(Path.GetRelativePath(_directory, path), ".lua");

    private static IEnumerable<Diagnostic> Errors(NebraCompiler compiler) =>
        compiler.Diagnostics.Diagnostics.Where(diagnostic => diagnostic.Level == DiagnosticLevel.Error);

    private List<string> ErrorsOf(CompiledInput compiled, string source, int lineOffset)
    {
        var errors = Errors(compiled.Compiler).Select(error => Rendered(error, compiled.Input, source, lineOffset)).Distinct().ToList();
        return errors.Count > 0 ? errors : ["error: the input could not be compiled"];
    }

    private string Rendered(Diagnostic error, DeclaringInput input, string source, int lineOffset)
    {
        if (error.Span.File == input.Path || error.Span.File == null)
            return DiagnosticRenderer.Render(At(error, input.Label, lineOffset), source);

        return _inputs.TryGetValue(error.Span.File, out var earlier)
            ? DiagnosticRenderer.Render(At(error, earlier.Label, 0), earlier.Text)
            : DiagnosticRenderer.Render(error);
    }

    private static Diagnostic At(Diagnostic error, string label, int lineOffset)
    {
        var span = new TextSpan(label, Math.Max(1, error.Span.StartLn - lineOffset), error.Span.StartCol,
            Math.Max(1, error.Span.EndLn - lineOffset), error.Span.EndCol);
        return new Diagnostic(error.Level, error.Category, error.Code, error.Message, span, error.Help, error.Notes);
    }

    #endregion
}
