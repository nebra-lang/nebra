# Pebble

A small scripting language written in Nebra: a lexer, a Pratt parser and a tree walking interpreter
with closures, lists, maps and a standard library.

- `src/syntax` turns source text into a syntax tree. The nodes are classes, so the interpreter picks the
  evaluation of a node with a `match` on its type.
- `src/runtime` evaluates the tree. Values are ordinary Lua values, functions implement `Callable`.
- `src/library` holds the functions a Pebble program can call.
- `src/examples` holds the programs that `main.neb` runs.

Run it with `nebra run`.
