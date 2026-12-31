# Runner Lift 159-column map

This fixture preserves the authored `Part2.tmx` map before the temporary
160th-column padding. Its seven-metatile final chunk exercises NES WorldPack's
optimized coordinate lookup with the current runner-lift source and assets.
The NES runner cadence test substitutes this map and its 2544-pixel logical
width at compile time, then observes 600 physical frames while holding Right.

`benchmarks/runner-lift` keeps its 160-column map because changing the shared map
also changes Game Boy gameplay cadence. This fixture keeps the NES backend
regression independent of that separate Game Boy behavior.
