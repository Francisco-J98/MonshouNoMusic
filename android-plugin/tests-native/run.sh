#!/usr/bin/env bash
# Prueba en el PC (Linux) la salida de audio que se reconecta sola, con un AAudio simulado. Necesita clang,
# un JDK (jni.h) y el NDK de Android (cabeceras de OpenSL ES y AAudio).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
ndk="${ANDROID_NDK_HOME:?define ANDROID_NDK_HOME}"
java="${JAVA_HOME:?define JAVA_HOME}"
headers="$(echo "$ndk"/toolchains/llvm/prebuilt/*/sysroot/usr/include)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
# Solo las carpetas necesarias: las cabeceras de libc del NDK no sirven en el PC.
mkdir -p "$work/include"
cp -r "$headers/SLES" "$headers/aaudio" "$work/include/"
flags=(-std=gnu11 -g -O1 -Wall -Wno-availability -D__INTRODUCED_IN\(x\)= -D_GNU_SOURCE "-I$here/fake" "-I$work/include" "-I$java/include" "-I$java/include/linux" ${SANITIZE:+-fsanitize=$SANITIZE})
clang "${flags[@]}" -fno-sanitize=all -shared -fPIC -o "$work/libaaudio.so" "$here/fake_aaudio.c"
clang "${flags[@]}" -o "$work/test" "$here/audio_output_test.c" "$here/../plugin/src/main/cpp/audio_output.c" -L"$work" -laaudio -lpthread -ldl
LD_LIBRARY_PATH="$work" "$work/test"
