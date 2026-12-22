// Runs as the interactive user. Only the two receipt-bound removal modes elevate.
// Never delegate a caller-provided path to ShellExecute or restart from an elevated token.
constexpr auto CleanupName = L"Muninn.Hrimthur.Cleanup.exe";
constexpr auto RunKey = L"Software\\Microsoft\\Windows\\CurrentVersion\\Run";
constexpr auto RunName = L"Muninn Hrimthur Cleanup";
constexpr auto InstallKey = L"Software\\Muninn\\Install";

static std::wstring UserValue(const wchar_t* key, const wchar_t* name) {
    wchar_t value[2048]{};
    DWORD size = sizeof value;
    check_win32(RegGetValueW(HKEY_CURRENT_USER, key, name, RRF_RT_REG_SZ, nullptr, value, &size));
    return value;
}

static bool AbsentMutex(const wchar_t* name) {
    handle mutex{OpenMutexW(SYNCHRONIZE, FALSE, name)};
    return !mutex && GetLastError() == ERROR_FILE_NOT_FOUND;
}

static bool Orphaned(const fs::path& exe) {
    if (!exe.is_absolute() || exe.filename() != L"Muninn.exe" ||
        GetDriveTypeW(exe.root_path().c_str()) != DRIVE_FIXED ||
        GetFileAttributesW(exe.root_path().c_str()) == INVALID_FILE_ATTRIBUTES ||
        !AbsentMutex(L"Local\\Muninn.Setup") || !AbsentMutex(L"Local\\Muninn.Instance")) return false;
    if (GetFileAttributesW(exe.c_str()) != INVALID_FILE_ATTRIBUTES) return false;
    auto error = GetLastError();
    return error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND;
}

static bool ApprovedRemoval(const fs::path& self, bool orphan) {
    std::wstring args = (orphan ? L"--remove-orphan " : L"--remove-only ") + CurrentSid();
    SHELLEXECUTEINFOW request{sizeof request};
    request.fMask = SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC;
    request.lpVerb = L"runas";
    request.lpFile = self.c_str();
    request.lpParameters = args.c_str();
    request.nShow = SW_SHOWNORMAL;
    if (!ShellExecuteExW(&request)) return false;
    handle child{request.hProcess};
    com_ptr<IProgressDialog> progress;
    if (SUCCEEDED(CoCreateInstance(CLSID_ProgressDialog, nullptr, CLSCTX_INPROC_SERVER,
        IID_PPV_ARGS(progress.put())))) {
        wchar_t line[128]{};
        LoadStringW(GetModuleHandleW(nullptr), 203, line, ARRAYSIZE(line));
        progress->SetTitle(L"Muninn Hrimthur");
        progress->SetLine(1, line, FALSE, nullptr);
        progress->StartProgressDialog(nullptr, nullptr, PROGDLG_MARQUEEPROGRESS | PROGDLG_NOCANCEL |
            PROGDLG_NOTIME | PROGDLG_NOMINIMIZE, nullptr);
    }
    DWORD result{};
    bool removed = child && WaitForSingleObject(child.get(), INFINITE) == WAIT_OBJECT_0 &&
        GetExitCodeProcess(child.get(), &result) && result == 0;
    if (progress) progress->StopProgressDialog();
    return removed;
}

static void CheckAtSignIn(const fs::path& self) {
    wchar_t local[MAX_PATH]{};
    check_hresult(SHGetFolderPathW(nullptr, CSIDL_LOCAL_APPDATA, nullptr, SHGFP_TYPE_CURRENT, local));
    Require(self == fs::path(local) / CleanupName);
    const auto expected = L"\"" + self.wstring() + L"\" --check";
    Require(UserValue(RunKey, RunName) == expected);
    if (!Orphaned(UserValue(InstallKey, L"Executable"))) return;
    auto receipt = RegGetValueW(HKEY_LOCAL_MACHINE, Receipt, Record, RRF_RT_REG_SZ, nullptr, nullptr, nullptr);
    if (receipt != ERROR_FILE_NOT_FOUND) {
        ReadReceipt(CurrentSid());
        Require(ApprovedRemoval(self, true));
    }
    Require(UserValue(RunKey, RunName) == expected);
    check_win32(RegDeleteKeyValueW(HKEY_CURRENT_USER, RunKey, RunName));
    // Windows 11 can unlink an open file with POSIX disposition. Failure leaves
    // an inert file, never a second startup command or a pending elevated task.
    handle file{CreateFileW(self.c_str(), DELETE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, nullptr)};
    FILE_DISPOSITION_INFO_EX info{FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS};
    if (file) SetFileInformationByHandle(file.get(), FileDispositionInfoEx, &info, sizeof info);
}

static void Restart(const fs::path& self, bool remove, DWORD pid) {
    auto exe = AppRoot() / L"Muninn.exe";
    Require(pid && !_wcsicmp(exe.c_str(), UserValue(InstallKey, L"Executable").c_str()));
    handle parent{OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid)};
    if (parent) {
        wchar_t image[32768]{};
        DWORD size = ARRAYSIZE(image);
        check_bool(QueryFullProcessImageNameW(parent.get(), 0, image, &size));
        Require(!_wcsicmp(exe.c_str(), image));
        Require(WaitForSingleObject(parent.get(), 120000) == WAIT_OBJECT_0);
    } else Require(GetLastError() == ERROR_INVALID_PARAMETER);
    if (remove && !ApprovedRemoval(self, false))
        MessageBoxW(nullptr, L"Hrimthur removal could not finish. Retry in Capture & displays.",
            L"Muninn Hrimthur", MB_ICONWARNING);
    Require(!_wcsicmp(exe.c_str(), UserValue(InstallKey, L"Executable").c_str()));
    STARTUPINFOW start{sizeof start};
    PROCESS_INFORMATION process{};
    check_bool(CreateProcessW(exe.c_str(), nullptr, nullptr, nullptr, FALSE, 0, nullptr,
        exe.parent_path().c_str(), &start, &process));
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    try {
        init_apartment(apartment_type::multi_threaded);
        int count{};
        auto args = CommandLineToArgvW(GetCommandLineW(), &count);
        if (!args || count < 2 || count > 3) return 10;
        std::wstring mode(args[1]), value(count == 3 ? args[2] : L"");
        LocalFree(args);
        if (IsUserAnAdmin()) {
            if (count != 3 || value != CurrentSid()) return 10;
            if (mode == L"--remove-orphan") Require(Orphaned(UserValue(InstallKey, L"Executable")));
            else if (mode != L"--remove-only") return 10;
            return Change(true, value);
        }
        wchar_t path[32768]{};
        DWORD size = GetModuleFileNameW(nullptr, path, ARRAYSIZE(path));
        Require(size && size < ARRAYSIZE(path));
        if (mode == L"--check" && count == 2) CheckAtSignIn(path);
        else if (count == 3 && (mode == L"--restart" || mode == L"--remove-restart")) {
            wchar_t* end{};
            auto pid = wcstoul(value.c_str(), &end, 10);
            Require(!*end && pid && pid != ULONG_MAX);
            Restart(path, mode == L"--remove-restart", pid);
        } else return 10;
        return 0;
    } catch (...) { return 10; }
}
