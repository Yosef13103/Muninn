// Offline, fixed-purpose helper. Never load the user's app or accept a package,
// certificate, command line to execute, or installation directory from the caller.
#include <windows.h>
#include <wincrypt.h>
#include <sddl.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Management.Deployment.h>
#include <winrt/Windows.ApplicationModel.h>
#include <filesystem>
#include <string>
#include <vector>

namespace fs = std::filesystem;
using namespace winrt;
using namespace Windows::Management::Deployment;
using Windows::Foundation::Uri;

constexpr auto Family = L"Muninn.Hrimthur_s8rrd2c4jkh72";
constexpr auto FullName = L"Muninn.Hrimthur_0.4.0.1_x64__s8rrd2c4jkh72";
constexpr auto Receipt = L"SOFTWARE\\Muninn\\Hrimthur";
constexpr auto Record = L"OwnerAndHash";

static void Require(bool ok) { if (!ok) throw hresult_error(E_FAIL); }

static std::wstring CurrentSid() {
    HANDLE token{};
    check_bool(OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token));
    handle close{token};
    DWORD bytes{};
    GetTokenInformation(token, TokenUser, nullptr, 0, &bytes);
    std::vector<BYTE> data(bytes);
    check_bool(GetTokenInformation(token, TokenUser, data.data(), bytes, &bytes));
    LPWSTR text{};
    check_bool(ConvertSidToStringSidW(reinterpret_cast<TOKEN_USER*>(data.data())->User.Sid, &text));
    std::wstring sid(text);
    LocalFree(text);
    return sid;
}

static fs::path AppRoot() {
    wchar_t path[32768]{};
    DWORD size = GetModuleFileNameW(nullptr, path, ARRAYSIZE(path));
    Require(size && size < ARRAYSIZE(path));
    auto dir = fs::path(path).parent_path();
    Require(dir.filename() == L"Hrimthur");
    for (auto p = dir; p.has_relative_path(); p = p.parent_path()) {
        Require(!(GetFileAttributesW(p.c_str()) & FILE_ATTRIBUTE_REPARSE_POINT));
    }
    auto root = dir.parent_path();
    Require(GetDriveTypeW(root.root_path().c_str()) == DRIVE_FIXED);
    DWORD attributes = GetFileAttributesW((root / L"Muninn.exe").c_str());
    Require(!(attributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)));
    return root;
}

static Uri FileUri(const fs::path& file) {
    wchar_t url[32768]{};
    DWORD length = ARRAYSIZE(url);
    check_hresult(UrlCreateFromPathW(file.c_str(), url, &length, 0));
    return Uri(url);
}

static CRYPT_DATA_BLOB Resource(int id) {
    HRSRC entry = FindResourceW(nullptr, MAKEINTRESOURCEW(id), RT_RCDATA);
    Require(entry != nullptr);
    CRYPT_DATA_BLOB data{SizeofResource(nullptr, entry),
        static_cast<BYTE*>(LockResource(LoadResource(nullptr, entry)))};
    Require(data.cbData && data.pbData);
    return data;
}

struct PackageFile {
    fs::path path;
    void Create() {
        wchar_t base[MAX_PATH]{}, guid[40]{};
        check_hresult(SHGetFolderPathW(nullptr, CSIDL_PROGRAM_FILES, nullptr, SHGFP_TYPE_CURRENT, base));
        GUID id{};
        check_hresult(CoCreateGuid(&id));
        Require(StringFromGUID2(id, guid, ARRAYSIZE(guid)) != 0);
        auto dest = fs::path(base) / (std::wstring(L"Muninn-Hrimthur-") + guid + L".msix");
        auto data = Resource(101);
        handle file{CreateFileW(dest.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr)};
        Require(bool(file));
        path = dest;
        DWORD written{};
        check_bool(WriteFile(file.get(), data.pbData, data.cbData, &written, nullptr));
        Require(written == data.cbData);
    }
    ~PackageFile() { if (!path.empty()) DeleteFileW(path.c_str()); }
};

struct Cert {
    PCCERT_CONTEXT value{};
    ~Cert() { if (value) CertFreeCertificateContext(value); }
    std::wstring Hash() const {
        BYTE digest[32];
        DWORD size = sizeof digest;
        check_bool(CertGetCertificateContextProperty(value, CERT_SHA256_HASH_PROP_ID, digest, &size));
        Require(size == sizeof digest);
        std::wstring result;
        constexpr auto hex = L"0123456789ABCDEF";
        for (auto b : digest) { result += hex[b >> 4]; result += hex[b & 15]; }
        return result;
    }
};

struct People {
    HCERTSTORE store = CertOpenStore(CERT_STORE_PROV_SYSTEM_W, 0, 0,
        CERT_SYSTEM_STORE_LOCAL_MACHINE | CERT_STORE_OPEN_EXISTING_FLAG, L"TrustedPeople");
    People() { Require(store != nullptr); }
    ~People() { CertCloseStore(store, 0); }
    PCCERT_CONTEXT Find(const std::wstring& hash) const {
        Require(hash.size() == 64 && hash.find_first_not_of(L"0123456789ABCDEF") == std::wstring::npos);
        Cert current;
        while ((current.value = CertEnumCertificatesInStore(store, current.value)) != nullptr) {
            if (current.Hash() == hash) return CertDuplicateCertificateContext(current.value);
        }
        Require(GetLastError() == CRYPT_E_NOT_FOUND);
        return nullptr;
    }
};

static std::wstring ReadReceipt(const std::wstring& sid) {
    wchar_t data[256]{};
    DWORD size = sizeof data;
    Require(RegGetValueW(HKEY_LOCAL_MACHINE, Receipt, Record, RRF_RT_REG_SZ, nullptr, data, &size) == ERROR_SUCCESS);
    std::wstring record(data);
    Require(record.find(sid + L"/") == 0);
    auto hash = record.substr(sid.size() + 1);
    Require(hash.size() == 64 && hash.find_first_not_of(L"0123456789ABCDEF") == std::wstring::npos);
    return hash;
}

static void SaveReceipt(const std::wstring& sid, const std::wstring& hash) {
    HKEY key{};
    Require(RegCreateKeyExW(HKEY_LOCAL_MACHINE, Receipt, 0, nullptr, 0, KEY_QUERY_VALUE | KEY_SET_VALUE,
        nullptr, &key, nullptr) == ERROR_SUCCESS);
    auto value = sid + L"/" + hash;
    LSTATUS result = RegQueryValueExW(key, Record, nullptr, nullptr, nullptr, nullptr);
    bool saved = result == ERROR_FILE_NOT_FOUND &&
        RegSetValueExW(key, Record, 0, REG_SZ, reinterpret_cast<const BYTE*>(value.c_str()),
            static_cast<DWORD>((value.size() + 1) * sizeof(wchar_t))) == ERROR_SUCCESS;
    RegCloseKey(key);
    Require(saved);
}

static void RemoveTrust(const PackageManager& manager, const std::wstring& sid, const std::wstring& hash) {
    Require(ReadReceipt(sid) == hash && !manager.FindPackages(Family).First().HasCurrent());
    People people;
    Cert leaf{people.Find(hash)};
    if (leaf.value) {
        DWORD size{};
        Require(!CertGetCertificateContextProperty(leaf.value, CERT_KEY_PROV_INFO_PROP_ID, nullptr, &size)
            && GetLastError() == CRYPT_E_NOT_FOUND);
        check_bool(CertDeleteCertificateFromStore(CertDuplicateCertificateContext(leaf.value)));
        Cert remaining{people.Find(hash)};
        Require(!remaining.value);
    }
    Require(RegDeleteKeyValueW(HKEY_LOCAL_MACHINE, Receipt, Record) == ERROR_SUCCESS);
}

static int Change(bool remove, const std::wstring& sid) {
    int stage = 10;
    try {
        Require(sid == CurrentSid());
        handle mutex{CreateMutexW(nullptr, FALSE, L"Global\\Muninn.Hrimthur.Change")};
        Require(bool(mutex) && GetLastError() != ERROR_ALREADY_EXISTS);
        PackageManager manager;
        if (remove) {
            // Uninstall still needs to work after Muninn.exe has been deleted.
            // Removal uses only the machine receipt and fixed package identity.
            auto hash = ReadReceipt(sid);
            if (manager.FindPackageForUser(L"", FullName))
                check_hresult(manager.RemovePackageAsync(FullName).get().ExtendedErrorCode());
            RemoveTrust(manager, sid, hash);
            return 0;
        }
        auto root = AppRoot();
        if (manager.FindPackages(Family).First().HasCurrent()) return 4;
        stage = 11;
        PackageFile package;
        package.Create();
        AddPackageOptions options;
        options.ExternalLocationUri(FileUri(root));
        auto uri = FileUri(package.path);
        stage = 12;
        auto data = Resource(102);
        Cert leaf{CertCreateCertificateContext(X509_ASN_ENCODING, data.pbData, data.cbData)};
        Require(leaf.value && CertVerifyTimeValidity(nullptr, leaf.value->pCertInfo) == 0);
        auto hash = leaf.Hash();
        stage = 15;
        People people;
        Cert existing{people.Find(hash)};
        if (existing.value) return 13;
        stage = 14;
        SaveReceipt(sid, hash);
        bool added = false;
        try {
            stage = 15;
            check_bool(CertAddCertificateContextToStore(people.store, leaf.value, CERT_STORE_ADD_NEW, nullptr));
            added = true;
            stage = 16;
            check_hresult(manager.AddPackageByUriAsync(uri, options).get().ExtendedErrorCode());
            stage = 17;
            Require(bool(manager.FindPackageForUser(L"", FullName)));
        } catch (...) {
            int failure = stage;
            stage = 18;
            if (added) RemoveTrust(manager, sid, hash);
            else Require(RegDeleteKeyValueW(HKEY_LOCAL_MACHINE, Receipt, Record) == ERROR_SUCCESS);
            return failure;
        }
        stage = 19;
        check_bool(DeleteFileW(package.path.c_str()));
        package.path.clear();
        return 0;
    } catch (...) { return stage; }
}

#ifdef HRIMTHUR_CLEANUP
#include "Cleanup.h"
#else
int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int) {
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    try {
        init_apartment(apartment_type::multi_threaded);
        int count{};
        LPWSTR* args = CommandLineToArgvW(GetCommandLineW(), &count);
        if (!args || count != 4) return 10;
        bool remove = !wcscmp(args[1], L"--remove");
        if (!remove && wcscmp(args[1], L"--install")) return 10;
        std::wstring sid(args[2]);
        wchar_t* end{};
        DWORD pid = wcstoul(args[3], &end, 10);
        if (*end || (pid && !remove)) return 10;
        LocalFree(args);
        if (pid) {
            handle caller{OpenProcess(SYNCHRONIZE, FALSE, pid)};
            if (!caller && GetLastError() != ERROR_INVALID_PARAMETER) return 10;
            if (caller && WaitForSingleObject(caller.get(), 120000) != WAIT_OBJECT_0) return 10;
        }
        int result = Change(remove, sid);
        if (pid) {
            wchar_t text[256]{};
            LoadStringW(instance, result ? 202 : 201, text, ARRAYSIZE(text));
            MessageBoxW(nullptr, text, L"Muninn Hrimthur", MB_OK | (result ? MB_ICONWARNING : MB_ICONINFORMATION));
        }
        return result;
    } catch (...) { return 10; }
}
#endif
