#!/usr/bin/env python3
"""Pruebas diferenciales: compara la aplicación con programas de referencia independientes.

  decode   decodificador FLAC  <->  libFLAC (flac) y FFmpeg, muestra a muestra, y saltos <-> lectura lineal
  read     lector de etiquetas <->  Mutagen (etiquetas) y FFprobe (duración, frecuencia, canales)
  write    escritor de etiquetas -> lo escrito se lee con Mutagen y el audio no cambia ni un bit (FFmpeg)
  corpus   FLAC hallados por el fuzzer (con los CRC corregidos): todo lo que libFLAC acepta debe sonar igual

Requiere: flac, ffmpeg, lame, oggenc y los módulos numpy y mutagen. Uso y resultados: docs/PRUEBAS_AVANZADAS.md.
"""
import argparse
import base64
import json
import random
import struct
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import mutagen
import mutagen.flac
import mutagen.id3
import mutagen.oggvorbis
import mutagen.wave
import numpy as np

ROOT = Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests/Fixtures"
DEFAULT_APP = ROOT / "tests/MonshouNoMusic.Fuzz/bin/Release/net10.0/MonshouNoMusic.Fuzz.dll"
WORKERS = 4


def run(args, **kw):
    return subprocess.run([str(a) for a in args], capture_output=True, timeout=120, **kw)


def app(dll, command, lines):
    """Ejecuta una orden de MonshouNoMusic.Fuzz repartiendo las líneas entre varios procesos."""
    chunks = [c for c in (lines[i::WORKERS] for i in range(WORKERS)) if c]

    def one(chunk):
        r = run(["dotnet", dll, *command], input="\n".join(map(str, chunk)).encode())
        if r.returncode != 0:
            raise RuntimeError(f"{command}: {r.stderr.decode()[-2000:]}")
        return r.stdout.decode().splitlines()

    with ThreadPoolExecutor(WORKERS) as pool:
        return [line for part in pool.map(one, chunks) for line in part]


def app_json(dll, command, lines):
    return {d["file"]: d for d in map(json.loads, app(dll, command, lines))}


class Report:
    def __init__(self, name):
        self.name, self.checks, self.failures = name, 0, []

    def check(self, ok, what):
        self.checks += 1
        if not ok:
            self.failures.append(what)

    def finish(self):
        print(f"{self.name}: {self.checks} comprobaciones, {len(self.failures)} diferencias")
        for f in self.failures[:25]:
            print("   -", f)
        return not self.failures


# ---------------------------------------------------------------- decodificador

def signal(rng, frames, channels, bits):
    """Señales que obligan al codificador a usar todos los tipos de subtrama."""
    top = (1 << (bits - 1)) - 1
    t = np.arange(frames)
    columns = []
    kind = rng.choice(["noise", "sine", "silence", "extremes", "walk", "wasted", "mixed", "related"])
    base = None
    for c in range(channels):
        k = rng.choice(["noise", "sine", "silence", "extremes", "walk", "wasted"]) if kind == "mixed" else kind
        g = np.random.default_rng(rng.getrandbits(32))
        if k == "noise":
            x = g.integers(-top - 1, top, frames, endpoint=True)
        elif k == "sine":
            x = (np.sin(t * rng.uniform(0.001, 1.5)) * top * rng.uniform(0.01, 1)).astype(np.int64)
        elif k == "silence":
            x = np.full(frames, rng.choice([0, 1, -1, top, -top - 1]))
        elif k == "extremes":
            x = np.where(g.random(frames) < 0.5, top, -top - 1)
        elif k == "walk":
            x = np.cumsum(g.integers(-50, 50, frames))
        elif k == "wasted":
            x = (g.integers(-top - 1, top, frames, endpoint=True) >> (bits // 2)) << (bits // 2)
        else:  # canales casi iguales u opuestos: favorece left/side, side/right y mid/side
            if base is None:
                base = (np.sin(t * 0.05) * top * 0.9).astype(np.int64)
            x = base * rng.choice([1, 1, -1]) + g.integers(-3, 3, frames)
        columns.append(np.clip(x, -top - 1, top))
    return np.stack(columns, 1).astype(np.int64)


def wav_bytes(x, bits, rate):
    """WAVE_FORMAT_EXTENSIBLE: admite 12 y 20 bits válidos (justificados a la izquierda)."""
    size = (bits + 7) // 8
    channels = x.shape[1]
    y = (x << (size * 8 - bits)).reshape(-1)
    if size == 1:
        payload = (y + 128).astype(np.uint8).tobytes()
    else:
        payload = y.astype("<i4").view(np.uint8).reshape(-1, 4)[:, :size].tobytes()
    guid = bytes.fromhex("0100000000001000800000aa00389b71")
    fmt = struct.pack("<HHIIHHHHI", 0xFFFE, channels, rate, rate * channels * size, channels * size, size * 8, 22, bits, 0) + guid
    pad = b"\0" * (len(payload) & 1)
    body = b"WAVEfmt " + struct.pack("<I", len(fmt)) + fmt + b"data" + struct.pack("<I", len(payload)) + payload + pad
    return b"RIFF" + struct.pack("<I", len(body)) + body


def to_float(x, bits):
    return x.reshape(-1).astype(np.float32) * np.float32(1.0 / (1 << (bits - 1)))


def libflac(path, bits):
    """Decodifica con libFLAC. Devuelve las muestras, o None si el programa rechaza el fichero o avisa de algo."""
    out = path.with_suffix(".ref.wav")
    r = run(["flac", "-d", "-s", "-f", "-o", out, path])
    complaints = [line for line in r.stderr.splitlines() if line.strip() and b"MD5" not in line]  # sin MD5 solo avisa
    if r.returncode != 0 or complaints or not out.exists():
        out.unlink(missing_ok=True)
        return None
    data = out.read_bytes()
    out.unlink()
    at, body = 12, b""
    while at + 8 <= len(data):
        length = struct.unpack_from("<I", data, at + 4)[0]
        if data[at:at + 4] == b"data":
            # En un FLAC dañado puede haber más audio del que anuncia la cabecera: se toma todo.
            body = data[at + 8:] if len(data) - at - 8 > length + 1 else data[at + 8:at + 8 + length]
            break
        at += 8 + length + (length & 1)
    size = (bits + 7) // 8
    b = np.frombuffer(body, np.uint8, count=len(body) // size * size).reshape(-1, size)
    if size == 1:
        return (b.reshape(-1).astype(np.int64) - 128) >> (8 - bits)
    full = np.zeros((len(b), 4), np.uint8)
    full[:, 4 - size:] = b
    return full.reshape(-1).view("<i4").astype(np.int64) >> (32 - bits)


def make_flac(job):
    i, seed, out = job
    rng = random.Random(seed)
    bits = rng.choice([8, 12, 16, 16, 20, 24, 24, 32, 32])
    channels = rng.choice([1, 2, 2, 2, 2, 3, 6, 8])
    rate = rng.choice([8000, 11025, 16000, 22050, 44100, 48000, 88200, 96000, 192000, 12345, 37800])
    frames = rng.choice([1, 2, 15, 16, 17, rng.randint(18, 5000), rng.randint(5000, 60000), rng.randint(5000, 60000)])
    x = signal(rng, frames, channels, bits)
    wav = out / f"d{i:04}.wav"
    wav.write_bytes(wav_bytes(x, bits, rate))
    opts = ["-" + str(rng.randint(0, 8)), "--lax"]
    if rng.random() < 0.5:
        opts += ["-b", rng.choice([16, 17, 192, 255, 576, 1000, 1152, 4096, 4608, 8192, 16384, 65535])]
    if rng.random() < 0.3:
        opts += ["-l", rng.choice([0, 1, 5, 12, 32])]
    if rng.random() < 0.3:
        opts += ["-e", "-p"] if frames < 6000 else ["-e"]
    if rng.random() < 0.3:
        opts += ["-r", rng.choice(["0", "8", "3,6"])]
    if rng.random() < 0.3:
        opts += [rng.choice(["--no-mid-side", "-m", "-M"])] if channels == 2 else []
    if rng.random() < 0.4:
        opts += ["--no-seektable"]
    elif rng.random() < 0.4:
        opts += ["-S", rng.choice(["10x", "100x", "0.1s"])]
    if rng.random() < 0.3:
        opts += ["--no-padding"]
    flac = out / f"d{i:04}.flac"
    r = run(["flac", "-s", "-f", "--channel-map=none", *opts, "-o", flac, wav])
    if r.returncode != 0:
        return flac, None, bits, f"{opts}: {r.stderr.decode()[:200]}"
    return flac, x, bits, f"{bits} bits, {channels} can., {rate} Hz, {frames} muestras, {' '.join(map(str, opts))}"


def decode(args, tmp):
    report = Report("decode")
    jobs = [(i, args.seed * 100000 + i, tmp) for i in range(args.count)]
    with ThreadPoolExecutor(WORKERS) as pool:
        made = list(pool.map(make_flac, jobs))
    skipped = [m for m in made if m[1] is None]
    made = [m for m in made if m[1] is not None]
    if skipped:
        print(f"   {len(skipped)} combinaciones que el codificador flac no admite, p. ej. {skipped[0][3]}")
    results = app_json(args.app, ["pcm", tmp], [m[0] for m in made])

    def references(m):
        flac, x, bits, _ = m
        lib = libflac(flac, bits)
        ff = run(["ffmpeg", "-v", "error", "-i", flac, "-f", "s32le", "-c:a", "pcm_s32le", "-"])
        ffm = np.frombuffer(ff.stdout, "<i4").astype(np.int64) >> (32 - bits)
        return lib, ffm

    with ThreadPoolExecutor(WORKERS) as pool:
        for (flac, x, bits, what), (lib, ffm) in zip(made, pool.map(references, made)):
            assert lib is not None and np.array_equal(lib, x.reshape(-1)), f"la referencia libFLAC no devuelve el original: {what}"
            if not np.array_equal(ffm, x.reshape(-1)):
                print(f"   aviso: FFmpeg difiere del original en {flac.name} ({what})")
            r = results[flac.name]
            if "error" in r:
                report.check(False, f"{flac.name}: no abre ({r['error']}): {what}")
                continue
            ours = np.fromfile(tmp / (flac.name + ".f32"), np.float32)
            report.check(np.array_equal(ours, to_float(x, bits)), f"{flac.name}: PCM distinto: {what}")
            report.check(not r["badSeeks"], f"{flac.name}: saltos distintos de la lectura lineal {r['badSeeks'][:4]}: {what}")
            report.check(r["corrupt"] == 0, f"{flac.name}: {r['corrupt']} tramas dadas por corruptas: {what}")
    return report.finish()


def missing_frames(path):
    """El programa flac rellena con silencio las tramas que faltan según su numeración; la app sigue con la siguiente."""
    out = path.with_suffix(".ana")
    run(["flac", "-a", "-s", "-f", "-o", out, path])
    offsets = [line.split(b"\t")[1] for line in out.read_bytes().splitlines() if line.startswith(b"frame=")]
    out.unlink()
    return len(offsets) != len(set(offsets))


def corpus(args, tmp):
    report = Report("corpus")
    files = [p for d in args.corpus for p in sorted(Path(d).glob("id*"))]
    stamped = tmp / "stamped"
    stamped.mkdir()
    # Nombres únicos: varias instancias del fuzzer repiten id:000000.
    links = []
    for n, p in enumerate(files):
        q = tmp / f"c{n:06}.flac"
        q.write_bytes(p.read_bytes())
        links.append(q)
    done = [stamped / Path(p).name for p in app(args.app, ["restamp", stamped], links)]
    results = app_json(args.app, ["pcm", tmp], done)

    def reference(p):
        r = results[p.name]
        return libflac(p, r.get("bits") or 16)

    accepted = gaps = rejected = 0
    with ThreadPoolExecutor(WORKERS) as pool:
        for p, lib in zip(done, pool.map(reference, done)):
            if lib is None or len(lib) == 0:
                continue
            accepted += 1
            r = results[p.name]
            if "error" in r:
                report.check(False, f"{p.name}: libFLAC lo acepta y la app no ({r['error']})")
                continue
            bits = r["bits"]
            ours = np.fromfile(tmp / (p.name + ".f32"), np.float32)
            same = np.array_equal(ours, to_float(lib, bits))
            if not same and missing_frames(p):
                gaps += 1
                continue
            if not same and r["corrupt"]:
                print(f"   aviso: {p.name}: la app descarta {r['corrupt']} tramas con muestras fuera de rango y libFLAC no")
                rejected += 1
                continue
            report.check(same, f"{p.name}: PCM distinto ({len(ours)} frente a {len(lib)} muestras, {bits} bits)")
    print(f"   {len(files)} entradas, {len(done)} con alguna trama, {accepted} aceptadas por libFLAC, {gaps} con tramas ausentes, {rejected} fuera de rango")
    return report.finish()


# ---------------------------------------------------------------- etiquetas

WORDS = ["Canción", "ñandú", "漢字", "Ω", "🎵", "Größe", "O'Brien", "a=b", "x;y", "AC/DC", "100%", "Привет", "l’été", "[live]", "\"q\"", "日本", "é"]


def text(rng, multiline=False):
    s = " ".join(rng.choice(WORDS) for _ in range(rng.randint(1, 6)))
    return s + ("\nsegunda línea" if multiline and rng.random() < 0.5 else "")


def random_tags(rng):
    total = rng.randint(1, 40)
    discs = rng.randint(1, 5)
    return {
        "Title": text(rng), "Artist": text(rng), "AlbumArtist": text(rng), "Album": text(rng),
        "Genre": rng.choice(["Rock", "Música electrónica", "J-Pop", "Prog Metal"]), "Composer": text(rng), "Comment": text(rng, True),
        "Year": rng.randint(1900, 2030), "TrackNumber": rng.randint(1, total), "TrackTotal": total,
        "DiscNumber": rng.randint(1, discs), "DiscTotal": discs, "Lyrics": text(rng, True),
    }


def id3_from(t, rng):
    encoding = rng.choice([1, 3])
    I = mutagen.id3
    tags = I.ID3()
    for frame, key in (("TIT2", "Title"), ("TPE1", "Artist"), ("TPE2", "AlbumArtist"), ("TALB", "Album"), ("TCON", "Genre"), ("TCOM", "Composer")):
        tags.add(getattr(I, frame)(encoding=encoding, text=t[key]))
    tags.add(I.TDRC(encoding=encoding, text=str(t["Year"])))
    tags.add(I.TRCK(encoding=0, text=f"{t['TrackNumber']}/{t['TrackTotal']}"))
    tags.add(I.TPOS(encoding=0, text=f"{t['DiscNumber']}/{t['DiscTotal']}"))
    tags.add(I.COMM(encoding=encoding, lang="spa", desc="", text=t["Comment"]))
    tags.add(I.USLT(encoding=encoding, lang="spa", desc="", text=t["Lyrics"]))
    return tags


VORBIS = {"title": "Title", "artist": "Artist", "albumartist": "AlbumArtist", "album": "Album", "genre": "Genre", "composer": "Composer",
          "comment": "Comment", "date": "Year", "tracknumber": "TrackNumber", "tracktotal": "TrackTotal", "discnumber": "DiscNumber",
          "disctotal": "DiscTotal", "lyrics": "Lyrics"}


def make_audio(tmp, rng, i):
    """Un fichero pequeño de formato, frecuencia y modo de codificación variados."""
    kind = rng.choice(["mp3", "mp3", "flac", "ogg", "wav"])
    rate = rng.choice([8000, 11025, 16000, 22050, 24000, 32000, 44100, 48000])
    channels = rng.choice([1, 2])
    bits = rng.choice([16, 24]) if kind in ("flac", "wav") else 16
    frames = int(rate * rng.uniform(0.5, 4))
    x = signal(rng, frames, channels, bits)
    wav = tmp / f"t{i:04}.src"
    wav.write_bytes(wav_bytes(x, bits, rate))
    out = tmp / f"t{i:04}.{kind}"
    if kind == "mp3":
        mode = rng.choice([["-b", "64"], ["-V", "2"], ["-V", "9"], ["--abr", "96"], ["-b", "32", "-t"]])
        r = run(["lame", "--silent", *mode, wav, out])
    elif kind == "flac":
        r = run(["flac", "-s", "-f", "-o", out, wav])
    elif kind == "ogg":
        r = run(["oggenc", "-Q", "-q", rng.randint(0, 8), "-o", out, wav])
    else:
        out.write_bytes(wav.read_bytes())
        r = None
    if r is not None and r.returncode != 0:
        raise RuntimeError(r.stderr.decode())
    return out, kind


def tag_with_mutagen(path, kind, t, rng):
    if kind == "mp3":
        tags = id3_from(t, rng)
        version = rng.choice([3, 4])
        if version == 3:
            tags.update_to_v23()
        tags.save(path, v2_version=version)
        return f"ID3v2.{version}"
    if kind == "wav":
        f = mutagen.wave.WAVE(path)
        f.add_tags()
        for frame in id3_from(t, rng).values():
            f.tags.add(frame)
        f.save()
        return "WAV+ID3"
    f = mutagen.File(path)
    if f.tags is None:
        f.add_tags()
    for k, key in VORBIS.items():
        f.tags[k.upper() if rng.random() < 0.5 else k] = str(t[key])
    f.save()
    return "Vorbis"


def true_seconds(path):
    """Duración del WAV del que salió el fichero: la referencia más fiable en los formatos sin relleno."""
    data = path.with_suffix(".src").read_bytes()
    rate, align = struct.unpack_from("<I", data, 24)[0], struct.unpack_from("<H", data, 32)[0]
    return struct.unpack_from("<I", data, data.index(b"data") + 4)[0] / align / rate


def ffprobe(path):
    r = run(["ffprobe", "-v", "error", "-select_streams", "a:0", "-show_entries", "stream=sample_rate,channels", "-of", "json", path])
    s = json.loads(r.stdout)["streams"][0]
    return int(s["sample_rate"]), int(s["channels"])


def compare_tags(report, name, what, expected, got):
    for key, value in expected.items():
        report.check(got[key] == value, f"{name} ({what}): {key} = {got[key]!r}, se esperaba {value!r}")


def read(args, tmp):
    report = Report("read")
    rng = random.Random(args.seed)
    files = []
    for i in range(args.count):
        path, kind = make_audio(tmp, rng, i)
        t = random_tags(rng)
        files.append((path, t, tag_with_mutagen(path, kind, t, rng)))
    got = app_json(args.app, ["tags"], [f[0] for f in files])
    with ThreadPoolExecutor(WORKERS) as pool:
        for (path, t, what), (rate, channels) in zip(files, pool.map(ffprobe, [f[0] for f in files])):
            r = got[path.name]
            if "error" in r:
                report.check(False, f"{path.name} ({what}): {r['error']}")
                continue
            compare_tags(report, path.name, what, t, r["tags"])
            report.check((r["rate"], r["channels"]) == (rate, channels), f"{path.name}: {r['rate']} Hz/{r['channels']} frente a {rate}/{channels}")
            if path.suffix == ".mp3":
                # Tramas que cuenta FFprobe por muestras por trama: incluye el retardo y el relleno del codificador.
                packets = run(["ffprobe", "-v", "error", "-count_packets", "-show_entries", "stream=nb_read_packets", "-of", "csv=p=0", path])
                seconds = int(packets.stdout.split(b",")[0]) * (1152 if rate >= 32000 else 576) / rate
            else:
                seconds = true_seconds(path)
            report.check(abs(r["seconds"] - seconds) < 0.002, f"{path.name} ({what}): duración {r['seconds']:.3f} s, referencia {seconds:.3f} s")
    return report.finish()


def audio_md5(path):
    r = run(["ffmpeg", "-v", "error", "-i", path, "-map", "0:a", "-f", "md5", "-"])
    return r.stdout.decode().strip(), r.stderr.decode().strip()


def read_with_mutagen(path, kind):
    def number(s, part):
        p = str(s).split("/")
        return int(p[part]) if part < len(p) else 0

    f = mutagen.File(path)
    if kind in ("mp3", "wav"):
        g = f.tags
        one = lambda k: str(g[k].text[0]) if k in g else ""
        comments = [str(c.text[0]) for c in g.getall("COMM") if c.desc == ""]
        lyrics = [c.text for c in g.getall("USLT")]
        pictures = [p.data for p in g.getall("APIC")]
        t = {"Title": one("TIT2"), "Artist": one("TPE1"), "AlbumArtist": one("TPE2"), "Album": one("TALB"), "Genre": one("TCON"), "Composer": one("TCOM"),
             "Comment": comments[0] if comments else "", "Year": int(one("TDRC")[:4]), "TrackNumber": number(one("TRCK"), 0), "TrackTotal": number(one("TRCK"), 1),
             "DiscNumber": number(one("TPOS"), 0), "DiscTotal": number(one("TPOS"), 1), "Lyrics": lyrics[0] if lyrics else ""}
        return t, pictures
    t = {}
    for k, key in VORBIS.items():
        values = f.tags.get(k, [""])
        t[key] = int(values[0] or 0) if key in ("Year", "TrackNumber", "TrackTotal", "DiscNumber", "DiscTotal") else values[0]
    if kind == "flac":
        return t, [p.data for p in f.pictures]
    return t, [mutagen.flac.Picture(base64.b64decode(b)).data for b in f.tags.get("metadata_block_picture", [])]


def write(args, tmp):
    report = Report("write")
    rng = random.Random(args.seed + 1)
    cover = FIXTURES / "cover300.jpg"
    jobs, lines = [], []
    for i in range(args.count):
        path, kind = make_audio(tmp, rng, i)
        if rng.random() < 0.6:
            tag_with_mutagen(path, kind, random_tags(rng), rng)
        t = random_tags(rng)
        out = tmp / f"w{i:04}.{kind}"
        art = str(cover) if rng.random() < 0.5 else None
        jobs.append((path, out, kind, t, art))
        lines.append(json.dumps({"input": str(path), "output": str(out), "tags": t, "art": art}))
    got = app_json(args.app, ["write"], lines)
    with ThreadPoolExecutor(WORKERS) as pool:
        before = pool.map(audio_md5, [j[0] for j in jobs])
        after = pool.map(audio_md5, [j[1] for j in jobs])
        for (path, out, kind, t, art), b, a in zip(jobs, before, after):
            if not out.exists():
                report.check(False, f"{path.name}: escritura rechazada {got.get(path.name)}")
                continue
            report.check(a[0] == b[0], f"{out.name}: el audio cambió")
            report.check(a[1] == b[1], f"{out.name}: FFmpeg se queja: {a[1][:150]}")
            theirs, pictures = read_with_mutagen(out, kind)
            compare_tags(report, out.name, "Mutagen", t, theirs)
            compare_tags(report, out.name, "app", t, got[out.name]["tags"])
            if art:
                report.check(pictures == [cover.read_bytes()], f"{out.name}: carátula distinta ({len(pictures)})")
            if kind == "flac":
                r = run(["flac", "-t", "-s", out])
                report.check(r.returncode == 0, f"{out.name}: flac -t: {r.stderr.decode()[:150]}")
    return report.finish()


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("mode", choices=["decode", "read", "write", "corpus"])
    p.add_argument("corpus", nargs="*", help="directorios queue/ de AFL++ (solo en corpus)")
    p.add_argument("--count", type=int, default=200)
    p.add_argument("--seed", type=int, default=1)
    p.add_argument("--app", type=Path, default=DEFAULT_APP, help="MonshouNoMusic.Fuzz.dll ya compilado")
    p.add_argument("--keep", type=Path, help="conservar los ficheros generados en este directorio vacío")
    args = p.parse_args()
    with tempfile.TemporaryDirectory(prefix="mnm-diff-") as d:
        tmp = args.keep or Path(d)
        tmp.mkdir(parents=True, exist_ok=True)
        return 0 if globals()[args.mode](args, tmp) else 1


if __name__ == "__main__":
    sys.exit(main())
