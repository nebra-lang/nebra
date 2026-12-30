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

    /// <summary>Blocks, brackets and operators inside of each other.</summary>
    Levels,
}

internal enum LuaTokenKind { Name, Keyword, Value, Symbol, End }

internal readonly record struct LuaToken(LuaTokenKind Kind, string Text, int Line)
{
    /// <summary>Whether a value may end with the token, so one behind it does not belong to that value unless it is an operator.</summary>
    public bool EndsValue => Kind is LuaTokenKind.Name or LuaTokenKind.Value || Text is ")" or "]" or "}" or "end" or "...";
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

        /// <summary>The values every open bracket holds so far: the function a call is for with its arguments, or the table being filled.</summary>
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

    private readonly List<LuaToken> _tokens;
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

    /// <summary>The first place where <paramref name="lua"/> has more variables or is nested deeper than <paramref name="features"/> allow, if any.</summary>
    public static LuaExcess? Find(string lua, LuaFeatureSet features)
    {
        var limits = new LuaLimits(lua, features);
        while (limits._excess == null && limits.Current.Kind != LuaTokenKind.End) limits.Read();

        var excess = limits._excess;
        return LuaNesting.Find(limits._tokens, features.MostLevels) is { } line && line <= (excess?.Line ?? line) ? new LuaExcess(line, "", LuaExcessKind.Levels, false) : excess;
    }

    private LuaToken Current => _tokens[_position];

    private LuaToken Previous => _position == 0 ? default : _tokens[_position - 1];

    private LuaToken Next => _tokens[Math.Min(_position + 1, _tokens.Count - 1)];

    private void Read()
    {
        if (EndsDeclaration()) Declare();

        var token = Current;
        switch (token.Kind)
        {
            case LuaTokenKind.Keyword:
                ReadKeyword(token.Text);
                return;
            case LuaTokenKind.Name when IsVariable():
                Use(token.Text);
                break;
            case LuaTokenKind.Symbol when token.Text is "(" or "[" or "{":
                _function.Brackets.Push(token.Text);
                _function.Waiting.Push(0);
                if (token.Text == "(" && Previous.EndsValue) AddWaiting(_features.ValuesPerCall + (IsMethodCall() ? 1 : 0));
                else if (token.Text == "{") AddWaiting(1);
                break;
            case LuaTokenKind.Symbol when token.Text == "," && IsInCall():
                AddWaiting(1);
                break;
            case LuaTokenKind.Symbol when token.Text is ")" or "]" or "}" && _function.Brackets.Count > 0:
                if (IsInCall() && Previous.Text != "(") AddWaiting(1);
                _function.Brackets.Pop();
                _function.AllWaiting -= _function.Waiting.Pop();
                break;
        }

        _position++;
    }

    private bool IsInCall() => _function.Brackets.TryPeek(out var bracket) && bracket == "(" && _function.Waiting.Peek() > 0;

    /// <summary>Whether the bracket at the current position starts the arguments of <c>object:method</c>, which waits together with the object.</summary>
    private bool IsMethodCall() => _position > 1 && _tokens[_position - 2].Text == ":";

    private void AddWaiting(int count)
    {
        _function.Waiting.Push(_function.Waiting.Pop() + count);
        _function.AllWaiting += count;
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
        for (_position++; Current.Text is not ("=" or "in") && Current.Kind != LuaTokenKind.End; _position++)
        {
            if (Current.Kind == LuaTokenKind.Name) names.Add(Current.Text);
        }

        var hidden = Current.Text == "in" && _features.HasCloseLocal ? 4 : 3;
        _function.LoopVariables = [.. Enumerable.Repeat(Hidden, hidden), .. names];
        _position++;
    }

    private void ReadFunction()
    {
        var isLocal = Previous.Text == "local";
        var hasReceiver = false;
        for (_position++; Current.Text != "(" && Current.Kind != LuaTokenKind.End; _position++)
        {
            hasReceiver |= Current.Text == ":";
            if (Current.Kind != LuaTokenKind.Name) continue;
            if (isLocal) Add(Current.Text);
            else if (IsVariable()) Use(Current.Text);
        }

        _function = new Function(_function);
        if (hasReceiver) Add("self");
        for (_position++; Current.Text != ")" && Current.Kind != LuaTokenKind.End; _position++)
        {
            if (Current.Kind == LuaTokenKind.Name) Add(Current.Text);
        }

        _position++;
    }

    /// <summary>Whether the values of the last <c>local</c> are complete, so its variables exist from here on.</summary>
    private bool EndsDeclaration()
    {
        if (_function.Declared.Count == 0 || _function.Brackets.Count > _function.DeclaredDepth) return false;
        if (Current.Kind == LuaTokenKind.Keyword) return Current.Text is not ("and" or "or" or "not" or "function") || Current.Text == "function" && Previous.EndsValue;
        return Current.Text is ";" or "::" || Current.Kind is LuaTokenKind.Name && Previous.EndsValue;
    }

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

    private static List<LuaToken> Tokens(string lua)
    {
        var tokens = new List<LuaToken>();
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
            var kind = LuaTokenKind.Symbol;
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
                kind = LuaTokenKind.Name;
            }
            else if (char.IsAsciiDigit(character) || character == '.' && index + 1 < lua.Length && char.IsAsciiDigit(lua[index + 1]))
            {
                index = EndOfNumber(lua, index);
                kind = LuaTokenKind.Value;
            }
            else if (character is '"' or '\'')
            {
                index = TextScanner.EndOfString(lua, index + 1, character, out _);
                kind = LuaTokenKind.Value;
            }
            else if (level >= 0)
            {
                index = TextScanner.EndOfLongBracket(lua, index + level + 2, level, out _);
                kind = LuaTokenKind.Value;
            }
            else
            {
                index += LongSymbols.FirstOrDefault(symbol => string.CompareOrdinal(lua, start, symbol, 0, symbol.Length) == 0)?.Length ?? 1;
            }


            var text = kind == LuaTokenKind.Value ? "" : lua[start..index];
            if (kind == LuaTokenKind.Name && Keywords.Contains(text)) kind = LuaTokenKind.Keyword;
            if (kind == LuaTokenKind.Name && text is "nil" or "true" or "false") kind = LuaTokenKind.Value;
            tokens.Add(new LuaToken(kind, text, line));
            line += lua.AsSpan(start, index - start).Count('\n');
        }

        tokens.Add(new LuaToken(LuaTokenKind.End, "", line));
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
