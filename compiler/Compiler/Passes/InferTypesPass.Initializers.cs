using Nebra.Compiler.Annotations;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    private readonly List<(PassContext Context, ClassDecl Declaration, ClassType Type)> _declaredClasses = [];

    /// <summary>
    /// Decides which classes write their construction as a function of its own that works on an
    /// instance it is given. A constructor that calls a method of its instance, or hands the
    /// instance on, has to find an object of the class being created, so a class extending it
    /// cannot first let it create one of its own. Every class above it is written the same way.
    /// Classes nothing can extend need none of this, and neither do constructors that only set
    /// fields.
    /// </summary>
    private void ChooseInitializers()
    {
        var classes = _declaredClasses.Where(entry => !entry.Declaration.IsDeclare && entry.Type.EffectiveInheritTemplate == null)
            .OrderBy(entry => InheritanceDepth(entry.Type)).ToList();
        var sources = classes.Select(entry => entry.Type).ToHashSet();
        var extended = classes.Select(entry => entry.Type.BaseClass?.Definition).OfType<ClassType>().ToHashSet();
        var exported = classes.Select(entry => entry.Context.File).Distinct()
            .SelectMany(file => file!.Hir.Body).OfType<ExportStmt>().Select(export => export.Declaration).ToHashSet();
        var showing = new HashSet<ClassType>();

        foreach (var (context, declaration, type) in classes)
        {
            var baseClass = type.BaseClass?.Definition;
            var showsInstance = ShowsInstance(declaration, type)
                || (baseClass != null && (sources.Contains(baseClass) ? showing.Contains(baseClass) : baseClass.HasInitializer));
            if (!showsInstance || !Type.ClassChainOf(type).All(current => current.IsCompiledFromSource)) continue;

            showing.Add(type);
            var isExtendable = extended.Contains(type) || (context.Config.GenerateDeclarations && !declaration.IsSealed && exported.Contains(declaration));
            if (!isExtendable) continue;

            foreach (var current in Type.ClassChainOf(type).Select(current => current.Definition).Where(sources.Contains)) current.HasInitializer = true;
        }
    }

    /// <summary>Whether constructing an instance uses it for more than reading and setting its fields.</summary>
    private static bool ShowsInstance(ClassDecl declaration, ClassType type)
    {
        IEnumerable<Node> roots = declaration.Fields.Where(field => field is { IsStatic: false, DefaultValue: not null }).Select(field => (Node)field.DefaultValue!)
            .Concat(declaration.Constructors.SelectMany(constructor => constructor.Body));
        var nodes = roots.SelectMany(root => NodeTree.Index(root).Values).ToList();
        var fieldAccesses = nodes.OfType<DotAccessExpr>()
            .Where(access => access.Object is NameExpr { Name.Name: "self" } && type.MembersNamed(access.FieldName.Name).FirstOrDefault() is { Kind: MemberKind.Field })
            .Select(access => access.Object).ToHashSet<Node>();
        return nodes.Any(node => node is MethodCallExpr { IsSuper: true } || (node is NameExpr { Name.Name: "self" } && !fieldAccesses.Contains(node)));
    }
}
