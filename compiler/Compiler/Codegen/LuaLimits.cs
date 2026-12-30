using Nebra.Syntax;

namespace Nebra.Compiler.Codegen;

/// <summary>What a function has more of than Lua allows.</summary>
internal enum LuaExcessKind
{
    /// <summary>Variables of its own.</summary>
    Locals,

    /// <summary>Variables of the code around it.</summary>
    Upvalues,

    /// <summary>Variables of its own and arguments that wait for a call together.</summary>
    Values,
}

/// <summary>The place where generated Lua holds more variables than Lua allows, by its line counted from 0.</summary>
/// <param name="Name">The variable that is one too many.</param>
/// <param name="IsOfFile">Whether variables on the top level of the file are among the ones that are too many.</param>
internal readonly record struct LuaExcess(int Line, string Name, LuaExcessKind Kind, bool IsOfFile);

/// <summary>
/// Counts the variables of generated Lua the way the compiler of Lua does: the ones a function has
/// at once, also together with the arguments of a call, and the ones it uses of the functions around
/// it. Counting in the output includes everything the compiler adds to the code of the author, such
/// as helpers and temporary variables.
/// </summary>
internal sealed class LuaLimits
{
    public const int MostLocals = 200;

    private const string Environment = LuaEnvironment.Variable;
    private const string Hidden = "(hidden)";

    private readonly record struct Token(TokenKind Kind, string Text, int Line);

    private enum TokenKind { Name, Keyword, Value, Symbol, End }

    private sealed class Variable(string name, bool isOfFile, bool isConstant = false)
    {
        /// <summary>Whether the variable is a <c>&lt;const&gt;</c>, of which Lua keeps none that holds a plain number or text.</summary>
        public bool IsConstant => isConstant;

        public string Name => name;
        public bool IsOfFile => isOfFile;
    }

    private sealed class Function(Function? outer)
    {
        public Function? Outer => outer;
        public bool IsFile => outer is { Outer: null };
        public List<Variable> Locals { get; } = [];
        public HashSet<Variable> Upvalues { get; } = [];
        public Stack<int> Blocks { get; } = [];
        public Stack<string> Brackets { get; } = [];

        /// <summary>The values every open bracket holds so far: the function a call is for and its arguments.</summary>
        public Stack<int> Waiting { get; } = [];
        public int AllWaiting { get; set; }
        public List<string> Declared { get; set; } = [];
        public int DeclaredDepth { get; set; }
        public bool DeclaresConstant { get; set; }
        public List<string> LoopVariables { get; set; } = [];
    }

    /// <summary>The words no Lua version, or not every one, takes as a name; <c>nil</c>, <c>true</c> and <c>false</c> are no names either.</summary>
    internal static readonly HashSet<string> Keywords =
    [
        "and", "break", "do", "else", "elseif", "end", "for", "function", "goto", "if", "in", "local", "not", "or",
        "repeat", "return", "then", "until", "while",
    ];

    /// <summary>Whether Lua reads <paramref name="text"/> as a name.</summary>
    public static bool IsName(string text) =>
        text.Length > 0 && !char.IsAsciiDigit(text[0]) && text.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
        && !Keywords.Contains(text) && text is not ("nil" or "true" or "false");

    private static readonly string[] LongSymbols = ["...", "..", "==", "~=", "<=", ">=", "//", "::", "<<", ">>"];

    private readonly List<Token> _tokens;
    private readonly LuaFeatureSet _features;
    private Function _function = new(null);
    private int _position;
    private LuaExcess? _excess;

    private LuaLimits(string lua, LuaFeatureSet features)
    {
        _tokens = Tokens(lua);
        _features = features;
        _function.Locals.Add(new Variable(Environment, false));
        _function = new Function(_function);
    }

    /// <summary>The first place where <paramref name="lua"/> has more variables than <paramref name="features"/> allow, if any.</summary>
    public static LuaExcess? Find(string lua, LuaFeatureSet features)
    {
        var limits = new LuaLimits(lua, features);
        while (limits._excess == null && limits.Current.Kind != TokenKind.End) limits.Read();
        return limits._excess;
    }

    private Token Current => _tokens[_position];

    private Token Previous => _position == 0 ? default : _tokens[_position - 1];

    private Token Next => _tokens[Math.Min(_position + 1, _tokens.Count - 1)];

    private void Read()
    {
        if (EndsDeclaration()) Declare();

        var token = Current;
        switch (token.Kind)
        {
            case TokenKind.Keyword:
                ReadKeyword(token.Text);
                return;
            case TokenKind.Name when IsVariable():
                Use(token.Text);
                break;
            case TokenKind.Symbol when token.Text is "(" or "[" or "{":
                var isCall = token.Text == "(" && EndsValue(Previous);
                _function.Brackets.Push(token.Text);
                _function.Waiting.Push(isCall ? 1 : 0);
                _function.AllWaiting += isCall ? 1 : 0;
                break;
            case TokenKind.Symbol when token.Text == "," && _function.Waiting.TryPeek(out var waiting) && waiting > 0:
                AddWaiting();
                break;
            case TokenKind.Symbol when token.Text is ")" or "]" or "}" && _function.Brackets.TryPop(out _):
                if (_function.Waiting.Peek() > 0 && Previous.Text != "(") AddWaiting();
                _function.AllWaiting -= _function.Waiting.Pop();
                break;
        }

        _position++;
    }

    private void AddWaiting()
    {
        _function.Waiting.Push(_function.Waiting.Pop() + 1);
        _function.AllWaiting++;
        if (_function.AllWaiting <= _features.MostValues - MostLocals) return;
        if (_function.AllWaiting + _function.Locals.Count(variable => !variable.IsConstant) > _features.MostValues)
            _excess ??= new LuaExcess(Current.Line, "", LuaExcessKind.Values, _function.IsFile);
    }

    private void ReadKeyword(string keyword)
    {
        switch (keyword)
        {
            case "local":
                ReadLocal();
                return;
            case "for":
                ReadLoop();
                return;
            case "function":
                ReadFunction();
                return;
            case "do":
                _function.Blocks.Push(_function.Locals.Count);
                foreach (var name in _function.LoopVariables) Add(name);
                _function.LoopVariables = [];
                break;
            case "then" or "repeat":
                _function.Blocks.Push(_function.Locals.Count);
                break;
            case "else":
                CloseBlock();
                _function.Blocks.Push(_function.Locals.Count);
                break;
            case "elseif" or "until":
                CloseBlock();
                break;
            case "end" when _function.Blocks.Count > 0:
                CloseBlock();
                break;
            case "end" when _function.Outer?.Outer != null:
                _function = _function.Outer;
                break;
            case "goto":
                _position++;
                break;
        }

        _position++;
    }

    private void CloseBlock()
    {
        if (!_function.Blocks.TryPop(out var count)) return;
        _function.Locals.RemoveRange(count, _function.Locals.Count - count);
    }

    private void ReadLocal()
    {
        _position++;
        if (Current.Text == "function") return;

        var names = new List<string> { Current.Text };
        _position++;
        var isConstant = false;
        while (Current.Text is "," or "<")
        {
            if (Current.Text == ",") names.Add(Next.Text);
            else isConstant |= Next.Text == "const";
            _position += Current.Text == "," ? 2 : 3;
        }

        _function.Declared = names;
        _function.DeclaresConstant = isConstant;
        _function.DeclaredDepth = _function.Brackets.Count;
        if (Current.Text == "=") _position++;
        else Declare();
    }

    private void ReadLoop()
    {
        var names = new List<string>();
        for (_position++; Current.Text is not ("=" or "in") && Current.Kind != TokenKind.End; _position++)
        {
            if (Current.Kind == TokenKind.Name) names.Add(Current.Text);
        }

        var hidden = Current.Text == "in" && _features.HasCloseLocal ? 4 : 3;
        _function.LoopVariables = [.. Enumerable.Repeat(Hidden, hidden), .. names];
        _position++;
    }

    private void ReadFunction()
    {
        var isLocal = Previous.Text == "local";
        var hasReceiver = false;
        for (_position++; Current.Text != "(" && Current.Kind != TokenKind.End; _position++)
        {
            hasReceiver |= Current.Text == ":";
            if (Current.Kind != TokenKind.Name) continue;
            if (isLocal) Add(Current.Text);
            else if (IsVariable()) Use(Current.Text);
        }

        _function = new Function(_function);
        if (hasReceiver) Add("self");
        for (_position++; Current.Text != ")" && Current.Kind != TokenKind.End; _position++)
        {
            if (Current.Kind == TokenKind.Name) Add(Current.Text);
        }

        _position++;
    }

    /// <summary>Whether the values of the last <c>local</c> are complete, so its variables exist from here on.</summary>
    private bool EndsDeclaration()
    {
        if (_function.Declared.Count == 0 || _function.Brackets.Count > _function.DeclaredDepth) return false;
        if (Current.Kind == TokenKind.Keyword) return Current.Text is not ("and" or "or" or "not" or "function") || Current.Text == "function" && EndsValue(Previous);
        return Current.Text is ";" or "::" || Current.Kind is TokenKind.Name && EndsValue(Previous);
    }

    private static bool EndsValue(Token token) =>
        token.Kind is TokenKind.Name or TokenKind.Value || token.Text is ")" or "]" or "}" or "end" or "...";

    private void Declare()
    {
        var names = _function.Declared;
        _function.Declared = [];
        foreach (var name in names) Add(name, _function.DeclaresConstant);
    }

    private void Add(string name, bool isConstant = false)
    {
        _function.Locals.Add(new Variable(name, _function.IsFile, isConstant));
        if (_function.Locals.Count > MostLocals) _excess ??= new LuaExcess(Current.Line, name, LuaExcessKind.Locals, _function.IsFile);
    }

    /// <summary>Whether the name at the current position is a variable, not a member, a label or the key of a table field.</summary>
    private bool IsVariable()
    {
        if (Previous.Text is "." or ":" or "::") return false;
        return !(Next.Text == "=" && _function.Brackets.TryPeek(out var bracket) && bracket == "{" && Previous.Text is "{" or "," or ";");
    }

    private void Use(string name)
    {
        var owner = _function;
        Variable? variable = null;
        while (owner != null && (variable = owner.Locals.FindLast(candidate => candidate.Name == name)) == null) owner = owner.Outer;

        if (variable != null) UseFrom(owner!, variable);
        else if (_features.HasEnvironmentVariable) Use(Environment);
    }

    private void UseFrom(Function owner, Variable variable)
    {
        for (var function = _function; function != owner; function = function.Outer!)
        {
            function.Upvalues.Add(variable);
            if (function.Upvalues.Count > _features.MostUpvalues) _excess ??= new LuaExcess(Current.Line, variable.Name, LuaExcessKind.Upvalues, function.Upvalues.Any(used => used.IsOfFile));
        }
    }

    private static List<Token> Tokens(string lua)
    {
        var tokens = new List<Token>();
        var line = 0;
        for (var index = 0; index < lua.Length;)
        {
            var character = lua[index];
            if (character == '\n') line++;
            if (char.IsWhiteSpace(character))
            {
                index++;
                continue;
            }

            var start = index;
            var kind = TokenKind.Symbol;
            var level = character == '[' ? TextScanner.LongBracketLevel(lua, index) : -1;
            if (character == '-' && lua.AsSpan(index).StartsWith("--"))
            {
                level = TextScanner.LongBracketLevel(lua, index + 2);
                index = level < 0 ? TextScanner.EndOfLine(lua, index) : TextScanner.EndOfLongBracket(lua, index + level + 4, level, out _);
                line += lua.AsSpan(start, index - start).Count('\n');
                continue;
            }

            if (char.IsAsciiLetter(character) || character == '_')
            {
                while (index < lua.Length && (char.IsAsciiLetterOrDigit(lua[index]) || lua[index] == '_')) index++;
                kind = TokenKind.Name;
            }
            else if (char.IsAsciiDigit(character) || character == '.' && index + 1 < lua.Length && char.IsAsciiDigit(lua[index + 1]))
            {
                index = EndOfNumber(lua, index);
                kind = TokenKind.Value;
            }
            else if (character is '"' or '\'')
            {
                index = TextScanner.EndOfString(lua, index + 1, character, out _);
                kind = TokenKind.Value;
            }
            else if (level >= 0)
            {
                index = TextScanner.EndOfLongBracket(lua, index + level + 2, level, out _);
                kind = TokenKind.Value;
            }
            else
            {
                index += LongSymbols.FirstOrDefault(symbol => string.CompareOrdinal(lua, start, symbol, 0, symbol.Length) == 0)?.Length ?? 1;
            }


            var text = kind == TokenKind.Value ? "" : lua[start..index];
            if (kind == TokenKind.Name && Keywords.Contains(text)) kind = TokenKind.Keyword;
            if (kind == TokenKind.Name && text is "nil" or "true" or "false") kind = TokenKind.Value;
            tokens.Add(new Token(kind, text, line));
            line += lua.AsSpan(start, index - start).Count('\n');
        }

        tokens.Add(new Token(TokenKind.End, "", line));
        return tokens;
    }

    private static int EndOfNumber(string lua, int start)
    {
        var index = start;
        while (index < lua.Length && (char.IsAsciiLetterOrDigit(lua[index]) || lua[index] == '.' || lua[index] is '+' or '-' && IsExponent(lua, start, index - 1))) index++;
        return index;
    }

    private static bool IsExponent(string lua, int start, int index)
    {
        var isHexadecimal = lua.AsSpan(start).StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return isHexadecimal ? lua[index] is 'p' or 'P' : lua[index] is 'e' or 'E';
    }
}
