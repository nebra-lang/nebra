using Nebra.IR;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// The tools expressions are written with. Lua has no statements inside expressions, so one that
/// takes some, such as <c>a ?? b</c>, writes them in front of the statement it is part of and
/// leaves a variable in its place. What stands left of it is then stored first where the order
/// of evaluation makes a difference.
/// </summary>
internal sealed partial class ModuleEmitter
{
    #region Destinations

    /// <summary>
    /// Where the value of an expression goes. An expression taking statements may store its value
    /// there itself instead of in a temporary variable, and says so by <see cref="IsUsed"/>.
    /// </summary>
    private sealed class Destination
    {
        private readonly string _start;

        private Destination(string[] names, string start)
        {
            Names = names;
            Variables = VariablesOf(names);
            _start = start;
        }

        public string[] Names { get; }

        /// <summary>The variables the statement storing the value refers to: <c>t</c> and <c>k</c> for <c>t[k]</c>.</summary>
        public string[] Variables { get; init; }

        /// <summary>Whether the variables are new, so they are declared when the first value is stored.</summary>
        public bool Declares { get; set; }

        /// <summary>Whether code outside the statement can read the variable while the value is being evaluated.</summary>
        public bool IsVisible { get; init; }

        /// <summary>Whether the variable is <c>nil</c> before a value is stored.</summary>
        public bool HoldsNil { get; set; }

        public bool IsUsed { get; set; }

        /// <summary>For a <c>return</c>, whether every way through the statements written returns.</summary>
        public bool IsComplete { get; set; }

        public bool IsReturn => Names.Length == 0;

        /// <summary>Whether the statement storing the value takes every value of a call it ends with, not only the first.</summary>
        public bool TakesAllValues => Names.Length != 1;

        /// <summary>Whether the expression stands for its first value only, as in parentheses and in an arm of a match.</summary>
        public bool IsForOneValue { get; set; }

        public LuaCode Result => IsReturn ? "nil" : Names[0];

        public static Destination Variable(string name, bool isVisible = false) => new([name], name + " = ") { IsVisible = isVisible };

        public static Destination List(List<string> names) => new([.. names], string.Join(", ", names) + " = ");

        /// <summary>The field or element written as <paramref name="text"/>, which refers to <paramref name="names"/>.</summary>
        public static Destination Place(string text, IEnumerable<string> names) => new([text], text + " = ") { IsVisible = true, Variables = VariablesOf(names) };

        /// <summary>A <c>return</c> statement opening with <paramref name="start"/>.</summary>
        public static Destination Returning(string start) => new([], start);

        /// <summary>The same place for one of several expressions that may store the value.</summary>
        public Destination ForBranch() => new(Names, _start) { IsVisible = IsVisible, HoldsNil = HoldsNil, Variables = Variables, IsForOneValue = true };

        /// <summary>This destination for an expression that stands for its first value only.</summary>
        public Destination ForOneValue()
        {
            IsForOneValue = true;
            return this;
        }

        public LuaCode Store(LuaCode value) => LuaCode.Join(Precedence.Or, _start, value);

        /// <summary>The variables <paramref name="names"/> start with, some of which are fields such as <c>Counter.last</c>.</summary>
        private static string[] VariablesOf(IEnumerable<string> names) => names.Select(name => name.Split('.')[0]).ToArray();
    }

    private Destination NewTemporary() => MarkNew(Destination.Variable(_gen.FreshTemp()));

    private static Destination MarkNew(Destination destination)
    {
        destination.Declares = true;
        return destination;
    }

    /// <summary>
    /// Whether <paramref name="destination"/> can be declared before any part of
    /// <paramref name="expression"/> is evaluated, which must then not read an outer variable the
    /// new one hides.
    /// </summary>
    private bool CanDeclareFirst(Destination destination, Expr expression) =>
        !destination.Declares || !Mentions([expression], destination.Names);

    /// <summary>
    /// Whether <paramref name="destination"/> can hold an intermediate value while
    /// <paramref name="later"/> is evaluated, which looks its globals up in an <c>_ENV</c>.
    /// </summary>
    private bool CanStoreFirst(Destination? destination, params Expr[] later)
    {
        if (destination is not { Names: [var name] } || IsEnvironment(name) || Mentions(later, [name])) return false;
        if (destination.Declares) return true;
        return LuaCode.IsVariableName(name) && !(destination.IsVisible && EffectsOf(later).RunsCode);
    }

    /// <summary>Whether <paramref name="expressions"/> read a variable written as one of <paramref name="names"/>.</summary>
    private bool Mentions(IEnumerable<Expr> expressions, string[] names) =>
        expressions.SelectMany(NamesIn).Any(name => names.Contains(name, StringComparer.Ordinal));

    /// <summary>The names the variables <paramref name="expression"/> refers to carry in the generated code.</summary>
    private IEnumerable<string> NamesIn(Expr expression) => NodeTree.Index(expression).Values.SelectMany(VariableUsage.NamesUsedBy).Select(EmittedName);

    /// <summary>Declares the variables of <paramref name="destination"/> where they are new, for branches that store the value.</summary>
    private void Claim(Destination destination)
    {
        destination.IsUsed = true;
        if (!destination.Declares) return;

        _gen.DeclareBefore(string.Join(", ", destination.Names));
        destination.Declares = false;
        destination.HoldsNil = true;
    }

    /// <summary>Stores <paramref name="value"/> before the expression being written, declaring the variable where it is new.</summary>
    private void StoreBefore(Destination destination, LuaCode value)
    {
        destination.IsUsed = true;
        if (destination.Declares) _gen.DeclareBefore(destination.Names[0], value);
        else _gen.Prerequisite(() => WriteStore(destination, value));
        destination.Declares = false;
    }

    private void WriteStore(Destination destination, LuaCode value) => _gen.WriteStatement(destination.Store(value));

    /// <summary>
    /// Writes the statement storing <paramref name="value"/> as the last one of a branch. Of a call
    /// there it is the first value, as for every expression made of several.
    /// </summary>
    private void EmitStore(Destination destination, Expr value)
    {
        _gen.Statement(() =>
        {
            var branch = destination.ForBranch();
            var code = Lower(value, branch);
            if (!branch.IsUsed) _gen.Write(branch.Store(branch.TakesAllValues && MayLeaveSeveralValues(value) ? CutToOneValue(value, code) : code));
            else if (branch is { IsReturn: true, IsComplete: false }) _gen.Write(branch.Store("nil"));
        }, keepsScope: true);
    }

    /// <summary>Writes an <c>if</c> without other arms, on one line when its body is a single short statement.</summary>
    private void EmitWhen(LuaCode condition, Action writeBody)
    {
        _gen.Isolate(() =>
        {
            _gen.Prerequisite(writeBody);
            return true;
        }, out var body);

        _gen.Write(LuaCode.Join(Precedence.Or, "if ", condition, " then"));
        if (body!.Line <= 1 && body.Length <= InlineLength)
        {
            _gen.Write($" {body.ToString().Trim()} end");
            _gen.EndStatement();
            return;
        }

        _gen.NewLine();
        _gen.Place(body, 1);
        _gen.WriteStatement("end");
    }

    #endregion

    #region Operands

    /// <summary>How long an expression or statement may get before it is spread over several lines.</summary>
    private const int InlineLength = 80;

    /// <summary>
    /// A part of an expression: what to evaluate, how tightly its Lua has to bind where it is
    /// written, and whether all its values are used there. <paramref name="Write"/> writes one that
    /// is not used as it is, <paramref name="RunsCode"/> tells that this calls code of the program.
    /// </summary>
    private readonly record struct Operand(Expr Expression, Precedence Minimum = Precedence.Or, bool IsOpen = false, Func<LuaCode>? Write = null, bool RunsCode = false);

    /// <summary>
    /// Lowers the operands of an expression in the order they are evaluated in. The statements one
    /// of them needs run before the whole expression, so every operand before it whose value could
    /// come out differently after them is stored in a variable first.
    /// </summary>
    private LuaCode[] LowerInOrder(params Operand[] operands) => LowerInOrder(operands, out _);

    /// <inheritdoc cref="LowerInOrder(Operand[])"/>
    /// <param name="operands">The operands.</param>
    /// <param name="last">The index of the last operand that needs statements, or -1.</param>
    private LuaCode[] LowerInOrder(Operand[] operands, out int last)
    {
        var codes = new LuaCode[operands.Length];
        var prerequisites = new OutputBuffer?[operands.Length];
        last = -1;
        for (var i = 0; i < operands.Length; i++)
        {
            var operand = operands[i];
            var statements = (OutputBuffer?)null;
            codes[i] = _gen.AtSourceLine(operand.Expression.Span.StartLn, () =>
                _gen.Isolate(() => operand.Write?.Invoke() ?? Lower(operand.Expression, isOpen: operand.IsOpen), out statements));
            prerequisites[i] = statements;
            if (prerequisites[i] != null) last = i;
        }

        var isStored = new bool[operands.Length];
        if (last > 0)
        {
            var early = new List<Operand> { operands[last] };
            for (var i = last - 1; i >= 0; i--)
            {
                isStored[i] = !_gen.IsTemporary(codes[i].ToString()) && EffectsOf([operands[i]]).ConflictsWith(EffectsOf(early));
                if (isStored[i] || prerequisites[i] != null) early.Add(operands[i]);
            }
        }

        for (var i = 0; i < operands.Length; i++)
        {
            if (prerequisites[i] is { } statements) _gen.Prerequisite(statements);
            if (isStored[i]) codes[i] = _gen.AtSourceLine(operands[i].Expression.Span.StartLn, () => Spill(codes[i]));
            codes[i] = codes[i].AtLeast(operands[i].Minimum);
        }

        return codes;
    }

    /// <summary>The operands for a list of expressions, whose last one hands on all its values if <paramref name="isOpen"/>.</summary>
    private static Operand[] OpenList(List<Expr> expressions, bool isOpen = true) =>
        expressions.Select((expression, index) => new Operand(expression, IsOpen: isOpen && index == expressions.Count - 1)).ToArray();

    private Effects EffectsOf(IEnumerable<Expr> expressions) => Effects.Of(expressions, _usage, ctx.Types);

    private Effects EffectsOf(List<Operand> operands) =>
        Effects.Of(operands.Select(operand => operand.Expression), _usage, ctx.Types, operands.Exists(operand => operand.RunsCode));

    /// <summary>Stores <paramref name="code"/> in a variable before the expression being written and returns that variable.</summary>
    private LuaCode Spill(LuaCode code)
    {
        if (_gen.IsTemporary(code.ToString())) return code;

        var name = _gen.FreshTemp();
        _gen.DeclareBefore(name, code);
        return name;
    }

    /// <summary><paramref name="code"/> if it is a variable, else a variable holding its value, so it can be written several times.</summary>
    private LuaCode Repeatable(LuaCode code) => code.IsName ? code : Spill(code);

    private static LuaCode Call(LuaCode function, params ReadOnlySpan<LuaCode> arguments)
    {
        var parts = new List<LuaCode> { function, "(" };
        for (var i = 0; i < arguments.Length; i++)
        {
            if (i > 0) parts.Add(", ");
            parts.Add(arguments[i]);
        }
        parts.Add(")");
        return LuaCode.Join(Precedence.Prefix, [.. parts]);
    }

    /// <summary>
    /// Writes <paramref name="expression"/>, whose values must all reach the place it stands in,
    /// as a function called on the spot.
    /// </summary>
    private LuaCode LowerInFunction(Expr expression)
    {
        var varargs = VariableUsage.UsesVarargs(expression) ? "..." : "";
        var text = _gen.Capture(() =>
        {
            _gen.Write("(function");
            WriteFunction(varargs, () =>
            {
                _function = new FunctionContext();
                _isLast = _endsBlock = true;
                EmitReturn([expression]);
            });
            _gen.Write($")({varargs})");
        });
        return new LuaCode(text, Precedence.Prefix);
    }

    #endregion

    #region Places

    /// <summary>
    /// A variable, field or element: the expressions finding it, evaluated first, and how it is
    /// written with their values.
    /// </summary>
    private sealed record Place(Operand[] Operands, Func<LuaCode[], LuaCode> Write);

    /// <summary>The place <paramref name="target"/> names in an assignment.</summary>
    private Place PlaceOf(Expr target)
    {
        return Unwrap(target) switch
        {
            NameExpr name => new Place([], _ => Lower(name)),
            DotAccessExpr { IsOptional: false, Extension: null } access => new Place(
                [new Operand(access.Object, Precedence.Prefix)],
                codes => LuaCode.Join(Precedence.Prefix, codes[0], ".", access.OverloadName ?? access.FieldName.Name)),
            IndexAccessExpr { Extension: null } access => PlaceOfElement(access),
            var other => new Place([new Operand(other, Precedence.Prefix)], codes => codes[0]),
        };
    }

    private Place PlaceOfElement(IndexAccessExpr access) => new(
        [new Operand(access.Object, Precedence.Prefix), KeyOperand(access.Index, access.UsesIndexOperator)],
        codes => LuaCode.Join(Precedence.Prefix, codes[0], "[", codes[1], "]"));

    /// <summary>The function a call reaches. Looking a member up is left to the call itself, after its arguments.</summary>
    private Place CalleeOf(Expr callee) =>
        callee is DotAccessExpr or IndexAccessExpr && UnpackMissingHere(callee) == null ? PlaceOf(callee) : new Place([new Operand(callee, Precedence.Prefix)], codes => codes[0]);

    /// <summary>Whether evaluating <paramref name="expression"/> twice in a row gives the same value and changes nothing.</summary>
    private bool IsRepeatable(Expr expression)
    {
        return expression switch
        {
            NameExpr or StringLiteralExpr or NumberLiteralExpr or BoolLiteralExpr => true,
            ParenExpr or NonNilAssertExpr or TypeCastExpr => IsRepeatable(Unwrap(expression)),
            DotAccessExpr { IsOptional: false, Extension: null } access => IsRepeatable(access.Object) && !EffectsOf([access]).RunsCode,
            IndexAccessExpr { Extension: null } access =>
                IsRepeatable(access.Object) && IsRepeatable(access.Index) && !EffectsOf([access]).RunsCode,
            BinaryExpr { Extension: null, Op: BinaryOp.Add or BinaryOp.Sub } sum =>
                IsRepeatable(sum.Left) && IsRepeatable(sum.Right) && !EffectsOf([sum]).RunsCode,
            _ => false,
        };
    }

    /// <summary>Whether two repeatable expressions name the same variable, field or element.</summary>
    private static bool IsSamePlace(Expr first, Expr second)
    {
        return (Unwrap(first), Unwrap(second)) switch
        {
            (NameExpr one, NameExpr other) => one.Name.Sym == other.Name.Sym && one.Name.Name == other.Name.Name,
            (DotAccessExpr one, DotAccessExpr other) => one.FieldName.Name == other.FieldName.Name && IsSamePlace(one.Object, other.Object),
            (IndexAccessExpr one, IndexAccessExpr other) => IsSamePlace(one.Object, other.Object) && IsSamePlace(one.Index, other.Index),
            (StringLiteralExpr one, StringLiteralExpr other) => one.Value == other.Value,
            (NumberLiteralExpr one, NumberLiteralExpr other) => one.Raw == other.Raw,
            _ => false,
        };
    }

    /// <summary>What is left of <paramref name="expression"/> without parentheses, casts and assertions around it.</summary>
    private static Expr Unwrap(Expr expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenExpr paren:
                    expression = paren.Inner;
                    break;
                case NonNilAssertExpr assertion:
                    expression = assertion.Inner;
                    break;
                case TypeCastExpr cast:
                    expression = cast.Inner;
                    break;
                default:
                    return expression;
            }
        }
    }

    #endregion

    #region Static Types

    private IR.Type? TypeOf(Expr expression) => pkg.Types.GetByID(expression.HeldType == TypID.Invalid ? expression.Type : expression.HeldType, out var type) ? type : null;

    /// <summary>Whether a value of <paramref name="type"/> may be <c>false</c>, which <c>and</c> and <c>or</c> take for a missing one.</summary>
    private static bool MayBeFalse(IR.Type? type) => type switch
    {
        null => true,
        UnionType union => union.Types.Any(MayBeFalse),
        LiteralType literal => literal.BaseType.Kind == TypeKind.PrimitiveBool,
        ClassType or ClassTableType or InterfaceType or StructType or EnumType or KeyOfType or FunctionType or TableArrayType or TableMapType => false,
        _ => type.Kind is not (TypeKind.PrimitiveNil or TypeKind.PrimitiveNumber or TypeKind.PrimitiveString
            or TypeKind.PrimitiveFunction or TypeKind.PrimitiveThread or TypeKind.PrimitiveUserdata),
    };

    /// <summary>Whether <paramref name="expression"/> may evaluate to none or to several values where those are used.</summary>
    private bool MayGiveSeveralValues(Expr expression)
    {
        return Unwrap(expression) switch
        {
            VarargExpr => true,
            FunctionCallExpr or MethodCallExpr or AwaitExpr => TypeOf(expression) is var type && (type == null || IsOpenEnded(type)),
            _ => false,
        };

        static bool IsOpenEnded(IR.Type type) => type is UnionType union
            ? union.Types.Any(member => member.Kind != TypeKind.PrimitiveNil && IsOpenEnded(member))
            : type is TupleType or VariadicType || type.Kind is TypeKind.PrimitiveAny or TypeKind.PrimitiveNil or TypeKind.TypeParameter;
    }

    /// <summary>
    /// Whether the Lua of <paramref name="expression"/>, of which only the first value counts, may give
    /// several: that of a call does, also where <c>!</c> or a cast makes one value of it.
    /// </summary>
    private bool MayLeaveSeveralValues(Expr expression) => expression switch
    {
        ParenExpr => false,
        NonNilAssertExpr assertion => MayLeaveSeveralValues(assertion.Inner),
        TypeCastExpr cast when !NamesSeveralTypes(cast) => MayLeaveSeveralValues(cast.Inner),
        _ => MayGiveSeveralValues(expression),
    };

    #endregion
}
