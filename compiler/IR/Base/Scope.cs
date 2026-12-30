using Nebra.Diagnostics;

namespace Nebra.IR;

/// <summary>
/// Represents a scope in the IR that can contain symbols and other scopes. A scope is a hierarchical structure that
/// defines the visibility and lifetime of symbols in the IR. Each scope can have a parent scope and multiple child
/// scopes, forming a tree-like structure. Scopes are used to manage the symbol table and to resolve symbol references
/// in the IR.
/// </summary>
public sealed class Scope(ScopeID id, ScopeID parent)
{
    /// <summary>
    /// A special value that represents the global scope. The global scope is the root of the scope hierarchy and contains all the top-level symbols in the IR.
    /// It has no parent and no valid ID, and is used as the default scope for symbols that are not declared in any other scope. 
    /// </summary>
    public static readonly Scope Global = new(ScopeID.Invalid, ScopeID.Invalid);
    
    /// <summary>
    /// The unique ID of the scope.
    /// </summary>
    public ScopeID ID { get; } = id;
    
    /// <summary>
    /// The ID of the parent scope. 
    /// </summary>
    public ScopeID Parent { get; } = parent;
    
    /// <summary>
    /// Whether the scope is the global scope. This is true if the parent scope is invalid, which indicates that the scope has no parent and is the root of the scope hierarchy.
    /// </summary>
    public bool IsInGlobalScope => Parent == ScopeID.Invalid;
    
    /// <summary>
    /// A dictionary mapping names to lists of symbol IDs. This is used to store the symbols declared in the scope.
    /// Normally, each name should only have exactly one symbole ID but in the case of the discard symbol (_) there can
    /// be multiple symbol IDs with the same name. The list of symbol IDs allows us to handle this case without losing
    /// any information about the symbols declared in the scope.
    /// </summary>
    public Dictionary<string, List<SymID>> Symbols { get; } = new();
    
    /// <summary>
    /// An implicit conversion operator that allows a Scope to be implicitly converted to its ScopeID.
    /// </summary>
    public static implicit operator ScopeID(Scope scope) => scope.ID;
    
    /// <summary>
    /// Adds a symbol with the specified name and ID to the scope. If the name already exists in the scope, the symbol
    /// ID is added to the list of symbol IDs associated with that name.
    /// </summary>
    /// <param name="name">The original name of the symbol to be added to the scope. This is used as the key in the Symbols dictionary to store the symbol ID(s) associated with the name.</param>
    /// <param name="sym">The unique ID of the symbol to be added to the scope. This is added to the list of symbol IDs associated with the name in the Symbols dictionary.</param>
    public void AddSymbol(string name, SymID sym)
    {
        if (!Symbols.TryGetValue(name, out var syms))
        {
            syms = [];
            Symbols[name] = syms;
        }
        
        syms.Add(sym);
    }

    /// <summary>Adds a symbol in front of those already declared under <paramref name="name"/>, so lookups find it first.</summary>
    public void AddSymbolFirst(string name, SymID sym)
    {
        if (!Symbols.TryGetValue(name, out var syms))
        {
            syms = [];
            Symbols[name] = syms;
        }

        syms.Insert(0, sym);
    }

    /// <summary>
    /// Returns the list of symbol IDs associated with the specified name in the scope, if any. If the name does not exist in
    /// the scope, this method returns false and sets the output parameter to an empty list. 
    /// </summary>
    /// <param name="name">The original name of the symbol to look up in the scope.</param>
    /// <param name="syms">The output parameter that will contain the list of symbol IDs associated with the specified name if it exists in the scope; otherwise, an empty list.</param>
    /// <returns>true if the specified name exists in the scope and the output parameter contains the list of symbol IDs associated with that name; otherwise, false.</returns>
    public bool GetSymbols(string name, out List<SymID> syms)
    {
        syms = [];
        if (Symbols.TryGetValue(name, out var symsList))
        {
            syms = symsList;
            return true;
        }
        
        return false;
    }
}

/// <summary>
/// Represents the scope graph of the IR. The scope graph is a hierarchical structure that represents the scopes in the
/// IR and their relationships. It is used to manage the symbol table and to resolve symbol references in the IR.
/// </summary>
public sealed class ScopeGraph
{
    /// <summary>
    /// The ID of the root scope of the scope graph.
    /// </summary>
    public ScopeID Root { get; }

    private readonly IDAlloc<ScopeID> _scopeAlloc;
    private readonly DiagnosticsBag _diag;

    private readonly Dictionary<ScopeID, Scope> _byID = new();
    private readonly Dictionary<NodeID, (ScopeID Scope, int Position)> _places = new();
    private readonly Dictionary<List<Stmt>, ScopeID> _blocks = new(ReferenceEqualityComparer.Instance);

    private int _position;

    /// <summary>
    /// The scope graph of the libraries every package of a build shares. Its root scope counts
    /// as part of this graph's root: a name declared there is found, overloaded and clashed with
    /// exactly as if the library had been bound into this package.
    /// </summary>
    public ScopeGraph? Library { get; }

    /// <summary>
    /// Creates a new scope graph with the specified diagnostics bag and scope ID allocator. The scope graph is
    /// initialized with a newly created root scope.
    /// </summary>
    /// <param name="diag"></param>
    /// <param name="scopeAlloc"></param>
    public ScopeGraph(DiagnosticsBag diag, IDAlloc<ScopeID> scopeAlloc, ScopeGraph? library = null)
    {
        _diag = diag;
        _scopeAlloc = scopeAlloc;
        Library = library;
        Root = NewScope();
    }

    /// <summary>
    /// Creates a new scope with the specified parent scope and adds it to the scope graph. The new scope is assigned a
    /// unique ID using the scope ID allocator, and is added to the underlying dictionary for lookup and retrieval.
    /// </summary>
    /// <param name="parent">The optional ID of the parent scope. If this is null, the new scope will be created with the global scope as its parent.</param>
    /// <returns>The unique ID of the newly created scope.</returns>
    public ScopeID NewScope(ScopeID? parent = null)
    {
        var id = _scopeAlloc.Next();
        var scope = new Scope(id, parent ?? ScopeID.Invalid);
        _byID[id] = scope;
        return id;
    }

    /// <summary>
    /// Binds the specified node to the specified scope. This is used to associate a node in the IR with the scope in
    /// which it is declared, which is necessary for name resolution and other semantic analysis tasks. The node sees
    /// the names declared so far, see <see cref="LookupAt"/>.
    /// </summary>
    /// <param name="node">The ID of the node to be bound to the scope.</param>
    /// <param name="scope">The ID of the scope to which the node should be bound.</param>
    public void BindNode(NodeID node, ScopeID scope)
    {
        _places[node] = (scope, _position);
    }

    /// <summary>
    /// Returns the ID of the scope that encloses the specified node, if any. If the node is not bound to any scope,
    /// this method returns false and sets the output parameter to an invalid scope ID.
    /// </summary>
    /// <param name="node">The ID of the node for which to find the enclosing scope.</param>
    /// <param name="scope">The output parameter that will contain the ID of the enclosing scope if the node is bound to a scope; otherwise, an invalid scope ID.</param>
    /// <returns>true if the node is bound to a scope and the output parameter contains the ID of the enclosing scope; otherwise, false.</returns>
    public bool EnclosingScope(NodeID node, out ScopeID scope)
    {
        scope = ScopeID.Invalid;
        if (_places.TryGetValue(node, out var place))
        {
            scope = place.Scope;
            return true;
        }

        return Library != null && Library.EnclosingScope(node, out scope);
    }

    /// <summary>Records the scope the statements of a block declare their names in.</summary>
    public void BindBlock(List<Stmt> statements, ScopeID scope) => _blocks[statements] = scope;

    /// <summary>The statements of every file, function and other block bound in this graph.</summary>
    public IEnumerable<List<Stmt>> Blocks => _blocks.Keys;

    /// <summary>The scope the statements of a block declare their names in, or an invalid one if they are not bound.</summary>
    public ScopeID ScopeOf(List<Stmt> statements) => _blocks.GetValueOrDefault(statements, Library?.ScopeOf(statements) ?? ScopeID.Invalid);

    /// <summary>Whether <paramref name="node"/> is written above the declaration of <paramref name="symbol"/>.</summary>
    public bool IsAbove(NodeID node, Symbol symbol)
    {
        return _places.TryGetValue(node, out var place) && place.Position < symbol.Position;
    }

    /// <summary>
    /// Adds <paramref name="overload"/> beside <paramref name="symbol"/>, a symbol already declared
    /// that stands for the same set of functions, such as the name an import binds.
    /// </summary>
    public void AddOverload(Symbol symbol, Symbol overload)
    {
        if (!_byID.TryGetValue(symbol.Owner, out var scope)) return;

        overload.Position = symbol.Position;
        overload.Span = symbol.Span;
        scope.AddSymbol(symbol.Name, overload.ID);
    }

    /// <summary>
    /// Declares a symbol under <paramref name="name"/> in <paramref name="scope"/>. Functions of one
    /// name are overloads of each other. A variable or function may take a name that is provided
    /// from outside, and the body of a function or loop may declare the name of a parameter again.
    /// Every other second declaration is reported.
    /// </summary>
    public bool DeclareSymbol(ScopeID scope, string name, SymID sym, SymbolArena arena, TextSpan? span = null)
    {
        var place = span ?? TextSpan.Empty;
        if (!_byID.TryGetValue(scope, out var sc))
        {
            _diag.Report(place, DiagnosticCode.ErrDeclaringInNonExistingScope, name, scope);
            return false;
        }

        if (!arena.GetByID(sym, out var symbol))
        {
            _diag.Report(place, DiagnosticCode.ErrDeclaringNonExistingSymbol, name, sym);
            return false;
        }

        symbol.Position = ++_position;
        symbol.Span = place;

        var declared = name == "_" ? [] : SymbolsOf(SymbolsIn(sc, name) ?? [], arena);
        if (declared.Count > 0 && !symbol.Flags.HasFlag(SymbolFlags.Intrinsic) && declared.All(other => other.Flags.HasFlag(SymbolFlags.Intrinsic)))
        {
            sc.AddSymbolFirst(name, sym);
            return true;
        }

        if (declared.FirstOrDefault(other => Clashes(symbol, other)) is { } first)
        {
            _diag.ReportWithHelp(place, DiagnosticCode.ErrRedeclaration, WhereDeclared(first, place), null, name);
            return false;
        }

        sc.AddSymbol(name, sym);
        return true;
    }

    private static bool Clashes(Symbol symbol, Symbol other)
    {
        if (symbol.Flags.HasFlag(SymbolFlags.Intrinsic)) return false;
        if (symbol.Kind == SymbolKind.Function && other.Kind == SymbolKind.Function) return false;
        if (!symbol.Flags.HasFlag(SymbolFlags.External) && IsTypeOfDeclarationFile(other)) return false;

        var isValue = symbol.Kind is SymbolKind.Variable or SymbolKind.Function && !symbol.Flags.HasFlag(SymbolFlags.External);
        var isInBody = isValue && !symbol.Flags.HasFlag(SymbolFlags.Parameter);
        return !(isValue && other.Flags.HasFlag(SymbolFlags.External)) && !(isInBody && other.Flags.HasFlag(SymbolFlags.Parameter));
    }

    /// <summary>
    /// Whether <paramref name="symbol"/> is a type a declaration file of globals imports to write its declarations
    /// with. The module it comes from, and any other file, may declare that name itself.
    /// </summary>
    private static bool IsTypeOfDeclarationFile(Symbol symbol) => symbol.Flags.HasFlag(SymbolFlags.External | SymbolFlags.TypeImport);

    private static string? WhereDeclared(Symbol first, TextSpan second)
    {
        if (first.Span == TextSpan.Empty) return null;
        return first.Span.File == second.File
            ? $"the first declaration is in line {first.Span.StartLn}"
            : $"choose another name, '{first.Name}' is declared for every file by {Path.GetFileName(first.Span.File)}";
    }

    private static List<Symbol> SymbolsOf(List<SymID> ids, SymbolArena arena)
    {
        var symbols = new List<Symbol>(ids.Count);
        foreach (var id in ids)
        {
            if (arena.GetByID(id, out var symbol)) symbols.Add(symbol);
        }

        return symbols;
    }

    /// <summary>
    /// The symbols <paramref name="name"/> stands for where <paramref name="node"/> is written: of
    /// the names declared above it the innermost, more than one only for the overloads of a
    /// function. A function, class, enum or import may also be used above its declaration, unless
    /// the name means something else there.
    /// </summary>
    public List<SymID> LookupAt(NodeID node, string name, SymbolArena arena)
    {
        var (scope, position) = _places.TryGetValue(node, out var place) ? place : (Root, int.MaxValue);
        return LookupFrom(scope, position, name, arena);
    }

    private List<SymID> LookupFrom(ScopeID start, int position, string name, SymbolArena arena)
    {
        foreach (var isBelow in (bool[])[false, true])
        {
            for (var id = start; TryGetScope(id, out var scope); id = scope.Parent)
            {
                if (SymbolsIn(scope, name) is not { Count: > 0 } ids) continue;

                var symbols = SymbolsOf(ids, arena);
                var found = isBelow ? DeclaredBelow(symbols) : DeclaredAbove(symbols, position);
                if (found.Count == 0) continue;
                if (!found[0].Flags.HasFlag(SymbolFlags.Static)) return found.ConvertAll(symbol => symbol.ID);

                var outer = LookupFrom(scope.Parent, position, name, arena);
                return IsDeclaredByProgram(outer, arena) ? outer : found.ConvertAll(symbol => symbol.ID);
            }
        }

        return [];
    }

    /// <summary>
    /// Whether <paramref name="symbols"/> are declared or imported by the program. Such a name
    /// outside a class wins over a static member called the same, so a class can pass on what it
    /// imports, as in <c>static Connection = Connection</c>. A global provided from outside does not.
    /// </summary>
    private static bool IsDeclaredByProgram(List<SymID> symbols, SymbolArena arena)
    {
        return symbols.Count > 0 && arena.GetByID(symbols[0], out var symbol) && !symbol.Flags.HasFlag(SymbolFlags.External);
    }

    /// <summary>The own symbol declared last at <paramref name="position"/> with its overloads, or what is provided from outside.</summary>
    private static List<Symbol> DeclaredAbove(List<Symbol> symbols, int position)
    {
        var last = symbols.LastOrDefault(symbol => !symbol.Flags.HasFlag(SymbolFlags.External) && symbol.Position <= position);
        if (last != null) return OverloadsOf(last, symbols);

        var provided = symbols.FindAll(symbol => symbol.Flags.HasFlag(SymbolFlags.External));
        return provided.TrueForAll(IsTypeOfDeclarationFile) && DeclaredBelow(symbols).Count > 0 ? [] : provided;
    }

    private static List<Symbol> DeclaredBelow(List<Symbol> symbols)
    {
        var first = symbols.Find(symbol => (symbol.Flags & (SymbolFlags.External | SymbolFlags.Local | SymbolFlags.Parameter)) == 0);
        return first == null ? [] : OverloadsOf(first, symbols);
    }

    private static List<Symbol> OverloadsOf(Symbol symbol, List<Symbol> symbols)
    {
        return symbols.FindAll(other => other == symbol
            || !other.Flags.HasFlag(SymbolFlags.External)
            && (other.Position == symbol.Position || other.Kind == SymbolKind.Function && symbol.Kind == SymbolKind.Function));
    }

    /// <summary>
    /// The local called <paramref name="name"/> that is declared below <paramref name="node"/> in a
    /// block around it, for a message about using it too early.
    /// </summary>
    public Symbol? LocalBelow(NodeID node, string name, SymbolArena arena)
    {
        if (!_places.TryGetValue(node, out var place)) return null;

        for (var id = place.Scope; TryGetScope(id, out var scope); id = scope.Parent)
        {
            var symbols = SymbolsOf(SymbolsIn(scope, name) ?? [], arena);
            if (symbols.Find(symbol => symbol.Flags.HasFlag(SymbolFlags.Local) && symbol.Position > place.Position) is { } local) return local;
        }

        return null;
    }

    /// <summary>
    /// Looks up a symbol with the specified name in the specified scope. This method only looks up symbols declared in
    /// the specified scope, and does not look up symbols declared in parent scopes.
    /// </summary>
    /// <param name="scope">The ID of the scope in which to look up the symbol.</param>
    /// <param name="name">The original name of the symbol to look up.</param>
    /// <param name="sym">The output parameter that will contain the unique ID of the symbol with the specified name if it exists in the specified scope; otherwise, an invalid symbol ID.</param>
    /// <returns>true if a symbol with the specified name exists in the specified scope and the output parameter contains its unique ID; otherwise, false.</returns>
    public bool LookupOnlyCurrent(ScopeID scope, string name, out SymID sym)
    {
        if (!TryGetScope(scope, out var sc))
        {
            _diag.Report(TextSpan.Empty, DiagnosticCode.ErrLookingUpInNonExistingScope, name, scope);
            sym = SymID.Invalid;
            return false;
        }

        if (SymbolsIn(sc, name) is { Count: > 0 } syms)
        {
            sym = syms[0];
            return true;
        }

        sym = SymID.Invalid;
        return false;
    }

    /// <summary>The symbols declared under <paramref name="name"/> in <paramref name="scope"/> itself.</summary>
    public List<SymID> LookupInScope(ScopeID scope, string name)
    {
        return TryGetScope(scope, out var declaring) ? SymbolsIn(declaring, name) ?? [] : [];
    }

    /// <summary>
    /// Looks up a symbol with the specified name in the specified scope and its parent scopes. This method looks up
    /// symbols declared in the specified scope first, and if no symbol with the specified name is found, it looks up
    /// symbols declared in the parent scope, and so on, until it reaches the global scope.
    /// </summary>
    /// <param name="scope">The ID of the scope in which to start looking up the symbol. This is the scope in which the symbol reference is located, and is used to determine the visibility of symbols declared in parent scopes.</param>
    /// <param name="name">The original name of the symbol to look up. This is used as the key in the Symbols dictionary to look up the symbol ID(s) associated with the name.</param>
    /// <param name="sym">The output parameter that will contain the unique ID of the symbol with the specified name if it exists in the specified scope or any of its parent scopes; otherwise, an invalid symbol ID.</param>
    /// <returns>true if a symbol with the specified name exists in the specified scope or any of its parent scopes and the output parameter contains its unique ID; otherwise, false.</returns>
    public bool Lookup(ScopeID scope, string name, out SymID sym)
    {
        var currentScope = scope;
        while (currentScope != ScopeID.Invalid)
        {
            if (LookupOnlyCurrent(currentScope, name, out sym))
            {
                return true;
            }

            if (!TryGetScope(currentScope, out var sc))
            {
                _diag.Report(TextSpan.Empty, DiagnosticCode.ErrLookingUpInNonExistingScope, name, currentScope);
                sym = SymID.Invalid;
                return false;
            }

            currentScope = sc.Parent;
        }

        sym = SymID.Invalid;
        return false;
    }

    /// <summary>
    /// Looks up all symbols with the specified name in the specified scope and its parent scopes. This method looks up
    /// symbols declared in the specified scope first, and if no symbol with the specified name is found, it looks up
    /// symbols declared in the parent scope, and so on, until it reaches the global scope. This method returns a list
    /// of symbol IDs associated with the specified name, which can contain multiple symbol IDs in the case of the
    /// discard symbol (_) or in the case of function overloading.
    /// </summary>
    /// <param name="scope">The ID of the scope in which to start looking up the symbols. This is the scope in which the symbol reference is located, and is used to determine the visibility of symbols declared in parent scopes.</param>
    /// <param name="name">The original name of the symbols to look up. This is used as the key in the Symbols dictionary to look up the symbol ID(s) associated with the name.</param>
    /// <returns>A list of unique IDs of the symbols with the specified name that exist in the specified scope or any of its parent scopes. If no symbol with the specified name exists in the specified scope or any of its parent scopes, this method returns an empty list.</returns>
    public List<SymID> LookupAll(ScopeID scope, string name)
    {
        var currentScope = scope;
        while (currentScope != ScopeID.Invalid)
        {
            if (TryGetScope(currentScope, out var sc))
            {
                if (SymbolsIn(sc, name) is { Count: > 0 } currentSyms)
                {
                    return currentSyms;
                }

                currentScope = sc.Parent;
            }
            else
            {
                _diag.Report(TextSpan.Empty, DiagnosticCode.ErrLookingUpInNonExistingScope, name, currentScope);
                return [];
            }
        }

        return [];
    }
    
    /// <summary>
    /// Returns the ID of the parent scope of the specified scope, if any. If the specified scope does not exist in the
    /// scope graph, this method returns false and sets the output parameter to an invalid scope ID.
    /// </summary>
    /// <param name="scope">The ID of the scope for which to find the parent scope.</param>
    /// <param name="parent">The output parameter that will contain the ID of the parent scope if the specified scope exists in the scope graph; otherwise, an invalid scope ID.</param>
    /// <returns>true if the specified scope exists in the scope graph and the output parameter contains the ID of its parent scope; otherwise, false.</returns>
    public bool ParentScope(ScopeID scope, out ScopeID parent)
    {
        parent = ScopeID.Invalid;
        if (!TryGetScope(scope, out var sc))
        {
            _diag.Report(TextSpan.Empty, DiagnosticCode.ErrLookingUpInNonExistingScope, scope);
            return false;
        }

        parent = sc.Parent;
        return true;
    }

    private bool TryGetScope(ScopeID id, out Scope scope)
    {
        if (_byID.TryGetValue(id, out scope!)) return true;
        return Library != null && Library.TryGetScope(id, out scope);
    }

    /// <summary>
    /// The symbols declared under <paramref name="name"/> in <paramref name="scope"/>, or null
    /// when there are none. For the root scope these include the library root's, after this
    /// graph's own, in the order binding both into one scope used to produce. Declarations whose
    /// name is not written yet have nothing to do with each other and with the names that are missing.
    /// </summary>
    private List<SymID>? SymbolsIn(Scope scope, string name)
    {
        if (name.Length == 0) return null;

        var own = scope.GetSymbols(name, out var syms) ? syms : null;
        if (scope.ID != Root || Library == null) return own;

        var shared = Library.TryGetScope(Library.Root, out var libraryRoot) && libraryRoot.GetSymbols(name, out var librarySyms)
            ? librarySyms
            : null;

        if (own == null) return shared;
        if (shared == null) return own;
        return [..own, ..shared];
    }
}

/// <summary>
/// Represents a stack of scopes that can be used during name resolution and other semantic analysis tasks. The scope
/// stack is a simple wrapper around a stack of scope IDs that allows us to keep track of the current scope during
/// traversal of the IR. When we enter a new scope, we push its ID onto the stack, and when we exit a scope, we pop its
/// ID from the stack. This allows us to easily determine the current scope at any point during traversal, and to look
/// up symbols in the current scope and its parent scopes using the scope graph.
/// </summary>
public sealed class ScopeStack
{
    /// <summary>
    /// Returns the ID of the current scope, which is the scope at the top of the stack. If the stack is empty, this
    /// property returns an invalid scope ID.
    /// </summary>
    public ScopeID Current => _stack.Peek();
    
    private readonly Stack<ScopeID> _stack = [];
    
    /// <summary>
    /// Pushes the current scope onto the stack.
    /// </summary>
    /// <param name="scope">The ID of the scope to be pushed onto the stack.</param>
    public void Push(ScopeID scope)
    {
        _stack.Push(scope);
    }
    
    /// <summary>
    /// Pops the current scope from the stack. This is used to exit the current scope and return to the parent scope during traversal of the IR.
    /// </summary>
    public void Pop()
    {
        _stack.Pop();
    }
}