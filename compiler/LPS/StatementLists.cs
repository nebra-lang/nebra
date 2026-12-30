using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// Every block of statements in a file: the top level, and each body nested inside it. The
/// <c>return</c> a function ends with is the last statement of its block.
/// </summary>
public static class StatementLists
{
    public static IEnumerable<List<Stmt>> All(IRScript script)
    {
        yield return WithReturn(script.Body, script.Return);

        foreach (var node in NodeTree.Index(script).Values)
        {
            foreach (var body in BodiesOf(node))
            {
                yield return body;
            }
        }
    }

    private static List<Stmt> WithReturn(List<Stmt> body, ReturnStmt? returned) => returned == null ? body : [.. body, returned];

    private static IEnumerable<List<Stmt>> BodiesOf(Node node)
    {
        switch (node)
        {
            case FunctionDecl function: yield return WithReturn(function.Body, function.ReturnStmt); break;
            case LocalFunctionDecl function: yield return WithReturn(function.Body, function.ReturnStmt); break;
            case FunctionDefExpr function: yield return WithReturn(function.Body, function.ReturnStmt); break;
            case DoBlockStmt block: yield return block.Body; break;
            case TryStmt protectedBlock:
                foreach (var block in protectedBlock.Blocks) yield return block;
                break;
            case WhileStmt loop: yield return loop.Body; break;
            case RepeatStmt loop: yield return loop.Body; break;
            case NumericForStmt loop: yield return loop.Body; break;
            case GenericForStmt loop: yield return loop.Body; break;
            case DeferStmt { Block: not null } defer: yield return defer.Block; break;
            case IfStmt branch:
                yield return branch.Body;
                foreach (var clause in branch.ElseIfs) yield return clause.Body;
                if (branch.ElseBody != null) yield return branch.ElseBody;
                break;
            case MatchStmt match:
                foreach (var arm in match.Arms) yield return arm.Body;
                break;
            case ClassDecl classDecl:
                foreach (var classConstructor in classDecl.Constructors) yield return WithReturn(classConstructor.Body, classConstructor.ReturnStmt);
                foreach (var method in classDecl.Methods) yield return WithReturn(method.Body, method.ReturnStmt);
                foreach (var accessor in classDecl.Accessors) yield return WithReturn(accessor.Body, accessor.ReturnStmt);
                break;
            case InterfaceDecl interfaceDecl:
                foreach (var method in interfaceDecl.Methods.Where(method => method.Body != null)) yield return WithReturn(method.Body!, method.ReturnStmt);
                break;
            case ExtendDecl extendDecl:
                foreach (var method in extendDecl.Methods) yield return WithReturn(method.Body, method.ReturnStmt);
                break;
        }
    }
}
