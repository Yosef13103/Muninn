// Run in a dedicated unpackaged process on Windows 11. Never starts capture
// or asks for consent. From an x64 developer prompt at the repo root:
// cl /std:c++20 /EHsc tests\Native\WinrtProbeLifetimeTests.cpp ole32.lib runtimeobject.lib
// WinrtProbeLifetimeTests.exe src\Muninn.Capture\bin\MuninnCapture.dll deps\ffmpeg
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <roapi.h>
#include <cstdlib>
#include <filesystem>
#include <iostream>
#include <thread>

namespace {
void Require(bool condition, const char* message)
{
    if (condition) return;
    std::cerr << message << '\n';
    std::exit(1);
}

using Query = int (__cdecl*)(int);

void CheckApartment(Query query, const RO_INIT_TYPE* caller)
{
    APTTYPE before{}, after{};
    APTTYPEQUALIFIER qualifier{};
    Require(CoGetApartmentType(&before, &qualifier) == CO_E_NOTINITIALIZED, "Expected a fresh thread");
    if (caller) {
        Require(SUCCEEDED(RoInitialize(*caller)), "Caller initialization failed");
        Require(SUCCEEDED(CoGetApartmentType(&before, &qualifier)), "Missing caller apartment");
    }

    // A previous thread may have torn down the last apartment. Reusing a
    // cached ApiInformation pointer here can fault even without a GPU.
    constexpr int PackageRequired = 1;
    Require(query(0) == PackageRequired, "Expected PackageRequired from a read-only query");
    if (caller) {
        Require(SUCCEEDED(CoGetApartmentType(&after, &qualifier)) && after == before,
            "Probe destroyed or changed its caller's apartment");
        RoUninitialize();
    }
    Require(CoGetApartmentType(&after, &qualifier) == CO_E_NOTINITIALIZED,
        "Probe leaked an apartment reference");
}
}

int wmain(int argc, wchar_t** argv)
{
    Require(argc == 3, "Expected a capture DLL and FFmpeg directory");
    const auto directory = AddDllDirectory(std::filesystem::absolute(argv[2]).c_str());
    Require(directory != nullptr, "FFmpeg directory unavailable");
    const auto module = LoadLibraryExW(std::filesystem::absolute(argv[1]).c_str(), nullptr,
        LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_USER_DIRS | LOAD_LIBRARY_SEARCH_SYSTEM32);
    Require(module != nullptr, "Capture DLL unavailable");
    const auto query = reinterpret_cast<Query>(GetProcAddress(module, "qc_discord_border_access"));
    Require(query != nullptr, "Border access export missing");

    const RO_INIT_TYPE sta = RO_INIT_SINGLETHREADED, mta = RO_INIT_MULTITHREADED;
    for (int i = 0; i < 4; ++i) {
        std::thread(CheckApartment, query, nullptr).join();
        std::thread(CheckApartment, query, &sta).join();
        std::thread(CheckApartment, query, &mta).join();
    }
    FreeLibrary(module);
    RemoveDllDirectory(directory);
    std::cout << "12 read-only WinRT probes passed on fresh, STA and MTA threads\n";
}
