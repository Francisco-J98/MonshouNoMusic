#!/usr/bin/env python3
"""Graba lo que suena en la app real (dentro de Godot, sin tarjeta de sonido) y lo compara con el original.

  python3 playback.py <ejecutable de Godot 4.8 .NET> [--pulse] [--keep DIR]

Una grabación continua se corta en varias pistas FLAC y WAV. Si la app las encadena sin huecos y sin tocar el
sonido, la mezcla grabada es la grabación original, muestra a muestra, también en las uniones. MP3 y Ogg Vorbis se
comparan con lo que decodifica FFmpeg. Una segunda pasada mide el fundido entre pistas.

Sin --pulse se usa el audio simulado de Godot, que va algo más lento que el reloj: la unión entre pistas WAV, que se
calcula con el reloj, solo es representativa con --pulse (un servidor PulseAudio en marcha, vale con un null-sink).
"""
import argparse
import os
import re
import subprocess
import sys
import tempfile
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parents[2]
RATE = 44100
failures = 0


def check(ok, what):
    global failures
    failures += not ok
    print(("  bien   " if ok else "  FALLO  ") + what)


def signal(seconds, seed, level=0.2):
    """Notas que cambian y algo de ruido, distinto en cada canal: cualquier corte o desfase se nota."""
    rng = np.random.default_rng(seed)
    n = int(seconds * RATE)
    t = np.arange(n) / RATE
    x = np.zeros((n, 2))
    for _ in range(6):
        f, drift, phase = rng.uniform(80, 3000), rng.uniform(-40, 40), rng.uniform(0, 6, 2)
        x += np.sin(2 * np.pi * (f * t + drift * t * t / 2)[:, None] + phase) / 6
    x = level * (x + 0.1 * rng.standard_normal((n, 2)))
    return np.round(np.clip(x, -1, 1) * 32767).astype("<i2")


def encode(pcm, path, *codec):
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-f", "s16le", "-ar", str(RATE), "-ac", "2", "-i", "-", *codec, "-metadata", f"track={int(path.stem)}",
                    "-metadata", f"title={path.stem}", str(path)], input=pcm.tobytes(), check=True)


def decode(path):
    raw = subprocess.run(["ffmpeg", "-v", "error", "-i", str(path), "-f", "f32le", "-ac", "2", "-ar", str(RATE), "-"], check=True, capture_output=True).stdout
    return np.frombuffer(raw, "<f4").reshape(-1, 2)


def play(godot, tmp, driver, name, crossfade, tracks):
    home = tmp / name
    music = home / "Music"
    music.mkdir(parents=True)
    for i, (pcm, extension, codec) in enumerate(tracks, 1):
        encode(pcm, music / f"{i:02}{extension}", *codec)
    out = home / "out.f32"
    env = {**os.environ, "HOME": str(home), "XDG_MUSIC_DIR": str(music), "XDG_DATA_HOME": str(home / "data"), "XDG_CONFIG_HOME": str(home / "config")}
    r = subprocess.run([godot, "--display-driver", "headless", "--audio-driver", driver, "--path", str(ROOT), "res://scenes/Diagnostics/PlaybackCaptureTest.tscn", "--", str(out), str(crossfade)],
                       env=env, capture_output=True, text=True, timeout=200)
    log = r.stdout + r.stderr
    (home / "log.txt").write_text(log)
    result = re.search(r"CAPTURA (OK|FALLO).*", log)
    check(r.returncode == 0 and result is not None, f"{name}: {result[0] if result else 'sin resultado: ' + log[-600:]}")
    return np.fromfile(out, "<f4").reshape(-1, 2) if out.exists() else np.zeros((0, 2)), music


def locate(recording, reference):
    """Posición de la referencia en la grabación por correlación cruzada."""
    probe = reference[RATE // 2:RATE // 2 + 2 * RATE, 0]
    size = 1 << int(np.ceil(np.log2(len(recording) + len(probe))))
    c = np.fft.irfft(np.fft.rfft(recording[:, 0], size) * np.conj(np.fft.rfft(probe, size)), size)[:len(recording)]
    return int(np.argmax(c)) - RATE // 2


def compare(recording, reference, name, exact, pad=0.15):
    at = locate(recording, reference)
    got = recording[max(at, 0):at + len(reference)]
    want = reference[max(-at, 0):][:len(got)]
    edge = RATE // 10  # sin el principio ni el final, donde la app puede aplicar una rampa contra chasquidos
    edge += int(pad * RATE)  # y sin lo que puede solaparse con las pistas vecinas
    stop = len(want) - edge
    error = np.abs(got - want)[edge:stop]
    whole = len(got) == len(reference)
    length = f"{len(want) / RATE:.2f} s desde el fotograma {at}"
    if exact:
        check(whole and error.max() <= 2 ** -16, f"{name}: {length}, diferencia máxima {error.max():.1e} (medio paso de 16 bits = 1.5e-05)")
    else:
        noise = 10 * np.log10(np.mean(want[edge:stop] ** 2) / max(np.mean(error ** 2), 1e-20))
        check(whole and noise > 60, f"{name}: {length}, señal/diferencia {noise:.0f} dB frente a FFmpeg")
    return at


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("godot")
    p.add_argument("--pulse", action="store_true", help="salida real por PulseAudio en vez del audio simulado")
    p.add_argument("--keep", type=Path, help="directorio nuevo donde conservar grabaciones y registros")
    args = p.parse_args()
    driver = "PulseAudio" if args.pulse else "Dummy"
    with tempfile.TemporaryDirectory() as scratch:
        tmp = args.keep or Path(scratch)
        a, b = signal(9, 1), signal(6, 2)
        flac, wav = (".flac", ["-c:a", "flac"]), (".wav", ["-c:a", "pcm_s16le"])
        tracks = [(a[:100_003], *flac), (a[100_003:250_001], *flac), (a[250_001:], *flac), (b[:120_007], *wav), (b[120_007:], *wav),
                  (signal(5, 3), ".mp3", ["-c:a", "libmp3lame", "-b:a", "192k"]), (signal(5, 4), ".ogg", ["-c:a", "libvorbis", "-q:a", "6"])]
        recording, music = play(args.godot, tmp, driver, "seguidas", 0, tracks)
        if len(recording):
            compare(recording, a / np.float32(32768), "3 FLAC cortados de una toma", exact=True, pad=0)
            first, second = b[:120_007] / np.float32(32768), b[120_007:] / np.float32(32768)
            at = [compare(recording, x, f"WAV {i}", exact=True) for i, x in enumerate((first, second), 1)]
            gap = 1000 * (at[1] - at[0] - len(first)) / RATE
            check(abs(gap) < 25 or not args.pulse, f"unión entre WAV: {abs(gap):.1f} ms de {'silencio' if gap > 0 else 'solape'}")
            compare(recording, decode(music / "06.mp3"), "MP3", exact=False)
            compare(recording, decode(music / "07.ogg"), "Ogg Vorbis", exact=False)

        c, d = signal(6, 5), signal(6, 6)
        recording, _ = play(args.godot, tmp, driver, "fundido", 2, [(c, *flac), (d, *flac)])
        if len(recording):
            start, second = locate(recording, c / np.float32(32768)), locate(recording, d / np.float32(32768))
            overlap = 6 - (second - start) / RATE
            check(1.7 < overlap < 2.3, f"fundido de 2 s: las pistas se solapan {overlap:.2f} s")
            window = recording[start + RATE // 2:second + 6 * RATE - RATE // 2]
            blocks = window[:len(window) // 2205 * 2205].reshape(-1, 2205 * 2)
            level = 20 * np.log10(np.sqrt((blocks ** 2).mean(axis=1)))
            check(level.max() - level.min() < 6, f"nivel durante todo el recorrido: de {level.min():.1f} a {level.max():.1f} dB, sin huecos")
    print("sin fallos" if not failures else f"{failures} fallos")
    return failures != 0


if __name__ == "__main__":
    sys.exit(main())
