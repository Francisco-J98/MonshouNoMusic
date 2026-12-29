/*
 * Salida de audio de Monshou No Music que se reconecta sola.
 *
 * Godot 4.8 saca el audio en Android por OpenSL ES. Al cambiar de salida (Bluetooth, USB, altavoz externo)
 * Android invalida la pista de audio y la vuelve a crear; si no lo consigue en tres intentos (~1 s, lo que puede
 * tardar un dispositivo Bluetooth en negociar su codec), el hilo de AudioTrack termina («giving up») y OpenSL ES
 * no vuelve a pedir audio nunca. Godot no se entera ni recrea el reproductor: la música queda parada hasta
 * cerrar la app, y pausar y reanudar no la recupera.
 *
 * Esta biblioteca ocupa el lugar de libOpenSLES.so solo dentro de la app y ofrece la parte de OpenSL ES que usa
 * Godot (motor, mezcla de salida y un reproductor con cola de buffers PCM). Por debajo escribe con AAudio desde
 * un hilo propio y, ante cualquier error o si el dispositivo deja de consumir, cierra el flujo y lo abre de nuevo
 * en la salida vigente, sin límite de intentos mientras haya algo sonando. Mientras no hay salida no se pide audio
 * a Godot, así que la canción espera en el mismo punto.
 *
 * Android 7 (sin AAudio): se delega en la biblioteca del sistema.
 */
#include <SLES/OpenSLES.h>
#include <SLES/OpenSLES_Android.h>
#include <aaudio/AAudio.h>
#include <android/log.h>
#include <dlfcn.h>
#include <errno.h>
#include <jni.h>
#include <pthread.h>
#include <stdarg.h>
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/resource.h>
#include <time.h>

#define TAG "MonshouNoMusicAudio"
#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, TAG, __VA_ARGS__)
#define LOGW(...) __android_log_print(ANDROID_LOG_WARN, TAG, __VA_ARGS__)
#define EXPORT __attribute__((visibility("default")))
#define COUNT(a) (sizeof(a) / sizeof((a)[0]))

#define MAX_QUEUE 8
#define MS 1000000LL

/* Margen de audio ya entregado al sistema (frames). A 44,1 kHz son ~93 ms: absorbe tirones del Bluetooth. */
#define STREAM_BUFFER_FRAMES 4096
/* Espera entre escrituras cuando el dispositivo está lleno. */
#define FULL_WAIT_NS (15 * MS)
/* Sin aceptar ni un frame durante este tiempo, el flujo se da por muerto. Un altavoz Bluetooth en reposo puede
 * tardar más de un segundo en arrancar. */
#define STUCK_NS (3000 * MS)
/* Reintentos de apertura: espera creciente, sin rendirse. */
#define RETRY_MIN_NS (50 * MS)
#define RETRY_MAX_NS (1000 * MS)
/* En pausa se conserva el flujo este tiempo (bloquear la pantalla pausa y reanuda al instante) y luego se cierra. */
#define IDLE_CLOSE_NS (3000 * MS)

/* ------------------------------------------------------------------ Identificadores de interfaz */

/* Mismos valores que la biblioteca del sistema: en Android 7 se le pasan tal cual. */
#define DEFINE_IID(name, a, b, c, d, ...)                                             \
	static const struct SLInterfaceID_ name##_value = { a, b, c, d, { __VA_ARGS__ } }; \
	EXPORT const SLInterfaceID name = &name##_value

DEFINE_IID(SL_IID_ENGINE, 0x8d97c260, 0xddd4, 0x11db, 0x958f, 0x00, 0x02, 0xa5, 0xd5, 0xc5, 0x1b);
DEFINE_IID(SL_IID_PLAY, 0xef0bd9c0, 0xddd7, 0x11db, 0xbf49, 0x00, 0x02, 0xa5, 0xd5, 0xc5, 0x1b);
DEFINE_IID(SL_IID_RECORD, 0xc5657aa0, 0xdddb, 0x11db, 0x82f7, 0x00, 0x02, 0xa5, 0xd5, 0xc5, 0x1b);
DEFINE_IID(SL_IID_BUFFERQUEUE, 0x2bc99cc0, 0xddd4, 0x11db, 0x8d99, 0x00, 0x02, 0xa5, 0xd5, 0xc5, 0x1b);
DEFINE_IID(SL_IID_EFFECTSEND, 0x56e7d200, 0xddd4, 0x11db, 0xaefb, 0x00, 0x02, 0xa5, 0xd5, 0xc5, 0x1b);
DEFINE_IID(SL_IID_ENVIRONMENTALREVERB, 0xc2e5d5f0, 0x94bd, 0x4763, 0x9cac, 0x4e, 0x23, 0x4d, 0x06, 0x83, 0x9e);
DEFINE_IID(SL_IID_ANDROIDCONFIGURATION, 0x89f6a7e0, 0xbeac, 0x11df, 0x8b5c, 0x00, 0x02, 0xa5, 0xd5, 0xc5, 0x1b);
DEFINE_IID(SL_IID_ANDROIDSIMPLEBUFFERQUEUE, 0x198e4940, 0xc5d7, 0x11df, 0xa2a6, 0x00, 0x02, 0xa5, 0xd5, 0xc5, 0x1b);

static bool same_iid(SLInterfaceID a, SLInterfaceID b) {
	return a == b || (a && b && memcmp(a, b, sizeof(*a)) == 0);
}

/* ------------------------------------------------------------------ AAudio (carga dinámica: Android 8+) */

static struct {
	aaudio_result_t (*createStreamBuilder)(AAudioStreamBuilder **);
	void (*setSampleRate)(AAudioStreamBuilder *, int32_t);
	void (*setChannelCount)(AAudioStreamBuilder *, int32_t);
	void (*setFormat)(AAudioStreamBuilder *, aaudio_format_t);
	void (*setSharingMode)(AAudioStreamBuilder *, aaudio_sharing_mode_t);
	void (*setPerformanceMode)(AAudioStreamBuilder *, aaudio_performance_mode_t);
	void (*setBufferCapacity)(AAudioStreamBuilder *, int32_t);
	aaudio_result_t (*openStream)(AAudioStreamBuilder *, AAudioStream **);
	aaudio_result_t (*deleteBuilder)(AAudioStreamBuilder *);
	aaudio_result_t (*close)(AAudioStream *);
	aaudio_result_t (*requestStart)(AAudioStream *);
	aaudio_result_t (*requestPause)(AAudioStream *);
	aaudio_result_t (*requestStop)(AAudioStream *);
	aaudio_result_t (*write)(AAudioStream *, const void *, int32_t, int64_t);
	aaudio_result_t (*setBufferSize)(AAudioStream *, int32_t);
	int32_t (*getSampleRate)(AAudioStream *);
	int32_t (*getChannelCount)(AAudioStream *);
	aaudio_format_t (*getFormat)(AAudioStream *);
	int32_t (*getDeviceId)(AAudioStream *);
	aaudio_stream_state_t (*getState)(AAudioStream *);
	/* Android 9+; pueden faltar. */
	void (*setUsage)(AAudioStreamBuilder *, aaudio_usage_t);
	void (*setContentType)(AAudioStreamBuilder *, aaudio_content_type_t);
} aa;

static bool aaudio_available;
static pthread_once_t aaudio_once = PTHREAD_ONCE_INIT;

static void load_aaudio(void) {
	void *lib = dlopen("libaaudio.so", RTLD_NOW);
	if (!lib) {
		return;
	}

	const struct {
		const char *name;
		void **target;
		bool required;
	} symbols[] = {
		{ "AAudio_createStreamBuilder", (void **)&aa.createStreamBuilder, true },
		{ "AAudioStreamBuilder_setSampleRate", (void **)&aa.setSampleRate, true },
		{ "AAudioStreamBuilder_setChannelCount", (void **)&aa.setChannelCount, true },
		{ "AAudioStreamBuilder_setFormat", (void **)&aa.setFormat, true },
		{ "AAudioStreamBuilder_setSharingMode", (void **)&aa.setSharingMode, true },
		{ "AAudioStreamBuilder_setPerformanceMode", (void **)&aa.setPerformanceMode, true },
		{ "AAudioStreamBuilder_setBufferCapacityInFrames", (void **)&aa.setBufferCapacity, true },
		{ "AAudioStreamBuilder_openStream", (void **)&aa.openStream, true },
		{ "AAudioStreamBuilder_delete", (void **)&aa.deleteBuilder, true },
		{ "AAudioStream_close", (void **)&aa.close, true },
		{ "AAudioStream_requestStart", (void **)&aa.requestStart, true },
		{ "AAudioStream_requestPause", (void **)&aa.requestPause, true },
		{ "AAudioStream_requestStop", (void **)&aa.requestStop, true },
		{ "AAudioStream_write", (void **)&aa.write, true },
		{ "AAudioStream_setBufferSizeInFrames", (void **)&aa.setBufferSize, true },
		{ "AAudioStream_getSampleRate", (void **)&aa.getSampleRate, true },
		{ "AAudioStream_getChannelCount", (void **)&aa.getChannelCount, true },
		{ "AAudioStream_getFormat", (void **)&aa.getFormat, true },
		{ "AAudioStream_getDeviceId", (void **)&aa.getDeviceId, true },
		{ "AAudioStream_getState", (void **)&aa.getState, true },
		{ "AAudioStreamBuilder_setUsage", (void **)&aa.setUsage, false },
		{ "AAudioStreamBuilder_setContentType", (void **)&aa.setContentType, false },
	};
	for (size_t i = 0; i < COUNT(symbols); i++) {
		*symbols[i].target = dlsym(lib, symbols[i].name);
		if (!*symbols[i].target && symbols[i].required) {
			LOGW("AAudio without %s", symbols[i].name);
			return;
		}
	}
	aaudio_available = true;
}

/* ------------------------------------------------------------------ Diagnóstico */

static int64_t now_ns(void) {
	struct timespec t;
	clock_gettime(CLOCK_MONOTONIC, &t);
	return t.tv_sec * 1000000000LL + t.tv_nsec;
}

#define EVENT_COUNT 12

static struct {
	pthread_mutex_t lock;
	const char *mode;
	int64_t opens;
	int64_t failures;
	int64_t frames;
	int32_t device;
	bool playing;
	bool connected;
	struct {
		int64_t at;
		char text[80];
	} events[EVENT_COUNT];
	unsigned int event_total;
} info = { .lock = PTHREAD_MUTEX_INITIALIZER, .mode = "sin iniciar" };

__attribute__((format(printf, 1, 2))) static void note(const char *format, ...) {
	char text[80];
	va_list args;
	va_start(args, format);
	vsnprintf(text, sizeof(text), format, args);
	va_end(args);
	LOGI("%s", text);
	pthread_mutex_lock(&info.lock);
	unsigned int slot = info.event_total++ % EVENT_COUNT;
	info.events[slot].at = now_ns();
	memcpy(info.events[slot].text, text, sizeof(text));
	pthread_mutex_unlock(&info.lock);
}

static void describe(char *out, size_t size) {
	pthread_mutex_lock(&info.lock);
	int64_t now = now_ns();
	int used = snprintf(out, size, "%s, %s, %s, dispositivo %d, aperturas %lld, fallos %lld, sonado %lld s", info.mode,
			info.playing ? "sonando" : "en pausa", info.connected ? "conectada" : "sin conexion", info.device,
			(long long)info.opens, (long long)info.failures, (long long)(info.frames / 44100));
	unsigned int count = info.event_total < EVENT_COUNT ? info.event_total : EVENT_COUNT;
	for (unsigned int i = 0; i < count && used > 0 && (size_t)used < size; i++) {
		unsigned int slot = (info.event_total - count + i) % EVENT_COUNT;
		used += snprintf(out + used, size - (size_t)used, "\n  hace %lld s: %s",
				(long long)((now - info.events[slot].at) / 1000000000LL), info.events[slot].text);
	}
	pthread_mutex_unlock(&info.lock);
}

/** AudioOutput.nativeDescribe(): estado de la salida para «Copiar diagnóstico». Solo ASCII. */
EXPORT JNIEXPORT jstring JNICALL Java_com_monshounomusic_android_AudioOutput_nativeDescribe(JNIEnv *env, jclass clazz) {
	(void)clazz;
	char text[1600];
	describe(text, sizeof(text));
	return (*env)->NewStringUTF(env, text);
}

/* ------------------------------------------------------------------ Reproductor */

typedef struct Player {
	/* Cada interfaz de OpenSL ES es un puntero a su tabla de funciones; se recupera el reproductor por desplazamiento. */
	const struct SLObjectItf_ *object;
	const struct SLPlayItf_ *play;
	const struct SLAndroidSimpleBufferQueueItf_ *queue;

	pthread_t thread;
	bool thread_started;
	pthread_mutex_t lock;
	pthread_cond_t wake;

	/* Protegido por lock. */
	bool exit;
	SLuint32 state;
	struct {
		const uint8_t *data;
		SLuint32 bytes;
	} buffers[MAX_QUEUE];
	unsigned int head, count;
	SLuint32 consumed;
	unsigned int clear_generation;
	slAndroidSimpleBufferQueueCallback callback;
	void *callback_context;

	int32_t rate, channels, frame_bytes;

	/* Solo hilo de salida. */
	AAudioStream *stream;
	bool started;
	int64_t retry_wait;
	int64_t last_progress;
} Player;

#define PLAYER_FROM(itf, member) ((Player *)((char *)(itf) - offsetof(Player, member)))

/** Espera en la condición con el cerrojo tomado; `ns` < 0: sin límite. */
static void wait_locked(Player *p, int64_t ns) {
	if (ns < 0) {
		pthread_cond_wait(&p->wake, &p->lock);
		return;
	}
	int64_t until = now_ns() + ns;
	struct timespec t = { until / 1000000000LL, until % 1000000000LL };
	pthread_cond_timedwait(&p->wake, &p->lock, &t);
}

static bool active_locked(const Player *p) {
	return !p->exit && p->state == SL_PLAYSTATE_PLAYING;
}

/** Espera hasta `ns` o hasta que deje de tocar sonar. Devuelve si hay que seguir sonando. */
static bool wait_while_active(Player *p, int64_t ns) {
	int64_t until = now_ns() + ns;
	pthread_mutex_lock(&p->lock);
	while (active_locked(p)) {
		int64_t left = until - now_ns();
		if (left <= 0) {
			break;
		}
		wait_locked(p, left);
	}
	bool active = active_locked(p);
	pthread_mutex_unlock(&p->lock);
	return active;
}

static void close_stream(Player *p) {
	if (!p->stream) {
		return;
	}
	aa.requestStop(p->stream);
	aa.close(p->stream);
	p->stream = NULL;
	p->started = false;
	pthread_mutex_lock(&info.lock);
	info.connected = false;
	pthread_mutex_unlock(&info.lock);
}

static aaudio_result_t open_stream(Player *p) {
	AAudioStreamBuilder *builder = NULL;
	aaudio_result_t result = aa.createStreamBuilder(&builder);
	if (result != AAUDIO_OK) {
		return result;
	}
	aa.setSampleRate(builder, p->rate);
	aa.setChannelCount(builder, p->channels);
	aa.setFormat(builder, AAUDIO_FORMAT_PCM_I16);
	aa.setSharingMode(builder, AAUDIO_SHARING_MODE_SHARED);
	aa.setPerformanceMode(builder, AAUDIO_PERFORMANCE_MODE_NONE);
	aa.setBufferCapacity(builder, STREAM_BUFFER_FRAMES * 2);
	if (aa.setUsage && aa.setContentType) {
		aa.setUsage(builder, AAUDIO_USAGE_MEDIA);
		aa.setContentType(builder, AAUDIO_CONTENT_TYPE_MUSIC);
	}
	AAudioStream *stream = NULL;
	result = aa.openStream(builder, &stream);
	aa.deleteBuilder(builder);
	if (result != AAUDIO_OK) {
		return result;
	}
	if (aa.getSampleRate(stream) != p->rate || aa.getChannelCount(stream) != p->channels || aa.getFormat(stream) != AAUDIO_FORMAT_PCM_I16) {
		aa.close(stream);
		return AAUDIO_ERROR_INVALID_FORMAT;
	}
	aa.setBufferSize(stream, STREAM_BUFFER_FRAMES);
	p->stream = stream;
	p->started = false;
	return AAUDIO_OK;
}

/** Cierra el flujo tras un fallo; la siguiente vuelta abre otro en la salida vigente. */
static void fail_stream(Player *p, const char *what, aaudio_result_t error) {
	close_stream(p);
	pthread_mutex_lock(&info.lock);
	info.failures++;
	pthread_mutex_unlock(&info.lock);
	/* Un fallo repetido cada segundo no debe borrar del registro lo que pasó antes. */
	if (p->retry_wait < RETRY_MAX_NS) {
		note("%s (%d)", what, error);
	}
}

/** Deja el flujo abierto y en marcha. Devuelve false si hay que reintentar más tarde. */
static bool ensure_started(Player *p) {
	if (!p->stream) {
		aaudio_result_t result = open_stream(p);
		if (result != AAUDIO_OK) {
			fail_stream(p, "no se pudo abrir la salida", result);
			return false;
		}
	}
	if (!p->started) {
		aaudio_result_t result = aa.requestStart(p->stream);
		if (result != AAUDIO_OK) {
			fail_stream(p, "no se pudo iniciar la salida", result);
			return false;
		}
		p->started = true;
		p->last_progress = now_ns();
		int32_t device = aa.getDeviceId(p->stream);
		pthread_mutex_lock(&info.lock);
		bool fresh = !info.connected;
		info.connected = true;
		info.device = device;
		if (fresh) {
			info.opens++;
		}
		pthread_mutex_unlock(&info.lock);
		if (fresh) {
			note("salida abierta, dispositivo %d", device);
		}
	}
	return true;
}

/** Escribe hasta `frames`. Devuelve los frames aceptados (0: probar otra vez). Puede esperar un poco. */
static int32_t write_some(Player *p, const uint8_t *data, int32_t frames) {
	if (!ensure_started(p)) {
		wait_while_active(p, p->retry_wait);
		p->retry_wait = p->retry_wait * 2 < RETRY_MAX_NS ? p->retry_wait * 2 : RETRY_MAX_NS;
		return 0;
	}

	/* Sin bloqueo: con espera, AAudio puede quedarse dentro de AudioTrack::write sin fecha límite si el
	 * dispositivo deja de consumir, y entonces nadie detectaría el fallo. */
	aaudio_result_t written = aa.write(p->stream, data, frames, 0);
	if (written < 0) {
		fail_stream(p, "salida perdida", written);
		wait_while_active(p, p->retry_wait);
		p->retry_wait = p->retry_wait * 2 < RETRY_MAX_NS ? p->retry_wait * 2 : RETRY_MAX_NS;
		return 0;
	}
	if (written > 0) {
		p->last_progress = now_ns();
		p->retry_wait = RETRY_MIN_NS;
		pthread_mutex_lock(&info.lock);
		info.frames += written;
		pthread_mutex_unlock(&info.lock);
		return written;
	}

	if (now_ns() - p->last_progress > STUCK_NS) {
		fail_stream(p, "la salida dejo de consumir", 0);
		return 0;
	}
	if (aa.getState(p->stream) == AAUDIO_STREAM_STATE_DISCONNECTED) {
		fail_stream(p, "salida desconectada", AAUDIO_ERROR_DISCONNECTED);
		return 0;
	}
	wait_while_active(p, FULL_WAIT_NS);
	return 0;
}

static void *output_thread(void *argument) {
	Player *p = argument;
	pthread_setname_np(pthread_self(), "MonshouAudioOut");
	setpriority(PRIO_PROCESS, 0, -16); /* ANDROID_PRIORITY_AUDIO; si no se permite, sigue con la normal. */
	p->retry_wait = RETRY_MIN_NS;

	SLuint32 offset = 0; /* bytes ya entregados del buffer de cabeza */
	unsigned int generation = 0;
	pthread_mutex_lock(&p->lock);
	while (!p->exit) {
		if (generation != p->clear_generation) {
			generation = p->clear_generation;
			offset = 0;
		}

		if (p->state != SL_PLAYSTATE_PLAYING || p->count == 0) {
			if (!p->stream) {
				wait_locked(p, -1);
				continue;
			}
			if (p->started) {
				pthread_mutex_unlock(&p->lock);
				aaudio_result_t result = aa.requestPause(p->stream);
				p->started = false;
				if (result != AAUDIO_OK) {
					close_stream(p);
				}
				p->last_progress = now_ns();
				pthread_mutex_lock(&p->lock);
				continue;
			}
			int64_t left = p->last_progress + IDLE_CLOSE_NS - now_ns();
			if (left > 0) {
				wait_locked(p, left);
				continue;
			}
			pthread_mutex_unlock(&p->lock);
			close_stream(p);
			pthread_mutex_lock(&p->lock);
			continue;
		}

		const uint8_t *data = p->buffers[p->head].data;
		SLuint32 bytes = p->buffers[p->head].bytes;
		pthread_mutex_unlock(&p->lock);

		int32_t frames = (int32_t)(bytes - offset) / p->frame_bytes;
		int32_t written = frames > 0 ? write_some(p, data + offset, frames) : 0;

		pthread_mutex_lock(&p->lock);
		if (generation != p->clear_generation) {
			continue; /* cola vaciada mientras se escribía */
		}
		offset += (SLuint32)(written * p->frame_bytes);
		if ((SLuint32)p->frame_bytes > bytes - offset) {
			offset = 0;
			p->head = (p->head + 1) % MAX_QUEUE;
			p->count--;
			p->consumed++;
			slAndroidSimpleBufferQueueCallback callback = p->callback;
			void *context = p->callback_context;
			pthread_mutex_unlock(&p->lock);
			if (callback) {
				callback(&p->queue, context); /* Godot mezcla el siguiente bloque y lo encola */
			}
			pthread_mutex_lock(&p->lock);
		}
	}
	pthread_mutex_unlock(&p->lock);
	close_stream(p);
	return NULL;
}

/* ---- Interfaz de cola de buffers */

static SLresult queue_enqueue(SLAndroidSimpleBufferQueueItf self, const void *data, SLuint32 bytes) {
	Player *p = PLAYER_FROM(self, queue);
	if (!data || bytes == 0) {
		return SL_RESULT_PARAMETER_INVALID;
	}
	pthread_mutex_lock(&p->lock);
	if (p->count == MAX_QUEUE) {
		pthread_mutex_unlock(&p->lock);
		return SL_RESULT_BUFFER_INSUFFICIENT;
	}
	unsigned int slot = (p->head + p->count++) % MAX_QUEUE;
	p->buffers[slot].data = data;
	p->buffers[slot].bytes = bytes;
	pthread_cond_signal(&p->wake);
	pthread_mutex_unlock(&p->lock);
	return SL_RESULT_SUCCESS;
}

static SLresult queue_clear(SLAndroidSimpleBufferQueueItf self) {
	Player *p = PLAYER_FROM(self, queue);
	pthread_mutex_lock(&p->lock);
	p->head = p->count = 0;
	p->clear_generation++;
	pthread_mutex_unlock(&p->lock);
	return SL_RESULT_SUCCESS;
}

static SLresult queue_get_state(SLAndroidSimpleBufferQueueItf self, SLAndroidSimpleBufferQueueState *state) {
	Player *p = PLAYER_FROM(self, queue);
	if (!state) {
		return SL_RESULT_PARAMETER_INVALID;
	}
	pthread_mutex_lock(&p->lock);
	state->count = p->count;
	state->index = p->consumed;
	pthread_mutex_unlock(&p->lock);
	return SL_RESULT_SUCCESS;
}

static SLresult queue_register_callback(SLAndroidSimpleBufferQueueItf self, slAndroidSimpleBufferQueueCallback callback, void *context) {
	Player *p = PLAYER_FROM(self, queue);
	pthread_mutex_lock(&p->lock);
	p->callback = callback;
	p->callback_context = context;
	pthread_mutex_unlock(&p->lock);
	return SL_RESULT_SUCCESS;
}

static const struct SLAndroidSimpleBufferQueueItf_ queue_table = {
	.Enqueue = queue_enqueue,
	.Clear = queue_clear,
	.GetState = queue_get_state,
	.RegisterCallback = queue_register_callback,
};

/* ---- Interfaz de reproducción */

static SLresult play_set_state(SLPlayItf self, SLuint32 state) {
	Player *p = PLAYER_FROM(self, play);
	if (state < SL_PLAYSTATE_STOPPED || state > SL_PLAYSTATE_PLAYING) {
		return SL_RESULT_PARAMETER_INVALID;
	}
	pthread_mutex_lock(&p->lock);
	p->state = state;
	pthread_cond_signal(&p->wake);
	pthread_mutex_unlock(&p->lock);
	pthread_mutex_lock(&info.lock);
	info.playing = state == SL_PLAYSTATE_PLAYING;
	pthread_mutex_unlock(&info.lock);
	return SL_RESULT_SUCCESS;
}

static SLresult play_get_state(SLPlayItf self, SLuint32 *state) {
	Player *p = PLAYER_FROM(self, play);
	if (!state) {
		return SL_RESULT_PARAMETER_INVALID;
	}
	pthread_mutex_lock(&p->lock);
	*state = p->state;
	pthread_mutex_unlock(&p->lock);
	return SL_RESULT_SUCCESS;
}

/* Las funciones que Godot no usa responden «no disponible» en vez de ser punteros nulos. */
static SLresult play_out(SLPlayItf self, SLmillisecond *value) {
	(void)self;
	(void)value;
	return SL_RESULT_FEATURE_UNSUPPORTED;
}
static SLresult play_in(SLPlayItf self, SLmillisecond value) {
	(void)self;
	(void)value;
	return SL_RESULT_FEATURE_UNSUPPORTED;
}
static SLresult play_register(SLPlayItf self, slPlayCallback callback, void *context) {
	(void)self;
	(void)callback;
	(void)context;
	return SL_RESULT_FEATURE_UNSUPPORTED;
}
static SLresult play_set_mask(SLPlayItf self, SLuint32 mask) {
	(void)self;
	(void)mask;
	return SL_RESULT_FEATURE_UNSUPPORTED;
}
static SLresult play_get_mask(SLPlayItf self, SLuint32 *mask) {
	(void)self;
	(void)mask;
	return SL_RESULT_FEATURE_UNSUPPORTED;
}
static SLresult play_clear_marker(SLPlayItf self) {
	(void)self;
	return SL_RESULT_FEATURE_UNSUPPORTED;
}

static const struct SLPlayItf_ play_table = {
	.SetPlayState = play_set_state,
	.GetPlayState = play_get_state,
	.GetDuration = play_out,
	.GetPosition = play_out,
	.RegisterCallback = play_register,
	.SetCallbackEventsMask = play_set_mask,
	.GetCallbackEventsMask = play_get_mask,
	.SetMarkerPosition = play_in,
	.ClearMarkerPosition = play_clear_marker,
	.GetMarkerPosition = play_out,
	.SetPositionUpdatePeriod = play_in,
	.GetPositionUpdatePeriod = play_out,
};

/* ---- Objetos: partes comunes */

static SLresult object_ok(SLObjectItf self, SLboolean async) {
	(void)self;
	(void)async;
	return SL_RESULT_SUCCESS;
}
static SLresult object_get_state(SLObjectItf self, SLuint32 *state) {
	(void)self;
	if (!state) {
		return SL_RESULT_PARAMETER_INVALID;
	}
	*state = SL_OBJECT_STATE_REALIZED;
	return SL_RESULT_SUCCESS;
}
static SLresult object_register(SLObjectItf self, slObjectCallback callback, void *context) {
	(void)self;
	(void)callback;
	(void)context;
	return SL_RESULT_FEATURE_UNSUPPORTED;
}
static void object_abort(SLObjectItf self) {
	(void)self;
}
static SLresult object_set_priority(SLObjectItf self, SLint32 priority, SLboolean preemptable) {
	(void)self;
	(void)priority;
	(void)preemptable;
	return SL_RESULT_FEATURE_UNSUPPORTED;
}
static SLresult object_get_priority(SLObjectItf self, SLint32 *priority, SLboolean *preemptable) {
	(void)self;
	(void)priority;
	(void)preemptable;
	return SL_RESULT_FEATURE_UNSUPPORTED;
}
static SLresult object_loss_of_control(SLObjectItf self, SLint16 count, SLInterfaceID *ids, SLboolean enabled) {
	(void)self;
	(void)count;
	(void)ids;
	(void)enabled;
	return SL_RESULT_FEATURE_UNSUPPORTED;
}

#define OBJECT_TABLE(realize, get_interface, destroy)                                                   \
	{                                                                                                   \
		.Realize = realize, .Resume = object_ok, .GetState = object_get_state,                          \
		.GetInterface = get_interface, .RegisterCallback = object_register,                             \
		.AbortAsyncOperation = object_abort, .Destroy = destroy, .SetPriority = object_set_priority,    \
		.GetPriority = object_get_priority, .SetLossOfControlInterfaces = object_loss_of_control,       \
	}

/* ---- Objeto reproductor */

static SLresult player_realize(SLObjectItf self, SLboolean async) {
	(void)async;
	Player *p = PLAYER_FROM(self, object);
	if (p->thread_started) {
		return SL_RESULT_SUCCESS;
	}
	if (pthread_create(&p->thread, NULL, output_thread, p) != 0) {
		return SL_RESULT_RESOURCE_ERROR;
	}
	p->thread_started = true;
	return SL_RESULT_SUCCESS;
}

static SLresult player_get_interface(SLObjectItf self, const SLInterfaceID iid, void *out) {
	Player *p = PLAYER_FROM(self, object);
	if (!out) {
		return SL_RESULT_PARAMETER_INVALID;
	}
	if (same_iid(iid, SL_IID_PLAY)) {
		*(SLPlayItf *)out = &p->play;
	} else if (same_iid(iid, SL_IID_BUFFERQUEUE) || same_iid(iid, SL_IID_ANDROIDSIMPLEBUFFERQUEUE)) {
		*(SLAndroidSimpleBufferQueueItf *)out = &p->queue;
	} else {
		*(void **)out = NULL;
		return SL_RESULT_FEATURE_UNSUPPORTED;
	}
	return SL_RESULT_SUCCESS;
}

static void player_destroy(SLObjectItf self) {
	Player *p = PLAYER_FROM(self, object);
	if (p->thread_started) {
		pthread_mutex_lock(&p->lock);
		p->exit = true;
		pthread_cond_signal(&p->wake);
		pthread_mutex_unlock(&p->lock);
		pthread_join(p->thread, NULL);
	}
	pthread_cond_destroy(&p->wake);
	pthread_mutex_destroy(&p->lock);
	free(p);
}

static const struct SLObjectItf_ player_object_table = OBJECT_TABLE(player_realize, player_get_interface, player_destroy);

/* ------------------------------------------------------------------ Motor y mezcla de salida */

typedef struct Engine {
	const struct SLObjectItf_ *object;
	const struct SLEngineItf_ *engine;
} Engine;

typedef struct OutputMix {
	const struct SLObjectItf_ *object;
} OutputMix;

static SLresult no_interface(SLObjectItf self, const SLInterfaceID iid, void *out) {
	(void)self;
	(void)iid;
	if (out) {
		*(void **)out = NULL;
	}
	return SL_RESULT_FEATURE_UNSUPPORTED;
}

static void free_object(SLObjectItf self) {
	free((void *)self); /* `object` es el primer campo de Engine y de OutputMix */
}

static const struct SLObjectItf_ mix_object_table = OBJECT_TABLE(object_ok, no_interface, free_object);

static SLresult engine_create_player(SLEngineItf self, SLObjectItf *out, SLDataSource *source, SLDataSink *sink,
		SLuint32 count, const SLInterfaceID *ids, const SLboolean *required) {
	(void)self;
	(void)sink;
	(void)count;
	(void)ids;
	(void)required;
	if (!out || !source || !source->pFormat || !source->pLocator) {
		return SL_RESULT_PARAMETER_INVALID;
	}
	*out = NULL;
	const SLDataFormat_PCM *pcm = source->pFormat;
	const SLDataLocator_AndroidSimpleBufferQueue *locator = source->pLocator;
	if (pcm->formatType != SL_DATAFORMAT_PCM || pcm->bitsPerSample != SL_PCMSAMPLEFORMAT_FIXED_16 ||
			pcm->numChannels < 1 || pcm->numChannels > 2 || locator->numBuffers > MAX_QUEUE) {
		return SL_RESULT_CONTENT_UNSUPPORTED;
	}

	Player *p = calloc(1, sizeof(Player));
	if (!p) {
		return SL_RESULT_MEMORY_FAILURE;
	}
	p->object = &player_object_table;
	p->play = &play_table;
	p->queue = &queue_table;
	p->state = SL_PLAYSTATE_STOPPED;
	p->rate = (int32_t)(pcm->samplesPerSec / 1000); /* OpenSL ES usa milihercios */
	p->channels = (int32_t)pcm->numChannels;
	p->frame_bytes = p->channels * 2;
	pthread_mutex_init(&p->lock, NULL);
	pthread_condattr_t attributes;
	pthread_condattr_init(&attributes);
	pthread_condattr_setclock(&attributes, CLOCK_MONOTONIC);
	pthread_cond_init(&p->wake, &attributes);
	pthread_condattr_destroy(&attributes);
	*out = &p->object;
	return SL_RESULT_SUCCESS;
}

static SLresult engine_create_mix(SLEngineItf self, SLObjectItf *out, SLuint32 count, const SLInterfaceID *ids, const SLboolean *required) {
	(void)self;
	(void)count;
	(void)ids;
	(void)required;
	if (!out) {
		return SL_RESULT_PARAMETER_INVALID;
	}
	OutputMix *mix = calloc(1, sizeof(OutputMix));
	if (!mix) {
		*out = NULL;
		return SL_RESULT_MEMORY_FAILURE;
	}
	mix->object = &mix_object_table;
	*out = &mix->object;
	return SL_RESULT_SUCCESS;
}

/* La app no graba (driver/enable_input=false y sin permiso RECORD_AUDIO). */
static SLresult engine_create_recorder(SLEngineItf self, SLObjectItf *out, SLDataSource *source, SLDataSink *sink,
		SLuint32 count, const SLInterfaceID *ids, const SLboolean *required) {
	(void)self;
	(void)source;
	(void)sink;
	(void)count;
	(void)ids;
	(void)required;
	if (out) {
		*out = NULL;
	}
	return SL_RESULT_FEATURE_UNSUPPORTED;
}

/* El resto de la tabla queda a NULL: Godot no crea ningún otro tipo de objeto. */
static const struct SLEngineItf_ engine_table = {
	.CreateAudioPlayer = engine_create_player,
	.CreateAudioRecorder = engine_create_recorder,
	.CreateOutputMix = engine_create_mix,
};

static SLresult engine_get_interface(SLObjectItf self, const SLInterfaceID iid, void *out) {
	if (!out) {
		return SL_RESULT_PARAMETER_INVALID;
	}
	if (!same_iid(iid, SL_IID_ENGINE)) {
		return no_interface(self, iid, out);
	}
	*(SLEngineItf *)out = &((Engine *)self)->engine;
	return SL_RESULT_SUCCESS;
}

static const struct SLObjectItf_ engine_object_table = OBJECT_TABLE(object_ok, engine_get_interface, free_object);

static void set_mode(const char *mode) {
	pthread_mutex_lock(&info.lock);
	info.mode = mode;
	pthread_mutex_unlock(&info.lock);
}

typedef SLresult (*CreateEngineFunction)(SLObjectItf *, SLuint32, const SLEngineOption *, SLuint32, const SLInterfaceID *, const SLboolean *);

/** Android 7: la biblioteca del sistema, por su ruta porque comparte nombre con esta. */
static SLresult create_system_engine(SLObjectItf *out, SLuint32 option_count, const SLEngineOption *options,
		SLuint32 count, const SLInterfaceID *ids, const SLboolean *required) {
#ifdef __LP64__
	const char *path = "/system/lib64/libOpenSLES.so";
#else
	const char *path = "/system/lib/libOpenSLES.so";
#endif
	void *lib = dlopen(path, RTLD_NOW | RTLD_LOCAL);
	CreateEngineFunction create = lib ? (CreateEngineFunction)dlsym(lib, "slCreateEngine") : NULL;
	if (!create) {
		LOGW("No AAudio and no system OpenSL ES: %s", dlerror());
		return SL_RESULT_FEATURE_UNSUPPORTED;
	}
	set_mode("OpenSL del sistema");
	return create(out, option_count, options, count, ids, required);
}

EXPORT SLresult SLAPIENTRY slCreateEngine(SLObjectItf *out, SLuint32 option_count, const SLEngineOption *options,
		SLuint32 count, const SLInterfaceID *ids, const SLboolean *required) {
	if (!out) {
		return SL_RESULT_PARAMETER_INVALID;
	}
	pthread_once(&aaudio_once, load_aaudio);
	if (!aaudio_available) {
		return create_system_engine(out, option_count, options, count, ids, required);
	}
	Engine *engine = calloc(1, sizeof(Engine));
	if (!engine) {
		*out = NULL;
		return SL_RESULT_MEMORY_FAILURE;
	}
	engine->object = &engine_object_table;
	engine->engine = &engine_table;
	*out = &engine->object;
	set_mode("AAudio");
	return SL_RESULT_SUCCESS;
}
