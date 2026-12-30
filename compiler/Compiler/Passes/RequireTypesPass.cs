using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Reports the parameters, class fields and function results that <see cref="InferTypesPass"/> knows nothing more
/// about than <c>any</c> in a project that sets <c>allow_any = false</c>, where they have to be
/// written out. What a function is passed as <c>...</c> may be anything.
/// </summary>
public sealed class RequireTypesPass() : Pass(PassName, PassScope.PerFile, noErrors: false, InferTypesPass.PassName)
{
    public const string PassName = "RequireTypes";

    public override bool Run(PassContext context)
    {
        if (context.Config.Rules.AllowAny) return true;

        foreach (var statement in context.File!.Hir.Body) Visit(context, statement);
        if (context.File.Hir.Return is { } last) Visit(context, last);
        return true;
    }

    private static void Visit(PassContext context, Node node)
    {
        switch (node)
        {
            case Parameter { TypeAnnotation: null, IsVararg: false } parameter when IsAny(context, TypeOf(context, parameter.Name)):
                Report(context, parameter.Name, parameter.Name.Name, null);
                break;
            case FunctionDecl { ReturnType: null, NamePath: [var name], MethodName: null }:
                CheckResult(context, name, TypeOf(context, name));
                break;
            case LocalFunctionDecl { ReturnType: null } function:
                CheckResult(context, function.Name, TypeOf(context, function.Name));
                break;
            case ClassDecl declaration when context.Types.GetByID(TypeOf(context, declaration.Name), out var type) && type is ClassType classType:
                foreach (var field in declaration.Fields.Where(field => field.TypeAnnotation == null && Type.FieldTypeOf(classType, field.Name.Name) is { } known && IsAny(context, known.ID)))
                    Report(context, field.Name, field.Name.Name, $"write its type, as in '{field.Name.Name}: string', or set [rules] allow_any = true");
                foreach (var method in declaration.Methods.Where(method => method is { ReturnType: null, IsAbstract: false })) CheckMethod(context, classType, declaration, method);
                foreach (var getter in declaration.Accessors.Where(accessor => accessor is { Kind: AccessorKind.Getter, ReturnType: null }))
                    if (classType.Getters.GetValueOrDefault(getter.Name.Name) is { } function) CheckGetter(context, getter.Name, function);
                break;
            case InterfaceDecl declaration when context.Types.GetByID(TypeOf(context, declaration.Name), out var type) && type is InterfaceType contract:
                foreach (var (name, nodes) in contract.MethodOverloadNodes)
                    foreach (var (method, function) in nodes.Zip(contract.MethodOverloads[name]).Where(pair => pair.First is { ReturnType: null, IsDefault: true })) CheckResult(context, method.Name, function.ID);
                break;
            case ExtendDecl { IsDeclare: false } block:
                foreach (var member in block.Methods.Where(member => member is { ReturnType: null, Signature: not null }))
                {
                    if (member.Kind == ExtensionMemberKind.Getter) CheckGetter(context, member.Name, member.Signature!);
                    else CheckResult(context, member.Name, member.Signature!.ID);
                }

                break;
        }

        foreach (var child in NodeTree.Children(node)) Visit(context, child);
    }

    private static void CheckMethod(PassContext context, ClassType classType, ClassDecl declaration, ClassMethodNode method)
    {
        var index = declaration.Methods.Where(other => other.IsStatic == method.IsStatic && other.Name.Name == method.Name.Name).ToList().IndexOf(method);
        var overloads = (method.IsStatic ? classType.StaticMethodOverloads : classType.MethodOverloads).GetValueOrDefault(method.Name.Name);
        if (overloads?.ElementAtOrDefault(index) is { } function) CheckResult(context, method.Name, function.ID);
    }

    private static void CheckResult(PassContext context, NameRef name, TypID type)
    {
        if (!context.Types.GetByID(type, out var declared) || declared is not FunctionType { Overloads.Count: 0 } function || !IsAny(context, function.ReturnType.ID)) return;

        var symbol = InferTypesPass.OperatorSymbol(name.Name);
        var (shown, head) = symbol == name.Name ? (name.Name + "()", "function " + name.Name + "()") : ("operator " + symbol, $"operator {symbol}(...)");
        Report(context, name, shown, $"declare what it returns, as in '{head}: string', or set [rules] allow_any = true");
    }

    private static void CheckGetter(PassContext context, NameRef name, FunctionType function)
    {
        if (IsAny(context, function.ReturnType.ID))
            Report(context, name, name.Name, $"write its type, as in 'get {name.Name}(): string', or set [rules] allow_any = true");
    }

    private static void Report(PassContext context, NameRef name, string shown, string? help)
    {
        if (name.Name != "_" && InferTypesPass.RejectsAny(context, name.Span))
            context.Diag.ReportWithHelp(name.Span, DiagnosticCode.ErrInferredAnyNotAllowed, help, null, shown);
    }

    private static bool IsAny(PassContext context, TypID type) => type == context.Types.PrimAny.ID;

    private static TypID TypeOf(PassContext context, NameRef name) =>
        context.Pkg!.Syms.GetByID(name.Sym, out var symbol) ? symbol.Type : TypID.Invalid;
}
