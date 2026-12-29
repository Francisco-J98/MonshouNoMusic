/* Sustituto mínimo de <android/log.h> para compilar audio_output.c en el PC. */
#pragma once
#include <stdio.h>
#define ANDROID_LOG_INFO 4
#define ANDROID_LOG_WARN 5
#define __android_log_print(level, tag, ...) (fprintf(stderr, "    [%s] ", tag), fprintf(stderr, __VA_ARGS__), fputc('\n', stderr))
