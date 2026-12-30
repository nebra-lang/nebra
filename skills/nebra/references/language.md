# Nebra language reference for agents

Nebra 0.5.24 and the version after 0.5.25. Every `nebra` block in this file compiles on its own with `index_base = 1`; after 0.5.24 the two that use `any` also need `allow_any = true` when the strict preset is on. Statements marked "verified" were specifically tested against the compiler where they differ from the official documentation.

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

They are allowed as member names after `.` or `:`, as table keys and as names of methods: `t.new()`, `{ class = 1 }`. After 0.5.25 also as class fields with a type or value and as enum members, except for `as`, `is` and `instanceof`, and in `import { match as other }`. No field or method of a class can be called `new`.

Contextual, usable as names: `contract from get method operator sealed set`, after 0.5.25 also `meta`.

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

- There is one number type. `integer` is no type. `table` takes any table after 0.5.25; up to then lists do not fit it, so use `any`, a map, an array or a struct.
- A local without annotation takes its type from its value. After 0.5.25 `local x = nil` takes anything, unless `allow_any = false`. Up to then it has type `nil` and accepts nothing else, so write `local x: Thing? = nil`.
- An empty table without annotation is a `table`, which takes list elements and any keys. Up to 0.5.25 it is an `any[]` and `t.name` or `t["name"]` on it can be an error. Annotate it either way.
- Extra fields fit structs and interfaces, but reading a field the type does not declare is an error. After 0.5.25 a table with an `__index` field and one given to `setmetatable` are open: any field of them is `any`.
- `{ meta __call: (any, number) -> string }` types what a table has through its metatable. After 0.5.25 such a table can be called, and `meta __index`, `__newindex` and the operators (`__add`, `__len`, `__eq`, ...) check their operands. The first parameter is the table itself.
- `value as T` asserts without a check. `value is T` tests at runtime and narrows.
- `local mut` is always accepted. It is required for reassignment under `immutable_default`. Table fields stay assignable unless `deep_freeze` is on. After 0.5.25 that covers loop variables (`local mut target = player` to change the object) and imported names, unless the module exports them as `local mut`.
- `<const>` and `<close>` locals cannot be reassigned in any project. Versions after 0.5.25 also check callbacks and other nested expressions, and under `immutable_default` loop variables and imports: copy them into a `local mut`. There an exported `<const>` cannot be assigned by importers either (`MAX = 6`, `limits.MAX = 6`). Parameters stay mutable.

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
| `if x ~= nil then` | a variable that changes, inside a function that is called later |
| `if x == nil then return end`, `if not x then return end` | one of two values a call returned, by testing the other |
| `if x is T`, type predicates, `match` type patterns | |
| a branch ending in `error(...)` | |

After 0.5.25 these narrow as well: `x = x ?? value` and `x = x or value`, `assert(x)`, `guard x ~= nil else ...`, fields as in `if self.field ~= nil`, getters, entries as in `if names[i] ~= nil`, `type(x) == "string"`, comparing with a literal (`mode == "on"`) and fields that tell the members of a union apart (`shape.kind == "circle"`). So do predicates of function values (`local isText = function(x: any): x is string ... end`), and in `a is number and 1 or #a` the last part knows that `a` is no number. What a test told lasts until the function assigns the variable; a call in between that changes it is not noticed, so test again after such a call. A loop that assigns the variable keeps what was known in front of it if every value it assigns fits.

Up to 0.5.25 copy a field to a local and test the local, and after `guard` or `assert` use `x!` or an `if`.

`a?.b` reads a field of a nullable value, `f?()` calls a nullable function, `a ?? b` replaces only nil, `x!` asserts non-nil without a runtime check.

`flag and text` is `false | string` and `flag or text` is `true | string` after 0.5.25, so `if` or a further `or` leaves the `string`. Up to then both keep the whole `boolean`: write `if flag then` or `flag and text or ""`.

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

- Passing too few arguments is an error, and so are extra ones, unless the last parameter is `any`, has no type or is `...`. A function without parameters takes none. After 0.5.25 `...: number` gives `...` that type in the body as well, so `{ ... }` is a `number[]`, and parameters without a type may be left out (not with `allow_any = false`). A default value may only read the parameters in front of it.
- A call as the last argument or list entry gives all of its values: `f(pair())`, `{ pair() }`. In parentheses or before others it gives the first.
- Callback parameters are typed by the expected function type, so leave them unannotated.
- Up to 0.5.25 every declared return value must be written: `return true, nil` for `(boolean, string?)`. Later versions let nullable ones at the end be left out. After 0.5.25 a returned call may not give more values than declared: `return (pair())`.
- Checking one returned value does not narrow another. Return `(Result?, string?)` with the related values in one struct.
- After 0.5.25 a tuple or `...T` as the type of a variable, parameter, field or element is E2052: only functions have several results. `(A, B)?` as a result means `(A?, B?)`, `(A, nil) | (nil, B)` too.
- After 0.5.25 a function, getter, extension member or default method without a return type has the type of what its body returns, with `nil` under `strict_nil` when the body can end without a value. A `match` expression without an arm for every value gets `nil` in its type then as well.
- `string.match` captures are `string?`, and `tonumber` accepts them.
- Functions may be overloaded by parameter types, not by return type alone. After 0.5.25 types that are the same at runtime, such as two function or struct types, are E4078, and literal types and enums are told apart by value also for arguments typed `any`. Of several overloads with `...` the one with more fitting parameters in front of it is taken. A call that an `any` argument leaves open has the type covering the results of all overloads, or `any`. Lua code calls the plain name, never `name__number`. After 0.5.25 overloads may differ only in the type of `...`.
- A function returning `never` must not reach its end.
- Top-level functions and classes are hoisted, but code that runs while the file loads must come after the definitions it reaches. After 0.5.25 this also holds for enums, imports and the definitions of blocks and functions, and types can be declared in blocks.
- A local is known from the statement after its declaration on. Functions written above it cannot use it.
- After 0.5.25, `function name()` assigns `name` if that is a local or parameter, as in Lua. Up to 0.5.25 it is E1001.
- A function in a table called with `:` needs a written `self` parameter: `function bump(self: any, by: number)`.
- A field of a class or interface holding a function is no method: call it with `.`, or with `:` only when its first parameter takes the object. Versions after 0.5.25 warn otherwise (E402C); up to then `button:onClick()` can crash the compiler.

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
- `callback?(x)` as a statement, `defer callback?()` and `defer super:close()` need a version after 0.5.25. Before, use `if callback ~= nil then callback(x) end` and a `defer do ... end` block.
- `break`, `continue` and `goto` cannot leave a `try` block. `finally` cannot return.
- `guard condition` returns when the condition is falsy. `guard condition else value` returns the value. Up to 0.5.25 an `else` after a `guard` ending an `if` branch is always taken for the one of the guard, silently; write `do guard condition end` there. Later versions do so only on the same line.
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
- `super(...)` must be the first statement of a derived constructor. `super:method(...)` calls the base version. `super` is no value, so accessors and fields are read through `self`, and a static function calls `Base.f()`. There is no `self` in the arguments of `super(...)` or in the defaults of constructor parameters.
- One name per class stands for one kind of member, private and inherited ones included; after 0.5.25 anything else is an error. A method the base constructor calls is the overridden one, and runs before the fields of the subclass are set.
- `override` is required to avoid a warning, and an error if the base has no method of that name. Up to 0.5.24 the types are not compared (verified): other parameter types add an overload next to the base method, and another return type breaks callers at runtime. Later versions report both, and `async` on only one of the two. They also compare the type of a getter, setter or operator that replaces an inherited one, with or without `override` (`E404E`). If a subclass needs another signature, use another method name or composition.
- After 0.5.25 an overload a subclass adds to an inherited method does not change the calls that mean the inherited one. A receiver typed as the subclass picks by the argument types. One typed as the base class, an interface, a union or `any`, and Lua code, call the plain name, which tries the only method of the base class first, then what the interfaces promise, then the rest. Up to 0.5.25 the best fit for the runtime value ran, also with a result of another type. If an overload tried before the one an interface needs returns something else, that is E4015: rename one of them.
- Constructors may be overloaded. `sealed class` cannot be extended. `local constructor` allows creation only inside the class; after 0.5.25 `super(...)` cannot reach it either.
- Under `strict_nil` every non-nullable field needs a default or an assignment on each constructor path.
- Declare metamethods with `operator`: `+ - * / // % ^ .. == < <= # & | ~ << >> [] []= ()`. Unary `-` and `~` take no parameter. Only `__tostring`, `__close`, `__gc`, `__pairs` and `__call` are written as methods. An operator belongs to its left operand, takes no `override`, and `>`, `>=` and `~=` follow from `<`, `<=` and `==`.
- After 0.5.25 operators work on every target where the class of the operands is known. On `any`, Lua decides: 5.1 and LuaJIT ignore `#` and `__pairs` there, nothing before 5.3 has `//` and bitwise metamethods, `==` with a value that is no table is always false, and a number given to `operator []` is shifted by `index_base`. `__gc` never runs on 5.1 and LuaJIT.
- After 0.5.25 operators also work on `V?` (with `strict_nil` after a nil check, except `==`), on a union whose types all have the operator, and in `match` arms; `x++` works where `operator +` takes a number, but not on literal types, enums and type parameters (E2001). Elements behind an `operator []` of an extension need an `operator []=` to be assigned or stepped (E2024 without one).
- Known bug up to 0.5.24, fixed in later versions (verified): `is`, `instanceof` and `match` type patterns return false for instances of a class that declares, or inherits from a class that declares, a getter or setter. Use a method such as `isSquare()` where the type is tested.
- A class and its methods cannot be replaced from outside. Use `extend` to add methods, getters or operators, and `export extend` to share them. After 0.5.25 `extend` may also name `string?`, `any[]`, `Box<any>` or `any`, and several modules may declare extensions of the same name.
- After 0.5.25 an extension applies to every value that fits the type it names: `{ x: number }` to tables and objects with more fields, `(number) -> number` whatever the parameter is called, `"left" | "right"` to those literals, `table` to every table. The most specific one wins, whatever the order of files and imports: `Dog | Cat` before their base class `Animal`, `Bag<any>` before the base class of `Bag`. On a map with string keys `map.name` always reads the key, so extend such a map with methods, not getters (`E4098`).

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
- Enum members without values count from 0. A value is a constant or an operation on constants, such as `1 << 3`; after 0.5.25 anything else is E4050. Where the enum type is expected, `Idle` stands for `State.Idle`, after 0.5.25 also as the operand of an operator that takes the enum (`board[Up]`) and as an argument of overloads of which one takes an enum with that member.
- The name of a class or enum is not a value of its type: after 0.5.25 `take(Animal)` for `animal: Animal` and `paint(Color)` for `color: Color` are E2001. Type a parameter that takes the class itself `any` or `table`. In versions after 0.5.25 a value without a declared type keeps knowing that it holds a class: with `local Kind = Animal` or `local kinds = { animal = Animal }`, `Kind.create()`, `new Kind()` and `kinds.animal.create()` work, while `take(Kind)` is E2001 and `Kind.name` E4063. A generated `.d.neb` writes `table` for such an export; import the class itself for `new`.
- Interfaces, contracts and type parameters have no value at runtime; after 0.5.25 using their name as one is E4069. `reflect.Of(Shape)` and names of a `declare interface` are fine.
- An enum cannot be changed: after 0.5.25 `Color.Red = 5`, `Color.New = 1` and `function Color.name()` are E406A.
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

- Bounds: `extends` names a class or another type, `implements` interfaces. After 0.5.25 they hold in every call, `new` and annotation (E4022), and in `<T implements A, U>` an unknown name `U` is a further type parameter. Up to then write `<U, T implements A>`.
- Inside a generic body its type parameter is one fixed type: only a `T` fits a `T`, also in calls, so `f(5)` for `f: (T) -> nil` is an error in versions after 0.5.25. Calls of other generic functions, of `new Box(value)` and recursive ones fill in a `T` of the body like any type. Up to 0.5.25 they are not inferred there ("expected 'T', but got 'T'"): annotate with `any` or cast.
- A bound may name the type parameter itself (`T implements Comparable<T>`) or one next to it or of the class (`K extends keyof T`), checked per call in versions after 0.5.25.
- Wildcards: `Box<?>` takes every box, `Box<? extends A>` one of `A` or below, `Box<? super A>` one of `A` or above. Up to 0.5.25 they are not checked.
- `value is Box<string>` compares the type arguments `new` recorded. An object created inside a generic function (`function wrap<T>(value: T): Box<T> return new Box(value) end`) has none, so it passes for any argument.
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

- After 0.5.25 namespace and default imports of a project's own modules are typed: unknown names and wrong arguments are errors. A class reached that way creates objects with `util.Thing.new(...)`; import it by name to use it as a type, with `new` or in `extends`. Up to 0.5.25 both forms are `any`.
- Paths have no extension and are resolved against the importing file, then the source root.
- Never name a module directly below the source root like a library of Lua (`math.neb`, `string.neb`, `utf8.neb`, on LuaJIT `bit.neb`): `require` returns the library. After 0.5.25 the import is E3005, before it builds and fails at runtime. `util/math.neb` is fine.
- A file either exports values or ends in a `return` of its own, which a default import receives. After 0.5.25 both together are E3007, before the exports are lost silently. `export interface` and `export contract` are fine beside a `return`.
- Runtime imports must not form a cycle. After 0.5.25 an import inside of a function or block works like one at the top of the file, with its names known there only; in a function it is loaded when the function runs and closes no cycle. Up to 0.5.25 such an import is untyped, missing modules go unnoticed and its path is written as it stands.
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

`await` works only in `async` functions, on an async function or one taking a callback as its last parameter, which is left out of the call. It gives all values the function returns or the callback receives. On 5.1 `await` cannot be used inside `try`, nor `defer` inside async functions.

- There is no promise object: a call without `await` starts the function and gives no value. In versions after 0.5.25 using that value is an error (`E2043`); up to 0.5.25 it compiles and is `nil` at runtime.
- To get the result in a plain function, pass a function after the arguments: `load(1, function(item: string): nil print(item) end)`. It stands behind the last parameter, so write `nil` for optional ones left out. This does not work for an async function taking `...`. After 0.5.25 anything else at this place is an error.
- A parameter holding an async function to await is typed with its callback: `task: (number, (string) -> nil) -> nil`, then `await task(1)`.
- Errors of an awaited function are raised at the `await`. Versions after 0.5.25 check the arguments of an awaited call and only take the first call of a callback; earlier ones do neither. Up to 0.5.25 do not end the arguments of an awaited call with a call giving several results: `await f((g()))`.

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

- Values of declared enums: `Monday = 1` or a bare `Tuesday` instead of `Monday: number`. Give the values wherever they are known: `match` cannot check members without one.
- `import type { Item } from "other"` and `export { Item } from "other"` inside a `declare module`, and `local class`, `local interface` or `local enum` for a type the module uses but does not export.
- `export declare class|function|name` in a declaration file beside a Lua file of the same name, for what can be imported from it.
- `extend string ... end` inside a `declare module`, for extensions of a module written in Nebra. Lua written by hand has to export the function as `__ext_PrimitiveString_shout`. Declare what it adds to `string` itself in `declare interface StringLib` instead.

They are stricter as well: syntax errors and code in a declaration file are reported, importing a name the declared module lacks is an error, and the name of a `declare module` is not a variable. Up to 0.5.25 a syntax error in a declaration file silently drops what follows it, so check that the declared names are known.

A build writes the exports of the project to `<output>/<name>.d.neb` unless `generate_declarations = false`. Up to 0.5.25 this file is incomplete: modules are not named after the package, and types of other modules, re-exports, enum values and inferred types are missing or wrong. Ship the sources of a library or write its declarations by hand there. Never write `@compiled` yourself; only the generator uses it.

## 12. Operators

| Operator | Note |
|---|---|
| `+` | concatenates when a side is typed `string`: `"10" + 5` is `"105"`, not 15 as in Lua. After 0.5.25 the other side takes any value, `nil` and booleans included, through `tostring`. Between `any` values it stays Lua's addition, after 0.5.25 also for `number \| string` without a string beside it (`E2051`; it was joined before) |
| `..` | concatenates, but builds a range between two numbers |
| `x++ ++x x~~ ~~x` | increment and decrement; `~~` is not a double bitwise not |
| `&& \|\| ! !=` | same as `and or not ~=` |
| `& \| ~ << >>` | an error on 5.1; `bit` library calls on LuaJIT |
| `//` | works on every target |
| `typeof x`, `x instanceof C` | runtime checks; up to 0.5.25 `typeof` names the declared type of a primitive or enum also when the value is `nil` |
| `` `text {expression}` `` | interpolation; escape braces as `\{ \}` |

There is no `+=` and no ternary. Use `match`, `??`, or `condition and a or b` when `a` is never falsy.

## 13. nebra.toml

| Key | Default | Note |
|---|---|---|
| `target` | `"5.4"` | `5.1 5.2 5.3 5.4 jit` |
| `source`, `output` | `src`, `out` | builds remove their earlier output |
| `entry` | none | relative to `source` (verified) |
| `preset` | `relaxed` | `strict` sets `strict_nil`, `immutable_default`, `exhaustive_match = "explicit"` and, enforced after 0.5.24, `allow_any = false`. Up to 0.5.24 it wins over `[rules]`; later `[rules]` wins |
| `globals` | `[]` | `.d.neb` files or directories |
| `annotations` | `[]` | annotation files or directories; after 0.5.25 no sources of the project, also below `source` |
| `generate_declarations` | `true` | |
| `source_maps`, `minify`, `types_only` | `false` | |
| `[code] index_base` | `0` | set 1 for Lua semantics |
| `[code] import_statement`, `import_extension`, `import_path` | `require(%s)`, empty, `root` | host loaders; `import_path = "package"` for a library of several modules, with `name` set to its installed name (versions up to 0.5.25: default `relative`, which breaks imports below the source root under plain `require`) |
| `[rules] allow_any` | `true` | `false` has no effect up to 0.5.24. After 0.5.25 it also covers parameters, class fields and results of functions |
| `[rules] strict_nil`, `immutable_default`, `deep_freeze` | `false` | |
| `[rules] exhaustive_match` | `none` | `relaxed`, `explicit` |
| `[stdlib] disabled` | `[]` | such as `["io", "string.dump"]` |
| `[reflection] mode` | `all` | `none` removes metadata from the output. `reflect.Of(A)` of a class declared in a function is `nil` up to 0.5.25 |
| `extends` | `[]` | base files; own values win, lists are joined. After 0.5.25 own values win even when equal to the default, and a missing base file is an error |
| `[assets]` | none | `"src/legacy.lua" = "legacy.lua"` copies files. After 0.5.25 a missing one fails the build and `"legal/"` puts the file into that directory |
| `[dependencies]`, `[dev_dependencies]`, `[peer_dependencies]` | none | written with underscores |

Top-level keys must stand before the first `[section]`, as in any TOML file. Versions after 0.5.25 warn about keys they do not know and refuse invalid values; earlier ones ignore both silently, so check the spelling.

## 14. CLI and tests

| Command | Use |
|---|---|
| `nebra build` | compile the project, exit 1 on errors |
| `nebra build <files>` | compile only these files. After 0.5.25 with the settings of their project and with their imports; up to 0.5.25 with the defaults (`index_base = 0`, output `out/`) unless `nebra.toml` is named as well, and missing files exit 0 |
| `nebra run [file] [-- args]` | compile and run in embedded Lua 5.4, a named file by the same rules; arguments arrive as the global `arg: string[]`. Versions after 0.5.25 need the `--` only when the first argument is a `.neb` or `.toml` name or `--help` |
| `nebra test [file] [filter]` | run `*_test.neb` and everything in `tests/`, or one file only; the filter is a part of `group > name` |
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
- An async test or hook fails when it has not finished at the end of the test, such as one that awaits something nobody completes. Up to 0.5.25 it passes.
- `toThrow(message)` looks into the field `message` and the text of an error and takes callable tables too, `toEqual` accepts tables that contain themselves, `toBeNear` fails for nan.
- A failing library function raises an error with its position, which `pcall` catches any number of times. Up to 0.5.25 the second caught error ends the process.
- After 0.5.25 `fs.basename`, `fs.dirname` and `fs.extname` ignore slashes at the end of a path: `fs.basename("a/b/")` is `"b"`, before `""`. `fs.move` needs an existing parent directory; `fs.copy` and `fs.writeFile` create it.
- `json`, `fs`, `http`, `console` and `project` pass UTF-8 text through, `fs` and `http` binary strings too. Up to 0.5.25 every byte beyond ASCII becomes `?`.
- `os.execute` and `close` of `io.popen` return the exit code on Linux and macOS as Lua does, and `io.popen` works there. Up to 0.5.25 `io.popen` is refused and `os.execute` returns the code times 256.
- `http` keeps no cookies between requests, a list in `query` repeats the parameter, and a table or function where a text belongs is an error. `timeout` limits the whole request, 60 seconds when omitted; after 0.5.25 `http.download` fails when nothing arrives for 60 seconds, before never.

Up to 0.5.25 run every command in the directory of `nebra.toml`; later versions find it from any directory below.

The globals `json`, `fs`, `http`, `console` and `project` exist only under `nebra run`, `nebra test` and `nebra compile`. Do not use them in code for a game host or a plain Lua interpreter.

## 15. Hosts, sides, annotations

Type packages exist for nanos world (`@nebra-lang/nanos-world`), LÖVE (`@nebra-lang/love2d`) and Garry's Mod (`@nebra-lang/gmod`). Install them before writing declarations by hand.

nanos world needs `import_statement = 'Package.Require(%s)'` and `import_extension = ".lua"`. After 0.5.25 `nebra run`, `nebra test` and `nebra compile` load modules with `require` in such a project; before, they failed at the first import, also of `nebra:test`.

`[sides]` maps globs to `client`, `server` and `shared`. A shared file may only use shared symbols and modules. `import type` is allowed across sides. Mark declarations with `@side(server)`. Overloads may have different sides; a call that only one of another side takes is E6002.

Annotations such as `@name(args)` rewrite code at compile time. A custom one is a file `annotations/name.neb` exporting `annotation` (targets and params) and `apply(target, args)`. `apply` returns the target, a list that takes its place, or `{}` to remove it; returning nothing is an error. Arguments are literals and tables of literals, never names. Annotation files are always 1-based and run on Lua 5.4 inside of the compiler. After 0.5.25 they are type-checked and know neither the `globals` of the project nor its packages. Prefer a function when it does the job.

`@overrideIs("template")` on a `declare class` gives `is` and `instanceof` a test of the host; after 0.5.25 it also works on a `declare interface`, for that interface alone.

## 16. Diagnostics and fixes

| Code | Cause | Fix |
|---|---|---|
| E0002 near a name | reserved word used as a name | rename it |
| E1001 | name declared twice in a scope, or a built-in redeclared | rename, or assign to the first |
| E1002 | undeclared name or global | import it, or declare it in a `.d.neb` |
| E1017 (warning) | a line starting with `(` calls what the line above ends with | end the line above with `;` |
| E1020 | `1LL` or `2i` on another target than `jit` | a plain number |
| E1021 | a default value reads its own or a later parameter | put that parameter in front |
| E1022 | `self` before `super(...)` created the object | a static function, or set the field after `super(...)` |
| E1009 | bitwise operator on 5.1 | arithmetic, a library, or another target |
| E2001 | type mismatch, often `T \| nil` | narrow through a local, correct the annotation |
| E2001 mentioning `number[]` | `..` between two numbers built a range | `tostring` or interpolation |
| E2002 | dynamic key on a struct, after 0.5.25 only with `allow_any = false` or a key that is no string; after 0.5.25 also `text[1]` on a string | annotate a map; `text:sub(1, 1)` |
| E2004 | too few or too many arguments | mark the parameter `T?` or give a default; remove the argument |
| E2006 | possibly nil under `strict_nil` | narrow, `?.`, `??` |
| E2007 | match misses cases | handle each variant |
| E2009 | assignment to an immutable local, loop variable, import or imported constant | `local mut`, for the last two as a copy |
| E200A | assignment through an immutable local under `deep_freeze` | hold the table in a `local mut` |
| E200E | a function with a return type can reach its end, or after 0.5.25 a `return` or `guard` without a value | return a value on every way, or add the missing `case` |
| E2012 | unknown field of a string or union, after 0.5.25 also of a list: `list.push`, `list.length` | `table.insert(list, value)`, `#list` |
| E2011 | unknown method, up to 0.5.25 also `s:upper()` | check the name; `string.upper(s)` |
| E2015 | nothing tells the type under `allow_any = false` | annotate |
| E2030 | warning: a comparison that is never true, such as a misspelled literal or a table and a number | correct the value, or widen the type |
| E2031 | `for x in list` over a list, table or enum | `ipairs(list)`, `pairs(table)` |
| E2033 | instance method called on the class, after 0.5.25 also as `Class:method()` | create an object first |
| E2040 | local read before it has a value under `strict_nil` | give it a value, or `T?` |
| E2043 | value of an async function used without `await` | `await` it, or pass a function taking the result |
| E2052 | a tuple or `...T` as the type of one value | the type of the one value, or a table |
| E3005 | the module has the name of a library of Lua, such as `math` | rename the file or move it into a directory |
| E3007 | values exported from a file that ends in `return` | drop one of the two |
| E4022 | type argument does not fit the bound | another type, or a wider bound |
| E4029, E402E | `.` used for an instance method | `:` |
| E403A | used before its definition has run | move it below |
| E403B | field never initialized, after 0.5.25 also a static one | default, for instance fields also a constructor assignment, or `T?` |
| E403D | field not declared on the type | declare it, assign it in the same file, or use a map |
| E4050 | value of an enum member is no constant | a number, a string or an operation on them |
| E4052 | member declared twice in an interface or struct type | remove one |
| E4060 | member clashes with an inherited one of another kind, or is private there | rename it |
| E4061 | subclass declares an inherited field with another type | drop the declaration, or widen the base |
| E40B5 (versions after 0.5.25) | an interface or contract declares a member with another type than the one it extends, or two extended or merged ones disagree | a type that fits both |
| E4062 | interface `function` implemented by an instance method | write `method` in the interface |
| E4063 | instance member, or one of an `extend` block, read on the class itself, also through a variable holding the class | use an instance, or make it `static` |
| E407A | static field assigned through an object (warning) | assign it through the class: `Counter.total = 1` |
| E407B (warning, versions after 0.5.25) | `function constructor()` in a class, a method `new` does not call | `constructor(...) ... end` without `function` |
| E4064 | `:` on an interface `function`, which gets no `self` | `.`, or declare it as `method` |
| E4065 | two imported modules extend the type with the same name | import only one of them |
| E4067 (warning) | `__gc` method on Lua 5.1 or LuaJIT, which never call it | a method the program calls itself |
| E4069 | name of an interface, contract or type parameter used as a value | a class or table, or `is` for a test |
| E4059, E4068 | more local variables, or variables of the code around it, than a function of Lua can hold | split the function, or keep the values in a table |
| E4090 | a call with more values than a function of Lua can hold | pass them in a table |
| E40B0 (versions after 0.5.25) | about 200 blocks, brackets and operators inside of each other, the most Lua reads; a `try` with a `return` takes four, each `..` one | move a part into a function, or store an intermediate value |
| E406A | assignment to an enum or a member of it | a table for values that change |
| E406B | interface extending a class, an enum or a contract | extend an interface |
| E406C | `declare type` with a name of your own; there are no type aliases | `declare interface`, or write the type out |
| E4078 | overloads whose parameter types are the same at runtime | different names, or one parameter with a union |
| E4079 | member named like the Lua function of an overload of the library class it extends | rename the member |
| E5003 | mistake in the `annotation` table of an annotation file, after 0.5.25 also an entry it does not have | only `targets` or `target` and `params`; a parameter has `type`, `default`, `required` |
| E5008 | annotation argument is a name or a calculation | write a literal |
| E500A, E4066 | annotation argument that is not declared, or given twice, after 0.5.25 also in rules such as `@range(5, min = 2)` | give each argument once, by place or name |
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
