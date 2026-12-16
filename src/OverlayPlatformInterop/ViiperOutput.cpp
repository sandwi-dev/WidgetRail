#include "ViiperOutput.h"
#include <windows.h>
#include <cfgmgr32.h>
#include <initguid.h>
#include <devpkey.h>
#include <mutex>
#include <optional>
#include <bcrypt.h>
#include <algorithm>
#include <array>
#include <atomic>
#include <filesystem>
#include <string>
#include <vector>
#include "ViiperValidationHash.h"

namespace widgetrail::isolation {
namespace {
struct Handle final {
    HANDLE value{};
    Handle() = default;
    explicit Handle(HANDLE h) : value(h) {}
    Handle(const Handle&) = delete;
    Handle& operator=(const Handle&) = delete;
    ~Handle() { Reset(); }
    void Reset() noexcept {
        if (value && value != INVALID_HANDLE_VALUE) CloseHandle(value);
        value = nullptr;
    }
};
struct Exchange final {
    std::uint32_t version, kind;
    std::atomic_uint32_t ready;
    std::uint32_t port;
    std::atomic_uint32_t stop, feedback, read, write;
    GamepadState reports[64];
};
static_assert(sizeof(GamepadState) == 12 && sizeof(Exchange) == 800);
static_assert(std::atomic_uint32_t::is_always_lock_free);
constexpr GUID transport{0xb4030c06,0xdc5f,0x4fcc,{0x87,0xeb,0xe5,0x51,0x5a,0x09,0x35,0xc0}};

std::filesystem::path HelperPath() {
    HMODULE module{};
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
          GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
          reinterpret_cast<LPCWSTR>(&transport), &module)) return {};
    std::array<wchar_t,32768> path{};
    auto size = GetModuleFileNameW(module, path.data(), static_cast<DWORD>(path.size()));
    if (!size || size >= path.size()) return {};
    return std::filesystem::path(path.data()).parent_path() / L"WidgetRail.Viiper.exe";
}

bool VerifyImage(HANDLE file) {
    LARGE_INTEGER size{};
    if (!GetFileSizeEx(file, &size) || size.QuadPart < 1 || size.QuadPart > 64*1024*1024) return false;
    std::vector<UCHAR> bytes(static_cast<size_t>(size.QuadPart));
    DWORD count{};
    if (!ReadFile(file, bytes.data(), static_cast<DWORD>(bytes.size()), &count, nullptr) ||
        count != bytes.size()) return false;
    std::array<UCHAR,32> hash{};
    BCRYPT_ALG_HANDLE algorithm{};
    if (BCryptOpenAlgorithmProvider(&algorithm, BCRYPT_SHA256_ALGORITHM, nullptr, 0)) return false;
    const auto status = BCryptHash(algorithm, nullptr, 0, bytes.data(), count, hash.data(), 32);
    BCryptCloseAlgorithmProvider(algorithm, 0);
    return status == 0 && hash == ViiperValidationHash;
}

// Readiness is reported regularly. Cache only the advisory result for
// an unchanged local file. Launch always hashes the open image again.
struct ImageStamp {
    ULONGLONG volume{};
    std::array<BYTE, 16> id{};
    LONGLONG changed{}, written{}, bytes{};
    bool operator==(const ImageStamp&) const = default;
};

bool AvailableImage() {
    const auto path = HelperPath();
    Handle image(CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                             FILE_ATTRIBUTE_NORMAL, nullptr));
    if (image.value == INVALID_HANDLE_VALUE) return false;
    FILE_BASIC_INFO basic{};
    FILE_ID_INFO id{};
    LARGE_INTEGER length{};
    if (!GetFileInformationByHandleEx(image.value, FileBasicInfo, &basic, sizeof(basic)) ||
        !GetFileInformationByHandleEx(image.value, FileIdInfo, &id, sizeof(id)) ||
        !GetFileSizeEx(image.value, &length)) return VerifyImage(image.value);
    ImageStamp stamp{id.VolumeSerialNumber, {}, basic.ChangeTime.QuadPart,
                     basic.LastWriteTime.QuadPart, length.QuadPart};
    std::copy_n(id.FileId.Identifier, stamp.id.size(), stamp.id.begin());
    static std::mutex gate;
    static std::optional<ImageStamp> previous;
    static bool verified{};
    std::scoped_lock lock(gate);
    if (previous && *previous == stamp) return verified;
    verified = VerifyImage(image.value);
    previous = stamp;
    return verified;
}

bool TransportReady() {
    auto guid = transport;
    ULONG size{};
    if (CM_Get_Device_Interface_List_SizeW(&size, &guid, nullptr, CM_GET_DEVICE_INTERFACE_LIST_PRESENT)
        != CR_SUCCESS || size < 3 || size > 32768) return false;
    std::vector<wchar_t> interfaces(size);
    if (CM_Get_Device_Interface_ListW(&guid, nullptr, interfaces.data(), size, CM_GET_DEVICE_INTERFACE_LIST_PRESENT)
        != CR_SUCCESS || interfaces.back()) return false;
    const auto end = std::find(interfaces.begin(), interfaces.end(), L'\0');
    if (end == interfaces.begin() || end + 1 == interfaces.end() || end[1]) return false;
    std::array<wchar_t, MAX_DEVICE_ID_LEN> instance{};
    DEVPROPTYPE type{};
    ULONG bytes = sizeof(instance);
    if (CM_Get_Device_Interface_PropertyW(interfaces.data(), &DEVPKEY_Device_InstanceId, &type,
            reinterpret_cast<PBYTE>(instance.data()), &bytes, 0) != CR_SUCCESS ||
        type != DEVPROP_TYPE_STRING || instance.back()) return false;
    DEVINST device{};
    ULONG status{}, problem{};
    return CM_Locate_DevNodeW(&device, instance.data(), CM_LOCATE_DEVNODE_NORMAL) == CR_SUCCESS &&
        CM_Get_DevNode_Status(&status, &problem, device, 0) == CR_SUCCESS && !problem &&
        (status & DN_STARTED) && !(status & DN_WILL_BE_REMOVED);
}

// Serial controller owner, concurrent prerequisite readers. The driver can
// still be retiring the old USB device after the helper has closed. Never
// detach a port by index: it could already belong to another application.
std::mutex retirementMutex;
ControllerDeviceNodeIdentity retiringDevice;

struct Attributes final {
    LPPROC_THREAD_ATTRIBUTE_LIST list{};
    ~Attributes() { if (list) DeleteProcThreadAttributeList(list); }
};

class ViiperOutput final : public ControllerIsolationOutput {
public:
    ViiperOutput(std::uint32_t kind, std::stop_token stop, HANDLE wake)
        : kind_(kind), stop_(stop), wake_(wake) {}
    bool SetFeedbackSignal(ControllerWakeSignal) noexcept override { return wake_ != nullptr; }
    ~ViiperOutput() override { RemoveOwnedTarget(); }

    bool OpenOwnedTarget() noexcept override {
        if (attempted_ || stop_.stop_requested() || ViiperRetirementPending()) return false;
        attempted_ = true;
        try {
            if (Launch()) {
                const auto deadline = GetTickCount64() + 6000;
                while (!stop_.stop_requested() && GetTickCount64() < deadline && Running()) {
                    if (shared_->ready.load() == 1 && ResolveUsbIpOwnedTarget(shared_->port, identity_)) {
                        const auto prefix = kind_ == 2 ? L"USB\\VID_045E&PID_028E\\" : L"USB\\VID_054C&PID_0CE6\\";
                        if (!identity_.view().starts_with(prefix)) break;
                        return true;
                    }
                    if (WaitForSingleObject(process_.value, 20) != WAIT_TIMEOUT) break;
                }
            }
        } catch (...) {}
        RemoveOwnedTarget();
        return false;
    }

    bool RevalidateOwnedTarget() noexcept override {
        ControllerDeviceNodeIdentity current;
        if (Healthy() && identity_.valid() && ResolveUsbIpOwnedTarget(shared_->port, current) &&
            current.valid() && current.view() == identity_.view()) {
            // Bypass gameplay deduplication for the first neutral after sleep.
            sent_ = false;
            if (SubmitNeutral()) return true;
        }
        invalidated_ = true;
        return false;
    }

    bool Healthy() const noexcept override {
        if (invalidated_ || !Running()) return false;
        const auto nextRead = shared_->read.load();
        if (nextRead == shared_->write.load() || nextRead != lastRead_) {
            lastRead_ = nextRead;
            stalledSince_ = 0;
        } else if (!stalledSince_) stalledSince_ = GetTickCount64();
        return !stalledSince_ || GetTickCount64() - stalledSince_ < 100;
    }
    bool Submit(const GamepadState& state) noexcept override {
        if (!Healthy()) return false;
        if (sent_ && last_ == state) return true;
        const auto cursor = shared_->write.load();
        if (cursor - shared_->read.load() >= 64) return false;
        shared_->reports[cursor % 64] = state;
        shared_->write.store(cursor + 1);
        last_ = state;
        sent_ = true;
        return SetEvent(event_.value) != FALSE;
    }
    bool SubmitNeutral() noexcept override {
        if (!Submit({})) return false;
        const auto until = GetTickCount64() + 50;
        while (shared_->read.load() != shared_->write.load()) {
            if (GetTickCount64() >= until || WaitForSingleObject(process_.value, 1) != WAIT_TIMEOUT)
                return false;
        }
        return true;
    }
    bool TakeLatestFeedback(ControllerRumbleState& result) noexcept override {
        auto v = shared_ ? shared_->feedback.exchange(0) : 0;
        if (!(v & 0x10000)) return false;
        result = {((v >> 8) & 255) / 255.f, (v & 255) / 255.f};
        return true;
    }
    ControllerDeviceNodeIdentity OwnedDeviceInstance() const noexcept override { return identity_; }

    void RemoveOwnedTarget() noexcept override {
        if (process_.value) {
            shared_->stop.store(1);
            SetEvent(event_.value);
            if (WaitForSingleObject(process_.value, 200) != WAIT_OBJECT_0) {
                job_.Reset();
                WaitForSingleObject(process_.value, 300);
            }
            process_.Reset();
        }
        job_.Reset();
        if (shared_) { UnmapViewOfFile(shared_); shared_ = nullptr; }
        event_.Reset();
        map_.Reset();
        if (identity_.valid()) {
            std::scoped_lock lock(retirementMutex);
            retiringDevice = identity_;
            identity_ = {};
        }
    }
private:
    bool Running() const noexcept {
        return process_.value && WaitForSingleObject(process_.value, 0) == WAIT_TIMEOUT;
    }
    bool Launch() {
        const auto path = HelperPath();
        Handle image(CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                                 FILE_ATTRIBUTE_NORMAL, nullptr));
        if (!VerifyImage(image.value)) return false;
        job_.value = CreateJobObjectW(nullptr, nullptr);
        JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
        limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_ACTIVE_PROCESS;
        limits.BasicLimitInformation.ActiveProcessLimit = 1;
        if (!job_.value || !SetInformationJobObject(job_.value, JobObjectExtendedLimitInformation,
                                                    &limits, sizeof(limits))) return false;
        SECURITY_ATTRIBUTES security{sizeof(security), nullptr, TRUE};
        map_.value = CreateFileMappingW(INVALID_HANDLE_VALUE, &security, PAGE_READWRITE, 0, sizeof(Exchange), nullptr);
        event_.value = CreateEventW(&security, FALSE, FALSE, nullptr);
        if (!map_.value || !event_.value) return false;
        auto view = MapViewOfFile(map_.value, FILE_MAP_WRITE, 0, 0, sizeof(Exchange));
        if (!view) return false;
        shared_ = new(view) Exchange{};
        shared_->version = 1;
        shared_->kind = kind_;
        SIZE_T size{};
        InitializeProcThreadAttributeList(nullptr, 2, 0, &size);
        if (!size) return false;
        std::vector<std::byte> storage(size);
        Attributes attributes;
        auto list = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(storage.data());
        if (!InitializeProcThreadAttributeList(list, 2, 0, &size)) return false;
        attributes.list = list;
        // Only grant the helper the right to wake this owner, never to
        // consume another input notification or duplicate arbitrary handles.
        Handle feedback;
        if (wake_ && !DuplicateHandle(GetCurrentProcess(), wake_, GetCurrentProcess(), &feedback.value,
                                     EVENT_MODIFY_STATE, TRUE, 0)) return false;
        HANDLE inherited[]{map_.value,event_.value,feedback.value};
        const auto count = feedback.value ? 3U : 2U;
        if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, inherited, count * sizeof(HANDLE), nullptr, nullptr) ||
            !UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_JOB_LIST, &job_.value, sizeof(HANDLE), nullptr, nullptr))
            return false;
        STARTUPINFOEXW info{};
        info.StartupInfo.cb = sizeof(info);
        info.lpAttributeList = list;
        PROCESS_INFORMATION pi{};
        auto command = L"\"" + path.wstring() + L"\" " + std::to_wstring(reinterpret_cast<uintptr_t>(map_.value)) +
            L" " + std::to_wstring(reinterpret_cast<uintptr_t>(event_.value));
        if (feedback.value) command += L" " + std::to_wstring(reinterpret_cast<uintptr_t>(feedback.value));
        if (!CreateProcessW(path.c_str(), command.data(), nullptr, nullptr, TRUE,
                            EXTENDED_STARTUPINFO_PRESENT | CREATE_NO_WINDOW, nullptr, path.parent_path().c_str(),
                            &info.StartupInfo, &pi)) return false;
        process_.value = pi.hProcess;
        CloseHandle(pi.hThread);
        SetHandleInformation(map_.value,HANDLE_FLAG_INHERIT,0);
        SetHandleInformation(event_.value,HANDLE_FLAG_INHERIT,0);
        return true;
    }
    std::uint32_t kind_;
    std::stop_token stop_;
    HANDLE wake_{}; // borrowed, routing owner outlives this adapter
    Handle map_, event_, process_, job_;
    Exchange* shared_{};
    ControllerDeviceNodeIdentity identity_{};
    bool attempted_{}, sent_{}, invalidated_{};
    GamepadState last_{};
    mutable std::uint32_t lastRead_{};
    mutable ULONGLONG stalledSince_{};
};
} // namespace

bool ViiperRetirementPending() noexcept {
    std::scoped_lock lock(retirementMutex);
    if (!retiringDevice.valid()) return false;
#if defined(WRAIL_VIIPER_STUB_DEVNODE)
    if (!TestViiperDeviceGone(retiringDevice)) return true;
#else
    DEVINST previous{};
    const auto result = CM_Locate_DevNodeW(&previous, retiringDevice.value.data(), CM_LOCATE_DEVNODE_NORMAL);
    if (result != CR_NO_SUCH_DEVNODE) return true;
#endif
    retiringDevice = {};
    return false;
}

bool ViiperReady() noexcept {
    try {
        return !ViiperRetirementPending() && TransportReady() && AvailableImage();
    } catch (...) { return false; }
}
std::unique_ptr<ControllerIsolationOutput> MakeViiperOutput(std::uint32_t kind, std::stop_token stop, void* wake) {
    return std::make_unique<ViiperOutput>(kind, stop, wake);
}
} // namespace widgetrail::isolation
