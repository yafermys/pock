#include "credential.h"
#include "helpers.h"

static constexpr wchar_t kStatusWaiting[] = L"Telefondan onay bekleniyor.";
static constexpr wchar_t kStatusNoCredential[] =
    L"Kayıtlı kimlik bilgisi yok. 'punlock setup' ile kurulum yapın.";
static constexpr wchar_t kStatusFailed[] =
    L"Kilit açılamadı. Kayıtlı parola hatalı olabilir: 'punlock setup' ile yeniden kaydedin.";

Credential::Credential(CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus) : _cpus(cpus) {
    DllAddRef();
}

Credential::~Credential() {
    if (_pcpce) _pcpce->Release();
    DllRelease();
}

IFACEMETHODIMP Credential::QueryInterface(REFIID riid, void** ppv) {
    static const QITAB qit[] = {QITABENT(Credential, ICredentialProviderCredential), {nullptr, 0}};
    return QISearch(this, qit, riid, ppv);
}

IFACEMETHODIMP Credential::Advise(ICredentialProviderCredentialEvents* pcpce) {
    if (_pcpce) _pcpce->Release();
    _pcpce = pcpce;
    if (_pcpce) _pcpce->AddRef();
    return S_OK;
}

IFACEMETHODIMP Credential::UnAdvise() {
    if (_pcpce) {
        _pcpce->Release();
        _pcpce = nullptr;
    }
    return S_OK;
}

IFACEMETHODIMP Credential::SetSelected(BOOL* pbAutoLogon) {
    *pbAutoLogon = IsUnlockPending() ? TRUE : FALSE;
    return S_OK;
}

IFACEMETHODIMP Credential::SetDeselected() {
    return S_OK;
}

IFACEMETHODIMP Credential::GetFieldState(DWORD dwFieldID, CREDENTIAL_PROVIDER_FIELD_STATE* pcpfs,
                                         CREDENTIAL_PROVIDER_FIELD_INTERACTIVE_STATE* pcpfis) {
    switch (dwFieldID) {
    case FI_TITLE:
        *pcpfs = CPFS_DISPLAY_IN_BOTH;
        break;
    case FI_STATUS:
        *pcpfs = CPFS_DISPLAY_IN_SELECTED_TILE;
        break;
    default:
        return E_INVALIDARG;
    }
    *pcpfis = CPFIS_NONE;
    return S_OK;
}

IFACEMETHODIMP Credential::GetStringValue(DWORD dwFieldID, PWSTR* ppwsz) {
    *ppwsz = nullptr;
    switch (dwFieldID) {
    case FI_TITLE:
        return SHStrDupW(g_fieldDescriptors[FI_TITLE].pszLabel, ppwsz);
    case FI_STATUS:
        return SHStrDupW(kStatusWaiting, ppwsz);
    default:
        return E_INVALIDARG;
    }
}

IFACEMETHODIMP Credential::GetBitmapValue(DWORD, HBITMAP* phbmp) {
    *phbmp = nullptr;
    return E_NOTIMPL;
}

IFACEMETHODIMP Credential::GetCheckboxValue(DWORD, BOOL*, PWSTR*) { return E_NOTIMPL; }
IFACEMETHODIMP Credential::GetSubmitButtonValue(DWORD, DWORD*) { return E_NOTIMPL; }
IFACEMETHODIMP Credential::GetComboBoxValueCount(DWORD, DWORD*, DWORD*) { return E_NOTIMPL; }
IFACEMETHODIMP Credential::GetComboBoxValueAt(DWORD, DWORD, PWSTR*) { return E_NOTIMPL; }
IFACEMETHODIMP Credential::SetStringValue(DWORD, PCWSTR) { return E_NOTIMPL; }
IFACEMETHODIMP Credential::SetCheckboxValue(DWORD, BOOL) { return E_NOTIMPL; }
IFACEMETHODIMP Credential::SetComboBoxSelectedValue(DWORD, DWORD) { return E_NOTIMPL; }
IFACEMETHODIMP Credential::CommandLinkClicked(DWORD) { return E_NOTIMPL; }

IFACEMETHODIMP Credential::GetSerialization(CREDENTIAL_PROVIDER_GET_SERIALIZATION_RESPONSE* pcpgsr,
                                            CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs,
                                            PWSTR* ppwszOptionalStatusText,
                                            CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon) {
    *pcpgsr = CPGSR_NO_CREDENTIAL_NOT_FINISHED;
    *ppwszOptionalStatusText = nullptr;
    *pcpsiOptionalStatusIcon = CPSI_NONE;
    ZeroMemory(pcpcs, sizeof(*pcpcs));

    // Guvenlik: gecerli bir telefon sinyali yoksa kayitli parola asla gonderilmez.
    if (!ConsumeUnlockSignal()) {
        SHStrDupW(kStatusWaiting, ppwszOptionalStatusText);
        *pcpsiOptionalStatusIcon = CPSI_WARNING;
        return S_OK;
    }

    StoredCredential cred;
    if (FAILED(ReadStoredCredential(cred))) {
        SHStrDupW(kStatusNoCredential, ppwszOptionalStatusText);
        *pcpsiOptionalStatusIcon = CPSI_ERROR;
        return S_OK;
    }

    HRESULT hr = BuildSerialization(cred, _cpus, pcpcs);
    if (SUCCEEDED(hr)) *pcpgsr = CPGSR_RETURN_CREDENTIAL_FINISHED;
    return hr;
}

IFACEMETHODIMP Credential::ReportResult(NTSTATUS ntsStatus, NTSTATUS,
                                        PWSTR* ppwszOptionalStatusText,
                                        CREDENTIAL_PROVIDER_STATUS_ICON* pcpsiOptionalStatusIcon) {
    *ppwszOptionalStatusText = nullptr;
    *pcpsiOptionalStatusIcon = CPSI_NONE;
    if (ntsStatus != STATUS_SUCCESS) {
        SHStrDupW(kStatusFailed, ppwszOptionalStatusText);
        *pcpsiOptionalStatusIcon = CPSI_ERROR;
    }
    return S_OK;
}
