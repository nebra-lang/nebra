using Nebra.IR;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    /// <summary><paramref name="number"/> as it is written in the source, unless the target cannot read it that way.</summary>
    private string NumberText(NumberLiteralExpr number)
    {
        if (number.Kind != NumberKind.HexFloat || _gen.Features.HasHexadecimalFloats) return number.Raw;
        return _folder.Fold(number)?.ToString() ?? "1e999";
    }

    /// <summary>
    /// The Lua for <paramref name="expr"/>. Statements it needs are written before the statement
    /// it is part of. If <paramref name="destination"/> is given, they may store the value there;
    /// if <paramref name="isOpen"/>, all values of a call are used.
    /// </summary>
    private LuaCode Lower(Expr expr, Destination? destination = null, bool isOpen = false)
    {
        if (expr is BinaryExpr or UnaryExpr && _folder.Fold(expr) is { } folded) return folded;

        switch (expr)
        {
            case NilLiteralExpr:
                return new LuaCode("nil", Precedence.Literal);
            case BoolLiteralExpr boolean:
                return new LuaCode(boolean.Value ? "true" : "false", Precedence.Literal);
            case NumberLiteralExpr number:
                return new LuaCode(NumberText(number), Precedence.Literal);
            case StringLiteralExpr text:
                return new LuaCode(LuaString.Quote(text.Value), Precedence.Literal);
            case VarargExpr:
                return new LuaCode("...", Precedence.Literal);
            case NameExpr name:
                return LowerName(name);
            case ParenExpr paren:
                return LowerParentheses(paren, destination);
            case NonNilAssertExpr assertion:
                return LowerAsOneValue(assertion.Inner, destination, isOpen);
            case TypeCastExpr cast when NamesSeveralTypes(cast):
                return Lower(cast.Inner, destination, isOpen);
            case TypeCastExpr cast:
                return LowerAsOneValue(cast.Inner, destination, isOpen);
            case BinaryExpr binary:
                return LowerBinary(binary, destination);
            case UnaryExpr unary:
                return LowerUnary(unary);
            case FunctionDefExpr function:
                return LowerFunction(function);
            case DotAccessExpr access:
                return LowerAccess(access, destination);
            case IndexAccessExpr { Extension: { } extension } access:
                return Call(ResolveExtension(extension), LowerInOrder(Nested(access.Object), new Operand(access.Index)));
            case IndexAccessExpr { OverloadName: { } overload } access:
                return CallOverload(overload, LowerInOrder(Nested(access.Object, Precedence.Prefix), new Operand(access.Index)));
            case IndexAccessExpr access:
            {
                var place = PlaceOf(access);
                return place.Write(LowerInOrder(place.Operands));
            }
            case FunctionCallExpr call:
                return LowerCall(call, destination, isOpen);
            case MethodCallExpr call:
                return LowerMethodCall(call);
            case TableConstructorExpr table:
                return LowerTable(table);
            case InterpolatedStringExpr text:
                return LowerInterpolation(text);
            case IncDecExpr step:
                return LowerStep(step, destination);
            case TypeCheckExpr check:
                return LowerTypeCheck(check);
            case TypeOfExpr typeOf:
                return LowerTypeOf(typeOf);
            case InstanceOfExpr instanceOf:
                return LowerInstanceOf(instanceOf);
            case MatchExpr match:
                return LowerMatch(match, destination);
            case AwaitExpr { Expression: var awaited } wait when Unwrap(awaited) is FunctionCallExpr { IsOptional: true } call:
                return LowerOptionalCall(wait, call, destination, isOpen);
            case AwaitExpr wait:
                return LowerAwait(wait);
            case NewExpr creation:
                return LowerNew(creation);
            default:
                return new LuaCode("nil", Precedence.Literal);
        }
    }

    private LuaCode LowerName(NameExpr name)
    {
        if (name is { Enum: { } enumeration, EnumMember: { } member })
        {
            return enumeration.IsDeclared || member.Value == null
                ? $"{HostEnumTable(enumeration)}.{member.Name}"
                : _folder.Write(member.Value);
        }

        if (name.CallsResolvedOverload && _overloadVariants.TryGetValue(name.Name.Sym, out var variant))
        {
            _mentioned.Add(name.Name.Sym);
            return variant;
        }

        if (name.OverloadName != null && StaticMemberTable(name.Name.Sym) is { } table) return $"{table}.{name.OverloadName}";
        if (UnpackMissingHere(name) is { } unpack) return unpack;
        if (_gen.IndexBase != 1 && IsIpairs(name)) return _gen.GetIpairsHelper();
        return ResolveName(name.Name);
    }

    /// <summary>
    /// What stands for unpack where <paramref name="expression"/> is the spelling of it that the
    /// target does not have, as each version of Lua has only one: a local bound at the top of the
    /// chunk. A file that assigns this spelling itself reads what it assigned, and so do the other
    /// files of the program as soon as there is something. <c>null</c> where the code stays as it is.
    /// </summary>
    private LuaCode? UnpackMissingHere(Expr expression)
    {
        var hasMember = _gen.Features.HasTableUnpack;
        var isMissing = expression switch
        {
            NameExpr { Name: { Name: "unpack" } name } => hasMember && IsExternal(name),
            DotAccessExpr { IsOptional: false, FieldName.Name: "unpack", Object: NameExpr { Name: { Name: "table" } owner } } => !hasMember && IsExternal(owner),
            _ => false,
        };
        var written = hasMember ? ReplacedFunctions.Unpack : ReplacedFunctions.TableUnpack;
        if (!isMissing || _replaced.IsAssignedIn(file, written)) return null;
        if (hasMember && _environment.IsReplaced) return $"({ReplacedFunctions.Unpack} or {_gen.GetUnpackHelper()})";
        if (!_replaced.Contains(written)) return _gen.GetUnpackHelper();

        var (function, member) = (_gen.Global("unpack"), $"{_gen.Global("table")}.unpack");
        return hasMember ? $"({function} or {member})" : $"({member} or {function})";
    }

    /// <summary>
    /// Keeps the parentheses of the source where they matter to Lua: around an operator, for whose
    /// reader they were written, and around a call or <c>...</c>, which they cut to one value.
    /// </summary>
    private LuaCode LowerParentheses(ParenExpr paren, Destination? destination)
    {
        return CutToOneValue(paren.Inner, Lower(paren.Inner, destination?.ForOneValue())).AtLeast(Precedence.Literal);
    }

    /// <summary>The operand of <c>as</c> or <c>!</c>, which speak of one value, where <paramref name="isOpen"/> says that all of a call would be used.</summary>
    private LuaCode LowerAsOneValue(Expr operand, Destination? destination, bool isOpen)
    {
        var code = Lower(operand, destination?.ForOneValue());
        return isOpen && destination is not { IsUsed: true } && MayLeaveSeveralValues(operand) ? CutToOneValue(operand, code) : code;
    }

    /// <summary>Whether <paramref name="cast"/> names a type for each of several values, as <c>load() as (number, string)</c> does, and so keeps them all.</summary>
    private static bool NamesSeveralTypes(TypeCastExpr cast) => cast.TargetType is TupleTypeRef or VariadicTypeRef;

    /// <summary>Puts the Lua of <paramref name="expression"/> in parentheses if it could have several values.</summary>
    private static LuaCode CutToOneValue(Expr expression, LuaCode code)
    {
        var isOpen = Unwrap(expression) is VarargExpr or FunctionCallExpr or MethodCallExpr or AwaitExpr && !code.IsName && code.Precedence >= Precedence.Literal;
        return isOpen ? LuaCode.Join(Precedence.Prefix, "(", code, ")") : code;
    }

    #region Access

    private LuaCode LowerAccess(DotAccessExpr access, Destination? destination)
    {
        if (access.IsOptional) return LowerOptionalAccess(access, destination);
        if (access.Extension != null) return Call(ResolveExtension(access.Extension), LowerInOrder(Nested(access.Object)));
        if (UnpackMissingHere(access) is { } unpack) return unpack;

        var place = PlaceOf(access);
        return place.Write(LowerInOrder(place.Operands));
    }

    /// <summary>
    /// Reads a member of a value that may be missing: <c>a and a.b</c>, or an <c>if</c> when the
    /// value could also be <c>false</c>, which <c>and</c> would hand on.
    /// </summary>
    private LuaCode LowerOptionalAccess(DotAccessExpr access, Destination? destination)
    {
        if (!MayBeFalse(TypeOf(access.Object)))
        {
            var owner = Repeatable(Lower(access.Object));
            return LuaCode.Join(Precedence.And, owner, " and ", Member(owner));
        }

        var target = CanStoreFirst(destination) && (destination!.Declares || !destination.IsVisible) ? destination : NewTemporary();
        var code = Lower(access.Object, target);
        if (!target.IsUsed) StoreBefore(target, code);
        _gen.Prerequisite(() => EmitWhen(LuaCode.Join(Precedence.Comparison, target.Result, " ~= nil"), () => WriteStore(target, Member(target.Result))));
        return target.Result;

        LuaCode Member(LuaCode owner) => access.Extension != null
            ? Call(ResolveExtension(access.Extension), owner)
            : LuaCode.Join(Precedence.Prefix, owner, ".", access.OverloadName ?? access.FieldName.Name);
    }

    private Operand KeyOperand(Expr key, bool usesIndexOperator = false) =>
        new(key, Write: () => usesIndexOperator || _gen.IndexBase == 1 ? Lower(key) : LowerKey(key));

    /// <summary>
    /// The key an element is stored under in Lua, whose lists start at 1: a number is shifted by
    /// the configured index base, and a value only known at runtime by a helper if it is one.
    /// </summary>
    private LuaCode LowerKey(Expr key)
    {
        var offset = 1 - _gen.IndexBase;
        if (_folder.TryFold(key, out var constant))
        {
            return constant.Value switch
            {
                long integer => _folder.Literal(new ConstantFolder.Constant(integer + offset)) ?? Lower(key),
                double real => _folder.Literal(new ConstantFolder.Constant(real + offset)) ?? Lower(key),
                _ => Lower(key),
            };
        }

        var kind = KindOfKey(TypeOf(key));
        switch (kind == KeyKind.Any && IsArithmetic(key) ? KeyKind.Number : kind)
        {
            case KeyKind.Other:
                return Lower(key);
            case KeyKind.Any:
                return Call(_gen.GetKeyHelper(), Lower(key));
        }

        if (Unwrap(key) is BinaryExpr { Extension: null, Op: BinaryOp.Add or BinaryOp.Sub } sum
            && _folder.TryFold(sum.Right, out var addend) && IntegerValue(addend.Value) is { } step
            && KindOfKey(TypeOf(sum.Left)) == KeyKind.Number)
        {
            offset += sum.Op == BinaryOp.Add ? step : -step;
            key = sum.Left;
        }

        var code = Lower(key);
        return offset == 0 ? code : LuaCode.Join(Precedence.Additive, code.AtLeast(Precedence.Additive), offset < 0 ? " - " : " + ", Math.Abs(offset).ToString());
    }

    /// <summary>Whether <paramref name="key"/> is calculated. Its type may be unknown, but as a key only a number makes sense.</summary>
    private static bool IsArithmetic(Expr key) => Unwrap(key) switch
    {
        BinaryExpr { Extension: null, JoinsText: false, Op: BinaryOp.Add or BinaryOp.Sub or BinaryOp.Mul or BinaryOp.Div or BinaryOp.FloorDiv or BinaryOp.Mod or BinaryOp.Pow } => true,
        UnaryExpr { Extension: null, Op: UnaryOp.Negate } => true,
        _ => false,
    };

    private static int? IntegerValue(object? value) => value switch
    {
        long integer when Math.Abs(integer) < 1_000_000 => (int)integer,
        double real when Math.Abs(real) < 1_000_000 && real == Math.Floor(real) => (int)real,
        _ => null,
    };

    /// <summary>What a key can be at runtime: always a number, never one, or either.</summary>
    private enum KeyKind
    {
        Number,
        Other,
        Any,
    }

    private KeyKind KindOfKey(IR.Type? type)
    {
        switch (type)
        {
            case null:
                return KeyKind.Any;
            case UnionType union:
            {
                var kinds = union.Types.Select(KindOfKey).Distinct().ToList();
                return kinds is [var only] ? only : KeyKind.Any;
            }
            case LiteralType literal:
                return KindOfKey(literal.BaseType);
            case EnumType { Members.Count: > 0 } enumeration:
                if (enumeration.Members.All(member => member.Value is string)) return KeyKind.Other;
                return enumeration.Members.All(member => member.Value is long or double) ? KeyKind.Number : KeyKind.Any;
            case TypeParameterType { ExtendsBound: { } bound } when pkg.Types.GetByID(bound, out var boundType):
                return KindOfKey(boundType);
            default:
                return type.Kind switch
                {
                    TypeKind.PrimitiveNumber => KeyKind.Number,
                    TypeKind.PrimitiveAny or TypeKind.TypeParameter or TypeKind.IndexedAccess or TypeKind.Utility
                        or TypeKind.Tuple or TypeKind.Variadic or TypeKind.Named or TypeKind.Parameterized => KeyKind.Any,
                    _ => KeyKind.Other,
                };
        }
    }

    #endregion

    #region Calls

    private LuaCode LowerCall(FunctionCallExpr call, Destination? destination, bool isOpen)
    {
        if (LowerReflectOf(call) is { } reflected) return reflected;
        if (call.IsOptional) return LowerOptionalCall(call, call, destination, isOpen);
        if (call.Extension != null)
            return Call(ResolveExtension(call.Extension), LowerInOrder([Nested(call.Callee), .. ArgumentsOfCall(call.Arguments, call.CallbackPosition)]));
        if (call.OverloadName != null)
            return CallOverload(call.OverloadName, LowerInOrder([Nested(call.Callee, Precedence.Prefix), .. ArgumentsOfCall(call.Arguments, call.CallbackPosition)]));

        if (call is { Callee: NameExpr { Name: { Name: "pairs" } name }, Arguments: [var iterated] }
            && !_gen.Features.HasPairsMetamethod && IsExternal(name) && !_replaced.Contains(ReplacedFunctions.Pairs) && DeclaresOperator(iterated, "__pairs"))
            return Call(_gen.GetPairsHelper(), LowerInOrder(new Operand(iterated)));

        var callee = CalleeOf(call.Callee);
        var receivers = _gen.Isolate(() => LowerInOrder(callee.Operands), out var before);
        var arguments = LowerArguments(call.Arguments, call.CallbackPosition, out var statements, out var early);
        if (before != null) _gen.Prerequisite(before);

        var function = callee.Write(receivers).AtLeast(Precedence.Prefix);
        if (statements == null) return Call(function, arguments);

        var isFixed = Unwrap(call.Callee) is DotAccessExpr access && TypeOf(access.Object) is ClassType or ClassTableType;
        var lookup = EffectsOf(isFixed ? callee.Operands.Select(operand => operand.Expression) : [call.Callee]);
        if (lookup.ConflictsWith(early)) function = Spill(function);
        _gen.Prerequisite(statements);
        return Call(function, arguments);
    }

    /// <summary>
    /// Lowers the arguments of a call, which Lua evaluates after it looked the function up. The
    /// <paramref name="statements"/> they need, if any, have the <paramref name="early"/> effects.
    /// </summary>
    private LuaCode[] LowerArguments(List<Expr> arguments, int callbackPosition, out OutputBuffer? statements, out Effects early)
    {
        var last = -1;
        var codes = _gen.Isolate(() => LowerInOrder(ArgumentsOfCall(arguments, callbackPosition), out last), out statements);
        early = EffectsOf(arguments.Take(last + 1));
        return codes;
    }

    /// <summary>
    /// Calls a function that may be missing. Its arguments are only evaluated when it is not.
    /// <paramref name="expression"/> is the call itself, or the <c>await</c> of it.
    /// </summary>
    private LuaCode LowerOptionalCall(Expr expression, FunctionCallExpr call, Destination? destination, bool isOpen)
    {
        if (destination == null || !CanDeclareFirst(destination, call))
        {
            if (isOpen && MayGiveSeveralValues(expression)) return LowerInFunction(expression);
            if (!MayBeFalse(TypeOf(call.Callee)))
            {
                var function = StableCallee(call);
                return LowerShortCircuit(() => function, () => CallPresent(expression, call, function), isOr: false, destination, [expression]);
            }

            destination = NewTemporary();
        }

        var callee = StableCallee(call);
        Claim(destination);
        EmitOptionalCall(expression, call, callee, destination);
        return destination.Result;
    }

    private void EmitOptionalCall(Expr expression, FunctionCallExpr call, LuaCode callee, Destination? destination)
    {
        var condition = LuaCode.Join(Precedence.Comparison, callee, " ~= nil");
        void WriteCall() => _gen.Statement(() =>
        {
            var code = CallPresent(expression, call, callee);
            if (destination is { IsForOneValue: true, TakesAllValues: true } && MayGiveSeveralValues(expression)) code = CutToOneValue(expression, code);
            _gen.Write(destination?.Store(code) ?? code);
        }, keepsScope: true);

        _gen.Prerequisite(() =>
        {
            if (destination is null or { IsReturn: true } or { HoldsNil: true }) EmitWhen(condition, WriteCall);
            else EmitBranches([new Branch(() => condition, WriteCall, call.Span), new Branch(null, () => WriteStore(destination, "nil"), call.Span)]);
        });
    }

    /// <summary>The function of an optional call as a variable that still holds it once the arguments are evaluated.</summary>
    private LuaCode StableCallee(FunctionCallExpr call)
    {
        var callee = Repeatable(Lower(call.Callee));
        return EffectsOf([call.Callee]).ConflictsWith(EffectsOf(call.Arguments)) ? Spill(callee) : callee;
    }

    private LuaCode CallPresent(Expr expression, FunctionCallExpr call, LuaCode callee)
    {
        if (expression is AwaitExpr wait) return LowerAwait(wait, callee);

        var arguments = LowerInOrder(ArgumentsOfCall(call.Arguments, call.CallbackPosition));
        if (call.Extension != null) return Call(ResolveExtension(call.Extension), [callee, .. arguments]);
        return call.OverloadName != null ? CallOverload(call.OverloadName, [callee, .. arguments]) : Call(callee, arguments);
    }

    private LuaCode LowerMethodCall(MethodCallExpr call)
    {
        if (call.Extension == null && !call.IsSuper && TypeOf(call.Object) is not (ClassType or ClassTableType or { Kind: TypeKind.PrimitiveString })) return LowerCallOfField(call);

        var codes = LowerInOrder([call.Extension != null ? Nested(call.Object) : new Operand(call.Object, Precedence.Prefix), .. ArgumentsOfCall(call.Arguments, call.CallbackPosition)]);
        if (call.Extension != null) return Call(ResolveExtension(call.Extension), codes);
        if (call.IsSuper && !CallsHostMethod(call)) return Call($"{_superClassName}.{CalledMethod(call)}", codes);

        var owner = call.IsSuper ? LuaCode.Join(Precedence.Prefix, codes[0], ".Super") : codes[0];
        return Call(LuaCode.Join(Precedence.Prefix, owner, ":", CalledMethod(call)), codes[1..]);
    }

    /// <summary>
    /// Calls a method of a table or an object of unknown type, which may be replaced at any time.
    /// If the statements its arguments need could do that, it is looked up in front of them.
    /// </summary>
    private LuaCode LowerCallOfField(MethodCallExpr call)
    {
        var receiver = Lower(call.Object).AtLeast(Precedence.Prefix);
        var arguments = LowerArguments(call.Arguments, call.CallbackPosition, out var statements, out var early);
        if (statements == null) return Call(LuaCode.Join(Precedence.Prefix, receiver, ":", CalledMethod(call)), arguments);

        if (!early.RunsCode && !early.WritesTables)
        {
            if (EffectsOf([call.Object]).ConflictsWith(early)) receiver = Spill(receiver);
            _gen.Prerequisite(statements);
            return Call(LuaCode.Join(Precedence.Prefix, receiver, ":", CalledMethod(call)), arguments);
        }

        if (!receiver.IsName || EffectsOf([call.Object]).ConflictsWith(early)) receiver = Spill(receiver);
        var function = Spill(LuaCode.Join(Precedence.Prefix, receiver, ".", CalledMethod(call)));
        _gen.Prerequisite(statements);
        return Call(function, [receiver, .. arguments]);
    }

    /// <summary>The method a call reaches: the overload it picked at compile time, or the method's plain name.</summary>
    private static string CalledMethod(MethodCallExpr call) => call.OverloadName ?? call.MethodName.Name;

    #endregion

    #region Statements Of Expressions

    private void EmitExpressionStatement(Expr expression) => _gen.Statement(() => Discard(expression), _isLast);

    /// <summary>Evaluates <paramref name="expression"/> as a statement, for what it does and not for its value.</summary>
    private void Discard(Expr expression)
    {
        switch (Unwrap(expression))
        {
            case IncDecExpr step:
                EmitStep(step);
                break;
            case FunctionCallExpr { IsOptional: true } call:
                EmitOptionalCall(call, call, StableCallee(call), null);
                break;
            case AwaitExpr { Expression: var awaited } wait when Unwrap(awaited) is FunctionCallExpr { IsOptional: true } call:
                EmitOptionalCall(wait, call, StableCallee(call), null);
                break;
            case FunctionCallExpr or MethodCallExpr or NewExpr or AwaitExpr when Lower(Unwrap(expression)) is { IsName: false } code:
                _gen.Write(code);
                break;
            case var other when EffectsOf([other]).RunsCode:
                Spill(Lower(other));
                break;
        }
    }

    /// <summary>Writes <c>x = x + 1</c> with everything that finds <c>x</c> evaluated once.</summary>
    private void EmitStep(IncDecExpr step)
    {
        var place = PlaceOfStep(step.Target);
        _gen.Prerequisite(() => WriteStep(place, Stepped(place.Value, step)));
    }

    /// <summary>The variable, field or element a step changes: what reads its value and what the statement storing another one is.</summary>
    private sealed record SteppedPlace(LuaCode Value, Func<LuaCode, LuaCode> Store);

    private static LuaCode Stepped(LuaCode value, IncDecExpr step) => step.OverloadName != null
        ? CallOverload(step.OverloadName, [value, "1"])
        : LuaCode.Join(Precedence.Additive, value.AtLeast(Precedence.Additive), step.IsIncrement ? " + 1" : " - 1");

    private void WriteStep(SteppedPlace place, LuaCode value) => _gen.WriteStatement(place.Store(value));

    /// <summary>
    /// The place <paramref name="target"/> names, with everything that finds it evaluated once. The
    /// operators of an extension reading and writing an element are functions, called with its table and key.
    /// </summary>
    private SteppedPlace PlaceOfStep(Expr target)
    {
        var element = Unwrap(target) as IndexAccessExpr;
        var place = element != null ? PlaceOfElement(element) : PlaceOf(target);
        var codes = LowerInOrder(place.Operands);
        var reading = EffectsOf([target]);
        for (var i = 0; i < codes.Length; i++)
        {
            var operand = place.Operands[i].Expression;
            if (reading.RunsCode && Unwrap(operand) is NameExpr && EffectsOf([operand]).ConflictsWith(reading)) codes[i] = Spill(codes[i]);
            else if (!IsRepeatable(operand)) codes[i] = Repeatable(codes[i]);
        }

        var value = element switch
        {
            { Extension: { } reader } => Call(ResolveExtension(reader), codes),
            { OverloadName: { } reader } => CallOverload(reader, codes),
            _ => place.Write(codes),
        };
        return new SteppedPlace(value, stored => element switch
        {
            { Setter: { } writer } => Call(ResolveExtension(writer), [.. codes, stored]),
            { SetterOverloadName: { } writer } => CallOverload(writer, [.. codes, stored]),
            _ => LuaCode.Join(Precedence.Or, place.Write(codes), " = ", stored),
        });
    }

    /// <summary>
    /// The value of <c>x++</c> or <c>++x</c>, with the assignment written before the statement. The
    /// old value of the first is kept in a variable, as is the new one when a call could change it.
    /// That is the <paramref name="destination"/> if it can take the value early.
    /// </summary>
    private LuaCode LowerStep(IncDecExpr step, Destination? destination)
    {
        var isStoredEarly = CanStoreFirst(destination, step.Target);
        var place = PlaceOfStep(step.Target);
        if (!step.IsPre)
        {
            var previous = Keep(place.Value);
            _gen.Prerequisite(() => WriteStep(place, Stepped(previous, step)));
            return previous;
        }

        if (place.Value.IsName)
        {
            _gen.Prerequisite(() => WriteStep(place, Stepped(place.Value, step)));
            return Unwrap(step.Target) is NameExpr name && !_usage.IsShared(name.Name) ? place.Value : Keep(place.Value);
        }

        var result = Keep(Stepped(place.Value, step));
        _gen.Prerequisite(() => WriteStep(place, result));
        return result;

        LuaCode Keep(LuaCode value)
        {
            if (!isStoredEarly) return Spill(value);
            StoreBefore(destination!, value);
            return destination!.Result;
        }
    }

    #endregion

    #region Tables

    /// <summary>Writes a table on one line if it is short, else with a line for each field.</summary>
    private LuaCode LowerTable(TableConstructorExpr table)
    {
        if (table.Fields.Count == 0) return new LuaCode("{}", Precedence.Literal);

        var operands = new List<Operand>();
        for (var i = 0; i < table.Fields.Count; i++)
        {
            var field = table.Fields[i];
            if (field.Kind == TableFieldKind.Bracket) operands.Add(KeyOperand(field.Key!));
            operands.Add(new Operand(field.Value, IsOpen: field.Kind == TableFieldKind.Positional && i == table.Fields.Count - 1));
        }

        LuaCode[] codes = [];
        OutputBuffer? prerequisites = null;
        _gen.Deeper(() => codes = _gen.Isolate(() => LowerInOrder([.. operands]), out prerequisites));
        if (prerequisites is { DeclaredLocals: > MostStoredFields } && CanBeFilled(table)) return LowerFilledTable(table);
        if (prerequisites != null) _gen.Prerequisite(prerequisites);

        var fields = new List<LuaCode>();
        var next = 0;
        foreach (var field in table.Fields)
        {
            fields.Add(field.Kind switch
            {
                TableFieldKind.Bracket => LuaCode.Join(Precedence.Or, "[", codes[next++], "] = ", codes[next++]),
                TableFieldKind.Named => LuaCode.Join(Precedence.Or, field.Name!.Name, " = ", codes[next++]),
                _ => codes[next++],
            });
        }

        var fitsOneLine = !fields.Any(field => field.IsMultiLine) && fields.Sum(field => field.Length + 2) <= InlineLength;
        var text = _gen.Capture(() =>
        {
            _gen.Write("{");
            if (fitsOneLine)
            {
                _gen.Write(" ");
                WriteList(fields.ToArray());
                _gen.Write(" ");
            }
            else
            {
                _gen.NewLine();
                _gen.Deeper(() =>
                {
                    for (var i = 0; i < fields.Count; i++)
                    {
                        _gen.MarkSourceLine(table.Fields[i].Span.StartLn);
                        _gen.Write(fields[i]);
                        if (i < fields.Count - 1) _gen.Write(",");
                        _gen.NewLine();
                    }
                });
                _gen.MarkSourceLine(table.Span.EndLn);
            }
            _gen.Write("}");
        });
        return new LuaCode(text, Precedence.Literal);
    }

    /// <summary>How many values of a table may be stored in variables before it is written, instead of being put into it one by one.</summary>
    private const int MostStoredFields = 100;

    /// <summary>
    /// Whether putting the fields into <paramref name="table"/> one after the other makes the same table. Its length
    /// depends on how it was made where a value in the middle is <c>nil</c>.
    /// </summary>
    private bool CanBeFilled(TableConstructorExpr table) =>
        !(table.Fields[^1] is { Kind: TableFieldKind.Positional, Value: var last } && IsCall(last))
        && table.Fields.Where(field => field.Kind == TableFieldKind.Positional).All(field => ctx.Types.GetByID(field.Value.Type, out var type) && !RuntimeValues.MayBe(type, "nil"));

    private LuaCode LowerFilledTable(TableConstructorExpr table)
    {
        var name = _gen.FreshTemp();
        _gen.DeclareBefore(name, "{}");
        var position = 0;
        foreach (var field in table.Fields)
        {
            _gen.Prerequisite(() => _gen.Statement(() =>
            {
                var codes = LowerInOrder(field.Kind == TableFieldKind.Bracket ? [KeyOperand(field.Key!), new Operand(field.Value)] : [new Operand(field.Value)]);
                var target = field.Kind switch
                {
                    TableFieldKind.Bracket => LuaCode.Join(Precedence.Prefix, name, "[", codes[0], "]"),
                    TableFieldKind.Named => $"{name}.{field.Name!.Name}",
                    _ => $"{name}[{++position}]",
                };
                _gen.Write(LuaCode.Join(Precedence.Or, target, " = ", codes[^1]));
            }));
        }

        return name;
    }

    #endregion
}
