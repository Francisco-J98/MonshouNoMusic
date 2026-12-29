/*
 * Fuzzing de audio_output.c con AFL++, ASan y UBSan (ver fuzz.sh).
 *
 * La entrada es una secuencia de órdenes: llamadas de OpenSL ES como las de Godot, fallos de la salida de audio y paso
 * del tiempo. El reloj es simulado y el hilo de salida solo avanza cuando la prueba le cede el turno, también en mitad
 * de una llamada a AAudio: cada entrada se repite siempre igual y tres segundos de espera no cuestan nada.
 *
 * Además de lo que detectan los sanitizadores se exige: orden correcto de las muestras, ningún flujo sin cerrar o
 * cerrado dos veces, contadores coherentes y que destruir el reproductor nunca se quede esperando.
 */
#include <dlfcn.h>
#include <pthread.h>
#include <semaphore.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/resource.h>
#include <time.h>
#include <unistd.h>

#define REQUIRE(condition)                                                                   \
	do {                                                                                     \
		if (!(condition)) {                                                                  \
			fprintf(stderr, "propiedad incumplida, linea %d: %s\n", __LINE__, #condition);   \
			abort();                                                                         \
		}                                                                                    \
	} while (0)

/* ------------------------------------------------------------------ Turnos y reloj */

static sem_t turn_main, turn_thread;
static __thread int is_output_thread;
static int64_t sim_now;
static int thread_alive, joining, handoffs;
static void *(*thread_body)(void *);
static void *thread_argument;
static pthread_t thread_id;

/* El hilo de salida devuelve el turno a la prueba. */
static void yield_to_main(void) {
	if (!is_output_thread) {
		return;
	}
	sem_post(&turn_main);
	sem_wait(&turn_thread);
}

/* La prueba deja avanzar al hilo de salida hasta su siguiente punto de espera. */
static void run_thread(void) {
	if (thread_alive) {
		sem_post(&turn_thread);
		sem_wait(&turn_main);
	}
}

static void *thread_wrapper(void *unused) {
	(void)unused;
	is_output_thread = 1;
	sem_wait(&turn_thread);
	void *result = thread_body(thread_argument);
	thread_alive = 0;
	sem_post(&turn_main);
	return result;
}

static int sim_create(pthread_t *id, const pthread_attr_t *attributes, void *(*body)(void *), void *argument) {
	thread_body = body;
	thread_argument = argument;
	thread_alive = 1;
	int error = pthread_create(&thread_id, attributes, thread_wrapper, NULL);
	*id = thread_id;
	return error;
}

static int sim_join(pthread_t id, void **result) {
	joining = 1;
	handoffs = 0;
	while (thread_alive) {
		REQUIRE(++handoffs < 1000); /* sin que pase el tiempo: destruir no puede depender de un plazo */
		run_thread();
	}
	joining = 0;
	return pthread_join(id, result);
}

static int sim_clock(clockid_t clock, struct timespec *t) {
	(void)clock;
	t->tv_sec = sim_now / 1000000000LL;
	t->tv_nsec = sim_now % 1000000000LL;
	return 0;
}

static int sim_wait(pthread_cond_t *condition, pthread_mutex_t *lock) {
	(void)condition;
	pthread_mutex_unlock(lock);
	yield_to_main();
	pthread_mutex_lock(lock);
	return 0; /* despertar de más está permitido y también se prueba así */
}

static int sim_timedwait(pthread_cond_t *condition, pthread_mutex_t *lock, const struct timespec *until) {
	REQUIRE(until->tv_nsec >= 0 && until->tv_nsec < 1000000000L);
	return sim_wait(condition, lock);
}

/* ------------------------------------------------------------------ AAudio simulado */

#include <aaudio/AAudio.h>

struct AAudioStreamStruct {
	int rate, channels, format;
};
struct AAudioStreamBuilderStruct {
	int rate, channels, format;
};

static int live_streams, live_builders, calls_without_time;
static int fail_open, fail_start, fail_pause, fail_write, wrong_format, disconnected, accept_limit, yield_mask, no_library, missing_symbol;
static uint8_t expected; /* las muestras son una rampa de bytes */
static int ramp_known;
/* El hilo está parado dentro de una llamada a AAudio. Si entonces se vacía la cola, aún puede entregar una vez el
 * buffer que ya tenía: Clear no espera a que termine. Godot no llama nunca a Clear en el reproductor, así que solo
 * se tiene en cuenta aquí; por eso lo vaciado no se libera hasta destruir. */
static int in_call, stale_write;
static int room; /* frames que caben en el dispositivo; se vacía al pasar el tiempo */

static void enter(int bit) {
	REQUIRE(++calls_without_time < 100000); /* bucle que no espera nunca */
	if (yield_mask & (1 << bit)) {
		in_call = 1;
		yield_to_main();
		in_call = 0;
	}
}
static aaudio_result_t fake_create(AAudioStreamBuilder **b) {
	enter(0);
	*b = calloc(1, sizeof(**b));
	live_builders++;
	return AAUDIO_OK;
}
static void fake_rate(AAudioStreamBuilder *b, int32_t v) { b->rate = v; }
static void fake_channels(AAudioStreamBuilder *b, int32_t v) { b->channels = v; }
static void fake_format(AAudioStreamBuilder *b, aaudio_format_t v) { b->format = v; }
static void fake_int(AAudioStreamBuilder *b, int32_t v) { REQUIRE(b && v >= 0); }
static aaudio_result_t fake_delete(AAudioStreamBuilder *b) {
	live_builders--;
	free(b);
	return AAUDIO_OK;
}
static aaudio_result_t fake_open(AAudioStreamBuilder *b, AAudioStream **out) {
	enter(1);
	if (fail_open > 0) {
		fail_open--;
		return AAUDIO_ERROR_UNAVAILABLE;
	}
	AAudioStream *s = malloc(sizeof(*s));
	s->rate = b->rate + (wrong_format == 1);
	s->channels = b->channels + (wrong_format == 2);
	s->format = b->format + (wrong_format == 3);
	wrong_format = 0;
	disconnected = 0;
	REQUIRE(++live_streams == 1);
	*out = s;
	return AAUDIO_OK;
}
static aaudio_result_t fake_close(AAudioStream *s) {
	enter(2);
	live_streams--;
	free(s);
	return AAUDIO_OK;
}
static aaudio_result_t fake_start(AAudioStream *s) {
	enter(3);
	REQUIRE(s->channels > 0);
	if (fail_start > 0) {
		fail_start--;
		return AAUDIO_ERROR_INVALID_STATE;
	}
	return AAUDIO_OK;
}
static aaudio_result_t fake_pause(AAudioStream *s) {
	enter(4);
	REQUIRE(s->channels > 0);
	if (fail_pause > 0) {
		fail_pause--;
		return AAUDIO_ERROR_INVALID_STATE;
	}
	return AAUDIO_OK;
}
static aaudio_result_t fake_stop(AAudioStream *s) {
	REQUIRE(s->channels > 0);
	return AAUDIO_OK;
}
static aaudio_result_t fake_write(AAudioStream *s, const void *data, int32_t frames, int64_t timeout) {
	REQUIRE(frames > 0 && timeout == 0);
	enter(5);
	if (fail_write > 0) {
		fail_write--;
		return AAUDIO_ERROR_DISCONNECTED;
	}
	int32_t n = frames < accept_limit ? frames : accept_limit;
	n = n < room ? n : room;
	room -= n;
	const uint8_t *bytes = data;
	for (int32_t i = 0; i < n * s->channels * 2; i++) {
		REQUIRE(!ramp_known || bytes[i] == expected);
		ramp_known = 1;
		expected = (uint8_t)(bytes[i] + 1);
	}
	enter(6);
	if (stale_write) {
		ramp_known = 0;
	}
	stale_write = 0;
	return n;
}
static aaudio_result_t fake_buffer_size(AAudioStream *s, int32_t v) {
	REQUIRE(s && v > 0);
	return v;
}
static int32_t fake_get_rate(AAudioStream *s) { return s->rate; }
static int32_t fake_get_channels(AAudioStream *s) { return s->channels; }
static aaudio_format_t fake_get_format(AAudioStream *s) { return s->format; }
static int32_t fake_device(AAudioStream *s) { return s->rate; }
static aaudio_stream_state_t fake_state(AAudioStream *s) {
	enter(7);
	REQUIRE(s->channels > 0);
	return disconnected ? AAUDIO_STREAM_STATE_DISCONNECTED : AAUDIO_STREAM_STATE_STARTED;
}

static void *sim_dlopen(const char *name, int flags) {
	(void)flags;
	return no_library || strcmp(name, "libaaudio.so") != 0 ? NULL : (void *)&no_library;
}
static char *sim_dlerror(void) { return "simulado"; }
static void *sim_dlsym(void *library, const char *name) {
	static const struct {
		const char *name;
		void *function;
	} table[] = {
		{ "AAudio_createStreamBuilder", fake_create },
		{ "AAudioStreamBuilder_setSampleRate", fake_rate },
		{ "AAudioStreamBuilder_setChannelCount", fake_channels },
		{ "AAudioStreamBuilder_setFormat", fake_format },
		{ "AAudioStreamBuilder_setSharingMode", fake_int },
		{ "AAudioStreamBuilder_setPerformanceMode", fake_int },
		{ "AAudioStreamBuilder_setBufferCapacityInFrames", fake_int },
		{ "AAudioStreamBuilder_openStream", fake_open },
		{ "AAudioStreamBuilder_delete", fake_delete },
		{ "AAudioStream_close", fake_close },
		{ "AAudioStream_requestStart", fake_start },
		{ "AAudioStream_requestPause", fake_pause },
		{ "AAudioStream_requestStop", fake_stop },
		{ "AAudioStream_write", fake_write },
		{ "AAudioStream_setBufferSizeInFrames", fake_buffer_size },
		{ "AAudioStream_getSampleRate", fake_get_rate },
		{ "AAudioStream_getChannelCount", fake_get_channels },
		{ "AAudioStream_getFormat", fake_get_format },
		{ "AAudioStream_getDeviceId", fake_device },
		{ "AAudioStream_getState", fake_state },
		{ "AAudioStreamBuilder_setUsage", fake_int },
		{ "AAudioStreamBuilder_setContentType", fake_int },
	};
	REQUIRE(library);
	for (unsigned int i = 0; i < sizeof(table) / sizeof(table[0]); i++) {
		if (strcmp(table[i].name, name) == 0) {
			return (int)i + 1 == missing_symbol ? NULL : table[i].function;
		}
	}
	return NULL;
}

/* El código real, con el tiempo, el hilo y la carga de bibliotecas sustituidos. */
#define clock_gettime sim_clock
#define pthread_create sim_create
#define pthread_join sim_join
#define pthread_cond_wait sim_wait
#define pthread_cond_timedwait sim_timedwait
#define dlopen sim_dlopen
#define dlsym sim_dlsym
#define dlerror sim_dlerror
#define setpriority(which, who, priority) ((void)0)
#include "../plugin/src/main/cpp/audio_output.c"

/* ------------------------------------------------------------------ Órdenes */

#define MAX_LIVE 64
#define MAX_RETIRED 4096

static uint8_t *live[MAX_LIVE]; /* buffers encolados, en orden */
static unsigned int live_first, live_count;
static uint8_t *retired[MAX_RETIRED]; /* vaciados con Clear */
static unsigned int retired_count;
static uint8_t ramp;
static int callback_action, callback_count;
static int frame_size;

static void release_oldest(void) {
	REQUIRE(live_count > 0);
	free(live[live_first % MAX_LIVE]); /* si el hilo vuelve a leerlo, ASan lo detecta */
	live[live_first % MAX_LIVE] = NULL;
	live_first++;
	live_count--;
}

static void enqueue(SLAndroidSimpleBufferQueueItf queue, unsigned int bytes) {
	if (live_count == MAX_LIVE) {
		return;
	}
	uint8_t *data = malloc(bytes ? bytes : 1); /* tamaño exacto: leer un byte de más es un error */
	uint8_t start = ramp;
	for (unsigned int i = 0; i < bytes; i++) {
		data[i] = ramp++;
	}
	SLresult result = (*queue)->Enqueue(queue, data, bytes);
	if (result != SL_RESULT_SUCCESS) {
		REQUIRE(bytes == 0 || result == SL_RESULT_BUFFER_INSUFFICIENT);
		ramp = start;
		free(data);
		return;
	}
	/* Los bytes sueltos del final no forman un frame y el reproductor los salta. */
	if (bytes % (unsigned int)frame_size) {
		ramp = (uint8_t)(start + bytes - bytes % (unsigned int)frame_size);
	}
	live[(live_first + live_count++) % MAX_LIVE] = data;
}

static void on_buffer_done(SLAndroidSimpleBufferQueueItf queue, void *context) {
	REQUIRE(context == &callback_count);
	callback_count++;
	release_oldest();
	if (callback_action == 1) {
		enqueue(queue, 4096);
	} else if (callback_action == 2) {
		(*queue)->RegisterCallback(queue, on_buffer_done, context);
	}
}

static void one_input(const uint8_t *in, size_t length) {
	/* Estado inicial, también el de la biblioteca: cada entrada empieza de cero. */
	sem_init(&turn_main, 0, 0);
	sem_init(&turn_thread, 0, 0);
	sim_now = 5000000000LL;
	thread_alive = joining = calls_without_time = 0;
	live_streams = live_builders = 0;
	fail_open = fail_start = fail_pause = fail_write = wrong_format = disconnected = yield_mask = 0;
	accept_limit = 4096;
	ramp_known = in_call = stale_write = 0;
	room = 8192;
	live_first = live_count = retired_count = 0;
	ramp = 0;
	callback_action = callback_count = 0;
	aaudio_once = (pthread_once_t)PTHREAD_ONCE_INIT;
	aaudio_available = false;
	memset(&aa, 0, sizeof(aa));
	info.event_total = 0;
	info.frames = info.opens = info.failures = 0;
	info.connected = info.playing = false;

	if (length < 3) {
		return;
	}
	no_library = in[0] == 1;
	missing_symbol = in[0] >= 2 && in[0] < 24 ? in[0] - 1 : 0;
	int channels = in[1] % 4; /* 0 y 3 no son válidos */
	int queue_size = in[2] % 12;
	in += 3;
	length -= 3;

	SLObjectItf engine_object = NULL, mix = NULL, player = NULL;
	SLEngineItf engine = NULL;
	SLresult created = slCreateEngine(&engine_object, 0, NULL, 0, NULL, NULL);
	bool usable = !no_library && (missing_symbol == 0 || missing_symbol > 20);
	REQUIRE((created == SL_RESULT_SUCCESS) == usable);
	if (!usable) {
		return;
	}
	void *none = &none;
	REQUIRE((*engine_object)->GetInterface(engine_object, SL_IID_RECORD, &none) != SL_RESULT_SUCCESS && !none);
	REQUIRE((*engine_object)->GetInterface(engine_object, SL_IID_ENGINE, &engine) == SL_RESULT_SUCCESS);
	REQUIRE((*engine)->CreateOutputMix(engine, &mix, 0, NULL, NULL) == SL_RESULT_SUCCESS);

	/* Copias en el montón y liberadas enseguida: el reproductor no puede guardar punteros a ellas. */
	SLDataLocator_AndroidSimpleBufferQueue *locator = malloc(sizeof(*locator));
	*locator = (SLDataLocator_AndroidSimpleBufferQueue){ SL_DATALOCATOR_ANDROIDSIMPLEBUFFERQUEUE, (SLuint32)queue_size };
	SLDataFormat_PCM *pcm = malloc(sizeof(*pcm));
	*pcm = (SLDataFormat_PCM){ SL_DATAFORMAT_PCM, (SLuint32)channels, SL_SAMPLINGRATE_44_1, SL_PCMSAMPLEFORMAT_FIXED_16,
		SL_PCMSAMPLEFORMAT_FIXED_16, 0, SL_BYTEORDER_LITTLEENDIAN };
	SLDataSource source = { locator, pcm };
	SLresult made = (*engine)->CreateAudioPlayer(engine, &player, &source, NULL, 0, NULL, NULL);
	free(locator);
	free(pcm);
	REQUIRE((made == SL_RESULT_SUCCESS) == ((channels == 1 || channels == 2) && queue_size <= MAX_QUEUE));
	if (made == SL_RESULT_SUCCESS) {
		frame_size = channels * 2;
		SLPlayItf play = NULL;
		SLAndroidSimpleBufferQueueItf queue = NULL;
		REQUIRE((*player)->GetInterface(player, SL_IID_PLAY, &play) == SL_RESULT_SUCCESS);
		REQUIRE((*player)->GetInterface(player, SL_IID_ANDROIDSIMPLEBUFFERQUEUE, &queue) == SL_RESULT_SUCCESS);
		(*queue)->RegisterCallback(queue, on_buffer_done, &callback_count);

		for (size_t i = 0; i + 1 < length; i += 2) {
			uint8_t value = in[i + 1];
			if (retired_count > MAX_RETIRED - MAX_LIVE) {
				break;
			}
			switch (in[i] % 18) {
				case 0: (*player)->Realize(player, SL_BOOLEAN_FALSE); break;
				case 1: enqueue(queue, value); break;
				case 2: enqueue(queue, value * 64u); break;
				case 3: (*play)->SetPlayState(play, value % 5); break;
				case 4: /* pasa el tiempo y el hilo se despierta */
					sim_now += value * 20LL * MS;
					room = value * 882 >= 8192 - room ? 8192 : room + value * 882;
					calls_without_time = 0;
					run_thread();
					break;
				case 5:
					calls_without_time = 0;
					for (int k = 0; k < value % 32; k++) {
						run_thread();
					}
					break;
				case 6:
					(*queue)->Clear(queue);
					/* Lo vaciado se libera al destruir: el hilo puede estar entregándolo todavía. Godot no llama a
					 * Clear en el reproductor. */
					while (live_count > 0 && retired_count < MAX_RETIRED) {
						retired[retired_count++] = live[live_first % MAX_LIVE];
						live[live_first++ % MAX_LIVE] = NULL;
						live_count--;
					}
					REQUIRE(live_count == 0);
					ramp_known = 0;
					stale_write |= in_call;
					break;
				case 7: fail_open = value % 16 == 15 ? 1 << 30 : value % 16; break; /* 15: no vuelve nunca */
				case 8: fail_start = value % 16; break;
				case 9: fail_write = value % 16; break;
				case 10: fail_pause = value % 4; break;
				case 11: wrong_format = value % 4; break;
				case 12: accept_limit = value * 8; break;
				case 13: disconnected = value & 1; break;
				case 14: yield_mask = value; break;
				case 15: callback_action = value % 3; break;
				case 16: {
					char *text = malloc((size_t)value + 1); /* tamaño exacto: describe() no puede pasarse */
					describe(text, (size_t)value + 1);
					REQUIRE(strlen(text) <= value);
					free(text);
					break;
				}
				default: {
					SLuint32 state = 0;
					SLAndroidSimpleBufferQueueState queue_state;
					REQUIRE((*play)->GetPlayState(play, &state) == SL_RESULT_SUCCESS && state >= 1 && state <= 3);
					REQUIRE((*queue)->GetState(queue, &queue_state) == SL_RESULT_SUCCESS && queue_state.count <= MAX_QUEUE);
					break;
				}
			}
		}
		(*player)->Destroy(player);
		while (live_count > 0) {
			release_oldest();
		}
		while (retired_count > 0) {
			free(retired[--retired_count]);
		}
	}
	REQUIRE(live_streams == 0 && live_builders == 0);
	(*mix)->Destroy(mix);
	(*engine_object)->Destroy(engine_object);
	sem_destroy(&turn_main);
	sem_destroy(&turn_thread);
}

#ifdef __AFL_FUZZ_TESTCASE_LEN
__AFL_FUZZ_INIT();
int main(void) {
	__AFL_INIT();
	unsigned char *in = __AFL_FUZZ_TESTCASE_BUF;
	while (__AFL_LOOP(2000)) {
		size_t length = (size_t)__AFL_FUZZ_TESTCASE_LEN;
		uint8_t *copy = malloc(length ? length : 1);
		memcpy(copy, in, length);
		one_input(copy, length);
		free(copy);
	}
	return 0;
}
#else
/* Sin AFL++: repite las entradas guardadas que se pasen como argumentos. */
int main(int argc, char **argv) {
	static uint8_t data[1 << 20];
	for (int i = 1; i < argc; i++) {
		FILE *f = fopen(argv[i], "rb");
		size_t length = f ? fread(data, 1, sizeof(data), f) : 0;
		if (f) {
			fclose(f);
		}
		one_input(data, length);
	}
	printf("%d entradas sin errores\n", argc - 1);
	return 0;
}
#endif
