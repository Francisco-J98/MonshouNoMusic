/*
 * Maneja audio_output.c igual que audio_driver_opensl.cpp de Godot 4.8 (2 buffers de 1024 frames a 44,1 kHz) y
 * comprueba que la música sigue tras los fallos de un cambio de salida. Las muestras son una rampa: cualquier
 * trozo perdido o repetido se detecta. Uso: ver run.sh.
 */
#include <SLES/OpenSLES.h>
#include <SLES/OpenSLES_Android.h>
#include <stdio.h>
#include <string.h>
#include <time.h>
#include <unistd.h>

extern int fake_fail_opens, fake_fail_starts, fake_frozen, fake_open_count, fake_live, fake_epoch, fake_jumps;
extern long long fake_accepted;

#define FRAMES 1024
static short buffers[2][FRAMES * 2];
static int next_buffer;
static short ramp = 1;
static volatile int mixes;
static int failures;

static void fill(short *b) {
	for (int i = 0; i < FRAMES; i++, ramp++) b[2 * i] = b[2 * i + 1] = ramp;
}
static void callback(SLAndroidSimpleBufferQueueItf q, void *context) {
	(void)context;
	short *b = buffers[next_buffer];
	next_buffer ^= 1;
	fill(b);
	mixes++;
	(*q)->Enqueue(q, b, sizeof(buffers[0]));
}
static void check(const char *what, int ok) {
	printf("%s %s\n", ok ? "OK   " : "FALLO", what);
	failures += !ok;
}
static double seconds_during(int ms) {
	long long before = fake_accepted;
	usleep((useconds_t)ms * 1000);
	return (double)(fake_accepted - before) / 44100.0;
}

int main(void) {
	SLObjectItf engine_object, mix, player;
	SLEngineItf engine;
	SLPlayItf play;
	SLAndroidSimpleBufferQueueItf queue;
	SLEngineOption option[] = { { SL_ENGINEOPTION_THREADSAFE, SL_BOOLEAN_TRUE } };
	check("crear motor", slCreateEngine(&engine_object, 1, option, 0, NULL, NULL) == SL_RESULT_SUCCESS);
	(*engine_object)->Realize(engine_object, SL_BOOLEAN_FALSE);
	check("interfaz de motor", (*engine_object)->GetInterface(engine_object, SL_IID_ENGINE, &engine) == SL_RESULT_SUCCESS);
	const SLInterfaceID mix_ids[1] = { SL_IID_ENVIRONMENTALREVERB };
	const SLboolean mix_required[1] = { SL_BOOLEAN_FALSE };
	check("mezcla de salida", (*engine)->CreateOutputMix(engine, &mix, 0, mix_ids, mix_required) == SL_RESULT_SUCCESS);
	(*mix)->Realize(mix, SL_BOOLEAN_FALSE);

	SLDataLocator_AndroidSimpleBufferQueue locator = { SL_DATALOCATOR_ANDROIDSIMPLEBUFFERQUEUE, 2 };
	SLDataFormat_PCM pcm = { SL_DATAFORMAT_PCM, 2, SL_SAMPLINGRATE_44_1, SL_PCMSAMPLEFORMAT_FIXED_16, SL_PCMSAMPLEFORMAT_FIXED_16,
		SL_SPEAKER_FRONT_LEFT | SL_SPEAKER_FRONT_RIGHT, SL_BYTEORDER_LITTLEENDIAN };
	SLDataSource source = { &locator, &pcm };
	SLDataLocator_OutputMix out_locator = { SL_DATALOCATOR_OUTPUTMIX, mix };
	SLDataSink sink = { &out_locator, NULL };
	const SLInterfaceID ids[2] = { SL_IID_BUFFERQUEUE, SL_IID_EFFECTSEND };
	const SLboolean required[2] = { SL_BOOLEAN_TRUE, SL_BOOLEAN_TRUE };
	check("reproductor", (*engine)->CreateAudioPlayer(engine, &player, &source, &sink, 1, ids, required) == SL_RESULT_SUCCESS);
	check("hilo", (*player)->Realize(player, SL_BOOLEAN_FALSE) == SL_RESULT_SUCCESS);
	(*player)->GetInterface(player, SL_IID_PLAY, &play);
	(*player)->GetInterface(player, SL_IID_BUFFERQUEUE, &queue);
	(*queue)->RegisterCallback(queue, callback, NULL);
	for (int i = 0; i < 2; i++) {
		fill(buffers[i]);
		(*queue)->Enqueue(queue, buffers[i], sizeof(buffers[0]));
	}
	(*play)->SetPlayState(play, SL_PLAYSTATE_PLAYING);

	usleep(300000);
	double t = seconds_during(2000);
	printf("      en 2,0 s suenan %.2f s\n", t);
	check("suena a velocidad normal", t > 1.85 && t < 2.15);

	int opens = fake_open_count;
	fake_epoch++;
	t = seconds_during(1000);
	check("cambio de salida: reabre y sigue", fake_open_count == opens + 1 && t > 0.8);

	fake_fail_opens = 7; /* OpenSL ES se rinde al tercero */
	fake_epoch++;
	usleep(5000000);
	check("salida no disponible varios segundos: vuelve a sonar", fake_fail_opens == 0 && seconds_during(1000) > 0.8);

	fake_fail_starts = 4;
	fake_epoch++;
	usleep(2000000);
	check("la salida abre pero no arranca: vuelve a sonar", fake_fail_starts == 0 && seconds_during(1000) > 0.8);

	opens = fake_open_count;
	fake_frozen = 1;
	usleep(3500000);
	fake_frozen = 0;
	check("la salida deja de consumir: se reabre", fake_open_count > opens && seconds_during(1000) > 0.8);

	opens = fake_open_count;
	(*play)->SetPlayState(play, SL_PLAYSTATE_PAUSED);
	usleep(100000);
	(*play)->SetPlayState(play, SL_PLAYSTATE_PLAYING);
	check("pausa breve (bloquear pantalla): mismo flujo", seconds_during(1000) > 0.8 && fake_open_count == opens);

	(*play)->SetPlayState(play, SL_PLAYSTATE_PAUSED);
	usleep(200000);
	int mixed = mixes;
	usleep(3500000);
	check("pausa larga: no mezcla y suelta el dispositivo", mixes == mixed && fake_live == 0);
	fake_epoch++;
	(*play)->SetPlayState(play, SL_PLAYSTATE_PLAYING);
	check("reanudar en otra salida", seconds_during(1000) > 0.8);

	check("ninguna muestra perdida ni repetida al entregar", fake_jumps == 0);

	fake_fail_opens = 1000000;
	fake_epoch++;
	usleep(1500000);
	struct timespec a, b;
	clock_gettime(CLOCK_MONOTONIC, &a);
	(*player)->Destroy(player);
	clock_gettime(CLOCK_MONOTONIC, &b);
	check("cerrar sin salida no se queda esperando", (double)(b.tv_sec - a.tv_sec) + (double)(b.tv_nsec - a.tv_nsec) / 1e9 < 0.2);
	(*mix)->Destroy(mix);
	(*engine_object)->Destroy(engine_object);
	check("todos los flujos cerrados", fake_live == 0);
	printf("%d fallos\n", failures);
	return failures != 0;
}
