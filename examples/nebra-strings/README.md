# nebra-strings

A tiny **Nebra-only** library that exposes a handful of string utilities. The
implementation is fully written in Nebra; the generated Lua sits next to the
sources once you run `nebra build`.

## Layout

```
nebra-strings/
├-- nebra.toml      -- package manifest (source = ".")
├-- init.neb      -- main entry: trim / repeatN / padLeft / padRight / ...
└-- case.neb      -- sub-module: capitalize / lower / upper
```

Because the consumer's `nebra_modules/nebra-strings/` link points straight at this
directory, `init.neb` becomes the default entry and `case.neb` is reachable as
`nebra-strings/case`.

## Build / inspect

```bash
cd examples/nebra-strings
nebra build
```

This writes `init.lua` and `case.lua`, as `output` is the package directory itself.