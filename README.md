<p align="center">
  <a href="https://nebra-lang.github.io">
    <img src="assets/banner.png" alt="Nebra" width="640" />
  </a>
</p>

<p align="center">
  <strong>A typed superset of Lua that transpiles to clean, portable Lua.</strong><br/>
  Classes, generics, pattern matching, async/await, modules, and a package manager - with zero runtime overhead on the Lua side.
</p>

<p align="center">
  <a href="https://github.com/nebra-lang/nebra/actions/workflows/release.yml"><img src="https://github.com/nebra-lang/nebra/actions/workflows/release.yml/badge.svg" alt="Release" /></a>
  <a href="https://github.com/nebra-lang/nebra/releases/latest"><img src="https://img.shields.io/github/v/release/nebra-lang/nebra?display_name=tag&sort=semver" alt="Latest release" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/nebra-lang/nebra" alt="License" /></a>
  <a href="https://github.com/nebra-lang/nebra/issues"><img src="https://img.shields.io/github/issues/nebra-lang/nebra" alt="Issues" /></a>
</p>

<p align="center">
  <a href="#why-nebra">Why Nebra</a> &bull;
  <a href="#install">Install</a> &bull;
  <a href="#coming-from-lux">From Lux</a> &bull;
  <a href="#cli">CLI</a> &bull;
  <a href="#package-manager">Packages</a> &bull;
  <a href="https://nebra-lang.github.io">Docs</a> &bull;
  <a href="examples/">Examples</a> &bull;
  <a href="#contributing">Contributing</a>
</p>

---

## Why Nebra?

Lua is small, fast and embeddable - but writing big programs in it hurts: no static types, no module discipline, no class story, no async story. Nebra fixes that **without leaving Lua**:

- Nebra extends the syntax of Lua and **types are optional**, so existing Lua moves over file by file with few changes.
- The output is **idiomatic Lua** for any target between 5.1 and 5.4 (plus LuaJIT). No runtime library shipped, no magic at run-time.
- A full set of modern features are **lowered at compile time**: classes, generics, interfaces, pattern matching, `async/await`, doc comments, decorators-via-annotations, an ES-style module system, a strict-nil mode, and an immutability mode.
- A complete **toolchain** ships in one binary: compiler, interactive REPL, test runner, native binary bundler, package manager, language server, docs generator.

```lua
import { sum, clamp } from "lua-math"

class Counter
    count: number = 0

    function bump(by: number = 1): number
        self.count = self.count + by
        return self.count
    end
end

function nextFrame(done: (frame: number) -> nil): nil
    done(1)
end

async function show(counter: Counter): nil
    local frame = await nextFrame()
    print(`frame {frame}: {counter.count}`)
end

local c = new Counter()
c:bump()
c:bump(5)
show(c)                       -- frame 1: 6
print(clamp(c.count, 0, 5))   -- 5
print(sum(1, 2, 3))           -- 6
```

Nebra compiles the above into clean Lua - no runtime library, no helpers you can't read.

---

## Install

### One-line install (recommended)

Detects your OS + architecture, pulls the latest release archive, extracts it, and wires `nebra` into your `PATH`. No admin rights required - everything lands under your user directory.

**Linux / macOS (bash / zsh):**

```bash
curl -fsSL https://raw.githubusercontent.com/nebra-lang/nebra/master/scripts/install.sh | bash
```

**Linux / macOS (fish - e.g. CachyOS):**

```fish
curl -fsSL https://raw.githubusercontent.com/nebra-lang/nebra/master/scripts/install.fish | fish
```

**Windows (PowerShell 5.1+):**

```powershell
irm https://raw.githubusercontent.com/nebra-lang/nebra/master/scripts/install.ps1 | iex
```

Open a new shell after the script finishes and `nebra version` should resolve. Pin a specific tag with `| NEBRA_VERSION=v0.2.0 bash` (or `fish`) at the end of the line, or with `$env:NEBRA_VERSION = "v0.2.0"` before it in PowerShell. The [installation guide](https://nebra-lang.github.io/docs/getting-started/installation) has more, such as how to uninstall.

### Manual install

If you prefer to handle PATH yourself, grab the archive for your platform from the [latest release](https://github.com/nebra-lang/nebra/releases/latest):

| Platform        | Archive                                |
|-----------------|----------------------------------------|
| Linux x64       | `nebra-linux-x64.tar.gz`                 |
| Linux arm64     | `nebra-linux-arm64.tar.gz`               |
| macOS arm64     | `nebra-osx-arm64.tar.gz` (Apple Silicon) |
| Windows x64     | `nebra-win-x64.zip`                      |
| Windows arm64   | `nebra-win-arm64.zip`                    |

Each archive contains a single self-contained `nebra` (or `nebra.exe`) binary - **no .NET runtime, no Lua runtime required on the target machine**. The Lua 5.4 interpreter (via KeraLua), the Nebra compiler, and all stdlib type declarations are embedded.

Extract somewhere on your `PATH`:

```bash
# Linux / macOS
tar xzf nebra-linux-x64.tar.gz ./nebra
sudo mv nebra /usr/local/bin/
nebra version
```

### From source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/nebra-lang/nebra.git
cd nebra
dotnet build Nebra.sln
./compiler/bin/Debug/net10.0/nebra version
```

### Editor support

The [**Nebra VS Code extension**](https://marketplace.visualstudio.com/items?itemName=DasDarki.nebra) is on the Marketplace. Install it from inside VS Code (Quick Open `Ctrl+P` / `Cmd+P`):

```
ext install DasDarki.nebra
```

Or via the CLI:

```bash
code --install-extension DasDarki.nebra
```

Prefer to build from source? The extension lives in [`vscode-nebra/`](vscode-nebra/):

```bash
cd vscode-nebra
npm install && npm run package
code --install-extension nebra-*.vsix
```

The extension launches the bundled `nebra lps` language server - you get hover, go-to-definition, completion, rename, find-references, semantic highlighting, code actions ("Implement interface", "Auto-import"), and signature help out of the box.

---

## Coming from Lux

Nebra was called Lux until the name collided with [lumen-oss/lux](https://github.com/lumen-oss/lux),
a Lua package manager that uses the same `lux.toml` and `lux.lock` file names. Existing projects
convert with one command:

```bash
nebra migrate --dry-run   # report what would change, write nothing
nebra migrate             # rename files and rewrite the matching tokens
```

It renames `*.lux` to `*.neb`, `lux.toml` to `nebra.toml`, `lux.lock` to `nebra.lock`, and rewrites
a fixed set of names (`lux_modules`, `lux:test`, `LUX_HOME` and the other variables of the tool,
`__lux*`, CLI invocations in build scripts). In programs, file names are only replaced in strings and
comments, so your own identifiers survive untouched. A copy of the project is written to
`.nebra-migrate-backup/` first.

`lux_modules/` is deliberately left alone because its contents are fetched, not authored. Delete it
and run `nebra install` afterwards.

---

## CLI

| Command                  | Description                                              |
|--------------------------|----------------------------------------------------------|
| `nebra init`               | Scaffold a new project in the current directory          |
| `nebra create <spec>`      | Scaffold from a git template (e.g. `gh:owner/template`)  |
| `nebra build [files...]`   | Compile the project (or specific files) to Lua           |
| `nebra watch`              | Recompile `src/**/*.neb` on every change (debounced)     |
| `nebra run [files...] [args]` | Compile and execute via embedded Lua 5.4              |
| `nebra test [filter]`      | Discover and run unit tests (`*_test.neb`, `tests/`)     |
| `nebra repl`               | Interactive REPL with persistent runtime state           |
| `nebra compile`            | Bundle the project into a standalone native binary       |
| `nebra docs [--out dir]`   | Generate documentation site (Markdown + HTML)            |
| `nebra install`            | Install dependencies into `nebra_modules/`                 |
| `nebra add <spec>`         | Add a runtime dependency (e.g. `github:owner/repo@v1`)   |
| `nebra remove <name>`      | Remove a declared dependency                             |
| `nebra pm <command>`       | `prune` the cache, `update` dependencies, `refresh-registry` |
| `nebra lps`                | Start the LSP language server over stdio                 |
| `nebra migrate [dir]`      | Convert a project from the old `lux` toolchain to Nebra   |
| `nebra use [path]`         | Forward every call to another build, until `nebra unuse` |
| `nebra check`, `nebra upgrade` | Look for a newer release, install it                 |
| `nebra version`            | Print the Nebra version                                  |
| `nebra help [command]`     | Show CLI help, also as `nebra <command> --help`          |

The installer also links `neb` as a shorthand, so `neb build` and `nebra build` are the same command.

Detailed flags and behavior live in the [CLI reference](https://nebra-lang.github.io/docs/toolchain/cli).

---

## Package Manager

Nebra ships with a built-in, git-based package manager. Dependencies are declared in `nebra.toml` and installed into a local `nebra_modules/` directory:

```toml
[dependencies]
nebra-strings = "github:DasDarki/nebra-strings@v1.2.0"
lua-math    = { git = "https://example.com/lua-math.git", tag = "v0.5.0" }
my-utils    = "file:../my-utils"   # local path for development
```

```bash
nebra install          # fetch + link everything
nebra add github:owner/cool-lib@v1
nebra remove cool-lib
```

**Monorepos** - when a single repository contains more than one Nebra package, point at the
package's subdirectory. Either append the in-repo path to the host shortcut, or use the
table form with `subdir`:

```bash
nebra add github:owner/monorepo/packages/math@v1   # path after owner/repo = subdir
```

```toml
[dependencies]
math = { git = "https://github.com/owner/monorepo.git", tag = "v1", subdir = "packages/math" }
```

Nebra sparse-checks only that subdirectory and reads its `nebra.toml` for the dependency name.

The package manager is roundtrip-safe with `nebra.toml` (preserves formatting + comments on `nebra add`/`remove`), supports lifecycle scripts gated behind `--allow-scripts`, and resolves transitive dependencies via per-package `nebra.toml` files.

See the [package manager guide](https://nebra-lang.github.io/docs/toolchain/package-manager) for the full specification.

---

## Project Structure

```
.
├-- compiler/          Nebra compiler + CLI (.NET 10)
│   ├-- Compiler/       Pass pipeline (ResolveLibs → BindDeclare → … → Codegen)
│   ├-- IR/             High-level IR (Node hierarchy, ScopeGraph, SymbolArena, TypeTable)
│   ├-- Configuration/  nebra.toml schema
│   ├-- Diagnostics/    Error/warning bag with formatted codes
│   ├-- PackageManager/ Git-based dependency installer
│   ├-- LPS/            Language server (OmniSharp LSP framework)
│   ├-- Doc/            Doc comment parser + markdown/HTML renderer
│   └-- stdlib/         Built-in .d.neb declarations + test framework Lua
├-- runtime/           Embedded Lua 5.4 runtime (KeraLua wrapper, stdlib bindings)
├-- examples/          Example projects
├-- test/              Programs and tests written in Nebra
├-- tests/             Tests of the compiler, the tools and the language server (xUnit)
├-- skills/            Skill that teaches coding agents Nebra
├-- vscode-nebra/      VS Code extension source
└-- assets/            Logo & branding
```

The compiler and runtime are split: `compiler/Nebra.csproj` produces the `nebra` CLI and references `runtime/Nebra.Runtime.csproj`. The runtime project contains everything a standalone binary produced by `nebra compile` needs - no compiler types.

---

## Architecture

```
.neb source
    ↓ ANTLR4 lexer + parser
CST
    ↓ IRVisitor (visitor over the parse tree)
HIR (Node tree)
    ↓ Pass pipeline:
    │   ResolvePackages   Find the installed packages
    │   ResolveAnnotations  Load the annotation files
    │   ApplyAnnotations  Run compile-time IR rewrites
    │   ResolveLibs       Load .d.neb declarations
    │   BindDeclare       Build scope graph + declare symbols
    │   ResolveImports    Inject imported module ASTs into the package
    │   ResolveNames      Bind every NameRef to its SymID
    │   ResolveTypeRefs   Resolve type annotations to TypIDs
    │   CheckSides        Keep client and server code apart
    │   CheckImmutability Enforce const + deep-freeze rules
    │   InferTypes        Propagate types, narrow nilability, check operators
    │   CheckLabels, CheckLocals, CheckDefinitionOrder, CheckReflection, CheckMemberSides
    │   ValidateGenericConstraints
    │   RequireTypes      Report what is left as `any` when `allow_any` is off
    │   DetectUnused      Mark unreferenced symbols for stripping
    │   DeclGen           Emit .d.neb declarations for the project (optional)
    │   Mangle            Rename for minification (optional)
    │   Codegen           Emit target Lua source
    ↓
.lua output
```

Each pass declares its scope (per-file or per-build) and dependencies. The `PassManager` topologically orders them. A separate `CheckPipeline` (same minus `Mangle` and `Codegen`) is used by the language server for fast incremental feedback while you type.

---

## Documentation

The full language reference, guides and examples live at **[nebra-lang.github.io](https://nebra-lang.github.io)**.

- [Getting Started](https://nebra-lang.github.io/docs/getting-started/installation) - install, first project, editor setup
- [Type System](https://nebra-lang.github.io/docs/language/types) - primitives, unions, generics, `never`
- [Classes](https://nebra-lang.github.io/docs/language/classes) - inheritance, abstract, `protected`, `static`, operators
- [Interfaces](https://nebra-lang.github.io/docs/language/interfaces) - `implements`, interface inheritance, default methods
- [Modules](https://nebra-lang.github.io/docs/language/modules) - `import`/`export`, declaration modules
- [Pattern Matching](https://nebra-lang.github.io/docs/language/pattern-matching) - value/type/wildcard patterns, guards
- [Nilability](https://nebra-lang.github.io/docs/language/nilability) - strict-nil, `??`, `!`, `?.`, flow narrowing
- [CLI Reference](https://nebra-lang.github.io/docs/toolchain/cli) - every command, every flag
- [Package Manager](https://nebra-lang.github.io/docs/toolchain/package-manager) - dependency specs, install pipeline
- [Annotations](https://nebra-lang.github.io/docs/advanced/annotations) - compile-time IR rewrites
- [Configuration](https://nebra-lang.github.io/docs/advanced/configuration) - every `nebra.toml` key
- [Examples](https://nebra-lang.github.io/docs/examples/overview) - complete, runnable programs

The site is built from [nebra-lang/nebra-lang.github.io](https://github.com/nebra-lang/nebra-lang.github.io).

---

## Examples

Runnable projects in [`examples/`](examples/):

- [`nebra-strings/`](examples/nebra-strings/) - a tiny Nebra library exposing string utilities (`trim`, `padLeft`, `startsWith`, `capitalize`).
- [`lua-math/`](examples/lua-math/) - a pre-built Lua library with typed `.d.neb` declarations (`clamp`, `lerp`, `vec2`, `length2`).
- [`zoo-app/`](examples/zoo-app/) - an app that consumes both libraries via the package manager. Demonstrates cross-language imports and standalone binary bundling.
- [`annotation-demo/`](examples/annotation-demo/) - an annotation that rewrites functions while compiling.
- [`pebble/`](examples/pebble/) - a small scripting language: lexer, parser and interpreter.
- [`dungeon/`](examples/dungeon/) - a turn based simulation built on entities, components and systems.
- [`router/`](examples/router/) - an HTTP-like router with middleware, JSON and asynchronous handlers.

```bash
(cd examples/nebra-strings && nebra build)   # packages ship their built Lua
cd examples/zoo-app
nebra install      # pulls nebra-strings + lua-math
nebra run          # → Welcome, Whiskers! …
nebra compile      # → ./zoo-app  (standalone)
```

---

## Roadmap

Current status:

- ✅ Type system with inference, nilability, generics, exhaustive matching, immutability, operator overloading
- ✅ Classes, interfaces, abstract, override, protected, static, operator overloading
- ✅ Pattern matching, async/await, defer/guard, label-free continue, multi-level break
- ✅ Module system, declaration files, declaration generation
- ✅ Annotations (compile-time IR rewriting)
- ✅ Package manager (5 phases: install, toml round-trip, alias registry, auto-discovery, lifecycle scripts)
- ✅ Doc comments + markdown/HTML doc generation
- ✅ Embedded Lua 5.4 runtime + `nebra run`
- ✅ Standard library declarations + stdlib bindings (HTTP, JSON, FS, Console, Project)
- ✅ Test runner (`nebra test`) with built-in `nebra:test` framework
- ✅ Standalone binary compiler (`nebra compile`)
- ✅ Interactive REPL (`nebra repl`)
- ✅ Language server (hover, go-to-def, completion, rename, references, code actions, sig help, semantic tokens)
- ✅ Runtime reflection metadata + `reflect` library
- ✅ `never` type with unreachable-code detection and flow narrowing
- ✅ Named function fields in table constructors
- ✅ `nebra migrate` for projects built with the old `lux` toolchain
- ⏳ Formatter for consistent code style

---

## Contributing

Issues and pull requests are welcome at [github.com/nebra-lang/nebra](https://github.com/nebra-lang/nebra). Before opening a PR:

1. Run the test suites with the compiler you built - they must stay green.
   ```bash
   dotnet test Nebra.sln
   cd test && dotnet ../compiler/bin/Debug/net10.0/nebra.dll test
   ```
2. Keep generated parser files (`compiler/CodeAnalysis/`) out of your diff - regenerate via `cd compiler && ./gen_antlr4.sh` only when you touch the grammar.
3. Follow the existing style: XML doc comments on public APIs, no comments on obvious code.
4. New language features should also extend the LSP (`compiler/LPS/`) so editor support stays consistent.

### Tests

| Where | What |
|-------|------|
| `test/programs/` | Programs that are compiled and run on every target, also mangled and minified. Add a file for each new behavior. |
| `test/examples/` | What the larger projects in `examples/` print |
| `test/library/` | A library with several modules and a project that uses its Lua and its generated declarations |
| `test/src/` | Tests for `nebra test`, on Lua 5.4 |
| `tests/Nebra.LPS.Tests/` | Diagnostics, generated code, configuration, command line, packages and the language server |

A program in `test/programs/` says itself what it does:

```lua
--! code.index_base = 1
local list = { 10, 20 }
print(list[1])                  --> 10
local count: number = "two"     --!! E2001
```

Lines starting with `--! ` at the top are its `nebra.toml`, `-->` is a line of output and `--!!` a diagnostic with its
code, `--!!5.1,jit: E1012` one of these targets only. A program with an error is not run. A directory with a `main.neb`
is one program made of several files.

Lua 5.4 is built in. The other versions run in `lua5.1`, `lua5.2`, `lua5.3` and `luajit` from your `PATH`, or where
`NEBRA_TEST_LUA51`, `NEBRA_TEST_LUA52`, `NEBRA_TEST_LUA53` and `NEBRA_TEST_LUAJIT` point to; a missing one is skipped.

Random programs are part of the suite too. `NEBRA_TEST_SEEDS=1000-1999` tries others than the usual ones.

For substantial changes, please open an issue first to discuss the design.

---

## License

[MIT](LICENSE) © DasDarki
