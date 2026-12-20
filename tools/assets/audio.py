#!/usr/bin/env python3
"""Compose the MIT audio fixtures from scratch. Run from any directory with Python 3."""
import gzip
import io
import struct
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SAMPLES = "samples/shared"
FIXTURES = "validation/fixtures"
PLATFORM = f"{SAMPLES}/platformer-assets"
RUNNER = "benchmarks/runner/assets"
HUD = "benchmarks/runner-hud/assets"
LIFT = "benchmarks/runner-lift/assets"
DIAGONAL = f"{FIXTURES}/diagonal-scroll-v1/assets"
CAMERA = f"{FIXTURES}/portable2d-camera-follow-v1/assets"
LIFT_FIXTURE = f"{FIXTURES}/runner-lift-v1/assets"
REGIONS = [f"{SAMPLES}/emberwick/assets", "benchmarks/emberwick-regions/assets",
           f"{FIXTURES}/emberwick-v1/assets"]


def save(paths, gb, score, loop=None, sample=None):
    """Write a VGM 1.61 stream, without GD3 or filesystem metadata."""
    frames = len(score)
    data = bytearray(256)
    data[:4] = b"Vgm "
    struct.pack_into("<I", data, 8, 0x161)
    struct.pack_into("<I", data, 0x18, frames * 735)
    struct.pack_into("<I", data, 0x24, 60)
    struct.pack_into("<I", data, 0x34, len(data) - 0x34)
    struct.pack_into("<I", data, 0x80 if gb else 0x84, 4194304 if gb else 1789773)
    if sample:
        address, size = sample
        data.extend(struct.pack("<BBBIH", 0x67, 0x66, 0xC2, size + 2, address))
        # Falling triangle chirps. Each upward run of DMC steps has a matching
        # downward run so the signal stays centred throughout the sample.
        chirp = b"".join(bytes([255] * n + [0] * n) * (32 // n) for n in range(1, 5))
        data.extend((chirp * (size // len(chirp) + 1))[:size])
    for frame in range(frames):
        if frame == loop:
            struct.pack_into("<II", data, 0x1C, len(data) - 0x1C, (frames - loop) * 735)
        for reg, value in score[frame]:
            data.extend((0xB3 if gb else 0xB4, reg, value))
        data.append(0x62)
    data.append(0x66)
    struct.pack_into("<I", data, 4, len(data) - 4)
    if paths[0].endswith(".vgz"):
        output = io.BytesIO()
        with gzip.GzipFile(fileobj=output, mode="wb", compresslevel=9, mtime=0) as archive:
            archive.write(data)
        data = output.getvalue()
    for path in paths:
        file = ROOT / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_bytes(data)


def wave(phase):
    # Disable the DAC while replacing wave RAM with a rotated triangle.
    samples = [min(n, 31 - n) for n in range(32)]
    samples = samples[phase:] + samples[:phase]
    pairs = zip(samples[::2], samples[1::2])
    ram = [(32 + i, a * 16 + b) for i, (a, b) in enumerate(pairs)]
    return [(10, 0)] + ram + [(10, 128), (12, 64)]


def pitch(gb, voice, note):
    # Five notes per octave, starting at C3. Wave and triangle run at half speed.
    hz = (131, 147, 165, 196, 220)[note % 5] << (note // 5)
    clock = 131072 if gb else 111861
    period = round(clock / (hz * (2 if voice == 2 else 1)))
    return 2048 - period if gb else period - 1


def strike(gb, voice, note, volume):
    if voice == 3:
        return ([(17, volume * 16 + 1), (18, 0x30 + note % 6), (19, 128)] if gb
                else [(12, 0x31), (14, 2 + note % 8), (15, 8)])
    timer = pitch(gb, voice, note)
    base = voice * (5 if gb else 4)
    if gb:
        envelope = [(base + 2, volume * 16)] if voice < 2 else []
        return envelope + [(base + 3, timer & 255), (base + 4, 128 + (timer >> 8))]
    control = 0xB0 + volume if voice < 2 else 0xFF
    return [(base, control), (base + 2, timer & 255), (base + 3, 8 + (timer >> 8))]


def echo(score, ticks, writes, drums):
    """For dense DMG scores spend spare writes on echoes, without redundant state."""
    state = {}
    for frame in ticks:
        notes = []
        for reg, value in score[frame]:
            if state.get(reg) != value or reg in (4, 9, 14, 19):
                notes.append((reg, value))
                state[reg] = value
        score[frame] = notes
    spare = writes - sum(map(len, score))
    assert 0 <= spare <= len(ticks)
    # Echo percussion or, in a drumless track, the answering pulse.
    state.clear()
    candidates = sorted(ticks, key=lambda frame: len(score[frame]))
    echo_frames = set(candidates[:spare])
    for frame in ticks:
        state.update(score[frame])
        if frame not in echo_frames:
            continue
        score[frame].append((19, 128) if drums else (9, state[9]))


def refresh(score, writes, gb, active_frames=None):
    """Emit the remaining register refreshes of a fixed-rate tracker driver.

    Some logs exercise heavy deduplication. Reassert current non-trigger settings
    in those logs so the importer sees the full workload even on held notes.
    """
    extra = writes - sum(map(len, score))
    assert extra >= 0, (len(score), extra)
    state = {}
    registers = (1, 3, 6, 8, 12, 13, 18, 20, 21) if gb else (0, 2, 4, 6, 8, 10, 12, 14, 16)
    active = {i for i, row in enumerate(score) if row}
    if active_frames is not None:
        # Keep the register bus active on sustained notes, at the same density
        # as the input workload. The packer can discard those extra writes.
        held = [i for i, row in enumerate(score) if not row]
        count = active_frames - len(active)
        assert 0 <= count <= len(held)
        active.update(held[i * len(held) // count] for i in range(count))
    for i, frame in enumerate(sorted(active)):
        row = score[frame]
        for reg, value in row:
            if reg in registers:
                state[reg] = value
        count = (i + 1) * extra // len(active) - i * extra // len(active)
        settings = list(state.items())
        row.extend(settings[j % len(settings)] for j in range(count))
        assert row


# Scale degrees. A second pulse answers the lead, over the bass and offbeat noise.
MELODIES = {
    "runner":    (5, 7, 8, 6, 9, 8, 7, 4, 3, 6, 7, 9, 8, 6, 5, 4),
    "theme":     (9, 7, 4, 5, 6, 8, 7, 5, 8, 9, 6, 8, 5, 3, 4, 7),
    "overworld": (4, 6, 5, 7, 8, 9, 7, 8, 5, 7, 4, 3, 6, 7, 5, 6),
    "dungeon":   (2, 4, 3, 1, 5, 4, 1, 3, 2, 5, 3, 4, 6, 4, 2, 1),
    "stage1":    (7, 8, 5, 9, 8, 6, 4, 5, 7, 5, 9, 6, 8, 9, 6, 5),
    "level":     (5, 4, 6, 7, 8, 6, 4, 6, 9, 7, 8, 4, 7, 5, 3, 4),
    "relay":     (8, 5, 6, 9, 7, 8, 4, 6, 5, 7, 4, 6, 8, 7, 9, 6),
    "drift":     (4, 7, 5, 8, 6, 5, 8, 9, 7, 4, 6, 5, 4, 7, 6, 3),
}


def sustain(row, name, gb, sounding, step, phase, bar, tremolo, slides):
    """Continue a beat with vibrato, volume changes and offbeat percussion."""
    if name == "drift":
        row.extend(strike(gb, 3, step + 1, 3))
    if name == "level" and phase == 2:
        row.extend([(7, 0x60), (9, 0x80 + (pitch(gb, 1, sounding[1]) >> 8))])
    if name == "level" and phase in (2, 4):
        row.append((17, (6 - phase // 2) * 16 + 1))
    if gb and name == "theme" and phase == 3:
        row.append((12, 0x40 if step % 2 else 0x60))
    if gb and name == "stage1" and phase == 4:
        row.extend(strike(gb, 3, step + 3, 3))
    if tremolo:
        row.append((12, 0x40 if phase % 2 else 0x60))
    if gb and name == "runner" and phase == 2:
        row.extend([(17, 0x21 + (bar % 3) * 16), (18, 0x30 + step % 6), (19, 128)])
    for v in range(slides):
        voice = v
        if gb and name == "dungeon":
            voice = 2 if phase % 4 else step % 2
        elif tremolo:
            voice = (step + phase) % 2
        elif name == "level" and v == 0 and phase in (1, 3, 4):
            voice = 2
        timer = pitch(gb, voice, sounding[voice])
        offset = bar if gb or name == "overworld" else 0
        if name == "level":
            offset %= 2
        delta = (1, 2, 1, -1, -2, -1)[(phase + voice + offset) % 6]
        if gb and name == "runner":
            delta += (step + voice) % 5 - 2
        if gb and name in ("theme", "stage1"):
            delta += (step + voice) % (5 if name == "stage1" else 3) - 1
        low = min(255, max(0, (timer & 255) + delta))
        if gb and name == "theme" and phase != 3:
            row.extend([(2 + 5 * voice, (9 - phase - voice) * 16),
                        (4 + 5 * voice, 128 + (timer >> 8))])
        else:
            row.append((3 + voice * 5 if gb else 2 + voice * 4, low))


def music(name, folders, gb, frames, loop, events, writes, beat, slides, active_frames=None):
    score = [[] for _ in range(frames)]
    tune = MELODIES[name]
    drums = name != "dungeon"
    tremolo = gb and name in ("runner", "overworld")
    runner = name == "runner"
    dpcm = runner and not gb
    ticks = {i * frames // events for i in range(events)}
    if loop and loop not in ticks:
        ticks.remove(min(tick for tick in ticks if tick > loop))
        ticks.add(loop)
    if dpcm:
        # 60 hits. The mixed-load scene hears 14 in its 360-frame window
        # after the 100-frame warm-up.
        hits = {i * 26: i for i in range(17)}
        hits.update({448 + i * 29: i + 17 for i in range(43)})
        for hit in hits:
            if hit not in ticks:
                ticks.remove(min(ticks - hits.keys() - {loop}, key=lambda t: (abs(t - hit), t)))
                ticks.add(hit)
    # Program the two pulse duty cycles and the initial wave instrument.
    if gb:
        score[0].extend([(22, 128), (20, 119), (21, 255), (0, 0), (1, 128), (6, 64)])
        if runner:
            score[0].append((2, 8))
        if name == "level":
            score[0].append((12, 0))
        score[0].extend(wave(0))
    else:
        score[0].extend([(23, 255), (21, 15), (1, 8), (5, 8)])

    sounding = [0] * 4
    ticks = sorted(ticks)
    for t, frame in enumerate(ticks):
        row = score[frame]
        step, phase = divmod(t, beat)
        bar, position = divmod(step, 16)
        lift = (0, 2, 1, 0, 3, 1, 2, 1)[bar % 8]
        if name == "drift":
            lift = bar % 4
        notes = (tune[position] + lift, tune[position - 1] + lift - 1,
                 (0, 3, 1, 2)[position // 4] + lift, step)
        if phase == 0 or frame == loop:
            if name == "drift" or (name == "relay" and position % 2 == 0):
                row.extend(wave(position))
            if gb and name == "overworld" and frame in (0, loop):
                row.extend(wave(4 if frame == 0 else 8))
            if tremolo and t:
                row.extend([(10, 0), (10, 128)])
            for voice in range(4 if drums else 3):
                if voice == 3 and gb and name == "overworld" and t:
                    continue
                on_beat = voice == 0 or (tremolo and voice == 2) or position % 2 == voice % 2
                if on_beat or not t or frame == loop:
                    sounding[voice] = notes[voice]
                    accent = (bar + position) % (2 if name == "drift" else 3)
                    row.extend(strike(gb, voice, notes[voice], 8 - voice + accent))
            if gb and position == 0:
                row.append((20, 0x66 if bar % 2 else 0x77))
        else:
            sustain(row, name, gb, sounding, step, phase, bar, tremolo, slides)
        if dpcm and frame in hits:
            # The latter two samples overlap by one byte. The linker
            # combines their ranges, retaining 129 + 1153 bytes in all.
            hit = hits[frame]
            address, length = (128, 8) if hit == 0 else (166, 16) if hit % 2 else (170, 56)
            row.extend([(16, 15), (18, address), (19, length), (21, 31)])
    if gb and name in ("theme", "level", "drift", "dungeon"):
        echo(score, ticks, writes, drums)
    else:
        refresh(score, writes, gb, active_frames)
    extension = "vgm" if name in ("relay", "drift") else "vgz"
    suffix = f".{'gb' if gb else 'nes'}.{extension}"
    paths = [f"{p}/music/{name}{suffix}" for p in folders]
    if runner:
        paths.append(f"{CAMERA}/music/adventure{suffix}")
    save(paths, gb, score, loop, (0xE000, 4096) if dpcm else None)


def tracks():
    # Duration and loop in 60 Hz frames, event density, register writes,
    # ticks per beat, voices with vibrato and total active frames with refreshes.
    runner = [PLATFORM, RUNNER, HUD, DIAGONAL]
    music("runner", runner, True, 3185, 97, 1534, 11731, 5, 1, 3178)
    music("runner", runner + [LIFT_FIXTURE], False, 1718, 185, 798, 2612, 6, 1)
    music("theme", [LIFT], True, 3018, 718, 1580, 6927, 5, 2)
    music("theme", [LIFT], False, 3018, 718, 1355, 6351, 6, 2, 1370)
    music("dungeon", REGIONS, True, 1171, 11, 253, 469, 8, 1)
    music("dungeon", REGIONS, False, 1171, 11, 759, 8798, 13, 1, 1171)
    music("overworld", REGIONS, True, 4293, 1979, 1917, 12255, 6, 1, 4274)
    music("overworld", REGIONS, False, 4293, 1979, 1768, 6365, 6, 2)
    arena = ["benchmarks/frost-arena/assets"]
    music("stage1", arena, True, 1805, None, 1722, 18025, 8, 3, 1792)
    music("stage1", arena, False, 1803, None, 1409, 6166, 8, 1, 1610)
    music("level", [f"{FIXTURES}/portable2d-music-operation-v1", "games/push-box/assets"], True, 2836, 779, 1975, 6831, 7, 2)
    switch = ["samples/music-switch/assets"]
    music("drift", switch, True, 3586, 1, 606, 8910, 2, 3)
    music("relay", switch, True, 6145, 1, 1537, 50727, 4, 2)


def effect(name, folders, gb, start, end, frames, events, writes, mask, release=None):
    score = [[] for _ in range(frames)]
    row = score[0]
    sample = None
    if mask == 16:
        # Only DMC. The PSG must fall back to the pulse effect in the DMG log.
        sample = (0xC000, 897)
        row.extend([(23, 0xFF), (21, 0x0F), (16, 15), (18, 0), (19, 56), (21, 0x1F)])
        for frame in range(1, events):
            score[frame].append((23, 0xFF))
        # Explicit DMC note-off keeps the channel reserved for the full effect.
        score[release].append((21, 0x0F))
        score[release + 1].append((21, 0))
    else:
        if gb:
            row.extend([(22, 128), (20, 119), (21, 255)])
            if folders == REGIONS or name in ("coin", "squish"):
                # Standalone fanfares initialise the entire chip. Under music
                # only the voices actually started by the effect are played.
                row.extend((reg, 0) for reg in (2, 7, 10, 17))
                row.extend((reg, 0x88) for reg in range(32, 48))
            if mask & 4:
                row.extend(wave(start))
            if mask & 1:
                row.extend([(0, 0), (1, 64)])
        else:
            row.extend([(23, 0xFF), (21, mask)])
            # Leave one frame exclusively for note-off. A later voice write
            # would add the player's 24-frame fallback linger.
            events = min(events - 1, release)
        high = [0] * 4
        for tick in range(events):
            row = score[tick * (release or frames) // events]
            note = start + (end - start) * tick // events
            # Sustain the three-voice fanfare between chord changes.
            if mask == 7 and not gb and tick % 10:
                row.append((0, 0xB0 + 11 - 8 * tick // events))
                continue
            for voice in range(4):
                if not mask & (1 << voice):
                    continue
                volume = 11 - 8 * tick // events
                note_writes = strike(gb, voice, note + voice, volume)
                if tick % 5 == 0 or (events < 10 and writes > 30):
                    row.extend(note_writes)
                    high[voice] = (note_writes[-1][1] & 7) << 8
                elif voice == 3:
                    row.append((18, 0x30 + (note + tick) % 6) if gb else (14, 2 + (note + tick) % 8))
                else:
                    # Portamento between attacks. Keep the high timer bits stable.
                    base = (5 if gb else 4) * voice
                    a = pitch(gb, voice, start + voice)
                    b = pitch(gb, voice, end + voice)
                    timer = a + (b - a) * tick // events
                    low = min(255, max(0, timer - high[voice]))
                    row.append((base + (3 if gb else 2), low))
                    if not gb and voice < 2:
                        row.append((base, 0xB0 + volume))
    if not gb and mask != 16:
        # The fanfare releases in two stages.
        off = (8, 0) if mask == 7 else (0,)
        refresh(score, writes - len(off), gb)
        for i, status in enumerate(off):
            score[release + i].append((21, status))
    else:
        refresh(score, writes, gb)
    extension = "vgz" if folders == REGIONS else "vgm"
    variant = ".gb" if gb else ".nes" if extension == "vgz" else ""
    suffix = f"{variant}.{extension}"
    file = "select.vgz" if name == "select" else name + suffix
    paths = [f"{p}/sfx/{file}" for p in folders]
    if name == "squish":
        paths.append(f"{CAMERA}/sfx/stomp{suffix}")
    save(paths, gb, score, sample=sample)


def effects():
    # DMG and 2A03 (duration, active frames, writes, voice mask, NES release), pitch span.
    # Mask bits are pulse 1, pulse 2, wave/triangle, noise and DMC.
    def pair(name, folders, dmg, nes, start, end):
        effect(name, folders, True, start, end, *dmg)
        if name in ("pull", "throw", "jump"):
            folders = folders + [LIFT_FIXTURE]
        effect(name, folders, False, start, end, *nes)

    running = [RUNNER, HUD, DIAGONAL]
    lifting = [PLATFORM, f"{LIFT}/shared"]
    pair("jump", running + lifting + [CAMERA], (52, 3, 10, 1), (41, 40, 127, 1, 39), 6, 14)
    pair("squish", running, (16, 13, 60, 1), (16, 15, 65, 1, 14), 8, 1)
    pair("coin", [HUD], (88, 4, 44, 1), (56, 4, 26, 2, 52), 9, 15)
    pair("pull", lifting, (13, 13, 55, 1), (163, 162, 169, 16, 160), 3, 8)
    pair("throw", lifting, (22, 8, 34, 1), (34, 33, 121, 2, 32), 10, 4)
    pair("boss-down", REGIONS, (88, 23, 82, 8), (27, 25, 92, 8, 24), 9, 2)
    pair("defeat-foe", REGIONS, (43, 27, 131, 8), (14, 10, 54, 2, 11), 10, 0)
    pair("die", REGIONS, (118, 115, 289, 4), (184, 182, 478, 2, 181), 12, 0)
    pair("heart", REGIONS, (18, 16, 94, 4), (10, 8, 33, 1, 7), 7, 11)
    pair("hit-foe", REGIONS, (17, 15, 71, 1), (17, 15, 63, 1, 14), 4, 1)
    pair("hurt", REGIONS, (9, 7, 68, 4), (13, 11, 38, 1, 10), 6, 0)
    pair("pickup", REGIONS, (16, 8, 72, 4), (8, 6, 35, 1, 5), 7, 15)
    pair("potion", REGIONS, (60, 7, 62, 1), (48, 11, 58, 2, 45), 2, 9)
    pair("stairs", REGIONS, (40, 5, 52, 8), (59, 57, 158, 8, 56), 0, 10)
    pair("sword", REGIONS, (10, 8, 64, 8), (13, 11, 50, 8, 10), 2, 8)
    pair("treasure", REGIONS, (115, 7, 126, 7), (89, 86, 567, 7, 84), 3, 13)
    pair("unlock", REGIONS, (14, 5, 52, 8), (150, 10, 54, 2, 147), 6, 13)
    pair("wand", REGIONS, (62, 31, 100, 8), (28, 26, 100, 1, 25), 1, 9)
    effect("select", REGIONS, True, 5, 8, 14, 4, 44, 1)


def push_box():
    # A two-note tap and an ascending answer. Leave the other voices to the music.
    for gb, chip in ((True, "gb"), (False, "nes")):
        for stem, ext, duration, notes in (
            ("move", "vgm", 6, [(0, 7, 7), (2, 4, 4)]),
            ("clear", "vgz", 64, [(0, 5, 9), (7, 7, 8), (14, 8, 8), (21, 10, 10),
                              (34, 9, 7), (41, 12, 8), (52, 12, 4)]),
        ):
            score = [[] for _ in range(duration)]
            score[0].extend([(22, 128), (20, 119), (21, 255), (0, 0), (1, 128)] if gb
                            else [(21, 1), (1, 8)])
            for frame, note, volume in notes:
                score[frame].extend(strike(gb, 0, note, volume))
            score[-1].append((2, 0) if gb else (21, 0))
            save([f"games/push-box/assets/sfx/{stem}.{chip}.{ext}"], gb, score)


if __name__ == "__main__":
    tracks()
    effects()
    push_box()
