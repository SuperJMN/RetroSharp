#!/bin/sh
# Stands in for an emulator: records the arguments it was started with next to the ROM, its last argument, and exits.
for rom in "$@"; do :; done
printf '%s\n' "$@" > "$rom.ran"
