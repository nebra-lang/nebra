using System.Runtime.CompilerServices;
using Nebra.Configuration;

namespace Nebra.LPS.Tests.Programs;

/// <summary>
/// The language server describes a program that is broken in any place without an exception, which
/// would take every mistake and every name of the project away until the place is repaired.
/// </summary>
public sealed class BrokenProgramTests
{
    private const int ProgramsPerSeed = 25;

    /// <summary>A program with everything that can be declared and every kind of statement.</summary>
    private const string Everything = """
        import { helper as assist, Shape } from "other"
        import * as other from "other"
        import type { Named } from "other"

        --- A color.
        enum Color
            Red
            Green = 5
        end

        interface Movable extends Named
            x: number
            label: string?
            method move(by: number): nil
            function make(): Movable
        end

        abstract class Base<T> implements Movable
            x: number = 0
            name: string = "base"
            label: string? = nil
            static count: number = 0
            protected items: T[] = {}

            constructor(x: number, ...)
                self.x = x
                Base.count = Base.count + 1
            end

            abstract function area(): number
            function move(by: number): nil self.x = self.x + by end
            static function make(): Movable return new Square(1) end
            async function load(path: string): string return path end
            get size(): number return #self.items end
            set size(value: number) self.x = value end
            operator +(other: Base<T>): number return self.x + other.x end
        end

        class Square extends Base<number>
            constructor(x: number)
                super(x)
            end

            override function area(): number return self.x * self.x end
            override function move(by: number): nil super:move(by) end
        end

        extend string
            function shout(): string return self:upper() .. "!" end
        end

        local account = { balance = 1, ["key"] = 2, 3, nested = { value = 4 } }
        function account:deposit(amount: number): number
            self.balance = self.balance + amount
            return self.balance
        end
        function account.nested.show(...: any): nil print(...) end
        function total(first: number, second: number = 2): number return first + second end
        function total(first: string): string return first end
        local function pair(): (number, string) return 1, "one" end

        @side(shared)
        export function old(): number
            defer print("bye")
            return total(1)
        end
        export local limit: number = 10

        local square = new Square(3)
        local color: Color = Color.Red
        local mut value: number | string = 5
        local first, second = pair()
        local maybe: Square? = square
        local callback = async function(x: number): number return x end
        local lengths: { [string]: number } = { a = 1 }
        account:deposit(maybe?.x ?? 0)
        print(square:area(), square.size, `{color} is {square.x + 1}`, ("text"):shout(), lengths["a"], other.helper(2), assist(1), callback)

        for index = 1, 3, 1 do
            if index == 2 then goto next elseif index > 5 then break else print(index) end
            ::next::
        end
        for key, entry in pairs(account) do print(key, entry) end
        while limit < 5 do break end
        repeat value = "done" until true
        do local inner <const> = not true and -1 or 2 ^ 3 // 1 print(inner) end
        match color
            case Color.Red then print("red")
            case _ then print("other")
        end
        match value
            case x: number when x > 1 then print(x)
            case s: string then print(s)
        end
        try
            error("no")
        catch (problem)
            print(problem)
        finally
            print(first, second)
        end
        if square instanceof Square and typeof(value) == "string" then print(value as string) end
        local shape: Shape = { area = function(self: Shape): number return 1 end }
        print(shape:area())
        """;

    private const string ImportedByEverything = """
        export interface Named
            name: string
        end
        export interface Shape
            method area(): number
        end
        export function helper(x: number): number return x end
        """;

    private static string Examples([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../../examples"));

    private static readonly Lazy<IReadOnlyList<LuaProgram>> Programs = new(() => ProgramTests.Names()
        .Select(program => LuaProgram.Load(Path.Combine(ProgramTests.Root(), program)))
        .Concat(Directory.EnumerateDirectories(Examples()).Where(directory => Directory.Exists(Path.Combine(directory, "src"))).Order(StringComparer.Ordinal).Select(directory => LuaProgram.LoadProject(directory, "")))
        .ToList());

    public static TheoryData<int> Seeds() => RandomProgramTests.Seeds();

    /// <summary>
    /// Breaks the programs in <c>test/programs</c> and the examples at random places. Set
    /// <c>NEBRA_TEST_SEEDS</c> to a range such as <c>1000-1999</c> to break them in other ways.
    /// </summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public void AProgramBrokenAnywhereIsAnalysed(int seed)
    {
        var random = new System.Random(seed);
        var problems = new List<string>();
        for (var remaining = ProgramsPerSeed; remaining > 0; remaining--)
        {
            InTemporaryDirectory(root =>
            {
                var (config, files) = Programs.Value[random.Next(Programs.Value.Count)].Place(root);
                var broken = random.Next(files.Count);
                files[broken] = (files[broken].Path, ProgramMutation.Of(files[broken].Source, random));
                if (ProblemOf(config, files) is { } problem) problems.Add($"{problem}\n{files[broken].Source}");
            });
        }

        Assert.True(problems.Count == 0, string.Join("\n\n", problems));
    }

    [Fact]
    public void TheProgramWithEverythingHasNoMistake()
    {
        InTemporaryDirectory(root =>
        {
            var (config, files) = LuaProgram.Of(("main.neb", Everything), ("other.neb", ImportedByEverything)).Place(root);
            var snapshot = Analyse(config, files);

            Assert.Empty(files.SelectMany(file => snapshot.DiagnosticsFor(file.Path)).Select(diagnostic => diagnostic.Message));
        });
    }

    /// <summary>
    /// Leaves out every single token, and ends the program in front of it. A name that is missing
    /// then is in no message, as the syntax error tells about it.
    /// </summary>
    [Fact]
    public void AProgramBrokenAtEveryTokenIsAnalysed()
    {
        InTemporaryDirectory(root =>
        {
            var (config, files) = LuaProgram.Of(("main.neb", Everything), ("other.neb", ImportedByEverything)).Place(root);
            var main = files.FindIndex(file => file.Source == Everything);
            var problems = ProgramMutation.AtEveryToken(Everything).AsParallel()
                .Select(broken => (Source: broken, Problem: ProblemOf(config, files.Select((file, index) => index == main ? (file.Path, broken) : file).ToList())))
                .Where(result => result.Problem != null)
                .Select(result => $"{result.Problem}\n{result.Source}")
                .ToList();

            Assert.True(problems.Count == 0, string.Join("\n\n", problems.Take(5)));
        });
    }

    private static void InTemporaryDirectory(Action<string> action)
    {
        var root = Directory.CreateTempSubdirectory("nebra-broken").FullName;
        try
        {
            action(root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static WorkspaceSnapshot Analyse(Config config, List<(string Path, string Source)> files) =>
        WorkspaceSnapshot.Build(1, config, files.Select(file => new SourceDocument(file.Path, file.Source)).ToList(), new Dictionary<string, string>());

    private static string? MessageWithoutAName(WorkspaceSnapshot snapshot, List<(string Path, string Source)> files) => files
        .SelectMany(file => snapshot.DiagnosticsFor(file.Path))
        .Select(diagnostic => diagnostic.Message)
        .FirstOrDefault(message => message.Contains("''", StringComparison.Ordinal) || message.Contains("<missing", StringComparison.Ordinal));

    private static string? ProblemOf(Config config, List<(string Path, string Source)> files)
    {
        try
        {
            var snapshot = Analyse(config, files);
            if (snapshot.Failure != null) return snapshot.Failure.ToString();
            if (files.Any(file => file.Source == ImportedByEverything) && MessageWithoutAName(snapshot, files) is { } message) return message;

            CallGraph.Build(snapshot);
            foreach (var occurrence in snapshot.Occurrences.All) snapshot.Names.DeclarationsOf(occurrence.File, occurrence.Written);
            foreach (var file in snapshot.SourceResults())
            {
                SymbolCollector.Collect(file);
                SideMarkers.Compute(file);
            }

            return null;
        }
        catch (Exception exception)
        {
            return exception.ToString();
        }
    }
}
