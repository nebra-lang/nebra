using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

public sealed class MemberCompletionTests
{
    private const string Shapes = """
        export enum Color
            Red
            Green
        end
        export class Point
            x: number = 1
            constructor(x: number)
                self.x = x
            end
            static function origin(): Point return new Point(0) end
            function length(): number return self.x end
        end
        export function measure(point: Point): number return point:length() end
        """;

    /// <summary>A program with every kind of member; the code under test replaces one of the three holes.</summary>
    private static string Program(string inMethod = "", string inSubclass = "", string atEnd = "") => $$"""
        import * as shapes from "./shapes"
        interface Named
            label: string
            method describe(times: number): string
        end
        class Animal
            age: number = 1
            protected shield: number = 1
            local secret: number = 1
            static count: number = 0
            static function create(): Animal return new Animal() end
            local static function build(): Animal return new Animal() end
            get older(): number return self.age + 1 end
            set younger(value: number) self.age = value end
            function speak(loud: number): string
                local inner = loud
                {{inMethod}}
                return "" .. inner
            end
            local function hide(): nil print(self.secret) end
        end
        extend Animal
            function jump(): number return self.age end
            get half(): number return self.age / 2 end
        end
        class Dog extends Animal
            owner: Named? = nil
            function bark(): string
                {{inSubclass}}
                return "wau"
            end
        end
        enum Mood
            Happy
            Angry
        end
        local animal = new Animal()
        local animals: Animal[] = { animal }
        local dog = new Dog()
        local perhaps: Animal? = nil
        local mood: Mood = Mood.Happy
        local tools = { size = 1, grow = function(self: any): number return 1 end, open = function(): number return 1 end }
        function first<T extends Animal>(value: T): T return value end
        {{atEnd}}
        """;

    private static async Task<List<string>> LabelsAsync(string source)
    {
        await using var session = await LspSession.StartAsync(("src/shapes.neb", Shapes), ("src/main.neb", source));
        await session.OpenAsync("src/main.neb");
        return (await session.CompletionLabelsAsync("cursor")).Order(StringComparer.Ordinal).ToList();
    }

    private const string InstanceValues = "age, half, jump, older, speak";

    [Theory]
    [InlineData("animal.{|cursor|}", InstanceValues + ", younger")]
    [InlineData("print(animal.{|cursor|})", InstanceValues)]
    [InlineData("print(animal.{|cursor|}", InstanceValues)]
    [InlineData("if animal.{|cursor|}", InstanceValues)]
    [InlineData("local list = { animal.{|cursor|}", InstanceValues)]
    [InlineData("local value = animal.a{|cursor|}", InstanceValues)]
    [InlineData("local value = animal.ag{|cursor|}e + 1", InstanceValues)]
    [InlineData("Animal.create().{|cursor|}", InstanceValues + ", younger")]
    [InlineData("print(animals[0].{|cursor|})", InstanceValues)]
    [InlineData("print(new Animal().{|cursor|})", InstanceValues)]
    [InlineData("print((animal).{|cursor|})", InstanceValues)]
    [InlineData("print(perhaps?.{|cursor|})", InstanceValues)]
    [InlineData("print(perhaps!.{|cursor|})", InstanceValues)]
    [InlineData("print(first(animal).{|cursor|})", InstanceValues)]
    [InlineData("print(dog.owner?.{|cursor|})", "describe, label")]
    [InlineData("print(shapes.Point.origin().{|cursor|})", "length, x")]
    [InlineData("animal\n    .{|cursor|}", InstanceValues + ", younger")]
    [InlineData("local early = dog.\nlocal late = animal.{|cursor|}", InstanceValues)]
    public async Task ADotAfterAValueOffersWhatCanBeReadFromIt(string code, string expected)
    {
        Assert.Equal(expected, string.Join(", ", await LabelsAsync(Program(atEnd: code))));
    }

    [Theory]
    [InlineData("animal:{|cursor|}", "jump, speak")]
    [InlineData("animal:sp{|cursor|}", "jump, speak")]
    [InlineData("print(animal:{|cursor|})", "jump, speak")]
    [InlineData("animals[0]:{|cursor|}", "jump, speak")]
    [InlineData("new Animal():{|cursor|}", "jump, speak")]
    [InlineData("local text = Animal.create():{|cursor|}", "jump, speak")]
    [InlineData("if animal.age > 1 then animal:{|cursor|} end", "jump, speak")]
    [InlineData("dog:{|cursor|}", "bark, jump, speak")]
    [InlineData("tools:{|cursor|}", "grow")]
    public async Task AColonAfterAValueOffersItsMethodsOnly(string code, string expected)
    {
        Assert.Equal(expected, string.Join(", ", await LabelsAsync(Program(atEnd: code))));
    }

    [Theory]
    [InlineData("print(Animal.{|cursor|})", "count, create")]
    [InlineData("Dog.{|cursor|}", "count, create")]
    [InlineData("print(Mood.{|cursor|})", "Angry, Happy")]
    [InlineData("print(mood.{|cursor|})", "")]
    [InlineData("print(shapes.{|cursor|})", "Color, Point, measure")]
    [InlineData("print(shapes.Color.{|cursor|})", "Green, Red")]
    [InlineData("print(shapes.Point.{|cursor|})", "origin")]
    [InlineData("print(tools.{|cursor|})", "grow, open, size")]
    public async Task ANameOfAClassEnumOrModuleOffersWhatItHoldsItself(string code, string expected)
    {
        Assert.Equal(expected, string.Join(", ", await LabelsAsync(Program(atEnd: code))));
    }

    [Theory]
    [InlineData("self.{|cursor|}", "age, half, hide, jump, older, secret, shield, speak, younger")]
    [InlineData("return self.{|cursor|}", "age, half, hide, jump, older, secret, shield, speak")]
    [InlineData("self:{|cursor|}", "hide, jump, speak")]
    [InlineData("self:{|cursor|}\n        print(loud)", "hide, jump, speak")]
    [InlineData("print(Animal.{|cursor|})", "build, count, create")]
    public async Task InsideItsClassAPrivateMemberIsOffered(string code, string expected)
    {
        Assert.Equal(expected, string.Join(", ", await LabelsAsync(Program(inMethod: code))));
    }

    [Theory]
    [InlineData("print(self.{|cursor|})", "age, bark, half, jump, older, owner, shield, speak")]
    [InlineData("super:{|cursor|}", "jump, speak")]
    [InlineData("print(super:{|cursor|})", "jump, speak")]
    [InlineData("print(Dog.{|cursor|})", "count, create")]
    public async Task InsideASubclassAProtectedMemberIsOfferedAndAPrivateOneIsNot(string code, string expected)
    {
        Assert.Equal(expected, string.Join(", ", await LabelsAsync(Program(inSubclass: code))));
    }

    [Theory]
    [InlineData("-- animal.{|cursor|}")]
    [InlineData("--- some wo{|cursor|}")]
    [InlineData("--[[ first\n animal.{|cursor|}\n]]")]
    [InlineData("print(\"animal.{|cursor|}\")")]
    [InlineData("print('it is animal.{|cursor|}')")]
    [InlineData("print(\"animal.{|cursor|}")]
    [InlineData("print([[ animal.{|cursor|} ]])")]
    [InlineData("print([[ first\n animal.{|cursor|}\n]])")]
    [InlineData("print(\"wo{|cursor|}\")")]
    public async Task NothingIsOfferedInCommentsAndStrings(string code)
    {
        Assert.Empty(await LabelsAsync(Program(atEnd: code)));
    }

    [Theory]
    [InlineData("local value: {|cursor|}")]
    [InlineData("local value: A{|cursor|} = 1")]
    [InlineData("local function walk(a: number, b: {|cursor|}")]
    [InlineData("local function walk(a: number, b: {|cursor|})\nend")]
    [InlineData("local function walk(): {|cursor|}")]
    [InlineData("local shape: { size: {|cursor|} }")]
    [InlineData("local walk = function(a: {|cursor|}) end")]
    [InlineData("class Cat\n    age: {|cursor|}\nend")]
    [InlineData("class Cat\n    get age(): {|cursor|}\nend")]
    public async Task AColonAfterADeclaredNameOffersTypes(string code)
    {
        var labels = await LabelsAsync(Program(atEnd: code));

        Assert.Contains("number", labels);
        Assert.Contains("Animal", labels);
        Assert.DoesNotContain("speak", labels);
        Assert.DoesNotContain("while", labels);
    }

    [Fact]
    public async Task AMethodAfterADotIsReadAndAfterAColonCalled()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", Program(atEnd: "local read = animal.{|dot|}\nanimal:{|colon|}\nlocal made = Animal.{|static|}\n").Replace("import * as shapes from \"./shapes\"\n", "")));
        await session.OpenAsync("src/main.neb");

        Assert.Equal("speak", Assert.Single(await session.CompletionItemsAsync("dot"), item => item.Label == "speak").InsertText);
        Assert.Equal("speak($0)", Assert.Single(await session.CompletionItemsAsync("colon"), item => item.Label == "speak").InsertText);
        Assert.Equal("create($0)", Assert.Single(await session.CompletionItemsAsync("static"), item => item.Label == "create").InsertText);
    }

    [Theory]
    [InlineData("{|cursor|}")]
    [InlineData("print({|cursor|}")]
    [InlineData("local other = {|cursor|}")]
    [InlineData("for i = 0, 3 do\n    {|cursor|}\nend")]
    [InlineData("if loud > 1 then {|cursor|}")]
    [InlineData("local before = self.\n{|cursor|}")]
    public async Task InAMethodItsParametersVariablesAndMembersAreOffered(string code)
    {
        var labels = await LabelsAsync(Program(inMethod: code));

        Assert.Contains("loud", labels);
        Assert.Contains("inner", labels);
        Assert.Contains("self.secret", labels);
        Assert.Contains("self:speak", labels);
        Assert.DoesNotContain("self.create", labels);
        Assert.DoesNotContain("animal", labels);
        Assert.DoesNotContain("other", labels);
    }

    [Fact]
    public async Task WithoutSelfItsMembersAreNotOffered()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "class Tool\n    size: number = 1\n    static function make(): nil\n        {|static|}\n    end\nend\n{|outside|}\n"));
        await session.OpenAsync("src/main.neb");

        Assert.DoesNotContain("self.size", await session.CompletionLabelsAsync("static"));
        Assert.DoesNotContain("self.size", await session.CompletionLabelsAsync("outside"));
    }

    [Fact]
    public async Task AVariableDeclaredBelowDoesNotHideTheOneAbove()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "local value = \"text\"\ndo\n    {|cursor|}\n    local value = 1\n    print(value)\nend\nprint(value)\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Contains("string", Assert.Single(await session.CompletionItemsAsync("cursor"), item => item.Label == "value").Detail);
    }
}
