// punlock: PhoneUnlockCP kurulum ve test araci. Yonetici (elevated) olarak calistirilmalidir.
//
//   punlock setup <kullanici> [--no-verify]   Parolayi LSA'ya kaydeder
//   punlock clear                             Kayitli parolayi siler
//   punlock status                            Kurulum durumunu gosterir
//   punlock register <PhoneUnlockCP.dll>      DLL'i System32'ye kopyalar ve kaydeder
//   punlock unregister                        Kaydi ve DLL'i kaldirir
//   punlock trigger [--delay <saniye>]        Kilit ekranina "UNLOCK" sinyali gonderir

#include "helpers.h"

#include <fcntl.h>
#include <io.h>
#include <cstdio>
#include <cwchar>
#include <string>

namespace {

const std::wstring kClsidKey = std::wstring(L"CLSID\\") + kClsidString;
const std::wstring kProviderKey =
    std::wstring(L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Authentication\\Credential Providers\\") +
    kClsidString;

void PrintError(const wchar_t* what, HRESULT hr) {
    wchar_t* msg = nullptr;
    FormatMessageW(FORMAT_MESSAGE_ALLOCATE_BUFFER | FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS,
                   nullptr, static_cast<DWORD>(hr), 0, reinterpret_cast<LPWSTR>(&msg), 0, nullptr);
    fwprintf(stderr, L"HATA: %ls (0x%08lX) %ls\n", what, static_cast<unsigned long>(hr), msg ? msg : L"");
    if (msg) LocalFree(msg);
    if (hr == HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED))
        fwprintf(stderr, L"Komutu yönetici olarak açılmış bir terminalde çalıştırın.\n");
}

std::wstring ReadHidden(const wchar_t* prompt) {
    wprintf(L"%ls", prompt);
    fflush(stdout);
    HANDLE hIn = GetStdHandle(STD_INPUT_HANDLE);
    DWORD mode = 0;
    bool console = GetConsoleMode(hIn, &mode) != FALSE;
    if (console) SetConsoleMode(hIn, mode & ~ENABLE_ECHO_INPUT);

    wchar_t buf[512] = {};
    std::wstring result;
    if (fgetws(buf, 512, stdin)) result = buf;
    SecureZeroMemory(buf, sizeof(buf));

    if (console) SetConsoleMode(hIn, mode);
    wprintf(L"\n");
    while (!result.empty() && (result.back() == L'\n' || result.back() == L'\r')) result.pop_back();
    return result;
}

// "kullanici", "BILGISAYAR\kullanici", ".\kullanici" veya "e-posta@ornek.com"
void ParseUser(const std::wstring& input, std::wstring& domain, std::wstring& user) {
    size_t slash = input.find(L'\\');
    if (slash != std::wstring::npos) {
        domain = input.substr(0, slash);
        user = input.substr(slash + 1);
    } else if (input.find(L'@') != std::wstring::npos) {
        domain = L"MicrosoftAccount";
        user = input;
    } else {
        domain.clear();
        user = input;
    }
    if (domain.empty() || domain == L".") {
        wchar_t name[MAX_COMPUTERNAME_LENGTH + 1] = {};
        DWORD cch = ARRAYSIZE(name);
        GetComputerNameW(name, &cch);
        domain = name;
    }
}

int CmdSetup(int argc, wchar_t** argv) {
    if (argc < 3) {
        fwprintf(stderr, L"Kullanım: punlock setup <kullanıcı> [--no-verify]\n");
        return 1;
    }
    bool verify = !(argc >= 4 && wcscmp(argv[3], L"--no-verify") == 0);

    std::wstring domain, user;
    ParseUser(argv[2], domain, user);
    wprintf(L"Hesap: %ls\\%ls\n", domain.c_str(), user.c_str());

    std::wstring p1 = ReadHidden(L"Windows parolası (PIN değil): ");
    std::wstring p2 = ReadHidden(L"Parola (tekrar): ");
    if (p1 != p2) {
        SecureClear(p1);
        SecureClear(p2);
        fwprintf(stderr, L"HATA: Parolalar eşleşmiyor.\n");
        return 1;
    }
    SecureClear(p2);

    if (verify) {
        HANDLE token = nullptr;
        if (!LogonUserW(user.c_str(), domain.c_str(), p1.c_str(), LOGON32_LOGON_INTERACTIVE,
                        LOGON32_PROVIDER_DEFAULT, &token)) {
            HRESULT hr = HRESULT_FROM_WIN32(GetLastError());
            SecureClear(p1);
            PrintError(L"Parola doğrulanamadı", hr);
            fwprintf(stderr, L"Parolanın doğru olduğundan eminseniz --no-verify ile tekrar deneyin.\n");
            return 1;
        }
        CloseHandle(token);
        wprintf(L"Parola doğrulandı.\n");
    }

    HRESULT hr = WriteStoredCredential(domain, user, p1);
    SecureClear(p1);
    if (FAILED(hr)) {
        PrintError(L"Kimlik bilgisi kaydedilemedi", hr);
        return 1;
    }
    wprintf(L"Kimlik bilgisi LSA'ya kaydedildi.\n");
    return 0;
}

int CmdClear() {
    HRESULT hr = DeleteStoredCredential();
    if (FAILED(hr) && hr != HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND)) {
        PrintError(L"Kimlik bilgisi silinemedi", hr);
        return 1;
    }
    wprintf(L"Kayıtlı kimlik bilgisi silindi.\n");
    return 0;
}

int CmdStatus() {
    StoredCredential c;
    HRESULT hr = ReadStoredCredential(c);
    if (SUCCEEDED(hr))
        wprintf(L"Kimlik bilgisi : %ls\\%ls\n", c.domain.c_str(), c.user.c_str());
    else
        wprintf(L"Kimlik bilgisi : yok (0x%08lX)\n", static_cast<unsigned long>(hr));

    HKEY key = nullptr;
    bool registered = RegOpenKeyExW(HKEY_LOCAL_MACHINE, kProviderKey.c_str(), 0, KEY_READ, &key) == ERROR_SUCCESS;
    if (key) RegCloseKey(key);
    wprintf(L"Sağlayıcı kaydı: %ls\n", registered ? L"var" : L"yok");
    return 0;
}

LSTATUS SetDefaultValue(HKEY root, const std::wstring& path, const std::wstring& value, HKEY* outKey = nullptr) {
    HKEY key = nullptr;
    LSTATUS st = RegCreateKeyExW(root, path.c_str(), 0, nullptr, 0, KEY_WRITE, nullptr, &key, nullptr);
    if (st != ERROR_SUCCESS) return st;
    st = RegSetValueExW(key, nullptr, 0, REG_SZ, reinterpret_cast<const BYTE*>(value.c_str()),
                        static_cast<DWORD>((value.size() + 1) * sizeof(wchar_t)));
    if (outKey && st == ERROR_SUCCESS) *outKey = key; else RegCloseKey(key);
    return st;
}

std::wstring SystemDllPath() {
    wchar_t sys[MAX_PATH] = {};
    GetSystemDirectoryW(sys, MAX_PATH);
    return std::wstring(sys) + L"\\PhoneUnlockCP.dll";
}

int CmdRegister(int argc, wchar_t** argv) {
    if (argc < 3) {
        fwprintf(stderr, L"Kullanım: punlock register <PhoneUnlockCP.dll yolu>\n");
        return 1;
    }
    wchar_t full[MAX_PATH] = {};
    if (!GetFullPathNameW(argv[2], MAX_PATH, full, nullptr) || GetFileAttributesW(full) == INVALID_FILE_ATTRIBUTES) {
        fwprintf(stderr, L"HATA: DLL bulunamadı: %ls\n", argv[2]);
        return 1;
    }

    // LogonUI DLL'i SYSTEM olarak yukler. Kullanicinin yazabildigi bir klasorden yuklenirse
    // yetki yukseltme acigi olusur; bu yuzden DLL System32'ye kopyalanir.
    std::wstring target = SystemDllPath();
    if (!CopyFileW(full, target.c_str(), FALSE)) {
        PrintError(L"DLL System32'ye kopyalanamadı", HRESULT_FROM_WIN32(GetLastError()));
        return 1;
    }

    LSTATUS st = SetDefaultValue(HKEY_CLASSES_ROOT, kClsidKey, kProviderName);
    HKEY inproc = nullptr;
    if (st == ERROR_SUCCESS) st = SetDefaultValue(HKEY_CLASSES_ROOT, kClsidKey + L"\\InprocServer32", target, &inproc);
    if (st == ERROR_SUCCESS) {
        const wchar_t model[] = L"Apartment";
        st = RegSetValueExW(inproc, L"ThreadingModel", 0, REG_SZ, reinterpret_cast<const BYTE*>(model), sizeof(model));
        RegCloseKey(inproc);
    }
    if (st == ERROR_SUCCESS) st = SetDefaultValue(HKEY_LOCAL_MACHINE, kProviderKey, kProviderName);
    if (st != ERROR_SUCCESS) {
        PrintError(L"Kayıt defteri yazılamadı", HRESULT_FROM_WIN32(st));
        return 1;
    }
    wprintf(L"Kaydedildi: %ls\nKilit ekranında görmek için Win+L.\n", target.c_str());
    return 0;
}

int CmdUnregister() {
    RegDeleteTreeW(HKEY_LOCAL_MACHINE, kProviderKey.c_str());
    RegDeleteKeyW(HKEY_LOCAL_MACHINE, kProviderKey.c_str());
    RegDeleteTreeW(HKEY_CLASSES_ROOT, kClsidKey.c_str());
    RegDeleteKeyW(HKEY_CLASSES_ROOT, kClsidKey.c_str());

    std::wstring target = SystemDllPath();
    if (!DeleteFileW(target.c_str()) && GetLastError() != ERROR_FILE_NOT_FOUND) {
        MoveFileExW(target.c_str(), nullptr, MOVEFILE_DELAY_UNTIL_REBOOT);
        wprintf(L"DLL kullanımda; yeniden başlatmada silinecek.\n");
    }
    wprintf(L"Kayıt kaldırıldı.\n");
    return 0;
}

int CmdTrigger(int argc, wchar_t** argv) {
    int delay = 0;
    if (argc >= 4 && wcscmp(argv[2], L"--delay") == 0) delay = _wtoi(argv[3]);
    for (int i = delay; i > 0; --i) {
        wprintf(L"\rSinyal %2d sn sonra gönderilecek (şimdi Win+L ile kilitleyin)...", i);
        fflush(stdout);
        Sleep(1000);
    }
    if (delay) wprintf(L"\n");

    for (int attempt = 0; attempt < 3; ++attempt) {
        HANDLE h = CreateFileW(kPipeName, GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
        if (h == INVALID_HANDLE_VALUE) {
            DWORD err = GetLastError();
            if (err == ERROR_PIPE_BUSY) {
                WaitNamedPipeW(kPipeName, 2000);
                continue;
            }
            if (err == ERROR_FILE_NOT_FOUND)
                fwprintf(stderr, L"HATA: Kilit ekranı açık değil veya sağlayıcı yüklü değil.\n");
            else
                PrintError(L"Pipe açılamadı", HRESULT_FROM_WIN32(err));
            return 1;
        }
        DWORD written = 0;
        BOOL ok = WriteFile(h, kUnlockMessage, sizeof(kUnlockMessage) - 1, &written, nullptr);
        DWORD err = GetLastError();
        CloseHandle(h);
        if (!ok) {
            PrintError(L"Sinyal yazılamadı", HRESULT_FROM_WIN32(err));
            return 1;
        }
        wprintf(L"Kilit açma sinyali gönderildi.\n");
        return 0;
    }
    fwprintf(stderr, L"HATA: Pipe meşgul.\n");
    return 1;
}

void Usage() {
    wprintf(
        L"punlock setup <kullanıcı> [--no-verify]\n"
        L"punlock clear\n"
        L"punlock status\n"
        L"punlock register <PhoneUnlockCP.dll>\n"
        L"punlock unregister\n"
        L"punlock trigger [--delay <saniye>]\n");
}

}  // namespace

int wmain(int argc, wchar_t** argv) {
    _setmode(_fileno(stdout), _O_U16TEXT);
    _setmode(_fileno(stderr), _O_U16TEXT);
    _setmode(_fileno(stdin), _O_U16TEXT);

    if (argc < 2) {
        Usage();
        return 1;
    }
    std::wstring cmd = argv[1];
    if (cmd == L"setup") return CmdSetup(argc, argv);
    if (cmd == L"clear") return CmdClear();
    if (cmd == L"status") return CmdStatus();
    if (cmd == L"register") return CmdRegister(argc, argv);
    if (cmd == L"unregister") return CmdUnregister();
    if (cmd == L"trigger") return CmdTrigger(argc, argv);
    Usage();
    return 1;
}
