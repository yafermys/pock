#pragma once

#ifndef UNICODE
#define UNICODE
#endif
#ifndef _UNICODE
#define _UNICODE
#endif

#define WIN32_NO_STATUS
#include <windows.h>
#undef WIN32_NO_STATUS
#include <ntstatus.h>

#define SECURITY_WIN32
#include <security.h>
#include <ntsecapi.h>
#include <wincred.h>
#include <credentialprovider.h>
#include <shlwapi.h>

// Credential Provider CLSID: {6B1A3F2E-9C4D-4E7A-B5F1-2D8C0A9E4F31}
inline const CLSID CLSID_PhoneUnlockProvider =
    {0x6b1a3f2e, 0x9c4d, 0x4e7a, {0xb5, 0xf1, 0x2d, 0x8c, 0x0a, 0x9e, 0x4f, 0x31}};
inline constexpr wchar_t kClsidString[] = L"{6B1A3F2E-9C4D-4E7A-B5F1-2D8C0A9E4F31}";
inline constexpr wchar_t kProviderName[] = L"PhoneUnlockCP";

// Kilit ekranindaki saglayici bu pipe'i dinler. Yalnizca SYSTEM ve yukseltilmis
// Administrators yazabilir (DACL provider.cpp icinde).
inline constexpr wchar_t kPipeName[] = L"\\\\.\\pipe\\PhoneUnlockCP";
inline constexpr char kUnlockMessage[] = "UNLOCK";

// Kimlik bilgisi LSA private data olarak saklanir (yalnizca SYSTEM/Admin okuyabilir).
inline constexpr wchar_t kSecretName[] = L"L$PhoneUnlockCredential";

// Telefondan gelen kilit acma sinyali bu sure icinde kullanilmazsa gecersiz olur.
inline constexpr ULONGLONG kSignalValidityMs = 30000;

// DLL referans sayaci (dll.cpp)
void DllAddRef();
void DllRelease();
extern HINSTANCE g_hinst;

// Kilit acma sinyali (dll.cpp)
void SignalUnlock();
bool IsUnlockPending();
bool ConsumeUnlockSignal();

// Alan tanimlari (provider.cpp)
enum FieldId : DWORD { FI_TITLE = 0, FI_STATUS = 1, FI_COUNT = 2 };
extern const CREDENTIAL_PROVIDER_FIELD_DESCRIPTOR g_fieldDescriptors[FI_COUNT];
