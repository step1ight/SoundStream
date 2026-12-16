/* SoundStream microphone effect. Native x64 Windows APO. */
#define COBJMACROS
#undef _WIN32_WINNT
#define _WIN32_WINNT 0x0A00
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <audioenginebaseapo.h>
#include <stddef.h>
#include <stdint.h>
#include <string.h>

#define DLL_PREFIX "soundstream-"
#define DLL_SUFFIX ".dll"
#define DATA_PREFIX L"Data-"
#define DATA_SUFFIX L"\\audio.bin"

enum { CAPACITY = 16384, MASK = CAPACITY - 1, MAGIC = 0x4D465831, TARGET = 2160 };
typedef struct {
    uint32_t magic, session, written;
    float micGain;
    uint32_t writerTick, pluginTick;
    float micPeak, mixedPeak;
    uint32_t unused[8];
    float samples[CAPACITY];
} Shared;
_Static_assert(sizeof(Shared) == 65600 && offsetof(Shared, samples) == 64, "MMF layout");

typedef struct {
    IAudioProcessingObject base;
    IAudioProcessingObjectRT rt;
    IAudioProcessingObjectConfiguration config;
    IAudioSystemEffects2 effects;
    IUnknown inner;
    IUnknown *outer;
    LONG refs;
    CLSID clsid;
    UINT32 channels, maxFrames;
    BOOL initialized, locked;
    volatile Shared *shared;
    uint32_t session, cursor;
    double rate, phase, speed;
    float fade;
    int primed;
} Instance;

static HMODULE module;
BOOL WINAPI DllMain(HINSTANCE dll, DWORD reason, LPVOID context) {
    (void)context;
    if (reason == DLL_PROCESS_ATTACH) module = dll;
    return TRUE;
}

static int equals_ascii(const wchar_t *s, const char *literal) {
    while (*literal) {
        wchar_t ch = *s++;
        if (ch >= 'A' && ch <= 'Z') ch += 'a' - 'A';
        if (ch != *literal++) return 0;
    }
    return 1;
}

/* The install directory and plug-in are read-only to ordinary users. Open
 * only the existing data file for this particular install, never create it. */
static volatile Shared *connect_file(void) {
    enum {
        prefix = sizeof(DLL_PREFIX) - 1, hex = 32, suffix = sizeof(DLL_SUFFIX) - 1,
        dataPrefix = sizeof(DATA_PREFIX) / sizeof(wchar_t) - 1
    };
    _Static_assert(dataPrefix <= prefix, "in-place path rewrite");
    wchar_t path[1024];
    DWORD len = GetModuleFileNameW(module, path, 1024);
    if (!len || len + 16 >= 1024) return NULL;
    DWORD base = len;
    while (base && path[base-1] != '\\') --base;
    wchar_t *name = path + base;
    if (len - base != prefix + hex + suffix || !equals_ascii(name, DLL_PREFIX) ||
        !equals_ascii(name + prefix + hex, DLL_SUFFIX)) return NULL;
    for (int i = 0; i < hex; ++i) {
        wchar_t c = name[prefix + i];
        if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f') &&
            !(c >= 'A' && c <= 'F')) return NULL;
        name[dataPrefix + i] = c;
    }
    memcpy(name, DATA_PREFIX, dataPrefix * sizeof(wchar_t));
    memcpy(name + dataPrefix + hex, DATA_SUFFIX, sizeof(DATA_SUFFIX));

    HANDLE file = CreateFileW(path, GENERIC_READ | GENERIC_WRITE,
        FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OPEN_REPARSE_POINT, NULL);
    if (file == INVALID_HANDLE_VALUE) return NULL;
    LARGE_INTEGER size;
    HANDLE mapping = NULL;
    if (GetFileSizeEx(file, &size) && size.QuadPart == (LONGLONG)sizeof(Shared))
        mapping = CreateFileMappingW(file, NULL, PAGE_READWRITE, 0, 0, NULL);
    CloseHandle(file);
    if (!mapping) return NULL;
    volatile Shared *view = MapViewOfFile(mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(Shared));
    CloseHandle(mapping);
    if (view) {
        /* First-touch the mapping during setup, off the real-time thread. */
        for (size_t offset = 0; offset < sizeof(Shared); offset += 4096)
            (void)((volatile unsigned char *)view)[offset];
    }
    return view;
}

static inline uint32_t load32(const volatile uint32_t *p) {
    return __atomic_load_n(p, __ATOMIC_ACQUIRE);
}
static inline float sanitize(float v) {
    if (!(v == v)) return 0.0f;
    return v < -4.0f ? -4.0f : v > 4.0f ? 4.0f : v;
}
static inline float magnitude(float v) {
    return v < 0.0f ? -v : v;
}
/* Transparent below the knee, smooth saturation above it. */
static inline float limit(float signal) {
    float d = magnitude(signal) - 0.90f;
    if (d <= 0.0f) return signal;
    float y = 0.90f + d / (1.0f + 10.0f * d);
    return signal < 0.0f ? -y : y;
}

static void reset_reader(Instance *s, uint32_t position) {
    s->cursor = position;
    s->phase = s->speed = 0.0;
    s->fade = 0.0f;
    s->primed = 0;
}

/* All counters use unsigned arithmetic. A 32-bit sample counter wraps in
 * about 25 hours. Ring positions and distances remain valid across wrap. */
static double prepare_reader(Instance *s, uint32_t session, uint32_t end, int n) {
    double step = 48000.0 / s->rate;
    double needed = (double)n * step;
    uint32_t target = TARGET;
    if (needed + 480.0 > TARGET)
        target = needed > 11520.0 ? 12000u : (uint32_t)needed + 480u;
    if (s->session != session) {
        s->session = session;
        reset_reader(s, end > target ? end - target : 0u);
    }
    uint32_t available = end - s->cursor;
    if (available > target + 4096u) {
        /* Late reader or discontinued writer, jump to live audio. */
        reset_reader(s, end - target);
        available = target;
    }
    if (!s->primed) {
        if (available < target) return step;
        s->primed = 1;
    }
    /* Slow drift correction for independent microphone and render clocks.
     * Smooth bursts from the writer and cap pitch change at 0.35 percent. */
    double aim = ((double)available - s->phase - target) / 240000.0;
    if (aim > 0.0035) aim = 0.0035;
    if (aim < -0.0035) aim = -0.0035;
    double smooth = (double)n / (s->rate * 0.35 + n);
    s->speed += smooth * (aim - s->speed);
    return step * (1.0 + s->speed);
}

static inline float read_music(Instance *s, uint32_t end, double step) {
    uint32_t left = end - s->cursor;
    if (left < 2u || left >= CAPACITY) {
        reset_reader(s, end);
        return 0.0f;
    }
    const volatile float *samples = s->shared->samples;
    float a = sanitize(samples[s->cursor & MASK]);
    float b = sanitize(samples[(s->cursor + 1u) & MASK]);
    float music = a + (b - a) * (float)s->phase;
    if (s->fade < 1.0f) {
        s->fade += (float)step / 96.0f;
        if (s->fade > 1.0f) s->fade = 1.0f;
    }
    float gain = s->fade;
    if (left < 97u && (float)(left - 1u) / 96.0f < gain)
        gain = (float)(left - 1u) / 96.0f;
    s->phase += step;
    uint32_t advance = (uint32_t)s->phase;
    s->phase -= advance;
    s->cursor += advance;
    if (advance >= left) reset_reader(s, end);
    return music * gain;
}

/* No disk operations or allocations in the render callback. */
static void STDMETHODCALLTYPE process(IAudioProcessingObjectRT *rt, UINT32 ni, APO_CONNECTION_PROPERTY **src, UINT32 no, APO_CONNECTION_PROPERTY **dst) {
    Instance *s = CONTAINING_RECORD(rt,Instance,rt);
    if (no != 1 || !dst || !dst[0]) return;
    APO_CONNECTION_PROPERTY *o = dst[0];
    if (!s->locked || ni!=1 || !src || !src[0] || !o->pBuffer ||
        src[0]->u32BufferFlags == BUFFER_INVALID || src[0]->u32ValidFrameCount > s->maxFrames) {
        o->u32BufferFlags=BUFFER_INVALID; o->u32ValidFrameCount=0; return;
    }
    const uint32_t n=src[0]->u32ValidFrameCount;
    const float *in = src[0]->u32BufferFlags==BUFFER_VALID ? (const float *)src[0]->pBuffer : NULL;
    float *out=(float *)o->pBuffer;
    volatile Shared *m=s->shared;
    uint32_t session=0, end=0;
    float gain=1.f, pm=0.f, po=0.f;
    if (m && load32(&m->magic)==MAGIC) {
        session=load32(&m->session);
        end=load32(&m->written);
        gain=m->micGain;
        if (!(gain>=0.f && gain<=1.5f)) gain=1.f;
        const uint32_t heartbeat=load32(&m->writerTick);
        if ((uint32_t)(GetTickCount()-heartbeat)>250u ||
            load32(&m->magic)!=MAGIC || session!=load32(&m->session)) session=0;
    }
    if (!session) {
        s->session=0;
        size_t bytes=(size_t)n*s->channels*sizeof(float);
        if (!in) memset(out,0,bytes);
        else if(in!=out) memmove(out,in,bytes);
        o->u32ValidFrameCount=n; o->u32BufferFlags=in?BUFFER_VALID:BUFFER_SILENT; return;
    }
    double step=prepare_reader(s,session,end,(int)n);
    for (uint32_t i=0;i<n;++i) {
        const float music=s->primed?read_music(s,end,step):0.f;
        for(uint32_t c=0;c<s->channels;++c) {
            uint32_t p=i*s->channels+c;
            float v=in?sanitize(in[p]):0.f, mix=limit(v*gain+music);
            out[p]=mix;
            if(magnitude(v)>pm) pm=magnitude(v);
            if(magnitude(mix)>po) po=magnitude(mix);
        }
    }
    o->u32ValidFrameCount=n;
    o->u32BufferFlags=po>0?BUFFER_VALID:BUFFER_SILENT;
    m->micPeak=pm; m->mixedPeak=po;
    __atomic_store_n(&m->pluginTick,(uint32_t)GetTickCount(),__ATOMIC_RELEASE);
}

#include "ComApo.h"
