using System.Runtime.CompilerServices;
using Nebra.Compiler;
using Nebra.Compiler.Annotations;
using Nebra.Configuration;
using Nebra.IR;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>
/// Hands every declaration, member and parameter of real programs to an annotation that returns it
/// unchanged. The Lua has to be the one of the program without annotations, except that reflection
/// lists the annotation, so nothing gets lost on the way to the annotation and back.
/// </summary>
public sealed class AnnotationRoundTripTests
{
    private static string Programs([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../../test/programs"));

    private const string Listed = "{ name = \"Keep\", args = {} }";

    private const string Keep = "export local annotation = {\n    targets = { TARGETS }\n}\n\nexport function apply(target, args)\n    return target\nend\n";

    [Fact]
    public void AnAnnotationReturningItsTargetChangesNothing()
    {
        var root = Directory.CreateTempSubdirectory("nebra-project").FullName;
        Directory.CreateDirectory(Path.Combine(root, "annotations"));
        File.WriteAllText(Path.Combine(root, "annotations", "Keep.neb"), Keep.Replace("TARGETS", string.Join(", ", Enum.GetNames<AnnotationTargetKind>().Select(name => $"\"{name}\""))));

        var different = new List<string>();
        var programs = Directory.EnumerateFiles(Programs(), "*.neb", SearchOption.AllDirectories);
        foreach (var file in programs.Where(file => !file.EndsWith(".d.neb", StringComparison.Ordinal)))
        {
            var source = File.ReadAllText(file).Replace("\r", "") + "\n--@\n";
            var (expected, errors) = Compile(root, source, isAnnotated: false);
            var (actual, newErrors) = Compile(root, source, isAnnotated: true);
            if (expected != actual || errors != newErrors) different.Add($"{file}\n{errors}\n-- annotated\n{newErrors}\n{Difference(expected, actual)}");
        }

        Assert.True(different.Count == 0, string.Join("\n\n", different));
    }

    /// <summary>A part is written by its properties and read by its constructor, so both have to use the same names.</summary>
    [Fact]
    public void EveryPartIsConstructedFromItsProperties()
    {
        var unknown = IRLuaCodec.PartTypes.Values.SelectMany(type => type.GetConstructors().SelectMany(constructor => constructor.GetParameters())
            .Where(parameter => parameter.ParameterType != typeof(NodeID))
            .Where(parameter => !type.GetProperties().Any(property => property.Name.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(parameter => $"{type.Name}({parameter.Name})"));

        Assert.Empty(unknown);
    }

    private static string Difference(string? expected, string? actual)
    {
        var left = (expected ?? "").Split('\n');
        var right = (actual ?? "").Split('\n');
        var index = Enumerable.Range(0, Math.Max(left.Length, right.Length)).FirstOrDefault(line => left.ElementAtOrDefault(line) != right.ElementAtOrDefault(line));
        return $"{index}:\n{left.ElementAtOrDefault(index)}\n{right.ElementAtOrDefault(index)}";
    }

    private static (string? Lua, string Errors) Compile(string root, string source, bool isAnnotated)
    {
        var compiler = new NebraCompiler { Config = new Config { ProjectRoot = root, Annotations = ["annotations"] } };
        var path = Path.Combine(root, "main.neb");
        compiler.AddSource(path, source);
        var file = compiler.Packages.Values.SelectMany(package => package.Files).FirstOrDefault(candidate => candidate.Filename == path);
        if (isAnnotated && file != null)
        {
            var rules = NodeTree.Index(file.Hir).Values.OfType<InterfaceDecl>().Where(declaration => declaration.IsContract).SelectMany(contract => contract.Fields).ToHashSet<object>();
            foreach (var target in AnnotationTargets.In(file.Hir).Where(target => AnnotationTargets.KindOf(target) != null && !rules.Contains(target)))
                target.Annotations = [.. target.Annotations, new Annotation(compiler.NodeAlloc.Next(), target.Span, new NameRef("Keep", target.Span), [])];
        }

        compiler.Compile();
        var lua = file?.GeneratedLua?.Replace($", annotations = {{ {Listed} }}", "").Replace($"{Listed}, ", "").Replace($", {Listed}", "");
        return (lua, string.Join("\n", compiler.Diagnostics.Diagnostics.Select(diagnostic => $"{diagnostic.Span} {diagnostic.Message}")));
    }
}
