"""Write Tanky's music for every console: python3 games/tanky/tools/music.py.

Each song is one score: a melody and a chord for each bar, in sixteenths. The bass, the accompaniment and the drums
come from the chords, and one writer for each sound chip turns the score into its log.
"""

import gzip
import math
import struct
from pathlib import Path

from fm import DRUM, HITS, YM, Voice, pitch

HERE = Path(__file__).parent

BAR = 16
NOTES = {"C": 0, "D": 2, "E": 4, "F": 5, "G": 7, "A": 9, "B": 11}
CHORDS = {"": (0, 4, 7, 12), "maj7": (0, 4, 7, 11), "7": (0, 4, 7, 10), "6": (0, 4, 7, 9), "m7": (0, 3, 7, 10),
          "m": (0, 3, 7, 12), "sus": (0, 5, 7, 10), "m7b5": (0, 3, 6, 10)}


def pitch_class(name):
    """The pitch class that starts a name, and what follows it."""
    value, rest = NOTES[name[0]], name[1:]
    if rest[:1] == "#":
        return value + 1, rest[1:]
    if rest[:1] == "b":
        return value - 1, rest[1:]
    return value, rest


def melody(text):
    """(start, length, midi) of `note:length` words; r rests and | ends a bar."""
    notes, at = [], 0
    for word in text.split():
        if word == "|":
            assert at % BAR == 0, f"bar {at / BAR} of {text[:30]}"
            continue
        name, length = word.split(":")
        if name != "r":
            value, octave = pitch_class(name)
            notes.append((at, int(length), value + 12 * (int(octave) + 1)))
        at += int(length)
    return notes, at


# Drums by sixteenth: Kick, Snare, soft snare (g), Hat.
STRAIGHT = "K.h.S.hKh.K.S.hh"
BUSY = "K.hhS.hKhgK.S.hg"
FILL = "K.h.S.hKS.SgSSSS"
SNEAK = "K..h..S.h.K.S..h"
HALF = "K.h.h.h.S.h.h.hK"
STOP = "K...S...K.S.SSSS"

# The bass by sixteenth, in semitones above the root; 5 and 7 lead into the next bar.
SLAP = (0, None, None, 0, None, None, 12, None, 0, None, 7, None, None, 12, 7, 12)
WALK = (0, None, 0, None, 12, None, 0, 12, None, 0, 7, None, 12, None, 7, None)
DRIVE = (0, None, 0, 12, 0, None, 0, 12, 0, None, 0, 12, 0, None, 7, 12)
CREEP = (0, None, 0, None, None, 3, None, 5, None, None, 6, 7, None, None, 12, None)

# The sixteenths where the chords sound.
STABS = {2: 1, 5: 2, 10: 1, 13: 2}
SKIPS = {0: 1, 3: 1, 6: 2, 11: 1, 14: 1}
PADS = {0: 14}

# (melody, chords, drums, bass, chord rhythm, what the second voice does)
HILLS = (7, 1, [
    ("""D5:1 A5:1 D6:2 r:2 D5:1 A5:1 E6:2 r:2 F#6:4 | D5:1 G5:1 D6:2 r:2 E5:1 A5:1 C#6:2 r:2 E6:4 |""",
     "Dmaj7 G/A", [STRAIGHT, FILL], WALK, STABS, "echo"),
    ("""F#5:3 D5:3 B4:2 D5:2 F#5:2 A5:4 | E5:6 C#5:2 E5:2 F#5:2 E5:4 | A5:3 F#5:3 E5:2 C#5:4 E5:4 |
        D5:6 r:2 B4:2 C#5:2 D5:2 E5:2 | G5:3 E5:3 B4:2 E5:2 G5:2 B5:4 | A5:3 G5:3 E5:2 C#5:4 A4:2 C#5:2 |
        D5:3 F#5:5 A5:4 F#5:4 | E5:2 D5:2 C5:4 r:2 A4:2 C5:2 D5:2 |""",
     "Gmaj7 A6 F#m7 Bm7 Em7 A7 Dmaj7 D7", [STRAIGHT] * 3 + [BUSY] + [STRAIGHT] * 3 + [FILL], SLAP, STABS, "echo"),
    ("""F#5:3 D5:3 B4:2 D5:2 F#5:2 A5:4 | E5:4 F#5:2 E5:2 C#5:2 E5:2 A5:4 | A5:3 F#5:3 E5:2 C#5:4 E5:4 |
        D5:6 r:2 B4:2 C#5:2 D5:2 E5:2 | G5:3 A5:3 B5:2 A5:2 G5:2 E5:4 | D6:3 B5:3 A5:2 E5:4 G5:4 |
        F#5:3 E5:1 D5:12 | r:4 A4:2 D5:2 F#5:2 A5:2 D6:4 |""",
     "Gmaj7 A6 F#m7 Bm7 Em7 Asus D D", [STRAIGHT] * 3 + [BUSY] + [STRAIGHT] * 3 + [FILL], SLAP, STABS, "echo"),
    ("""D6:6 C6:2 Bb5:2 A5:2 F5:4 | G5:6 E5:2 G5:4 C6:4 | A5:3 F#5:3 D5:2 F#5:4 A5:4 | B5:2 A5:2 F#5:4 r:4 A5:4 |
        D6:6 C6:2 Bb5:2 C6:2 D6:4 | E6:6 D6:2 C6:4 G5:4 | D6:4 A5:4 E5:4 D5:4 | C#5:2 E5:2 G5:2 A5:2 C#6:4 A5:4 |""",
     "Bbmaj7 C6 Dmaj7 Dmaj7 Bbmaj7 C6 Asus A7", [BUSY] * 7 + [FILL], DRIVE, PADS, "run"),
    ("""E5:1 r:1 E5:1 G5:2 r:1 B5:2 A5:2 G5:2 E5:4 | F#5:1 r:1 F#5:1 A5:2 r:1 C#6:2 B5:2 A5:2 F#5:4 |
        G5:1 r:1 G5:1 B5:2 r:1 D6:2 C#6:2 B5:2 G5:4 | A5:4 C#6:4 E6:4 C#6:2 A5:2 |
        E5:1 r:1 E5:1 G5:2 r:1 B5:2 F#5:2 A5:2 C#6:4 | D6:3 B5:3 G5:2 B5:4 D6:4 | E6:8 D6:4 B5:4 |
        C#6:4 r:4 A4:2 B4:2 C#5:2 E5:2 |""",
     "Em7 F#m7 G6 A6 Em7/F#m7 Gmaj7 Asus A7", [STRAIGHT] * 7 + [STOP], WALK, SKIPS, "third"),
])

CAVE = (8, 0, [
    ("""r:4 A4:2 D5:2 F5:6 E5:2 | D5:4 r:4 C5:2 D5:2 A4:4 | r:4 F4:2 Bb4:2 D5:6 C5:2 | C#5:6 E5:2 G4:4 A4:4 |
        r:4 D5:2 F5:2 A5:6 G5:2 | F5:4 C5:4 A4:4 C5:4 | Bb4:3 D5:3 G5:2 F5:4 D5:4 | E5:6 C#5:2 A4:8 |""",
     "Dm Dm Bbmaj7 A7 Dm F Gm7 A7", [SNEAK] * 7 + [FILL], CREEP, STABS, "echo"),
    ("""Bb5:6 A5:2 G5:4 D5:4 | E5:6 G5:2 C6:8 | A5:6 G5:2 F5:4 C5:4 | D5:6 F5:2 Bb5:8 |
        G5:3 E5:3 Bb4:2 D5:4 G5:4 | C#5:3 E5:3 G5:2 Bb5:4 A5:4 | D5:8 r:4 A4:2 C5:2 | D5:12 r:4 |""",
     "Gm7 C7 Fmaj7 Bb6 Em7b5 A7 Dm Dm", [HALF] * 7 + [FILL], SLAP, PADS, "run"),
])

CLEAR = (7, 1, [
    ("""D5:2 F#5:2 A5:2 D6:4 C#6:2 D6:4 | D6:3 F6:3 D6:2 E6:4 G6:4 | F#6:14 r:2 |""",
     "D Bb/C D", [BUSY, FILL, STOP], DRIVE, SKIPS, "third"),
    ("""B4:2 D5:2 F#5:4 r:2 D5:2 B4:4 | C#5:2 E5:2 A5:4 r:2 E5:2 C#5:4 | D5:3 F#5:3 A5:2 F#5:4 D5:4 | r:16 |""",
     "Gmaj7 A6 D6 D6", [STRAIGHT] * 3 + [BUSY], SLAP, STABS, "echo"),
])


def chord(name):
    root, kind = pitch_class(name)
    return root, CHORDS[kind]


def near(value, low):
    """The pitch class `value` in the octave that starts at `low`."""
    return low + (value - low) % 12


class Score:
    """Every part of a song as (start, length, midi, ...) in frames."""

    def __init__(self, song):
        self.step, loop, sections = song
        self.lead, self.second, self.bass, self.comp, self.drums = [], [], [], [], []
        step, bar = self.step, 0
        for number, (text, names, beats, bass, rhythm, second) in enumerate(sections):
            notes, length = melody(text)
            if number == loop:
                self.loop = bar * BAR * step
            names = names.split()
            assert length == len(names) * BAR == len(beats) * BAR, (length, len(names), len(beats))
            halves = [part for name in names for part in (name.split("/") * 2)[:2]]
            tones = lambda at: chord(halves[at // 8])
            base = bar * BAR
            for at, size, midi in notes:
                # A note leaves a gap before the next so that each one speaks.
                frames = size * step - (2 if size > 1 else 1)
                self.lead.append(((base + at) * step, frames, midi))
                if second == "echo":
                    self.second.append(((base + at + 3) * step, frames, midi, 0))
                elif second == "third":
                    root, kind = tones(at)
                    below = max(near(root + tone, midi - 14) for tone in kind if near(root + tone, midi - 14) <= midi - 3)
                    self.second.append(((base + at) * step, frames, below, 1))
            if second == "run":
                for at in range(0, length, 2):
                    root, kind = tones(at)
                    order = (0, 2, 1, 3, 2, 1, 3, 2)[at // 2 % 8]
                    self.second.append(((base + at) * step, 2 * step - 2, near(root + kind[order], 69), 2))
            for at in range(length):
                root, kind = tones(at)
                offset = bass[at % BAR]
                if offset is not None:
                    if offset in (3, 6) and kind[1] == 4:
                        offset += 1
                    if offset == 7:
                        offset = kind[2]
                    self.bass.append(((base + at) * step, step - 1 + (at % 2 == 0) * 3, near(root, 28) + offset))
                size = rhythm.get(at % BAR)
                if size:
                    # The third and the seventh say which chord it is.
                    self.comp.append(((base + at) * step, size * step - 1, near(root + kind[1], 62), near(root + kind[3], 66)))
                    if size > 8 and halves[at // 8] != halves[at // 8 + 1]:
                        raise ValueError("a pad cannot change chord")
                beat = beats[at // BAR][at % BAR]
                if beat != ".":
                    self.drums.append(((base + at) * step, beat))
            bar += len(names)
        self.length = bar * BAR * step
        # An echo that crosses the end sounds after the loop.
        self.second = sorted(n if n[0] < self.length else (n[0] - self.length + self.loop, *n[1:]) for n in self.second)


def play(notes, length):
    """For each frame, the note that sounds and its age, or None."""
    frames = [None] * length
    for index, note in enumerate(notes):
        end = min(note[0] + note[1], notes[index + 1][0] if index + 1 < len(notes) else length, length)
        for frame in range(note[0], end):
            frames[frame] = (note, frame - note[0])
    return frames


def hertz(midi):
    return 440 * 2 ** ((midi - 69) / 12)


def vibrato(age):
    """In semitones, once a note has been held."""
    return 0 if age < 20 else min(1, (age - 20) / 16) * 0.16 * math.sin((age - 20) * 2 * math.pi / 10)


def save(name, chip, log, clock_at, clock, score, loop_at):
    header = bytearray(256)
    header[:4] = b"Vgm "
    struct.pack_into("<III", header, 4, 256 + len(log) - 4, 0x161, clock if clock_at == 0x0C else 0)
    struct.pack_into("<IIII", header, 0x18, score.length * 735, 256 + loop_at - 0x1C, (score.length - score.loop) * 735, 60)
    struct.pack_into("<I", header, clock_at, clock)
    if chip == "sms":
        struct.pack_into("<HBB", header, 0x28, 9, 16, 0)
    struct.pack_into("<I", header, 0x34, 256 - 0x34)
    folder = HERE.parent / "assets/music"
    folder.mkdir(exist_ok=True)
    (folder / f"{name}.{chip}.vgz").write_bytes(gzip.compress(bytes(header) + bytes(log), mtime=0))


# FM patches in fm.py's form: feedback and two modulator and carrier pairs, each operator with its frequency multiple,
# total level, attack, decay, sustain rate, and sustain level with release.
LEAD = (5, [(1, 27, 31, 9, 0, 0x26), (1, 0, 28, 8, 2, 0x18), (2, 34, 31, 12, 0, 0x36), (1, 7, 26, 8, 2, 0x18)])
GLASS = (2, [(4, 38, 31, 14, 5, 0x57), (1, 0, 31, 12, 7, 0x37), (7, 48, 31, 17, 8, 0x67), (2, 12, 31, 14, 8, 0x47)])
TINE = (3, [(14, 46, 31, 18, 8, 0x68), (1, 0, 31, 9, 6, 0x36), (1, 34, 31, 12, 4, 0x46), (1, 4, 31, 10, 6, 0x36)])
SLAPPED = (6, [(1, 22, 31, 15, 6, 0x49), (1, 0, 31, 9, 5, 0x29), (3, 24, 31, 20, 10, 0x69), (1, 5, 31, 13, 6, 0x39)])
KIT = {"K": HITS[8], "S": HITS[4], "g": (HITS[4][0], HITS[4][1] + 13, HITS[4][2] + 13, 9), "h": HITS[2]}


def mega_drive(name, score):
    log = bytearray()
    lead, bass = Voice(log, 0, LEAD, 0xC0, 19), Voice(log, 2, SLAPPED, 0xC0, 8)
    second = Voice(log, 1, GLASS, 0x80, 13)
    comp = [Voice(log, 3, TINE, 0x40, 17), Voice(log, 4, TINE, 0x80, 17)]
    drum = Voice(log, 5, DRUM, 0xC0, 7)
    parts = [play(part, score.length) for part in (score.lead, score.second, score.bass, score.comp)]
    beats, hit, start, loop_at = dict(score.drums), None, 0, 0
    for frame in range(score.length):
        looped = frame == score.loop
        if looped:
            loop_at = len(log)
        tune, other, low, chords = (part[frame] for part in parts)

        def sing(voice, sound, midi, volume):
            if sound is None:
                voice.play(None, 0, False, looped)
            else:
                voice.play(pitch(hertz(midi)), volume, sound[1] == 0, looped)

        sing(lead, tune, tune and tune[0][2] + vibrato(tune[1]), 12)
        # The echo is softer than a part of its own.
        sing(second, other, other and other[0][2], other and (6, 11, 9)[other[0][3]])
        sing(bass, low, low and low[0][2], 12)
        for voice, tone in zip(comp, (2, 3)):
            sing(voice, chords, chords and chords[0][tone], 12)
        if frame in beats:
            hit, start = KIT[beats[frame]], frame
        if hit and not drum.drum(hit, frame - start):
            hit = None
        log.append(0x62)
    log.append(0x66)
    save(name, "md", log, 0x2C, YM, score, loop_at)


def three_voices(score):
    """The parts that fit in three tones: the second voice yields to the chords, broken into sixteenths, in its gaps."""
    second = [(at, size, midi, (6, 8, 7)[kind]) for at, size, midi, kind in score.second]
    busy = play(score.second, score.length)
    for at, size, third, seventh in score.comp:
        for index, start in enumerate(range(at, at + size, 4)):
            if not any(busy[start:min(start + 4, score.length)]):
                second.append((start, 4, (third, seventh)[index % 2], 7))
    return play(score.lead, score.length), play(sorted(second), score.length), play(score.bass, score.length)


def level(sound, top):
    """The volume, from 0 to 15, of a note that starts at `top` and settles at about two thirds."""
    return 0 if sound is None else max(top * 2 // 3, top - sound[1] // 4)


# Noise for each beat: how many frames it lasts, its first volume and the pitch on each chip.
BEATS = {"K": (4, 12, 13, 0x64, 2), "S": (8, 11, 6, 0x41, 1), "g": (4, 5, 6, 0x41, 1), "h": (3, 5, 1, 0x10, 0)}


def noise(score):
    frames = [None] * score.length
    for at, beat in score.drums:
        length = BEATS[beat][0]
        for age in range(length):
            if at + age < score.length:
                frames[at + age] = (beat, age, BEATS[beat][1] * (length - age) // length)
    return frames


class Chip:
    """A log that writes a register only when its value changes, and all of them again where the song loops."""

    def __init__(self, command):
        self.command, self.log, self.values = command, bytearray(), {}

    def put(self, register, value, force=False):
        if force or self.values.get(register) != value:
            self.values[register] = value
            self.log.extend((self.command, register, value))


def nes(name, score):
    chip, loop_at = Chip(0xB4), 0
    for register, value in ((0x15, 0x0F), (0x01, 8), (0x05, 8)):
        chip.put(register, value)
    lead, second, bass = three_voices(score)
    hiss = noise(score)
    for frame in range(score.length):
        looped = frame == score.loop
        if looped:
            loop_at = len(chip.log)
            chip.values.clear()
        for base, sound, top, duty in ((0, lead[frame], 10, 0x80), (4, second[frame], second[frame] and second[frame][0][3], 0x40)):
            chip.put(base, duty | 0x30 | level(sound, top))
            if sound:
                bend = vibrato(sound[1]) if base == 0 else 0
                timer = round(1789773 / (16 * hertz(sound[0][2] + bend))) - 1
                chip.put(base + 2, timer & 255)
                chip.put(base + 3, 8 | timer >> 8)
        sound, beat = bass[frame], hiss[frame]
        midi = sound and sound[0][2] + 12
        # A falling triangle gives the kick its body.
        if beat and beat[0] == "K" and beat[1] < 3:
            midi = (57, 50, 43)[beat[1]]
        chip.put(8, 0xFF if midi else 0x80)
        if midi:
            timer = round(1789773 / (32 * hertz(midi))) - 1
            chip.put(0x0A, timer & 255)
            chip.put(0x0B, 8 | timer >> 8, chip.values.get("on") != True)
        elif chip.values.get("on") != False:
            chip.put(0x0B, chip.values.get(0x0B, 8), True)
        chip.values["on"] = bool(midi)
        chip.put(0x0C, 0x30 | (beat[2] if beat else 0))
        if beat:
            chip.put(0x0E, BEATS[beat[0]][2])
            chip.put(0x0F, 8, beat[1] == 0)
        chip.log.append(0x62)
    chip.log.append(0x66)
    save(name, "nes", chip.log, 0x84, 1789773, score, loop_at)


def game_boy(name, score):
    chip, loop_at = Chip(0xB3), 0
    # A sawtooth, which a small speaker plays better than a round bass.
    wave = bytes(255 - 17 * i for i in range(16))

    def setup():
        for register, value in ((0x16, 0x80), (0x14, 0x77), (0x15, 0xFF), (0, 0), (0x0A, 0)):
            chip.put(register, value, True)
        for index, value in enumerate(wave):
            chip.put(0x20 + index, value, True)
        chip.put(0x0A, 0x80, True)

    setup()
    lead, second, bass = three_voices(score)
    hiss = noise(score)
    for frame in range(score.length):
        looped = frame == score.loop
        if looped:
            loop_at = len(chip.log)
            chip.values.clear()
        for base, sound, duty in ((1, lead[frame], 0x80), (6, second[frame], 0x40)):
            on = chip.values.get(("on", base))
            if sound:
                start = sound[1] == 0 or on is None
                bend = vibrato(sound[1]) if base == 1 else 0
                period = 2048 - round(131072 / hertz(sound[0][2] + bend))
                if start:
                    top = 10 if base == 1 else sound[0][3]
                    chip.put(base, duty, True)
                    chip.put(base + 1, top << 4 | 5, True)
                chip.put(base + 2, period & 255)
                chip.put(base + 3, (0x80 if start else 0) | period >> 8, start)
                chip.values[base + 3] = period >> 8
            elif on is not False:
                chip.put(base + 1, 8, True)
                chip.put(base + 3, 0x80, True)
            chip.values["on", base] = bool(sound)
        sound = bass[frame]
        on = chip.values.get("bass")
        if sound:
            start = sound[1] == 0 or not on
            period = 2048 - round(65536 / hertz(sound[0][2] + 12))
            chip.put(0x0C, 0x20)
            chip.put(0x0D, period & 255)
            chip.put(0x0E, (0x80 if start and not on else 0) | period >> 8, start)
        elif on is not False:
            chip.put(0x0C, 0, True)
        chip.values["bass"] = bool(sound)
        beat = hiss[frame]
        if beat and beat[1] == 0:
            chip.put(0x11, BEATS[beat[0]][1] << 4 | 1, True)
            chip.put(0x12, BEATS[beat[0]][3], True)
            chip.put(0x13, 0x80, True)
        elif looped:
            chip.put(0x11, 8, True)
            chip.put(0x13, 0x80, True)
        chip.log.append(0x62)
    chip.log.append(0x66)
    save(name, "gb", chip.log, 0x80, 4194304, score, loop_at)


def master_system(name, score):
    log, values, loop_at = bytearray(), {}, 0

    def put(key, data):
        if values.get(key) != data:
            values[key] = data
            for value in data:
                log.extend((0x50, value))

    lead, second, bass = three_voices(score)
    hiss = noise(score)
    for frame in range(score.length):
        if frame == score.loop:
            loop_at = len(log)
            values.clear()
        voices = ((lead[frame], 13, 0), (second[frame], second[frame] and second[frame][0][3] + 1, 0), (bass[frame], 13, 12))
        for channel, (sound, top, lift) in enumerate(voices):
            if sound:
                midi = sound[0][2] + lift + (vibrato(sound[1]) if channel == 0 else 0)
                # The chip goes no lower than 109 Hz.
                while hertz(midi) < 110:
                    midi += 12
                period = round(3579545 / (32 * hertz(midi)))
                put(channel, (0x80 | channel << 5 | period & 15, period >> 4))
            volume = level(sound, top)
            put((channel, "volume"), (0x90 | channel << 5 | (min(15, round(10 * math.log10(15 / volume))) if volume else 15),))
        beat = hiss[frame]
        if beat:
            put("noise", (0xE4 | BEATS[beat[0]][4],))
        volume = min(15, beat[2] + 3) if beat else 0
        put("noise volume", (0xF0 | (min(15, round(10 * math.log10(15 / volume))) if volume else 15),))
        log.append(0x62)
    log.append(0x66)
    save(name, "sms", log, 0x0C, 3579545, score, loop_at)


if __name__ == "__main__":
    for title, song in (("hills", HILLS), ("cave", CAVE), ("clear", CLEAR)):
        music = Score(song)
        for write in (mega_drive, nes, game_boy, master_system):
            write(title, music)
        print(title, f"{music.length / 60:.1f} s, repeats from {music.loop / 60:.1f} s")
