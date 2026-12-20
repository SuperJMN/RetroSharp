#!/usr/bin/env python3
"""Generate Push Box's original CC0 NES level theme, "Crate Circuit"."""

from __future__ import annotations

import gzip
import io
import struct
from pathlib import Path


CPU_CLOCK_HZ = 1_789_773
FRAME_SAMPLES = 735
FRAMES_PER_STEP = 6
STEPS_PER_BAR = 16
BAR_ROOTS = (38, 34, 36, 33) * 8  # Dm, Bb, C, A across 32 bars.
CHORDS = {
    38: (62, 65, 69),
    34: (58, 62, 65),
    36: (60, 64, 67),
    33: (57, 61, 64),
}
MELODY_PATTERNS = (
    (62, None, 65, 69, 67, None, 65, 64, 62, 65, 69, 72, 70, 69, 67, 65),
    (69, None, 70, 72, 74, 72, 70, 69, 67, None, 69, 70, 72, 70, 69, 67),
    (65, 67, 69, None, 72, 70, 69, 67, 65, None, 64, 65, 67, 69, 65, 64),
    (69, 72, 73, 72, 69, None, 67, 65, 64, 65, 67, 69, 62, None, 61, 64),
)
PULSE_1_ENVELOPE = (12, 11, 9, 8, 7, 6)
PULSE_2_ENVELOPE = (8, 7, 6, 5, 4, 3)
NOISE_ENVELOPE = (11, 8, 5, 3, 1, 0)


def write(register: int, value: int) -> bytes:
    return bytes((0xB4, register, value & 0xFF))


def timer_for(midi_note: int, divider: int) -> int:
    frequency = 440.0 * 2.0 ** ((midi_note - 69) / 12.0)
    return max(0, min(0x7FF, round(CPU_CLOCK_HZ / (divider * frequency) - 1)))


def trigger(register_low: int, timer: int) -> bytes:
    return write(register_low, timer) + write(register_low + 1, ((timer >> 8) & 0x07) | 0x08)


def detuned_low(timer: int, bend: int) -> int:
    return max(0, min(0xFF, (timer & 0xFF) + bend))


def percussion(step: int) -> tuple[int, int]:
    beat = step % STEPS_PER_BAR
    if beat in (0, 8):
        return 0x0E, 13  # Low noise kick.
    if beat in (4, 12):
        return 0x06, 12  # Snare.
    if beat % 2 == 0:
        return 0x82, 7  # Short-mode hi-hat.
    return 0x83, 4


def build_commands() -> tuple[bytes, int]:
    commands = bytearray()
    steps = len(BAR_ROOTS) * STEPS_PER_BAR
    previous_melody: int | None = None

    for step in range(steps):
        bar = step // STEPS_PER_BAR
        beat = step % STEPS_PER_BAR
        root = BAR_ROOTS[bar]
        chord = CHORDS[root]
        section = bar // 8
        melody = MELODY_PATTERNS[bar % len(MELODY_PATTERNS)][beat]
        if melody is not None and section == 2 and beat in (3, 7, 11, 15):
            melody += 12

        arpeggio = chord[(beat + section) % len(chord)] + (12 if beat >= 8 else 0)
        bass = root if beat < 8 else root + 7
        melody_timer = timer_for(melody, 16) if melody is not None else None
        arpeggio_timer = timer_for(arpeggio, 16)
        bass_timer = timer_for(bass, 32)
        noise_period, noise_volume = percussion(step)

        for frame in range(FRAMES_PER_STEP):
            if step == 0 and frame == 0:
                commands += write(0x15, 0x0F)
                commands += write(0x17, 0x00)
                commands += write(0x01, 0x08)
                commands += write(0x05, 0x08)
                commands += write(0x08, 0xFF)

            if frame == 0:
                if melody_timer is not None:
                    commands += trigger(0x02, melody_timer)
                    previous_melody = melody
                commands += trigger(0x06, arpeggio_timer)
                if beat % 4 == 0:
                    commands += trigger(0x0A, bass_timer)
                commands += write(0x0E, noise_period)
                commands += write(0x0F, 0x08)
            else:
                if melody_timer is not None:
                    commands += write(0x02, detuned_low(melody_timer, ((step * 13 + frame * 5) % 17) - 8))
                commands += write(0x06, detuned_low(arpeggio_timer, ((step * 11 + frame * 7) % 19) - 9))
                commands += write(0x0A, detuned_low(bass_timer, ((step * 7 + frame * 3) % 11) - 5))

            melody_volume = PULSE_1_ENVELOPE[frame] if melody is not None else 0
            if melody is None and previous_melody is not None and beat % 4 == 1:
                melody_volume = max(0, 5 - frame)
            commands += write(0x00, 0xB0 | melody_volume)
            commands += write(0x04, 0x70 | PULSE_2_ENVELOPE[frame])
            commands += write(0x0C, 0x30 | min(noise_volume, NOISE_ENVELOPE[frame]))
            commands += bytes((0x61, FRAME_SAMPLES & 0xFF, FRAME_SAMPLES >> 8))

    commands.append(0x66)
    return bytes(commands), steps * FRAMES_PER_STEP


def build_vgm() -> bytes:
    commands, frames = build_commands()
    header = bytearray(0xC0)
    header[0:4] = b"Vgm "
    struct.pack_into("<I", header, 0x04, len(header) + len(commands) - 4)
    struct.pack_into("<I", header, 0x08, 0x00000161)
    struct.pack_into("<I", header, 0x18, frames * FRAME_SAMPLES)
    struct.pack_into("<I", header, 0x1C, 0xC0 - 0x1C)
    struct.pack_into("<I", header, 0x20, frames * FRAME_SAMPLES)
    struct.pack_into("<I", header, 0x34, 0xC0 - 0x34)
    struct.pack_into("<I", header, 0x84, CPU_CLOCK_HZ)
    return bytes(header) + commands


def main() -> None:
    output = Path(__file__).with_name("level.nes.vgz")
    buffer = io.BytesIO()
    with gzip.GzipFile(filename="", mode="wb", fileobj=buffer, compresslevel=9, mtime=0) as stream:
        stream.write(build_vgm())
    output.write_bytes(buffer.getvalue())
    print(f"Wrote {output} ({output.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
