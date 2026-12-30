using System.Text;
using Nebra.Configuration;

namespace Nebra.Compiler.Codegen;

public sealed class LuaGenerator(Config config)
{
    /// <summary>The statements an expression needs to run before the statement it is part of.</summary>
    private sealed class PendingStatements
    {
        public OutputBuffer? Statements { get; set; }
    }

    private readonly StringBuilder _preamble = new();
    private readonly Dictionary<string, string> _helperNames = new();
    private readonly Dictionary<string, string> _internalNames = new();
    private readonly HashSet<string> _temporaries = [];
    private readonly OutputBuffer _body = new();
    private OutputBuffer? _capture;
    private PendingStatements? _pending;
    private HashSet<string> _userNames = [];
    private HashSet<string> _shadowedGlobals = [];
    private int _indent;
    private int _statementIndent;
    private int _blockStart;
    private int _sourceLine;
    private bool _isForeign;
    private bool _lineStart = true;
    private int _tempCounter;

    public LuaVersion Target => config.Target;
    public LuaFeatureSet Features { get; } = LuaFeatureSet.For(config.Target);

    private OutputBuffer Current => _capture ?? _body;

    public string Finish()
    {
        var output = new StringBuilder();
        if (_preamble.Length > 0)
        {
            output.Append(_preamble);
            output.Append('\n');
        }
        output.Append(_body);
        return output.ToString();
    }

    /// <summary>Records that the code written from here on comes from line <paramref name="sourceLine"/> of the source.</summary>
    public void MarkSourceLine(int sourceLine)
    {
        if (!_isForeign) _sourceLine = sourceLine;
        Current.MarkSourceLine(_sourceLine);
    }

    /// <summary>Runs <paramref name="write"/> for statements copied from another file, which come from no line of this one.</summary>
    public void WithoutSourceLines(Action write)
    {
        var (sourceLine, isForeign) = (_sourceLine, _isForeign);
        MarkSourceLine(0);
        _isForeign = true;
        write();
        _isForeign = isForeign;
        MarkSourceLine(sourceLine);
    }

    /// <summary>
    /// Runs <paramref name="produce"/> for a part of a statement that starts on line
    /// <paramref name="sourceLine"/>, which the statements it needs before the expression then come from.
    /// </summary>
    public T AtSourceLine<T>(int sourceLine, Func<T> produce)
    {
        var enclosing = _sourceLine;
        if (sourceLine > 0 && !_isForeign) _sourceLine = sourceLine;
        var result = produce();
        _sourceLine = enclosing;
        return result;
    }

    /// <summary>
    /// The source line of every line <see cref="Finish"/> returns, in order, 0 for a line that
    /// comes from no source. A line carries on the source line before it, as one statement can
    /// expand over several lines.
    /// </summary>
    public int[] SourceLineMap()
    {
        var bodyOffset = _preamble.Length == 0 ? 0 : _preamble.ToString().Count(character => character == '\n') + 1;
        var map = new int[bodyOffset + _body.Line + 1];
        var sourceLines = _body.SourceLines;

        for (var index = 0; index < sourceLines.Count; index++)
        {
            var end = index + 1 < sourceLines.Count ? sourceLines[index + 1].GeneratedLine : _body.Line + 1;
            Array.Fill(map, sourceLines[index].SourceLine, bodyOffset + sourceLines[index].GeneratedLine, end - sourceLines[index].GeneratedLine);
        }

        return map;
    }

    #region Writing

    public void Write(string text)
    {
        if (text.Length == 0) return;
        WriteIndentation();
        Current.Append(text);
    }

    public void Write(LuaCode code)
    {
        if (code.Length == 0) return;
        WriteIndentation();
        code.WriteTo(Current);
    }

    private void WriteIndentation()
    {
        if (!_lineStart) return;
        Current.Append(new string('\t', _indent));
        _lineStart = false;
    }

    public void WriteLine(string text)
    {
        Write(text);
        NewLine();
    }

    public void NewLine()
    {
        Current.Append("\n");
        _lineStart = true;
    }

    /// <summary>Ends a simple statement, with a semicolon when the configuration asks for one.</summary>
    public void EndStatement()
    {
        if (config.Code.Semicolons == Policy.Required) Write(";");
        NewLine();
    }

    /// <summary>Writes a simple statement and ends it as <see cref="EndStatement"/> does.</summary>
    public void WriteStatement(LuaCode code)
    {
        if (code[0] == '(' && !IsAtBlockStart()) Write(";");
        Write(code);
        EndStatement();
    }

    /// <summary>A place between two statements, which <see cref="InsertStatement"/> comes back to.</summary>
    public readonly record struct Position(int Index, int Line, int Indent);

    /// <summary>The place in front of the statement written next.</summary>
    public Position NextStatement => new(Current.Length, Current.Line, _indent);

    /// <summary>
    /// Writes a simple statement at a place passed before in the text being written, which comes
    /// from line <paramref name="sourceLine"/> of the source if one is given. What follows it was
    /// written as the start of a block, so a parenthesis there is separated from it now.
    /// </summary>
    public void InsertStatement(Position position, string text, int? sourceLine = null)
    {
        var indentation = new string('\t', position.Indent);
        var isRequired = config.Code.Semicolons == Policy.Required;
        var next = position.Index;
        while (next < Current.Length && char.IsWhiteSpace(Current[next])) next++;
        if (!isRequired && next < Current.Length && Current[next] == '(') Current.Insert(next, position.Line, ";");
        Current.Insert(position.Index, position.Line, indentation + text + (isRequired ? ";\n" : "\n"), sourceLine);
    }

    /// <summary>Opens a block of statements below what was written last, such as <c>do</c> or the header of a function.</summary>
    public void Indent()
    {
        _statementIndent = ++_indent;
        _blockStart = Current.Length;
    }

    public void Dedent()
    {
        _statementIndent = --_indent;
    }

    /// <summary>Writes the lines of an expression, such as the fields of a table, one level deeper.</summary>
    public void Deeper(Action write)
    {
        _indent++;
        write();
        _indent--;
    }

    #endregion

    #region Statements and expressions

    /// <summary>
    /// Writes a simple statement with <paramref name="write"/>, which may turn out to write
    /// nothing, and ends it. The statements its expressions need go in front of it. If those
    /// declare variables, all of it is closed in a block unless <paramref name="keepsScope"/>.
    /// </summary>
    public void Statement(Action write, bool keepsScope = false)
    {
        var text = Isolate(() => Capture(write), out var prerequisites);
        var closes = prerequisites is { DeclaresLocals: true } && !keepsScope;
        if (closes) BeginBlock("do");
        if (prerequisites != null) Place(prerequisites, closes ? 1 : 0);

        if (text.Length > 0)
        {
            if (text[0] == '(' && !IsAtBlockStart()) Write(";");
            WriteIndentation();
            Current.Append(closes ? Indented(text, 1) : text);
            EndStatement();
        }

        if (closes) EndBlock();
    }

    /// <summary>
    /// Writes the statements an expression needs in front of the compound statement using it,
    /// inside a block of their own if they declare variables, and returns whether it opened one.
    /// <see cref="CloseScope"/> ends the block after the statement.
    /// </summary>
    public bool OpenScope(OutputBuffer? prerequisites, bool keepsScope = false)
    {
        if (prerequisites == null) return false;
        var opens = prerequisites.DeclaresLocals && !keepsScope;
        if (opens) BeginBlock("do");
        Place(prerequisites, opens ? 1 : 0);
        return opens;
    }

    public void CloseScope(bool isOpen)
    {
        if (isOpen) EndBlock();
    }

    /// <summary>
    /// Runs <paramref name="produce"/> and hands out the statements the expressions it writes need
    /// to run before them, instead of adding those to the ones of the surrounding expression.
    /// </summary>
    public T Isolate<T>(Func<T> produce, out OutputBuffer? prerequisites)
    {
        var enclosing = _pending;
        _pending = new PendingStatements();
        var result = produce();
        prerequisites = _pending.Statements;
        _pending = enclosing;
        return result;
    }

    /// <summary>
    /// Writes whole statements with <paramref name="write"/> that have to run before the
    /// expression being written.
    /// </summary>
    public void Prerequisite(Action write)
    {
        if (_pending == null)
            throw new InvalidOperationException("An expression needs statements before it, but no statement is being written.");

        var pending = _pending;
        var (capture, indent, lineStart, blockStart, sourceLine) = (_capture, _indent, _lineStart, _blockStart, _sourceLine);
        _capture = pending.Statements ??= new OutputBuffer();
        _pending = null;
        _indent = _statementIndent;
        _lineStart = true;
        _blockStart = 0;
        _capture.MarkSourceLine(_sourceLine);

        write();

        (_capture, _indent, _lineStart, _blockStart, _sourceLine) = (capture, indent, lineStart, blockStart, sourceLine);
        _pending = pending;
    }

    /// <summary>Adds statements <see cref="Isolate{T}"/> handed out to those of the expression being written.</summary>
    public void Prerequisite(OutputBuffer statements)
    {
        Prerequisite(() => Place(statements));
        _pending!.Statements!.DeclaredLocals += statements.DeclaredLocals;
    }

    /// <summary>
    /// Declares a variable before the expression being written, holding <paramref name="value"/>
    /// if one is given.
    /// </summary>
    public void DeclareBefore(string name, LuaCode? value = null)
    {
        Prerequisite(() =>
        {
            Write("local " + name);
            if (value != null)
            {
                Write(" = ");
                Write(value.Value);
            }
            EndStatement();
        });
        _pending!.Statements!.DeclaredLocals++;
    }

    /// <summary>Returns what <paramref name="write"/> writes in the middle of a line instead of adding it to the output.</summary>
    public OutputBuffer Capture(Action write)
    {
        var (capture, indent, statementIndent, lineStart, blockStart, sourceLine) = (_capture, _indent, _statementIndent, _lineStart, _blockStart, _sourceLine);
        var buffer = new OutputBuffer();
        _capture = buffer;
        _lineStart = false;
        _blockStart = 0;

        write();

        (_capture, _indent, _statementIndent, _lineStart, _blockStart, _sourceLine) = (capture, indent, statementIndent, lineStart, blockStart, sourceLine);
        return buffer;
    }

    /// <summary>
    /// Adds whole statements written before, <paramref name="deeper"/> levels deeper than they were
    /// written. What follows them comes from the source line that was marked last.
    /// </summary>
    public void Place(OutputBuffer statements, int deeper = 0)
    {
        var start = 0;
        while (start < statements.Length && char.IsWhiteSpace(statements[start])) start++;
        if (start < statements.Length && statements[start] == '(' && !IsAtBlockStart()) statements.Insert(start, 0, ";");

        if (deeper > 0) Current.Append(new string('\t', deeper));
        Current.Append(Indented(statements, deeper));
        Current.MarkSourceLine(_sourceLine);
        _lineStart = true;
    }

    /// <summary>
    /// Adds text captured from the middle of a line on that ends in whole lines, such as the body
    /// of a function after its header.
    /// </summary>
    public void AppendLines(OutputBuffer text)
    {
        Current.Append(text);
        _lineStart = true;
    }

    /// <summary>
    /// Whether nothing or only a <c>;</c> stands before the statement about to be written. Lua reads
    /// a statement opening with a parenthesis as a call of whatever the one before it ended with, so
    /// it is separated from it, but Lua 5.1 allows no <c>;</c> on its own.
    /// </summary>
    private bool IsAtBlockStart()
    {
        for (var index = Current.Length - 1; index >= _blockStart; index--)
        {
            if (!char.IsWhiteSpace(Current[index])) return Current[index] == ';';
        }

        return true;
    }

    /// <summary>The same text with every line but the first moved <paramref name="deeper"/> levels in.</summary>
    private OutputBuffer Indented(OutputBuffer text, int deeper)
    {
        if (deeper == 0 || text.Line == 0) return text;

        var indentation = new string('\t', deeper);
        var indented = new OutputBuffer();
        var lines = text.ToString().Split('\n');
        var sourceLines = text.SourceLines;
        var next = 0;
        for (var line = 0; line < lines.Length; line++)
        {
            if (line > 0) indented.Append("\n");
            while (next < sourceLines.Count && sourceLines[next].GeneratedLine == line)
                indented.MarkSourceLine(sourceLines[next++].SourceLine);
            if (lines[line].Length > 0) indented.Append(line > 0 ? indentation + lines[line] : lines[line]);
        }

        return indented;
    }

    #endregion

    #region Preamble / Helpers

    /// <summary>
    /// The name of a helper function or variable, written to the top of the chunk by
    /// <paramref name="helperFactory"/> when it is asked for the first time.
    /// </summary>
    public string RequireHelper(string key, Func<string, string> helperFactory)
    {
        if (_helperNames.TryGetValue(key, out var existing))
            return existing;

        var name = InternalName("__nebra_" + key);
        _helperNames[key] = name;
        _preamble.Append(helperFactory(name)).Append('\n');
        return name;
    }

    #endregion

    #region Names

    /// <summary>
    /// Tells the generator every name the file uses, which generated names must not repeat, and
    /// those it declares itself.
    /// </summary>
    public void ReserveUserNames(HashSet<string> names, HashSet<string> declared)
    {
        _userNames = names;
        _shadowedGlobals = declared;
    }

    /// <summary>
    /// The name reaching Lua's global <paramref name="name"/>, such as <c>type</c>: the name itself,
    /// or an alias bound at the top of the chunk when the file declares that name for itself.
    /// </summary>
    public string Global(string name)
    {
        return HasOtherGlobals || _shadowedGlobals.Contains(name)
            ? RequireHelper("global_" + name, alias => $"local {alias} = {name};")
            : name;
    }

    /// <summary>Whether parts of the file run with other globals than those the chunk starts with.</summary>
    public bool HasOtherGlobals { get; set; }

    /// <summary>Whether the file declares <paramref name="name"/> for itself.</summary>
    public bool IsDeclared(string name) => _shadowedGlobals.Contains(name);

    /// <summary>
    /// Gives the code of the file an <c>_ENV</c> of its own, so that one it assigns does not change
    /// what the helpers at the top of the chunk find.
    /// </summary>
    public void SeparateEnvironment()
    {
        if (_preamble.Length > 0) _preamble.Append($"local {LuaEnvironment.Variable} = {LuaEnvironment.Variable};\n");
    }

    /// <summary>Whether the file uses <paramref name="name"/> itself.</summary>
    public bool IsUserName(string name) => _userNames.Contains(name);

    /// <summary>A name for a variable generated code declares, changed when the file uses it too.</summary>
    public string InternalName(string name)
    {
        if (_internalNames.TryGetValue(name, out var existing)) return existing;

        var candidate = name;
        for (var suffix = 1; _userNames.Contains(candidate); suffix++) candidate = $"{name}_{suffix}";
        _internalNames[name] = candidate;
        return candidate;
    }

    /// <summary>A name no other variable of the file has.</summary>
    public string FreshName(string prefix)
    {
        string name;
        do name = prefix + _tempCounter++;
        while (_userNames.Contains(name));

        return name;
    }

    /// <summary>
    /// A <see cref="FreshName"/> for a variable that holds one value of an expression and keeps it.
    /// A variable of the author that gets another name is none of these, as the code goes on changing it.
    /// </summary>
    public string FreshTemp()
    {
        var name = FreshName("_t");
        _temporaries.Add(name);
        return name;
    }

    /// <summary>Whether <paramref name="text"/> is a name <see cref="FreshTemp"/> returned.</summary>
    public bool IsTemporary(string text) => _temporaries.Contains(text);

    #endregion

    #region Freeze Helpers

    public string GetFreezeHelper()
    {
        var metatable = RequireHelper("frozen", name =>
            $"local {name} = {{ __newindex = function() error(\"attempt to modify frozen table\", 2) end }}");
        return RequireHelper("freeze", name =>
            $"local function {name}(t) return setmetatable(t, {metatable}) end");
    }

    #endregion

    #region Index Base Helpers

    /// <summary>What the first element of a list is counted as in the code that is written, which may come from the author of a package.</summary>
    public int IndexBase { get; set; } = config.Code.IndexBase;

    /// <summary>The key of a helper that depends on <see cref="IndexBase"/>, which has a variant for each base the file mixes.</summary>
    private string ForIndexBase(string key) => IndexBase == config.Code.IndexBase ? key : $"{key}_{IndexBase}";

    /// <summary>
    /// A helper turning a key of unknown type into the one Lua uses: a number is shifted by the
    /// configured index base, anything else stays as it is.
    /// </summary>
    public string GetKeyHelper()
    {
        return RequireHelper(ForIndexBase("key"), name =>
            $"local function {name}(k) if type(k) == \"number\" then return k + {1 - IndexBase} end return k end");
    }

    /// <summary>A helper building the array of every number from its first argument up to its second.</summary>
    public string GetRangeHelper()
    {
        return RequireHelper("range", name =>
            $"local function {name}(first, last) local t = {{}} for i = first, last do t[#t + 1] = i end return t end");
    }

    /// <summary>
    /// A function a loop over a value of unknown type starts through: a table with an
    /// <c>iterator()</c> method is iterated through it, anything else is used as it is. The method is
    /// looked up beside the <c>operator []</c> of a class, which knows no such key.
    /// </summary>
    public string GetIterateHelper()
    {
        var classOf = GetClassOfHelper();
        return RequireHelper("iterate", name => string.Join("\n",
            $"local function {name}(v)",
            "  if type(v) ~= \"table\" then return v end",
            $"  local class, iterator = {classOf}(v), rawget(v, \"iterator\")",
            "  if iterator == nil then iterator = (class and class.__op_index and class or v).iterator end",
            "  if type(iterator) == \"function\" then return iterator(v) end",
            "  return v",
            "end"));
    }

    /// <summary>An <c>ipairs</c> counting from the configured index base, for uses other than the header of a loop.</summary>
    public string GetIpairsHelper()
    {
        if (IndexBase == 1) return Global("ipairs");

        var next = RequireHelper(ForIndexBase("ipairs_next"), name =>
            $"local function {name}(t, i) i = i + 1 local v = t[i + {1 - IndexBase}] if v ~= nil then return i, v end end");
        return RequireHelper(ForIndexBase("ipairs"), name =>
            $"local function {name}(t) return {next}, t, {IndexBase - 1} end");
    }

    #endregion

    #region Import Helpers

    /// <summary>
    /// The Lua loading a module, as the configured import statement writes it, with what
    /// <paramref name="global"/> gives for the name of a global it uses, such as <c>require</c>.
    /// </summary>
    public string ImportExpression(string modulePath, Func<string, string> global)
    {
        if (modulePath.EndsWith(".neb", StringComparison.OrdinalIgnoreCase))
            modulePath = modulePath[..^4];
        modulePath += config.Code.ImportExtension;
        return LuaTemplate.WithGlobals(config.Code.ImportStatement, global).Replace("%s", IR.LuaString.Quote(modulePath));
    }

    #endregion

    #region Operator Mapping

    public string BinaryOpToLua(IR.BinaryOp op)
    {
        return op switch
        {
            IR.BinaryOp.Add => "+",
            IR.BinaryOp.Sub => "-",
            IR.BinaryOp.Mul => "*",
            IR.BinaryOp.Div => "/",
            IR.BinaryOp.FloorDiv => "//",
            IR.BinaryOp.Mod => "%",
            IR.BinaryOp.Pow => "^",
            IR.BinaryOp.Concat => "..",
            IR.BinaryOp.Eq => "==",
            IR.BinaryOp.Neq => "~=",
            IR.BinaryOp.Lt => "<",
            IR.BinaryOp.Gt => ">",
            IR.BinaryOp.Lte => "<=",
            IR.BinaryOp.Gte => ">=",
            IR.BinaryOp.And => "and",
            IR.BinaryOp.Or => "or",
            IR.BinaryOp.BitwiseAnd => Features.BitwiseStyle switch
            {
                BitwiseStyle.Operator => "&",
                BitwiseStyle.BitLib => "bit.band",
                _ => ""
            },
            IR.BinaryOp.BitwiseOr => Features.BitwiseStyle switch
            {
                BitwiseStyle.Operator => "|",
                BitwiseStyle.BitLib => "bit.bor",
                _ => ""
            },
            IR.BinaryOp.BitwiseXor => Features.BitwiseStyle switch
            {
                BitwiseStyle.Operator => "~",
                BitwiseStyle.BitLib => "bit.bxor",
                _ => ""
            },
            IR.BinaryOp.LShift => Features.BitwiseStyle switch
            {
                BitwiseStyle.Operator => "<<",
                BitwiseStyle.BitLib => "bit.lshift",
                _ => ""
            },
            IR.BinaryOp.RShift => Features.BitwiseStyle switch
            {
                BitwiseStyle.Operator => ">>",
                BitwiseStyle.BitLib => "bit.rshift",
                _ => ""
            },
            _ => "?"
        };
    }

    public string UnaryOpToLua(IR.UnaryOp op)
    {
        return op switch
        {
            IR.UnaryOp.Negate => "-",
            IR.UnaryOp.LogicalNot => "not ",
            IR.UnaryOp.Length => "#",
            IR.UnaryOp.BitwiseNot => Features.BitwiseStyle switch
            {
                BitwiseStyle.Operator => "~",
                BitwiseStyle.BitLib => "bit.bnot",
                _ => ""
            },
            _ => "?"
        };
    }

    public bool IsBitwiseOp(IR.BinaryOp op) =>
        op is IR.BinaryOp.BitwiseAnd or IR.BinaryOp.BitwiseOr or IR.BinaryOp.BitwiseXor
            or IR.BinaryOp.LShift or IR.BinaryOp.RShift;

    /// <summary>The operator the configuration makes join strings, besides <c>..</c>, if it names one.</summary>
    public static IR.BinaryOp? ConcatOperator(Config config) => config.Code.ConcatOperator switch
    {
        "+" => IR.BinaryOp.Add,
        "-" => IR.BinaryOp.Sub,
        "*" => IR.BinaryOp.Mul,
        "/" => IR.BinaryOp.Div,
        "//" => IR.BinaryOp.FloorDiv,
        "%" => IR.BinaryOp.Mod,
        "^" => IR.BinaryOp.Pow,
        ".." => IR.BinaryOp.Concat,
        _ => null,
    };

    #endregion

    #region Defer Helpers

    /// <summary>
    /// Records a call on a function's defer list with the function and arguments it has now.
    /// </summary>
    public string GetDeferHelper()
    {
        return RequireHelper("defer", name =>
            $"local function {name}(list, fn, ...) local n = select(\"#\", ...) local args = {{ ... }} " +
            $"list[#list + 1] = function() return fn({UnpackFunction}(args, 1, n)) end end");
    }

    /// <summary>
    /// Runs a function's defer list in reverse once its body ended, then returns what the body
    /// returned or raises the last error raised by it or by a deferred call.
    /// </summary>
    public string GetDeferFinishHelper()
    {
        return RequireHelper("finish_defers", name =>
            $"local function {name}(list, ok, ...) local problem = (...) " +
            $"for i = #list, 1, -1 do local done, raised = pcall(list[i]) if not done then ok, problem = false, raised end end " +
            $"if not ok then error(problem, 0) end return ... end");
    }

    /// <summary>
    /// A helper running a try statement: the body under <c>pcall</c>, then the catch clause under
    /// <c>pcall</c> if the body raised, then the finally block, after which a remaining error is
    /// raised again. A body or catch clause returning from the enclosing function returns the
    /// marker <c>&lt;name&gt;_return</c> first, and the helper hands the returned values on in a table.
    /// </summary>
    public string GetTryHelper()
    {
        var (pack, marker) = (GetPackHelper(), GetReturnMarker());
        return RequireHelper("try", name => string.Join("\n",
            $"local function {name}(body, handler, finalizer, swallow, ...)",
            $"  local result = {pack}(pcall(body, ...))",
            $"  if not result[1] and handler then result = {pack}(pcall(handler, result[2], ...))",
            "  elseif not result[1] and swallow then result = { n = 1, true } end",
            "  if finalizer then finalizer(...) end",
            "  if not result[1] then error(result[2], 0) end",
            $"  if rawequal(result[2], {marker}) then return {{ n = result.n - 2, {UnpackFunction}(result, 3, result.n) }} end",
            "end"));
    }

    /// <summary>
    /// The value a block running in a function of its own returns before the values of a
    /// <c>return</c> in it, which tells them from the end of the block.
    /// </summary>
    public string GetReturnMarker() => RequireHelper("try_return", name => $"local {name} = {{}}");

    private string GetPackHelper() =>
        RequireHelper("pack", name => $"local function {name}(...) return {{ n = select(\"#\", ...), ... }} end");

    /// <summary>
    /// A helper running the rest of a block and closing a <c>&lt;close&gt;</c> variable after it,
    /// for targets where Lua does not: through <c>__close</c>, or by closing a file, which has no
    /// such metamethod there. It returns what the block returned, or the number of a jump out of it.
    /// </summary>
    public string GetCloseHelper()
    {
        var (pack, marker, metamethod) = (GetPackHelper(), GetReturnMarker(), GetMetamethodHelper());
        return RequireHelper("close", name => string.Join("\n",
            $"local function {name}(value, body, ...)",
            $"  local close = value and {metamethod}(value, \"__close\")",
            "  if value and not close then",
            "    if not (io and io.type(value)) then error(\"variable got a non-closable value\", 2) end",
            "    close = function() if io.type(value) == \"file\" then value:close() end end",
            "  end",
            $"  local result = {pack}(pcall(body, ...))",
            "  if close then close(value, not result[1] and result[2] or nil) end",
            "  if not result[1] then error(result[2], 0) end",
            $"  if rawequal(result[2], {marker}) then return {{ n = result.n - 2, {UnpackFunction}(result, 3, result.n) }} end",
            "  return result[2]",
            "end"));
    }

    /// <summary>Whether the program puts something in the place of unpack, which the helpers do not go through.</summary>
    public bool KeepsUnpack { get; set; }

    /// <summary>How helpers call unpack. Lua for a version without <c>table.unpack</c> also runs on those that have only that.</summary>
    private string UnpackFunction => KeepsUnpack || !Features.HasTableUnpack ? GetUnpackHelper() : "table.unpack";

    #endregion

    #region Async Helpers

    /// <summary>
    /// A weak table shared by every module holding the callbacks <see cref="GetAsyncHelper"/> hands
    /// to the functions it awaits. An async function called with one of them reports an error by
    /// calling it with the table itself first, so the error is raised where it was awaited.
    /// </summary>
    private string GetAsyncStepsHelper()
    {
        return RequireHelper("async_steps", name =>
            $"local {name} = _G.__nebra_async_steps or setmetatable({{}}, {{ __mode = \"k\" }}) " +
            $"_G.__nebra_async_steps = {name};");
    }

    /// <summary>
    /// A helper running the body of an async function as a coroutine. Every await yields the call
    /// to make, which is called with a callback resuming the coroutine. A callback called before
    /// that call returned only leaves its values, and the coroutine is resumed after it, so
    /// awaiting in a loop does not nest one call in the other. Only the first call of a callback
    /// counts: an event may go on calling it while the function waits for something else. A
    /// coroutine that ended with an error leaves its <c>&lt;close&gt;</c> variables open where Lua
    /// has them, so they are closed here.
    /// </summary>
    public string GetAsyncHelper()
    {
        var steps = GetAsyncStepsHelper();
        var invoke = Features.CanYieldAcrossPcall
            ? $"local called, problem = pcall(call[1], {UnpackFunction}(call, 2, last))"
            : $"local called, problem = true, nil call[1]({UnpackFunction}(call, 2, last))";
        string[] closing = Features.HasCloseLocal
            ? ["      local closed, problem = coroutine.close(thread)", "      if not closed then call = problem end"]
            : [];
        return RequireHelper("async", name => string.Join("\n", (string[])
        [
            $"local function {name}(done, body, ...)",
            "  local thread = coroutine.create(body)",
            "  local function advance(ok, ...)",
            "    local call = ...",
            "    if not ok then",
            .. closing,
            $"      if done ~= nil and {steps}[done] then return done({steps}, call) end",
            "      error(call, 0)",
            "    end",
            "    if coroutine.status(thread) == \"dead\" then",
            "      if type(done) == \"function\" then done(...) end",
            "      return",
            "    end",
            "    local calling, answered, result = true, false, nil",
            "    local function step(...)",
            "      if answered then return end",
            "      answered = true",
            "      if calling then result = { n = select(\"#\", ...), ... }",
            $"      elseif rawequal((...), {steps}) then return advance(coroutine.resume(thread, false, (select(2, ...))))",
            "      else return advance(coroutine.resume(thread, true, ...)) end",
            "    end",
            $"    {steps}[step] = true",
            "    local last = call.n + 1",
            "    call[last] = step",
            $"    {invoke}",
            "    calling, answered = false, answered or not called",
            "    if not called then return advance(coroutine.resume(thread, false, problem)) end",
            "    if result == nil then return end",
            $"    if rawequal(result[1], {steps}) then return advance(coroutine.resume(thread, false, result[2])) end",
            $"    return advance(coroutine.resume(thread, true, {UnpackFunction}(result, 1, result.n)))",
            "  end",
            "  return advance(coroutine.resume(thread, ...))",
            "end",
        ]));
    }

    /// <summary>
    /// The variant of <see cref="GetAsyncHelper"/> for a function taking any number of arguments,
    /// where only an awaiting caller's callback can be told from the arguments before it.
    /// </summary>
    public string GetAsyncVarargsHelper()
    {
        var steps = GetAsyncStepsHelper();
        var async = GetAsyncHelper();
        return RequireHelper("async_varargs", name => string.Join("\n",
            $"local function {name}(body, ...)",
            "  local n = select(\"#\", ...)",
            "  local done",
            "  if n > 0 then done = select(n, ...) end",
            $"  if done == nil or not {steps}[done] then return {async}(nil, body, ...) end",
            "  local arguments = { ... }",
            $"  return {async}(done, body, {UnpackFunction}(arguments, 1, n - 1))",
            "end"));
    }

    /// <summary>
    /// A helper for functions that pick among async functions with different numbers of parameters.
    /// It returns the number of its arguments, the callback of an awaiting caller, which comes behind
    /// them, or <c>nil</c>, and the arguments without that callback.
    /// </summary>
    public string GetCallbackArgumentHelper()
    {
        var steps = GetAsyncStepsHelper();
        return RequireHelper("callback_argument", name => string.Join("\n",
            $"local function {name}(...)",
            "  local n = select(\"#\", ...)",
            "  local done",
            "  if n > 0 then done = select(n, ...) end",
            $"  if done == nil or not {steps}[done] then return n, nil, ... end",
            "  local arguments = { ... }",
            $"  return n - 1, done, {UnpackFunction}(arguments, 1, n - 1)",
            "end"));
    }

    /// <summary>
    /// A helper awaiting the call of its first argument with the others: it hands them to
    /// <see cref="GetAsyncHelper"/> and returns the values the callback received, or raises the
    /// error the call ended with.
    /// </summary>
    public string GetAwaitHelper()
    {
        var awaited = GetAwaitedHelper();
        return RequireHelper("await", name =>
            $"local function {name}(...) return {awaited}(coroutine.yield({{ n = select(\"#\", ...), ... }})) end");
    }

    /// <summary>
    /// The variant of <see cref="GetAwaitHelper"/> for a function with varargs that may be given
    /// too few values. Its first argument is the least number of values, those missing are <c>nil</c>.
    /// </summary>
    public string GetAwaitVarargsHelper()
    {
        var awaited = GetAwaitedHelper();
        return RequireHelper("await_varargs", name => string.Join("\n",
            $"local function {name}(least, ...)",
            "  local n = select(\"#\", ...)",
            "  if n < least then n = least end",
            $"  return {awaited}(coroutine.yield({{ n = n, ... }}))",
            "end"));
    }

    private string GetAwaitedHelper() =>
        RequireHelper("awaited", name => $"local function {name}(ok, ...) if ok then return ... end error((...), 0) end");

    #endregion

    #region Class Helpers

    /// <summary>
    /// A helper building the metatable the instances of a class with getters or setters share:
    /// accessors and operators of the class and the classes it extends, the nearest one first. A
    /// class with <c>operator []</c> passes the set of <see cref="GetInternalNamesHelper"/> as well.
    /// </summary>
    public string GetClassProxyHelper()
    {
        var operators = RequireHelper("operators", name =>
            $"local {name} = {{ {string.Join(", ", MetamethodNames.Select(metamethod => metamethod + " = true"))} }}");
        return RequireHelper("class_proxy", name => string.Join("\n",
            $"local function {name}(cls, internal)",
            "  local getters, setters, meta, current = {}, {}, { __class = cls }, cls",
            "  while type(current) == \"table\" do",
            "    for key, value in pairs(current) do",
            "      if type(key) == \"string\" then",
            "        local kind, property = string.sub(key, 1, 6), string.sub(key, 7)",
            "        if kind == \"__get_\" then getters[property] = getters[property] or value",
            "        elseif kind == \"__set_\" then setters[property] = setters[property] or value",
            $"        elseif {operators}[key] then meta[key] = meta[key] or value end",
            "      end",
            "    end",
            "    local parent = getmetatable(current)",
            "    current = type(parent) == \"table\" and parent.__index",
            "  end",
            "  local index, newindex, fields = cls.__op_index, cls.__op_newindex, cls.__nebra_fields or {}",
            "  function meta.__index(object, key)",
            "    local getter = getters[key]",
            "    if getter ~= nil then return getter(object) end",
            "    local value = cls[key]",
            "    if index ~= nil and (value == nil or internal and internal[key]) and not fields[key] then return index(object, key) end",
            "    return value",
            "  end",
            "  function meta.__newindex(object, key, value)",
            "    if setters[key] ~= nil then setters[key](object, value)",
            "    elseif getters[key] ~= nil then error(\"Cannot set readonly property '\" .. key .. \"'\", 2)",
            "    elseif newindex ~= nil and not fields[key] then newindex(object, key, value)",
            "    else rawset(object, key, value) end",
            "  end",
            "  return meta",
            "end"));
    }

    /// <summary>
    /// A set of the names every class table holds beside the members its source declares. As keys of
    /// an object with <c>operator []</c> they are keys like any other.
    /// </summary>
    public string GetInternalNamesHelper()
    {
        var names = MetamethodNames.Except(["__call", "__tostring", "__close", "__gc", "__pairs", "__ipairs"])
            .Concat(["new", "__index", "__newindex", "__name", "__interfaces", "__op_index", "__op_newindex", "__op_call", "__nebra", "__nebra_fields", "__nebra_proxy", "__nebra_init", "__nebra_id"]);
        return RequireHelper("internal", name => $"local {name} = {{ {string.Join(", ", names.Select(internalName => internalName + " = true"))} }}");
    }

    /// <summary>
    /// The metamethods a class may carry on its table. Lua looks them up on the metatable alone,
    /// so a subclass copies them from its base class.
    /// </summary>
    public static readonly string[] MetamethodNames =
    [
        "__add", "__sub", "__mul", "__div", "__mod", "__pow", "__unm", "__concat", "__len", "__eq", "__lt", "__le",
        "__idiv", "__band", "__bor", "__bxor", "__bnot", "__shl", "__shr", "__call", "__tostring", "__close", "__gc",
        "__pairs", "__ipairs",
    ];

    /// <summary>
    /// A helper copying the metamethods of a base class whose source is not compiled along, and
    /// which may therefore carry any of them, to a class that does not declare them itself.
    /// </summary>
    public string GetInheritOperatorsHelper()
    {
        var names = string.Join(", ", MetamethodNames.Select(metamethod => $"\"{metamethod}\""));
        return RequireHelper("inherit_operators", name =>
            $"local function {name}(cls, base) for _, key in ipairs({{ {names} }}) do " +
            $"if rawget(cls, key) == nil then cls[key] = rawget(base, key) end end end");
    }

    /// <summary>A helper standing in for <c>pairs</c> where that does not call the <c>__pairs</c> of its argument.</summary>
    public string GetPairsHelper()
    {
        var lookup = GetMetamethodHelper();
        return RequireHelper("pairs", name =>
            $"local function {name}(v) local iterate = {lookup}(v, \"__pairs\") or pairs return iterate(v) end");
    }

    /// <summary>A helper moving the fields of an object that nothing else has seen yet to another one.</summary>
    public string GetAdoptFieldsHelper()
    {
        return RequireHelper("adopt_fields", name =>
            $"local function {name}(self, created) for key, value in next, created do rawset(self, key, value) end end");
    }

    private const string NoBitwiseOperators = "error(\"numbers have no bitwise operators before Lua 5.3\", 2)";

    /// <summary>
    /// A helper applying a class operator the target does not call by itself: it looks the
    /// metamethod up on the first operand, then on the second, as newer versions of Lua do.
    /// </summary>
    public string GetBinaryOperatorHelper(string metamethod)
    {
        var lookup = GetMetamethodHelper();
        var (before, otherwise) = metamethod switch
        {
            "__eq" => ("if type(a) ~= \"table\" or type(b) ~= \"table\" or rawequal(a, b) then return a == b end ", "false"),
            "__lt" => ("", "a < b"),
            "__le" => ("", "a <= b"),
            "__idiv" => ("", "math.floor(a / b)"),
            _ when Features.BitwiseStyle == BitwiseStyle.None => ("", NoBitwiseOperators),
            "__band" => ("", "bit.band(a, b)"),
            "__bor" => ("", "bit.bor(a, b)"),
            "__bxor" => ("", "bit.bxor(a, b)"),
            "__shl" => ("", "bit.lshift(a, b)"),
            "__shr" => ("", "bit.rshift(a, b)"),
            _ => throw new ArgumentOutOfRangeException(nameof(metamethod), metamethod, null),
        };
        var result = metamethod is "__eq" or "__lt" or "__le" ? "not not operator(a, b)" : "operator(a, b)";
        return RequireHelper(metamethod[2..], name =>
            $"local function {name}(a, b) {before}local operator = {lookup}(a, \"{metamethod}\") or {lookup}(b, \"{metamethod}\") " +
            $"if operator then return {result} end return {otherwise} end");
    }

    /// <summary>
    /// A helper calling the <c>operator ==</c> of <c>a</c>, if it has one, for a right operand of any
    /// type. As in Lua, a value equals itself, and <c>nil</c> equals no object.
    /// </summary>
    public string GetEqualityOperatorHelper()
    {
        var lookup = GetMetamethodHelper();
        return RequireHelper("equals", name =>
            $"local function {name}(a, b) local operator = b ~= nil and not rawequal(a, b) and {lookup}(a, \"__eq\") " +
            "if operator then return not not operator(a, b) end return a == b end");
    }

    /// <summary>
    /// A helper calling the method <c>name</c> of <c>a</c>, one of several overloads of its <c>operator ==</c>. As in
    /// Lua, a value equals itself, and <c>nil</c> equals no object.
    /// </summary>
    public string GetEqualityOverloadHelper()
    {
        return RequireHelper("equals_by", name =>
            $"local function {name}(a, b, name) if a == nil or b == nil or rawequal(a, b) then return rawequal(a, b) end return not not a[name](a, b) end");
    }

    /// <summary>The counterpart of <see cref="GetBinaryOperatorHelper"/> for an operator with one operand.</summary>
    public string GetUnaryOperatorHelper(string metamethod)
    {
        var lookup = GetMetamethodHelper();
        var otherwise = metamethod == "__len" ? "#v" : Features.BitwiseStyle == BitwiseStyle.None ? NoBitwiseOperators : "bit.bnot(v)";
        return RequireHelper(metamethod[2..], name =>
            $"local function {name}(v) local operator = {lookup}(v, \"{metamethod}\") if operator then return operator(v) end return {otherwise} end");
    }

    private string GetMetamethodHelper()
    {
        return RequireHelper("metamethod", name =>
            $"local function {name}(v, key) local mt = getmetatable(v) return type(mt) == \"table\" and rawget(mt, key) or nil end");
    }

    #endregion

    #region Type Test Helpers

    /// <summary>
    /// A helper returning the class of an object, or <c>nil</c> for a value without one. That is what the table of a class
    /// is as well: it is its own <c>__index</c>, and its metatable leads to the class it extends.
    /// </summary>
    private string GetClassOfHelper()
    {
        return RequireHelper("class_of", name =>
            $"local function {name}(v) if type(v) ~= \"table\" or rawequal(rawget(v, \"__index\"), v) then return nil end " +
            $"local mt = getmetatable(v) " +
            $"if type(mt) == \"table\" then return rawget(mt, \"__class\") or mt end end");
    }

    /// <summary>
    /// A helper returning the class a class extends, or <c>nil</c>. A metatable that only points
    /// at a class through <c>__index</c>, as classes written in Lua may use, leads to that class.
    /// </summary>
    private string GetBaseOfHelper()
    {
        return RequireHelper("base_of", name =>
            $"local function {name}(c) local index = rawget(c, \"__index\") " +
            $"if rawequal(index, c) or type(index) ~= \"table\" then " +
            $"local mt = getmetatable(c) if mt == nil then return nil end index = type(mt) == \"table\" and rawget(mt, \"__index\") " +
            $"if type(index) ~= \"table\" or rawequal(index, c) then return nil end end return index end");
    }

    private string RequireClassWalk(string key, string parameters, string check, string otherwise)
    {
        var classOf = GetClassOfHelper();
        var baseOf = GetBaseOfHelper();
        return RequireHelper(key, name =>
            $"local function {name}(v{parameters}) local c = {classOf}(v) " +
            $"while c ~= nil do {check} c = {baseOf}(c) end return {otherwise} end");
    }

    /// <summary>A helper naming the type of a value: its class if it has one, else what <c>type</c> returns.</summary>
    public string GetTypeOfHelper() =>
        RequireClassWalk("typeof", "", "local className = rawget(c, \"__name\") if className ~= nil then return className end", "type(v)");

    /// <summary>
    /// A helper telling whether a value's class or a class it extends implements an interface.
    /// Interfaces have no runtime value, so it looks the name up in the <c>__interfaces</c> set a
    /// class carries.
    /// </summary>
    public string GetImplementsHelper() =>
        RequireClassWalk("implements", ", interface",
            "local interfaces = rawget(c, \"__interfaces\") if interfaces ~= nil and interfaces[interface] then return true end", "false");

    /// <summary>
    /// A helper telling whether a value is an instance of the class named by its second argument
    /// or of a class extending it, comparing the <c>__name</c> each class table carries so the
    /// class itself need not be in scope. Classes of the same name carry an id as well.
    /// </summary>
    public string GetClassCheckHelper() =>
        RequireClassWalk("is_class", ", className, id, mayLackId", "if rawget(c, \"__name\") == className and (rawget(c, \"__nebra_id\") or mayLackId and id) == id then return true end", "false");

    /// <summary>A helper telling whether a value is an instance of a class or of a class extending it.</summary>
    public string GetInstanceOfHelper() =>
        RequireClassWalk("instanceof", ", cls", "if rawequal(c, cls) then return true end", "false");

    /// <summary>A helper telling whether the arguments from a position on all pass a test.</summary>
    public string GetVarargsCheckHelper()
    {
        return RequireHelper("varargs_are", name =>
            $"local function {name}(first, test, ...) for i = first, select(\"#\", ...) do if not test((select(i, ...))) then return false end end return true end");
    }

    /// <summary>A helper telling whether a value is one of the values of an enum's table.</summary>
    public string GetEnumCheckHelper()
    {
        return RequireHelper("is_member", name =>
            $"local function {name}(v, enum) if v ~= nil then for _, member in pairs(enum) do if member == v then return true end end end return false end");
    }

    /// <summary>
    /// A helper recording the type arguments of a generic object in a table shared by every module
    /// and keyed weakly by the object, so the object itself carries nothing extra.
    /// </summary>
    public string GetGenericRecordHelper()
    {
        return RequireHelper("typed", name =>
            $"local {name}_registry = _G.__nebra_generic_types or setmetatable({{}}, {{ __mode = \"k\" }}) " +
            $"_G.__nebra_generic_types = {name}_registry " +
            $"local function {name}(v, record) {name}_registry[v] = record return v end");
    }

    /// <summary>
    /// A helper telling whether the type arguments recorded for a value under a generic class or
    /// interface's name fit the expected ones, given as the names of the types each takes. A value
    /// nothing was recorded for, such as one created in Lua, fits, as does a recorded <c>any</c>.
    /// </summary>
    public string GetGenericArgumentsHelper()
    {
        var fits = RequireHelper("fits_any", name =>
            $"local function {name}(names, accepted) " +
            $"if type(names) ~= \"table\" then return names == \"any\" or accepted[names] end " +
            $"for i = 1, #names do if accepted[names[i]] then return true end end " +
            $"end");
        return RequireHelper("type_args", name =>
            $"local function {name}(v, key, args) " +
            $"local types = _G.__nebra_generic_types " +
            $"local record = types and types[v] " +
            $"local stored = record and record[key] " +
            $"if stored == nil then return true end " +
            $"for i = 1, #args do if args[i] ~= true then " +
            $"local members = type(stored[i]) == \"table\" and stored[i] or {{ stored[i] }} " +
            $"for j = 1, #members do if not {fits}(members[j], args[i]) then return false end end " +
            $"end end " +
            $"return true " +
            $"end");
    }

    /// <summary>A helper checking that a value is an instance of a class instantiated with the given type arguments.</summary>
    public string GetGenericClassCheckHelper()
    {
        var instanceOf = GetInstanceOfHelper();
        var arguments = GetGenericArgumentsHelper();
        return RequireHelper("is_instance", name =>
            $"local function {name}(v, cls, key, args) return {instanceOf}(v, cls) and {arguments}(v, key, args) end");
    }

    /// <summary>A helper checking that a value implements an interface instantiated with the given type arguments.</summary>
    public string GetGenericInterfaceCheckHelper()
    {
        var implements = GetImplementsHelper();
        var arguments = GetGenericArgumentsHelper();
        return RequireHelper("implements_args", name =>
            $"local function {name}(v, interface, key, args) return {implements}(v, interface) and {arguments}(v, key, args) end");
    }

    /// <summary>
    /// Emits the alias both spellings of unpack are rewritten to. Lua 5.1 and LuaJIT provide only
    /// the global <c>unpack</c>, Lua 5.2 and later only <c>table.unpack</c>. The alias is bound at
    /// the top of the chunk, so it cannot be captured by a local the source declares later.
    /// </summary>
    public string GetUnpackHelper()
    {
        return RequireHelper("unpack", name => $"local {name} = table.unpack or unpack;");
    }

    #endregion

    #region Scope Blocks

    public void BeginBlock(string header)
    {
        WriteLine(header);
        Indent();
    }

    public void EndBlock(string footer = "end")
    {
        Dedent();
        WriteStatement(footer);
    }

    #endregion
}
