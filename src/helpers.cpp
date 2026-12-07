#include "helpers.h"

#include <cwchar>

namespace {

void InitUnicodeString(UNICODE_STRING& us, PCWSTR pwz) {
    size_t cb = wcslen(pwz) * sizeof(wchar_t);
    us.Length = static_cast<USHORT>(cb);
    us.MaximumLength = static_cast<USHORT>(cb);
    us.Buffer = const_cast<PWSTR>(pwz);
}

HRESULT HrFromNtStatus(NTSTATUS st) {
    return HRESULT_FROM_WIN32(LsaNtStatusToWinError(st));
}

HRESULT OpenLsaPolicy(ACCESS_MASK access, LSA_HANDLE* ph) {
    LSA_OBJECT_ATTRIBUTES oa{};
    NTSTATUS st = LsaOpenPolicy(nullptr, &oa, access, ph);
    return st == STATUS_SUCCESS ? S_OK : HrFromNtStatus(st);
}

// Parolayi CredProtect ile korunmus, CoTaskMem ile ayrilmis bir kopyaya cevirir.
HRESULT ProtectPasswordCopy(PCWSTR pwzPassword, PWSTR* ppwzProtected) {
    *ppwzProtected = nullptr;

    PWSTR pwzCopy = nullptr;
    HRESULT hr = SHStrDupW(pwzPassword, &pwzCopy);
    if (FAILED(hr)) return hr;

    if (*pwzCopy == L'\0') {
        *ppwzProtected = pwzCopy;
        return S_OK;
    }

    CRED_PROTECTION_TYPE protType;
    if (CredIsProtectedW(pwzCopy, &protType) && protType != CredUnprotected) {
        *ppwzProtected = pwzCopy;
        return S_OK;
    }

    DWORD cchInput = static_cast<DWORD>(wcslen(pwzCopy) + 1);
    DWORD cchProtected = 0;
    if (!CredProtectW(FALSE, pwzCopy, cchInput, nullptr, &cchProtected, nullptr)) {
        DWORD err = GetLastError();
        if (err == ERROR_INSUFFICIENT_BUFFER && cchProtected > 0) {
            PWSTR pwzProtected = static_cast<PWSTR>(CoTaskMemAlloc(cchProtected * sizeof(wchar_t)));
            if (!pwzProtected) {
                hr = E_OUTOFMEMORY;
            } else if (CredProtectW(FALSE, pwzCopy, cchInput, pwzProtected, &cchProtected, nullptr)) {
                *ppwzProtected = pwzProtected;
                hr = S_OK;
            } else {
                hr = HRESULT_FROM_WIN32(GetLastError());
                CoTaskMemFree(pwzProtected);
            }
        } else {
            hr = HRESULT_FROM_WIN32(err);
        }
    } else {
        hr = E_UNEXPECTED;
    }

    SecureZeroMemory(pwzCopy, wcslen(pwzCopy) * sizeof(wchar_t));
    CoTaskMemFree(pwzCopy);
    return hr;
}

// KERB_INTERACTIVE_UNLOCK_LOGON yapisini, isaretcileri ofsete cevirerek tek tampona paketler.
HRESULT PackKerbUnlockLogon(const KERB_INTERACTIVE_UNLOCK_LOGON& kiul, BYTE** prgb, DWORD* pcb) {
    const KERB_INTERACTIVE_LOGON& in = kiul.Logon;
    DWORD cb = sizeof(kiul) + in.LogonDomainName.Length + in.UserName.Length + in.Password.Length;

    BYTE* rgb = static_cast<BYTE*>(CoTaskMemAlloc(cb));
    if (!rgb) return E_OUTOFMEMORY;
    ZeroMemory(rgb, cb);

    auto* out = reinterpret_cast<KERB_INTERACTIVE_UNLOCK_LOGON*>(rgb);
    out->Logon.MessageType = in.MessageType;
    BYTE* pb = rgb + sizeof(*out);

    auto copy = [&](const UNICODE_STRING& src, UNICODE_STRING& dst) {
        dst.Length = src.Length;
        dst.MaximumLength = src.Length;
        if (src.Length) CopyMemory(pb, src.Buffer, src.Length);
        dst.Buffer = reinterpret_cast<PWSTR>(static_cast<ULONG_PTR>(pb - rgb));
        pb += src.Length;
    };
    copy(in.LogonDomainName, out->Logon.LogonDomainName);
    copy(in.UserName, out->Logon.UserName);
    copy(in.Password, out->Logon.Password);

    *prgb = rgb;
    *pcb = cb;
    return S_OK;
}

HRESULT RetrieveNegotiateAuthPackage(ULONG* pulPackage) {
    HANDLE hLsa = nullptr;
    NTSTATUS st = LsaConnectUntrusted(&hLsa);
    if (st != STATUS_SUCCESS) return HrFromNtStatus(st);

    LSA_STRING name;
    name.Buffer = const_cast<PCHAR>(NEGOSSP_NAME_A);
    name.Length = static_cast<USHORT>(strlen(NEGOSSP_NAME_A));
    name.MaximumLength = static_cast<USHORT>(name.Length + 1);

    ULONG pkg = 0;
    st = LsaLookupAuthenticationPackage(hLsa, &name, &pkg);
    LsaDeregisterLogonProcess(hLsa);
    if (st != STATUS_SUCCESS) return HrFromNtStatus(st);

    *pulPackage = pkg;
    return S_OK;
}

}  // namespace

void SecureClear(std::wstring& s) {
    if (!s.empty()) SecureZeroMemory(&s[0], s.size() * sizeof(wchar_t));
    s.clear();
}

StoredCredential::~StoredCredential() {
    SecureClear(password);
}

HRESULT ReadStoredCredential(StoredCredential& out) {
    LSA_HANDLE hPolicy = nullptr;
    HRESULT hr = OpenLsaPolicy(POLICY_GET_PRIVATE_INFORMATION, &hPolicy);
    if (FAILED(hr)) return hr;

    LSA_UNICODE_STRING key;
    InitUnicodeString(key, kSecretName);
    PLSA_UNICODE_STRING data = nullptr;
    NTSTATUS st = LsaRetrievePrivateData(hPolicy, &key, &data);
    LsaClose(hPolicy);
    if (st != STATUS_SUCCESS) return HrFromNtStatus(st);
    if (!data || !data->Buffer) {
        if (data) LsaFreeMemory(data);
        return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
    }

    std::wstring blob(data->Buffer, data->Length / sizeof(wchar_t));
    SecureZeroMemory(data->Buffer, data->Length);
    LsaFreeMemory(data);

    // Bicim: domain \n kullanici \n parola
    size_t a = blob.find(L'\n');
    size_t b = (a == std::wstring::npos) ? std::wstring::npos : blob.find(L'\n', a + 1);
    if (b == std::wstring::npos) {
        SecureClear(blob);
        return HRESULT_FROM_WIN32(ERROR_INVALID_DATA);
    }

    out.domain = blob.substr(0, a);
    out.user = blob.substr(a + 1, b - a - 1);
    out.password = blob.substr(b + 1);
    SecureClear(blob);
    return S_OK;
}

HRESULT WriteStoredCredential(const std::wstring& domain, const std::wstring& user,
                              const std::wstring& password) {
    if (domain.find(L'\n') != std::wstring::npos || user.find(L'\n') != std::wstring::npos)
        return E_INVALIDARG;

    std::wstring blob = domain + L"\n" + user + L"\n" + password;
    if (blob.size() * sizeof(wchar_t) > 0xFFFE) {
        SecureClear(blob);
        return E_INVALIDARG;
    }

    LSA_HANDLE hPolicy = nullptr;
    HRESULT hr = OpenLsaPolicy(POLICY_CREATE_SECRET, &hPolicy);
    if (SUCCEEDED(hr)) {
        LSA_UNICODE_STRING key;
        InitUnicodeString(key, kSecretName);
        LSA_UNICODE_STRING data;
        data.Buffer = &blob[0];
        data.Length = static_cast<USHORT>(blob.size() * sizeof(wchar_t));
        data.MaximumLength = data.Length;
        NTSTATUS st = LsaStorePrivateData(hPolicy, &key, &data);
        LsaClose(hPolicy);
        hr = (st == STATUS_SUCCESS) ? S_OK : HrFromNtStatus(st);
    }
    SecureClear(blob);
    return hr;
}

HRESULT DeleteStoredCredential() {
    LSA_HANDLE hPolicy = nullptr;
    HRESULT hr = OpenLsaPolicy(POLICY_CREATE_SECRET, &hPolicy);
    if (FAILED(hr)) return hr;

    LSA_UNICODE_STRING key;
    InitUnicodeString(key, kSecretName);
    NTSTATUS st = LsaStorePrivateData(hPolicy, &key, nullptr);  // NULL = sil
    LsaClose(hPolicy);
    return (st == STATUS_SUCCESS) ? S_OK : HrFromNtStatus(st);
}

bool HasStoredCredential() {
    StoredCredential c;
    return SUCCEEDED(ReadStoredCredential(c));
}

HRESULT BuildSerialization(const StoredCredential& cred, CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus,
                           CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs) {
    HRESULT hr;
    const bool isMicrosoftAccount = _wcsicmp(cred.domain.c_str(), L"MicrosoftAccount") == 0;

    if (!isMicrosoftAccount) {
        PWSTR pwzProtected = nullptr;
        hr = ProtectPasswordCopy(cred.password.c_str(), &pwzProtected);
        if (FAILED(hr)) return hr;

        KERB_INTERACTIVE_UNLOCK_LOGON kiul{};
        kiul.Logon.MessageType =
            (cpus == CPUS_UNLOCK_WORKSTATION) ? KerbWorkstationUnlockLogon : KerbInteractiveLogon;
        InitUnicodeString(kiul.Logon.LogonDomainName, cred.domain.c_str());
        InitUnicodeString(kiul.Logon.UserName, cred.user.c_str());
        InitUnicodeString(kiul.Logon.Password, pwzProtected);

        hr = PackKerbUnlockLogon(kiul, &pcpcs->rgbSerialization, &pcpcs->cbSerialization);

        SecureZeroMemory(pwzProtected, wcslen(pwzProtected) * sizeof(wchar_t));
        CoTaskMemFree(pwzProtected);
    } else {
        // Microsoft hesabi: "MicrosoftAccount\e-posta" bicimiyle paketlenir.
        std::wstring qualified = cred.domain + L"\\" + cred.user;
        std::wstring password = cred.password;
        const DWORD flags = CRED_PACK_PROTECTED_CREDENTIALS | CRED_PACK_ID_PROVIDER_CREDENTIALS;

        DWORD cb = 0;
        if (!CredPackAuthenticationBufferW(flags, &qualified[0], &password[0], nullptr, &cb) &&
            GetLastError() == ERROR_INSUFFICIENT_BUFFER) {
            BYTE* rgb = static_cast<BYTE*>(CoTaskMemAlloc(cb));
            if (!rgb) {
                hr = E_OUTOFMEMORY;
            } else if (CredPackAuthenticationBufferW(flags, &qualified[0], &password[0], rgb, &cb)) {
                pcpcs->rgbSerialization = rgb;
                pcpcs->cbSerialization = cb;
                hr = S_OK;
            } else {
                hr = HRESULT_FROM_WIN32(GetLastError());
                CoTaskMemFree(rgb);
            }
        } else {
            hr = HRESULT_FROM_WIN32(GetLastError());
        }
        SecureClear(password);
    }
    if (FAILED(hr)) return hr;

    ULONG authPackage = 0;
    hr = RetrieveNegotiateAuthPackage(&authPackage);
    if (FAILED(hr)) {
        SecureZeroMemory(pcpcs->rgbSerialization, pcpcs->cbSerialization);
        CoTaskMemFree(pcpcs->rgbSerialization);
        pcpcs->rgbSerialization = nullptr;
        pcpcs->cbSerialization = 0;
        return hr;
    }

    pcpcs->ulAuthenticationPackage = authPackage;
    pcpcs->clsidCredentialProvider = CLSID_PhoneUnlockProvider;
    return S_OK;
}

HRESULT FieldDescriptorCoAllocCopy(const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR& src,
                                   CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** ppOut) {
    *ppOut = nullptr;
    auto* p = static_cast<CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR*>(CoTaskMemAlloc(sizeof(src)));
    if (!p) return E_OUTOFMEMORY;

    *p = src;
    p->pszLabel = nullptr;
    if (src.pszLabel) {
        HRESULT hr = SHStrDupW(src.pszLabel, &p->pszLabel);
        if (FAILED(hr)) {
            CoTaskMemFree(p);
            return hr;
        }
    }
    *ppOut = p;
    return S_OK;
}
