#include "common.h"
#include "provider.h"

#include <new>

HINSTANCE g_hinst = nullptr;
static LONG g_dllRef = 0;
static volatile LONG64 g_signalTick = 0;

void DllAddRef() { InterlockedIncrement(&g_dllRef); }
void DllRelease() { InterlockedDecrement(&g_dllRef); }

// ---- Kilit acma sinyali -------------------------------------------------

void SignalUnlock() {
    ULONGLONG now = GetTickCount64();
    InterlockedExchange64(&g_signalTick, static_cast<LONG64>(now ? now : 1));
}

bool IsUnlockPending() {
    ULONGLONG tick = static_cast<ULONGLONG>(InterlockedCompareExchange64(&g_signalTick, 0, 0));
    return tick != 0 && GetTickCount64() - tick < kSignalValidityMs;
}

// Sinyali tek seferlik tuketir: ayni sinyal ikinci kez kullanilamaz.
bool ConsumeUnlockSignal() {
    ULONGLONG tick = static_cast<ULONGLONG>(InterlockedExchange64(&g_signalTick, 0));
    return tick != 0 && GetTickCount64() - tick < kSignalValidityMs;
}

// ---- Class factory --------------------------------------------------------

class ClassFactory : public IClassFactory {
public:
    ClassFactory() { DllAddRef(); }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        static const QITAB qit[] = {QITABENT(ClassFactory, IClassFactory), {nullptr, 0}};
        return QISearch(this, qit, riid, ppv);
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_ref); }
    IFACEMETHODIMP_(ULONG) Release() override {
        LONG ref = InterlockedDecrement(&_ref);
        if (ref == 0) delete this;
        return ref;
    }

    IFACEMETHODIMP CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) override {
        *ppv = nullptr;
        if (pUnkOuter) return CLASS_E_NOAGGREGATION;
        return Provider::Create(riid, ppv);
    }
    IFACEMETHODIMP LockServer(BOOL fLock) override {
        if (fLock) DllAddRef(); else DllRelease();
        return S_OK;
    }

private:
    ~ClassFactory() { DllRelease(); }
    LONG _ref = 1;
};

// ---- DLL giris noktalari ------------------------------------------------

BOOL WINAPI DllMain(HINSTANCE hinst, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_hinst = hinst;
        DisableThreadLibraryCalls(hinst);
    }
    return TRUE;
}

STDAPI DllCanUnloadNow() {
    return (g_dllRef > 0) ? S_FALSE : S_OK;
}

STDAPI DllGetClassObject(REFCLSID rclsid, REFIID riid, void** ppv) {
    *ppv = nullptr;
    if (!IsEqualCLSID(rclsid, CLSID_PhoneUnlockProvider)) return CLASS_E_CLASSNOTAVAILABLE;

    ClassFactory* factory = new (std::nothrow) ClassFactory();
    if (!factory) return E_OUTOFMEMORY;
    HRESULT hr = factory->QueryInterface(riid, ppv);
    factory->Release();
    return hr;
}
