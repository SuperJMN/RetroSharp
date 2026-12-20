# Portable2D background-animation V1 witness

This fixture freezes one source-level animation toggle.  It loads a small
animated Tiled scene, disables its visual animation, observes a frozen phase,
then enables it again.  The GB and NES baseline tests compile this exact source
with explicit Portable2D composition and observe their own frame and safety
traces.
