#include "AudioSignals.h"
#include <Windows.h>
#include <MemoryBuffer.h>
#include <winstring.h>
#include <atomic>
#include <memory>
#include <mutex>
#include <unordered_map>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Media.h>
#include <winrt/Windows.Media.Effects.h>
#include <winrt/Windows.Media.MediaProperties.h>

namespace
{
using namespace winrt;
using namespace winrt::Windows::Foundation;
using namespace winrt::Windows::Foundation::Collections;
using namespace winrt::Windows::Media;
using namespace winrt::Windows::Media::Effects;
using namespace winrt::Windows::Media::MediaProperties;
using namespace wrail::audio;

struct Timeline
{
    struct Entry { uint64_t epoch; int64_t ticks; Levels signal; };
    std::array<Entry, 256> history{};
    unsigned cursor{};
    std::mutex gate;
    // Odd means a visible reader. Toggling demand invalidates any partial window.
    std::atomic<uint64_t> epoch{};
    void Invalidate() noexcept { epoch.fetch_add(2); }

    void Publish(uint64_t revision, int64_t ticks, const Levels& signal) noexcept
    {
        // Never block the media pipeline on a rendering thread.
        std::unique_lock guard(gate, std::try_to_lock);
        if (guard && revision == epoch.load())
            history[cursor++ % history.size()] = { revision, ticks, signal };
    }
    bool Read(int64_t position, Levels& signal)
    {
        std::lock_guard guard(gate);
        auto revision = epoch.load();
        if (!(revision & 1) || position < 0) return false;
        for (unsigned n = 1; n <= history.size(); ++n)
        {
            auto const& item = history[(cursor - n) % history.size()];
            if (item.epoch != revision) continue;
            // A new loop can be decoded before the previous one finishes.
            // Search past those low timestamps to retain the still-audible tail.
            if (item.ticks > position || position - item.ticks > 750000) continue;
            signal = item.signal;
            return true;
        }
        return false;
    }
};

// IDs cross the WinRT property bag. No native addresses are accepted from it.
// The host and effect have independent lifetimes, including failed activation.
std::mutex registryGate;
uint64_t sequence{};
std::unordered_map<uint64_t, std::shared_ptr<Timeline>> registry;
auto Lookup(uint64_t id)
{
    std::lock_guard guard(registryGate);
    auto found = registry.find(id);
    return found == registry.end() ? std::shared_ptr<Timeline>{} : found->second;
}

struct SignalEffect : implements<SignalEffect, IBasicAudioEffect, IMediaExtension>
{
    uint64_t session{};
    std::shared_ptr<Timeline> target;
    Analyzer analyzer;
    uint64_t generation{};
    unsigned channels{}, rate{};
    bool looping{}, boundary{};
    int64_t origin{}, expected{-1};
    void SetProperties(IPropertySet const& properties)
    {
        looping = properties.HasKey(L"Loop") && unbox_value<bool>(properties.Lookup(L"Loop"));
        session = unbox_value<uint64_t>(properties.Lookup(L"Session"));
        target = Lookup(session);
        if (!target) throw hresult_invalid_argument();
        target->Invalidate();
    }
    bool UseInputFrameForOutput() const noexcept { return true; }

    IVectorView<AudioEncodingProperties> SupportedEncodingProperties() const
    {
        std::vector<AudioEncodingProperties> formats;
        for (unsigned hz : {48000u, 44100u, 32000u, 24000u, 22050u, 16000u, 12000u, 11025u, 8000u})
            for (unsigned n : {2u, 1u, 6u, 8u, 4u, 3u, 5u, 7u})
            {
                auto format = AudioEncodingProperties::CreatePcm(hz, n, 32);
                format.Subtype(MediaEncodingSubtypes::Float());
                formats.push_back(format);
            }
        return single_threaded_vector<AudioEncodingProperties>(std::move(formats)).GetView();
    }
    void SetEncodingProperties(AudioEncodingProperties const& format)
    {
        channels = 0;
        if (format.Subtype() != MediaEncodingSubtypes::Float() || format.BitsPerSample() != 32 ||
            !analyzer.Configure(format.SampleRate(), format.ChannelCount())) throw hresult_invalid_argument();
        channels = format.ChannelCount();
        rate = format.SampleRate();
        // Rate changes can close and reopen the same effect instance without
        // a second SetProperties call. Resolve only a still-live host token.
        if (!target && session) target = Lookup(session);
        if (target) target->Invalidate();
    }
    void Close(MediaEffectClosedReason const&) noexcept { target.reset(); }
    void DiscardQueuedFrames() noexcept
    {
        if (looping) boundary = true;
        else if (target) target->Invalidate();
    }

    void ProcessFrame(ProcessAudioFrameContext const& context) noexcept
    {
        if (!target || !channels) return;
        auto revision = target->epoch.load();
        if (!(revision & 1) && !looping) return;
        if (revision != generation)
        {
            analyzer.Reset();
            generation = revision;
        }
        try
        {
            auto input = context.InputFrame();
            auto time = input.RelativeTime();
            if (!time) return;
            auto ticks = time.Value().count();
            if (ticks < 0 || ticks > INT64_MAX - 100000000) return;
            if (looping)
            {
                // Windows can report a rounded duration (e.g. 8 s for a 9 s
                // FLAC stream). The actual boundary is the first continuous
                // timestamp after DiscardQueuedFrames. A seek is discontinuous.
                if (boundary)
                {
                    analyzer.Reset();
                    boundary = false;
                    if (expected >= 0 && std::abs(ticks - expected) <= 400000)
                        origin = ticks;
                    else
                    {
                        if (ticks < origin) origin = 0;
                        target->Invalidate();
                        generation = revision = target->epoch.load();
                    }
                }
                auto duration = input.Duration();
                expected = duration && duration.Value().count() >= 0 && duration.Value().count() <= 100000000 ?
                    ticks + duration.Value().count() : -1;
                if (!(revision & 1)) return;
            }
            auto buffer = input.LockBuffer(AudioBufferAccessMode::Read);
            auto reference = buffer.CreateReference();
            BYTE* bytes{};
            UINT32 capacity{};
            check_hresult(reference.as<::Windows::Foundation::IMemoryBufferByteAccess>()->GetBuffer(&bytes, &capacity));
            unsigned length = buffer.Length(), stride = sizeof(float) * channels;
            if (!bytes || capacity < length || length % stride) return;
            if (looping && expected < 0) expected = ticks + int64_t(length / stride) * 10000000 / rate;
            analyzer.Feed(ticks - origin, reinterpret_cast<const float*>(bytes), length / stride,
                [this,revision](int64_t ticks, const Levels& signal) { target->Publish(revision, ticks, signal); });
        }
        catch (...) { analyzer.Reset(); } // Visualization is optional. Always pass audio through.
    }
};

struct SignalFactory : implements<SignalFactory, IActivationFactory>
{
    IInspectable ActivateInstance() const { return make<SignalEffect>(); }
};
}

extern "C" __declspec(dllexport) HRESULT __stdcall DllGetActivationFactory(void* raw, void** output) noexcept
{
    if (!output) return E_POINTER;
    *output = nullptr;
    try
    {
        UINT32 size{};
        auto name = WindowsGetStringRawBuffer(static_cast<HSTRING>(raw), &size);
        if (std::wstring_view(name, size) != L"WidgetRail.Audio.SignalEffect") return CLASS_E_CLASSNOTAVAILABLE;
        *output = winrt::detach_abi(winrt::make<SignalFactory>());
        return S_OK;
    }
    catch (...) { return winrt::to_hresult(); }
}

#pragma comment(linker, "/export:DllCanUnloadNow,PRIVATE")
STDAPI DllCanUnloadNow() { return S_FALSE; }

extern "C" __declspec(dllexport) uint64_t __stdcall WrailCreateSignals() noexcept
{
    try
    {
        std::lock_guard guard(registryGate);
        if (registry.size() >= 64) return 0;
        auto id = ++sequence;
        registry.emplace(id, std::make_shared<Timeline>());
        return id;
    }
    catch (...) { return 0; }
}
extern "C" __declspec(dllexport) void __stdcall WrailSignalDemand(uint64_t id, int active) noexcept
{
    if (auto item = Lookup(id))
    {
        auto previous = item->epoch.load();
        while (!item->epoch.compare_exchange_weak(previous, ((previous + 2) & ~uint64_t(1)) | (active ? 1 : 0))) {}
    }
}
extern "C" __declspec(dllexport) int __stdcall WrailReadSignals(uint64_t id, int64_t ticks,
    wrail::audio::Levels* output, unsigned bytes) noexcept
{
    if (!output || bytes != sizeof(*output)) return 0;
    auto item = Lookup(id);
    return item && item->Read(ticks, *output) ? 1 : 0;
}
extern "C" __declspec(dllexport) void __stdcall WrailReleaseSignals(uint64_t id) noexcept
{
    std::lock_guard guard(registryGate);
    auto found = registry.find(id);
    if (found == registry.end()) return;
    found->second->epoch.store(0);
    registry.erase(found);
}
