#pragma once

#include "common.h"

class Credential;

// Kilit ekranina "Telefon ile Kilit Ac" kutucugu ekler. Arka planda named pipe dinler;
// "UNLOCK" mesaji gelince LogonUI'ye kimlik bilgisinin degistigini bildirir ve
// otomatik oturum acmayi tetikler.
class Provider : public ICredentialProvider {
public:
    static HRESULT Create(REFIID riid, void** ppv);

    // IUnknown
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_ref); }
    IFACEMETHODIMP_(ULONG) Release() override {
        LONG ref = InterlockedDecrement(&_ref);
        if (ref == 0) delete this;
        return ref;
    }

    // ICredentialProvider
    IFACEMETHODIMP SetUsageScenario(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus, DWORD dwFlags) override;
    IFACEMETHODIMP SetSerialization(const CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs) override;
    IFACEMETHODIMP Advise(ICredentialProviderEvents* pcpe, UINT_PTR upAdviseContext) override;
    IFACEMETHODIMP UnAdvise() override;
    IFACEMETHODIMP GetFieldDescriptorCount(DWORD* pdwCount) override;
    IFACEMETHODIMP GetFieldDescriptorAt(DWORD dwIndex, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** ppcpfd) override;
    IFACEMETHODIMP GetCredentialCount(DWORD* pdwCount, DWORD* pdwDefault, BOOL* pbAutoLogonWithDefault) override;
    IFACEMETHODIMP GetCredentialAt(DWORD dwIndex, ICredentialProviderCredential** ppcpc) override;

private:
    Provider();
    ~Provider();

    static DWORD WINAPI PipeThreadProc(LPVOID param);
    void PipeLoop();
    int AwaitIo(HANDLE pipe, OVERLAPPED* ov, BOOL started, DWORD timeoutMs, DWORD* bytes);
    void OnUnlockSignal();
    void StopPipeThread();

    LONG _ref = 1;
    CREDENTIAL_PROVIDER_USAGE_SCENARIO _cpus = CPUS_INVALID;
    Credential* _credential = nullptr;

    CRITICAL_SECTION _cs;
    ICredentialProviderEvents* _pcpe = nullptr;
    UINT_PTR _adviseContext = 0;

    HANDLE _stopEvent = nullptr;
    HANDLE _thread = nullptr;
};
