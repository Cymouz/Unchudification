"""Generates the placeholder sound cues in Unchudification/Assets/Sounds.

Standard library only. Run from the repository root:

    python tools/generate_placeholder_sounds.py

Replace any generated WAV with your own file of the same name (16-bit PCM WAV
recommended), or drop overrides into %LOCALAPPDATA%\\Unchudification\\Sounds
without rebuilding.
"""

import math
import os
import struct
import wave

SAMPLE_RATE = 44100
PEAK = 0.45  # Leave headroom; these play on top of game audio.
OUTPUT = os.path.join(os.path.dirname(__file__), "..", "Unchudification", "Assets", "Sounds")


def note(frequency, duration, decay=8.0, harmonics=((1, 1.0), (2, 0.25), (3, 0.1)), glide_to=None, attack=0.005):
    """A bell-like tone: a few harmonics with a fast attack and exponential decay."""
    count = int(SAMPLE_RATE * duration)
    samples = []
    phase = 0.0
    for index in range(count):
        t = index / SAMPLE_RATE
        progress = index / max(1, count - 1)
        current = frequency if glide_to is None else frequency + (glide_to - frequency) * progress
        phase += 2 * math.pi * current / SAMPLE_RATE
        value = sum(weight * math.sin(phase * multiple) for multiple, weight in harmonics)
        envelope = min(1.0, t / attack) * math.exp(-decay * t)
        # Short fade-out so no cue ends with a click.
        envelope *= min(1.0, (count - index) / (SAMPLE_RATE * 0.004))
        samples.append(value * envelope)
    return samples


def silence(duration):
    return [0.0] * int(SAMPLE_RATE * duration)


def mix(*tracks):
    length = max(len(track) for track in tracks)
    return [sum(track[i] for track in tracks if i < len(track)) for i in range(length)]


def offset(samples, start):
    return silence(start) + samples


def write(name, samples):
    peak = max(1e-9, max(abs(value) for value in samples))
    scale = PEAK / peak
    os.makedirs(OUTPUT, exist_ok=True)
    path = os.path.join(OUTPUT, name + ".wav")
    with wave.open(path, "wb") as file:
        file.setnchannels(1)
        file.setsampwidth(2)
        file.setframerate(SAMPLE_RATE)
        file.writeframes(b"".join(struct.pack("<h", int(value * scale * 32767)) for value in samples))
    print(f"wrote {path} ({len(samples) / SAMPLE_RATE:.2f} s)")


C4, E4, G4 = 261.63, 329.63, 392.00
C5, E5, G5, GS5, B5 = 523.25, 659.25, 783.99, 830.61, 987.77
C6, E6, G6 = 1046.50, 1318.51, 1567.98

# Attention: three quick rising notes so a challenge is noticed without looking.
write("challenge-started", mix(
    note(G5, 0.30, decay=10),
    offset(note(C6, 0.30, decay=10), 0.10),
    offset(note(E6, 0.45, decay=7), 0.20)))

# Reward: rising arpeggio landing on a held chord.
write("challenge-completed", mix(
    note(C5, 0.9, decay=4),
    offset(note(E5, 0.8, decay=4), 0.09),
    offset(note(G5, 0.7, decay=4), 0.18),
    offset(note(C6, 0.8, decay=3.5), 0.27)))

# Confirmation: a brighter, quicker arpeggio than the challenge reward.
write("calibration-succeeded", mix(
    note(E5, 0.5, decay=6),
    offset(note(GS5, 0.45, decay=6), 0.07),
    offset(note(B5, 0.45, decay=6), 0.14),
    offset(note(E6, 0.6, decay=5), 0.21)))

# Gentle "try again": two descending low notes with odd harmonics (hollow, not harsh).
hollow = ((1, 1.0), (3, 0.3), (5, 0.12))
write("calibration-failed", mix(
    note(E4, 0.28, decay=7, harmonics=hollow),
    offset(note(C4, 0.40, decay=6, harmonics=hollow), 0.22)))

# Position markers: tiny blips that glide in the direction of movement.
write("position-up", note(1100, 0.08, decay=20, glide_to=1450, harmonics=((1, 1.0), (2, 0.15))))
write("position-down", note(900, 0.08, decay=20, glide_to=680, harmonics=((1, 1.0), (2, 0.15))))

# Counted: a short bright two-note ding.
write("repetition-counted", mix(
    note(C6, 0.22, decay=14),
    offset(note(G6, 0.30, decay=11), 0.06)))

# Declined: two soft low bonks.
write("repetition-declined", mix(
    note(220, 0.09, decay=25, harmonics=hollow),
    offset(note(196, 0.12, decay=22, harmonics=hollow), 0.13)))
