using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using NebraSymbolKind = Nebra.IR.SymbolKind;
using NebraType = Nebra.IR.Type;

namespace Nebra.LPS.Handlers;

public sealed class CompletionHandler(NebraWorkspace workspace) : CompletionHandlerBase
{
    private static readonly string[] Keywords =
    [
        "and", "break", "do", "else", "elseif", "end", "enum", "false", "for",
        "function", "goto", "if", "in", "local", "nil", "not", "or",
        "repeat", "return", "then", "true", "until", "while",
        "as", "async", "await", "case", "class", "constructor", "declare", "export", "extends", "from",
        "abstract", "contract", "implements", "import", "interface", "match", "meta", "module", "mut", "new", "override",
        "protected", "sealed", "static", "super", "when", "typeof", "instanceof", "keyof",
        "defer", "guard", "continue", "try", "catch", "finally"
    ];

    /// <summary>The keywords an expression can use, offered between the braces of an interpolated string.</summary>
    private static readonly string[] ExpressionKeywords =
    [
        "and", "or", "not", "nil", "true", "false", "function", "new", "await", "typeof", "instanceof", "match", "as", "super"
    ];

    private static readonly string[] PrimitiveTypes =
        ["string", "number", "boolean", "any", "void", "nil", "never", "function", "thread", "userdata"];

    public override async Task<CompletionList> Handle(CompletionParams request, CancellationToken ct)
    {
        var uri = request.TextDocument.Uri.ToString();
        var result = await workspace.GetResultAsync(uri, ct);
        if (result == null) return new CompletionList(Keywords.Select(KeywordItem));

        var code = CodeAtCursor.Read(result.SourceText, SourceText.Offset(result.SourceText, request.Position.Line + 1, request.Position.Character + 1));
        if (code.Place == CursorPlace.Comment) return new CompletionList();

        if (ItemsOfSpecialPlace(result, request.Position) is { } special) return new CompletionList(special);

        if (code.Place == CursorPlace.Code && (code.IsAfterDot || code.IsAfterColon && !code.IsAnnotation))
        {
            return new CompletionList(WithCallParentheses(await MemberItemsAsync(uri, code, ct), result.SourceText, code));
        }

        var lineText = LineText(result, request.Position.Line);
        var typePosition = TypePositionAtCursor.Find(lineText, request.Position.Character);
        if (typePosition != null) return new CompletionList(TypeItems(result, typePosition, lineText, request.Position));

        return new CompletionList(await ValueItemsAsync(uri, result, code, lineText, request.Position, ct));
    }

    /// <summary>
    /// The items of the places that have their own: the ids of declarations, the table of an
    /// annotation file, annotations and imports. Null everywhere else.
    /// </summary>
    private List<CompletionItem>? ItemsOfSpecialPlace(AnalysisResult result, Position position)
    {
        return TryReflectionIdCompletion(result, position)
            ?? (workspace.ProjectFor(result.FilePath).IsAnnotationFile(result.FilePath) ? TryAnnotationMetaCompletion(result, position) : null)
            ?? TryAnnotationCompletion(result, position)
            ?? TryImportPathCompletion(result, position)
            ?? TryImportSpecifierCompletion(result, position);
    }

    /// <summary>The members of the value before the cursor; a value the compiler knows nothing about has none to offer.</summary>
    private async Task<List<CompletionItem>> MemberItemsAsync(string uri, CodeAtCursor code, CancellationToken cancellationToken)
    {
        var analysis = await workspace.AnalyzeAsync(uri, code.WithMember(), cancellationToken);
        return analysis?.Placeholder is { Role: NameRole.MemberAccess } placeholder ? MemberCompletion.Items(analysis, placeholder, code.IsAssigned) : [];
    }

    private List<CompletionItem> TypeItems(AnalysisResult result, TypePositionAtCursor typePosition, string lineText, Position position)
    {
        var symbols = VisibleSymbols(result, NodeFinder.Find(result.Hir, position.Line + 1, position.Character + 1), position);
        if (typePosition.KeysOf is { } keysOf && FieldNameItems(result, symbols, keysOf, lineText, position) is { Count: > 0 } keyItems) return keyItems;
        if (StringAtCursor.OpenStringStart(lineText, position.Character) != null) return [];

        var items = new List<CompletionItem> { KeywordItem("keyof") };
        items.AddRange(PrimitiveTypes.Select(name => new CompletionItem { Label = name, Kind = CompletionItemKind.TypeParameter, Detail = "primitive type" }));
        items.AddRange(symbols.Where(symbol => IsTypeKind(DeclaredKind(result, symbol))).Select(symbol => SymbolItem(result, symbol)));

        var visible = symbols.Select(symbol => symbol.Name).ToHashSet(StringComparer.Ordinal);
        items.AddRange(AutoImportCompletion.Items(result, workspace.LatestSnapshotFor(result.FilePath), true, visible));
        return WithTypeArguments(items, result, symbols, lineText, position);
    }

    /// <summary>
    /// What a value or a statement can start with at the cursor. The names in scope come from the
    /// program with a value at the cursor, since a line that is empty or not finished belongs to no
    /// function in the program as it is written.
    /// </summary>
    private async Task<List<CompletionItem>> ValueItemsAsync(string uri, AnalysisResult written, CodeAtCursor code, string lineText, Position position, CancellationToken cancellationToken)
    {
        var isInString = code.Place == CursorPlace.String;
        if (isInString && (StringAtCursor.OpenStringStart(lineText, position.Character) is not { } quote || lineText[quote] == '`')) return [];

        var analysis = await workspace.AnalyzeAsync(uri, code.WithValue(), cancellationToken);
        var placed = analysis?.Placeholder?.Owner as Node;
        var result = placed != null ? analysis! : written;
        var symbols = VisibleSymbols(result, placed ?? NodeFinder.Find(result.Hir, position.Line + 1, position.Character + 1), position);

        var column = code.WordStart - SourceText.Offset(written.SourceText, position.Line + 1, 1) + 1;
        var isInterpolation = StringAtCursor.Find(lineText, position.Character).InInterpolation;
        var expected = isInterpolation ? null : ExpectedTypeAtCursor.Find(result, written.SourceText, position.Line + 1, column, symbols);

        var items = new List<CompletionItem>();
        if (expected != null && LiteralCompletion.ValuesOf(expected, result.Types) is { Count: > 0 } literals)
        {
            items.AddRange(LiteralCompletion.Items(literals, workspace.FormatType(result.Types, expected.ID), lineText, position));
        }

        if (isInString) return items;

        items.AddRange((isInterpolation ? ExpressionKeywords : Keywords).Select(KeywordItem));
        if (symbols.Find(symbol => symbol.Name == "self") is { } self && result.Types.GetByID(self.Type, out var selfType) && selfType is ClassType classType)
        {
            items.AddRange(MemberCompletion.ItemsOfSelf(result, classType));
        }

        items.AddRange(symbols.Select(symbol => SymbolItem(result, symbol)));

        var visible = symbols.Select(symbol => symbol.Name).ToHashSet(StringComparer.Ordinal);
        items.AddRange(AutoImportCompletion.Items(written, workspace.LatestSnapshotFor(written.FilePath), false, visible));

        if (expected != null) items = RankByExpectedType(items, expected, ValueTypes(result, symbols), symbols);
        return WithCallParentheses(items, written.SourceText, code);
    }

    /// <summary>
    /// The symbols in scope at <paramref name="node"/>, without the local variables that are
    /// declared after <paramref name="position"/> or by the statement it is in.
    /// </summary>
    private List<Symbol> VisibleSymbols(AnalysisResult result, Node? node, Position position)
    {
        var scope = result.Package.Root;
        if (node != null) result.Scopes.EnclosingScope(node.ID, out scope);

        return workspace.CollectVisibleSymbols(result, scope, symbol => !IsDeclaredLater(result, symbol, position.Line + 1, position.Character + 1));
    }

    private static bool IsDeclaredLater(AnalysisResult result, Symbol symbol, int line, int col)
    {
        if (!result.NodeRegistry.TryGetValue(symbol.DeclaringNode, out var node) || node is not LocalDecl local) return false;
        if (result.FileMap.GetValueOrDefault(local.ID) != result.FilePath) return false;
        return local.Span.EndLn > line || local.Span.EndLn == line && local.Span.EndCol > col;
    }

    private static Dictionary<string, NebraType> ValueTypes(AnalysisResult result, IEnumerable<Symbol> symbols)
    {
        var types = new Dictionary<string, NebraType>(StringComparer.Ordinal);
        foreach (var symbol in symbols)
        {
            if (!IsTypeKind(DeclaredKind(result, symbol)) && result.Types.GetByID(symbol.Type, out var type)) types.TryAdd(symbol.Name, type);
        }

        return types;
    }

    private static CompletionItem KeywordItem(string keyword) => new() { Label = keyword, Kind = CompletionItemKind.Keyword };

    private CompletionItem SymbolItem(AnalysisResult result, Symbol symbol)
    {
        return new CompletionItem
        {
            Label = symbol.Name,
            Kind = AutoImportCompletion.KindOf(DeclaredKind(result, symbol)),
            Detail = workspace.FormatType(result.Types, symbol.Type),
            Documentation = BuildSymbolDocumentation(result, symbol),
            Tags = IsDeprecated(result, symbol) ? new Container<CompletionItemTag>(CompletionItemTag.Deprecated) : null
        };
    }

    /// <summary>
    /// Orders <paramref name="items"/> by what fits <paramref name="expected"/>, the type a value
    /// written at the cursor should have: the members of an expected enum first, written without
    /// their enum where no declaration in scope takes the name, the first of them preselected;
    /// then the values and functions whose type or return type fits; then everything else.
    /// </summary>
    private static List<CompletionItem> RankByExpectedType(List<CompletionItem> items, NebraType expected,
        IReadOnlyDictionary<string, NebraType> symbolTypes, IReadOnlyList<Symbol> visible)
    {
        var declared = visible.Select(symbol => symbol.Name).ToHashSet(StringComparer.Ordinal);
        var members = EnumsIn(expected)
            .SelectMany(enumType => enumType.Members.Select(member => (Enum: enumType, Member: member)))
            .Select((entry, index) =>
            {
                var shorthand = !declared.Contains(entry.Member.Name);
                return new CompletionItem
                {
                    Label = shorthand ? entry.Member.Name : $"{entry.Enum.Name}.{entry.Member.Name}",
                    Kind = CompletionItemKind.EnumMember,
                    Detail = $"{entry.Enum.Name}.{entry.Member.Name}",
                    SortText = $"0_{index:D4}",
                    Preselect = index == 0
                };
            })
            .ToList();

        var ranked = items.Select(item => item with
        {
            SortText = item.SortText ?? RankOf(item, expected, symbolTypes) + item.Label,
            Preselect = members.Count == 0 && item.Preselect
        });
        return members.Concat(ranked).ToList();
    }

    private static string RankOf(CompletionItem item, NebraType expected, IReadOnlyDictionary<string, NebraType> symbolTypes)
    {
        if (item.Kind == CompletionItemKind.Keyword) return KeywordFits(item.Label, expected) ? "1_" : "3_";
        if (!symbolTypes.TryGetValue(item.Label, out var type)) return "2_";

        var value = type is FunctionType function && IsCallable(item) ? function.ReturnType : type;
        return ExpectedTypeAtCursor.Fits(value, expected) ? "1_" : "2_";
    }

    private static bool KeywordFits(string keyword, NebraType expected)
    {
        var members = expected is UnionType union ? union.Types : [expected];
        return keyword switch
        {
            "true" or "false" => members.Any(member => member.Kind == TypeKind.PrimitiveBool),
            "nil" => members.Any(member => member.Kind == TypeKind.PrimitiveNil),
            "new" => members.Any(member => member is ClassType),
            "function" => members.Any(member => member is FunctionType),
            _ => false,
        };
    }

    private static IEnumerable<EnumType> EnumsIn(NebraType expected)
    {
        return expected switch
        {
            EnumType enumType => [enumType],
            UnionType union => union.Types.OfType<EnumType>(),
            _ => [],
        };
    }

    /// <summary>
    /// The kind of declaration <paramref name="symbol"/> names: for an imported name, that of the
    /// declaration it was imported from, so an imported class completes as a class and in type
    /// positions, rather than as the variable the import binds.
    /// </summary>
    private static NebraSymbolKind DeclaredKind(AnalysisResult result, Symbol symbol)
    {
        return result.Snapshot.TryGetSymbol(result.Snapshot.Origin(symbol.ID), out var origin) ? origin.Kind : symbol.Kind;
    }

    /// <summary>
    /// Completes functions and methods as a call: their name followed by parentheses with the
    /// cursor between them, opening the signature help. Left alone when the name at the cursor
    /// already has its parentheses, or when an item brings its own text.
    /// </summary>
    private static List<CompletionItem> WithCallParentheses(List<CompletionItem> items, string source, CodeAtCursor code)
    {
        if (source.AsSpan(code.WordEnd).TrimStart(" \t").StartsWith("(")) return items;

        return items.Select(item => IsCallable(item) && item.InsertText == null && item.TextEdit == null
                ? item with
                {
                    InsertText = $"{item.Label}($0)",
                    InsertTextFormat = InsertTextFormat.Snippet,
                    Command = new Command
                    {
                        Name = "editor.action.triggerParameterHints",
                        Title = "Trigger parameter hints"
                    }
                }
                : item)
            .ToList();
    }

    private static bool IsCallable(CompletionItem item)
    {
        return item.Kind is CompletionItemKind.Method or CompletionItemKind.Function;
    }

    private static bool IsTypeKind(NebraSymbolKind kind) =>
        kind is NebraSymbolKind.Class or NebraSymbolKind.Interface or NebraSymbolKind.Enum or NebraSymbolKind.TypeParam;

    private static StringOrMarkupContent? BuildSymbolDocumentation(AnalysisResult result, Symbol sym)
    {
        var doc = LookupDoc(result, sym);
        if (doc == null || doc.IsEmpty) return null;
        var rendered = Doc.DocMarkdown.Render(doc);
        if (string.IsNullOrEmpty(rendered)) return null;
        return new StringOrMarkupContent(new MarkupContent { Kind = MarkupKind.Markdown, Value = rendered });
    }

    private static bool IsDeprecated(AnalysisResult result, Symbol sym)
    {
        var doc = LookupDoc(result, sym);
        return doc?.Deprecated ?? false;
    }

    private static Doc.DocComment? LookupDoc(AnalysisResult result, Symbol sym)
    {
        if (sym.DeclaringNode == NodeID.Invalid) return null;
        if (!result.NodeRegistry.TryGetValue(sym.DeclaringNode, out var node)) return null;
        return node is Decl d ? d.Doc : null;
    }

    private static string LineText(AnalysisResult result, int line)
    {
        var lines = result.SourceText.Split('\n');
        return line >= 0 && line < lines.Length ? lines[line].TrimEnd('\r') : "";
    }

    /// <summary>
    /// The field names of the type <paramref name="typeText"/> names, as string literals: the keys
    /// of <c>Pick&lt;User, |&gt;</c>, <c>Omit&lt;User, |&gt;</c> and <c>User[|]</c>.
    /// </summary>
    private List<CompletionItem>? FieldNameItems(AnalysisResult result, IReadOnlyList<Symbol> visible, string typeText, string lineText, Position position)
    {
        var name = typeText.Split('<')[0].Trim();
        var symbol = visible.FirstOrDefault(candidate => candidate.Name == name && IsTypeKind(DeclaredKind(result, candidate)));
        if (symbol == null || !result.Types.GetByID(symbol.Type, out var shape)) return null;

        return LiteralCompletion.Items(LiteralCompletion.FieldNamesOf(shape), $"field of {name}", lineText, position);
    }

    /// <summary>
    /// Completes a generic class or interface in a type position with its type argument list, the
    /// cursor inside it, unless a <c>&lt;</c> already follows the cursor.
    /// </summary>
    private static List<CompletionItem> WithTypeArguments(List<CompletionItem> items, AnalysisResult result, IReadOnlyList<Symbol> visible, string lineText, Position position)
    {
        var rest = lineText[Math.Min(position.Character, lineText.Length)..];
        if (rest.TrimStart().StartsWith('<')) return items;

        var generic = visible
            .Where(symbol => result.Types.GetByID(symbol.Type, out var type) && TypeParameterCount(type) > 0)
            .Select(symbol => symbol.Name)
            .ToHashSet(StringComparer.Ordinal);

        return items.Select(item => generic.Contains(item.Label) && item.InsertText == null && item.TextEdit == null
                ? item with { InsertText = $"{item.Label}<$0>", InsertTextFormat = InsertTextFormat.Snippet }
                : item)
            .ToList();
    }

    private static int TypeParameterCount(NebraType type)
    {
        return type switch
        {
            ClassType classType => classType.TypeParams.Count,
            InterfaceType interfaceType => interfaceType.TypeParams.Count,
            _ => 0,
        };
    }

    private List<CompletionItem>? TryImportPathCompletion(AnalysisResult result,
        Position pos)
    {
        var lines = result.SourceText.Split('\n');
        if (pos.Line < 0 || pos.Line >= lines.Length) return null;
        var lineText = lines[pos.Line].TrimEnd('\r');

        var trimmed = lineText.TrimStart();
        if (!trimmed.StartsWith("import ") && !trimmed.StartsWith("from ")) return null;

        var cursor = Math.Min(pos.Character, lineText.Length);
        var quoteChar = '\0';
        var quoteStart = -1;
        for (var i = 0; i < cursor; i++)
        {
            if (lineText[i] == '"' || lineText[i] == '\'')
            {
                if (quoteChar == '\0')
                {
                    quoteChar = lineText[i];
                    quoteStart = i + 1;
                }
                else if (lineText[i] == quoteChar)
                {
                    quoteChar = '\0';
                    quoteStart = -1;
                }
            }
        }

        if (quoteChar == '\0' || quoteStart < 0) return null;

        var partial = lineText.Substring(quoteStart, cursor - quoteStart);
        var fileDir = Path.GetDirectoryName(result.FilePath);
        if (fileDir == null) return null;

        string searchDir;
        string prefix;
        var lastSlash = partial.LastIndexOfAny(['/', '\\']);
        if (lastSlash >= 0)
        {
            var relDir = partial[..(lastSlash + 1)];
            searchDir = Path.GetFullPath(Path.Combine(fileDir, relDir));
            prefix = relDir;
        }
        else
        {
            searchDir = fileDir;
            prefix = partial.StartsWith("./") ? "./" : "";
        }

        if (!Directory.Exists(searchDir)) return null;

        var items = new List<CompletionItem>();
        foreach (var dir in Directory.GetDirectories(searchDir))
        {
            var name = Path.GetFileName(dir);
            items.Add(new CompletionItem
            {
                Label = name,
                Kind = CompletionItemKind.Folder,
                InsertText = prefix + name + "/"
            });
        }

        foreach (var file in Directory.GetFiles(searchDir, "*.neb"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(result.FilePath),
                    StringComparison.OrdinalIgnoreCase))
                continue;
            items.Add(new CompletionItem
            {
                Label = name,
                Kind = CompletionItemKind.File,
                InsertText = prefix + name
            });
        }

        foreach (var file in Directory.GetFiles(searchDir, "*.d.neb"))
        {
            var name = Path.GetFileName(file);
            var baseName = name[..^6];
            items.Add(new CompletionItem
            {
                Label = baseName,
                Kind = CompletionItemKind.File,
                InsertText = prefix + baseName
            });
        }

        return items;
    }

    private List<CompletionItem>? TryImportSpecifierCompletion(AnalysisResult result,
        OmniSharp.Extensions.LanguageServer.Protocol.Models.Position pos)
    {
        var lines = result.SourceText.Split('\n');
        if (pos.Line < 0 || pos.Line >= lines.Length) return null;
        var lineText = lines[pos.Line].TrimEnd('\r');

        var trimmed = lineText.TrimStart();
        if (!trimmed.StartsWith("import ")) return null;

        var cursor = Math.Min(pos.Character, lineText.Length);
        var braceIdx = lineText.IndexOf('{');
        var closeBraceIdx = lineText.IndexOf('}');
        if (braceIdx < 0 || cursor <= braceIdx || (closeBraceIdx >= 0 && cursor > closeBraceIdx))
            return null;

        string? moduleName = null;
        foreach (var stmt in result.Hir.Body)
        {
            if (stmt is not ImportStmt import) continue;
            if (import.Span.StartLn != pos.Line + 1) continue;
            moduleName = import.Module.Name;
            break;
        }

        if (moduleName == null) return null;

        var exports = workspace.CollectExportsFromModule(result, moduleName);
        if (exports == null) return null;

        var items = new List<CompletionItem>();
        foreach (var (name, info) in exports)
        {
            var typeStr = workspace.FormatType(result.Types, info.Type.ID);
            items.Add(new CompletionItem
            {
                Label = name,
                Kind = info.SymKind == IR.SymbolKind.Function
                    ? CompletionItemKind.Function
                    : CompletionItemKind.Variable,
                Detail = typeStr
            });
        }

        return items;
    }

    /// <summary>
    /// Completes an annotation name right after <c>@</c>, offering only the annotations that may
    /// be put on the declaration below, and the arguments inside <c>@Name(...)</c>: the
    /// parameters not given yet, or the sides for <c>@side</c>.
    /// </summary>
    private static List<CompletionItem>? TryAnnotationCompletion(AnalysisResult result, Position pos)
    {
        var call = AnnotationCatalog.CallAt(result.SourceText, pos.Line, pos.Character);
        if (call != null)
        {
            return AnnotationArgumentItems(result, call.Value.Name, call.Value.Arguments);
        }

        var lines = result.SourceText.Split('\n');
        if (pos.Line < 0 || pos.Line >= lines.Length) return null;

        var lineText = lines[pos.Line].TrimEnd('\r');
        var start = Math.Min(pos.Character, lineText.Length);
        while (start > 0 && (char.IsLetterOrDigit(lineText[start - 1]) || lineText[start - 1] == '_')) start--;
        if (start <= 0 || lineText[start - 1] != '@') return null;

        var target = AnnotationCatalog.TargetAt(result, pos.Line + 1);
        return AnnotationCatalog.All(result)
            .Where(entry => AnnotationCatalog.AppliesTo(entry, target))
            .Select(AnnotationItem)
            .ToList();
    }

    /// <summary>
    /// Completes the id inside <c>reflect.get("...")</c>, <c>reflect.ref("...")</c> and
    /// <c>reflect.implementorsOf("...")</c> with the ids the project's declarations are registered
    /// under, replacing what was typed of the id so far.
    /// </summary>
    private List<CompletionItem>? TryReflectionIdCompletion(AnalysisResult result, Position pos)
    {
        var lines = result.SourceText.Split('\n');
        if (pos.Line < 0 || pos.Line >= lines.Length) return null;

        var text = lines[pos.Line].TrimEnd('\r');
        var argument = ReflectionInfo.IdArgumentAt(text[..Math.Min(pos.Character, text.Length)]);
        if (argument == null) return null;

        var start = new Position(pos.Line, pos.Character - argument.Value.Typed.Length);
        return ReflectionInfo.Candidates(ReflectionInfo.Registry(workspace, result), argument.Value.Method)
            .Select(entry => new CompletionItem
            {
                Label = entry.Id,
                Kind = CompletionItemKind.Reference,
                Detail = $"{entry.Kind} {entry.Name}",
                FilterText = entry.Id,
                TextEdit = new TextEditOrInsertReplaceEdit(new TextEdit
                {
                    Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(start, pos),
                    NewText = entry.Id
                })
            })
            .ToList();
    }

    /// <summary>
    /// Completes the strings of an annotation file's <c>annotation</c> table: the declaration
    /// kinds inside <c>targets = { ... }</c> and the parameter types after <c>type =</c>.
    /// </summary>
    private static List<CompletionItem>? TryAnnotationMetaCompletion(AnalysisResult result, Position pos)
    {
        var lines = result.SourceText.Split('\n');
        if (pos.Line < 0 || pos.Line >= lines.Length) return null;

        var before = lines[pos.Line].TrimEnd('\r')[..Math.Min(pos.Character, lines[pos.Line].TrimEnd('\r').Length)];
        var quote = before.LastIndexOf('"');
        if (quote < 0 || before.Count(character => character == '"') % 2 == 0) return null;

        var prefix = before[..quote].TrimEnd();
        if (prefix.EndsWith("type =") || prefix.EndsWith("type="))
        {
            return new[] { "string", "number", "boolean", "table" }
                .Select(type => new CompletionItem { Label = type, Kind = CompletionItemKind.TypeParameter })
                .ToList();
        }

        if (!InsideTargetsList(lines, pos.Line, quote)) return null;

        return Enum.GetValues<Nebra.Compiler.Annotations.AnnotationTargetKind>()
            .Select(target => new CompletionItem
            {
                Label = target.ToString(),
                Kind = CompletionItemKind.EnumMember,
                Detail = AnnotationCatalog.Describe(target)
            })
            .ToList();
    }

    /// <summary>Whether the text before the given position sits in the braces opened after <c>targets =</c>.</summary>
    private static bool InsideTargetsList(string[] lines, int line, int character)
    {
        var text = string.Join("\n", lines.Take(line)) + "\n" + lines[line][..character];
        var open = text.LastIndexOf('{');
        if (open < 0 || text.IndexOf('}', open) >= 0) return false;

        var key = text[..open].TrimEnd();
        return key.EndsWith("targets =") || key.EndsWith("targets=");
    }

    private static CompletionItem AnnotationItem(AnnotationEntry entry)
    {
        var required = entry.Parameters.Where(parameter => parameter.Required).ToList();
        var snippet = entry.TakesNames || required.Count == 0
            ? entry.Name
            : $"{entry.Name}({string.Join(", ", required.Select((parameter, index) => $"{parameter.Name} = ${{{index + 1}:{DefaultSnippetValue(parameter)}}}"))})";

        var documentation = $"```nebra\n{AnnotationCatalog.Signature(entry)}\n```\n\nApplies to {AnnotationCatalog.TargetsText(entry)}";
        if (!string.IsNullOrEmpty(entry.Documentation)) documentation += $"\n\n{entry.Documentation}";

        return new CompletionItem
        {
            Label = entry.Name,
            Kind = CompletionItemKind.Function,
            Detail = AnnotationCatalog.Signature(entry),
            Documentation = new StringOrMarkupContent(new MarkupContent { Kind = MarkupKind.Markdown, Value = documentation }),
            InsertText = snippet,
            InsertTextFormat = snippet == entry.Name ? InsertTextFormat.PlainText : InsertTextFormat.Snippet
        };
    }

    private static List<CompletionItem>? AnnotationArgumentItems(AnalysisResult result, string name, List<string> arguments)
    {
        var entry = AnnotationCatalog.Find(result, name);
        if (entry == null) return null;

        if (entry.TakesNames)
        {
            return new[] { "client", "server", "shared" }
                .Where(side => !arguments.Contains(side))
                .Select(side => new CompletionItem { Label = side, Kind = CompletionItemKind.EnumMember })
                .ToList();
        }

        var given = arguments.Select(argument => argument.Split('=')[0].Trim()).ToHashSet(StringComparer.Ordinal);
        return entry.Parameters
            .Where(parameter => !given.Contains(parameter.Name))
            .Select(parameter => new CompletionItem
            {
                Label = parameter.Name,
                Kind = CompletionItemKind.Property,
                Detail = AnnotationCatalog.Parameter(parameter),
                InsertText = $"{parameter.Name} = ${{1:{DefaultSnippetValue(parameter)}}}",
                InsertTextFormat = InsertTextFormat.Snippet
            })
            .ToList();
    }

    private static string DefaultSnippetValue(Nebra.Compiler.Annotations.AnnotationParamSpec p)
    {
        return p.TypeName.ToLowerInvariant() switch
        {
            "string" => "\"\"",
            "number" => "0",
            "boolean" or "bool" => "false",
            "table" => "{}",
            "nil" => "nil",
            _ => "..."
        };
    }

    public override Task<CompletionItem> Handle(CompletionItem request, CancellationToken ct)
        => Task.FromResult(request);

    protected override CompletionRegistrationOptions CreateRegistrationOptions(
        CompletionCapability capability, ClientCapabilities clientCapabilities)
    {
        return new CompletionRegistrationOptions
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("nebra"),
            TriggerCharacters = new Container<string>(".", ":", "?", "/", "\"", "'", " ", "@"),
            ResolveProvider = false
        };
    }
}