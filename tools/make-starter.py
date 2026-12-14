# Makes the starter sounds in src/Kazoo/Starter. Everything is synthesized here, so there is nothing to license.
# Needs numpy and scipy:  python tools/make-starter.py

import json
import pathlib

import numpy as np
from scipy.io import wavfile
from scipy.signal import butter, lfilter, sosfilt

RATE = 44100
OUT = pathlib.Path(__file__).resolve().parent.parent / 'src' / 'Kazoo' / 'Starter'
rng = np.random.default_rng(7)


def t(seconds):
    return np.arange(int(seconds * RATE)) / RATE


def phase(freq):
    return 2 * np.pi * np.cumsum(freq) / RATE


def saw(freq, harmonics=28):
    p = phase(freq)
    top = np.max(freq)
    return sum(np.sin(k * p) / k for k in range(1, harmonics + 1) if k * top < RATE * 0.45) * 0.6


def band(x, low, high, order=2):
    return sosfilt(butter(order, [low, high], 'bandpass', fs=RATE, output='sos'), x)


def low(x, hz, order=2):
    return sosfilt(butter(order, hz, 'lowpass', fs=RATE, output='sos'), x)


def high(x, hz, order=2):
    return sosfilt(butter(order, hz, 'highpass', fs=RATE, output='sos'), x)


def noise(seconds):
    return rng.standard_normal(int(seconds * RATE))


def env(n, attack, decay=None, release=0.02):
    e = np.ones(n)
    a = max(1, int(attack * RATE))
    e[:a] = np.linspace(0, 1, a)
    if decay:
        e *= np.exp(-np.arange(n) / RATE / decay)
    r = max(1, int(release * RATE))
    e[-r:] *= np.linspace(1, 0, r)
    return e


def place(total, *parts):
    out = np.zeros(int(total * RATE))
    for at, x in parts:
        i = int(at * RATE)
        x = x[:max(0, len(out) - i)]
        out[i:i + len(x)] += x
    return out


def room(x, seconds=0.5, wet=0.2):
    n = int(seconds * RATE)
    tail = rng.standard_normal(n) * np.exp(-np.arange(n) / RATE / (seconds / 5))
    tail = low(tail, 5000)
    size = len(x) + n
    y = np.fft.irfft(np.fft.rfft(x, size) * np.fft.rfft(tail, size), size)
    y *= np.max(np.abs(x)) / (np.max(np.abs(y)) + 1e-9)
    return np.pad(x, (0, n)) * (1 - wet) + y * wet


def save(name, x, peak=0.89):
    x = np.asarray(x) - np.mean(x)
    x = x / np.max(np.abs(x)) * peak
    wavfile.write(OUT / name, RATE, (x * 32767).astype(np.int16))


def airhorn():
    def blast(seconds):
        n = t(seconds)
        bend = 1 - 0.10 * np.exp(-n / 0.018) - 0.05 * np.clip((n - seconds + 0.09) / 0.09, 0, 1)
        x = sum(saw(f * bend * np.ones_like(n), 40) for f in (466, 470, 587, 698, 932))
        x = np.tanh(x * 1.6) + 0.06 * band(noise(seconds)[:len(n)], 1500, 7000)
        return band(x, 380, 6500) * env(len(n), 0.006, release=0.05)
    return room(place(1.75, (0, blast(0.17)), (0.21, blast(0.15)), (0.40, blast(0.15)), (0.60, blast(1.1))), 0.5, 0.14)


def drum(freq, seconds, snap, body):
    n = t(seconds)
    tone = np.sin(phase(freq * (1 + 0.9 * np.exp(-n / 0.012)))) * np.exp(-n / body)
    return tone + snap * noise(seconds) * np.exp(-n / 0.03)


def cymbal(seconds):
    n = t(seconds)
    metal = sum(np.sign(np.sin(2 * np.pi * f * n)) for f in (317, 451, 563, 733, 871, 1129))
    x = high(metal * 0.12 + noise(seconds) * 0.8, 5200)
    return x * env(len(n), 0.002, seconds / 4.2)


def snare(seconds=0.25):
    n = t(seconds)
    return (np.sin(phase(195 * (1 + 0.5 * np.exp(-n / 0.01)))) * np.exp(-n / 0.06) + 0.9 * high(noise(seconds), 1400) * np.exp(-n / 0.07))


def rimshot():
    return room(place(1.9, (0, snare() * 0.9), (0.17, drum(120, 0.35, 0.15, 0.12) * 1.1), (0.40, snare() * 0.35), (0.42, cymbal(1.45) * 1.2), (0.42, drum(70, 0.4, 0.1, 0.12))), 0.35, 0.12)


def trombone():
    parts, at = [], 0
    for i, (freq, seconds) in enumerate(((311, 0.36), (294, 0.36), (277, 0.36), (262, 1.5))):
        n = t(seconds)
        bend = 1 - 0.035 * np.exp(-n / 0.04)
        if i == 3:
            bend *= 1 + 0.028 * np.sin(2 * np.pi * 5.2 * n) * np.clip(n / 0.3, 0, 1) - 0.06 * np.clip((n - 0.8) / 0.7, 0, 1)
        x = saw(freq * bend, 24)
        wah = 600 + 1300 * np.exp(-((n - 0.07) / 0.09) ** 2)
        # moving filter: blend a dark and a bright version
        mix = (wah - 600) / 1300
        y = low(x, 900) * (1 - mix) + low(x, 2600) * mix
        parts.append((at, y * env(len(n), 0.025, release=0.07 if i < 3 else 0.35)))
        at += seconds + 0.03
    return room(place(at + 0.05, *parts), 0.6, 0.16)


def kazoo():
    parts, at = [], 0
    for freq, seconds in ((392, 0.13), (392, 0.13), (440, 0.13), (392, 0.2), (523, 0.2), (494, 0.5)):
        n = t(seconds)
        f = freq * (1 - 0.07 * np.exp(-n / 0.025)) * (1 + 0.012 * np.sin(2 * np.pi * 6.5 * n) * np.clip(n / 0.15, 0, 1))
        hum = np.sin(phase(f)) + 0.5 * np.sin(2 * phase(f)) + 0.3 * np.sin(3 * phase(f))
        buzz = np.sign(hum) * np.abs(hum) ** 0.3
        x = band(buzz, 500, 5200) + 0.6 * band(buzz, 1500, 2800) + 0.25 * low(hum, 900)
        parts.append((at, x * env(len(n), 0.012, release=0.04)))
        at += seconds + 0.02
    return place(at, *parts)


def boing():
    n = t(1.1)
    wobble = np.exp(-n / 0.35)
    f = 150 + 95 * np.sin(2 * np.pi * (10 * n - 2.2 * n ** 2)) * wobble + 130 * np.exp(-n / 0.05)
    x = np.sin(phase(f)) + 0.45 * np.sin(2.76 * phase(f)) + 0.3 * np.sin(5.4 * phase(f)) * np.exp(-n / 0.15)
    return x * env(len(n), 0.002, 0.33)


def correct():
    def bell(freq, seconds):
        n = t(seconds)
        return (np.sin(2 * np.pi * freq * n) + 0.35 * np.sin(2 * np.pi * freq * 2.0 * n) * np.exp(-n / 0.15) + 0.18 * np.sin(2 * np.pi * freq * 4.1 * n) * np.exp(-n / 0.05)) * env(len(n), 0.002, 0.28)
    return place(1.2, (0, bell(1047, 0.5)), (0.11, bell(1568, 1.05)))


def wrong():
    def buzz(seconds):
        n = t(seconds)
        x = saw(116.5 * np.ones_like(n), 40) + saw(155.6 * np.ones_like(n), 40)
        return low(np.tanh(x * 2), 3200) * env(len(n), 0.004, release=0.02)
    return place(0.95, (0, buzz(0.2)), (0.27, buzz(0.65)))


def crickets():
    out = np.zeros(int(4.2 * RATE))
    for base, start, gain in ((4350, 0.1, 1), (4720, 0.42, 0.5), (4130, 0.95, 0.3)):
        at = start
        while at < 3.9:
            for k in range(4):
                n = t(0.022)
                chirp = np.sin(2 * np.pi * base * n + 0.4 * np.sin(2 * np.pi * 90 * n)) * np.sin(np.pi * n / 0.022) ** 2
                i = int((at + k * 0.034) * RATE)
                out[i:i + len(chirp)] += chirp[:len(out) - i] * gain * (0.7 + 0.1 * k)
            at += 0.62 + rng.uniform(-0.05, 0.08)
    return room(out, 0.5, 0.25) + 0.004 * low(noise(4.7), 900)[:int(4.2 * RATE) + int(0.5 * RATE)]


def drumroll():
    parts, at = [], 0
    while at < 2.2:
        parts.append((at, snare(0.16) * (0.25 + 0.5 * at / 2.2) * rng.uniform(0.85, 1.1)))
        at += 0.043 + rng.uniform(-0.003, 0.003)
    parts += [(2.32, snare(0.3) * 1.4), (2.32, cymbal(1.4) * 1.4), (2.32, drum(62, 0.5, 0.1, 0.16) * 1.5)]
    return room(place(3.75, *parts), 0.4, 0.15)


def dramatic():
    def hit(freqs, seconds, decay):
        n = t(seconds)
        x = sum(saw(f * (1 + 0.004 * np.sin(2 * np.pi * 5.5 * n + i)), 20) for i, f in enumerate(freqs))
        x = low(x, 2200) * env(len(n), 0.008, decay, 0.2)
        return x + 2.2 * np.pad(drum(48, 0.6, 0.05, 0.2), (0, max(0, len(n) - int(0.6 * RATE))))[:len(n)]
    return room(place(3.1, (0, hit((98, 147, 196, 233), 0.5, 0.3)), (0.5, hit((92.5, 139, 185, 220), 0.5, 0.3)), (1.0, hit((73.4, 110, 147, 208, 294), 2.1, 0.8))), 1.1, 0.28)


def scratch():
    n = t(0.62)
    speed = np.interp(n, [0, 0.06, 0.16, 0.22, 0.34, 0.46, 0.62], [1, 3.4, 0.3, 2.6, 4.2, 1.2, 0.1])
    groove = low(noise(4), 3000) * 0.8 + saw(220 * np.ones(int(4 * RATE)), 12) * 0.5
    position = np.cumsum(speed)
    x = np.interp(position, np.arange(len(groove)), groove)
    return (band(x, 350, 7000) + 0.25 * band(noise(0.62), 1500, 6000) * speed / 4) * env(len(n), 0.004, release=0.06)


def applause():
    out = np.zeros(int(3.4 * RATE))
    for _ in range(26):
        tone, at, pace, gain = rng.uniform(700, 1900), rng.uniform(0, 0.35), rng.uniform(0.17, 0.27), rng.uniform(0.35, 1)
        while at < 3.2:
            n = t(0.05)
            clap = band(noise(0.05), tone * 0.7, tone * 1.6) * np.exp(-n / 0.008)
            i = int(at * RATE)
            out[i:i + len(clap)] += clap[:len(out) - i] * gain
            at += pace * rng.uniform(0.9, 1.1)
    shape = np.interp(np.arange(len(out)) / RATE, [0, 0.25, 2.2, 3.4], [0.3, 1, 0.9, 0])
    return room(out * shape, 0.5, 0.25)


def boom():
    n = t(1.5)
    fall = 46 + 70 * np.exp(-n / 0.045)
    body = np.tanh(np.sin(phase(fall)) * 3.2) * np.exp(-n / 0.42)
    thud = low(noise(1.5), 420) * np.exp(-n / 0.05) * 2.2
    knock = np.sin(phase(150 + 260 * np.exp(-n / 0.02))) * np.exp(-n / 0.06)
    return room((body + thud + 0.8 * knock) * env(len(n), 0.001, release=0.1), 2.2, 0.34)


SOUNDS = [
    ('airhorn', 'Airhorn', '📯', 'tangerine', airhorn),
    ('rimshot', 'Ba dum tss', '🥁', 'lemon', rimshot),
    ('trombone', 'Sad trombone', '😞', 'sky', trombone),
    ('kazoo', 'Kazoo', '🎉', 'rose', kazoo),
    ('crickets', 'Crickets', '🦗', 'mint', crickets),
    ('dramatic', 'Dun dun dun', '😱', 'grape', dramatic),
    ('correct', 'Correct', '✅', 'mint', correct),
    ('wrong', 'Wrong', '❌', 'tangerine', wrong),
    ('drumroll', 'Drumroll', '🪘', 'bone', drumroll),
    ('applause', 'Applause', '👏', 'lemon', applause),
    ('scratch', 'Record scratch', '💿', 'grape', scratch),
    ('boing', 'Boing', '🤸', 'sky', boing),
    ('boom', 'Boom', '💥', 'tangerine', boom),
]

if __name__ == '__main__':
    OUT.mkdir(parents=True, exist_ok=True)
    entries = []
    for file, name, emoji, color, make in SOUNDS:
        save(file + '.wav', make())
        entries.append({'file': file + '.wav', 'name': name, 'emoji': emoji, 'color': color})
    (OUT / 'starter.json').write_text(json.dumps(entries, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(f'{len(entries)} sounds in {OUT}')
