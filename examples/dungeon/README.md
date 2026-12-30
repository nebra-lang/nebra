# Dungeon

A turn based dungeon simulation built on entities, components and systems.

- `src/engine` is independent of the game: the world, its entities, events, the grid and random numbers.
- `src/components` holds the data of an entity, one class per aspect.
- `src/systems` holds the rules. Each system runs once per turn over the entities that have its components.
- `src/data` describes monsters and levels. Levels are checked by a `contract` before they are used.
- `src/game` puts everything together.

The random numbers are seeded, so every run prints the same game. Run it with `nebra run`.
