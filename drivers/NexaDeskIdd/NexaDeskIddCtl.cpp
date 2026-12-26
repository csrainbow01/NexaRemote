// Standalone CLI installer and controller for the NexaDesk Virtual Display Adapter
// (UMDF2 + IddCx).
#define NOMINMAX
#include <windows.h>
#include <cfgmgr32.h>
#include <initguid.h>
#include <newdev.h>
#include <setupapi.h>
#include <wincrypt.h>
#include <winioctl.h>

#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <cwchar>
#include <string>
#include <vector>

#include "NexaDeskIddIoctl.h"

#pragma comment(lib, "cfgmgr32.lib")
#pragma comment(lib, "setupapi.lib")
#pragma comment(lib, "newdev.lib")
#pragma comment(lib, "crypt32.lib")

namespace {

// Display device class GUID: {4d36e968-e325-11ce-bfc1-08002be10318}
static const GUID kDisplayClassGuid = {
    0x4d36e968, 0xe325, 0x11ce,
    { 0xbf, 0xc1, 0x08, 0x00, 0x2b, 0xe1, 0x03, 0x18 }
};

HANDLE g_StopEvent = nullptr;
FILE* g_InstallLog = nullptr;

BOOL WINAPI ConsoleCtrlHandler(DWORD ctrlType) {
    switch (ctrlType) {
    case CTRL_C_EVENT:
    case CTRL_BREAK_EVENT:
    case CTRL_CLOSE_EVENT:
    case CTRL_LOGOFF_EVENT:
    case CTRL_SHUTDOWN_EVENT:
        if (g_StopEvent) {
            SetEvent(g_StopEvent);
        }
        return TRUE;
    default:
        return FALSE;
    }
}

void PrintUsage() {
    std::fprintf(
        stderr,
        "Usage:\n"
        "  NexaDeskIddCtl install [path\\to\\NexaDeskIdd.inf]\n"
        "  NexaDeskIddCtl uninstall\n"
        "  NexaDeskIddCtl status\n"
        "  NexaDeskIddCtl set <width> <height> [refresh_hz] [--replug]\n"
        "  NexaDeskIddCtl hold <width> <height> [refresh_hz] [--replug]\n"
        "  NexaDeskIddCtl unplug\n");
}

bool FindDeviceInterface(std::wstring& outPath) {
    ULONG len = 0;
    CONFIGRET cr = CM_Get_Device_Interface_List_SizeW(
        &len,
        const_cast<LPGUID>(&GUID_DEVINTERFACE_NEXADESK_IDD),
        nullptr,
        CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
    if (cr != CR_SUCCESS || len <= 1) return false;

    std::vector<wchar_t> buf(len, L'\0');
    cr = CM_Get_Device_Interface_ListW(
        const_cast<LPGUID>(&GUID_DEVINTERFACE_NEXADESK_IDD),
        nullptr,
        buf.data(),
        len,
        CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
    if (cr != CR_SUCCESS || buf[0] == L'\0') return false;

    outPath.assign(buf.data());
    return true;
}

void PrintStatus(const NEXADESK_IDD_STATUS& st) {
    std::printf(
        "version=%u plugged=%u mode=%ux%u@%uHz connector=%u luid=%08x:%08x\n",
        st.version, st.plugged, st.width, st.height, st.refresh_hz,
        st.connector_index, static_cast<unsigned int>(st.adapter_luid_high), st.adapter_luid_low);
    std::fflush(stdout);
}

std::wstring DefaultInfPath() {
    wchar_t exePath[MAX_PATH] = {};
    DWORD n = GetModuleFileNameW(nullptr, exePath, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) {
        return L"NexaDeskIdd.inf";
    }
    std::wstring dir(exePath, n);
    size_t slash = dir.find_last_of(L"\\/");
    if (slash != std::wstring::npos) {
        dir.resize(slash + 1);
    } else {
        dir.clear();
    }
    return dir + L"NexaDeskIdd.inf";
}

bool ResolveFullPath(const std::wstring& input, std::wstring& outFull) {
    wchar_t buf[32768] = {};
    DWORD n = GetFullPathNameW(input.c_str(), static_cast<DWORD>(std::size(buf)), buf, nullptr);
    if (n == 0 || n >= std::size(buf)) return false;
    outFull.assign(buf, n);
    return GetFileAttributesW(outFull.c_str()) != INVALID_FILE_ATTRIBUTES;
}

std::wstring DirectoryOf(const std::wstring& path) {
    size_t slash = path.find_last_of(L"\\/");
    if (slash == std::wstring::npos) return std::wstring();
    return path.substr(0, slash + 1);
}

bool FileExists(const std::wstring& path) {
    DWORD attributes = GetFileAttributesW(path.c_str());
    return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY) == 0;
}

std::wstring GetInstallLogPath() {
    wchar_t programData[MAX_PATH] = {};
    DWORD length = GetEnvironmentVariableW(L"ProgramData", programData, MAX_PATH);
    std::wstring directory = (length > 0 && length < MAX_PATH)
        ? std::wstring(programData, length)
        : L"C:\\ProgramData";
    if (!directory.empty() && directory.back() != L'\\') {
        directory.push_back(L'\\');
    }
    directory += L"NexaDesk";
    CreateDirectoryW(directory.c_str(), nullptr);
    return directory + L"\\virtual-display-install.log";
}

void OpenInstallLog() {
    if (g_InstallLog) {
        fclose(g_InstallLog);
        g_InstallLog = nullptr;
    }
    std::wstring logPath = GetInstallLogPath();
    if (_wfopen_s(&g_InstallLog, logPath.c_str(), L"w, ccs=UTF-8") != 0) {
        g_InstallLog = nullptr;
    }
}

void CloseInstallLog() {
    if (g_InstallLog) {
        fclose(g_InstallLog);
        g_InstallLog = nullptr;
    }
}

void InstallLog(const wchar_t* format, ...) {
    if (!g_InstallLog) return;
    va_list args;
    va_start(args, format);
    vfwprintf(g_InstallLog, format, args);
    va_end(args);
    fwprintf(g_InstallLog, L"\n");
    fflush(g_InstallLog);
}

bool IsSecureBootEnabled() {
    DWORD enabled = 0;
    DWORD size = sizeof(enabled);
    return RegGetValueW(
               HKEY_LOCAL_MACHINE,
               L"SYSTEM\\CurrentControlSet\\Control\\SecureBoot\\State",
               L"UEFISecureBootEnabled",
               RRF_RT_REG_DWORD,
               nullptr,
               &enabled,
               &size) == ERROR_SUCCESS &&
           enabled != 0;
}

bool IsTestSigningEnabled() {
    wchar_t options[1024] = {};
    DWORD size = sizeof(options);
    if (RegGetValueW(
            HKEY_LOCAL_MACHINE,
            L"SYSTEM\\CurrentControlSet\\Control",
            L"SystemStartOptions",
            RRF_RT_REG_SZ | RRF_RT_REG_EXPAND_SZ,
            nullptr,
            options,
            &size) != ERROR_SUCCESS) {
        return false;
    }
    return wcsstr(options, L"TESTSIGNING") != nullptr || wcsstr(options, L"testsigning") != nullptr;
}

bool ReadFileBytes(const std::wstring& path, std::vector<BYTE>& data, DWORD& error) {
    HANDLE file = CreateFileW(
        path.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (file == INVALID_HANDLE_VALUE) {
        error = GetLastError();
        return false;
    }

    LARGE_INTEGER size = {};
    if (!GetFileSizeEx(file, &size) || size.QuadPart <= 0 || size.QuadPart > 1024 * 1024) {
        error = ERROR_INVALID_DATA;
        CloseHandle(file);
        return false;
    }

    data.resize(static_cast<size_t>(size.QuadPart));
    DWORD total = 0;
    while (total < data.size()) {
        DWORD read = 0;
        if (!ReadFile(file, data.data() + total, static_cast<DWORD>(data.size() - total), &read, nullptr) || read == 0) {
            error = GetLastError();
            CloseHandle(file);
            return false;
        }
        total += read;
    }
    CloseHandle(file);
    error = 0;
    return true;
}

bool AddCertificateToStore(const std::wstring& certPath, const wchar_t* storeName, DWORD& error) {
    std::vector<BYTE> data;
    if (!ReadFileBytes(certPath, data, error)) {
        return false;
    }
    HCERTSTORE store = CertOpenStore(
        CERT_STORE_PROV_SYSTEM_W,
        0,
        0,
        CERT_SYSTEM_STORE_LOCAL_MACHINE,
        storeName);
    if (!store) {
        error = GetLastError();
        return false;
    }
    BOOL added = CertAddEncodedCertificateToStore(
        store,
        X509_ASN_ENCODING | PKCS_7_ASN_ENCODING,
        data.data(),
        static_cast<DWORD>(data.size()),
        CERT_STORE_ADD_REPLACE_EXISTING,
        nullptr);
    error = added ? 0 : GetLastError();
    CertCloseStore(store, 0);
    return added != FALSE;
}

void RemoveCertificateFromStore(const std::wstring& certPath, const wchar_t* storeName) {
    std::vector<BYTE> data;
    DWORD error = 0;
    if (!ReadFileBytes(certPath, data, error)) {
        return;
    }
    PCCERT_CONTEXT cert = CertCreateCertificateContext(
        X509_ASN_ENCODING | PKCS_7_ASN_ENCODING,
        data.data(),
        static_cast<DWORD>(data.size()));
    if (!cert) {
        return;
    }
    HCERTSTORE store = CertOpenStore(
        CERT_STORE_PROV_SYSTEM_W,
        0,
        0,
        CERT_SYSTEM_STORE_LOCAL_MACHINE,
        storeName);
    if (store) {
        for (;;) {
            PCCERT_CONTEXT found = CertFindCertificateInStore(
                store,
                X509_ASN_ENCODING | PKCS_7_ASN_ENCODING,
                0,
                CERT_FIND_EXISTING,
                cert,
                nullptr);
            if (!found) {
                break;
            }
            CertDeleteCertificateFromStore(found);
        }
        CertCloseStore(store, 0);
    }
    CertFreeCertificateContext(cert);
}

bool WaitForDeviceInterface(int attempts, DWORD delayMs) {
    std::wstring path;
    for (int i = 0; i < attempts; ++i) {
        if (FindDeviceInterface(path)) {
            return true;
        }
        Sleep(delayMs);
    }
    return FindDeviceInterface(path);
}

DWORD RunPnpUtilAddDriver(const std::wstring& fullInfPath) {
    wchar_t sysDir[MAX_PATH] = {};
    UINT sysLen = GetSystemDirectoryW(sysDir, MAX_PATH);
    std::wstring pnputil = (sysLen > 0 && sysLen < MAX_PATH)
        ? (std::wstring(sysDir, sysLen) + L"\\pnputil.exe")
        : L"pnputil.exe";

    std::wstring cmdLine = L"\"" + pnputil + L"\" /add-driver \"" + fullInfPath + L"\" /install";
    std::vector<wchar_t> mutableCmd(cmdLine.begin(), cmdLine.end());
    mutableCmd.push_back(L'\0');

    STARTUPINFOW si = {};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi = {};

    if (!CreateProcessW(pnputil.c_str(), mutableCmd.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi)) {
        return GetLastError();
    }
    WaitForSingleObject(pi.hProcess, INFINITE);
    DWORD exitCode = 1;
    GetExitCodeProcess(pi.hProcess, &exitCode);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return exitCode;
}

bool HasNexaDeskHardwareId(HDEVINFO devInfoSet, SP_DEVINFO_DATA& devInfoData) {
    DWORD dataType = 0;
    DWORD requiredBytes = 0;
    SetupDiGetDeviceRegistryPropertyW(
        devInfoSet, &devInfoData, SPDRP_HARDWAREID, &dataType, nullptr, 0, &requiredBytes);
    if (requiredBytes < sizeof(wchar_t)) return false;

    std::vector<wchar_t> buf((requiredBytes / sizeof(wchar_t)) + 2, L'\0');
    if (!SetupDiGetDeviceRegistryPropertyW(
            devInfoSet,
            &devInfoData,
            SPDRP_HARDWAREID,
            &dataType,
            reinterpret_cast<PBYTE>(buf.data()),
            static_cast<DWORD>(buf.size() * sizeof(wchar_t)),
            nullptr)) {
        return false;
    }

    const wchar_t* p = buf.data();
    while (*p != L'\0') {
        if (_wcsicmp(p, NEXADESK_IDD_HWID_ROOT) == 0 || _wcsicmp(p, NEXADESK_IDD_HWID_SW) == 0) {
            return true;
        }
        p += std::wcslen(p) + 1;
    }
    return false;
}

bool HasExistingRootNode() {
    HDEVINFO devInfoSet = SetupDiGetClassDevsW(nullptr, L"ROOT", nullptr, DIGCF_ALLCLASSES);
    if (devInfoSet == INVALID_HANDLE_VALUE) return false;

    bool found = false;
    SP_DEVINFO_DATA devInfoData = {};
    devInfoData.cbSize = sizeof(devInfoData);
    for (DWORD i = 0; SetupDiEnumDeviceInfo(devInfoSet, i, &devInfoData); ++i) {
        if (HasNexaDeskHardwareId(devInfoSet, devInfoData)) {
            found = true;
            break;
        }
    }
    SetupDiDestroyDeviceInfoList(devInfoSet);
    return found;
}

int CmdInstall(const std::wstring& infArg) {
    std::wstring fullInfPath;
    if (!ResolveFullPath(infArg, fullInfPath)) {
        std::fwprintf(stderr, L"INF file not found: %ls\n", infArg.c_str());
        return 1;
    }

    OpenInstallLog();
    InstallLog(L"NexaDesk Virtual Display Adapter install");
    InstallLog(L"INF: %ls", fullInfPath.c_str());
    const bool secureBoot = IsSecureBootEnabled();
    const bool testSigning = IsTestSigningEnabled();
    InstallLog(
        L"SecureBoot=%ls TestSigning=%ls",
        secureBoot ? L"on" : L"off",
        testSigning ? L"on" : L"off");

    const std::wstring certPath = DirectoryOf(fullInfPath) + L"NexaDeskIddTest.cer";
    if (FileExists(certPath)) {
        InstallLog(L"Trusting bundled test certificate: %ls", certPath.c_str());
        DWORD certErr = 0;
        if (!AddCertificateToStore(certPath, L"Root", certErr)) {
            InstallLog(L"ERROR: failed to trust test certificate in LocalMachine Root (error %lu).", certErr);
            std::fprintf(
                stderr,
                "Failed to trust the NexaDesk test certificate in LocalMachine Root (error %lu). Run as Administrator.\n",
                certErr);
            CloseInstallLog();
            return 1;
        }
        if (!AddCertificateToStore(certPath, L"TrustedPublisher", certErr)) {
            InstallLog(L"ERROR: failed to trust test certificate in LocalMachine TrustedPublisher (error %lu).", certErr);
            std::fprintf(
                stderr,
                "Failed to trust the NexaDesk test certificate in LocalMachine TrustedPublisher (error %lu). Run as Administrator.\n",
                certErr);
            CloseInstallLog();
            return 1;
        }
        InstallLog(L"Test certificate trusted in LocalMachine Root and TrustedPublisher.");
    } else {
        InstallLog(L"No bundled test certificate found; assuming a production-signed driver package.");
    }

    DWORD pnpRc = RunPnpUtilAddDriver(fullInfPath);
    InstallLog(L"pnputil /add-driver /install exit code: %lu (0x%08lX)", pnpRc, pnpRc);
    if (pnpRc != 0 && pnpRc != ERROR_SUCCESS_REBOOT_REQUIRED && pnpRc != ERROR_NO_MORE_ITEMS) {
        InstallLog(L"ERROR: pnputil /add-driver failed.");
        std::fprintf(stderr, "pnputil /add-driver failed (exit %lu). Run as Administrator.\n", pnpRc);
        if (secureBoot) {
            std::fprintf(
                stderr,
                "Secure Boot is enabled; a test-signed display driver cannot load unless Secure Boot is disabled or the driver is Microsoft-signed.\n");
        }
        CloseInstallLog();
        return 1;
    }

    std::wstring existingPath;
    const bool hasInterface = FindDeviceInterface(existingPath);
    if (hasInterface || HasExistingRootNode()) {
        BOOL rebootRequired = FALSE;
        if (!UpdateDriverForPlugAndPlayDevicesW(
                nullptr,
                NEXADESK_IDD_HWID_ROOT,
                fullInfPath.c_str(),
                INSTALLFLAG_FORCE | INSTALLFLAG_NONINTERACTIVE,
                &rebootRequired)) {
            DWORD err = GetLastError();
            InstallLog(L"ERROR: failed to update existing driver (error %lu).", err);
            std::fprintf(
                stderr,
                "Failed to update the existing NexaDesk Virtual Display Adapter driver (error %lu).\n",
                err);
            CloseInstallLog();
            return 1;
        }
        const bool active = hasInterface || WaitForDeviceInterface(30, 100);
        InstallLog(
            L"Existing adapter driver updated; rebootRequired=%ls interfaceActive=%ls",
            rebootRequired ? L"yes" : L"no",
            active ? L"yes" : L"no");
        if (!active && !rebootRequired) {
            InstallLog(L"ERROR: adapter interface did not become active after driver update.");
            std::fprintf(
                stderr,
                "The NexaDesk Virtual Display Adapter interface did not become active. Verify the driver signature and see the install log.\n");
            if (secureBoot) {
                std::fprintf(
                    stderr,
                    "Secure Boot is enabled; a test-signed display driver cannot load unless Secure Boot is disabled or the driver is Microsoft-signed.\n");
            }
            CloseInstallLog();
            return 1;
        }
        if (hasInterface) {
            std::printf(
                "NexaDesk Virtual Display Adapter already present and driver updated%s.\n",
                rebootRequired ? " (reboot required)" : "");
        } else if (active) {
            std::printf("NexaDesk Virtual Display Adapter device already present and driver updated.\n");
        } else {
            std::printf("NexaDesk Virtual Display Adapter device already present and driver updated (reboot required).\n");
        }
        CloseInstallLog();
        return 0;
    }

    HDEVINFO devInfoSet = SetupDiCreateDeviceInfoList(&kDisplayClassGuid, nullptr);
    if (devInfoSet == INVALID_HANDLE_VALUE) {
        DWORD err = GetLastError();
        InstallLog(L"ERROR: SetupDiCreateDeviceInfoList failed: %lu", err);
        std::fprintf(stderr, "SetupDiCreateDeviceInfoList failed: %lu\n", err);
        CloseInstallLog();
        return 1;
    }

    SP_DEVINFO_DATA devInfoData = {};
    devInfoData.cbSize = sizeof(devInfoData);
    if (!SetupDiCreateDeviceInfoW(
            devInfoSet,
            L"Display",
            &kDisplayClassGuid,
            L"NexaDesk Virtual Display Adapter",
            nullptr,
            DICD_GENERATE_ID,
            &devInfoData)) {
        DWORD err = GetLastError();
        SetupDiDestroyDeviceInfoList(devInfoSet);
        InstallLog(L"ERROR: SetupDiCreateDeviceInfoW failed: %lu", err);
        std::fprintf(stderr, "SetupDiCreateDeviceInfoW failed: %lu\n", err);
        CloseInstallLog();
        return 1;
    }

    // Double-null-terminated REG_MULTI_SZ hardware ID list.
    const wchar_t hwidList[] = L"Root\\NexaDeskIdd\0";
    if (!SetupDiSetDeviceRegistryPropertyW(
            devInfoSet,
            &devInfoData,
            SPDRP_HARDWAREID,
            reinterpret_cast<const BYTE*>(hwidList),
            static_cast<DWORD>(sizeof(hwidList)))) {
        DWORD err = GetLastError();
        SetupDiDestroyDeviceInfoList(devInfoSet);
        InstallLog(L"ERROR: SetupDiSetDeviceRegistryPropertyW failed: %lu", err);
        std::fprintf(stderr, "SetupDiSetDeviceRegistryPropertyW failed: %lu\n", err);
        CloseInstallLog();
        return 1;
    }

    if (!SetupDiCallClassInstaller(DIF_REGISTERDEVICE, devInfoSet, &devInfoData)) {
        DWORD err = GetLastError();
        SetupDiDestroyDeviceInfoList(devInfoSet);
        InstallLog(L"ERROR: SetupDiCallClassInstaller(DIF_REGISTERDEVICE) failed: %lu", err);
        std::fprintf(stderr, "SetupDiCallClassInstaller(DIF_REGISTERDEVICE) failed: %lu\n", err);
        CloseInstallLog();
        return 1;
    }

    BOOL rebootRequired = FALSE;
    BOOL updated = UpdateDriverForPlugAndPlayDevicesW(
        nullptr,
        NEXADESK_IDD_HWID_ROOT,
        fullInfPath.c_str(),
        INSTALLFLAG_FORCE | INSTALLFLAG_NONINTERACTIVE,
        &rebootRequired);
    DWORD updateErr = updated ? 0 : GetLastError();

    if (!updated) {
        // Roll back the orphaned root node if binding failed.
        SetupDiCallClassInstaller(DIF_REMOVE, devInfoSet, &devInfoData);
        SetupDiDestroyDeviceInfoList(devInfoSet);
        InstallLog(L"ERROR: UpdateDriverForPlugAndPlayDevicesW failed: %lu", updateErr);
        std::fprintf(stderr, "UpdateDriverForPlugAndPlayDevicesW failed: %lu\n", updateErr);
        if (secureBoot) {
            std::fprintf(
                stderr,
                "Secure Boot is enabled; a test-signed display driver cannot load unless Secure Boot is disabled or the driver is Microsoft-signed.\n");
        }
        CloseInstallLog();
        return 1;
    }

    SetupDiDestroyDeviceInfoList(devInfoSet);
    const bool active = WaitForDeviceInterface(30, 100);
    InstallLog(
        L"Driver installed; rebootRequired=%ls interfaceActive=%ls",
        rebootRequired ? L"yes" : L"no",
        active ? L"yes" : L"no");
    if (!active && !rebootRequired) {
        InstallLog(L"ERROR: adapter interface did not become active after driver install.");
        std::fprintf(
            stderr,
            "The NexaDesk Virtual Display Adapter interface did not become active. Verify the driver signature and see the install log.\n");
        if (secureBoot) {
            std::fprintf(
                stderr,
                "Secure Boot is enabled; a test-signed display driver cannot load unless Secure Boot is disabled or the driver is Microsoft-signed.\n");
        }
        CloseInstallLog();
        return 1;
    }
    if (active) {
        std::printf("NexaDesk Virtual Display Adapter installed successfully.\n");
    } else {
        std::printf("NexaDesk Virtual Display Adapter installed successfully (reboot required).\n");
    }
    CloseInstallLog();
    return 0;
}

int CmdUninstall() {
    // Best-effort unplug before removing the root adapter.
    std::wstring ifacePath;
    if (FindDeviceInterface(ifacePath)) {
        HANDLE h = CreateFileW(
            ifacePath.c_str(), GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
            OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h != INVALID_HANDLE_VALUE) {
            NEXADESK_IDD_STATUS st = {};
            DWORD returned = 0;
            DeviceIoControl(h, IOCTL_NEXADESK_IDD_UNPLUG, nullptr, 0, &st, sizeof(st), &returned, nullptr);
            CloseHandle(h);
        }
    }

    HDEVINFO devInfoSet = SetupDiGetClassDevsW(nullptr, L"ROOT", nullptr, DIGCF_ALLCLASSES);
    if (devInfoSet == INVALID_HANDLE_VALUE) {
        std::fprintf(stderr, "SetupDiGetClassDevsW failed: %lu\n", GetLastError());
        return 1;
    }

    DWORD removedCount = 0;
    DWORD failedCount = 0;
    SP_DEVINFO_DATA devInfoData = {};
    devInfoData.cbSize = sizeof(devInfoData);

    for (DWORD i = 0; SetupDiEnumDeviceInfo(devInfoSet, i, &devInfoData); ++i) {
        if (!HasNexaDeskHardwareId(devInfoSet, devInfoData)) continue;
        if (SetupDiCallClassInstaller(DIF_REMOVE, devInfoSet, &devInfoData)) {
            ++removedCount;
        } else {
            ++failedCount;
            std::fprintf(stderr, "Failed to remove NexaDesk Virtual Display Adapter device node: %lu\n", GetLastError());
        }
    }

    SetupDiDestroyDeviceInfoList(devInfoSet);

    const std::wstring certPath = DirectoryOf(DefaultInfPath()) + L"NexaDeskIddTest.cer";
    if (FileExists(certPath)) {
        RemoveCertificateFromStore(certPath, L"Root");
        RemoveCertificateFromStore(certPath, L"TrustedPublisher");
    }

    if (failedCount > 0) {
        return 1;
    }
    std::printf("Removed %lu NexaDesk Virtual Display Adapter instance(s).\n", removedCount);
    return 0;
}

bool ParseModeArgs(int argc, wchar_t** argv, NEXADESK_IDD_MODE_REQ& req, bool persist) {
    if (argc < 4) return false;
    req = {};
    req.width = static_cast<uint32_t>(std::wcstoul(argv[2], nullptr, 10));
    req.height = static_cast<uint32_t>(std::wcstoul(argv[3], nullptr, 10));
    req.refresh_hz = 60u;
    if (argc >= 5 && argv[4][0] != L'-') {
        req.refresh_hz = static_cast<uint32_t>(std::wcstoul(argv[4], nullptr, 10));
    }
    if (persist) {
        req.flags |= NEXADESK_IDD_FLAG_PERSIST;
    }
    for (int i = 4; i < argc; ++i) {
        if (_wcsicmp(argv[i], L"--replug") == 0) {
            req.flags |= NEXADESK_IDD_FLAG_FORCE_REPLUG;
        }
    }
    return req.width > 0 && req.height > 0;
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    if (argc < 2) {
        PrintUsage();
        return 2;
    }

    if (_wcsicmp(argv[1], L"install") == 0) {
        std::wstring infPath = (argc >= 3) ? std::wstring(argv[2]) : DefaultInfPath();
        return CmdInstall(infPath);
    }
    if (_wcsicmp(argv[1], L"uninstall") == 0) {
        return CmdUninstall();
    }

    std::wstring path;
    if (!FindDeviceInterface(path)) {
        std::fprintf(stderr, "NexaDesk Virtual Display Adapter device interface not found. Run 'NexaDeskIddCtl install' first.\n");
        return 1;
    }

    HANDLE h = CreateFileW(
        path.c_str(), GENERIC_READ | GENERIC_WRITE,
        FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
        OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) {
        std::fprintf(stderr, "CreateFileW failed: %lu\n", GetLastError());
        return 1;
    }

    NEXADESK_IDD_STATUS st = {};
    DWORD returned = 0;
    BOOL ok = FALSE;

    if (_wcsicmp(argv[1], L"status") == 0) {
        ok = DeviceIoControl(h, IOCTL_NEXADESK_IDD_PING, nullptr, 0, &st, sizeof(st), &returned, nullptr);
    } else if (_wcsicmp(argv[1], L"unplug") == 0) {
        ok = DeviceIoControl(h, IOCTL_NEXADESK_IDD_UNPLUG, nullptr, 0, &st, sizeof(st), &returned, nullptr);
    } else if (_wcsicmp(argv[1], L"set") == 0) {
        NEXADESK_IDD_MODE_REQ req = {};
        if (!ParseModeArgs(argc, argv, req, true)) {
            CloseHandle(h);
            PrintUsage();
            return 2;
        }
        ok = DeviceIoControl(h, IOCTL_NEXADESK_IDD_SET_MODE, &req, sizeof(req), &st, sizeof(st), &returned, nullptr);
    } else if (_wcsicmp(argv[1], L"hold") == 0) {
        NEXADESK_IDD_MODE_REQ req = {};
        if (!ParseModeArgs(argc, argv, req, false)) {
            CloseHandle(h);
            PrintUsage();
            return 2;
        }
        ok = DeviceIoControl(h, IOCTL_NEXADESK_IDD_SET_MODE, &req, sizeof(req), &st, sizeof(st), &returned, nullptr);
        if (!ok) {
            DWORD err = GetLastError();
            CloseHandle(h);
            std::fprintf(stderr, "DeviceIoControl failed: %lu\n", err);
            return 1;
        }
        PrintStatus(st);
        g_StopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        SetConsoleCtrlHandler(ConsoleCtrlHandler, TRUE);
        std::printf("Holding virtual display active (press Ctrl+C to unplug)...\n");
        std::fflush(stdout);
        if (g_StopEvent) {
            WaitForSingleObject(g_StopEvent, INFINITE);
            CloseHandle(g_StopEvent);
            g_StopEvent = nullptr;
        }
        // Closing the owning handle triggers automatic unplug in the driver.
        CloseHandle(h);
        return 0;
    } else {
        CloseHandle(h);
        PrintUsage();
        return 2;
    }

    DWORD err = ok ? 0 : GetLastError();
    CloseHandle(h);
    if (!ok) {
        std::fprintf(stderr, "DeviceIoControl failed: %lu\n", err);
        return 1;
    }
    PrintStatus(st);
    return 0;
}
