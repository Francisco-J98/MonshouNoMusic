/*
 * AAudio simulado: consume a 44,1 kHz en tiempo real y permite provocar los fallos de un cambio de salida.
 * Se compila como libaaudio.so y audio_output.c lo carga con dlopen, igual que en el teléfono.
 */
#include <aaudio/AAudio.h>
#include <pthread.h>
#include <stdbool.h>
#include <stdlib.h>
#include <time.h>

#define API __attribute__((visibility("default")))

struct AAudioStreamStruct {
	int rate, channels, size;
	bool running, dead;
	double start;
	long long written, base;
};
struct AAudioStreamBuilderStruct {
	int rate, channels;
};

/* Controles de la prueba. */
API int fake_fail_opens; /* próximas aperturas que fallan */
API int fake_fail_starts; /* próximos arranques que fallan */
API int fake_frozen; /* el dispositivo no consume */
API int fake_open_count, fake_live, fake_epoch;
API long long fake_accepted;
API short fake_last;
API int fake_jumps; /* discontinuidades en la rampa de muestras */
static int stream_epoch;

static double now(void) {
	struct timespec t;
	clock_gettime(CLOCK_MONOTONIC, &t);
	return (double)t.tv_sec + (double)t.tv_nsec / 1e9;
}
static long long played(AAudioStream *s) {
	long long n = s->base + (s->running && !fake_frozen ? (long long)((now() - s->start) * s->rate) : 0);
	return n < s->written ? n : s->written;
}

API aaudio_result_t AAudio_createStreamBuilder(AAudioStreamBuilder **b) { *b = calloc(1, sizeof(**b)); return AAUDIO_OK; }
API void AAudioStreamBuilder_setSampleRate(AAudioStreamBuilder *b, int32_t v) { b->rate = v; }
API void AAudioStreamBuilder_setChannelCount(AAudioStreamBuilder *b, int32_t v) { b->channels = v; }
API void AAudioStreamBuilder_setFormat(AAudioStreamBuilder *b, aaudio_format_t v) { (void)b; (void)v; }
API void AAudioStreamBuilder_setSharingMode(AAudioStreamBuilder *b, aaudio_sharing_mode_t v) { (void)b; (void)v; }
API void AAudioStreamBuilder_setPerformanceMode(AAudioStreamBuilder *b, aaudio_performance_mode_t v) { (void)b; (void)v; }
API void AAudioStreamBuilder_setBufferCapacityInFrames(AAudioStreamBuilder *b, int32_t v) { (void)b; (void)v; }
API aaudio_result_t AAudioStreamBuilder_delete(AAudioStreamBuilder *b) { free(b); return AAUDIO_OK; }
API aaudio_result_t AAudioStreamBuilder_openStream(AAudioStreamBuilder *b, AAudioStream **out) {
	if (fake_fail_opens > 0) { fake_fail_opens--; return AAUDIO_ERROR_UNAVAILABLE; }
	AAudioStream *s = calloc(1, sizeof(*s));
	s->rate = b->rate; s->channels = b->channels; s->size = 4096;
	stream_epoch = fake_epoch;
	fake_open_count++; fake_live++;
	*out = s;
	return AAUDIO_OK;
}
API aaudio_result_t AAudioStream_close(AAudioStream *s) { fake_live--; free(s); return AAUDIO_OK; }
API aaudio_result_t AAudioStream_requestStart(AAudioStream *s) {
	if (fake_fail_starts > 0) { fake_fail_starts--; return AAUDIO_ERROR_INVALID_STATE; }
	s->running = true; s->start = now();
	return AAUDIO_OK;
}
API aaudio_result_t AAudioStream_requestPause(AAudioStream *s) { s->base = played(s); s->running = false; return AAUDIO_OK; }
API aaudio_result_t AAudioStream_requestStop(AAudioStream *s) { s->running = false; return AAUDIO_OK; }
API aaudio_result_t AAudioStream_write(AAudioStream *s, const void *data, int32_t frames, int64_t timeout) {
	(void)timeout;
	if (stream_epoch != fake_epoch) return AAUDIO_ERROR_DISCONNECTED;
	int room = s->size - (int)(s->written - played(s));
	if (room < 0) room = 0;
	int n = frames < room ? frames : room;
	const short *in = data;
	for (int i = 0; i < n; i++) {
		if (in[2 * i] != (short)(fake_last + 1)) fake_jumps++;
		fake_last = in[2 * i];
	}
	s->written += n; fake_accepted += n;
	return n;
}
API aaudio_result_t AAudioStream_setBufferSizeInFrames(AAudioStream *s, int32_t v) { s->size = v; return v; }
API int32_t AAudioStream_getSampleRate(AAudioStream *s) { return s->rate; }
API int32_t AAudioStream_getChannelCount(AAudioStream *s) { return s->channels; }
API aaudio_format_t AAudioStream_getFormat(AAudioStream *s) { (void)s; return AAUDIO_FORMAT_PCM_I16; }
API int32_t AAudioStream_getDeviceId(AAudioStream *s) { (void)s; return 7 + fake_epoch; }
API aaudio_stream_state_t AAudioStream_getState(AAudioStream *s) { return s->running ? AAUDIO_STREAM_STATE_STARTED : AAUDIO_STREAM_STATE_PAUSED; }
