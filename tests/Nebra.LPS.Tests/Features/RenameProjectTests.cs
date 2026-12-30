using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.Runtime;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// Renames every name a realistic project declares, one after the other, and compiles and runs the
/// project each time: it has to print what it printed before.
/// </summary>
public sealed class RenameProjectTests
{
    private static readonly (string Name, string Source)[] Project =
    [
        ("shapes", """
            export enum Kind
                Round
                Angular
            end

            export interface Named
                name: string
                method describe(prefix: string): string
            end

            export interface Point
                x: number
                y: number
            end

            export abstract class Shape implements Named
                name: string = "shape"
                protected scale: number = 1
                static made: number = 0

                constructor(name: string)
                    self.name = name
                    Shape.made = Shape.made + 1
                end

                abstract function area(): number

                static function count(): number
                    return made
                end

                function describe(prefix: string): string
                    return prefix .. self.name .. " " .. self:area() * self.scale
                end

                get label(): string
                    return "<" .. self.name .. ">"
                end
            end

            export class Circle extends Shape
                radius: number

                constructor(radius: number)
                    super("circle")
                    self.radius = radius
                end

                override function area(): number
                    return self.radius * self.radius * 3
                end

                function grow(by: number = 1, twice: number = by * 2): Circle
                    self.radius = self.radius + by + twice
                    return self
                end
            end

            export class Rectangle extends Shape
                corner: Point
                kind: Kind = Angular

                constructor(corner: Point)
                    super("rectangle")
                    self.corner = corner
                end

                override function area(): number
                    return self.corner.x * self.corner["y"]
                end

                override function describe(prefix: string): string
                    return "[" .. super:describe(prefix) .. "]"
                end
            end

            export function isRound(shape: Shape): shape is Circle
                return shape instanceof Circle
            end

            export function kindOf(shape: Shape): Kind
                if isRound(shape) then return Kind.Round end
                return Kind.Angular
            end
            """),
        ("util", """
            export extend string
                function shout(times: number = 1): string
                    return string.upper(self) .. string.rep("!", times)
                end

                get size(): number
                    return #self
                end
            end

            export class Box<T>
                content: T

                constructor(content: T)
                    self.content = content
                end

                function map<U>(change: (T) -> U): Box<U>
                    return new Box(change(self.content))
                end
            end

            export function first<E>(items: E[], fallback: E): E
                for index, item in ipairs(items) do
                    if index == 1 then return item end
                end
                return fallback
            end

            export function show(value: number): string
                return "number " .. value
            end

            export function show(value: string): string
                return "string " .. value
            end

            export local limit = 3
            export local settings = { depth = 2, title = "settings" }

            function tally(amount: number): number
                return amount + limit
            end
            """),
        ("tasks", """
            import { limit as maximum } from "util"

            export async function load(id: number): string
                return "task " .. id
            end

            export async function loadAll(): string
                local text = await load(1)
                local other = await load(maximum)
                return text .. ", " .. other
            end

            export function guarded(fail: boolean): string
                local outcome = "none"
                try
                    if fail then error("broken", 0) end
                    outcome = "fine"
                catch (problem)
                    outcome = "caught " .. tostring(problem)
                finally
                    outcome = outcome .. "."
                end
                return outcome
            end
            """),
        ("main", """
            import { Circle, Rectangle, Shape, Kind, Point, Named, kindOf as sort, isRound } from "shapes"
            import { Box, first, show, settings, limit } from "util"
            import * as util from "util"
            import { guarded, loadAll } from "tasks"

            local circle = new Circle(2)
            local corner: Point = { x = 3, y = 4 }
            local shapes: Shape[] = { circle:grow(1), new Rectangle(corner), new Rectangle({ x = 1, y = 2 }) }

            for position, shape in ipairs(shapes) do
                if position > limit then break end
                print(position, shape:describe("- "), shape.label, sort(shape) == Round)
                local text = match shape
                    case round: Circle then "round " .. type(round)
                    case other: Rectangle then "corner " .. type(other)
                    case _ then "unknown"
                end
                print(text)
            end

            local function moved(point: Point, dx: number, dy: number = dx): Point
                return { x = point.x + dx, y = point.y + dy }
            end

            local target = moved(corner, 1)
            print(target.x, target.y, Shape.count(), Shape.made)

            local M = {}
            M.version = 1
            function M.bump(step: number): number
                M.version = M.version + step
                return M.version
            end
            print(M.bump(2), M.version)

            local registry = {}
            registry.entries = 0
            function registry:add(amount: number)
                self.entries = self.entries + amount
            end
            print(registry.entries)

            local named: Named = circle
            print(named.name, (named as Circle).radius, named is Circle)
            local describe = function(value: Named, prefix: string): string return value:describe(prefix) end
            print(describe(named, "> "))

            local box = new Box(5):map(function(content: number): string return "boxed " .. content end)
            print(box.content, box.content:shout(2), box.content.size)
            print(first({ "a", "b" }, "none"), show(1), show("one"), util.show(2), util.settings.title, settings.depth)
            print(guarded(true), guarded(false))

            local function color(kind: Kind): string
                match kind
                    case Kind.Round then
                        return "red"
                    case Kind.Angular then
                        return "blue"
                end
                return "none"
            end
            print(color(Round), color(Angular))

            for outer = 1, 3 do
                for inner = 1, 3 do
                    if inner == 2 then goto next end
                    print(outer, inner)
                    ::next::
                end
            end

            async function run(): nil
                print(await loadAll())
            end
            run()

            print(tally(1), `{corner.x} and {moved(corner, 2).y}`)
            """),
    ];

    private static readonly string Declarations = "declare function tally(amount: number): number\n";

    /// <summary>Names of the sample that are not its own.</summary>
    private static readonly string[] Foreign = ["self", "print", "ipairs", "type", "error", "tostring", "string", "upper", "rep"];

    [Fact]
    public void TheRenamedProjectDoesWhatItDidBefore()
    {
        var snapshot = Analyze();
        var expected = Run(snapshot);
        Assert.EndsWith("4 3 and 6", expected);

        var planner = new RenamePlanner(snapshot);
        var seen = new HashSet<NameTarget>();
        var refused = new List<string>();
        foreach (var occurrence in snapshot.Occurrences.All.Where(occurrence => occurrence.Targets.Count > 0))
        {
            if (!seen.Add(snapshot.Occurrences.GroupOf(occurrence.Targets[0]))) continue;

            var span = occurrence.Written.Name.Span;
            var plan = planner.Plan(occurrence.File, span.StartLn, span.StartCol, "renamed");
            if (plan.Refusal != null)
            {
                refused.Add($"{occurrence.Name}: {plan.Refusal}");
                continue;
            }

            Assert.NotEmpty(plan.Edits);
            var actual = Run(Apply(snapshot, plan));
            Assert.True(expected == actual, $"renaming '{occurrence.Name}' at {snapshot.Describe(span)}:\n{actual}");
        }

        Assert.True(seen.Count > 100);
        Assert.Empty(refused.Where(refusal => !Foreign.Any(name => refusal.StartsWith(name + ":", StringComparison.Ordinal))));
    }

    private static WorkspaceSnapshot Analyze()
    {
        var root = Directory.CreateTempSubdirectory("nebra-rename").FullName;
        Directory.CreateDirectory(Path.Combine(root, "src"));
        File.WriteAllText(Path.Combine(root, "src", "globals.d.neb"), Declarations);
        var documents = Project.Select(file => new SourceDocument(Path.Combine(root, "src", file.Name + ".neb"), file.Source)).ToList();
        foreach (var document in documents) File.WriteAllText(document.Path, document.Text);
        var config = new Config { ProjectRoot = root, Source = "src" };
        config.Code.StringInterpolation = true;
        return WorkspaceSnapshot.Build(1, config, documents, new Dictionary<string, string>());
    }

    private static WorkspaceSnapshot Apply(WorkspaceSnapshot snapshot, RenamePlan plan)
    {
        var texts = plan.Edits.GroupBy(edit => edit.File.FilePath).ToDictionary(group => group.Key, group => RenameVerifier.Apply(group.First().File.SourceText, group));
        var config = snapshot.Config.Clone();
        config.SourceOverrides = texts;
        var documents = snapshot.Documents.Select(document => texts.TryGetValue(document.Path, out var text) ? document with { Text = text } : document).ToList();
        return WorkspaceSnapshot.Build(2, config, documents, new Dictionary<string, string>());
    }

    /// <summary>Everything the program of <paramref name="snapshot"/> prints, or what keeps it from compiling or running.</summary>
    private static string Run(WorkspaceSnapshot snapshot)
    {
        var compiler = new NebraCompiler { Config = snapshot.Config.Clone() };
        foreach (var document in snapshot.Documents) compiler.AddSource(document.Path, document.Text);
        compiler.Compile();

        var errors = compiler.Diagnostics.Diagnostics.Where(diagnostic => diagnostic.Level == DiagnosticLevel.Error).ToList();
        if (errors.Count > 0) return string.Join("\n", errors.Select(error => $"{error.Span}: {error.Message}"));

        using var runtime = new NebraRuntime();
        runtime.LoadAndRun("local lines = {} function print(...) local t = table.pack(...) for i = 1, t.n do t[i] = tostring(t[i]) end lines[#lines + 1] = table.concat(t, ' ') end function printed() return table.concat(lines, '\\n') end", "print");
        var modules = compiler.Packages.Values.SelectMany(package => package.Files)
            .Where(file => file.GeneratedLua != null)
            .ToDictionary(file => Path.GetFileNameWithoutExtension(file.Filename!), file => file.GeneratedLua!);
        foreach (var (name, lua) in modules.Where(module => module.Key != "main")) runtime.RegisterModule(name, lua);

        var failure = runtime.LoadAndRun(modules["main"], "main");
        return failure ?? (string)runtime.CallGlobalFunction("printed", [], out _)!;
    }
}
