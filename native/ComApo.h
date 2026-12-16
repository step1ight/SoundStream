/* COM layer for the capture processor. Compiled in SoundStream.c only. */
static const IID BaseId = {0xfd7f2b29,0x24d0,0x4b5c,{0xb1,0x77,0x59,0x2c,0x39,0xf9,0xca,0x10}};
static const IID RTId = {0x9e1d6a6d,0xddbc,0x4e95,{0xa4,0xc7,0xad,0x64,0xba,0x37,0x84,0x6c}};
static const IID ConfigId = {0x0e5ed805,0xaba6,0x49c3,{0x8f,0x9a,0x2b,0x8c,0x88,0x9c,0x4f,0xa8}};
static const IID EffectsId = {0x5fa00f27,0xadd6,0x499a,{0x8a,0x9d,0x6b,0x98,0x52,0x1f,0xa7,0x5b}};
static const IID Effects2Id = {0xbafe99d2,0x7436,0x44ce,{0x9e,0x0e,0x4d,0x89,0xaf,0xbf,0xff,0x56}};
static const GUID FloatId = {3,0,0x10,{0x80,0,0,0xaa,0,0x38,0x9b,0x71}};
static LONG objects;

static HRESULT query(Instance *s, REFIID iid, void **out) {
    if (!out) return E_POINTER;
    *out=NULL;
    if (IsEqualIID(iid,&IID_IUnknown) && s->outer) {
        *out=&s->inner;
        InterlockedIncrement(&s->refs);
        return S_OK;
    }
    if (IsEqualIID(iid,&IID_IUnknown) || IsEqualIID(iid,&BaseId)) *out=&s->base;
    else if (IsEqualIID(iid,&RTId)) *out=&s->rt;
    else if (IsEqualIID(iid,&ConfigId)) *out=&s->config;
    else if (IsEqualIID(iid,&EffectsId) || IsEqualIID(iid,&Effects2Id)) *out=&s->effects;
    else return E_NOINTERFACE;
    if(s->outer) IUnknown_AddRef(s->outer);
    else InterlockedIncrement(&s->refs);
    return S_OK;
}
static ULONG release(Instance *s) {
    LONG remaining=InterlockedDecrement(&s->refs);
    if (!remaining) {
        if(s->shared) UnmapViewOfFile((const void *)s->shared);
        HeapFree(GetProcessHeap(),0,s);
        InterlockedDecrement(&objects);
    }
    return (ULONG)remaining;
}
/* The Windows audio engine may supply a controlling unknown. It owns
 * the inner IUnknown. All other interfaces use the outer COM identity. */
static HRESULT STDMETHODCALLTYPE inner_query(IUnknown *p, REFIID iid, void **out) {
    return query(CONTAINING_RECORD(p,Instance,inner),iid,out);
}
static ULONG STDMETHODCALLTYPE inner_add(IUnknown *p) {
    return (ULONG)InterlockedIncrement(&CONTAINING_RECORD(p,Instance,inner)->refs);
}
static ULONG STDMETHODCALLTYPE inner_release(IUnknown *p) {
    return release(CONTAINING_RECORD(p,Instance,inner));
}
static IUnknownVtbl inner_table={inner_query,inner_add,inner_release};

#define METHODS(T,field) \
static HRESULT STDMETHODCALLTYPE field##_query(T *p, REFIID iid, void **out) { \
    Instance *s=CONTAINING_RECORD(p,Instance,field); \
    return s->outer ? IUnknown_QueryInterface(s->outer,iid,out) : query(s,iid,out); \
} \
static ULONG STDMETHODCALLTYPE field##_add(T *p) { \
    Instance *s=CONTAINING_RECORD(p,Instance,field); \
    return s->outer ? IUnknown_AddRef(s->outer) : (ULONG)InterlockedIncrement(&s->refs); \
} \
static ULONG STDMETHODCALLTYPE field##_release(T *p) { \
    Instance *s=CONTAINING_RECORD(p,Instance,field); \
    return s->outer ? IUnknown_Release(s->outer) : release(s); \
}

METHODS(IAudioProcessingObject,base)
METHODS(IAudioProcessingObjectRT,rt)
METHODS(IAudioProcessingObjectConfiguration,config)
METHODS(IAudioSystemEffects2,effects)

static HRESULT STDMETHODCALLTYPE reset(IAudioProcessingObject *base) {
    Instance *s=CONTAINING_RECORD(base,Instance,base);
    s->session=0; reset_reader(s,0); return S_OK;
}
static HRESULT STDMETHODCALLTYPE latency(IAudioProcessingObject *p, HNSTIME *n) {
    (void)p;if(!n)return E_POINTER; *n=0; return S_OK;
}
static HRESULT STDMETHODCALLTYPE registration(IAudioProcessingObject *p, APO_REG_PROPERTIES **out) {
    if(!out) return E_POINTER;
    size_t size=offsetof(APO_REG_PROPERTIES,iidAPOInterfaceList)+sizeof(IID);
    APO_REG_PROPERTIES *r=CoTaskMemAlloc(size);
    *out=r;
    if(!r) return E_OUTOFMEMORY;
    memset(r,0,size);
    r->clsid=CONTAINING_RECORD(p,Instance,base)->clsid;
    r->Flags=APO_FLAG_DEFAULT | APO_FLAG_INPLACE;
    memcpy(r->szFriendlyName,L"SoundStream",sizeof(L"SoundStream"));
    memcpy(r->szCopyrightInfo,L"SoundStream",sizeof(L"SoundStream"));
    r->u32MajorVersion=1;
    r->u32MinInputConnections=r->u32MaxInputConnections=1;
    r->u32MinOutputConnections=r->u32MaxOutputConnections=1;
    r->u32MaxInstances=UINT32_MAX;
    r->u32NumAPOInterfaces=1;
    r->iidAPOInterfaceList[0]=BaseId;
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE initialize(IAudioProcessingObject *base,UINT32 size,BYTE *data) {
    Instance *s=CONTAINING_RECORD(base,Instance,base);
    if(s->initialized) return APOERR_ALREADY_INITIALIZED;
    if(size && (!data || size<sizeof(APOInitBaseStruct))) return E_INVALIDARG;
    s->initialized=TRUE;
    return S_OK;
}
static int getformat(IAudioMediaType *p, UNCOMPRESSEDAUDIOFORMAT *f) {
    return p && SUCCEEDED(IAudioMediaType_GetUncompressedAudioFormat(p,f)) &&
        IsEqualGUID(&f->guidFormatType,&FloatId) && f->dwBytesPerSampleContainer==4 &&
        f->dwValidBitsPerSample==32 && f->dwSamplesPerFrame>=1 && f->dwSamplesPerFrame<=32 &&
        f->fFramesPerSecond>=8000 && f->fFramesPerSecond<=384000;
}
static HRESULT STDMETHODCALLTYPE support(IAudioProcessingObject *p,IAudioMediaType *opposite,IAudioMediaType *requested,IAudioMediaType **out) {
    (void)p;
    if(out) *out=NULL;
    if(!requested) return E_POINTER;
    UNCOMPRESSEDAUDIOFORMAT a,b;
    if(!getformat(requested,&a)) return APOERR_FORMAT_NOT_SUPPORTED;
    if(opposite && (!getformat(opposite,&b) || b.fFramesPerSecond!=a.fFramesPerSecond ||
        b.dwSamplesPerFrame!=a.dwSamplesPerFrame)) return APOERR_FORMAT_NOT_SUPPORTED;
    if(out){ *out=requested; IAudioMediaType_AddRef(requested); }
    return S_OK;
}
static HRESULT STDMETHODCALLTYPE channels(IAudioProcessingObject *p,UINT32 *n) {
    Instance *s=CONTAINING_RECORD(p,Instance,base);
    if(!n)return E_POINTER;
    *n=s->channels; return s->channels?S_OK:APOERR_NOT_INITIALIZED;
}
static HRESULT STDMETHODCALLTYPE lock_for_process(IAudioProcessingObjectConfiguration *p, UINT32 ni, APO_CONNECTION_DESCRIPTOR **in,UINT32 no,APO_CONNECTION_DESCRIPTOR **out) {
    Instance *s=CONTAINING_RECORD(p,Instance,config);
    if(s->locked)return APOERR_APO_LOCKED;
    if(!s->initialized)return APOERR_NOT_INITIALIZED;
    if(ni!=1 || no!=1)return APOERR_NUM_CONNECTIONS_INVALID;
    if(!in || !out || !in[0] || !out[0])return E_POINTER;
    UNCOMPRESSEDAUDIOFORMAT a,b;
    if(!getformat(in[0]->pFormat,&a) || !getformat(out[0]->pFormat,&b) ||
       a.dwSamplesPerFrame!=b.dwSamplesPerFrame || a.fFramesPerSecond!=b.fFramesPerSecond)
        return APOERR_INVALID_CONNECTION_FORMAT;
    if(!in[0]->u32MaxFrameCount || in[0]->u32MaxFrameCount>1048576u ||
       out[0]->u32MaxFrameCount<in[0]->u32MaxFrameCount)return APOERR_INVALID_OUTPUT_MAXFRAMECOUNT;
    s->maxFrames=in[0]->u32MaxFrameCount; s->rate=a.fFramesPerSecond;
    s->channels=a.dwSamplesPerFrame;
    if(!s->shared)s->shared=connect_file();
    s->locked=TRUE;
    return reset(&s->base);
}
static HRESULT STDMETHODCALLTYPE unlock_process(IAudioProcessingObjectConfiguration *p) {
    Instance *s=CONTAINING_RECORD(p,Instance,config);
    if(!s->locked)return APOERR_ALREADY_UNLOCKED;
    s->locked=FALSE;
    if(s->shared){UnmapViewOfFile((const void*)s->shared);s->shared=NULL;}
    return S_OK;
}
static UINT32 STDMETHODCALLTYPE unchanged(IAudioProcessingObjectRT *p,UINT32 n) { (void)p;return n; }
static HRESULT STDMETHODCALLTYPE get_effects(IAudioSystemEffects2 *p,GUID **ids,UINT *n,HANDLE event) {
    (void)event;
    if(!ids || !n)return E_POINTER;
    *n=0; *ids=CoTaskMemAlloc(sizeof(GUID));
    if(!*ids)return E_OUTOFMEMORY;
    **ids=CONTAINING_RECORD(p,Instance,effects)->clsid; *n=1;
    return S_OK;
}
static IAudioProcessingObjectVtbl base_table={base_query,base_add,base_release,reset,latency,registration,initialize,support,support,channels};
static IAudioProcessingObjectRTVtbl rt_table={rt_query,rt_add,rt_release,process,unchanged,unchanged};
static IAudioProcessingObjectConfigurationVtbl config_table={config_query,config_add,config_release,lock_for_process,unlock_process};
static IAudioSystemEffects2Vtbl effects_table={effects_query,effects_add,effects_release,get_effects};

typedef struct { IClassFactory factory; LONG refs; CLSID id; } Factory;
static ULONG STDMETHODCALLTYPE add_factory(IClassFactory *p) {
    return (ULONG)InterlockedIncrement(&CONTAINING_RECORD(p,Factory,factory)->refs);
}
static ULONG STDMETHODCALLTYPE free_factory(IClassFactory *p) {
    Factory *f=CONTAINING_RECORD(p,Factory,factory);
    LONG remaining=InterlockedDecrement(&f->refs);
    if(!remaining){HeapFree(GetProcessHeap(),0,f);InterlockedDecrement(&objects);}
    return (ULONG)remaining;
}
static HRESULT STDMETHODCALLTYPE query_factory(IClassFactory *p,REFIID riid,void **out) {
    if(!out)return E_POINTER;
    *out=NULL;
    if(!IsEqualIID(riid,&IID_IClassFactory) && !IsEqualIID(riid,&IID_IUnknown))return E_NOINTERFACE;
    *out=p;add_factory(p);return S_OK;
}
static HRESULT STDMETHODCALLTYPE create(IClassFactory *p,IUnknown *outer,REFIID iid,void **out) {
    if(!out)return E_POINTER;
    *out=NULL;
    if(outer && !IsEqualIID(iid,&IID_IUnknown))return E_NOINTERFACE;
    Instance *s=HeapAlloc(GetProcessHeap(),HEAP_ZERO_MEMORY,sizeof(Instance));
    if(!s)return E_OUTOFMEMORY;
    InterlockedIncrement(&objects);
    s->inner.lpVtbl=&inner_table; s->outer=outer;
    s->base.lpVtbl=&base_table; s->config.lpVtbl=&config_table; s->rt.lpVtbl=&rt_table; s->effects.lpVtbl=&effects_table;
    s->clsid=CONTAINING_RECORD(p,Factory,factory)->id; s->refs=1;
    HRESULT hr=query(s,iid,out); release(s); return hr;
}
static HRESULT STDMETHODCALLTYPE lock_factory(IClassFactory *p,BOOL flag) {
    (void)p;
    if(flag) InterlockedIncrement(&objects);else InterlockedDecrement(&objects);
    return S_OK;
}
static IClassFactoryVtbl factory_table={query_factory,add_factory,free_factory,create,lock_factory};

HRESULT WINAPI DllCanUnloadNow(void) {
    return InterlockedCompareExchange(&objects,0,0)==0?S_OK:S_FALSE;
}
HRESULT WINAPI DllGetClassObject(REFCLSID id,REFIID iid,void **out) {
    if(!out)return E_POINTER;
    *out=NULL;
    if(!id || id->Data1!=0x5af363ca || id->Data2!=0xa7d1 || id->Data3!=0x467c) return CLASS_E_CLASSNOTAVAILABLE;
    Factory *f=HeapAlloc(GetProcessHeap(),HEAP_ZERO_MEMORY,sizeof(Factory));
    if(!f)return E_OUTOFMEMORY;
    InterlockedIncrement(&objects);
    f->factory.lpVtbl=&factory_table; f->id=*id; f->refs=1;
    HRESULT hr=query_factory(&f->factory,iid,out);free_factory(&f->factory);return hr;
}
