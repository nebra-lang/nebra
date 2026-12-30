using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    /// <summary>One arm of an <c>if</c>: its condition, or <c>null</c> for <c>else</c>, and what writes its statements.</summary>
    private readonly record struct Branch(Func<LuaCode>? Condition, Action Body, TextSpan Span);

    #region Branches

    private void EmitIf(IfStmt statement)
    {
        var branches = new List<Branch> { new(() => Lower(statement.Condition), () => EmitStatements(statement.Body), statement.Span) };
        branches.AddRange(statement.ElseIfs.Select(clause => new Branch(() => Lower(clause.Condition), () => EmitStatements(clause.Body), clause.Span)));
        if (statement.ElseBody != null) branches.Add(new Branch(null, () => EmitStatements(statement.ElseBody), statement.Span));

        EmitBranches(branches);
    }

    /// <summary>
    /// Writes an <c>if</c> with its arms. A later condition that takes statements to evaluate may
    /// only run once the ones before it failed, so it opens an <c>if</c> of its own inside
    /// <c>else</c>.
    /// </summary>
    private void EmitBranches(List<Branch> branches)
    {
        var isLast = _isLast;
        var isOpen = false;
        var depth = 0;
        for (var i = 0; i < branches.Count; i++)
        {
            var (condition, body, span) = branches[i];
            if (condition == null)
            {
                _gen.BeginBlock(i == 0 ? "do" : "else");
                body();
                _gen.Dedent();
                depth = Math.Max(depth, 1);
                break;
            }

            _gen.MarkSourceLine(span.StartLn);
            var code = _gen.Isolate(condition, out var prerequisites);
            if (i == 0)
            {
                isOpen = _gen.OpenScope(prerequisites, isLast);
                depth = 1;
            }
            else if (prerequisites != null)
            {
                _gen.BeginBlock("else");
                _gen.Place(prerequisites, 1);
                depth++;
            }

            _gen.Write(i == 0 || prerequisites != null ? "if " : "elseif ");
            _gen.Write(code);
            _gen.BeginBlock(" then");
            body();
            _gen.Dedent();
        }

        _gen.WriteStatement("end");
        for (; depth > 1; depth--) _gen.EndBlock();
        _gen.CloseScope(isOpen);
    }

    private void EmitGuard(GuardStmt statement)
    {
        List<Expr> values = statement.ElseExpr != null ? [statement.ElseExpr] : [];
        EmitBranches(
        [
            new Branch(() => Negated(Lower(statement.Condition)), () =>
            {
                _isLast = _endsBlock = true;
                if (statement.ElseExpr != null) _gen.MarkSourceLine(statement.ElseExpr.Span.StartLn);
                EmitReturn(values);
            }, statement.Span),
        ]);
    }

    private static LuaCode Negated(LuaCode condition) => LuaCode.Join(Precedence.Unary, "not ", condition.AtLeast(Precedence.Unary));

    #endregion

    #region Match

    private void EmitMatch(MatchStmt statement)
    {
        var subject = _gen.Isolate(() => LowerSubject(statement.Scrutinee, statement.Arms.Select(arm => (arm.Pattern, arm.Guard))), out var prerequisites);
        var isOpen = _gen.OpenScope(prerequisites, _isLast);
        EmitBranches(statement.Arms
            .Select(arm => ArmBranch(arm.Pattern, arm.Guard, subject, () => EmitStatements(arm.Body), arm.Span))
            .ToList());
        _gen.CloseScope(isOpen);
    }

    /// <summary>
    /// Writes a match expression as a chain of conditions whose arms store their value in
    /// <paramref name="destination"/>, or in a temporary variable, and returns that variable.
    /// </summary>
    private LuaCode LowerMatch(MatchExpr match, Destination? destination)
    {
        if (destination == null || !CanDeclareFirst(destination, match)) destination = NewTemporary();

        var isExhaustive = match.Arms.Any(arm => arm is { Pattern.Kind: MatchPatternKind.Wildcard, Guard: null });
        var subject = LowerSubject(match.Scrutinee, match.Arms.Select(arm => (arm.Pattern, arm.Guard)));
        Claim(destination);
        _gen.Prerequisite(() =>
        {
            _isLast = true;
            var branches = match.Arms
                .Select(arm => ArmBranch(arm.Pattern, arm.Guard, subject, () =>
                {
                    _gen.MarkSourceLine(arm.Value.Span.StartLn);
                    EmitStore(destination, arm.Value);
                }, arm.Span, destination.Variables))
                .ToList();
            if (!isExhaustive && destination is { IsReturn: false, HoldsNil: false })
                branches.Add(new Branch(null, () => WriteStore(destination, "nil"), match.Span));
            EmitBranches(branches);
        });
        destination.IsComplete = isExhaustive;
        return destination.Result;
    }

    /// <summary>
    /// The variable the patterns of a match compare: the one the subject names if nothing changes
    /// it in between, else a temporary holding its value.
    /// </summary>
    private LuaCode LowerSubject(Expr subject, IEnumerable<(MatchPattern Pattern, Expr? Guard)> arms)
    {
        var code = Lower(subject);
        if (code.IsName)
        {
            if (Unwrap(subject) is not NameExpr name || _usage.IsConstant(name.Name)) return code;

            var tests = arms.SelectMany(arm => new[] { arm.Pattern.Comparison ?? arm.Pattern.ValueExpr, arm.Guard }).OfType<Expr>();
            if (!EffectsOf(tests).ConflictsWith(EffectsOf([subject]))) return code;
        }

        return Spill(code);
    }

    /// <summary>
    /// The branch of a match arm. The name its pattern binds must not hide one of the variables
    /// <paramref name="stored"/>, which <paramref name="writeBody"/> stores the value of the arm in.
    /// </summary>
    private Branch ArmBranch(MatchPattern pattern, Expr? guard, LuaCode subject, Action writeBody, TextSpan span, params string[] stored)
    {
        if (pattern.Binding is { } bound && bound.Sym != SymID.Invalid && guard != null && KeepsVariable(guard, bound.Sym, subject))
            return ArmBranchWithVariable(pattern, guard, bound, subject, writeBody, span);

        Func<LuaCode>? condition = pattern.Kind switch
        {
            MatchPatternKind.Wildcard when guard == null => null,
            MatchPatternKind.Wildcard => () => Lower(guard!),
            _ when guard == null => () => LowerPattern(pattern, subject),
            _ => () => LowerGuardedPattern(pattern, guard, subject),
        };
        return new Branch(condition, () =>
        {
            if (pattern is { Kind: MatchPatternKind.TypeBinding, Binding: { } binding } && _usage.IsUsed(binding))
            {
                if (stored.Contains(EmittedName(binding), StringComparer.Ordinal)) _renamed[binding.Sym] = _gen.FreshName(EmittedName(binding) + "_");
                _gen.WriteStatement($"local {ResolveName(binding)} = {subject}");
            }

            writeBody();
        }, span);
    }

    /// <summary>
    /// An arm whose guard changes the name the pattern binds or makes a function using it. The name
    /// is then a variable the guard and the arm share, declared in front of the condition.
    /// </summary>
    private Branch ArmBranchWithVariable(MatchPattern pattern, Expr guard, NameRef bound, LuaCode subject, Action writeBody, TextSpan span)
    {
        return new Branch(() =>
        {
            _renamed[bound.Sym] = VariableFor(bound, subject);
            return LowerShortCircuit(() => LowerPattern(pattern, subject), () => Lower(guard), isOr: false, null, []);
        }, () =>
        {
            writeBody();
            _renamed.Remove(bound.Sym);
        }, span);
    }

    /// <summary>A variable holding <paramref name="value"/> for the code using <paramref name="name"/>: a new one if that changes it.</summary>
    private string VariableFor(NameRef name, LuaCode value)
    {
        if (_usage.IsConstant(name)) return Spill(value).ToString();

        var variable = _gen.FreshName(EmittedName(name) + "_");
        _gen.DeclareBefore(variable, value);
        return variable;
    }

    /// <summary>
    /// Whether <paramref name="guard"/> cannot read the <paramref name="subject"/> of the match for the name
    /// <paramref name="symbol"/> of its pattern: it changes that name, makes a function using it, or hides the subject.
    /// </summary>
    private bool KeepsVariable(Expr guard, SymID symbol, LuaCode subject)
    {
        return NodeTree.Index(guard).Values.Any(node => node is IncDecExpr { Target: NameExpr stepped } && stepped.Name.Sym == symbol
            || node is FunctionDefExpr function && NodeTree.Index(function).Values.Any(used => used is NameExpr name && name.Name.Sym == symbol)
            || node is MatchExpr match && VariableUsage.NamesBoundBy(match).Any(name => EmittedName(name) == subject.ToString()));
    }

    /// <summary>
    /// A pattern together with the guard of its arm, which runs only if the pattern matched. The
    /// guard is evaluated before the arm declares the name the pattern binds, so it reads the
    /// subject under that name.
    /// </summary>
    private LuaCode LowerGuardedPattern(MatchPattern pattern, Expr guard, LuaCode subject)
    {
        return LowerShortCircuit(() => LowerPattern(pattern, subject), () =>
        {
            if (pattern.Binding is not { Sym: var symbol } || symbol == SymID.Invalid) return Lower(guard);

            _renamed[symbol] = subject.ToString();
            var code = Lower(guard);
            _renamed.Remove(symbol);
            return code;
        }, isOr: false, null, []);
    }

    private LuaCode LowerPattern(MatchPattern pattern, LuaCode subject)
    {
        if (pattern.Kind == MatchPatternKind.TypeBinding)
            return pattern.TypeRef == null ? new LuaCode("true", Precedence.Literal) : TestType(pattern.TypeRef, subject);

        if (pattern.Comparison is { } comparison && OperatorFunctionOf(comparison) is { } function) return Call(function, subject, Lower(pattern.ValueExpr!));
        return LuaCode.Join(Precedence.Comparison, subject, " == ", Lower(pattern.ValueExpr!).AtLeast(Precedence.Comparison + 1));
    }

    #endregion

    #region Loops

    /// <summary>A loop being written, with what the jumps in its body need.</summary>
    private sealed class Loop
    {
        /// <summary>The label a <c>continue</c> jumps to at the end of the body, <c>null</c> on targets without <c>goto</c>.</summary>
        public string? ContinueLabel { get; init; }

        /// <summary>The label a <c>break</c> out of a loop inside this one jumps to behind the loop.</summary>
        public required string BreakLabel { get; init; }

        /// <summary>
        /// The variable telling that a <c>break</c> ended the body, on targets without <c>goto</c>,
        /// where the body is a loop of its own that <c>continue</c> breaks out of.
        /// </summary>
        public string? BreakFlag { get; init; }

        public bool HasContinue { get; init; }

        /// <summary>The nesting depth of the statements directly in the body.</summary>
        public int BodyDepth { get; set; }

        public bool NeedsBreakLabel { get; set; }

        /// <summary>Whether this is a part of the body of a loop that <c>continue</c> ends, while <c>break</c> leaves the loop around it.</summary>
        public bool IsPartOfBody { get; init; }
    }

    private Loop NewLoop(List<Stmt> body)
    {
        var jumps = OwnJumps(body).ToList();
        var hasContinue = jumps.Any(jump => jump is ContinueStmt && (body.Count == 0 || !ReferenceEquals(jump, body[^1])));
        var usesGoto = _gen.Features.HasGoto;
        return new Loop
        {
            HasContinue = hasContinue,
            ContinueLabel = hasContinue && usesGoto ? _gen.FreshName("__continue_") : null,
            BreakLabel = usesGoto ? _gen.FreshName("__break_") : "",
            BreakFlag = hasContinue && !usesGoto && jumps.Any(jump => jump is BreakStmt) ? _gen.FreshName("_broke") : null,
        };
    }

    /// <summary>The statements of a loop body jumping to that loop: every <c>continue</c> and <c>break</c> outside of loops and functions in it.</summary>
    private static IEnumerable<Stmt> OwnJumps(List<Stmt> body)
    {
        foreach (var statement in body)
        {
            var nested = statement switch
            {
                ContinueStmt or BreakStmt => [statement],
                DoBlockStmt block => OwnJumps(block.Body),
                IfStmt branch => OwnJumps(branch.Body)
                    .Concat(branch.ElseIfs.SelectMany(clause => OwnJumps(clause.Body)))
                    .Concat(OwnJumps(branch.ElseBody ?? [])),
                MatchStmt match => match.Arms.SelectMany(arm => OwnJumps(arm.Body)),
                _ => [],
            };
            foreach (var jump in nested) yield return jump;
        }
    }

    /// <summary>Writes the statements of a loop. Afterwards <see cref="EndLoop"/> closes the loop off.</summary>
    private void EmitLoopBody(Loop loop, List<Stmt> body)
    {
        _function.Loops.Push(loop);
        loop.BodyDepth = _blockDepth + 1;
        if (!loop.HasContinue)
        {
            EmitStatements(body);
        }
        else if (loop.ContinueLabel != null)
        {
            if (_gen.Features.HasCloseLocal && ClosedAtJump.IsMissedByContinue(body)) EmitBlock(body);
            else EmitStatements(body, isFollowed: true);
            _gen.WriteStatement($"::{loop.ContinueLabel}::");
        }
        else
        {
            if (loop.BreakFlag != null) _gen.WriteStatement($"local {loop.BreakFlag} = false");
            _gen.BeginBlock("repeat");
            EmitStatements(body);
            _gen.EndBlock("until true");
            if (loop.BreakFlag != null) _gen.WriteStatement($"if {loop.BreakFlag} then break end");
        }
        _function.Loops.Pop();
    }

    private void EndLoop(Loop loop)
    {
        _gen.EndBlock();
        if (loop.NeedsBreakLabel) _gen.WriteStatement($"::{loop.BreakLabel}::");
    }

    private void EmitWhile(WhileStmt statement)
    {
        var loop = NewLoop(statement.Body);
        var condition = _gen.Isolate(() => Lower(statement.Condition), out var prerequisites);
        if (prerequisites == null)
        {
            _gen.Write("while ");
            _gen.Write(condition);
            _gen.BeginBlock(" do");
        }
        else
        {
            _gen.BeginBlock("while true do");
            _gen.Place(prerequisites, 1);
            _gen.Write("if ");
            _gen.Write(Negated(condition));
            _gen.Write(" then break end");
            _gen.EndStatement();
        }

        EmitLoopBody(loop, statement.Body);
        EndLoop(loop);
    }

    /// <summary>
    /// Writes a <c>repeat</c> loop. Its condition may read the locals of the body, which a
    /// <c>continue</c> must not jump into: they are then declared in front of the body, which gets
    /// a block of its own.
    /// </summary>
    private void EmitRepeat(RepeatStmt statement)
    {
        var loop = NewLoop(statement.Body);
        _readByCondition.UnionWith(NamesReadBy(statement.Condition));
        var closed = statement.Body.FindLastIndex(nested => ClosedVariable(nested) != null) + 1;
        if (closed > 0 && (loop.HasContinue || !_gen.Features.HasCloseLocal) && !OwnJumps(statement.Body[..closed]).Any(jump => jump is ContinueStmt))
        {
            EmitClosingRepeat(statement, closed, loop.HasContinue);
            return;
        }

        _gen.BeginBlock("repeat");
        if (loop.HasContinue)
        {
            DeclareForCondition(statement.Body, statement.Condition);
            if (loop.ContinueLabel != null) _gen.BeginBlock("do");
            EmitLoopBody(loop, statement.Body);
            if (loop.ContinueLabel != null) _gen.EndBlock();
        }
        else
        {
            EmitLoopBody(loop, statement.Body);
        }

        var condition = _gen.Isolate(() => Lower(statement.Condition), out var prerequisites);
        _gen.MarkSourceLine(statement.Condition.Span.StartLn);
        if (prerequisites != null && !loop.HasContinue && statement.Body is [.., ReturnStmt or BreakStmt]) condition = "true";
        else if (prerequisites != null) _gen.Place(prerequisites);
        _gen.Dedent();
        _gen.Write("until ");
        _gen.Write(condition);
        _gen.EndStatement();
        if (loop.NeedsBreakLabel) _gen.WriteStatement($"::{loop.BreakLabel}::");
    }

    /// <summary>
    /// Writes a <c>repeat</c> loop whose body declares <c>&lt;close&gt;</c> variables, the last of
    /// them in front of <paramref name="closed"/>. They are closed after the condition is
    /// evaluated, so that becomes the last statement of the body. A <c>continue</c> goes there.
    /// </summary>
    private void EmitClosingRepeat(RepeatStmt statement, int closed, bool hasContinue)
    {
        var isDone = _gen.FreshName("_done");
        var check = new ExprStmt(ctx.NodeAlloc.Next(), statement.Condition.Span, statement.Condition);
        _loopConditions[check] = isDone;
        var body = statement.Body is [.. var others, ContinueStmt] ? others : statement.Body;
        if (hasContinue)
        {
            var remaining = new DoBlockStmt(ctx.NodeAlloc.Next(), body[closed].Span, body[closed..]);
            _continuedParts[remaining] = statement.Condition;
            body = [.. body[..closed], remaining];
        }

        var loop = NewLoop([]);
        _gen.BeginBlock("repeat");
        _gen.WriteStatement("local " + isDone);
        EmitLoopBody(loop, [.. body, check]);
        _gen.EndBlock("until " + isDone);
        if (loop.NeedsBreakLabel) _gen.WriteStatement($"::{loop.BreakLabel}::");
    }

    /// <summary>The variables that conditions of <c>repeat</c> loops written as a statement are stored in.</summary>
    private readonly Dictionary<Stmt, string> _loopConditions = new(ReferenceEqualityComparer.Instance);

    /// <summary>The parts of loop bodies that a <c>continue</c> ends, with the condition evaluated behind them.</summary>
    private readonly Dictionary<Stmt, Expr> _continuedParts = new(ReferenceEqualityComparer.Instance);

    private void EmitLoopCondition(Expr condition, string variable)
    {
        _gen.Statement(() =>
        {
            var destination = Destination.Variable(variable);
            var value = Lower(condition, destination);
            if (!destination.IsUsed) _gen.Write(destination.Store(value));
        });
    }

    private void EmitContinuedPart(List<Stmt> body, Expr condition)
    {
        var usesGoto = _gen.Features.HasGoto;
        DeclareForCondition(body, condition);
        if (usesGoto) _gen.BeginBlock("do");
        EmitLoopBody(new Loop { IsPartOfBody = true, HasContinue = true, ContinueLabel = usesGoto ? _gen.FreshName("__continue_") : null, BreakLabel = "" }, body);
        if (usesGoto) _gen.EndBlock();
    }

    private static HashSet<SymID> NamesReadBy(Expr condition) =>
        NodeTree.Index(condition).Values.SelectMany(VariableUsage.NamesUsedBy).Select(name => name.Sym).ToHashSet();

    /// <summary>Declares what <paramref name="condition"/> may read of a loop body in front of it, since the body gets a block of its own.</summary>
    private void DeclareForCondition(List<Stmt> body, Expr condition)
    {
        var read = NamesReadBy(condition);
        var used = body.SelectMany(nested => NodeTree.Index(nested).Values).SelectMany(VariableUsage.NamesUsedBy).ToList();
        var declared = body
            .Where(statement => statement is LocalDecl or LocalFunctionDecl or EnumDecl or ClassDecl or ImportStmt)
            .Select(statement => (Statement: statement, Names: VariableUsage.NamesBoundBy(statement).ToList()))
            .Where(entry => entry.Statement is EnumDecl or ClassDecl || entry.Names.Any(name => read.Contains(name.Sym)))
            .SelectMany(entry => entry.Names)
            .ToList();
        foreach (var name in declared.Where(name => used.Any(other => other.Sym != name.Sym && EmittedName(other) == EmittedName(name))))
            _renamed[name.Sym] = _gen.FreshName(EmittedName(name) + "_");
        var names = declared.Select(EmittedName).Distinct().ToList();
        if (names.RemoveAll(IsEnvironment) > 0) _gen.WriteStatement($"local {LuaEnvironment.Variable} = {LuaEnvironment.Variable}");
        if (names.Count > 0) _gen.WriteStatement("local " + string.Join(", ", names));
        _declaredByLoop.UnionWith(declared.Select(name => name.Sym));
    }

    private void EmitNumericFor(NameRef variable, Expr start, Expr limit, Expr? step, List<Stmt> body)
    {
        var isLast = _isLast;
        var loop = NewLoop(body);
        var range = _gen.Isolate(() => LowerInOrder(((Expr?[])[start, limit, step]).OfType<Expr>().Select(bound => new Operand(bound)).ToArray()), out var prerequisites);
        var isOpen = _gen.OpenScope(prerequisites, isLast);
        _gen.Write($"for {ResolveName(variable)} = ");
        WriteList(range);
        _gen.BeginBlock(" do");
        EmitLoopBody(loop, body);
        EndLoop(loop);
        _gen.CloseScope(isOpen);
    }

    private void EmitGenericFor(GenericForStmt statement)
    {
        if (statement is { RunsOverRange: true, Joined: { } range })
        {
            EmitNumericFor(statement.VarNames[0], range.Left, range.Right, null, statement.Body);
            return;
        }

        var isLast = _isLast;
        var loop = NewLoop(statement.Body);
        var names = statement.VarNames.Select(ResolveName).ToList();
        var shift = "";
        if (_gen.IndexBase != 1 && statement.Iterators is [FunctionCallExpr { IsOptional: false, Extension: null } call] && IsIpairsOfLua(call.Callee))
        {
            if (_usage.IsUsed(statement.VarNames[0]))
            {
                var position = _gen.FreshName("_i");
                shift = $"local {names[0]} = {position} {(_gen.IndexBase < 1 ? "-" : "+")} {Math.Abs(1 - _gen.IndexBase)}";
                names[0] = position;
            }
        }

        var iterators = _gen.Isolate(() => LowerIterators(statement), out var prerequisites);
        var isOpen = _gen.OpenScope(prerequisites, isLast);
        _gen.Write($"for {string.Join(", ", names)} in ");
        WriteList(iterators);
        _gen.BeginBlock(" do");
        if (shift.Length > 0) _gen.WriteStatement(shift);
        EmitLoopBody(loop, statement.Body);
        EndLoop(loop);
        _gen.CloseScope(isOpen);
    }

    /// <summary>
    /// What a generic <c>for</c> iterates with. A call of <c>ipairs</c> in the header of a loop is
    /// left to Lua, as the loop adapts the position itself.
    /// </summary>
    private LuaCode[] LowerIterators(GenericForStmt statement)
    {
        if (statement.Iterators is [var only])
        {
            if (statement.CallsIteratorMethod)
                return [LuaCode.Join(Precedence.Prefix, Lower(only).AtLeast(Precedence.Prefix), ":iterator()")];
            if (statement.ChecksIteratorAtRuntime)
                return [LuaCode.Join(Precedence.Prefix, _gen.GetIterateHelper(), "(", Lower(only), ")")];
            if (only is FunctionCallExpr { IsOptional: false, Extension: null } call && IsIpairsOfLua(call.Callee))
                return [Call(_gen.Global("ipairs"), LowerInOrder(OpenList(call.Arguments)))];
        }

        return LowerInOrder(OpenList(statement.Iterators));
    }

    private bool IsIpairs(Expr callee) => callee is NameExpr { Name: { Name: "ipairs" } name } && (IsExternal(name) || name.Sym == SymID.Invalid);

    /// <summary>
    /// Whether <paramref name="callee"/> is the <c>ipairs</c> that comes with Lua. In a file that
    /// assigns the name it can be anything, and counts from the configured index base like the one it
    /// replaces.
    /// </summary>
    private bool IsIpairsOfLua(Expr callee) => IsIpairs(callee) && !IsReplacedHere(((NameExpr)callee).Name);

    private bool IsReplacedHere(NameRef name) => name.Sym != SymID.Invalid && !_usage.IsConstant(name);

    private void EmitBreak(BreakStmt statement)
    {
        var loops = _function.Loops.Where(loop => !loop.IsPartOfBody).ToArray();
        if (statement.Depth > loops.Length && _function.Jumps is { } jumps)
        {
            EmitOuterJump(jumps, new BreakStmt(statement.ID, statement.Span, statement.Depth - loops.Length));
            return;
        }

        if (statement.Depth > 1 && _gen.Features.HasGoto && statement.Depth <= loops.Length)
        {
            var target = loops[statement.Depth - 1];
            target.NeedsBreakLabel = true;
            EmitJump("goto " + target.BreakLabel);
            return;
        }

        EmitJump(loops is [{ BreakFlag: { } flag }, ..] ? $"{flag} = true break" : "break");
    }

    private void EmitContinue(ContinueStmt statement)
    {
        if (_function is { Loops.Count: 0, Jumps: { } jumps })
        {
            if (_function.DepthAtLoopEnd != null) EmitJump("return");
            else EmitOuterJump(jumps, statement);
            return;
        }

        if (!_function.Loops.TryPeek(out var loop) || !loop.HasContinue) return;
        if (_isLast && _blockDepth == loop.BodyDepth) return;

        EmitJump(loop.ContinueLabel != null ? "goto " + loop.ContinueLabel : "break");
    }

    /// <summary>Writes a jump, which some versions of Lua only allow at the end of a block.</summary>
    private void EmitJump(string jump) => _gen.WriteStatement(_endsBlock ? jump : $"do {jump} end");

    #endregion

    #region Return

    private void EmitReturn(List<Expr> values)
    {
        var endsBlock = _endsBlock;
        var marker = _function.ReturnMarker;
        if (_function.ReturnsSelf)
        {
            foreach (var value in values) _gen.Statement(() => Discard(value));
            EmitJump(marker != null ? $"return {marker}, self" : "return self");
            return;
        }

        var start = marker != null ? $"return {marker}, " : "return ";
        var isOneValue = _function.ReturnsOneValue;
        if (isOneValue && values.Count > 1 && !EffectsOf(values.Skip(1)).RunsCode) values = values[..1];
        if (values.Count == 0)
        {
            if (isOneValue)
            {
                EmitJump(start + "nil");
                return;
            }

            EmitJump(marker != null ? "return " + marker : "return");
            return;
        }

        _gen.Statement(() =>
        {
            LuaCode[] codes;
            if (values is [var value])
            {
                var destination = Destination.Returning(start);
                codes = [isOneValue ? LowerAsOneValue(value, destination, isOpen: true) : Lower(value, destination, isOpen: true)];
                if (destination.IsUsed)
                {
                    if (destination.IsComplete) return;
                    codes = [new LuaCode("nil", Precedence.Literal)];
                }
            }
            else
            {
                codes = LowerInOrder(OpenList(values));
                if (isOneValue) codes = [FirstOf(codes)];
            }

            if (!endsBlock) _gen.Write("do ");
            _gen.Write(start);
            WriteList(codes);
            if (!endsBlock) _gen.Write(" end");
        }, keepsScope: true);
    }

    /// <summary>Evaluates all <paramref name="codes"/> before the expression being written and returns a variable holding the first value.</summary>
    private LuaCode FirstOf(LuaCode[] codes)
    {
        var name = _gen.FreshTemp();
        _gen.DeclareBefore(name, new LuaCode(string.Join(", ", codes), Precedence.Literal));
        return name;
    }

    #endregion
}
