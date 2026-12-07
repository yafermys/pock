#include "provider.h"
#include "credential.h"
#include "helpers.h"

#include <sddl.h>
#include <new>

const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR g_fieldDescriptors[FI_COUNT] = {
    {FI_TITLE, CPFT_LARGE_TEXT, const_cast<PWSTR>(L"Telefon ile Kilit Aç")},
    {FI_STATUS, CPFT_SMALL_TEXT, const_cast<PWSTR>(L"Durum")},
};

HRESULT Provider::Create(REFIID riid, void** ppv) {
    *ppv = nullptr;
    Provider* p = new (std::nothrow) Provider();
    if (!p) return E_OUTOFMEMORY;
    HRESULT hr = p->QueryInterface(riid, ppv);
    p->Release();
    return hr;
}

Provider::Provider() {
    DllAddRef();
    InitializeCriticalSection(&_cs);
    _stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
}

Provider::~Provider() {
    // Pipe thread'i saglayiciya referans tutar; buraya gelindiyse thread bitmistir.
    if (_thread) CloseHandle(_thread);
    if (_stopEvent) CloseHandle(_stopEvent);
    if (_credential) _credential->Release();
    if (_pcpe) _pcpe->Release();
    DeleteCriticalSection(&_cs);
    DllRelease();
}

IFACEMETHODIMP Provider::QueryInterface(REFIID riid, void** ppv) {
    static const QITAB qit[] = {QITABENT(Provider, ICredentialProvider), {nullptr, 0}};
    return QISearch(this, qit, riid, ppv);
}

IFACEMETHODIMP Provider::SetUsageScenario(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus, DWORD) {
    switch (cpus) {
    case CPUS_LOGON:
    case CPUS_UNLOCK_WORKSTATION:
        _cpus = cpus;
        if (!_credential) {
            _credential = new (std::nothrow) Credential(cpus);
            if (!_credential) return E_OUTOFMEMORY;
        }
        return S_OK;
    case CPUS_CHANGE_PASSWORD:
    case CPUS_CREDUI:
        return E_NOTIMPL;
    default:
        return E_INVALIDARG;
    }
}

IFACEMETHODIMP Provider::SetSerialization(const CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION*) {
    return E_NOTIMPL;
}

IFACEMETHODIMP Provider::Advise(ICredentialProviderEvents* pcpe, UINT_PTR upAdviseContext) {
    EnterCriticalSection(&_cs);
    if (_pcpe) _pcpe->Release();
    _pcpe = pcpe;
    if (_pcpe) _pcpe->AddRef();
    _adviseContext = upAdviseContext;
    LeaveCriticalSection(&_cs);

    if (!_thread && _stopEvent) {
        ResetEvent(_stopEvent);
        AddRef();  // thread bitince Release eder
        // DLL thread calisirken bosaltilmasin diye modul referansi alinir.
        HMODULE hmod = nullptr;
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
                           reinterpret_cast<LPCWSTR>(&g_hinst), &hmod);
        _thread = CreateThread(nullptr, 0, PipeThreadProc, this, 0, nullptr);
        if (!_thread) {
            if (hmod) FreeLibrary(hmod);
            Release();
        }
    }
    return S_OK;
}

IFACEMETHODIMP Provider::UnAdvise() {
    StopPipeThread();
    EnterCriticalSection(&_cs);
    if (_pcpe) {
        _pcpe->Release();
        _pcpe = nullptr;
    }
    _adviseContext = 0;
    LeaveCriticalSection(&_cs);
    return S_OK;
}

IFACEMETHODIMP Provider::GetFieldDescriptorCount(DWORD* pdwCount) {
    *pdwCount = FI_COUNT;
    return S_OK;
}

IFACEMETHODIMP Provider::GetFieldDescriptorAt(DWORD dwIndex, CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** ppcpfd) {
    *ppcpfd = nullptr;
    if (dwIndex >= FI_COUNT) return E_INVALIDARG;
    return FieldDescriptorCoAllocCopy(g_fieldDescriptors[dwIndex], ppcpfd);
}

IFACEMETHODIMP Provider::GetCredentialCount(DWORD* pdwCount, DWORD* pdwDefault, BOOL* pbAutoLogonWithDefault) {
    *pdwCount = 0;
    *pdwDefault = CREDENTIAL_PROVIDER_NO_DEFAULT;
    *pbAutoLogonWithDefault = FALSE;

    // Kurulum yapilmadiysa kutucuk gosterilmez.
    if (!_credential || !HasStoredCredential()) return S_OK;

    *pdwCount = 1;
    if (IsUnlockPending()) {
        *pdwDefault = 0;
        *pbAutoLogonWithDefault = TRUE;
    }
    return S_OK;
}

IFACEMETHODIMP Provider::GetCredentialAt(DWORD dwIndex, ICredentialProviderCredential** ppcpc) {
    *ppcpc = nullptr;
    if (dwIndex != 0 || !_credential) return E_INVALIDARG;
    return _credential->QueryInterface(IID_PPV_ARGS(ppcpc));
}

// ---- Pipe dinleyici -------------------------------------------------------

DWORD WINAPI Provider::PipeThreadProc(LPVOID param) {
    auto* self = static_cast<Provider*>(param);
    self->PipeLoop();
    self->Release();

    HMODULE hmod = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                       reinterpret_cast<LPCWSTR>(&g_hinst), &hmod);
    FreeLibraryAndExitThread(hmod, 0);
}

void Provider::StopPipeThread() {
    if (!_thread) return;
    SetEvent(_stopEvent);
    WaitForSingleObject(_thread, 5000);
    CloseHandle(_thread);
    _thread = nullptr;
}

// Donus: 1 = tamamlandi, 0 = hata/zaman asimi, -1 = durdurma istendi
int Provider::AwaitIo(HANDLE pipe, OVERLAPPED* ov, BOOL started, DWORD timeoutMs, DWORD* bytes) {
    *bytes = 0;
    if (!started) {
        DWORD err = GetLastError();
        if (err == ERROR_PIPE_CONNECTED) return 1;
        if (err != ERROR_IO_PENDING) return 0;

        HANDLE waits[2] = {_stopEvent, ov->hEvent};
        DWORD r = WaitForMultipleObjects(2, waits, FALSE, timeoutMs);
        if (r != WAIT_OBJECT_0 + 1) {
            CancelIo(pipe);
            GetOverlappedResult(pipe, ov, bytes, TRUE);
            return (r == WAIT_OBJECT_0) ? -1 : 0;
        }
    }
    return GetOverlappedResult(pipe, ov, bytes, FALSE) ? 1 : 0;
}

void Provider::PipeLoop() {
    // Yalnizca SYSTEM ve yukseltilmis Administrators baglanabilir.
    PSECURITY_DESCRIPTOR sd = nullptr;
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
            L"D:P(A;;GA;;;SY)(A;;GA;;;BA)", SDDL_REVISION_1, &sd, nullptr)) {
        return;
    }
    SECURITY_ATTRIBUTES sa{sizeof(sa), sd, FALSE};
    HANDLE ioEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!ioEvent) {
        LocalFree(sd);
        return;
    }

    while (WaitForSingleObject(_stopEvent, 0) == WAIT_TIMEOUT) {
        HANDLE pipe = CreateNamedPipeW(
            kPipeName, PIPE_ACCESS_INBOUND | FILE_FLAG_OVERLAPPED,
            PIPE_TYPE_MESSAGE | PIPE_READMODE_MESSAGE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
            1, 0, 256, 0, &sa);
        if (pipe == INVALID_HANDLE_VALUE) {
            // Onceki ornek henuz kapanmamis olabilir; kisa bekleyip tekrar dene.
            if (WaitForSingleObject(_stopEvent, 1000) == WAIT_OBJECT_0) break;
            continue;
        }

        OVERLAPPED ov{};
        ov.hEvent = ioEvent;
        ResetEvent(ioEvent);
        DWORD bytes = 0;
        int r = AwaitIo(pipe, &ov, ConnectNamedPipe(pipe, &ov), INFINITE, &bytes);

        if (r == 1) {
            char buf[32] = {};
            ov = OVERLAPPED{};
            ov.hEvent = ioEvent;
            ResetEvent(ioEvent);
            r = AwaitIo(pipe, &ov, ReadFile(pipe, buf, sizeof(buf), nullptr, &ov), 3000, &bytes);
            const DWORD msgLen = sizeof(kUnlockMessage) - 1;
            if (r == 1 && bytes == msgLen && memcmp(buf, kUnlockMessage, msgLen) == 0) {
                OnUnlockSignal();
            }
        }

        DisconnectNamedPipe(pipe);
        CloseHandle(pipe);
        if (r == -1) break;
    }

    CloseHandle(ioEvent);
    LocalFree(sd);
}

void Provider::OnUnlockSignal() {
    SignalUnlock();
    EnterCriticalSection(&_cs);
    if (_pcpe) _pcpe->CredentialsChanged(_adviseContext);
    LeaveCriticalSection(&_cs);
}
