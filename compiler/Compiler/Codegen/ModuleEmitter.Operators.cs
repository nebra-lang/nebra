using Nebra.IR;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    private LuaCode LowerBinary(BinaryExpr binary, Destination? destination)
    {
        var (left, right) = (binary.Left, binary.Right);
        if (binary.IsRange) return Call(_gen.GetRangeHelper(), LowerInOrder(new Operand(left), new Operand(right)));
        if (OperatorCallOf(binary) is { } call) return LowerOperatorCall(binary, call);

        switch (binary.Op)
        {
            case BinaryOp.NilCoalesce:
                return LowerFallback(binary, destination);
            case BinaryOp.And or BinaryOp.Or:
                return LowerShortCircuit(() => Lower(left), () => Lower(right), binary.Op == BinaryOp.Or, destination, [right]);
        }

        if (IsConcatenation(binary)) return LowerConcatenation(binary);

        if (binary.Op == BinaryOp.FloorDiv && !_gen.Features.HasFloorDiv)
        {
            var quotient = LowerInOrder(Nested(left, Precedence.Multiplicative), new Operand(right, Precedence.Unary));
            return Call(_gen.Global("math") + ".floor", LuaCode.Join(Precedence.Multiplicative, quotient[0], " / ", quotient[1]));
        }

        if (_gen.IsBitwiseOp(binary.Op) && _gen.Features.BitwiseStyle != BitwiseStyle.Operator)
        {
            if (_gen.Features.BitwiseStyle == BitwiseStyle.None) return new LuaCode("nil", Precedence.Literal);
            return Call(BitFunction(_gen.BinaryOpToLua(binary.Op)), LowerInOrder(Nested(left), new Operand(right)));
        }

        var precedence = PrecedenceOf(binary.Op);
        var isRightAssociative = binary.Op is BinaryOp.Concat or BinaryOp.Pow;
        var codes = LowerInOrder(
            new Operand(left, binary.Op == BinaryOp.Pow ? Precedence.Literal : isRightAssociative ? precedence + 1 : precedence),
            new Operand(right, binary.Op == BinaryOp.Pow ? Precedence.Unary : isRightAssociative ? precedence : precedence + 1));
        return LuaCode.Join(precedence, codes[0], $" {_gen.BinaryOpToLua(binary.Op)} ", codes[1]);
    }

    private static Precedence PrecedenceOf(BinaryOp op) => op switch
    {
        BinaryOp.Or => Precedence.Or,
        BinaryOp.And => Precedence.And,
        BinaryOp.Eq or BinaryOp.Neq or BinaryOp.Lt or BinaryOp.Gt or BinaryOp.Lte or BinaryOp.Gte => Precedence.Comparison,
        BinaryOp.BitwiseOr => Precedence.BitwiseOr,
        BinaryOp.BitwiseXor => Precedence.BitwiseXor,
        BinaryOp.BitwiseAnd => Precedence.BitwiseAnd,
        BinaryOp.LShift or BinaryOp.RShift => Precedence.Shift,
        BinaryOp.Concat => Precedence.Concat,
        BinaryOp.Add or BinaryOp.Sub => Precedence.Additive,
        BinaryOp.Pow => Precedence.Power,
        _ => Precedence.Multiplicative,
    };

    private string BitFunction(string qualifiedName) => _gen.Global("bit") + qualifiedName["bit".Length..];

    private LuaCode LowerUnary(UnaryExpr unary)
    {
        if (unary.Extension != null) return Call(ResolveExtension(unary.Extension), LowerInOrder(new Operand(unary.Operand)));

        var metamethod = unary.Op switch
        {
            UnaryOp.Length when !_gen.Features.HasLengthMetamethod => "__len",
            UnaryOp.BitwiseNot when _gen.Features.BitwiseStyle != BitwiseStyle.Operator => "__bnot",
            _ => null,
        };
        if (metamethod != null && DeclaresOperator(unary.Operand, metamethod))
            return Call(_gen.GetUnaryOperatorHelper(metamethod), Lower(unary.Operand));

        if (unary.Op == UnaryOp.BitwiseNot && _gen.Features.BitwiseStyle != BitwiseStyle.Operator)
        {
            return _gen.Features.BitwiseStyle == BitwiseStyle.None
                ? new LuaCode("nil", Precedence.Literal)
                : Call(BitFunction("bit.bnot"), Lower(unary.Operand));
        }

        var operand = Lower(unary.Operand).AtLeast(Precedence.Unary);
        if (unary.Op == UnaryOp.Negate && operand[0] == '-') operand = operand.AtLeast(Precedence.Prefix);
        return LuaCode.Join(Precedence.Unary, _gen.UnaryOpToLua(unary.Op), operand);
    }

    #region Short Circuits

    /// <summary>
    /// Writes <c>a and b</c> or <c>a or b</c>. Statements the right side needs may only run when it
    /// is evaluated, so then it moves into an <c>if</c>.
    /// </summary>
    private LuaCode LowerShortCircuit(Func<LuaCode> left, Func<LuaCode> right, bool isOr, Destination? destination, Expr[] later)
    {
        var precedence = isOr ? Precedence.Or : Precedence.And;
        var first = left();
        var second = _gen.Isolate(right, out var prerequisites);
        if (prerequisites == null)
            return LuaCode.Join(precedence, first.AtLeast(precedence), isOr ? " or " : " and ", second.AtLeast(precedence));

        var target = CanStoreFirst(destination, later) ? destination! : NewTemporary();
        StoreBefore(target, first);
        _gen.Prerequisite(() => EmitWhen(isOr ? Negated(target.Result) : target.Result, () =>
        {
            _gen.Place(prerequisites);
            WriteStore(target, second);
        }));
        return target.Result;
    }

    /// <summary>
    /// Writes <c>a ?? b</c>: as <c>a or b</c> if <c>a</c> cannot be <c>false</c>, else as a variable
    /// that takes <c>b</c> when it is <c>nil</c> after taking <c>a</c>.
    /// </summary>
    private LuaCode LowerFallback(BinaryExpr binary, Destination? destination)
    {
        var (left, right) = (binary.Left, binary.Right);
        if (_folder.TryFold(left, out var constant))
            return constant.Value == null ? CutToOneValue(right, Lower(right, destination?.ForOneValue())) : Lower(left);

        var type = TypeOf(left);
        if (_folder.TryFold(right, out var other))
        {
            if (other.Value is false) return LuaCode.Join(Precedence.Or, Lower(left), " or false");
            if (other.Value is true && IsOptionalBoolean(type))
                return LuaCode.Join(Precedence.Comparison, Lower(left).AtLeast(Precedence.Comparison), " ~= false");
        }

        if (!MayBeFalse(type)) return LowerShortCircuit(() => Lower(left), () => Lower(right), isOr: true, destination, [right]);

        var target = CanStoreFirst(destination, right) ? destination! : NewTemporary();
        var first = Lower(left, target);
        if (!target.IsUsed) StoreBefore(target, first);
        var rest = right;
        for (; Unwrap(rest) is BinaryExpr { Op: BinaryOp.NilCoalesce, Extension: null } next && TakesStatements(next); rest = next.Right) StoreIfNil(next.Left);
        StoreIfNil(rest);
        return target.Result;

        void StoreIfNil(Expr value) => _gen.Prerequisite(() => EmitWhen(LuaCode.Join(Precedence.Comparison, target.Result, " == nil"), () =>
        {
            target.HoldsNil = true;
            EmitStore(target, value);
        }));
    }

    /// <summary>Whether <c>a ?? b</c> has to compare <c>a</c> with <c>nil</c>, as <c>or</c> would drop a <c>false</c>.</summary>
    private bool TakesStatements(BinaryExpr fallback) => !_folder.TryFold(fallback.Left, out _) && MayBeFalse(TypeOf(fallback.Left));

    private static bool IsOptionalBoolean(IR.Type? type) =>
        type is UnionType union && union.Types.All(member => member.Kind is TypeKind.PrimitiveNil or TypeKind.PrimitiveBool);

    #endregion

    #region Text

    /// <summary>
    /// Whether an operator joins text because the configuration makes it do so. The type checker
    /// decides that; in an annotation file, which it does not see, a literal string tells.
    /// </summary>
    private bool IsConcatenation(BinaryExpr binary)
    {
        if (binary.JoinsText) return true;
        return binary.Type == TypID.Invalid && binary.Op != BinaryOp.Concat && LuaGenerator.ConcatOperator(ctx.Config) == binary.Op
            && (IsText(binary.Left) || IsText(binary.Right));

        bool IsText(Expr expression) => Unwrap(expression) switch
        {
            StringLiteralExpr or InterpolatedStringExpr => true,
            BinaryExpr nested => nested.Op == BinaryOp.Concat || IsConcatenation(nested),
            _ => false,
        };
    }

    private LuaCode LowerConcatenation(BinaryExpr binary)
    {
        var parts = new List<Expr>();
        Collect(binary);
        return JoinText(parts);

        void Collect(Expr expression)
        {
            if (Unwrap(expression) is BinaryExpr nested && IsConcatenation(nested) && _folder.Fold(nested) == null)
            {
                Collect(nested.Left);
                Collect(nested.Right);
            }
            else
            {
                parts.Add(expression);
            }
        }
    }

    private LuaCode LowerInterpolation(InterpolatedStringExpr text)
    {
        var parts = new List<Expr>();
        foreach (var part in text.Parts)
        {
            if (part is InterpExprPart { Expression: var expression }) parts.Add(expression);
            else if (part is InterpTextPart { Text: { Length: > 0 } literal }) parts.Add(new StringLiteralExpr(NodeID.Invalid, part.Span, literal));
        }

        return parts.Count == 0 ? new LuaCode("\"\"", Precedence.Literal) : JoinText(parts);
    }

    /// <summary>
    /// Joins the text of several values with <c>..</c>. That operator only takes strings and
    /// numbers, so a value that is not certain to be one goes through <c>tostring</c>. That may call
    /// code of the program, which then runs before the next part is evaluated.
    /// </summary>
    private LuaCode JoinText(List<Expr> parts)
    {
        var isAlone = parts.Count == 1;
        var operands = parts.Select(part => !IsTextInLua(part, isAlone) && Effects.MayHaveToString(part, ctx.Types)
            ? new Operand(part, Write: () => ToText(part, Lower(part)), RunsCode: true)
            : new Operand(part)).ToArray();
        var texts = LowerInOrder(operands)
            .Select((code, index) => IsTextInLua(parts[index], isAlone) || operands[index].Write != null ? code : ToText(parts[index], code))
            .ToArray();
        return isAlone ? texts[0] : JoinInGroups(texts);
    }

    /// <summary>How many operands of <c>..</c> or calls of a chain stand in one group. Lua reads each as nested in the one before and allows about 200 levels.</summary>
    private const int LongestChain = 50;

    /// <summary>Joins texts with <c>..</c>, in groups in parentheses if there are many.</summary>
    private static LuaCode JoinInGroups(LuaCode[] texts)
    {
        while (texts.Length > LongestChain) texts = texts.Chunk(LongestChain).Select(group => Join(group).AtLeast(Precedence.Literal)).ToArray();
        return Join(texts);

        static LuaCode Join(LuaCode[] group) =>
            LuaCode.Join(Precedence.Concat, [.. group.SelectMany((text, index) => index == 0 ? new[] { text.AtLeast(Precedence.Concat) } : [" .. ", text.AtLeast(Precedence.Concat)])]);
    }

    private LuaCode ToText(Expr expression, LuaCode code) => Call(_gen.Global("tostring"), AsOneValue(expression, code));

    /// <summary>The <paramref name="code"/> of an argument for a function of Lua that fails without one, as a call may give no value at all.</summary>
    private LuaCode AsOneValue(Expr expression, LuaCode code) =>
        !code.IsName && MayGiveSeveralValues(expression) ? LuaCode.Join(Precedence.Prefix, "(", code, ")") : code;

    private bool IsTextInLua(Expr expression, bool onlyStrings)
    {
        if (_folder.TryFold(expression, out var constant)) return constant.Value is string || (!onlyStrings && constant.Value is long or double);

        return Unwrap(expression) switch
        {
            InterpolatedStringExpr => true,
            FunctionCallExpr { IsOptional: false, Extension: null, Callee: NameExpr { Name: { Name: "tostring" } name } } => IsExternal(name),
            BinaryExpr { Extension: null, IsRange: false } binary when binary.Op == BinaryOp.Concat || IsConcatenation(binary) => TypeOf(binary)?.Kind == TypeKind.PrimitiveString,
            BinaryExpr { Extension: null, Op: BinaryOp.Add or BinaryOp.Sub or BinaryOp.Mul or BinaryOp.Div or BinaryOp.Mod or BinaryOp.Pow or BinaryOp.FloorDiv } binary =>
                !onlyStrings && TypeOf(binary)?.Kind == TypeKind.PrimitiveNumber && !HasClassOperand(binary),
            UnaryExpr { Extension: null, Op: UnaryOp.Length } length => !onlyStrings && TypeOf(length)?.Kind == TypeKind.PrimitiveNumber && !MayBeObject(length.Operand),
            _ => false,
        };

        bool HasClassOperand(BinaryExpr binary) => MayBeObject(binary.Left) || MayBeObject(binary.Right);
    }

    #endregion

    #region Class Operators

    /// <summary>
    /// The call an operator is written as, given its operands with the one it belongs to first, or <c>null</c> where that of Lua does.
    /// </summary>
    private Func<LuaCode, LuaCode, LuaCode>? OperatorCallOf(BinaryExpr binary)
    {
        if (binary.OverloadName is { } overload)
        {
            if (binary.Op is not (BinaryOp.Eq or BinaryOp.Neq)) return (receiver, operand) => CallOverload(overload, [receiver, operand]);
            return (receiver, operand) => Call(_gen.GetEqualityOverloadHelper(), receiver, operand, LuaString.Quote(overload));
        }

        return OperatorFunctionOf(binary) is { } function ? (receiver, operand) => Call(function, receiver, operand) : null;
    }

    /// <summary>The function an operator is written as a call of, or <c>null</c> where that of Lua does.</summary>
    private string? OperatorFunctionOf(BinaryExpr binary)
    {
        if (binary.Extension != null) return ResolveExtension(binary.Extension);
        if (binary.JoinsText) return null;
        if (binary.CallsOperatorDirectly) return _gen.GetEqualityOperatorHelper();
        return OperatorTheTargetIgnores(binary) is { } metamethod ? _gen.GetBinaryOperatorHelper(metamethod) : null;
    }

    /// <summary>
    /// The metamethod of a class operator that the target would not call by itself: older versions
    /// have no <c>//</c> or bitwise operators, and only call a comparison both operands share.
    /// </summary>
    private string? OperatorTheTargetIgnores(BinaryExpr binary)
    {
        var features = _gen.Features;
        var metamethod = binary.Op switch
        {
            BinaryOp.FloorDiv when !features.HasFloorDiv => "__idiv",
            BinaryOp.BitwiseAnd when features.BitwiseStyle != BitwiseStyle.Operator => "__band",
            BinaryOp.BitwiseOr when features.BitwiseStyle != BitwiseStyle.Operator => "__bor",
            BinaryOp.BitwiseXor when features.BitwiseStyle != BitwiseStyle.Operator => "__bxor",
            BinaryOp.LShift when features.BitwiseStyle != BitwiseStyle.Operator => "__shl",
            BinaryOp.RShift when features.BitwiseStyle != BitwiseStyle.Operator => "__shr",
            BinaryOp.Eq or BinaryOp.Neq when !features.EqualityCallsAnyOperand => "__eq",
            BinaryOp.Lt or BinaryOp.Gt when !features.OrderCallsAnyOperand => "__lt",
            BinaryOp.Lte or BinaryOp.Gte when !features.OrderCallsAnyOperand => "__le",
            _ => null,
        };
        if (metamethod == null || binary is { Left: NilLiteralExpr } or { Right: NilLiteralExpr }) return null;

        return DeclaresOperator(binary.Left, metamethod) || DeclaresOperator(binary.Right, metamethod) ? metamethod : null;
    }

    /// <summary>Whether <paramref name="operand"/> may be an instance of a class, whose operators give what they like.</summary>
    private bool MayBeObject(Expr operand)
    {
        return IsObject(TypeOf(operand));

        bool IsObject(IR.Type? type) => type switch
        {
            null or ClassType => true,
            UnionType union => union.Types.Any(IsObject),
            TypeParameterType { ExtendsBound: { } bound } => IsObject(ctx.Types.GetByID(bound, out var boundType) ? boundType : null),
            _ => false,
        };
    }

    private bool DeclaresOperator(Expr operand, string metamethod)
    {
        return TypeOf(operand) is { } type && Declares(type);

        bool Declares(IR.Type candidate) => candidate switch
        {
            UnionType union => union.Types.Any(Declares),
            ClassType classType => HasClassOperator(classType, metamethod),
            StructType structure => structure.Fields.Exists(field => field.IsMeta && field.Name.Name == metamethod),
            TypeParameterType { ExtendsBound: { } bound } => ctx.Types.GetByID(bound, out var boundType) && Declares(boundType),
            _ => false,
        };
    }

    /// <summary>
    /// Writes an operator as <paramref name="call"/> with its operands, which change
    /// places for <c>&gt;</c> and <c>&gt;=</c>.
    /// </summary>
    private LuaCode LowerOperatorCall(BinaryExpr binary, Func<LuaCode, LuaCode, LuaCode> call)
    {
        var codes = LowerInOrder(Nested(binary.Left), new Operand(binary.Right));
        if (binary.Op is not (BinaryOp.Gt or BinaryOp.Gte))
        {
            var result = call(codes[0], codes[1]);
            return binary.Op == BinaryOp.Neq ? Negated(result) : result;
        }

        if (EffectsOf([binary.Left]).ConflictsWith(EffectsOf([binary.Right]))) codes = [Spill(codes[0]), Spill(codes[1])];
        return call(codes[1], codes[0]);
    }

    /// <summary>
    /// Whether <paramref name="classType"/> or a class it extends declares the operator
    /// <paramref name="name"/>, such as <c>__op_index</c> for <c>operator []</c>.
    /// </summary>
    private static bool HasClassOperator(ClassType classType, string name) =>
        IR.Type.ClassChainOf(classType).Any(current => current.Methods.ContainsKey(name));

    #endregion

    #region Await

    /// <summary>
    /// Writes an <c>await</c> as a call of the await helper with the function to call and its
    /// arguments. The callback is added at the end, so optional arguments left out are filled in.
    /// <paramref name="function"/> is the variable holding the function called where that is
    /// evaluated already.
    /// </summary>
    private LuaCode LowerAwait(AwaitExpr wait, LuaCode? function = null)
    {
        if (!MayLeaveOutParameters(wait)) return LowerAwait(wait, function, codes => Call(_gen.GetAwaitHelper(), codes));

        var receivers = Unwrap(wait.Expression) is MethodCallExpr or FunctionCallExpr { Extension: not null } or FunctionCallExpr { OverloadName: not null } ? 1 : 0;
        return LowerAwait(wait, function, codes => Call(_gen.GetAwaitVarargsHelper(), [(wait.CallbackPosition + receivers + 1).ToString(), .. codes]));
    }

    /// <summary>
    /// Whether an awaited function with varargs may be given fewer values than it has parameters
    /// before them, as the last argument written gives a number of values only known when it runs.
    /// </summary>
    private bool MayLeaveOutParameters(AwaitExpr wait) =>
        wait.CalleeHasVarargs && ArgumentsOf(wait) is [.., var last] arguments
                              && arguments.Count <= wait.CallbackPosition && MayGiveSeveralValues(last);

    private static List<Expr> ArgumentsOf(AwaitExpr wait) =>
        Unwrap(wait.Expression) switch
        {
            FunctionCallExpr call => call.Arguments,
            MethodCallExpr call => call.Arguments,
            _ => [],
        };

    private LuaCode LowerAwait(AwaitExpr wait, LuaCode? function, Func<LuaCode[], LuaCode> write)
    {
        switch (Unwrap(wait.Expression))
        {
            case FunctionCallExpr { Extension: null, OverloadName: { } overload } call:
            {
                var codes = LowerAwaited(wait, call.Arguments, function is { } known ? new Operand(call.Callee, Write: () => known) : new Operand(call.Callee, Precedence.Prefix));
                var receiver = Repeatable(codes[0]);
                return write([LuaCode.Join(Precedence.Prefix, receiver, ".", overload), receiver, .. codes[1..]]);
            }
            case FunctionCallExpr { Extension: null } call:
            {
                var callee = function is { } known ? new Place([], _ => known) : CalleeOf(call.Callee);
                var codes = LowerAwaited(wait, call.Arguments, callee.Operands);
                var receivers = callee.Operands.Length;
                return write([callee.Write(codes[..receivers]), .. codes[receivers..]]);
            }
            case MethodCallExpr call:
            {
                var codes = LowerAwaited(wait, call.Arguments, new Operand(call.Object, Precedence.Prefix));
                var arguments = codes[1..];
                if (call.Extension != null) return write([ResolveExtension(call.Extension), codes[0], .. arguments]);
                if (call.IsSuper && !CallsHostMethod(call)) return write([$"{_superClassName}.{CalledMethod(call)}", codes[0], .. arguments]);

                var receiver = Repeatable(call.IsSuper ? LuaCode.Join(Precedence.Prefix, codes[0], ".Super") : codes[0]);
                return write([LuaCode.Join(Precedence.Prefix, receiver, ".", CalledMethod(call)), receiver, .. arguments]);
            }
            case FunctionCallExpr { Extension: { } extension } call:
            {
                var codes = LowerAwaited(wait, call.Arguments, function is { } known ? new Operand(call.Callee, Write: () => known) : new Operand(call.Callee));
                return write([ResolveExtension(extension), codes[0], .. codes[1..]]);
            }
            case var other:
                return write([Lower(other)]);
        }
    }

    /// <summary>The function of an awaited call, given by <paramref name="callee"/>, and the arguments passed before its callback.</summary>
    private LuaCode[] LowerAwaited(AwaitExpr wait, List<Expr> arguments, params Operand[] callee)
    {
        var codes = LowerInOrder([.. callee, .. ArgumentsBeforeCallback(wait, arguments)]);
        return wait.CallbackPosition < 0 || wait.CalleeHasVarargs ? codes : codes[..Math.Min(codes.Length, callee.Length + wait.CallbackPosition)];
    }

    /// <summary>
    /// The arguments of an awaited call, as many as its callback comes after where that has a
    /// fixed place: those left out are the further values of the last one written, or <c>nil</c>,
    /// and those beyond it are only evaluated. A function with varargs takes every value of the
    /// last one.
    /// </summary>
    private Operand[] ArgumentsBeforeCallback(AwaitExpr wait, List<Expr> arguments)
    {
        if (wait.CallbackPosition < 0 || wait.CalleeHasVarargs && (arguments.Count > wait.CallbackPosition || MayLeaveOutParameters(wait)))
            return OpenList(arguments);
        if (arguments.Count > wait.CallbackPosition)
            return [.. arguments.Take(wait.CallbackPosition).Select(FirstValueOf), .. arguments.Skip(wait.CallbackPosition).Where(RunsCode).Select(Dropped)];

        var missing = wait.CallbackPosition - arguments.Count;
        if (arguments.Count == 0 || !MayGiveSeveralValues(arguments[^1]))
            return [.. OpenList(arguments), .. Enumerable.Repeat(new Operand(new NilLiteralExpr(NodeID.Invalid, wait.Span)), missing)];

        return [.. arguments.SkipLast(1).Select(argument => new Operand(argument)), ValuesOf(arguments[^1], missing + 1)];
    }

    /// <summary>
    /// The arguments of a call that is not awaited. Values the last one gives beyond the parameters
    /// of an async function would be taken for its callback, so they are dropped.
    /// </summary>
    private Operand[] ArgumentsOfCall(List<Expr> arguments, int callbackPosition)
    {
        var missing = callbackPosition - arguments.Count;
        if (arguments.Count == 0 || missing < 0 || !MayGiveMoreValuesThan(arguments[^1], missing + 1)) return OpenList(arguments);

        return [.. arguments.SkipLast(1).Select(argument => new Operand(argument)), ValuesOf(arguments[^1], missing + 1)];
    }

    /// <summary>The first <paramref name="count"/> values of <paramref name="expression"/>, which may give fewer or more.</summary>
    private Operand ValuesOf(Expr expression, int count)
    {
        if (count == 1) return FirstValueOf(expression);

        return new Operand(expression, Write: () =>
        {
            var values = Lower(expression, isOpen: true);
            var names = string.Join(", ", Enumerable.Range(0, count).Select(_ => _gen.FreshTemp()));
            _gen.DeclareBefore(names, values);
            return names;
        });
    }

    /// <summary>The first value of <paramref name="expression"/> even at the end of a list, <c>nil</c> where it gives none.</summary>
    private Operand FirstValueOf(Expr expression) => IsCall(expression) && MayGiveSeveralValues(expression)
        ? new Operand(expression, Write: () => CutToOneValue(expression, Lower(expression)))
        : new Operand(expression, IsOpen: true);

    /// <summary>An argument that is evaluated where it stands, for what it does.</summary>
    private Operand Dropped(Expr expression) => new(expression, Write: () =>
    {
        Spill(Lower(expression));
        return "nil";
    });

    /// <summary>
    /// Whether <paramref name="expression"/> may give more than <paramref name="count"/> values at the
    /// end of a list. Parentheses, assertions and casts to one type leave one.
    /// </summary>
    private bool MayGiveMoreValuesThan(Expr expression, int count)
    {
        return IsCall(expression) && (TypeOf(expression) is not { } type || MayHoldMore(type));

        bool MayHoldMore(IR.Type type) => type switch
        {
            UnionType union => union.Types.Any(MayHoldMore),
            TupleType tuple => tuple.Fields.Count > count || tuple.Fields is [.., { Type: VariadicType }],
            VariadicType => true,
            _ => type.Kind is TypeKind.PrimitiveAny or TypeKind.TypeParameter,
        };
    }

    private static bool IsCall(Expr expression) => expression is FunctionCallExpr or MethodCallExpr or AwaitExpr or VarargExpr
        || expression is TypeCastExpr cast && NamesSeveralTypes(cast) && IsCall(cast.Inner);

    private bool RunsCode(Expr expression) => EffectsOf([expression]).RunsCode;

    #endregion
}
