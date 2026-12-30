---
name: nebra
description: Write, review, debug and configure Nebra code (.neb, .d.neb, nebra.toml), the typed superset of Lua that compiles to Lua, and migrate or port existing Lua code to Nebra. Use this skill whenever a task touches .neb files, a nebra.toml, the nebra or neb CLI, Nebra compiler errors such as error[E2001], type declarations for Lua libraries, or Nebra projects for nanos world, LÖVE, Garry's Mod or FiveM, and whenever the user wants to convert, port or type Lua code with Nebra, even if they only say "migrate this Lua". Nebra looks like Lua and TypeScript but differs from both in ways that compile silently and break at runtime, so read this before writing any.
---

# Nebra

Nebra adds types, classes, modules, pattern matching and async to Lua and compiles to plain Lua 5.1 to 5.4 or LuaJIT. Knowledge of Lua or TypeScript is not enough to write it correctly: several constructs look familiar and mean something else.

Verified against Nebra 0.5.24 and 0.6.0, the version after 0.5.25; the text names what differs between them. Run `nebra version` first. On another version, trust the compiler over this skill.

## Which file to read

| Task | Read |
|---|---|
| Write, review or fix Nebra code | `references/language.md` |
| Convert Lua, or mix Lua and Nebra | `references/lua-migration.md`, then `references/language.md` as needed |

## Workflow

1. Read `nebra.toml`, including every file in `extends` and the `preset`. The same source compiles to different behavior depending on `index_base`, `target` and `[rules]`.
2. Look at neighboring `.neb` files and the `.d.neb` files in `nebra_modules/` and `globals`. Use the declared host API instead of guessing names.
3. Write the code.
4. Run `nebra build`. Fix errors at their cause. `any` and `as` hide a mismatch without fixing it, so keep them for values that are really untyped.
5. Execute it with `nebra test` or `nebra run`. A successful build does not prove correct indexing.
6. For a target other than 5.4, also run the output with that interpreter, because `nebra run` always uses Lua 5.4. Up to 0.5.25, `unpack`, `loadstring`, `math.pow` and `bit` are `nil` there for every target; later versions add what the target has, except for `setfenv`, `getfenv`, `module`, `jit` and `ffi`.

`nebra build` clears the output directory. Up to 0.5.25 it deletes every file there that is not hidden, so never keep handwritten files in it. Later versions only delete what an earlier build wrote, which they record in `.nebra/` in the project root.

## The traps that compile silently

These produce no error, so check them deliberately.

1. **`index_base` defaults to 0.** Without `index_base = 1` under `[code]`, `list[1]` is the second element and `ipairs` yields 0-based indexes. `pairs`, `#`, `table.insert`, `table.remove`, `string.sub`, `select` and other library calls stay 1-based. A numeric key of a map shifts too.
2. **`..` between two numbers builds a range.** `1 .. 3` is `{1, 2, 3}`. Convert a side with `tostring`, or use interpolation: `` `{a}{b}` ``.
3. **`goto` is dropped on the 5.1 target up to 0.5.24.** The jump disappears from the output without a diagnostic. Later versions report E1012. Use loops and `continue`.
4. **`is`, `instanceof`, `typeof` and type patterns fail for classes with accessors up to 0.5.24.** Later versions are fixed. If a class or one of its bases declares a `get` or `set`, the checks return false even for its own instances and `typeof` gives `"table"`. Use a method instead of the accessor, or a `kind` field, when the type must be tested.
5. **`+` concatenates when a side is typed `string`.** `"10" + 5` is `"105"`, while Lua gives 15. Convert with `tonumber` first.
6. **`allow_any = false` is not enforced up to 0.5.24**, so `preset = "strict"` does not find leftover `any`. Later versions report `any` types (E2014) and locals inferred as `any` (E2015), after 0.5.25 also parameters and results of named functions and methods: annotate them, as in `local ok: boolean, message: string? = pcall(run)`. Where `any` is needed, set `allow_any = true` under `[rules]`, which wins over the preset.
7. **`export function` also creates a runtime global up to 0.5.24.** Two modules exporting the same function name overwrite each other, even for calls inside each module. Later versions keep it local. `export local function` is safe in every version. Classes are not affected.
8. **An `override` is not checked against the base signature up to 0.5.24.** Different parameter types add an overload and leave the base method reachable; a different return type fails at runtime. Later versions report E404D, E404E and E404F. Keep the parameter types and `async` equal and return a type that fits; only optional parameters may be added.
9. **Without `strict_nil`, nil fits any type** when assigned or passed. Turn it on for new code.

## Rules that prevent most compile errors

- Create instances with `new Name(...)`. Call instance methods with `:`, static ones with `.`.
- `s:upper()` works on strings after 0.5.25. Up to then it is an error on a value typed `string`: call `string.upper(s)`.
- Every parameter with a type but without `?` or a default value is required. One without a type may be left out after 0.5.25, unless `allow_any = false`.
- The optional marker belongs to the type: `name: string?`, not `name?: string`.
- `local t = { x = 1 }` has the field `x` and, after 0.5.25, those the file assigns to `t` by name (`t.y = 2`, `function t.f()`). Up to then it has exactly the field `x`. Annotate tables that grow by computed keys, such as `local t: { [string]: number } = {}`.
- Declare names once per scope. Versions up to 0.5.25 also refuse `local type = type` at the top level of a file.
- Declare a local above the functions that use it: nothing written before the declaration sees it. Up to 0.5.25 such a use compiled and read a nil global.
- Assigning a global needs a declaration. Prefer `export local` and `import`.
- Keywords such as `match`, `new`, `class`, `is`, `as` and `continue` cannot name variables. They work as members: `t.new`, `string.match(...)`. The full list is in `references/language.md`.
- Return every declared value: a function returning `(boolean, string?)` needs `return true, nil`. After 0.5.25 `return f()` may not pass on more values than declared either: write `return (f())` to keep the first.
- End a line with `;` when the next one starts with `(`. As in Lua, `(` continues the call or value above it.
- Up to 0.5.25 reassigning does not narrow: after `name = name ?? "x"` the type is still `string?`. Use a default parameter or a new local there.

## Preferred style

For new projects start with:

```toml
name = "my-project"
version = "0.1.0"
target = "5.4"
entry = "main.neb"
preset = "strict"

[code]
index_base = 1
```

`entry` is relative to `source`, so it is `main.neb` and not `src/main.neb`. In an existing project keep its `index_base`, since changing it alters every index expression.

- Annotate exported functions, class fields and empty tables. Let obvious locals be inferred.
- Use `local` unless a variable is reassigned, then `local mut`. The strict preset requires it.
- Model alternatives as enums or literal unions and handle them with `match`.
- Use an `interface` for behavior, an inline struct type for small option tables, and a `contract` to validate data from outside.
- Use `import type` for names needed only as types. It also breaks import cycles.
- Prefer `defer` or `try ... finally` to repeated cleanup, and `??` to `or` when `false` is a valid value.

## Reporting

State what you ran (`nebra build`, `nebra test`, the target interpreter) and its result. If the host environment is needed to run the code, say that only the build was checked.
