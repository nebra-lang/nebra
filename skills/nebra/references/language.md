# Nebra language reference for agents

Nebra 0.5.24. Every `nebra` block in this file compiles on its own with `index_base = 1`; after 0.5.24 the two that use `any` also need `allow_any = true` when the strict preset is on. Statements marked "verified" were specifically tested against the compiler where they differ from the official documentation.

## Contents

1. Reserved words
2. Declarations and types
3. Nil handling and narrowing
4. Functions
5. Control flow
6. Classes
7. Interfaces, contracts, enums, match
8. Generics and utility types
9. Modules
10. Async
11. Declaration files
12. Operators
13. nebra.toml
14. CLI and tests
15. Hosts, sides, annotations
16. Diagnostics and fixes
17. Not valid Nebra

## 1. Reserved words

In addition to Lua's keywords, these cannot name a variable, function or parameter:

`abstract as async await case catch class constructor continue declare defer enum export extend extends finally guard implements import instanceof interface is keyof match meta module mut new override protected static super try typeof when`

They are allowed as member names after `.` or `:` and as table keys: `t.new()`, `{ class = 1 }`.

Contextual, usable as names: `contract from get method operator sealed set`.

Built-in globals such as `type`, `print` and `string` cannot be redeclared at the top level of a file up to 0.5.25. Later versions let locals and functions take their names, but not classes, enums and interfaces.

## 2. Declarations and types

```nebra
local count: number = 1
local names: string[] = { "Ann", "Bob" }
local scores: { [string]: number } = {}
local point: { x: number, y: number? } = { x = 1 }
local mode: "fast" | "slow" = "fast"
local onTick: ((delta: number) -> nil)? = nil
local mut total = 0
total = total + count
```

| Type | Syntax |
|---|---|
| Primitives | `number string boolean nil any void function thread userdata never` |
| Nullable | `T?` |
| Union | `A \| B` |
| Array | `T[]` |
| Map | `{ [K]: V }` |
| Struct | `{ a: T, b: U? }` |
| Function | `(A, name: B) -> R` |
| Optional function | `(() -> R)?`, while `() -> R?` returns an optional |
| Several returns | `(A, B)`, or `(A, ...B)` for a variable number |
| Literal | `"a" \| "b"`, `1 \| 2`, `true` |

- There is one number type. `integer` and `table` are not types. Use `any`, a map, an array or a struct for tables.
- A local without annotation takes its type from its value. `local x = nil` has type `nil` and accepts nothing else, so write `local x: Thing? = nil`.
- An empty table without annotation is an `any[]`. Annotate it.
- Extra fields fit structs and interfaces, but reading a field the type does not declare is an error.
- `value as T` asserts without a check. `value is T` tests at runtime and narrows.
- `local mut` is always accepted. It is required for reassignment under `immutable_default`. Table fields stay assignable unless `deep_freeze` is on.

## 3. Nil handling and narrowing

```nebra
local function lengthOf(name: string?): number
    if name == nil then
        return 0
    end
    return #name
end

local function label(name: string?): string
    local actual = name ?? "unknown"
    return actual
end

print(lengthOf(nil), label(nil))
```

| Narrows | Does not narrow (verified) |
|---|---|
| `if x ~= nil then` | `x = x ?? value` and `x = x or value` |
| `if x == nil then return end`, `if not x then return end` | `assert(x)` |
| `if x is T`, type predicates, `match` type patterns | `guard x ~= nil else ...` |
| a branch ending in `error(...)` | `if self.field ~= nil`, for the field |

For a field, copy it to a local and test the local. After `guard` or `assert`, use `x!` or an `if` instead.

`a?.b` reads a field of a nullable value, `f?()` calls a nullable function, `a ?? b` replaces only nil, `x!` asserts non-nil without a runtime check.

## 4. Functions

```nebra
local function greet(name: string, greeting: string = "Hello"): string
    return `{greeting}, {name}`
end

local function sum(...values: number): number
    local mut total = 0
    for _, value in ipairs(values) do
        total = total + value
    end
    return total
end

local function divide(a: number, b: number): (number, number)
    return a // b, a % b
end

local function isText(value: any): value is string
    return type(value) == "string"
end

local quotient, remainder = divide(7, 2)
print(greet("Ann"), sum(1, 2), quotient, remainder, isText("x"))
```

- Passing too few arguments is an error. Extra arguments are accepted.
- Callback parameters are typed by the expected function type, so leave them unannotated.
- Every declared return value must be written: `return true, nil` for `(boolean, string?)`.
- Checking one returned value does not narrow another. Return `(Result?, string?)` with the related values in one struct.
- `string.match` captures are `string?`, and `tonumber` accepts them.
- Functions may be overloaded by parameter types, not by return type alone.
- A function returning `never` must not reach its end.
- Top-level functions and classes are hoisted, but code that runs while the file loads must come after the definitions it reaches. After 0.5.25 this also holds for enums, imports and the definitions of blocks and functions, and types can be declared in blocks.
- A local is known from the statement after its declaration on. Functions written above it cannot use it.
- After 0.5.25, `function name()` assigns `name` if that is a local or parameter, as in Lua. Up to 0.5.25 it is E1001.
- A function in a table called with `:` needs a written `self` parameter: `function bump(self: any, by: number)`.

## 5. Control flow

```nebra
local function work(path: string): string
    local handle = { path = path }
    defer print("closed", handle.path)
    try
        if #path == 0 then
            error("empty path")
        end
        return path
    catch (err)
        return "failed: " .. tostring(err)
    finally
        print("finished")
    end
end

for i in 1..3 do
    if i == 2 then
        continue
    end
    print(i)
end

for row = 1, 3 do
    for column = 1, 3 do
        if column == 2 then
            break 2
        end
    end
end

print(work("a"))
```

- `defer` takes a call or a `do ... end` block. It is not allowed at the top level, in constructors or inside `try`.
- `break`, `continue` and `goto` cannot leave a `try` block. `finally` cannot return.
- `guard condition` returns when the condition is falsy. `guard condition else value` returns the value.
- `break 2` leaves two loops and needs a target other than 5.1.

## 6. Classes

```nebra
abstract class Shape
    name: string
    static count: number = 0
    protected scale: number = 1
    local cache: number? = nil

    constructor(name: string)
        self.name = name
    end

    abstract function area(): number

    function describe(): string
        return self.name .. ": " .. tostring(self:area())
    end
end

class Rectangle extends Shape
    width: number
    height: number

    constructor(width: number, height: number)
        super("rectangle")
        self.width = width
        self.height = height
    end

    override function area(): number
        return self.width * self.height * self.scale
    end

    override function describe(): string
        return "[" .. super:describe() .. "]"
    end

    get square(): boolean
        return self.width == self.height
    end

    static function unit(): Rectangle
        return new Rectangle(1, 1)
    end

    operator ==(other: Rectangle): boolean
        return self:area() == other:area()
    end

    function __tostring(): string
        return self:describe()
    end
end

local box = new Rectangle(2, 3)
print(box:describe(), box.square, Rectangle.unit():area())
```

- Fields are declared as `name: type` without `local`. A `local` member is private, `protected` reaches subclasses.
- `super(...)` must be the first statement of a derived constructor. `super:method(...)` calls the base version. `super` is no value, so accessors and fields are read through `self`, and a static function calls `Base.f()`.
- One name per class stands for one kind of member, private and inherited ones included; after 0.5.25 anything else is an error. A method the base constructor calls is the overridden one, and runs before the fields of the subclass are set.
- `override` is required to avoid a warning, and an error if the base has no method of that name. Up to 0.5.24 the types are not compared (verified): other parameter types add an overload next to the base method, and another return type breaks callers at runtime. Later versions report both, and `async` on only one of the two. If a subclass needs another signature, use another method name or composition.
- Constructors may be overloaded. `sealed class` cannot be extended. `local constructor` allows creation only inside the class.
- Under `strict_nil` every non-nullable field needs a default or an assignment on each constructor path.
- Declare metamethods with `operator`: `+ - * / // % ^ .. == < <= # & | ~ << >> [] []= ()`. Unary `-` and `~` take no parameter. Only `__tostring`, `__close`, `__gc`, `__pairs` and `__call` are written as methods. An operator belongs to its left operand, takes no `override`, and `>`, `>=` and `~=` follow from `<`, `<=` and `==`.
- After 0.5.25 operators work on every target where the class of the operands is known. On `any`, Lua decides: 5.1 and LuaJIT ignore `#` and `__pairs` there, and nothing before 5.3 has `//` and bitwise metamethods. `__gc` never runs on 5.1 and LuaJIT.
- Known bug up to 0.5.24, fixed in later versions (verified): `is`, `instanceof` and `match` type patterns return false for instances of a class that declares, or inherits from a class that declares, a getter or setter. Use a method such as `isSquare()` where the type is tested.
- A class and its methods cannot be replaced from outside. Use `extend` to add methods, getters or operators, and `export extend` to share them. After 0.5.25 `extend` may also name `string?`, `any[]`, `Box<any>` or `any`, and several modules may declare extensions of the same name.

## 7. Interfaces, contracts, enums, match

```nebra
interface Greeter
    name: string
    method greet(): string
    method shout(): string
        return string.upper(self:greet())
    end
end

class Person implements Greeter
    name: string = "Ann"

    function greet(): string
        return "hi " .. self.name
    end
end

contract Settings
    @length(1, 16)
    host: string

    @range(1, 65535)
    @integer
    port: number
end

enum State
    Idle = "idle"
    Busy = "busy"
end

local function describe(state: State): string
    return match state
        case Idle then "nothing to do"
        case Busy then "working"
    end
end

local received: any = { host = "localhost", port = 80 }
match received
    case settings: Settings then
        print(settings.host)
    case text: string when #text > 0 then
        print(text)
    case _ then
        print("invalid")
end

print(new Person():shout(), describe(State.Idle))
```

- In interfaces `method` members are called with `:`, `function` members with `.`. Do not write `self` in the signature.
- A class has to declare every field of its interfaces. After 0.5.25 one typed `T?` may be left out, as it may in a table.
- A contract rejects additional fields, and `is` or `match` checks its rules at runtime. Classes cannot implement it. Rules: `@range @integer @length @nonEmpty @pattern`.
- Enum members without values count from 0. Where the enum type is expected, `Idle` stands for `State.Idle`.
- An enum maps names to values only. For the other direction, fill a table with `pairs`, which yields each member once.
- A match arm is `case pattern then`, ends at the next `case`, and the whole match has one `end`.

## 8. Generics and utility types

```nebra
interface Named
    name: string
end

class Box<T>
    value: T

    constructor(value: T)
        self.value = value
    end
end

local function map<T, U>(items: T[], transform: (T) -> U): U[]
    local result: U[] = {}
    for _, item in ipairs(items) do
        table.insert(result, transform(item))
    end
    return result
end

local function nameOf<T implements Named>(item: T): string
    return item.name
end

local box: Box<number> = new Box(1)
local labels = map({ 1, 2 }, function(item) return tostring(item) end)
local changes: Partial<Named> = {}
print(box.value, labels[1], changes.name)
```

- Bounds: `extends` names a class, `implements` interfaces.
- Name a generic class with arguments (`Box<number>`) in annotations. `new Box(1)` infers them. Explicit type arguments on `new` or a call are not part of the grammar.
- Utility types: `Partial<T> Required<T> Pick<T, K> Omit<T, K>`, plus `keyof T` and `T[K]`. Conditional and mapped types do not exist, and there are no type aliases: use an interface.

## 9. Modules

| Form | Meaning |
|---|---|
| `import { A, B as C } from "./path"` | named |
| `import * as util from "./util"` | namespace |
| `import Thing from "./thing"` | default form |
| `import "./setup"`, `import "models/*.neb"` | side effects |
| `import type { A } from "./a"` | types only, cycles allowed |
| `export local function`, `export local`, `export class`, `export enum`, `export interface`, `export contract`, `export extend` | exports |
| `export { A } from "./a"` | re-export |

- Paths have no extension and are resolved against the importing file, then the source root.
- Runtime imports must not form a cycle.
- A function declared without `local` is a runtime global, up to 0.5.24 also with `export` (verified). Same names in two modules overwrite each other silently, so write `export local function` unless the project requires a later version. A plain global function is not visible to other files without a declaration.

## 10. Async

```nebra
async function load(id: number): string
    return "item " .. tostring(id)
end

async function main(): nil
    local item = await load(1)
    print(item)
end

main()
```

`await` works only in `async` functions, on an async function or one taking a callback as its last parameter. There is no promise object. On 5.1 `await` cannot be used inside `try`, nor `defer` inside async functions.

## 11. Declaration files

A `.d.neb` file describes Lua that already exists and emits nothing. The bodies are left out.

```text
declare VERSION: string
declare function spawn(name: string, x: number?): Entity

declare class Entity
    id: number
    constructor(name: string)
    function destroy(): nil
    static function all(): Entity[]
end

declare interface EngineLib
    debug: boolean
    function log(message: string): nil
end
declare Engine: EngineLib

declare module "vector"
    function add(a: number, b: number): number
end
```

List files or directories with global declarations under `globals` in `nebra.toml`. `declare module "name"` types `import ... from "name"`. For a table of functions used as a global, declare an interface and a value of it, as with `Engine`. `declare interface MathLib` adds to the existing interface of that name. If the host creates objects by calling the class, annotate it with `@overrideCtor("$class($args)")`; the source still says `new`.

Versions after 0.5.25 also understand:

- Values of declared enums: `Monday = 1` or a bare `Tuesday` instead of `Monday: number`.
- `import type { Item } from "other"` and `export { Item } from "other"` inside a `declare module`, and `local class`, `local interface` or `local enum` for a type the module uses but does not export.
- `export declare class|function|name` in a declaration file beside a Lua file of the same name, for what can be imported from it.
- `extend string ... end` inside a `declare module`.

They are stricter as well: syntax errors and code in a declaration file are reported, importing a name the declared module lacks is an error, and the name of a `declare module` is not a variable. Up to 0.5.25 a syntax error in a declaration file silently drops what follows it, so check that the declared names are known.

A build writes the exports of the project to `<output>/<name>.d.neb` unless `generate_declarations = false`. Up to 0.5.25 this file is incomplete: modules are not named after the package, and types of other modules, re-exports, enum values and inferred types are missing or wrong. Ship the sources of a library or write its declarations by hand there. Never write `@compiled` yourself; only the generator uses it.

## 12. Operators

| Operator | Note |
|---|---|
| `+` | concatenates when a side is typed `string`: `"10" + 5` is `"105"`, not 15 as in Lua. Between `any` values it stays Lua's addition |
| `..` | concatenates, but builds a range between two numbers |
| `x++ ++x x~~ ~~x` | increment and decrement; `~~` is not a double bitwise not |
| `&& \|\| ! !=` | same as `and or not ~=` |
| `& \| ~ << >>` | an error on 5.1; `bit` library calls on LuaJIT |
| `//` | works on every target |
| `typeof x`, `x instanceof C` | runtime checks |
| `` `text {expression}` `` | interpolation; escape braces as `\{ \}` |

There is no `+=` and no ternary. Use `match`, `??`, or `condition and a or b` when `a` is never falsy.

## 13. nebra.toml

| Key | Default | Note |
|---|---|---|
| `target` | `"5.4"` | `5.1 5.2 5.3 5.4 jit` |
| `source`, `output` | `src`, `out` | output is cleaned by builds |
| `entry` | none | relative to `source` (verified) |
| `preset` | `relaxed` | `strict` sets `strict_nil`, `immutable_default`, `exhaustive_match = "explicit"` and, enforced after 0.5.24, `allow_any = false`. Up to 0.5.24 it wins over `[rules]`; later `[rules]` wins |
| `globals` | `[]` | `.d.neb` files or directories |
| `annotations` | `[]` | annotation files or directories |
| `generate_declarations` | `true` | |
| `source_maps`, `minify`, `types_only` | `false` | |
| `[code] index_base` | `0` | set 1 for Lua semantics |
| `[code] import_statement`, `import_extension`, `import_path` | `require(%s)`, empty, `relative` | host loaders |
| `[rules] allow_any` | `true` | `false` has no effect up to 0.5.24 |
| `[rules] strict_nil`, `immutable_default`, `deep_freeze` | `false` | |
| `[rules] exhaustive_match` | `none` | `relaxed`, `explicit` |
| `[stdlib] disabled` | `[]` | such as `["io", "string.dump"]` |
| `[reflection] mode` | `all` | `none` removes metadata from the output |
| `extends` | `[]` | base files; own values win, lists are joined. After 0.5.25 own values win even when equal to the default, and a missing base file is an error |
| `[assets]` | none | `"src/legacy.lua" = "legacy.lua"` copies files. After 0.5.25 a missing one fails the build and `"legal/"` puts the file into that directory |
| `[dependencies]`, `[dev_dependencies]`, `[peer_dependencies]` | none | written with underscores |

Top-level keys must stand before the first `[section]`, as in any TOML file. Versions after 0.5.25 warn about keys they do not know and refuse invalid values; earlier ones ignore both silently, so check the spelling.

## 14. CLI and tests

| Command | Use |
|---|---|
| `nebra build` | compile the project, exit 1 on errors |
| `nebra build <files>` | compile only these files. After 0.5.25 with the settings of their project and with their imports; up to 0.5.25 with the defaults (`index_base = 0`, output `out/`) unless `nebra.toml` is named as well, and missing files exit 0 |
| `nebra run [file] [-- args]` | compile and run in embedded Lua 5.4, a named file by the same rules; arguments arrive as the global `arg: string[]` |
| `nebra test [filter]` | run `*_test.neb` and everything in `tests/`; the filter is a part of `group > name` |
| `nebra add <spec>`, `nebra install` | dependencies, such as `@nebra-lang/nanos-world` |
| `nebra install --frozen` | CI: installs what `nebra.lock` pins; versions after 0.5.25 fail when it is missing or out of date |
| `nebra pm update [name...]` | newest commits the specifiers allow; versions after 0.5.25 otherwise keep the locked ones |
| `nebra migrate --dry-run` | converts old Lux projects, not Lua |
| `nebra check` | looks for a newer release; it is not a type check |
| `nebra <command> --help` | arguments and flags of a command, in versions after 0.5.25; older ones run the command |

```nebra
import { describe, test, expect } from "nebra:test"

describe("math", function()
    test("adds", function()
        expect(1 + 1):toBe(2)
        expect({ 1, 2 }):toEqual({ 1, 2 })
        expect(function() error("boom") end):toThrow("boom")
    end)
end)
```

Version ranges in specifiers (`^1`, `~1.2`, `>=1.2 <2`, `1.x`) match tags named `vX.Y.Z`; up to 0.5.25 only `^` and `~` with all three numbers work. A dependency is never compiled with the project: it must ship its built `.lua` files, and versions after 0.5.25 warn when they are missing.

Matchers: `toBe toEqual toBeNear toBeTruthy toBeFalsy toBeNil toBeDefined toContain toMatch toHaveLength toThrow toNotBe toNotEqual toNotContain`.

In versions after 0.5.25:

- `arg` is declared and empty without arguments. A project that declares `arg` itself has to drop that declaration. In 0.5.25 and before it has to be declared with `declare arg: string[]` and is nil without arguments.
- A test imports project modules by the names the project uses, such as `from "calc"` for `src/calc.neb`. Up to 0.5.25 only `from "../src/calc"` works from `tests/`.
- `nebra test` exits with 1 when no test matches the filter, and fails a test that calls `os.exit`. An error outside of a test fails its file only.
- `toThrow(message)` looks into error objects, `toEqual` accepts tables that contain themselves, `toBeNear` fails for nan.
- A failing library function raises an error with its position, which `pcall` catches any number of times. Up to 0.5.25 the second caught error ends the process.
- `json`, `fs`, `http`, `console` and `project` pass UTF-8 text through, `fs` and `http` binary strings too. Up to 0.5.25 every byte beyond ASCII becomes `?`.

Up to 0.5.25 run every command in the directory of `nebra.toml`; later versions find it from any directory below.

The globals `json`, `fs`, `http`, `console` and `project` exist only under `nebra run`, `nebra test` and `nebra compile`. Do not use them in code for a game host or a plain Lua interpreter.

## 15. Hosts, sides, annotations

Type packages exist for nanos world (`@nebra-lang/nanos-world`), LÖVE (`@nebra-lang/love2d`) and Garry's Mod (`@nebra-lang/gmod`). Install them before writing declarations by hand.

nanos world needs `import_statement = 'Package.Require(%s)'` and `import_extension = ".lua"`.

`[sides]` maps globs to `client`, `server` and `shared`. A shared file may only use shared symbols and modules. `import type` is allowed across sides. Mark declarations with `@side(server)`.

Annotations such as `@name(args)` rewrite code at compile time. A custom one is a file `annotations/name.neb` exporting `annotation` (targets and params) and `apply(target, args)`. `apply` returns the target, a list that takes its place, or `{}` to remove it; returning nothing is an error. Arguments are literals and tables of literals, never names. Annotation files are always 1-based and run on Lua 5.4 inside of the compiler. After 0.5.25 they are type-checked and know neither the `globals` of the project nor its packages. Prefer a function when it does the job.

`@overrideIs("template")` on a `declare class` gives `is` and `instanceof` a test of the host; after 0.5.25 it also works on a `declare interface`, for that interface alone.

## 16. Diagnostics and fixes

| Code | Cause | Fix |
|---|---|---|
| E0002 near a name | reserved word used as a name | rename it |
| E1001 | name declared twice in a scope, or a built-in redeclared | rename, or assign to the first |
| E1002 | undeclared name or global | import it, or declare it in a `.d.neb` |
| E1009 | bitwise operator on 5.1 | arithmetic, a library, or another target |
| E2001 | type mismatch, often `T \| nil` | narrow through a local, correct the annotation |
| E2001 mentioning `number[]` | `..` between two numbers built a range | `tostring` or interpolation |
| E2002 | dynamic key on a struct | annotate a map |
| E2004 | too few arguments | mark the parameter `T?` or give a default |
| E2006 | possibly nil under `strict_nil` | narrow, `?.`, `??` |
| E2007 | match misses cases | handle each variant |
| E2009 | assignment to an immutable local | `local mut` |
| E2011 | unknown method, often `s:upper()` | `string.upper(s)` |
| E4029, E402E | `.` used for an instance method | `:` |
| E403A | used before its definition has run | move it below |
| E403B | field never initialized | default, constructor assignment or `T?` |
| E403D | field not declared on the type | declare it, or use a map |
| E4060 | member clashes with an inherited one of another kind, or is private there | rename it |
| E4061 | subclass declares an inherited field with another type | drop the declaration, or widen the base |
| E4062 | interface `function` implemented by an instance method | write `method` in the interface |
| E4063 | instance member read on the class itself | use an instance, or make it `static` |
| E4064 | `:` on an interface `function`, which gets no `self` | `.`, or declare it as `method` |
| E4065 | two imported modules extend the type with the same name | import only one of them |
| W4067 | `__gc` method on Lua 5.1 or LuaJIT, which never call it | a method the program calls itself |
| E5008 | annotation argument is a name or a calculation | write a literal |
| E500B, E500C | an annotation raised an error, or returned no valid node | the message names the line or the field |
| E6002, E6003 | symbol or module of another side | move the code, or `import type` |

One syntax error can cause several follow-up errors. Fix the one naming the actual token first and rebuild.

## 17. Not valid Nebra

| Written | Use |
|---|---|
| `Name(...)` or `Name.new(...)` to create an instance | `new Name(...)` |
| `function f(a?: number)` | `function f(a: number?)` |
| `type Alias = ...` | `interface` |
| `x += 1` | `x++` or `x = x + 1` |
| `cond ? a : b` | `match` or `if` |
| `(x) => x` | `function(x) return x end` |
| `const x`, `let x` | `local x`, `local mut x` |
| `export { a, b }` without `from` | `export` on the declaration; the list form is a syntax error and can crash the 0.5.24 compiler |
| `throw value` | `error(value)` |
| `private`, `public`, `readonly` | `local` for private, no modifier, a getter |
| `this`, `null` | `self`, `nil` |
