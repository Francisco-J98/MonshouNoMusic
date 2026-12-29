#!/usr/bin/env bash
# Regenera los fixtures de prueba (requiere ffmpeg y flac 1.4+). Los ficheros resultantes ya están
# versionados: solo hace falta ejecutarlo si se quieren cambiar.
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p Flac
gen() { # nombre canales bits segundos [opciones flac...]
  local name=$1 ch=$2 bits=$3 secs=$4; shift 4
  local fmt codec
  case $bits in 8) fmt=u8; codec=pcm_u8;; 16) fmt=s16le; codec=pcm_s16le;; 24) fmt=s24le; codec=pcm_s24le;; 32) fmt=s32le; codec=pcm_s32le;; esac
  # Mezcla determinista: seno 440 Hz + ruido rosa suave (ejercita predictores y residuos Rice).
  ffmpeg -v error -y -f lavfi -i "sine=frequency=440:sample_rate=44100:duration=$secs" \
         -f lavfi -i "anoisesrc=color=pink:amplitude=0.05:seed=7:sample_rate=44100:duration=$secs" \
         -filter_complex "[0][1]amix=inputs=2:normalize=0,volume=0.8,pan=$( [ "$ch" = 1 ] && echo mono || ([ "$ch" = 2 ] && echo stereo) || echo 5.1)|c0=c0$( [ "$ch" -ge 2 ] && for i in $(seq 1 $((ch-1))); do printf '|c%d=%.2f*c0' $i $(echo "1-0.1*$i" | bc); done )" \
         -c:a $codec "/tmp/fx_$name.wav"
  flac -s -f "$@" -o "Flac/$name.flac" "/tmp/fx_$name.wav"
  # PCM de referencia (entero con signo, little-endian; 8 bits se guarda como s8).
  if [ "$bits" = 8 ]; then ffmpeg -v error -y -i "/tmp/fx_$name.wav" -f s8 -c:a pcm_s8 "Flac/$name.raw"
  else ffmpeg -v error -y -i "/tmp/fx_$name.wav" -f $fmt -c:a $codec "Flac/$name.raw"; fi
  rm -f "/tmp/fx_$name.wav"
}
gen s16      2 16 0.5 -5
gen s16_0    2 16 0.5 -0
gen s16_bs   2 16 0.5 --blocksize=1152 -8
gen s16_noseek 2 16 0.5 --no-seektable
gen m16      1 16 0.5 -8
gen s8       2 8  0.3
gen s24      2 24 0.5 -8
gen s32      1 32 0.2
gen c6       6 16 0.25
# Dañados: un byte cambiado en mitad del audio y un fichero truncado.
cp Flac/s16_bs.flac Flac/s16_corrupt.flac
printf '\xff\x00\xff' | dd of=Flac/s16_corrupt.flac bs=1 seek=$(( $(stat -c %s Flac/s16_bs.flac) / 2 )) conv=notrunc status=none
head -c $(( $(stat -c %s Flac/s24.flac) * 6 / 10 )) Flac/s24.flac > Flac/s24_trunc.flac
# No se regeneran aquí: s32_ls, s32_rs, s32_ms y s32_ms_lpc (estéreo de 32 bits con canal "side" de 33, elegidos
# para cubrir cada decorrelación) y s8_overflow (hallado por el fuzzer). Ver docs/PRUEBAS_AVANZADAS.md.
echo "Fixtures FLAC generados en $(pwd)/Flac"
