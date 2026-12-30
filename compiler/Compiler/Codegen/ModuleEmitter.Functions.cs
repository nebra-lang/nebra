using Nebra.IR;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    private void EmitFunctionDecl(FunctionDecl function)
    {
        var name = string.Join(".", function.NamePath.Select((part, index) => index == 0 ? ResolveName(part) : part.Name));
        if (function.MethodName != null) name += ":" + function.MethodName.Name;

        EmitFunction("function " + name, function.Parameters, function.Body, function.ReturnStmt, function.IsAsync);
    }

    private void EmitLocalFunction(LocalFunctionDecl function)
    {
        EmitFunction(Binding(function.Name, "function "), function.Parameters, function.Body, function.ReturnStmt, function.IsAsync);
    }

    /// <summary>Writes a function declared by a statement starting with <paramref name="header"/>, such as <c>function a.b</c>.</summary>
    private void EmitFunction(string header, List<Parameter> parameters, List<Stmt> body, ReturnStmt? returnStatement, bool isAsync,
        bool hasSelf = false)
    {
        _gen.Write(header);
        WriteFunction(parameters, isAsync, () => EmitFunctionBody(parameters, body, returnStatement, isAsync), hasSelf);
        _gen.EndStatement();
    }

    /// <summary>
    /// Writes the parameters of a function, the body <paramref name="writeBody"/> writes and
    /// <c>end</c>. An async function takes the callback for its result after its parameters, or
    /// as the last of any number of arguments.
    /// </summary>
    private void WriteFunction(List<Parameter> parameters, bool isAsync, Action writeBody, bool hasSelf = false)
    {
        var names = parameters.Select(parameter => parameter.IsVararg ? "..." : HasDefaultEnvironment(parameter) ? EnvironmentArgument : ResolveName(parameter.Name)).ToList();
        if (hasSelf) names.Insert(0, "self");
        if (isAsync && !parameters.Any(parameter => parameter.IsVararg)) names.Add(_gen.InternalName("__done"));

        WriteFunction(string.Join(", ", names), writeBody);
    }

    private void WriteFunction(string parameters, Action writeBody)
    {
        var enclosing = (_function, _isLast, _endsBlock, _blockDepth);
        var body = _gen.Capture(() =>
        {
            _gen.NewLine();
            _gen.Indent();
            _blockDepth++;
            writeBody();
            _gen.Dedent();
        });
        (_function, _isLast, _endsBlock, _blockDepth) = enclosing;

        _gen.Write($"({parameters})");
        if (body.Length > 1) _gen.AppendLines(body);
        else _gen.Write(" ");
        _gen.Write("end");
    }

    /// <summary>
    /// Writes the body of a function. The body of an async one runs as a coroutine, which an
    /// await suspends.
    /// </summary>
    private void EmitFunctionBody(List<Parameter> parameters, List<Stmt> body, ReturnStmt? returnStatement, bool isAsync, ExtensionMethodNode? extension = null)
    {
        if (!isAsync)
        {
            EmitPlainBody(parameters, body, returnStatement, extension);
            return;
        }

        var isVararg = parameters.Any(parameter => parameter.IsVararg);
        _gen.Write(isVararg ? _gen.GetAsyncVarargsHelper() + "(function" : $"{_gen.GetAsyncHelper()}({_gen.InternalName("__done")}, function");
        WriteFunction(isVararg ? "..." : "", () => EmitPlainBody(parameters, body, returnStatement));
        _gen.Write(isVararg ? ", ...)" : ")");
        _gen.EndStatement();
    }

    /// <summary>
    /// Writes the statements of a function body. A body with a <c>defer</c> keeps a list of the
    /// calls deferred while it runs and runs it in reverse on every way out: the statements run in
    /// a <c>pcall</c>, so the list also runs when they raise an error, which is raised again after.
    /// An <paramref name="extension"/> whose uses are one value returns one on every way out.
    /// </summary>
    private void EmitPlainBody(List<Parameter> parameters, List<Stmt> body, ReturnStmt? returnStatement, ExtensionMethodNode? extension = null)
    {
        EmitParameterPreamble(parameters);
        EmitPlainBody(parameters.Any(parameter => parameter.IsVararg), body, returnStatement, extension);
    }

    private void EmitPlainBody(bool hasVarargs, List<Stmt> body, ReturnStmt? returnStatement, ExtensionMethodNode? extension = null)
    {
        var isOneValue = extension is { GivesOneValue: true };
        var needsNil = isOneValue && extension!.ReachesEnd;
        if (!DeferStmt.AnyIn(body))
        {
            EmitOwnStatements(null);
            return;
        }

        var list = _gen.InternalName("__defers");
        var varargs = hasVarargs && UsesVarargs(body, returnStatement) ? "..." : "";
        _gen.WriteStatement($"local {list} = {{}}");
        _gen.Write($"return {_gen.GetDeferFinishHelper()}({list}, {_gen.Global("pcall")}(function");
        WriteFunction(varargs, () =>
        {
            EmitOwnStatements(list);
        });
        _gen.Write(varargs.Length > 0 ? ", ...))" : "))");
        _gen.EndStatement();

        void EmitOwnStatements(string? deferList)
        {
            _function = new FunctionContext { DeferList = deferList, ReturnsOneValue = isOneValue };
            EmitStatements(body, returnStatement, isFollowed: needsNil);
            if (needsNil) _gen.WriteStatement("return nil");
        }
    }

    private static bool UsesVarargs(List<Stmt> body, ReturnStmt? returnStatement) =>
        VariableUsage.UsesVarargs(body) || (returnStatement != null && VariableUsage.UsesVarargs(returnStatement));

    /// <summary>Gives parameters left out their default and collects the arguments of a named vararg in its table.</summary>
    private void EmitParameterPreamble(List<Parameter> parameters)
    {
        foreach (var parameter in parameters)
        {
            if (parameter.DefaultValue != null) _gen.MarkSourceLine(parameter.DefaultValue.Span.StartLn);
            if (parameter.IsVararg)
            {
                if (parameter.Name.Name != "..." && _usage.IsUsed(parameter.Name))
                    _gen.WriteStatement($"local {ResolveName(parameter.Name)} = {{ ... }}");
            }
            else if (HasDefaultEnvironment(parameter))
            {
                EmitUnlessSet(EnvironmentArgument, parameter.DefaultValue!);
                _gen.WriteStatement($"local {ResolveName(parameter.Name)} = {EnvironmentArgument}");
            }
            else if (HasDefault(parameter))
            {
                EmitUnlessSet(ResolveName(parameter.Name), parameter.DefaultValue!);
            }
        }
    }

    private static bool HasDefault(Parameter parameter) => parameter.DefaultValue != null && Unwrap(parameter.DefaultValue) is not NilLiteralExpr;

    /// <summary>
    /// Whether a parameter is the <c>_ENV</c> of its function and may be left out. Its default needs the globals
    /// around the function, so the argument has another name until that is evaluated.
    /// </summary>
    private bool HasDefaultEnvironment(Parameter parameter) => IsEnvironment(parameter.Name) && HasDefault(parameter);

    private string EnvironmentArgument => _gen.InternalName("__environment");

    /// <summary>
    /// Writes <c>if target == nil then target = value end</c>, which evaluates the value only
    /// when it is needed. A <paramref name="target"/> that is no variable refers to <paramref name="names"/>.
    /// </summary>
    private void EmitUnlessSet(LuaCode target, Expr value, IEnumerable<string>? names = null)
    {
        var text = target.ToString();
        var destination = target.IsName ? Destination.Variable(text) : Destination.Place(text, names ?? [text]);
        destination.HoldsNil = true;
        EmitWhen(LuaCode.Join(Precedence.Comparison, target, " == nil"), () => EmitStore(destination, value));
    }

    private LuaCode LowerFunction(FunctionDefExpr function)
    {
        var text = _gen.Capture(() =>
        {
            _gen.Write("function");
            WriteFunction(function.Parameters, function.IsAsync,
                () => EmitFunctionBody(function.Parameters, function.Body, function.ReturnStmt, function.IsAsync));
        });
        return new LuaCode(text, Precedence.Literal);
    }

    #region Defer

    /// <summary>
    /// Records a deferred call on the enclosing function's list. The function and its arguments
    /// are evaluated here, as Go does; a deferred block is a closure and sees its variables as they
    /// are when it runs.
    /// </summary>
    private void EmitDefer(DeferStmt defer)
    {
        if (_function.DeferList is not { } list) return;

        if (defer.Block != null)
        {
            EmitDeferredBlock(list, defer.Block);
            return;
        }

        if (defer.Call is FunctionCallExpr { IsOptional: true } optional)
        {
            var callee = _gen.Isolate(() => Repeatable(Lower(optional.Callee)), out var prerequisites);
            var isOpen = _gen.OpenScope(prerequisites, _isLast);
            _gen.BeginBlock($"if {callee} ~= nil then");
            var function = optional.Extension != null ? ResolveExtension(optional.Extension) : optional.OverloadName != null ? $"{callee}.{optional.OverloadName}" : callee.ToString();
            var receiver = optional.Extension != null || optional.OverloadName != null ? ", " + callee : "";
            _gen.Statement(() => WriteDeferral(list, function + receiver, [], ArgumentsOfCall(optional.Arguments, optional.CallbackPosition), codes => codes));
            _gen.EndBlock();
            _gen.CloseScope(isOpen);
            return;
        }

        _gen.Statement(() =>
        {
            switch (defer.Call)
            {
                case FunctionCallExpr call when call.Extension != null:
                    WriteDeferral(list, ResolveExtension(call.Extension), [new Operand(call.Callee)], ArgumentsOfCall(call.Arguments, call.CallbackPosition), codes => codes);
                    break;
                case FunctionCallExpr { OverloadName: { } overload } call:
                    WriteDeferral(list, null, [new Operand(call.Callee, Precedence.Prefix)], ArgumentsOfCall(call.Arguments, call.CallbackPosition), codes => MethodOf(codes, "", overload));
                    break;
                case FunctionCallExpr call:
                    WriteDeferral(list, null, [new Operand(call.Callee)], ArgumentsOfCall(call.Arguments, call.CallbackPosition), codes => codes);
                    break;
                case MethodCallExpr { Extension: { } extension } call:
                    WriteDeferral(list, ResolveExtension(extension), [new Operand(call.Object)], ArgumentsOfCall(call.Arguments, call.CallbackPosition), codes => codes);
                    break;
                case MethodCallExpr { IsSuper: true } call when !CallsHostMethod(call):
                    WriteDeferral(list, $"{_superClassName}.{CalledMethod(call)}", [new Operand(call.Object)], ArgumentsOfCall(call.Arguments, call.CallbackPosition), codes => codes);
                    break;
                case MethodCallExpr call:
                {
                    var suffix = call.IsSuper ? ".Super" : "";
                    WriteDeferral(list, null, [new Operand(call.Object, Precedence.Prefix)], ArgumentsOfCall(call.Arguments, call.CallbackPosition), codes => MethodOf(codes, suffix, CalledMethod(call)));
                    break;
                }
                case { } expression:
                    Discard(expression);
                    break;
            }
        }, _isLast);

        LuaCode[] MethodOf(LuaCode[] codes, string suffix, string method)
        {
            var receiver = Repeatable(LuaCode.Join(Precedence.Prefix, codes[0], suffix));
            return [LuaCode.Join(Precedence.Prefix, receiver, ".", method), receiver, .. codes[1..]];
        }
    }

    private void WriteDeferral(string list, string? function, Operand[] receiver, Operand[] arguments, Func<LuaCode[], LuaCode[]> arrange)
    {
        var codes = arrange(LowerInOrder([.. receiver, .. arguments]));
        _gen.Write($"{_gen.GetDeferHelper()}({list}");
        if (function != null) _gen.Write(", " + function);
        foreach (var code in codes)
        {
            _gen.Write(", ");
            _gen.Write(code);
        }
        _gen.Write(")");
    }

    private void EmitDeferredBlock(string list, List<Stmt> block)
    {
        var varargs = VariableUsage.UsesVarargs(block) ? "..." : "";
        _gen.Write(varargs.Length > 0 ? $"{_gen.GetDeferHelper()}({list}, function" : $"{list}[#{list} + 1] = function");
        WriteFunction(varargs, () => EmitPlainBody(varargs.Length > 0, block, null));
        if (varargs.Length > 0) _gen.Write(", ...)");
        _gen.EndStatement();
    }

    #endregion

    #region Try

    /// <summary>
    /// Emits a try statement as a call of the try helper, each block as a function of its own. A
    /// statement whose blocks return from the enclosing function returns the values the helper
    /// hands on; one whose blocks use the enclosing function's <c>...</c> passes it on.
    /// </summary>
    private void EmitTry(TryStmt statement)
    {
        var helper = _gen.GetTryHelper();
        var marker = _gen.GetReturnMarker();
        var usesVarargs = VariableUsage.UsesVarargs(statement);
        var returns = statement.Body.Concat(statement.Catch?.Body ?? []).Any(Returns);
        var result = _gen.InternalName("__try");
        var enclosing = _function;

        if (returns) _gen.BeginBlock("do");
        _gen.Write(returns ? $"local {result} = {helper}(" : helper + "(");
        WriteBlock(statement.Body, null, marker);
        _gen.Write(", ");
        if (statement.Catch != null) WriteBlock(statement.Catch.Body, statement.Catch.Name != null ? ResolveName(statement.Catch.Name) : "_", marker);
        else _gen.Write("nil");
        _gen.Write(", ");
        if (statement.Finally != null) WriteBlock(statement.Finally, null, null);
        else _gen.Write("nil");
        _gen.Write(statement.Catch == null && statement.Finally == null ? ", true" : usesVarargs ? ", false" : "");
        _gen.Write(usesVarargs ? ", ...)" : ")");
        _gen.EndStatement();
        if (!returns) return;

        EmitReturned(result);
        _gen.EndBlock();

        void WriteBlock(List<Stmt> block, string? errorName, string? returnMarker)
        {
            var parameters = new List<string>();
            if (errorName != null) parameters.Add(errorName);
            if (VariableUsage.UsesVarargs(block)) parameters.Add("...");
            _gen.Write("function");
            WriteFunction(string.Join(", ", parameters), () =>
            {
                _function = new FunctionContext { ReturnMarker = returnMarker, ReturnsSelf = enclosing.ReturnsSelf, ReturnsOneValue = enclosing.ReturnsOneValue, DeferList = enclosing.DeferList };
                EmitStatements(block);
            });
        }
    }

    private static bool Returns(Stmt statement) => VariableUsage.OwnNodes(statement).Any(node => node is ReturnStmt or GuardStmt);

    /// <summary>Returns the values a block running in a function of its own returned, which <paramref name="result"/> holds then.</summary>
    private void EmitReturned(string result)
    {
        var marker = _function.ReturnMarker != null ? _function.ReturnMarker + ", " : "";
        var values = _function.ReturnsSelf ? "self" : $"{_gen.GetUnpackHelper()}({result}, 1, {result}.n)";
        _gen.WriteStatement($"if {result} then return {marker}{values} end");
    }

    #endregion

    #region Close

    /// <summary>Whether <paramref name="statement"/> declares a <c>&lt;close&gt;</c> variable on a target that does not close it by itself.</summary>
    private bool ClosesByHand(Stmt statement) => ClosedVariable(statement) != null && !_gen.Features.HasCloseLocal;

    private static AttribVar? ClosedVariable(Stmt statement) => ClosedAtJump.ClosedVariable(statement);

    /// <summary>
    /// Writes what follows a <c>&lt;close&gt;</c> variable in its block as a function called by a
    /// helper, which closes the variable however the function ends. What leaves the block is then
    /// done behind the call: a <c>return</c> as for a try statement, a jump by its number.
    /// </summary>
    private void EmitClosing(LocalDecl declaration, List<Stmt> rest, ReturnStmt? returnStatement)
    {
        var helper = _gen.GetCloseHelper();
        var variable = ResolveName(ClosedVariable(declaration)!.Name);
        var varargs = UsesVarargs(rest, returnStatement) ? "..." : "";
        var exports = _blockDepth == 1 && _exports.Count > 0;
        var returns = exports || returnStatement != null || rest.Any(Returns);
        var result = _gen.InternalName("__closed");
        var enclosing = _function;
        var jumps = new List<Stmt>();
        var endsLoopBody = enclosing.Loops.TryPeek(out var loop) ? loop.BodyDepth == _blockDepth : enclosing.DepthAtLoopEnd == _blockDepth;

        int? depthAtLoopEnd = endsLoopBody ? _blockDepth + 1 : null;
        var topDepth = _topDepth;
        if (_blockDepth == topDepth) _topDepth++;

        var call = _gen.Capture(() =>
        {
            _gen.Write($"{helper}({variable}, function");
            _blockDepth--;
            WriteFunction(varargs, () =>
            {
                _function = new FunctionContext
                {
                    ReturnMarker = _gen.GetReturnMarker(),
                    ReturnsSelf = enclosing.ReturnsSelf,
                    ReturnsOneValue = enclosing.ReturnsOneValue,
                    DeferList = enclosing.DeferList,
                    Jumps = jumps,
                    DepthAtLoopEnd = depthAtLoopEnd,
                };
                EmitBlockStatements(rest, returnStatement, exports);
                if (exports) EmitExports();
            });
            _blockDepth++;
            _gen.Write(varargs.Length > 0 ? ", ...)" : ")");
        });

        _topDepth = topDepth;

        _gen.WriteStatement(LuaCode.Join(Precedence.Prefix, returns || jumps.Count > 0 ? $"local {result} = " : "", new LuaCode(call, Precedence.Prefix)));
        for (var i = 0; i < jumps.Count; i++)
        {
            _gen.BeginBlock($"if {result} == {i + 1} then");
            _isLast = _endsBlock = true;
            _blockDepth++;
            EmitStatement(jumps[i]);
            _blockDepth--;
            _gen.EndBlock();
        }
        if (returns) EmitReturned(result);
    }

    /// <summary>
    /// Writes the labels at the end of a block again behind the function holding the rest of it,
    /// where the jumps written before that function find them.
    /// </summary>
    private void EmitEndLabels(List<Stmt> before, List<Stmt> rest)
    {
        var labels = rest.AsEnumerable().Reverse().TakeWhile(statement => statement is LabelStmt).ToList();
        if (labels.Count == 0) return;

        var targets = before.SelectMany(VariableUsage.OwnNodes).OfType<GotoStmt>().Select(jump => jump.LabelName.Name).ToHashSet();
        foreach (var label in labels.Cast<LabelStmt>().Where(label => targets.Contains(label.Name.Name))) EmitStatement(label);
    }

    /// <summary>
    /// Leaves a function holding the rest of a block for <paramref name="jump"/>, a <c>break</c> or
    /// <c>continue</c> of a loop around it.
    /// </summary>
    private void EmitOuterJump(List<Stmt> jumps, Stmt jump)
    {
        var depth = (jump as BreakStmt)?.Depth;
        var index = jumps.FindIndex(known => (known as BreakStmt)?.Depth == depth);
        if (index < 0)
        {
            index = jumps.Count;
            jumps.Add(jump);
        }

        EmitJump($"return {index + 1}");
    }

    #endregion

    #region Variables

    /// <summary>
    /// Writes a declaration whose variables are declared in front of the body of a loop already,
    /// where a <c>&lt;close&gt;</c> variable would be closed at the wrong time. It gets one of its own.
    /// </summary>
    private void EmitClosedCopy(LocalDecl declaration)
    {
        var variables = declaration.Variables.Select(variable => variable.Name).ToList();
        var outer = variables.Select(ResolveName).ToList();
        _declaredByLoop.ExceptWith(variables.Select(name => name.Sym));
        for (var i = 0; i < variables.Count; i++) _renamed[variables[i].Sym] = _gen.FreshName(outer[i] + "_");
        EmitLocal(declaration);
        _gen.WriteStatement($"{string.Join(", ", outer)} = {string.Join(", ", variables.Select(EmittedName))}");
        for (var i = 0; i < variables.Count; i++) _renamed[variables[i].Sym] = outer[i];
    }

    private void EmitLocal(LocalDecl declaration)
    {
        if (_gen.Features.HasCloseLocal && declaration.Variables.Any(variable => variable.IsClosed && _declaredByLoop.Contains(variable.Name.Sym)))
        {
            EmitClosedCopy(declaration);
            return;
        }

        var names = declaration.Variables.Select(variable => ResolveName(variable.Name)).ToList();
        var isDeclared = declaration.Variables.Any(variable => _declaredByLoop.Contains(variable.Name.Sym) || _table.Contains(variable.Name));
        var targets = string.Join(", ", names);
        if (declaration.Values.Count == 0)
        {
            if (!isDeclared) _gen.WriteStatement("local " + targets);
            return;
        }

        var attributed = declaration.Variables.Zip(names, (variable, name) => name + AttributeOf(variable)).ToList();
        var header = isDeclared ? targets : "local " + string.Join(", ", attributed);
        var frozen = declaration.Variables.Zip(declaration.Values, (variable, value) => IsTableConstructor(value) && IsFrozen(variable.Name)).ToList();
        _gen.Statement(() =>
        {
            LuaCode[] values;
            if (declaration.Values is [var value] && !frozen[0] && attributed.SequenceEqual(names) && !names.Exists(IsEnvironment))
            {
                var destination = names.Count == 1 ? Destination.Variable(names[0]) : Destination.List(names);
                destination.Declares = !isDeclared;
                values = [Lower(value, destination, names.Count > 1)];
                if (destination.IsUsed) return;
            }
            else
            {
                values = LowerInOrder(OpenList(declaration.Values, names.Count > declaration.Values.Count));
                for (var i = 0; i < frozen.Count; i++)
                {
                    if (frozen[i]) values[i] = LuaCode.Join(Precedence.Prefix, _gen.GetFreezeHelper(), "(", values[i], ")");
                }
            }

            _gen.Write(header + " = ");
            WriteList(values);
        }, keepsScope: !declaration.Variables.TrueForAll(variable => _table.Contains(variable.Name)));
    }

    private bool IsFrozen(NameRef variable) => pkg.Syms.GetByID(variable.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.DeepFreeze);

    private static bool IsTableConstructor(Expr value) => value is TableConstructorExpr || (value is ParenExpr paren && IsTableConstructor(paren.Inner));

    private string AttributeOf(AttribVar variable) => variable.Attribute switch
    {
        "const" when _gen.Features.HasConstLocal => " <const>",
        "close" when _gen.Features.HasCloseLocal => " <close>",
        _ => "",
    };

    private void EmitAssignment(AssignStmt assignment)
    {
        if (assignment.Targets.Any(IsWrittenByCall))
        {
            EmitAssignmentThroughCalls(assignment);
            return;
        }

        if (assignment is { Targets: [NameExpr name], Values: [FunctionDefExpr { IsNamed: true } function] })
        {
            EmitFunction("function " + ResolveName(name.Name), function.Parameters, function.Body, function.ReturnStmt, function.IsAsync);
            return;
        }

        _gen.Statement(() =>
        {
            if (assignment is { Targets: [var target], Values: [var value] } && StoresDirectly(target, value)) return;

            var places = assignment.Targets.Select(PlaceOf).ToList();
            var codes = LowerInOrder([.. places.SelectMany(place => place.Operands), .. OpenList(assignment.Values, assignment.Targets.Count > assignment.Values.Count)]);
            var next = 0;
            var targets = new LuaCode[places.Count];
            for (var i = 0; i < places.Count; i++)
            {
                targets[i] = places[i].Write(codes[next..(next + places[i].Operands.Length)]);
                next += places[i].Operands.Length;
            }

            WriteList(targets);
            _gen.Write(" = ");
            WriteList(codes[next..]);
        }, _isLast);
    }

    /// <summary>
    /// Writes an assignment whose value takes statements so that they store it themselves, and
    /// returns whether it did: <c>t.x = t.x ?? v</c> as <c>if t.x == nil then t.x = v end</c>, and
    /// a match expression assigned to a variable as arms assigning it.
    /// </summary>
    private bool StoresDirectly(Expr target, Expr value)
    {
        if (Unwrap(value) is BinaryExpr { Op: BinaryOp.NilCoalesce, Extension: null } fallback
            && IsRepeatable(target) && IsSamePlace(target, Unwrap(fallback.Left)))
        {
            var place = Lower(target);
            _gen.Prerequisite(() => EmitUnlessSet(place, fallback.Right, NamesIn(target)));
            return true;
        }

        if (target is not NameExpr name) return false;

        var variable = _gen.IndexBase != 1 && IsIpairs(name) ? _gen.GetIpairsHelper() : ResolveName(name.Name);
        var destination = Destination.Variable(variable, _usage.IsShared(name.Name));
        var code = Lower(value, destination);
        if (!destination.IsUsed) _gen.Write(destination.Store(code));
        return true;
    }

    /// <summary>Whether an assignment to <paramref name="target"/> calls an <c>operator []=</c>: that of an extension, or one of several a class has.</summary>
    private static bool IsWrittenByCall(Expr target) => target is IndexAccessExpr access && (access.Extension != null || access.OverloadName != null);

    /// <summary>
    /// Emits an assignment with a target written by a call, see <see cref="IsWrittenByCall"/>, which is
    /// a statement of its own. What finds the targets and the values are taken first, in the order they are
    /// written. The targets then receive their values one after the other.
    /// </summary>
    private void EmitAssignmentThroughCalls(AssignStmt assignment)
    {
        var (targets, values) = (assignment.Targets, assignment.Values);
        var assigned = targets.Select(Unwrap).OfType<NameExpr>().Select(target => target.Name.Sym).ToHashSet();
        _gen.Statement(() =>
        {
            var places = targets.Select(target => IsWrittenByCall(target) && target is IndexAccessExpr access
                ? new Place([new Operand(access.Object), new Operand(access.Index)], codes => codes[0])
                : PlaceOf(target)).ToList();
            var operands = places.SelectMany(place => place.Operands).ToArray();
            var codes = LowerInOrder([.. operands, .. OpenList(values, targets.Count > values.Count)]);
            if (targets is [var only] && values.Count == 1)
            {
                _gen.Write(StoreIn(only, places[0], codes[..^1], codes[^1]));
                return;
            }

            for (var i = 0; i < operands.Length; i++)
                if (!KeepsValue(operands[i].Expression, assigned)) codes[i] = Spill(codes[i]);

            var stored = StoreValues(assignment, assigned, codes[operands.Length..]);
            var start = 0;
            for (var i = 0; i < targets.Count; i++)
            {
                var found = codes[start..(start + places[i].Operands.Length)];
                start += found.Length;
                _gen.Prerequisite(() => _gen.WriteStatement(StoreIn(targets[i], places[i], found, stored[i])));
            }
        }, _isLast);
    }

    private LuaCode StoreIn(Expr target, Place place, LuaCode[] found, LuaCode value) => target switch
    {
        IndexAccessExpr { Extension: { } extension } => Call(ResolveExtension(extension), [.. found, value]),
        IndexAccessExpr { OverloadName: { } overload } => CallOverload(overload, [.. found, value]),
        _ => LuaCode.Join(Precedence.Or, place.Write(found), " = ", value),
    };

    /// <summary>
    /// Stores the values of an assignment with several targets in variables, but for those that stay the same while
    /// the variables <paramref name="assigned"/> are set, and returns the value of each target.
    /// </summary>
    private LuaCode[] StoreValues(AssignStmt assignment, HashSet<SymID> assigned, LuaCode[] codes)
    {
        var (targets, values) = (assignment.Targets, assignment.Values);
        var stored = new LuaCode[targets.Count];
        var names = new List<string>();
        var taken = new List<LuaCode>();
        for (var i = 0; i < Math.Max(targets.Count, values.Count); i++)
        {
            var isKept = values.Count <= targets.Count && i < values.Count && KeepsValue(values[i], assigned);
            if (i < values.Count && !isKept) taken.Add(codes[i]);
            if (i >= targets.Count) continue;
            if (!isKept) names.Add(_gen.FreshTemp());
            stored[i] = isKept ? codes[i] : names[^1];
        }

        if (names.Count == 0) return stored;

        var last = LuaCode.Join(Precedence.Or, [.. taken.SelectMany((code, index) => index == 0 ? new[] { code } : [", ", code])]);
        _gen.DeclareBefore(string.Join(", ", names), taken.Count > 0 ? last : null);
        return stored;
    }

    /// <summary>Whether <paramref name="expression"/> has the same value after code of the program ran and the variables <paramref name="assigned"/> were set.</summary>
    private bool KeepsValue(Expr expression, HashSet<SymID> assigned) => Unwrap(expression) switch
    {
        NilLiteralExpr or BoolLiteralExpr or NumberLiteralExpr or StringLiteralExpr or NameExpr { EnumMember: not null } => true,
        NameExpr name => _usage.IsConstant(name.Name) || !_usage.IsShared(name.Name) && !assigned.Contains(name.Name.Sym),
        _ => false,
    };

    #endregion

    private void WriteList(ReadOnlySpan<LuaCode> codes)
    {
        for (var i = 0; i < codes.Length; i++)
        {
            if (i > 0) _gen.Write(", ");
            _gen.Write(codes[i]);
        }
    }
}
