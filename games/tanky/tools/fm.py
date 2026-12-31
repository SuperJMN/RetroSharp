"""The YM2612 voices of music.py. An FM patch is its feedback and two modulator and carrier pairs, each operator with its
frequency multiple, total level, attack, decay, sustain rate, and sustain level with release."""

import math

YM = 7_670_454

# High feedback for the noise burst. The other pair adds the drum body.
DRUM = (7, [(13, 0, 31, 0, 0, 15), (7, 0, 31, 0, 0, 15),
            (2, 27, 31, 19, 0, 0x8F), (1, 0, 31, 0, 0, 15)])
# Noise period: (pitch sweep in Hz, noise level, body level, decay per frame).
HITS = {
    2: ((620, 480, 440), 8, 53, 10),
    4: ((350, 235, 190), 2, 6, 6),
    8: ((180, 103, 70, 55), 9, 0, 7),
}


def pitch(hz):
    for block in range(8):
        number = round(hz * 144 * 2**(21 - block) / YM)
        if number < 2048:
            return block << 11 | number
    raise ValueError(f"Pitch out of range: {hz} Hz")


class Voice:
    def __init__(self, out, index, patch, pan, level):
        self.out = out
        self.bank, self.channel = divmod(index, 3)
        self.key = self.bank * 4 + self.channel
        self.note = self.volume = None
        self.level = level
        self.patch = patch
        feedback, operators = patch
        self.write(0xB0, feedback * 8 + 4)
        self.write(0xB4, pan)
        for offset, op in zip((0, 8, 4, 12), operators):
            for reg, value in zip(range(0x30, 0x90, 16), op):
                if reg == 0x40 and offset >= 8:
                    value += level
                self.write(reg + offset, value)

    def write(self, reg, value):
        self.out.extend((0x52 + self.bank, reg + self.channel, value))

    def drum(self, hit, age):
        sweep, noise, body, decay = hit
        if age == 0 or age * decay >= 48:
            self.out.extend((0x52, 0x28, self.key))
        if age * decay >= 48:
            return False
        note = pitch(sweep[min(age, len(sweep) - 1)])
        self.write(0xA4, note >> 8)
        self.write(0xA0, note & 255)
        self.write(0x48, self.level + noise + age * decay)
        self.write(0x4C, self.level + body + age * decay)
        if age == 0:
            self.out.extend((0x52, 0x28, 0xF0 | self.key))
        return True

    def play(self, note, volume, attack, loop):
        if self.note is not None and (not volume or attack):
            self.out.extend((0x52, 0x28, self.key))
        if not volume:
            self.note = None
            return
        if loop or note != self.note:
            self.write(0xA4, note >> 8)
            self.write(0xA0, note & 255)
        if loop or volume != self.volume:
            attenuation = round(20 * math.log10(12 / volume) / 0.75)
            for reg, op in ((0x48, 1), (0x4C, 3)):
                self.write(reg, self.level + self.patch[1][op][1] + attenuation)
        if self.note is None or attack:
            self.out.extend((0x52, 0x28, 0xF0 | self.key))
        self.note, self.volume = note, volume
