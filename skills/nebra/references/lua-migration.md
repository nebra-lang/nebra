# Migrating Lua to Nebra

Nebra keeps the syntax of Lua, but most files need changes after renaming `.lua` to `.neb`: some lines are errors, and some constructs change behavior without one. Everything here was tested with Nebra 0.5.24 and the version after 0.5.25.

`nebra migrate` is not for this. It converts old Lux projects.

## Contents

1. Procedure
2. Silent behavior changes
3. Constructs that fail to compile
4. Converting patterns
5. Mixing Lua and Nebra
6. Finishing

## 1. Procedure

Aim for the same behavior first and better code second. Mixing both makes a regression hard to locate.

1. **Record a baseline.** Run the existing tests, or write a small script that prints results of the public functions with the original interpreter. Keep the Lua files until the end.
2. **Create `nebra.toml` with Lua semantics:**

   ```toml
   name = "project"
   version = "0.1.0"
   target = "5.1"
   source = "src"
   output = "out"
   entry = "main.neb"
   globals = ["types"]

   [code]
   index_base = 1
   ```

   Set `target` to the version the host really runs, `jit` for LuaJIT. Leave the preset out for now; a small project can start with `strict` directly.
3. **Search for the silent changes** in section 2, before renaming.
4. **Declare host globals** in `types/*.d.neb`, or install a type package.
5. **Convert leaf modules first,** those that require no other project module. Then their users. Build after each file.
6. **Compare with the baseline** using the target interpreter on the output, not only `nebra run`.
7. **Improve:** exports, classes, precise types. Then turn on `strict_nil`, then `immutable_default`, one at a time with a build between.

## 2. Silent behavior changes

These compile. Search for each one.

| Lua | In Nebra | Search | Change |
|---|---|---|---|
| `t[1]` | second element, as `index_base` defaults to 0 | config | `index_base = 1` |
| `a .. b` with two numbers | a table holding a range | `..` with numeric operands | `tostring(a) .. b` |
| `"10" + 5` | `"105"`, a concatenation once a side is typed `string` | `+` on numeric strings | `(tonumber(text) ?? 0) + 5` |
| `function M.f()` | with `export function f` up to 0.5.24, also a global `f` shared by all modules | `export function` | `export local function` |
| subclass method with other parameters or results | up to 0.5.24 an overload, or a wrong type at runtime; an error later | `override` | equal signatures, another name, or composition |
| `goto` on target 5.1 | the jump is removed up to 0.5.24; an error later | `goto` | a loop, `continue` or a function |

- `"\."`, `"\-"` and other unknown escapes, which Lua 5.1 takes for the plain character, are errors. `\x41`, `\z` and `\u{41}` are escapes on every target, also on 5.1.
- Both `..` and `+` depend on the static types. Between untyped values they behave as in Lua, so adding annotations to working code can change its result. Check them again after typing.
- Arithmetic does not make its result a number the compiler knows when an operand has no type: `(x * 2) .. y` still concatenates after 0.5.25. Up to 0.5.25 `x * 2 .. y * 2` in a function without annotations builds a range.
- `a .. "," .. b` works. `"x" .. a .. b` with numbers `a` and `b` is an error up to 0.5.25, because `a .. b` became a range first; later versions join them.
- Do not migrate to `index_base = 0` as part of the conversion. Library functions stay 1-based, so `t[#t]` and `for i = 1, #t` would all need rewriting.

## 3. Constructs that fail to compile

| Lua | Problem | Nebra |
|---|---|---|
| `local match = ...`, also `new class is as type case export import module static super try continue` | reserved word or built-in | rename the variable; members such as `t.new` stay |
| `goto continue` with `::continue::` | `continue` is a keyword | the `continue` statement |
| `s:upper()`, `("%d"):format(x)` | no string methods on `string` up to 0.5.25 | `string.upper(s)`, `string.format("%d", x)` |
| `f(1)` for `function f(a, b)` | missing argument, up to 0.5.25 also where `b` has no type | `b: T?` or a default |
| `f(1)` for `function f()` | too many arguments; Lua drops them | remove the argument, or `function f(...)` |
| `function string.trim(s)`, `math.round = ...` | a library table has no such member (E4045) | a function of your own module, or declare the member, see below |
| `x = 1` beneath `local _ENV = t` | undeclared global | `_ENV.x = 1` |
| `return true` for `(boolean, string?)` | missing return value | `return true, nil` |
| `return nil, message` or `return key, value` | checking `key` does not narrow `value` | return `(Result?, string?)` with an interface `Result` |
| `text * 1`, `text - 0` | arithmetic on `string` | `tonumber(text)` |
| `counter = 5` | undeclared global | `local`, an export, or a declaration |
| `local x = 1` twice in one scope | redeclaration | rename or assign |
| `local x = nil`, later `x = 5` | the type is `nil` up to 0.5.25; untyped later | `local x: number? = nil` |
| `local x = 5`, later `x = "a"` | the type is `number` | `local x: number \| string = 5` |
| `local t = { a = 1 }`, later `t.b = 2` | field not declared, up to 0.5.25 or for a table a function returned | annotate, or build the table in one step |
| `local t = { top = 0 }`, later `t[1] = "a"` | cannot be indexed up to 0.5.25; elements are `any` later | keep the list in a field of its own |
| `{ { a = 1 }, { a = 2, b = 3 } }` | up to 0.5.25 the type of the first table; later `b` is optional | annotate the list |
| `t[key]` on a table with named fields | struct without dynamic keys, up to 0.5.25 | `{ [string]: T }` |
| `name = name or "x"`, then use | still nullable, up to 0.5.25 | default parameter, or a new local |
| `"text\z"` over several lines | not read up to 0.5.25 | concatenate, or `[[...]]` |
| `~~x` as double bitwise not | decrement operator | `~ ~x` |
| `& \| ~ << >>` on target 5.1 | not available | a library or arithmetic |

A plain `local function f(a, b)` is typed `any` throughout. That is fine for the first step.

Code that adds to a library table keeps working once a `.d.neb` file in `globals` declares what it adds. The interfaces are named `StringLib`, `TableLib`, `MathLib` and so on, as the message says:

```text
declare interface StringLib
    function trim(text: string): string
end
```

Replacing what the library has, such as `if not table.unpack then table.unpack = unpack end`, works as it is after 0.5.25. Up to then an assigned `unpack` or `table.unpack` was not read anywhere, and `local _ENV` could disappear.

## 4. Converting patterns

### Module table

```lua
local M = {}
M.limit = 10
function M.clamp(x) return math.min(x, M.limit) end
return M
```

becomes

```nebra
export local limit: number = 10

export local function clamp(x: number): number
    return math.min(x, limit)
end
```

Keep the `local`: up to 0.5.24 `export function clamp` would also create a global `clamp`, which another module can overwrite.

The output still returns a table with the same names, so Lua files can keep requiring it. An exported variable is copied into that table when the module loads. If others assign `M.limit`, or the module changes it later, such as a counter, export functions instead:

```nebra
local mut count: number = 0

export local function bump(): nil
    count = count + 1
end

export local function getCount(): number
    return count
end
```

As an intermediate step, `local M = {}` with `return M` compiles unchanged, up to 0.5.25 as `local M: any = {}`, and can be imported with `import * as M from "./m"`. An empty table gives no type checks, so replace it later.

### Metatable class

```lua
local Animal = {}
Animal.__index = Animal
function Animal.new(name)
    local self = setmetatable({}, Animal)
    self.name = name
    return self
end
function Animal:speak() return self.name end

local Dog = setmetatable({}, { __index = Animal })
Dog.__index = Dog
function Dog.new(name)
    local self = Animal.new(name)
    return setmetatable(self, Dog)
end
function Dog:speak() return Animal.speak(self) .. "!" end
```

becomes

```nebra
export class Animal
    name: string

    constructor(name: string)
        self.name = name
    end

    function speak(): string
        return self.name
    end
end

export class Dog extends Animal
    constructor(name: string)
        super(name)
    end

    override function speak(): string
        return super:speak() .. "!"
    end
end
```

The compiled class still offers `Animal.new(name)` to Lua callers. Convert callers in Nebra to `new Animal(name)`.

| In the metatable version | In the class |
|---|---|
| `Class.CONSTANT = 1` | `static CONSTANT: number = 1` |
| `Class.create = function(...)` | `static function create(...)` |
| fields set in `new` | declared fields, assigned in the constructor |
| `__add`, `__eq`, `__call`, ... | `operator +`, `operator ==`, `operator ()` |
| `__tostring` | `function __tostring(): string` |
| `__index` function for computed fields | `get name(): T`, which breaks `is` checks on the class up to 0.5.24 (see `language.md`, section 6), or `operator [](key: string): T` |
| methods added to a class from another file | `extend`, or move them into the class |

The Lua above compiles as it is, so the conversion can wait. Its members are not checked.

Keep the metatable version when code replaces methods at runtime or picks parents dynamically, since a Nebra class does not allow either.

### Other patterns

| Lua | Nebra |
|---|---|
| `local x = require("a.b")` | `import * as x from "a/b"`, or named imports |
| constants in a table | `enum`, if the values form a closed set |
| `if type(x) == "string"` | `if x is string` |
| `if kind == "a" ... elseif kind == "b"` | `match kind` |
| `x = x or default` on a parameter | default value, if `false` is not passed |
| `x ~= nil and x or default` | `x ?? default` |
| `obj and obj.a and obj.a.b` | `obj?.a?.b` |
| `local ok, err = pcall(...)` around a block | `try ... catch (err) ... end`; `pcall` also stays valid |
| cleanup before every `return` | `defer` |
| `string.format("%s: %s", a, b)` | `` `{a}: {b}` `` |
| callback chains | `async` and `await` |

A Lua default with `or` also replaces `false`; a Nebra default and `??` replace only nil. Check boolean parameters.

`require("a.b")` uses dots, an import path slashes, and the output passes the path on as written. If the host loader needs another form, set `import_statement`.

## 5. Mixing Lua and Nebra

Builds do not copy `.lua` files from `source`. To keep a Lua module during the migration, copy it as an asset and declare it:

```toml
globals = ["types"]

[assets]
"src/legacy.lua" = "legacy.lua"
```

```text
declare module "legacy"
    function add(a: number, b: number): number
end
```

Then use `import { add } from "legacy"`. The build does not check that the Lua file is in the output: without the `[assets]` entry it succeeds and `require` fails at runtime. Without a declaration, `local legacy = require("legacy")` works and is typed `any`.

When Lua calls Nebra, exported names are fields of the module's table, overloads are reachable under their plain name, and an async function takes a completion callback as its last argument.

If converting a file brings little, such as a vendored library, leave it as Lua and write only the declaration.

## 6. Finishing

- [ ] `index_base = 1` is set, and `target` matches the host.
- [ ] Every numeric `..`, every string arithmetic and every `goto` was checked, again after adding types.
- [ ] `nebra build` reports no errors, and the warnings were read.
- [ ] Results match the baseline on the target interpreter.
- [ ] Remaining `any` and `as` are listed or justified. The compiler does not report them.
- [ ] No Lua file is still loaded from the source directory without an `[assets]` entry.
