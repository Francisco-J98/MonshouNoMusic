#!/usr/bin/env python3
"""Genera tests/Fixtures/TagMatrix: ficheros diminutos con variantes de etiquetas poco comunes.

Lo esperado (expected.json) NO sale de la aplicación: los campos los lee Mutagen, la duración y el formato los
da FFprobe y el SHA-256 de la carátula es el de la imagen que se incrustó. Donde Mutagen y el fichero construido
a mano no coinciden, el script falla en vez de guardar una referencia dudosa.

Uso: python3 make_tag_matrix.py <directorio de salida>   (necesita ffmpeg, lame, mutagen, numpy)
"""
import base64, hashlib, json, os, struct, subprocess, sys, tempfile, zlib
import mutagen
from mutagen import id3
from mutagen.flac import FLAC, Picture
from mutagen.oggvorbis import OggVorbis

OUT = sys.argv[1]
os.makedirs(OUT, exist_ok=True)
TMP = tempfile.mkdtemp()
HERE = os.path.dirname(os.path.abspath(__file__))
FIX = os.path.join(HERE, "..", "Fixtures")
expected = {}


def run(*args):
    return subprocess.run(args, check=True, capture_output=True).stdout


def synth(name, seconds, rate, channels, *codec):
    path = os.path.join(TMP, name)
    run("ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", f"sine=frequency=440:sample_rate={rate}:duration={seconds}",
        "-ac", str(channels), "-map_metadata", "-1", "-bitexact", *codec, path)
    return path


def lame(name, seconds, rate, channels, *options):
    wav = synth(name + ".wav", seconds, rate, channels, "-c:a", "pcm_s16le")
    path = os.path.join(TMP, name)
    run("lame", "--quiet", *options, wav, path)
    return path


def probe(path):
    info = json.loads(run("ffprobe", "-v", "error", "-of", "json", "-show_streams", "-show_format", path))
    s = info["streams"][0]
    return dict(seconds=float(info["format"].get("duration", 0)), rate=int(s["sample_rate"]), channels=int(s["channels"]))


def save(name, data, art=None, tolerance=0.06, **fields):
    path = os.path.join(OUT, name)
    with open(path, "wb") as f:
        f.write(data)
    e = probe(path)
    e["tolerance"] = tolerance
    e["tags"] = fields
    e["art"] = hashlib.sha256(art).hexdigest() if art else None
    expected[name] = e
    return path


# ---------------------------------------------------------------- piezas ID3
def syncsafe(n):
    return bytes([(n >> 21) & 127, (n >> 14) & 127, (n >> 7) & 127, n & 127])


def unsync(data):
    out = bytearray()
    for i, b in enumerate(data):
        out.append(b)
        if b == 0xFF and (i + 1 == len(data) or data[i + 1] == 0 or data[i + 1] >= 0xE0):
            out.append(0)
    return bytes(out)


def tag(version, body, flags=0, padding=0, footer=False):
    body += bytes(padding)
    head = b"ID3" + bytes([version, 0, flags | (0x10 if footer else 0)]) + syncsafe(len(body))
    return head + body + (b"3DI" + head[3:] if footer else b"")


def frame(version, name, payload, flags=b"\0\0"):
    if version == 2:
        return name.encode() + struct.pack(">I", len(payload))[1:] + payload
    size = syncsafe(len(payload)) if version == 4 else struct.pack(">I", len(payload))
    return name.encode() + size + flags + payload


ENC = {0: "latin-1", 1: "utf-16", 2: "utf-16-be", 3: "utf-8"}


def text(value, enc=0):
    return bytes([enc]) + value.encode(ENC[enc])


def nul(enc):
    return b"\0\0" if enc in (1, 2) else b"\0"


def lang(value, enc=0, description=""):
    return bytes([enc]) + b"spa" + (description.encode(ENC[enc]) if description else b"") + nul(enc) + value.encode(ENC[enc])


def txxx(key, value, enc=0):
    return bytes([enc]) + key.encode(ENC[enc]) + nul(enc) + value.encode(ENC[enc])


def apic(image, mime="image/jpeg", kind=3, enc=0, description=""):
    return bytes([enc]) + mime.encode() + b"\0" + bytes([kind]) + description.encode(ENC[enc]) + nul(enc) + image


def check(name, **frames):
    """Mutagen tiene que leer lo mismo que se declara: si no, la referencia está mal."""
    t = id3.ID3(os.path.join(OUT, name))
    for key, value in frames.items():
        got = [str(x) for f in t.getall(key) for x in (f.text if isinstance(f.text, list) else [f.text])]
        assert value in got or value in "; ".join(got), (name, key, value, got)


JPG = open(os.path.join(FIX, "cover64.jpg"), "rb").read()


def png(w, h, shade=90):
    raw = b"".join(b"\0" + bytes([shade, x & 255, y & 255][i % 3] for x in range(w) for i in range(3)) for y in range(h))
    chunk = lambda n, d: struct.pack(">I", len(d)) + n + d + struct.pack(">I", zlib.crc32(n + d))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b"")


PNG = png(9, 7)
PNG2 = png(5, 6, 200)
mp3 = open(lame("base.mp3", 0.5, 44100, 1, "-t", "-b", "32", "--cbr"), "rb").read()
assert mp3[0] == 0xFF

# ---------------------------------------------------------------- ID3v2.2 / 2.3 / 2.4
f = lambda v, n, p, **k: frame(v, n, p, **k)
save("v22.mp3", tag(2, f(2, "TT2", text("Título dos")) + f(2, "TP1", text("Grupo")) + f(2, "TP2", text("Varios")) + f(2, "TAL", text("Disco"))
     + f(2, "TCO", text("(17)")) + f(2, "TCM", text("Autora")) + f(2, "TYE", text("1987")) + f(2, "TRK", text("3/12")) + f(2, "TPA", text("1/2"))
     + f(2, "TEN", text("alguien")) + f(2, "COM", lang("un comentario")) + f(2, "ULT", lang("la letra"))
     + f(2, "TXX", txxx("REPLAYGAIN_TRACK_GAIN", "-7.25 dB")) + f(2, "PIC", b"\0PNG\x03\0" + PNG), padding=30) + mp3, art=PNG,
     title="Título dos", artist="Grupo", albumArtist="Varios", album="Disco", genre="Rock", composer="Autora", year=1987, track=3, tracks=12,
     disc=1, discs=2, comment="un comentario", lyrics="la letra", trackGain=-7.25)
check("v22.mp3", TIT2="Título dos", TPE1="Grupo", TPE2="Varios", TALB="Disco", TCOM="Autora", TRCK="3/12", TPOS="1/2", COMM="un comentario", USLT="la letra")

for enc in (0, 1, 2, 3):
    for v in (3, 4):
        word = "Ñandú" if enc == 0 else "日本 ñ 🎵"
        name = f"v2{v}_enc{enc}.mp3"
        save(name, tag(v, f(v, "TIT2", text(word, enc)) + f(v, "TPE1", text("Ana", enc)) + f(v, "TPE2", text("Coro", enc)) + f(v, "TALB", text("Obra", enc))
             + f(v, "TCON", text("Jazz", enc)) + f(v, "TCOM", text("Luz", enc)) + f(v, "TDRC" if v == 4 else "TYER", text("2001-05-06" if v == 4 else "2001", enc))
             + f(v, "TRCK", text("7", enc)) + f(v, "TPOS", text("2/3", enc)) + f(v, "COMM", lang("otra cosa", enc, "iTunNORM")) + f(v, "COMM", lang("nota", enc))
             + f(v, "USLT", lang("uno\ndos", enc, "es")) + f(v, "TXXX", txxx("replaygain_track_gain", "+1.50 dB", enc)) + f(v, "TXXX", txxx("REPLAYGAIN_TRACK_PEAK", "0.875", enc))
             + f(v, "TXXX", txxx("REPLAYGAIN_ALBUM_GAIN", "-2 dB", enc)) + f(v, "TXXX", txxx("REPLAYGAIN_ALBUM_PEAK", "1.0", enc)) + f(v, "PRIV", b"dueno\0\x01\x02")
             + f(v, "APIC", apic(PNG, "image/png", 4, enc, "atrás")) + f(v, "APIC", apic(JPG, "image/jpeg", 3, enc, "frente")), padding=11) + mp3, art=JPG,
             title=word, artist="Ana", albumArtist="Coro", album="Obra", genre="Jazz", composer="Luz", year=2001, track=7, tracks=0, disc=2, discs=3,
             comment="nota", lyrics="uno\ndos", trackGain=1.5, trackPeak=0.875, albumGain=-2.0, albumPeak=1.0)
        check(name, TIT2=word, TPE1="Ana", TALB="Obra", TCON="Jazz", USLT="uno\ndos")

body = f(3, "TIT2", text("ÿþÿ sinc", 0)) + f(3, "TPE1", text("Ŝ", 1)) + f(3, "TALB", text("ÿ", 0))
save("v23_unsync.mp3", tag(3, unsync(body), 0x80) + mp3, title="ÿþÿ sinc", artist="Ŝ", album="ÿ")
check("v23_unsync.mp3", TIT2="ÿþÿ sinc", TPE1="Ŝ", TALB="ÿ")

p1, p2 = text("ÿþÿ trama", 0), text("Ŝ", 1)
save("v24_frame_unsync.mp3", tag(4, frame(4, "TIT2", unsync(p1), b"\0\2") + frame(4, "TPE1", syncsafe(len(p2)) + unsync(p2), b"\0\3")
     + frame(4, "TALB", syncsafe(5) + text("Hola"), b"\0\1"), 0x80) + mp3, title="ÿþÿ trama", artist="Ŝ", album="Hola")
check("v24_frame_unsync.mp3", TIT2="ÿþÿ trama", TPE1="Ŝ", TALB="Hola")

save("v23_ext.mp3", tag(3, struct.pack(">IHI", 6, 0, 0) + f(3, "TIT2", text("Extendida")), 0x40) + mp3, title="Extendida")
save("v24_ext.mp3", tag(4, syncsafe(6) + b"\1\0" + f(4, "TIT2", text("Extendida 4")), 0x40) + mp3, title="Extendida 4")
check("v23_ext.mp3", TIT2="Extendida")
check("v24_ext.mp3", TIT2="Extendida 4")
save("v24_footer.mp3", tag(4, f(4, "TIT2", text("Con pie")), footer=True) + mp3, title="Con pie")
save("v24_dli_art.mp3", tag(4, f(4, "TIT2", text("Longitud")) + frame(4, "APIC", syncsafe(len(apic(PNG, "image/png"))) + apic(PNG, "image/png"), b"\0\1")) + mp3,
     art=PNG, title="Longitud")
# Un tamaño de trama sin syncsafe dentro de una v2.4 (iTunes antiguo).
long_comment = "x" * 200
save("v24_itunes_size.mp3", tag(4, b"COMM" + struct.pack(">I", len(lang(long_comment))) + b"\0\0" + lang(long_comment) + f(4, "TIT2", text("Tras"))) + mp3,
     title="Tras", comment=long_comment)
check("v24_itunes_size.mp3", TIT2="Tras", COMM=long_comment)
z = text("Comprimido")
save("v23_compressed.mp3", tag(3, frame(3, "TIT2", struct.pack(">I", len(z)) + zlib.compress(z), b"\0\x80") + f(3, "TPE1", text("Visible"))) + mp3, artist="Visible")
save("v24_multi.mp3", tag(4, f(4, "TIT2", text("Varios")) + f(4, "TPE1", text("Uno\0Dos\0Tres", 3)) + f(4, "TCOM", text("A\0B", 1)) + f(4, "TCON", text("17"))) + mp3,
     title="Varios", artist="Uno; Dos; Tres", composer="A; B", genre="Rock")
save("v23_genre_text.mp3", tag(3, f(3, "TIT2", text("G")) + f(3, "TCON", text("(4)Eurodisco"))) + mp3, title="G", genre="Eurodisco")
save("two_tags.mp3", tag(3, f(3, "TIT2", text("Primero"))) + tag(4, f(4, "TPE1", text("Segundo"))) + mp3, title="Primero", artist="Segundo")

# ---------------------------------------------------------------- ID3v1
fixed = lambda s, n: s.encode("latin-1")[:n].ljust(n, b"\0")
v11 = b"TAG" + fixed("Viejo ñ", 30) + fixed("Quien", 30) + fixed("Cinta", 30) + b"1979" + fixed("de antes", 28) + b"\0" + bytes([9, 17])
v10 = b"TAG" + b"T" * 30 + fixed("Quien", 30) + fixed("", 30) + b"\0\0\0\0" + b"c" * 30 + b"\xff"
save("v11_only.mp3", mp3 + v11, title="Viejo ñ", artist="Quien", album="Cinta", year=1979, comment="de antes", track=9, genre="Rock")
save("v10_only.mp3", mp3 + v10, title="T" * 30, artist="Quien", comment="c" * 30)
save("v11_and_v24.mp3", tag(4, f(4, "TIT2", text("Manda el nuevo"))) + mp3 + v11, title="Manda el nuevo")
v1 = id3.ParseID3v1(v11, v2_version=4)
assert str(v1["TIT2"]) == "Viejo ñ" and str(v1["TRCK"]) == "9" and str(v1["TDRC"]) == "1979", v1

# ---------------------------------------------------------------- MPEG 1/2/2.5, mono/estéreo, CBR/VBR
for rate in (48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000):
    for channels in (1, 2):
        for mode, options in (("cbr", ["--cbr", "-b", "32"]), ("info", ["--cbr", "-b", "64"]), ("vbr", ["-V", "5"])):
            if mode == "cbr":
                options = options + ["-t"]
            name = f"mpeg_{rate}_{channels}_{mode}.mp3"
            data = open(lame(name, 0.6, rate, channels, "--resample", str(rate / 1000), *options), "rb").read()
            save(name, data, tolerance=0.12)
            assert (expected[name]["rate"], expected[name]["channels"]) == (rate, channels)

# VBRI (codificador Fraunhofer): se pone la cabecera a mano sobre la trama de información.
data = bytearray(open(lame("vbri.mp3", 0.6, 44100, 2, "-V", "5"), "rb").read())
frames = struct.unpack(">I", data[44:48])[0]
assert data[36:40] == b"Xing"
data[36:120] = b"VBRI" + struct.pack(">HHHIIHHHH", 1, 0, 50, len(data), frames, 1, 1, 2, 1) + bytes(84 - 4 - 22)
save("vbri.mp3", bytes(data), tolerance=0.12)
expected["vbri.mp3"].update(seconds=frames * 1152 / 44100)
junk = b"\xff\xfb\x90\x00" + bytes(700) + b"\xff\xe0basura"
save("junk_before.mp3", tag(4, f(4, "TIT2", text("Basura"))) + junk + mp3, title="Basura")
expected["junk_before.mp3"].update({k: expected["v24_footer.mp3"][k] for k in ("seconds", "rate", "channels")})

# ---------------------------------------------------------------- Ogg Vorbis
ogg = synth("source.ogg", 0.4, 44100, 2, "-c:a", "libvorbis", "-q:a", "0")


def picture(image, mime, kind, w=0, h=0):
    p = Picture()
    p.data, p.mime, p.type, p.width, p.height, p.depth, p.desc = image, mime, kind, w, h, 24, "carátula"
    return p


def ogg_case(name, art=None, extra=(), **vorbis):
    path = os.path.join(TMP, name)
    open(path, "wb").write(open(ogg, "rb").read())
    o = OggVorbis(path)
    o.delete()
    for key, value in vorbis.items():
        o[key.replace("_space_", " ")] = value
    if extra:
        o["metadata_block_picture"] = [base64.b64encode(p.write()).decode() for p in extra]
    o.save()
    return open(path, "rb").read()


common = dict(TITLE="Ógg", ARTIST=["Uno", "Dos"], ALBUM="Álbum", GENRE="Clásica", COMPOSER="Falla", DATE="1915-04-15", COMMENT="c")
want = dict(title="Ógg", artist="Uno; Dos", album="Álbum", genre="Clásica", composer="Falla", year=1915, comment="c")
save("a.ogg", ogg_case("a.ogg", **common, ALBUMARTIST="Orquesta", TRACKNUMBER="4", TRACKTOTAL="9", DISCNUMBER="1", DISCTOTAL="2", LYRICS="la\nla",
     REPLAYGAIN_TRACK_GAIN="-3.21 dB", REPLAYGAIN_TRACK_PEAK="0.5", REPLAYGAIN_ALBUM_GAIN="-4 dB", REPLAYGAIN_ALBUM_PEAK="0.75"),
     **want, albumArtist="Orquesta", track=4, tracks=9, disc=1, discs=2, lyrics="la\nla", trackGain=-3.21, trackPeak=0.5, albumGain=-4.0, albumPeak=0.75)
save("alias.ogg", ogg_case("alias.ogg", TITLE="Alias", ALBUM_space_ARTIST="Otra", TRACKNUMBER="5/6", TOTALTRACKS="8", TOTALDISCS="3", YEAR="1999", DESCRIPTION="d",
     UNSYNCEDLYRICS="letra"), title="Alias", albumArtist="Otra", track=5, tracks=8, discs=3, year=1999, comment="d", lyrics="letra")
save("pages.ogg", ogg_case("pages.ogg", TITLE="Páginas", LYRICS="palabra " * 9000, ARTIST="Tras la letra", extra=[picture(PNG, "image/png", 0), picture(JPG, "image/jpeg", 3)]),
     art=JPG, title="Páginas", artist="Tras la letra", lyrics=("palabra " * 9000))

# ---------------------------------------------------------------- FLAC
flac = synth("source.flac", 0.3, 44100, 1, "-c:a", "flac")


def flac_case(name, pictures=(), prefix=b"", **vorbis):
    path = os.path.join(TMP, name)
    open(path, "wb").write(open(flac, "rb").read())
    o = FLAC(path)
    o.delete()
    for key, value in vorbis.items():
        o[key] = value
    for p in pictures:
        o.add_picture(p)
    o.save()
    return prefix + open(path, "rb").read()


save("a.flac", flac_case("a.flac", [picture(PNG, "image/png", 4, 9, 7), picture(JPG, "image/jpeg", 3, 64, 64), picture(PNG2, "image/png", 3, 5, 6)], **common), art=JPG, **want)
save("other_art.flac", flac_case("other.flac", [picture(PNG2, "image/png", 0, 5, 6), picture(JPG, "image/jpeg", 4)], TITLE="Sin portada"), art=PNG2, title="Sin portada")
save("id3_prefix.flac", flac_case("p.flac", prefix=tag(4, f(4, "TIT2", text("Del ID3"))), TITLE="Del FLAC"), title="Del FLAC")

# ---------------------------------------------------------------- WAV
wav = open(synth("a.wav", 0.1, 8000, 1, "-c:a", "pcm_s16le"), "rb").read()
fmt = wav[12:36]
pcm = wav[wav.index(b"data") + 8:]
chunk = lambda n, d: n + struct.pack("<I", len(d)) + d + (b"\0" if len(d) % 2 else b"")
riff = lambda *c: b"RIFF" + struct.pack("<I", 4 + sum(map(len, c))) + b"WAVE" + b"".join(c)
info = lambda enc: chunk(b"LIST", b"INFO" + chunk(b"INAM", "Canción".encode(enc) + b"\0") + chunk(b"IART", b"Banda\0") + chunk(b"IPRD", b"Cinta\0") + chunk(b"IGNR", b"Funk\0")
                         + chunk(b"ICRD", b"1977-01\0") + chunk(b"ICMT", b"nota\0") + chunk(b"ITRK", b"6\0") + chunk(b"IXXX", b"?\0"))
fields = dict(title="Canción", artist="Banda", album="Cinta", genre="Funk", year=1977, comment="nota", track=6)
save("info_latin.wav", riff(fmt, info("latin-1"), chunk(b"data", pcm)), tolerance=0.001, **fields)
save("info_utf8_after.wav", riff(chunk(b"LIST", b"adtlxxxx"), fmt, chunk(b"data", pcm), info("utf-8")), tolerance=0.001, **fields)
id3chunk = tag(3, f(3, "TIT2", text("Por ID3")) + f(3, "TPE1", text("Trozo")) + f(3, "APIC", apic(PNG, "image/png")))
for name in (b"id3 ", b"ID3 "):
    save(f"id3_{'low' if name[0] > 96 else 'up'}.wav", riff(fmt, chunk(b"data", pcm), chunk(name, id3chunk)), art=PNG, tolerance=0.001, title="Por ID3", artist="Trozo")

# ---------------------------------------------------------------- imágenes (FFmpeg y constantes de la especificación)
images = {}


def image(name, w, h, *options):
    path = os.path.join(OUT, name)
    run("ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", f"testsrc=size={w}x{h}", "-frames:v", "1", "-bitexact", *options, path)
    s = json.loads(run("ffprobe", "-v", "error", "-of", "json", "-show_streams", path))["streams"][0]
    assert (s["width"], s["height"]) == (w, h)
    images[name] = [w, h]


image("i.png", 33, 21)
image("i.jpg", 34, 22, "-q:v", "20")
image("i.bmp", 35, 23)
image("lossy.webp", 36, 24, "-c:v", "libwebp")
image("lossless.webp", 300, 25, "-c:v", "libwebp", "-lossless", "1")
simple = open(os.path.join(OUT, "lossy.webp"), "rb").read()[12:]
vp8x = b"VP8X" + struct.pack("<I", 10) + bytes(4) + struct.pack("<I", 35)[:3] + struct.pack("<I", 23)[:3]
open(os.path.join(OUT, "extended.webp"), "wb").write(b"RIFF" + struct.pack("<I", 4 + len(vp8x) + len(simple)) + b"WEBP" + vp8x + simple)
images["extended.webp"] = [36, 24]

with open(os.path.join(OUT, "expected.json"), "w", encoding="utf-8") as out:
    json.dump(dict(files=expected, images=images), out, ensure_ascii=False, indent=1, sort_keys=True)
print(len(expected), "ficheros de audio,", len(images), "imágenes,", sum(os.path.getsize(os.path.join(OUT, x)) for x in os.listdir(OUT)) // 1024, "KiB")
