using Nebra.Compiler;
using Nebra.Compiler.Declarations;
using Nebra.Compiler.Passes;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Doc;

/// <summary>Something a module gives to the modules importing it, and the package it is written in.</summary>
internal abstract record DocExport(PackageContext Package);

/// <summary>A declaration given under its own name, or under <paramref name="Alias"/>.</summary>
/// <param name="Only">The one variable that is given of a declaration of several.</param>
internal sealed record ExportedDeclaration(PackageContext Package, Stmt Declaration, string? Only = null, string? Alias = null) : DocExport(Package);

/// <summary>A value that no declaration of its own names, such as a field of the table a module returns.</summary>
/// <param name="Value">The value as it is written, unless only its type is known.</param>
internal sealed record ExportedValue(PackageContext Package, string Name, Expr? Value, TypID Type, DocComment? Doc) : DocExport(Package);

/// <summary>
/// Finds what the modules of a project give away: what they export, what they pass on from others,
/// and the members of the table a module returns.
/// </summary>
internal sealed class DocExports
{
    private readonly Dictionary<SymID, (PackageContext Package, List<Decl> Declarations)> _declared = [];

    public DocExports(IEnumerable<PackageContext> packages)
    {
        foreach (var package in packages)
        {
            foreach (var file in package.Files)
            {
                Add(package, DeclarationsOf(file.Hir.Body));
                foreach (var module in file.Hir.Body.OfType<DeclareModuleDecl>()) Add(package, module.Members);
            }
        }
    }

    /// <summary>
    /// What a source file gives to the files importing it. A value it returns that has no name of its
    /// own goes by the one of the <paramref name="module"/>.
    /// </summary>
    public IEnumerable<DocExport> OfSource(PackageContext package, PreparsedFile file, string module)
    {
        var exported = file.Hir.Body.SelectMany(statement => statement switch
        {
            ExportStmt export => [new ExportedDeclaration(package, export.Declaration)],
            ExtendDecl { IsExported: true, IsDeclare: false } extension => [new ExportedDeclaration(package, extension)],
            ImportStmt { IsReExport: true } import => PassedOn(package, import),
            _ => Enumerable.Empty<DocExport>(),
        });
        return file.Hir.Return is { Values: [var value, ..] } ? exported.Concat(Returned(package, file, value, AutomaticImports.NameOf(module))) : exported;
    }

    /// <summary>What a declaration file describes besides the modules it declares.</summary>
    public IEnumerable<DocExport> OfDeclarationFile(PackageContext package, PreparsedFile file) => file.Hir.Body.SelectMany(statement => statement switch
    {
        ImportStmt { IsReExport: true } import => PassedOn(package, import),
        ImportStmt or DeclareModuleDecl => [],
        _ => [new ExportedDeclaration(package, (statement as ExportStmt)?.Declaration ?? statement)],
    });

    /// <summary>What a module declared by hand gives, without the types it keeps for itself.</summary>
    public IEnumerable<DocExport> OfModule(PackageContext package, DeclareModuleDecl module) =>
        module.Members.Where(member => !module.Hidden.Contains(member)).Select(member => new ExportedDeclaration(package, member))
            .Concat(module.Imports.Where(import => import.IsReExport).SelectMany(import => PassedOn(package, import)));

    private void Add(PackageContext package, IEnumerable<Decl> declarations)
    {
        var named = declarations.SelectMany(declaration => ResolveImportsPass.DeclaredNames(declaration).Select(name => (Name: name, Declaration: declaration)));
        foreach (var sameName in named.Where(declared => !IsMember(declared.Declaration)).GroupBy(declared => declared.Name.Name))
        {
            var together = sameName.Select(declared => declared.Declaration).ToList();
            foreach (var (name, _) in sameName.Where(declared => declared.Name.Sym != SymID.Invalid)) _declared.TryAdd(name.Sym, (package, together));
        }
    }

    private static IEnumerable<Decl> DeclarationsOf(List<Stmt> body) =>
        body.Select(statement => (statement as ExportStmt)?.Declaration ?? statement as Decl).OfType<Decl>();

    /// <summary>Whether a function belongs to a table, as <c>function M.go()</c> does.</summary>
    private static bool IsMember(Decl declaration) => declaration is FunctionDecl function && (function.NamePath.Count > 1 || function.MethodName != null);

    private IEnumerable<DocExport> PassedOn(PackageContext package, ImportStmt import) =>
        import.Specifiers.SelectMany(specifier => Named(package, specifier.Alias ?? specifier.Name, (specifier.Alias ?? specifier.Name).Name));

    /// <summary>What <paramref name="name"/> stands for, wherever it is declared, given away as <paramref name="alias"/>.</summary>
    private IEnumerable<DocExport> Named(PackageContext package, NameRef name, string alias)
    {
        if (!package.Syms.GetByID(name.Sym, out var symbol)) return [];

        var origin = symbol.ImportedFrom == SymID.Invalid ? symbol.ID : symbol.ImportedFrom;
        if (!_declared.TryGetValue(origin, out var declared)) return [new ExportedValue(package, alias, null, symbol.Type, null)];

        var original = declared.Package.Syms.GetByID(origin, out var source) ? source.Name : alias;
        return declared.Declarations.Select(declaration => new ExportedDeclaration(declared.Package, declaration, original, alias));
    }

    private IEnumerable<DocExport> Returned(PackageContext package, PreparsedFile file, Expr returned, string module)
    {
        var value = WithoutMetatable(returned);
        if (value is TableConstructorExpr table && Fields(package, file, table, "").ToList() is { Count: > 0 } fields) return fields;
        if (value is not NameExpr { Name: var name })
        {
            return value is NilLiteralExpr ? [] : [new ExportedValue(package, module, value, value.Type, CommentOf(file, file.Hir.Return!.Span))];
        }

        var declarations = ReturnedValue.DeclarationsOf(file, name);
        if (declarations is not [LocalDecl variable]) return declarations.Count > 0 ? declarations.Select(declaration => new ExportedDeclaration(package, declaration)) : Named(package, name, name.Name);

        var members = Members(package, file, name, variable).ToList();
        return members.Count > 0 ? members : [new ExportedDeclaration(package, variable)];
    }

    /// <summary>The table a module returns with a metatable of its own, as in <c>return setmetatable(M, { ... })</c>, or <paramref name="value"/> itself.</summary>
    private static Expr WithoutMetatable(Expr value) => value switch
    {
        ParenExpr paren => WithoutMetatable(paren.Inner),
        FunctionCallExpr { Callee: NameExpr { Name.Name: "setmetatable" }, Arguments: [var table, ..] } when table is NameExpr or TableConstructorExpr => table,
        _ => value,
    };

    /// <summary>The members of a table in the order they are written: in its constructor and in the statements below it.</summary>
    private IEnumerable<DocExport> Members(PackageContext package, PreparsedFile file, NameRef table, LocalDecl variable)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        var written = variable.Values.FirstOrDefault() is TableConstructorExpr constructor ? Fields(package, file, constructor, table.Name + ".") : [];
        foreach (var field in written.OfType<ExportedValue>().Where(field => known.Add(field.Name))) yield return field;

        foreach (var statement in file.Hir.Body)
        {
            switch (statement)
            {
                case FunctionDecl function when IsMember(function) && function.NamePath[0].Sym == table.Sym:
                    yield return new ExportedDeclaration(package, function);
                    break;
                case AssignStmt { Targets: [DotAccessExpr { Object: NameExpr { Name: var owner } } target], Values: [var value] }
                    when owner.Sym == table.Sym && known.Add($"{table.Name}.{target.FieldName.Name}"):
                    yield return new ExportedValue(package, $"{table.Name}.{target.FieldName.Name}", value, value.Type, CommentOf(file, statement.Span));
                    break;
            }
        }
    }

    /// <summary>The named fields of a table that is written out. One that holds something declared above, as in <c>{ go = go }</c>, is that.</summary>
    private IEnumerable<DocExport> Fields(PackageContext package, PreparsedFile file, TableConstructorExpr table, string prefix)
    {
        foreach (var field in table.Fields.Where(field => field.Kind == TableFieldKind.Named))
        {
            var name = prefix + field.Name!.Name;
            var comment = CommentOf(file, field.Span);
            if (prefix == "" && comment == null && field.Value is NameExpr value && IsDeclared(value.Name))
            {
                foreach (var export in Named(package, value.Name, name)) yield return export;
                continue;
            }

            yield return new ExportedValue(package, name, field.Value, field.Value.Type, comment);
        }

        bool IsDeclared(NameRef value) => package.Syms.GetByID(value.Sym, out var symbol) && (symbol.ImportedFrom != SymID.Invalid || _declared.ContainsKey(value.Sym));
    }

    private static DocComment? CommentOf(PreparsedFile file, TextSpan declaration) =>
        DocCommentParser.ExtractFor(file.Content.Split('\n'), declaration, DocTypeNames.In(file.Hir));
}
