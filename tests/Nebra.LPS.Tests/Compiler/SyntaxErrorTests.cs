using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

public sealed class SyntaxErrorTests
{
    private const string SuperHelp = "it calls the constructor of the base class with `super(...)` and a method of it with `super:method()`; fields and accessors are reached through `self`";

    private const string MethodHelp = "a method of a class is declared with `function`; the word `method` belongs to interfaces";
    private const string OperatorHelp = "a class can declare + - * / // % ^ .. == < <= # & | ~ << >> [] []= and ()";

    private static Diagnostic Error(string source) => Assert.Single(ProjectBuild.Run(null, ("src/main.neb", source)).Errors);

    /// <summary>
    /// Code is incomplete most of the time while it is written. Every such file is reported with its
    /// first mistake only, never with a crash or with what the mistake causes further down.
    /// </summary>
    [Theory]
    [InlineData("local x = 1 +\n", "the code after `+` is missing")]
    [InlineData("return a ==", "the code after `==` is missing")]
    [InlineData("x = -\n", "the code after `-` is missing")]
    [InlineData("++\n", "the code after `++` is missing")]
    [InlineData("x = y as\n", "the code after `as` is missing")]
    [InlineData("if x is\n", "the code after `is` is missing")]
    [InlineData("x = items[\n", "the `[` in line 1 is not closed")]
    [InlineData("print(1\n", "the `(` in line 1 is not closed")]
    [InlineData("function two()\n    return 2\n", "the `function` in line 1 has no `end`")]
    [InlineData("class A\n    function m(): nil\n        print(1)\nend\n", "the `class` in line 1 has no `end`")]
    [InlineData("repeat\n    print(1)\n", "the `repeat` in line 1 has no `until`")]
    [InlineData("local x = 1\nwhile x\n", "the `while` in line 2 has no `do`")]
    [InlineData("if (true) { print(1) }\n", "the `if` in line 1 has no `then`")]
    [InlineData("if true then print(1) else if false then print(2) end\n", "the `if` in line 1 has no `end`; `else if` opens an `if` of its own, `elseif` does not")]
    public void AnUnfinishedProgramNamesWhatIsOpen(string source, string help)
    {
        var error = Error(source);

        Assert.Equal(DiagnosticCode.ErrUnexpectedEOF, error.Code);
        Assert.Equal(help, error.Help);
    }

    [Theory]
    [InlineData("local x = 1\nif x == 1\n    print(x)\nend\n", 3, "missing `then`", "insert `then` before `print`")]
    [InlineData("for i = 1, 3\n    print(i)\nend\n", 2, "missing `do`", "insert `do` before `print`")]
    [InlineData("while true\n    print(1)\nend\n", 2, "missing `do`", "insert `do` before `print`")]
    [InlineData("local function f(): number\n    return 1\n    print(2)\nend\n", 3, "unexpected `print`", "`return` has to be the last statement of its block; write `do return end` to leave earlier")]
    [InlineData("local function f(x: any): any\n    return x\n    print(2)\nend\n", 3, "unexpected `print`", "`return` has to be the last statement of its block; write `do return end` to leave earlier")]
    [InlineData("if true then\n    return nil\n    print(2)\nend\n", 3, "unexpected `print`", "`return` has to be the last statement of its block; write `do return end` to leave earlier")]
    [InlineData("local match = 2\n", 1, "unexpected `match`", "`match` is a keyword and cannot be used as a name here")]
    [InlineData("local end = 2\n", 1, "unexpected `end`", "`end` is a keyword and cannot be used as a name here")]
    [InlineData("function() return 1 end\n", 1, "missing a name", "insert a name before `(`")]
    [InlineData("local x: = 5\n", 1, "unexpected `=`", "expected a type here")]
    [InlineData("local x = = 5\n", 1, "unexpected `=`", "expected an expression here")]
    [InlineData("local t = {\n    a = 1\n    b = 2\n}\n", 3, "unexpected `b`", "the `{` in line 1 is not closed, or a `,` is missing")]
    [InlineData("local t = {\n    a = true\n    b = 2\n}\n", 3, "unexpected `b`", "the `{` in line 1 is not closed, or a `,` is missing")]
    [InlineData("print(\n    1\n    2)\n", 3, "unexpected `2`", "the `(` in line 1 is not closed, or a `,` is missing")]
    [InlineData("local x = 1\nx += 1\n", 2, "unexpected `+`", "there is no `+=`; write `x = x + y`")]
    [InlineData("local x = 1\nx %= 2\nlocal y = 3\n", 2, "unexpected `%`", "there is no `%=`; write `x = x % y`")]
    [InlineData("local x = 1\nx ??= 2\nlocal y = 3\n", 2, "unexpected `??`", "there is no `??=`; write `x = x ?? y`")]
    [InlineData("local x = 1\nx == 2\nlocal y = 3\n", 2, "unexpected `==`", "`==` compares two values; write `=` to assign")]
    [InlineData("local x = 1\nx ? 1 : 2\nlocal y = 3\n", 2, "unexpected `1`", null)]
    [InlineData("local function f(): number return 1 end\nf()++\nlocal y = 3\n", 2, "`++` needs a variable, a field or an element", "the value of a call belongs to none; store it in a variable first")]
    [InlineData("local function f(): number return 1 end\n~~f()\nlocal y = 3\n", 2, "`~~` needs a variable, a field or an element", "the value of a call belongs to none; store it in a variable first")]
    [InlineData("local x = 0x\nlocal y = 3\n", 1, "malformed number `0x`", null)]
    [InlineData("local x = 1e\nlocal y = 3\n", 1, "malformed number `1e`", null)]
    [InlineData("print(\n    12px)\n", 2, "malformed number `12px`", null)]
    [InlineData("print(0xFG)\n", 1, "malformed number `0xFG`", null)]
    [InlineData("print(1.5x)\n", 1, "malformed number `1.5x`", null)]
    [InlineData("class A\n    x = 1\n    is: boolean = true\nend\n", 3, "unexpected `:`", "expected a type here")]
    [InlineData("enum A\n    x\n    as\nend\n", 3, "unexpected `as`", "`as` is a keyword and cannot be used as a name here")]
    [InlineData("const x = 1\n", 1, "unexpected `const`", "a constant is declared with `local name <const> = value`")]
    [InlineData("// text\nprint(1)\n", 1, "unexpected `//`", "a comment starts with `--`")]
    [InlineData("function f(a?: number) end\n", 1, "unexpected `?`", "the `?` belongs to the type: `name: type?`")]
    [InlineData("local f = (x) => x + 1\n", 1, "unexpected `=`", "an anonymous function is written `function(x) ... end`")]
    [InlineData("class A\n    private balance: number = 0\nend\n", 2, "unexpected `private`", "a member only its class can use is declared with `local`")]
    [InlineData("class A\n    public function m(): nil end\nend\n", 2, "unexpected `public`", "leave it out, a member is public unless it is declared with `local` or `protected`")]
    [InlineData("declare class A\n    private x: number\nend\n", 2, "unexpected `private`", "a member only its class can use is declared with `local`")]
    [InlineData("declare module \"m\"\n    class A\n        readonly x: number\n    end\nend\n", 3, "unexpected `readonly`", "a member that cannot be written is a getter: `get name(): type`")]
    [InlineData("interface A\n    private x: number\nend\n", 2, "unexpected `private`", "leave it out, every member of an interface is public")]
    [InlineData("interface A\n    readonly x: number\nend\n", 2, "unexpected `readonly`", "every field of an interface can be written; declare a `method` that returns the value instead")]
    [InlineData("interface A\n    static function f(): nil\nend\n", 2, "unexpected `static`", "a member of an interface takes no modifier but `async`")]
    [InlineData("declare interface A\n    public function f(): nil\nend\n", 2, "unexpected `public`", "leave it out, every member of an interface is public")]
    [InlineData("if true then end end\n", 1, "unexpected `end`", "there is no open block it could close")]
    [InlineData("declare module Foo end\n", 1, "unexpected `Foo`", "expected a string here")]
    [InlineData("import type { x } \"lib\"\nprint(1)\n", 1, "missing `from`", "insert `from` before `\"lib\"`")]
    [InlineData("import { a from \"x\"\nprint(1)\n", 1, "unexpected `from`", "expected `}` or `,` here")]
    [InlineData("class B extends A\n    get x(): number return super.x end\nend\n", 2, "`super` is not a value", SuperHelp)]
    [InlineData("class B extends A\n    function f(): any return super end\nend\n", 2, "`super` is not a value", SuperHelp)]
    [InlineData("class B extends A\n    function f(): nil super.x = 5 end\nend\n", 2, "`super` is not a value", SuperHelp)]
    [InlineData("class B extends A\n    override operator ==(o: A): boolean return true end\nend\n", 2, "an operator takes no `override`", "declaring the operator again is enough to override the one of the base class")]
    [InlineData("class B\n    override operator <(o: B): boolean return true end\nend\n", 2, "an operator takes no `override`", "declaring the operator again is enough to override the one of the base class")]
    [InlineData("class B\n    static operator ==(o: B): boolean return true end\nend\n", 2, "an operator takes no `static`", "an operator always belongs to the instances of its class and is public")]
    [InlineData("class B\n    local operator ==(o: B): boolean return true end\nend\n", 2, "an operator takes no `local`", "an operator always belongs to the instances of its class and is public")]
    [InlineData("class B\n    static get x(): number return 1 end\nend\n", 2, "a getter or setter takes no `static`", "a property always belongs to the instances of its class and is public; write a method instead")]
    [InlineData("class B\n    protected set x(v: number) end\nend\n", 2, "a getter or setter takes no `protected`", "a property always belongs to the instances of its class and is public; write a method instead")]
    [InlineData("abstract class B\n    abstract get x(): number\nend\n", 2, "a getter or setter takes no `abstract`", "declare an abstract method, or a getter with a body that subclasses override")]
    [InlineData("local x = new Box<number>(1)\n", 1, "`new` takes no type arguments", "they follow from the arguments, or from the type the object is written for: `local value: Box<...> = new Box()`")]
    [InlineData("abstract class B\n    abstract function f(): number return 1 end\nend\n", 2, "an abstract method has no body", "leave the body to the subclasses, or declare the method without `abstract`")]
    [InlineData("abstract class B\n    abstract function f(): number\n        print(\"x\")\n        return 1\n    end\nend\n", 2, "an abstract method has no body", "leave the body to the subclasses, or declare the method without `abstract`")]
    [InlineData("abstract class B\n    abstract function f(): number\n        local x = 1\n        return x\n    end\nend\n", 2, "an abstract method has no body", "leave the body to the subclasses, or declare the method without `abstract`")]
    [InlineData("print(1 + )\n", 1, "unexpected `)`", "expected an expression here")]
    [InlineData("print(1 *, 2)\n", 1, "unexpected `,`", "expected an expression here")]
    [InlineData("print(user:name)\n", 1, "unexpected `)`", "`:` calls a method, with parentheses: `user:name()`; a field is read with `user.name`")]
    [InlineData("print(1, first():name, 2)\n", 1, "unexpected `,`", "`:` calls a method, with parentheses: `:name()`; a field is read with `.name`")]
    [InlineData("if user:ready then end\n", 1, "unexpected `then`", "`:` calls a method, with parentheses: `user:ready()`; a field is read with `user.ready`")]
    [InlineData("print(function(a: number b) end)\n", 1, "unexpected `b`", "the `(` in line 1 is not closed, or a `,` is missing")]
    [InlineData("local function f() defer print end\n", 1, "unexpected `end`", "`defer` takes a call, such as `defer close()`, or statements: `defer do ... end`")]
    [InlineData("local function f()\n    defer print\n    print(1)\nend\n", 3, "unexpected `print`", "`defer` takes a call, such as `defer close()`, or statements: `defer do ... end`")]
    [InlineData("try print() catch (err: string) end\n", 1, "unexpected `:`", "an error may be any value, so its name takes no type: `catch (err)`")]
    [InlineData("try print() catch (err, trace) end\n", 1, "unexpected `,`", "an error is one value: `catch (err)`")]
    [InlineData("try print() catch err print(err) end\n", 1, "unexpected `err`", "the name of the error stands in parentheses: `catch (err)`")]
    [InlineData("try print() catch err end\n", 1, "unexpected `err`", "the name of the error stands in parentheses: `catch (err)`")]
    [InlineData("print(1(2))\n", 1, "unexpected `(`", "the `(` in line 1 is not closed, or a `,` is missing")]
    [InlineData("class A\n    operator >(o: A): boolean return true end\nend\n", 2, "an operator `>` cannot be declared", "declare `operator <`: `a > b` calls it on `b` with `a`")]
    [InlineData("class A\n    operator >=(o: A): boolean return true end\nend\n", 2, "an operator `>=` cannot be declared", "declare `operator <=`: `a >= b` calls it on `b` with `a`")]
    [InlineData("extend string\n    operator ~=(o: string): boolean return true end\nend\n", 2, "an operator `~=` cannot be declared", "declare `operator ==`: `a ~= b` is `not (a == b)`")]
    [InlineData("declare class A\n    operator >(o: A): boolean\nend\n", 2, "an operator `>` cannot be declared", "declare `operator <`: `a > b` calls it on `b` with `a`")]
    [InlineData("class A\n    operator and(o: A): boolean return true end\nend\n", 2, "an operator `and` cannot be declared", OperatorHelp)]
    [InlineData("class A\n    operator plus(o: A): A return self end\nend\n", 2, "`operator` is followed by a symbol, not by a name", OperatorHelp)]
    [InlineData("class A\n    static method open(): nil end\n    x: number = 1\nend\n", 2, "unexpected `method`", MethodHelp)]
    [InlineData("abstract class A\n    abstract method size(): number\n    x: number = 1\nend\n", 2, "unexpected `method`", MethodHelp)]
    [InlineData("class A\n    static func open(): nil end\n    x: number = 1\nend\n", 2, "unexpected `func`", "the keyword is `function`")]
    [InlineData("class A\n    static open(): nil end\n    x: number = 1\nend\n", 2, "missing `function`", "insert `function` before `open`")]
    [InlineData("class A\n    size(unit: string): number return 1 end\n    x: number = 1\nend\n", 2, "missing `function`", "insert `function` before `size`")]
    [InlineData("class A\n    size(unit) return 1 end\n    x: number = 1\nend\n", 2, "missing `function`", "insert `function` before `size`")]
    [InlineData("interface A\n    size(): number\n    x: number\nend\n", 2, "missing `method`", "insert `method` before `size`")]
    [InlineData("extend string\n    twice(): string return self .. self end\nend\n", 2, "missing `function`", "insert `function` before `twice`")]
    [InlineData("extend string\n    x: number = 1\nend\n", 2, "an extension cannot add a field", "it adds methods, getters and operators, such as `get x(): type`")]
    [InlineData("extend string\n    x = 1\nend\n", 2, "an extension cannot add a field", "it adds methods, getters and operators, such as `get x(): type`")]
    [InlineData("for i = 1, 3 do\n    guard i < 2 else break end\n    print(i)\nend\n", 2, "the `else` of a `guard` is followed by a value", "it is what the function returns; write `if not (...) then ... end` to run statements")]
    [InlineData("function f(x: number?): nil\n    guard x ~= nil else\n        return\n    end\n    print(x)\nend\n", 2, "the `else` of a `guard` is followed by a value", "it is what the function returns; write `if not (...) then ... end` to run statements")]
    public void ACommonMistakeIsExplained(string source, int line, string message, string help)
    {
        var error = Error(source);

        Assert.Equal((DiagnosticCode.ErrUnexpectedToken, line, message, help), (error.Code, error.Span.StartLn, error.Message, error.Help));
    }

    [Theory]
    [InlineData("local match = 1\nif match then print(match + 1) end\nmatch = 2\nprint({ match }, match)\n", "1:match")]
    [InlineData("local function add(new: number, class: number): number\n    return new + class\nend\nprint(add(1, 2))\n", "1:new 1:class")]
    [InlineData("local function add(\n    first: number,\n    class: number)\n    return class[1], class.name, class:show()\nend\n", "3:class")]
    [InlineData("class Rule\n    constructor(match: string)\n        self.text = match\n    end\n    text: string = \"\"\nend\n", "2:match")]
    [InlineData("for case, when in pairs({}) do print(case, when) end\nlocal function first(static) return static end\n", "1:case 1:when 2:static")]
    [InlineData("local mut = 5\nmut = mut + 1\n", "1:mut")]
    [InlineData("local try = 1\ntry\n    print(try)\ncatch (reason)\n    print(reason)\nend\nlocal shown = match try case 1 then 1 case _ then 2 end\n", "1:try")]
    [InlineData("local match = 1\nlocal value = = 3\nlocal other: = 4\n", "1:match 2:= 3:=")]
    public void AKeywordAsTheNameOfAVariableIsReportedOnce(string source, string expected)
    {
        var errors = ProjectBuild.Run(null, ("src/main.neb", source)).Errors;

        Assert.Equal(expected.Split(' ').Select(entry => entry.Split(':')).Select(entry => $"{entry[0]}: unexpected `{entry[1]}`"), errors.Select(error => $"{error.Span.StartLn}: {error.Message}"));
        Assert.Equal($"`{expected.Split(' ')[0].Split(':')[1]}` is a keyword and cannot be used as a name here", errors[0].Help);
    }

    [Theory]
    [InlineData("if check(a b) then end\n", 1, 12, "unexpected `b`", "expected `,` or `)` here")]
    [InlineData("if check(1 +) then end\n", 1, 13, "unexpected `)`", "expected an expression here")]
    [InlineData("if check(x.) then end\n", 1, 12, "unexpected `)`", "expected a name behind `.`")]
    [InlineData("if check(check(a b)) then end\n", 1, 18, "unexpected `b`", "expected `,` or `)` here")]
    [InlineData("if x(1):y(3 4) then end\n", 1, 13, "unexpected `4`", "expected `,` or `)` here")]
    [InlineData("if false then elseif check({ a b }) then end\n", 1, 32, "unexpected `b`", "expected `,` or `}` here")]
    [InlineData("while check(a b) do end\n", 1, 15, "unexpected `b`", "expected `,` or `)` here")]
    [InlineData("for i = 1, check(a b) do end\n", 1, 20, "unexpected `b`", "expected `,` or `)` here")]
    [InlineData("for _, v in pairs(a b) do end\n", 1, 21, "unexpected `b`", "expected `,` or `)` here")]
    [InlineData("match check(a b) case _ then print(1) end\n", 1, 15, "unexpected `b`", "expected `,` or `)` here")]
    [InlineData("return check(a b)\n", 1, 16, "unexpected `b`", "expected `,` or `)` here")]
    [InlineData("local y = `text {check(a b)} more`\n", 1, 26, "unexpected `b`", "expected `,` or `)` here")]
    [InlineData("if check(a,\n    b,\n    c d,\n    e f) then\n    print(1)\nend\n", 3, 7, "unexpected `d`", "expected `,` or `)` here")]
    [InlineData("if check(a, b\n    print(1)\nend\n", 2, 5, "unexpected `print`", "the `(` in line 1 is not closed, or a `,` is missing")]
    [InlineData("local x: Map<string, = {}\n", 1, 22, "unexpected `=`", "expected a type here")]
    [InlineData("print({ 1 }\n", 2, 1, "unexpected end of file", "the `(` in line 1 is not closed")]
    [InlineData("print(((1)\n", 2, 1, "unexpected end of file", "the `(` in line 1 is not closed")]
    [InlineData("f(1, 2\nprint(3)\n", 2, 1, "unexpected `print`", "the `(` in line 1 is not closed, or a `,` is missing")]
    [InlineData("if x = 1 then end\n", 1, 6, "unexpected `=`", "`=` assigns a value; write `==` to compare two")]
    [InlineData("repeat print(1) until x = 1\n", 1, 25, "unexpected `=`", "`=` assigns a value; write `==` to compare two")]
    [InlineData("return x = 1\n", 1, 10, "unexpected `=`", "`=` assigns a value; write `==` to compare two")]
    [InlineData("local y = (x = 1)\n", 1, 14, "unexpected `=`", "`=` assigns a value; write `==` to compare two")]
    [InlineData("print(x = 1)\n", 1, 9, "unexpected `=`", "an argument has no name, its place tells which one it is; write `==` to compare two values")]
    [InlineData("a = b = c\n", 1, 7, "unexpected `=`", "an assignment has no value; write one statement for each, or `==` to compare two values")]
    [InlineData("f() = 5\n", 1, 5, "unexpected `=`", "a value is assigned to a variable, a field or an element")]
    [InlineData("return 1 2\n", 1, 10, "unexpected `2`", "a `,` is missing in front of it, or `return` has to be the last statement of its block; write `do return end` to leave earlier")]
    [InlineData("local function f()\n    return 1 +\nend\n", 3, 1, "unexpected `end`", "expected an expression here")]
    [InlineData("repeat print(1) end\n", 1, 17, "unexpected `end`", "the `repeat` in line 1 has no `until`")]
    [InlineData("match 5\nend\n", 2, 1, "unexpected `end`", "a `match` needs at least one `case`")]
    [InlineData("interface A\n    method\nend\n", 3, 1, "unexpected `end`", "the code after `method` is missing")]
    [InlineData("guard end\n", 1, 7, "unexpected `end`", "the code after `guard` is missing")]
    [InlineData("interface A\n    x: string = \"\"\nend\n", 2, 15, "unexpected `=`", "a field of an interface has no value; the classes that implement it give it one")]
    [InlineData("local 5x = 1\n", 1, 7, "unexpected `5x`", "a name does not begin with a digit")]
    [InlineData("import foo from bar\n", 1, 17, "unexpected `bar`", "the module is written as text: `from \"bar\"`")]
    [InlineData("import { a } from b\n", 1, 19, "unexpected `b`", "the module is written as text: `from \"b\"`")]
    [InlineData("import from \"x\"\n", 1, 8, "unexpected `from`", "the name to import is missing in front of it, as in `import name from \"module\"`")]
    public void AMistakeIsReportedOnceAndWhereItIs(string source, int line, int column, string message, string help)
    {
        var error = Assert.Single(ProjectBuild.Run(null, ("src/main.neb", source)).Errors);

        Assert.Equal((line, column, message, help), (error.Span.StartLn, error.Span.StartCol, error.Message, error.Help));
    }

    [Theory]
    [InlineData("print(a b)\nprint(1 2)\n", "1:9 2:9")]
    [InlineData("if check(a b) then\n    print(1)\nend\nif check(c d) then\nend\n", "1:12 4:12")]
    [InlineData("while check(function()\n    local x = = 1\nend) do\n    print(1)\nend\nlocal y = )\n", "2:15 6:11")]
    [InlineData("if x = 1 then\n    print(1)\nend\nif check(c d) then\nend\n", "1:6 4:12")]
    [InlineData("if check(a b) then\n    print(1 2)\nend\n", "1:12")]
    [InlineData("class A extends extends B\n    x: number\n    y: number = 1\nend\nlocal y = = 1\n", "1:17")]
    [InlineData("return check(a\nend\n", "2:1")]
    [InlineData("local = 1\nlocal x: = 2\nprint(x)\n", "1:7 2:10")]
    public void EachMistakeIsReportedAndNothingThatFollowsFromOne(string source, string expected)
    {
        Assert.Equal(expected.Split(' '), ProjectBuild.Run(null, ("src/main.neb", source)).Errors.Select(error => $"{error.Span.StartLn}:{error.Span.StartCol}"));
    }

    [Fact]
    public void TypeArgumentsBehindNewAreReportedOnce()
    {
        var errors = ProjectBuild.Run(null, ("src/main.neb", "class Box<T> end\nlocal box = new Box<{ id: number, inner: Box<string> }>()\nprint(box)\nprint(box)\nlocal other = = new Box<number>()\nlocal last = new Box<number>()\n")).Errors;

        Assert.Equal([2, 5, 6], errors.Select(error => error.Span.StartLn));
        Assert.Equal("`new` takes no type arguments", errors[0].Message);
    }

    [Fact]
    public void AnImportedNameThatIsAKeywordNeedsAnother()
    {
        var error = Assert.Single(ProjectBuild.Run(null,
            ("src/main.neb", "import { match } from \"names\"\n"),
            ("src/names.neb", "export { value as match } from \"values\"\n"),
            ("src/values.neb", "export local value = 1\n")).Errors);

        Assert.Equal("unexpected `match`", error.Message);
        Assert.Equal("`match` is a keyword and cannot be the name of a variable; import it under another one: `match as other`", error.Help);
    }

    [Theory]
    [InlineData("print(\"abc)\nprint(1)\n", 1, 7, "this string is not closed")]
    [InlineData("local x = [==[abc ]=]\nprint(1)\n", 1, 11, "this long string is not closed")]
    [InlineData("print(1)\n--[[ abc\nprint(1)\n", 2, 1, "this comment is not closed")]
    [InlineData("print(`abc)\nprint(1)\n", 1, 7, "this interpolated string is not closed")]
    public void AnUnclosedTextIsReportedAtItsOpening(string source, int line, int column, string message)
    {
        var error = Error(source);

        Assert.Equal((DiagnosticCode.ErrUnclosedText, line, column, message), (error.Code, error.Span.StartLn, error.Span.StartCol, error.Message));
    }

    /// <summary>The braces of a later string close the one left open here, so the mistake shows far from it.</summary>
    [Fact]
    public void AnErrorInCodeOverSeveralLinesNamesTheBraceThatOpensIt()
    {
        var error = Error("local name = \"a\"\nprint(`Hello {name`)\nprint(`Hello, name}!`)\n");

        Assert.Equal((DiagnosticCode.ErrUnexpectedToken, 3), (error.Code, error.Span.StartLn));
        Assert.Equal(["the `{` in line 2 opens this code; a brace that belongs to the text is written `\\{`"], error.Notes);
    }

    [Theory]
    [InlineData("print(\"a\\q\")\n", 9, "invalid escape sequence `\\q`")]
    [InlineData("print(\"\\x4\")\n", 8, "`\\x` needs two hexadecimal digits")]
    [InlineData("print(\"\\256\")\n", 8, "`\\256` is no byte; a decimal escape goes up to 255")]
    [InlineData("print(`{1}\\u{}`)\n", 11, "`\\u` needs a code point in braces, such as `\\u{20AC}`")]
    public void AnInvalidEscapeIsReportedWhereItStands(string source, int column, string message)
    {
        var error = Error(source);

        Assert.Equal((DiagnosticCode.ErrInvalidEscape, column, message), (error.Code, error.Span.StartCol, error.Message));
    }

    [Theory]
    [InlineData("local a = 1\nprint(`x{a +}y`)\n", 13, "unexpected `}`")]
    [InlineData("local a = 1\nprint(`x{a a}y`)\n", 12, "unexpected `a`")]
    [InlineData("local a = 1\nprint(`x{}y`)\n", 10, "unexpected `}`")]
    public void CodeInAnInterpolatedStringIsReportedInsideOfIt(string source, int column, string message)
    {
        var error = Error(source);

        Assert.Equal((2, column, message), (error.Span.StartLn, error.Span.StartCol, error.Message));
    }

    [Fact]
    public void AnUnknownCharacterIsNamed()
    {
        var error = Error("local $a = 1\n");

        Assert.Equal((DiagnosticCode.ErrLexerUndefinedToken, "unexpected character `$`"), (error.Code, error.Message));
    }

    [Fact]
    public void ErrorsAreListedInTheOrderOfTheSource()
    {
        var errors = ProjectBuild.Run(null, ("src/main.neb", "local a: number = \"x\"\nlocal b: number = \"y\"\nlocal c: number = \"z\"\n")).Errors;

        Assert.Equal([1, 2, 3], errors.Select(error => error.Span.StartLn));
    }

    /// <summary>
    /// The compiler follows the nesting of a program by recursion. Long chains of operators and calls
    /// are common in generated code and have to compile.
    /// </summary>
    [Theory]
    [InlineData("local a = 1\nprint(a", " + a", 5_000, ")\n")]
    [InlineData("local o: any = nil\nprint(o", ":f()", 2_000, ")\n")]
    [InlineData("", "do ", 190, "")]
    public void ALongChainCompiles(string start, string repeated, int count, string end)
    {
        var source = start + string.Concat(Enumerable.Repeat(repeated, count)) + end + (repeated == "do " ? string.Concat(Enumerable.Repeat("end ", count)) : "");

        Assert.Empty(ProjectBuild.Run(null, ("src/main.neb", source)).Errors);
    }

    /// <summary>The compiler gets through these blocks, but no Lua reads as many.</summary>
    [Fact]
    public void BlocksNestedDeeperThanLuaReadsAreReported()
    {
        var source = string.Concat(Enumerable.Repeat("do ", 1_000)) + string.Concat(Enumerable.Repeat("end ", 1_000));

        Assert.Equal([DiagnosticCode.ErrTooManyLevels], ProjectBuild.Run(null, ("src/main.neb", source)).Errors.Select(error => error.Code));
    }

    [Theory]
    [InlineData("print(", "(", 100_000)]
    [InlineData("local t = ", "{", 100_000)]
    [InlineData("local a = 1\nlocal b = a", " + a", 100_000)]
    [InlineData("", "do ", 100_000)]
    [InlineData("local f = ", "function() return ", 100_000)]
    public void WhatIsNestedTooDeeplyIsReported(string start, string repeated, int count)
    {
        Assert.Equal(DiagnosticCode.ErrNestedTooDeeply, Error(start + string.Concat(Enumerable.Repeat(repeated, count))).Code);
    }
}
