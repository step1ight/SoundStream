/* Offline COM harness. No device activation, registration or system changes.
 * The class factory and all APO interfaces come from the production DLL.
 * The host supplies only synthetic media types, buffers and a private file. */
#define COBJMACROS
#undef _WIN32_WINNT
#define _WIN32_WINNT 0x0A00
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <audioenginebaseapo.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <math.h>
#include <string.h>

#define DEVICE L"123456781234123412341234567890AB"
#define LIBRARY L".\\SoundStream-" DEVICE L".dll"
#define DIRECTORY L".\\Data-" DEVICE
#define DATAFILE DIRECTORY L"\\audio.bin"
#define CHECK(expr) do { if (!(expr)) { \
    fprintf(stderr, "Line %d: %s failed (Win32 %lu)\n", __LINE__, #expr, GetLastError()); \
    exit(EXIT_FAILURE); } } while (0)
#define OK(expr) do { HRESULT hr_ = (expr); if (hr_ != S_OK) { \
    fprintf(stderr,"Line %d: %s returned 0x%08lx\n",__LINE__,#expr,(unsigned long)hr_); \
    exit(EXIT_FAILURE); } } while (0)

typedef HRESULT (WINAPI *ClassObject)(REFCLSID, REFIID, void **);
typedef HRESULT (WINAPI *CanUnload)(void);
static IAudioProcessingObject *base;
static IAudioProcessingObjectConfiguration *config;
static IAudioProcessingObjectRT *rt;
static _Alignas(16) float input[4096], output[4096];

/* Refer to documented interface IDs independently of the DLL's own headers. */
static GUID guid(const wchar_t *text) {
    GUID value;
    OK(IIDFromString(text, &value));
    return value;
}

typedef struct {
    IAudioMediaType type;
    LONG refs;
    UNCOMPRESSEDAUDIOFORMAT format;
    WAVEFORMATEX wave;
} Media;
static Media media;
static ULONG STDMETHODCALLTYPE retain(IAudioMediaType *p) {
    return (ULONG)InterlockedIncrement(&((Media *)p)->refs);
}
static ULONG STDMETHODCALLTYPE release(IAudioMediaType *p) {
    return (ULONG)InterlockedDecrement(&((Media *)p)->refs);
}
static HRESULT STDMETHODCALLTYPE query(IAudioMediaType *p, REFIID id, void **out) {
    GUID iid = guid(L"{4E997F73-B71F-4798-873B-ED7DFCF15B4D}");
    if (!out) return E_POINTER;
    *out = NULL;
    if (!IsEqualIID(id, &iid) && !IsEqualIID(id, &IID_IUnknown)) return E_NOINTERFACE;
    *out = p;
    retain(p);
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE compressed(IAudioMediaType *p, BOOL *value) {
    (void)p;
    if (!value) return E_POINTER;
    *value = FALSE;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE equal(IAudioMediaType *p, IAudioMediaType *other, DWORD *flags) {
    if (!other || !flags) return E_POINTER;
    *flags = p == other ? AUDIOMEDIATYPE_EQUAL_FORMAT_TYPES | AUDIOMEDIATYPE_EQUAL_FORMAT_DATA |
                          AUDIOMEDIATYPE_EQUAL_FORMAT_USER_DATA : 0;
    return *flags ? S_OK : S_FALSE;
}
static const WAVEFORMATEX *STDMETHODCALLTYPE waveform(IAudioMediaType *p) {
    return &((Media *)p)->wave;
}
static HRESULT STDMETHODCALLTYPE unpack(IAudioMediaType *p, UNCOMPRESSEDAUDIOFORMAT *value) {
    if (!value) return E_POINTER;
    *value = ((Media *)p)->format;
    return S_OK;
}
static IAudioMediaTypeVtbl mediaMethods = { query, retain, release, compressed, equal, waveform, unpack };

typedef struct {
    uint32_t magic, session, written;
    float gain;
    uint32_t writer, heartbeat;
    float microphone, mixed;
    uint32_t reserved[8];
    float samples[16384];
} Bus;
_Static_assert(sizeof(Bus) == 65600, "writer layout");
static volatile Bus *bus;

/* The controlling IUnknown owns one private, nondelegating inner IUnknown.
 * The last client releasing an APO interface must tear down both objects. */
typedef struct {
    IUnknown identity;
    IUnknown *inner;
    LONG refs;
    unsigned queries;
} Outer;

static ULONG STDMETHODCALLTYPE outer_add(IUnknown *p) {
    return (ULONG)InterlockedIncrement(&((Outer *)p)->refs);
}
static ULONG STDMETHODCALLTYPE outer_release(IUnknown *p) {
    Outer *self = (Outer *)p;
    LONG left = InterlockedDecrement(&self->refs);
    CHECK(left >= 0);
    if (!left && self->inner) {
        IUnknown *inner = self->inner;
        self->inner = NULL;
        IUnknown_Release(inner);
    }
    return (ULONG)left;
}
static HRESULT STDMETHODCALLTYPE outer_query(IUnknown *p, REFIID iid, void **out) {
    Outer *self = (Outer *)p;
    if (!out) return E_POINTER;
    *out = NULL;
    ++self->queries;
    if (IsEqualIID(iid, &IID_IUnknown)) {
        *out = p;
        outer_add(p);
        return S_OK;
    }
    return self->inner ? IUnknown_QueryInterface(self->inner, iid, out) : E_NOINTERFACE;
}
static IUnknownVtbl outer_methods = {outer_query, outer_add, outer_release};

static void aggregation(ClassObject get, CanUnload unload) {
    CLSID cls = guid(L"{5AF363CA-A7D1-467C-9234-1234567890AB}");
    IID apo = guid(L"{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}");
    IID audio = guid(L"{9E1D6A6D-DDBC-4E95-A4C7-AD64BA37846C}");
    Outer outer = {{&outer_methods}, NULL, 1, 0};
    IClassFactory *factory = NULL;
    OK(get(&cls, &IID_IClassFactory, (void **)&factory));
    void *invalid = &outer;
    CHECK(IClassFactory_CreateInstance(factory, &outer.identity, &apo, &invalid) == E_NOINTERFACE);
    CHECK(!invalid && outer.refs == 1);
    OK(IClassFactory_CreateInstance(factory, &outer.identity, &IID_IUnknown, (void **)&outer.inner));
    IClassFactory_Release(factory);
    CHECK(outer.inner && outer.inner != &outer.identity && outer.refs == 1 && unload() == S_FALSE);

    IUnknown *id = NULL;
    OK(IUnknown_QueryInterface(outer.inner, &IID_IUnknown, (void **)&id));
    CHECK(id == outer.inner && outer.refs == 1);
    IUnknown_Release(id);
    IAudioProcessingObject *processor = NULL;
    IAudioProcessingObjectRT *realtime = NULL;
    OK(IUnknown_QueryInterface(outer.inner, &apo, (void **)&processor));
    CHECK(processor && (void *)processor != (void *)outer.inner && outer.refs == 2);
    unsigned before = outer.queries;
    OK(IAudioProcessingObject_QueryInterface(processor, &audio, (void **)&realtime));
    CHECK(realtime && outer.refs == 3 && outer.queries == before + 1);
    OK(IAudioProcessingObjectRT_QueryInterface(realtime, &IID_IUnknown, (void **)&id));
    CHECK(id == &outer.identity && outer.refs == 4);
    IUnknown_Release(id);
    IAudioProcessingObject_AddRef(processor);
    CHECK(outer.refs == 4);
    IAudioProcessingObject_Release(processor);
    IAudioProcessingObject_Release(processor);
    CHECK(outer.refs == 2);
    IUnknown_Release(&outer.identity);
    CHECK(outer.refs == 1 && unload() == S_FALSE);
    CHECK(IAudioProcessingObjectRT_CalcInputFrames(realtime, 480) == 480);
    IAudioProcessingObjectRT_Release(realtime);
    CHECK(!outer.refs && !outer.inner && unload() == S_OK);
    puts("PASS aggregation, invalid IID rejection, inner/outer identity, delegated lifetime");
}

static void connect_apo(ClassObject get, CanUnload unload) {
    CLSID cls = guid(L"{5AF363CA-A7D1-467C-9234-1234567890AB}");
    IID apo = guid(L"{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}");
    IID audio = guid(L"{9E1D6A6D-DDBC-4E95-A4C7-AD64BA37846C}");
    IID lock = guid(L"{0E5ED805-ABA6-49C3-8F9A-2B8C889C4FA8}");
    IID effects = guid(L"{BAFE99D2-7436-44CE-9E0E-4D89AFBFFF56}");
    IID effects1 = guid(L"{5FA00F27-ADD6-499A-8A9D-6B98521FA75B}");
    IClassFactory *factory = NULL;
    CHECK(get(&GUID_NULL, &IID_IClassFactory, (void **)&factory) == CLASS_E_CLASSNOTAVAILABLE);
    CHECK(!factory && unload() == S_OK);
    OK(get(&cls, &IID_IClassFactory, (void **)&factory));
    CHECK(unload() == S_FALSE);
    OK(IClassFactory_LockServer(factory, TRUE));
    OK(IClassFactory_LockServer(factory, FALSE));
    OK(IClassFactory_CreateInstance(factory, NULL, &apo, (void **)&base));
    CHECK(!IClassFactory_Release(factory) && unload() == S_FALSE);
    OK(IAudioProcessingObject_QueryInterface(base, &lock, (void **)&config));
    OK(IAudioProcessingObject_QueryInterface(base, &audio, (void **)&rt));
    IUnknown *identity = NULL;
    OK(IAudioProcessingObjectRT_QueryInterface(rt, &IID_IUnknown, (void **)&identity));
    CHECK((void *)identity == (void *)base);
    IUnknown_Release(identity);
    CHECK(IAudioProcessingObject_QueryInterface(base, &GUID_NULL, (void **)&identity) == E_NOINTERFACE);
    CHECK(!identity);
    APO_REG_PROPERTIES *properties = NULL;
    OK(IAudioProcessingObject_GetRegistrationProperties(base, &properties));
    CHECK(properties && IsEqualGUID(&properties->clsid, &cls));
    CHECK((properties->Flags & APO_FLAG_INPLACE) && properties->u32MinInputConnections == 1 &&
          properties->u32MaxOutputConnections == 1 && properties->u32NumAPOInterfaces >= 1);
    CHECK(!wcscmp(properties->szFriendlyName, L"SoundStream"));
    CoTaskMemFree(properties);
    APOInitSystemEffects2 init = {0};
    init.APOInit.cbSize = sizeof(init);
    init.APOInit.clsid = cls;
    CHECK(IAudioProcessingObjectConfiguration_LockForProcess(config,1,NULL,1,NULL) == APOERR_NOT_INITIALIZED);
    OK(IAudioProcessingObject_Initialize(base, sizeof(init), (BYTE *)&init));
    CHECK(IAudioProcessingObject_Initialize(base, sizeof(init), (BYTE *)&init) == APOERR_ALREADY_INITIALIZED);
    HNSTIME latency = -1;
    OK(IAudioProcessingObject_GetLatency(base, &latency));
    CHECK(latency == 0);
    IAudioSystemEffects *old = NULL;
    IAudioSystemEffects2 *fx = NULL;
    OK(IAudioProcessingObject_QueryInterface(base, &effects1, (void **)&old));
    OK(IAudioSystemEffects_QueryInterface(old, &effects, (void **)&fx));
    UINT count = 0;
    GUID *ids = NULL;
    OK(IAudioSystemEffects2_GetEffectsList(fx, &ids, &count, NULL));
    CHECK(count == 1 && ids && IsEqualGUID(ids, &cls));
    CoTaskMemFree(ids);
    IAudioSystemEffects2_Release(fx);
    IAudioSystemEffects_Release(old);
    puts("PASS class factory, COM identity, registration, activation, system effects, unload state");
}

static void set_format(unsigned rate, unsigned channels) {
    media.type.lpVtbl = &mediaMethods;
    media.refs = 1;
    media.format = (UNCOMPRESSEDAUDIOFORMAT){
        guid(L"{00000003-0000-0010-8000-00AA00389B71}"), channels, 4, 32, (float)rate,
        channels == 1 ? 4u : 3u
    };
    media.wave = (WAVEFORMATEX){3,(WORD)channels,rate,rate*channels*4,(WORD)(channels*4),32,0};
    IAudioMediaType *accepted = NULL;
    OK(IAudioProcessingObject_IsInputFormatSupported(base,NULL,&media.type,&accepted));
    CHECK(accepted != NULL);
    IAudioMediaType_Release(accepted);
    OK(IAudioProcessingObject_IsOutputFormatSupported(base,&media.type,&media.type,&accepted));
    CHECK(accepted != NULL);
    IAudioMediaType_Release(accepted);
    Media wrong = media;
    wrong.format.fFramesPerSecond = (float)(rate == 48000 ? 44100 : 48000);
    CHECK(FAILED(IAudioProcessingObject_IsInputFormatSupported(base,&media.type,&wrong.type,&accepted)));
    APO_CONNECTION_DESCRIPTOR src = {APO_CONNECTION_BUFFER_TYPE_EXTERNAL,(UINT_PTR)input,2048,
                                      &media.type,APO_CONNECTION_DESCRIPTOR_SIGNATURE};
    APO_CONNECTION_DESCRIPTOR dst = src;
    dst.pBuffer = (UINT_PTR)output;
    APO_CONNECTION_DESCRIPTOR *a = &src, *b = &dst;
    dst.pFormat = &wrong.type;
    CHECK(FAILED(IAudioProcessingObjectConfiguration_LockForProcess(config,1,&a,1,&b)));
    dst.pFormat = &media.type;
    OK(IAudioProcessingObjectConfiguration_LockForProcess(config,1,&a,1,&b));
    CHECK(IAudioProcessingObjectConfiguration_LockForProcess(config,1,&a,1,&b) == APOERR_APO_LOCKED);
    UINT32 n = 0;
    OK(IAudioProcessingObject_GetInputChannelCount(base,&n));
    CHECK(n == channels && IAudioProcessingObjectRT_CalcInputFrames(rt,480) == 480 &&
          IAudioProcessingObjectRT_CalcOutputFrames(rt,480) == 480);
}
static void unlock(void) {
    OK(IAudioProcessingObjectConfiguration_UnlockForProcess(config));
    CHECK(media.refs == 1);
}
static void process(UINT32 n, APO_BUFFER_FLAGS flags, APO_BUFFER_FLAGS expected, int inplace) {
    APO_CONNECTION_PROPERTY src = {(UINT_PTR)input,n,flags,APO_CONNECTION_PROPERTY_SIGNATURE};
    APO_CONNECTION_PROPERTY dst = {(UINT_PTR)(inplace ? input : output),0,BUFFER_INVALID,APO_CONNECTION_PROPERTY_SIGNATURE};
    APO_CONNECTION_PROPERTY *p = &src, *q = &dst;
    IAudioProcessingObjectRT_APOProcess(rt,1,&p,1,&q);
    CHECK(dst.u32BufferFlags == expected);
    CHECK(dst.u32ValidFrameCount == (expected == BUFFER_INVALID ? 0u : n));
}
static void bypass(void) {
    for (int i = 0; i < 480; ++i) input[i] = (float)(i-240) / 184;
    input[0] = -0.f;
    process(480,BUFFER_VALID,BUFFER_VALID,0);
    CHECK(!memcmp(input,output,480*sizeof(float)));
    process(480,BUFFER_SILENT,BUFFER_SILENT,0);
    for (int i = 0; i < 480; ++i) CHECK(output[i] == 0.f);
}
static void publish(float gain, float mix, uint32_t written) {
    bus->magic = 0;
    ++bus->session;
    bus->gain = gain;
    for (int j = 0; j < 16384; ++j) bus->samples[j] = mix;
    for (int j = 0; j < 4096; ++j) input[j] = .125f;
    bus->written = written;
    bus->writer = GetTickCount();
    bus->magic = 0x4D465831;
}
static void mixing(void) {
    set_format(48000,1);
    bypass();
    CHECK(!bus->heartbeat && !bus->microphone && !bus->mixed);
    process(480,BUFFER_INVALID,BUFFER_INVALID,0);
    process(2049,BUFFER_VALID,BUFFER_INVALID,0);
    publish(.5f, .25f, 2400);
    process(480,BUFFER_VALID,BUFFER_VALID,0);
    CHECK(GetTickCount()-bus->heartbeat < 100);
    CHECK(output[479] == .3125f && bus->microphone == .125f && bus->mixed == .3125f);
    process(480,BUFFER_SILENT,BUFFER_VALID,0);
    CHECK(output[479] == .25f && bus->microphone == 0 && bus->mixed == .25f);
    process(480,BUFFER_VALID,BUFFER_VALID,1);
    CHECK(input[479] == .3125f);
    publish(0.f, 0.f, 2400);
    process(480,BUFFER_VALID,BUFFER_SILENT,0);
    CHECK(output[479] == 0 && bus->microphone == .125f && bus->mixed == 0);
    publish(1.5f, 1.f, 2400);
    process(480,BUFFER_VALID,BUFFER_VALID,0);
    CHECK(output[479] > .9f && output[479] < 1.f);
    publish(NAN, NAN, 2400);
    input[201] = INFINITY;
    input[203] = NAN;
    process(480,BUFFER_VALID,BUFFER_VALID,0);
    for (int i=0;i<480;++i) CHECK(isfinite(output[i]) && fabsf(output[i])<=1.f);
    publish(0.f,.25f,2400);
    bus->writer = GetTickCount()-251;
    bus->heartbeat = 0;
    bypass();
    CHECK(bus->heartbeat == 0);
    publish(0.f,.25f,2400);
    bus->session = 0;
    bypass();
    publish(0.f,.25f,2400);
    bus->magic = 0;
    bypass();
    OK(IAudioProcessingObject_Reset(base));
    unlock();
    puts("PASS mono mix, silent input, in-place, heartbeat, peaks, mute, stale writer, bypass, limiter");
}
static void clocks(unsigned rate, int drift) {
    set_format(rate,2);
    publish(.5f,.25f,UINT32_MAX - 4000);
    unsigned n = rate / 100;
    for (unsigned j = 1; j < 2*n; j += 2) input[j] = -.125f;
    uint32_t previous = 0;
    for (int i = 0; i < 6000; ++i) {
        if (!(i % 2)) {
            uint32_t sent = (uint32_t)((int64_t)i * 480 * (1000+drift) / 1000);
            bus->written += sent - previous;
            previous = sent;
        }
        bus->writer = GetTickCount();
        process(n,BUFFER_VALID,BUFFER_VALID,0);
        for (unsigned j=0;j<n;++j)
            if (i || j >= rate/450) CHECK(output[2*j] == .3125f && output[2*j+1] == .1875f);
    }
    unlock();
    printf("PASS stereo %u Hz, drift %+d000 ppm, uint32 wrap, 60s\n",rate,drift);
}
static void resample(void) {
    set_format(96000,1);
    publish(0.f,0.f,2160);
    for (int j=0;j<2160;++j) bus->samples[j] = (float)j / 4096.f;
    process(960,BUFFER_SILENT,BUFFER_VALID,0);
    CHECK(output[681] == 340.5f / 4096.f);
    publish(1.f,.5f,480);
    process(960,BUFFER_VALID,BUFFER_VALID,0);
    CHECK(output[959] == .125f);
    bus->written = 2400;
    process(960,BUFFER_VALID,BUFFER_VALID,0);
    CHECK(output[959] == .625f);
    for (int i=0;i<9;++i) process(960,BUFFER_VALID,BUFFER_VALID,0);
    CHECK(output[959] == .125f);
    bus->written += 2400;
    process(960,BUFFER_VALID,BUFFER_VALID,0);
    CHECK(output[959] == .625f);
    bus->written += 20000;
    process(960,BUFFER_VALID,BUFFER_VALID,0);
    CHECK(output[959] == .625f);
    unlock();
    puts("PASS interpolation, prebuffer, underrun, recovery, overrun");
}
int main(void) {
    OK(CoInitializeEx(NULL,COINIT_MULTITHREADED));
    HMODULE module = LoadLibraryW(LIBRARY);
    CHECK(module);
    ClassObject create = (ClassObject)(void *)GetProcAddress(module,"DllGetClassObject");
    CanUnload unload = (CanUnload)(void *)GetProcAddress(module,"DllCanUnloadNow");
    CHECK(create && unload);
    aggregation(create,unload);
    connect_apo(create,unload);
    set_format(48000,1);
    bypass();
    unlock();
    CHECK(CreateDirectoryW(DIRECTORY,NULL));
    HANDLE file = CreateFileW(DATAFILE,GENERIC_READ|GENERIC_WRITE,FILE_SHARE_READ|FILE_SHARE_WRITE,
                              NULL,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,NULL);
    CHECK(file != INVALID_HANDLE_VALUE);
    set_format(48000,1);
    bypass();
    unlock();
    HANDLE mapping = CreateFileMappingW(file,NULL,PAGE_READWRITE,0,sizeof(Bus),NULL);
    CHECK(mapping);
    bus = MapViewOfFile(mapping,FILE_MAP_WRITE|FILE_MAP_READ,0,0,sizeof(Bus));
    CHECK(bus);
    mixing();
    clocks(44100,-1);
    clocks(48000,1);
    clocks(96000,-1);
    resample();
    for (int j=0;j<100;++j) { set_format(48000,1); unlock(); }
    CHECK(UnmapViewOfFile((const void *)bus));
    CloseHandle(mapping);
    CloseHandle(file);
    CHECK(DeleteFileW(DATAFILE));
    CHECK(RemoveDirectoryW(DIRECTORY));
    IAudioProcessingObjectRT_Release(rt);
    IAudioProcessingObjectConfiguration_Release(config);
    CHECK(IAudioProcessingObject_Release(base) == 0);
    CHECK(unload() == S_OK);
    CHECK(FreeLibrary(module));
    CoUninitialize();
    puts("PASS missing/truncated mapping, 100 locks, releasing all COM references and unloading DLL");
    return 0;
}
