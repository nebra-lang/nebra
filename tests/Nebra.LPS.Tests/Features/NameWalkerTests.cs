using Antlr4.Runtime;
using Nebra.Syntax;
using Nebra.Compiler;
using Nebra.IR;
using Nebra.LPS;

namespace Nebra.LPS.Tests.Features;

public sealed class NameWalkerTests
{
    private static readonly HashSet<string> ContextualWords =
        ["from", "type", "sealed", "contract", "operator", "get", "set", "method", "const", "close", "_"];

    private static readonly HashSet<string> BuiltinTypes =
        ["any", "boolean", "never", "number", "string", "table", "thread", "userdata", "void"];

    private const string EveryForm = """
        import { first, second as renamed } from "module"
        import type { Shape } from "module"
        import single from "module"
        import * as whole from "module"
        export { passed, taken as given } from "module"

        @deprecated("use other")
        enum Color
            Red = 1
            Blue = Color.Red
        end

        interface Named<Item extends Shape> extends Shape
            title: Item
            function describe(prefix: Named<Item>): Shape
                local text = prefix
                return text
            end
            function plain(other: Shape): Item
        end

        abstract class Base<Element extends Shape implements Named<Element>> extends Parent<Element> implements Named<Element>, Shape
            count: number = first
            static total: Shape = second
            constructor(start: Element = renamed)
                self.count = start
            end
            function run<Local>(value: Local, limit: number = whole): value is Shape
                super(value)
                super:run(limit)
                return value
            end
            abstract function missing(one: Shape): Shape
            get size(): Shape
                return self.count
            end
            set size(next: Shape)
                self.count = next
            end
            operator +(addend: Shape): Shape
                return addend
            end
        end

        extend Shape
            function grow(by: Shape): Shape
                return by
            end
            get area(): Shape
                return self
            end
            operator -(subtrahend: Shape): Shape
                return subtrahend
            end
        end

        function outer.inner.deep:reach(argument: Shape): Shape
            defer cleanup(argument)
            defer do tidy(argument) end
            guard argument else fallback
            return argument
        end

        local async function load<Result>(url: Shape, ...: Result): Promise<Result>
            local answer: Shape, status <const>: number = await fetch(url), await other
            await answer
            return answer as Result
        end

        local anonymous = function<Held>(input: Shape, extra: Held = input): input is Shape
            return input is Shape
        end

        local table: { field: Shape, "quoted": number }? = { field = first, ["quoted"] = second, function built(part: Shape): Shape return part end, first }
        local mapped: { [Shape]: Named<Shape>[] } = {}
        local called: (Shape, ...Shape) -> (Shape, Color) = nil
        local keys: keyof Shape = nil
        local access: Shape["title"] = nil
        local picked: Pick<Shape, "title" | "field"> = nil
        local wild: Named<? extends Shape> = nil
        local created = new Base(first, new Base(second))
        local tested = created instanceof Base
        local interpolated = `{first} and {table.field}`
        local chained = created?.count ?? created:run(first).size!

        for index = first, second, renamed do
            whole(index)
        end

        for key, value in pairs(mapped) do
            whole[key] = value
        end

        while first do
            repeat
                local inside = first
                break
            until inside
        end

        if first then
            whole = second
        elseif second then
            whole++
        else
            ::again::
            goto again
        end

        try
            risky(first)
        catch (problem)
            whole(problem)
        finally
            tidy(second)
        end

        match first
            case bound: Shape when bound.field then
                whole(bound)
            case Color.Red then
                whole(second)
        end

        local matched = match first
            case narrowed: Shape when narrowed.field then narrowed
            case Color.Blue then second
        end

        return matched
        """;

    private const string EveryDeclaration = """
        declare function spread<Item>(value: Item, ...: Shape): value is Shape
        declare variable: Shape
        declare enum Level
            Low: number
            High
        end
        declare interface Shape<Item> extends Other<Item>
            title: Item
            function describe(prefix: Shape): Item
        end
        declare class Entity<Item> extends Shape<Item> implements Other<Item>
            count: Shape
            static function make(first: Shape): Entity
            constructor(start: Shape)
            get size(): Shape
        end
        declare module "socket"
            import { Address as Place } from "address"
            export { Port as Door, Pipe } from "address"
            function tcp(host: Shape): Shape
            gettime: Shape
            enum Mode
                Read: number
            end
            local interface Hidden
                secret: Place
            end
            class Socket extends Entity
                function send(data: Shape): Shape
            end
            interface Options
                timeout: Shape
            end
            extend Shape
                function shout(loud: Shape): Shape
            end
        end
        """;

    [Theory]
    [InlineData("every.neb", EveryForm)]
    [InlineData("every.d.neb", EveryDeclaration)]
    public void Every_form_that_writes_a_name_is_walked(string file, string source)
    {
        AssertNone(MissedNames(file, source));
    }

    [Fact]
    public void Every_name_of_the_sources_in_the_repository_is_walked()
    {
        var root = RepositoryRoot();
        var files = Directory.EnumerateFiles(Path.Combine(root, "test", "src"), "*.neb")
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "examples"), "*.neb", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "compiler", "stdlib"), "*.neb"))
            .ToList();

        Assert.True(files.Count > 25);
        AssertNone(files.SelectMany(file => MissedNames(file, File.ReadAllText(file))).ToList());
    }

    private static void AssertNone(List<string> missed)
    {
        Assert.True(missed.Count == 0, string.Join("\n", missed));
    }

    private static List<string> MissedNames(string path, string source)
    {
        var script = Parse(path, source);
        var walked = NameWalker.In(script);
        var covered = walked.Select(written => (written.Name.Span.StartLn, written.Name.Span.StartCol)).ToHashSet();
        var documentation = UncheckedNames(source);

        return Names(source)
            .Where(token => !covered.Contains((token.Line, token.Column + 1)))
            .Where(token => !ContextualWords.Contains(token.Text) && !BuiltinTypes.Contains(token.Text) && !documentation.Contains((token.Line, token.Column)))
            .Select(token => $"{Path.GetFileName(path)}:{token.Line}:{token.Column + 1} {token.Text}")
            .Concat(InterpolatedNames(source).Where(name => walked.All(written => written.Name.Name != name)))
            .ToList();
    }

    private static IRScript Parse(string path, string source)
    {
        var compiler = new NebraCompiler();
        compiler.AddSource(path, source);
        Assert.True(compiler.Packages.ContainsKey(path), string.Join("\n", compiler.Diagnostics.Diagnostics));
        Assert.Empty(compiler.Diagnostics.Diagnostics);
        return compiler.Packages[path].Files.Single().Hir;
    }

    private static List<IToken> Names(string source)
    {
        var lexer = new NebraLexer(new AntlrInputStream(source));
        lexer.RemoveErrorListeners();
        return lexer.GetAllTokens().Where(token => token.Type == NebraLexer.NAME).ToList();
    }

    /// <summary>The names no symbol stands behind: arguments of annotations and documented parameters of function types.</summary>
    private static HashSet<(int Line, int Column)> UncheckedNames(string source)
    {
        var parser = new NebraParser(new CommonTokenStream(new NebraLexer(new AntlrInputStream(source))));
        var positions = new HashSet<(int Line, int Column)>();
        Collect(parser.script(), positions);
        return positions;
    }

    private static void Collect(ParserRuleContext context, HashSet<(int Line, int Column)> positions)
    {
        var name = context switch
        {
            NebraParser.NamedAnnotationArgContext argument => argument.memberName()?.Start,
            NebraParser.FunctionTypeParamContext parameter => parameter.memberName()?.Start,
            _ => null
        };
        if (name != null) positions.Add((name.Line, name.Column));

        foreach (var child in context.children?.OfType<ParserRuleContext>() ?? []) Collect(child, positions);
    }

    private static IEnumerable<string> InterpolatedNames(string source)
    {
        var lexer = new NebraLexer(new AntlrInputStream(source));
        lexer.RemoveErrorListeners();
        return lexer.GetAllTokens()
            .Where(token => token.Type == NebraLexer.INTERP_STRING)
            .SelectMany(token => InterpolatedText.Split(token.Text).Where(part => part.IsCode).Select(part => token.Text[part.Start..part.End]))
            .SelectMany(code => Names(code).Select(token => token.Text));
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Nebra.sln"))) return directory.FullName;
        }

        throw new DirectoryNotFoundException("The repository root was not found.");
    }
}
