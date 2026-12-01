"""Synthesises the interface sounds of Christmas mode: soft bells, written to Shirabe.Client/Assets/Sounds.

The outputs are committed; run this only after changing the sounds:  python packaging/sounds/make_sounds.py
Needs only the standard library, and writes the same bytes every time.
"""
import math
import struct
import wave
from pathlib import Path

OUTPUT = Path(__file__).resolve().parents[2] / "Shirabe.Client" / "Assets" / "Sounds"

RATE = 44100
PEAK = 10 ** (-18 / 20)  # quiet: these sit under other apps
LEAD = 0.005  # silence first, so that a device waking up does not eat the start of the note
ATTACK, TAIL = 0.004, 0.02  # fades in and out, without which a note clicks

# A bell's partials: frequency as a multiple of the note, loudness, and how much faster than the note it dies away.
PARTIALS = ((1.0, 1.0, 1.0), (2.0, 0.35, 1.6), (2.76, 0.2, 2.2), (5.4, 0.08, 3.5))

C6, E6, G6, A6, C7 = 1046.50, 1318.51, 1567.98, 1760.00, 2093.00

# name: (length in seconds, [(when the note starts, frequency, loudness, seconds to fade to a third)])
SOUNDS = {
    "navigate": (0.22, [(0.0, E6, 0.7, 0.05)]),
    "toggle": (0.15, [(0.0, A6, 0.6, 0.03)]),
    "add": (0.35, [(0.0, C6, 0.8, 0.06), (0.08, G6, 1.0, 0.07)]),
    "notify": (0.39, [(0.0, E6, 0.8, 0.07), (0.07, G6, 0.8, 0.07), (0.14, C7, 1.0, 0.08)]),
}


def render(length, notes):
    samples = [0.0] * round(length * RATE)
    for start, frequency, loudness, decay in notes:
        first = round(start * RATE)
        for i in range(first, len(samples)):
            t = (i - first) / RATE
            attack = min(1.0, t / ATTACK)
            samples[i] += loudness * attack * sum(
                level * math.exp(-t * faster / decay) * math.sin(math.tau * frequency * multiple * t)
                for multiple, level, faster in PARTIALS)

    tail = round(TAIL * RATE)
    for i in range(tail):
        samples[-1 - i] *= i / tail

    scale = PEAK / max(abs(s) for s in samples)
    return [0.0] * round(LEAD * RATE) + [s * scale for s in samples]


def main():
    OUTPUT.mkdir(parents=True, exist_ok=True)
    for name, (length, notes) in SOUNDS.items():
        samples = render(length - LEAD, notes)
        with wave.open(str(OUTPUT / f"{name}.wav"), "wb") as file:
            file.setnchannels(1)
            file.setsampwidth(2)
            file.setframerate(RATE)
            file.writeframes(struct.pack(f"<{len(samples)}h", *(round(s * 32767) for s in samples)))
        print(f"{name}.wav  {len(samples) / RATE:.3f} s")


if __name__ == "__main__":
    main()
