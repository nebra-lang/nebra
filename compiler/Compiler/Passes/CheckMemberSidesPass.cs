using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Per-file pass that enforces <c>@side</c> on the members of classes and interfaces, reporting
/// <see cref="DiagnosticCode.ErrSymbolWrongSide"/> for one the file cannot reach. Runs after
/// <see cref="InferTypesPass"/>, which knows the type of every receiver and reports the operators
/// itself, as it picks their overloads.
/// </summary>
/// <remarks>
/// Companion to <see cref="CheckSidesPass"/>, which handles the names of symbols. Both do nothing
/// when the project has no <c>[sides]</c> section or the file is in none of its globs.
/// </remarks>
public sealed class CheckMemberSidesPass()
    : Pass(PassName, PassScope.PerFile, noErrors: false, InferTypesPass.PassName)
{
    public const string PassName = "CheckMemberSides";

    public override bool Run(PassContext context)
    {
        if (context.Pkg == null || context.File == null) return true;
        if (context.Config.Sides.Count == 0) return true;

        var fileMask = SidesResolver.ResolveFileSide(
            context.Config.Sides,
            context.File.Filename ?? "",
            context.Config.ProjectRoot);
        if (fileMask == Side.All) return true;

        var nodes = NodeTree.Index(context.File.Hir).Values;
        var written = nodes.OfType<AssignStmt>().SelectMany(assignment => assignment.Targets).ToHashSet();
        var counted = nodes.OfType<IncDecExpr>().Select(count => count.Target).ToHashSet();
        foreach (var node in nodes) Check(context, node, written.Contains(node), counted.Contains(node), fileMask);
        return true;
    }

    private static void Check(PassContext ctx, Node node, bool isWritten, bool isCounted, Side fileMask)
    {
        switch (node)
        {
            case DotAccessExpr access:
                CheckAccess(access.Object, access.FieldName.Name, access.FieldName.Span);
                break;
            case IndexAccessExpr { Index: StringLiteralExpr key } access:
                CheckAccess(access.Object, key.Value, key.Span);
                break;
            case MethodCallExpr call:
                ReportsMember(ctx, TypeOf(ctx, call), call.MethodName.Name, call.MethodName.Span, isClass: false, MemberKind.Setter, fileMask);
                break;
            case NewExpr creation when ctx.Pkg!.Syms.GetByID(creation.ClassName.Sym, out var symbol) && ctx.Pkg.Types.GetByID(symbol.Type, out var type):
                CheckConstructor(ctx, type, creation.ClassName.Span, fileMask);
                break;
            case ClassDecl { BaseClass: { } baseClass, Constructors: var constructors } when ctx.Pkg!.Syms.GetByID(baseClass.Sym, out var symbol) && ctx.Pkg.Types.GetByID(symbol.Type, out var type):
                foreach (var call in constructors.SelectMany(constructor => constructor.Body).OfType<ExprStmt>().Select(statement => statement.Expression).OfType<SuperCallExpr>())
                    CheckConstructor(ctx, type, call.Span, fileMask);
                break;
        }

        void CheckAccess(Expr receiver, string name, TextSpan span)
        {
            var type = ctx.Pkg!.Types.GetByID(receiver.Type, out var known) ? Definition(known) : null;
            var isClass = receiver is NameExpr named && ctx.Pkg.Syms.GetByID(named.Name.Sym, out var symbol) && symbol.Kind == SymbolKind.Class;
            if (!isWritten && ReportsMember(ctx, type, name, span, isClass, MemberKind.Setter, fileMask)) return;
            if (isWritten || isCounted) ReportsMember(ctx, type, name, span, isClass, MemberKind.Getter, fileMask);
        }
    }

    /// <summary>The type whose method <paramref name="call"/> calls, for <c>super:method()</c> the base class.</summary>
    private static Type? TypeOf(PassContext ctx, MethodCallExpr call)
    {
        if (!ctx.Pkg!.Types.GetByID(call.Object.Type, out var type)) return null;
        return call.IsSuper ? (Definition(type) as ClassType)?.BaseClass : Definition(type);
    }

    /// <summary>
    /// Reports the member called <paramref name="name"/> nearest to <paramref name="type"/> when the
    /// file cannot reach it, leaving out the half of a property that is not used. A class that
    /// declares a member again without a side of its own offers it everywhere, whatever the class it
    /// extends says.
    /// </summary>
    private static bool ReportsMember(PassContext ctx, Type? type, string name, TextSpan span, bool isClass, MemberKind unused, Side fileMask)
    {
        var members = MembersNamed(ctx, type, name).ToList();
        var member = (isClass ? members.Find(candidate => candidate.IsStatic) : null) ?? members.Find(candidate => candidate.Kind != unused);
        if (member == null) return false;

        var sides = SidesOf(member);
        if (sides.Exists(side => side.IsAccessibleFrom(fileMask))) return false;

        Report(ctx, span, $"{member.OwnerName}.{name}", sides[^1], fileMask);
        return true;
    }

    /// <summary>The members called <paramref name="name"/> of a class, an interface or what bounds a type parameter.</summary>
    private static IEnumerable<ClassMember> MembersNamed(PassContext ctx, Type? type, string name) => type switch
    {
        ClassType classType => classType.MembersNamed(name),
        InterfaceType contract => Type.BaseInterfacesOf(contract).Prepend(contract).SelectMany(current => current.OwnMembersNamed(name)),
        TypeParameterType typeParameter => typeParameter.ImplementsBounds.Prepend(typeParameter.ExtendsBound ?? TypID.Invalid)
            .SelectMany(bound => ctx.Pkg!.Types.GetByID(bound, out var boundType) ? MembersNamed(ctx, Definition(boundType), name) : []),
        _ => [],
    };

    /// <summary>The sides of a member, of each overload of a method.</summary>
    private static List<Side> SidesOf(ClassMember member)
    {
        var overloads = member.Owner switch
        {
            ClassType classType => member.IsStatic ? classType.StaticMethodOverloadSides : classType.MethodOverloadSides,
            InterfaceType contract => contract.MethodOverloadSides,
            _ => [],
        };
        if (member.Kind == MemberKind.Method) return overloads.GetValueOrDefault(member.Name) ?? [Side.All];

        var sides = (member.Owner, member.Kind) switch
        {
            (ClassType classType, MemberKind.Field) => classType.FieldSides,
            (ClassType classType, MemberKind.Getter) => classType.GetterSides,
            (ClassType classType, _) => classType.SetterSides,
            (InterfaceType contract, _) => contract.FieldSides,
            _ => [],
        };
        return [sides.GetValueOrDefault(member.Name, Side.All)];
    }

    private static void CheckConstructor(PassContext ctx, Type type, TextSpan span, Side fileMask)
    {
        if (Definition(type) is ClassType classType && !classType.ConstructorSide.IsAccessibleFrom(fileMask))
            Report(ctx, span, $"{classType.Name}.constructor", classType.ConstructorSide, fileMask);
    }

    /// <summary>The class or interface behind a type that may be <c>nil</c> or has type arguments.</summary>
    private static Type Definition(Type type) => type switch
    {
        UnionType union when union.Types.FirstOrDefault(member => member.Kind != TypeKind.PrimitiveNil) is { } member => Definition(member),
        ParameterizedType parameterized => parameterized.Definition,
        _ => type,
    };

    private static void Report(PassContext ctx, TextSpan span, string member, Side side, Side fileMask) =>
        ctx.Diag.Report(span, DiagnosticCode.ErrSymbolWrongSide, member, side.Format(), fileMask.Format());
}
