#!/usr/bin/env bash
# Fuzzing de audio_output.c con AFL++, AddressSanitizer y UndefinedBehaviorSanitizer.
#   ./fuzz.sh <directorio de salida> [segundos]      busca fallos nuevos
#   ./fuzz.sh replay <ficheros...>                   repite entradas con ASan+UBSan y detección de fugas
# Necesita afl++, clang, un JDK (JAVA_HOME) y el NDK (ANDROID_NDK_HOME).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
ndk="${ANDROID_NDK_HOME:?define ANDROID_NDK_HOME}"
java="${JAVA_HOME:?define JAVA_HOME}"
headers="$(echo "$ndk"/toolchains/llvm/prebuilt/*/sysroot/usr/include)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/include" "$work/seeds"
cp -r "$headers/SLES" "$headers/aaudio" "$work/include/"
flags=(-std=gnu11 -g -O1 -Wall -Wno-availability "-D__INTRODUCED_IN(x)=" -D_GNU_SOURCE "-I$here/fake" "-I$work/include" "-I$java/include" "-I$java/include/linux")
if [ "${1:-}" = replay ]; then
  shift
  clang "${flags[@]}" -fsanitize=address,undefined -fno-sanitize-recover=all -o "$work/replay" "$here/fuzz_audio_output.c" -lpthread
  ASAN_OPTIONS=detect_leaks=1 "$work/replay" "$@"
  exit
fi
out="${1:?directorio de salida}"
AFL_USE_ASAN=1 AFL_USE_UBSAN=1 afl-clang-fast "${flags[@]}" -o "$work/fuzz" "$here/fuzz_audio_output.c" -lpthread
# Semillas: reproducción normal; fallos de apertura y arranque; pausa larga; turnos cedidos a mitad de cada llamada.
printf '\0\2\2\0\0\17\1\2\100\2\100\3\3\4\1\4\5\4\5\4\5' > "$work/seeds/normal"
printf '\0\2\2\0\0\2\100\3\3\7\5\10\3\4\5\4\50\4\62\4\62\11\2\4\10\4\62' > "$work/seeds/fallos"
printf '\0\1\2\0\0\2\40\2\40\3\3\4\1\3\2\4\372\4\1\3\3\4\1\6\0\2\20\4\1' > "$work/seeds/pausa"
printf '\0\2\2\0\0\16\377\2\40\3\3\5\37\15\1\14\0\5\37\6\0\2\20\5\37\20\120\21\0' > "$work/seeds/turnos"
printf '\0\2\2\0\0\2\100\3\3\7\17\4\1\4\62\4\1\7\0\4\62' > "$work/seeds/sin_salida"
AFL_SKIP_CPUFREQ=1 AFL_NO_AFFINITY=1 AFL_I_DONT_CARE_ABOUT_MISSING_CRASHES=1 AFL_NO_UI=1 AFL_AUTORESUME=1 \
  afl-fuzz -V "${2:-600}" -t 1000 -m none -i "$work/seeds" -o "$out" -- "$work/fuzz"
grep -E 'execs_done|corpus_count|saved_crashes|saved_hangs|edges_found|stability' "$out/default/fuzzer_stats"
