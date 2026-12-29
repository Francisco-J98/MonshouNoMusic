/*
 * Sonda para un teléfono o emulador: abre el audio como Godot 4.8 y escribe cada segundo cuántos bloques de 1024
 * frames se han pedido (lo normal son ~43). Con LD_LIBRARY_PATH apuntando a la libOpenSLES.so de la app prueba la
 * salida propia; sin él, la del sistema. Uso: device_probe <segundos>.
 */
#include <SLES/OpenSLES.h>
#include <SLES/OpenSLES_Android.h>
#include <stdio.h>
#include <stdlib.h>
#include <unistd.h>

static short buffers[2][2048];
static int next_buffer;
static volatile int mixes;

static void callback(SLAndroidSimpleBufferQueueItf q, void *context) {
	(void)context;
	short *b = buffers[next_buffer];
	next_buffer ^= 1;
	mixes++;
	(*q)->Enqueue(q, b, sizeof(buffers[0]));
}

int main(int argc, char **argv) {
	int seconds = argc > 1 ? atoi(argv[1]) : 20;
	SLObjectItf engine_object, mix, player;
	SLEngineItf engine;
	SLPlayItf play;
	SLAndroidSimpleBufferQueueItf queue;
	if (slCreateEngine(&engine_object, 0, NULL, 0, NULL, NULL) != SL_RESULT_SUCCESS) return 1;
	(*engine_object)->Realize(engine_object, SL_BOOLEAN_FALSE);
	(*engine_object)->GetInterface(engine_object, SL_IID_ENGINE, &engine);
	(*engine)->CreateOutputMix(engine, &mix, 0, NULL, NULL);
	(*mix)->Realize(mix, SL_BOOLEAN_FALSE);
	SLDataLocator_AndroidSimpleBufferQueue locator = { SL_DATALOCATOR_ANDROIDSIMPLEBUFFERQUEUE, 2 };
	SLDataFormat_PCM pcm = { SL_DATAFORMAT_PCM, 2, SL_SAMPLINGRATE_44_1, 16, 16, SL_SPEAKER_FRONT_LEFT | SL_SPEAKER_FRONT_RIGHT, SL_BYTEORDER_LITTLEENDIAN };
	SLDataSource source = { &locator, &pcm };
	SLDataLocator_OutputMix out = { SL_DATALOCATOR_OUTPUTMIX, mix };
	SLDataSink sink = { &out, NULL };
	const SLInterfaceID ids[1] = { SL_IID_BUFFERQUEUE };
	const SLboolean required[1] = { SL_BOOLEAN_TRUE };
	if ((*engine)->CreateAudioPlayer(engine, &player, &source, &sink, 1, ids, required) != SL_RESULT_SUCCESS) return 2;
	(*player)->Realize(player, SL_BOOLEAN_FALSE);
	(*player)->GetInterface(player, SL_IID_PLAY, &play);
	(*player)->GetInterface(player, SL_IID_BUFFERQUEUE, &queue);
	(*queue)->RegisterCallback(queue, callback, NULL);
	for (int i = 0; i < 2; i++) (*queue)->Enqueue(queue, buffers[i], sizeof(buffers[0]));
	(*play)->SetPlayState(play, SL_PLAYSTATE_PLAYING);
	for (int s = 1, last = 0; s <= seconds; s++) {
		sleep(1);
		if (s == seconds - 6) { /* pausar y reanudar, como haría el usuario */
			(*play)->SetPlayState(play, SL_PLAYSTATE_PAUSED);
			(*play)->SetPlayState(play, SL_PLAYSTATE_PLAYING);
			printf("pausa+reanudar ");
		}
		int total = mixes;
		printf("%d ", total - last);
		fflush(stdout);
		last = total;
	}
	printf("\n");
	_exit(0);
}
