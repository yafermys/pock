#pragma once

#include "common.h"
#include <string>

struct StoredCredential {
    std::wstring domain;   // Yerel hesap: bilgisayar adi. Microsoft hesabi: "MicrosoftAccount"
    std::wstring user;
    std::wstring password;

    StoredCredential() = default;
    StoredCredential(const StoredCredential&) = delete;
    StoredCredential& operator=(const StoredCredential&) = delete;
    ~StoredCredential();
};

void SecureClear(std::wstring& s);

HRESULT ReadStoredCredential(StoredCredential& out);
HRESULT WriteStoredCredential(const std::wstring& domain, const std::wstring& user,
                              const std::wstring& password);
HRESULT DeleteStoredCredential();
bool HasStoredCredential();

HRESULT BuildSerialization(const StoredCredential& cred, CREDENTIAL_PROVIDER_USAGE_SCENARIO cpus,
                           CREDENTIAL_PROVIDER_CREDENTIAL_SERIALIZATION* pcpcs);

HRESULT FieldDescriptorCoAllocCopy(const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR& src,
                                   CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR** ppOut);
