#define NOMINMAX
#include <MemoryBuffer.h>
#include <Windows.h>
#include <array>
#include <atomic>
#include <cmath>
#include <vector>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Media.Effects.h>
#include <winrt/Windows.Media.MediaProperties.h>
#include <winrt/Windows.Media.h>
#include <winstring.h>
using namespace winrt;
using namespace winrt::Windows::Foundation;
using namespace winrt::Windows::Foundation::Collections;
using namespace winrt::Windows::Media;
using namespace winrt::Windows::Media::Effects;
using namespace winrt::Windows::Media::MediaProperties;

#include "Readings.h"
static Results tracks[2];
extern "C" __declspec(dllexport) Results *__stdcall MeterResults(unsigned slot)
{
    return slot < std::size(tracks) ? &tracks[slot] : nullptr;
}
struct Meter : implements<Meter, IBasicAudioEffect, IMediaExtension>
{
    Results *result = nullptr;
    uint32_t channels = 0, rate = 0;
    void SetProperties(IPropertySet const &settings)
    {
        auto index = unbox_value<uint32_t>(settings.Lookup(L"channel"));
        if (index > 1)
            throw hresult_invalid_argument();
        result = &tracks[index];
    }
    bool UseInputFrameForOutput() const
    {
        return true;
    }
    IVectorView<AudioEncodingProperties> SupportedEncodingProperties() const
    {
        std::vector<AudioEncodingProperties> types;
        for (auto hz : {48000, 44100})
            for (auto n : {2, 1})
            {
                auto format = AudioEncodingProperties::CreatePcm(hz, n, 32);
                format.Subtype(MediaEncodingSubtypes::Float());
                types.push_back(format);
            }
        return single_threaded_vector<AudioEncodingProperties>(std::move(types)).GetView();
    }
    void SetEncodingProperties(AudioEncodingProperties const &f)
    {
        if (f.Subtype() != MediaEncodingSubtypes::Float() || f.BitsPerSample() != 32 || f.ChannelCount() < 1 ||
            f.ChannelCount() > 2 || !f.SampleRate())
            throw hresult_invalid_argument();
        channels = f.ChannelCount();
        rate = f.SampleRate();
    }
    void Close(MediaEffectClosedReason const &)
    {
        if (result)
            result->closed++;
    }
    void DiscardQueuedFrames()
    {
        if (result)
            result->discarded++;
    }
    void ProcessFrame(ProcessAudioFrameContext const &context) noexcept
    {
        if (!result || !channels)
            return;
        try
        {
            LARGE_INTEGER start, end;
            QueryPerformanceCounter(&start);
            auto index = result->count.load(std::memory_order_relaxed);
            ++result->received;
            if (index >= std::size(result->values))
                return;
            auto input = context.InputFrame();
            auto pts = input.RelativeTime();
            auto buffer = input.LockBuffer(AudioBufferAccessMode::Read);
            auto reference = buffer.CreateReference();
            BYTE *data = nullptr;
            UINT32 capacity = 0;
            check_hresult(reference.as<::Windows::Foundation::IMemoryBufferByteAccess>()->GetBuffer(&data, &capacity));
            if (!data || capacity < buffer.Length())
                throw hresult_invalid_argument();
            auto frames = buffer.Length() / (sizeof(float) * channels);
            if (!frames || !pts || rate < 40)
                throw hresult_invalid_argument();
            auto samples = reinterpret_cast<float const *>(data);
            for (size_t first = 0; first < frames && index < std::size(result->values); first += rate / 40)
            {
                auto n = std::min<size_t>(frames - first, rate / 40);
                double energy = 0, a = 0, b = 0, c = 0, d = 0;
                auto k1 = 2 * cos(6.283185307179586 * 400 / rate), k2 = 2 * cos(6.283185307179586 * 2400 / rate);
                for (size_t i = 0; i < n; ++i)
                {
                    double v = samples[(first + i) * channels];
                    energy += v * v;
                    auto x = v + k1 * a - b, y = v + k2 * c - d;
                    b = a;
                    a = x;
                    d = c;
                    c = y;
                }
                auto band = [n](double value) { return float(2 * sqrt(std::max(0., value)) / n); };
                QueryPerformanceCounter(&end);
                result->values[index] = {start.QuadPart,
                                         pts.Value().count() / 10000 + static_cast<long long>(1000 * first / rate),
                                         end.QuadPart - start.QuadPart,
                                         int(n),
                                         float(sqrt(energy / n)),
                                         band(a * a + b * b - k1 * a * b),
                                         band(c * c + d * d - k2 * c * d)};
                index++;
                start = end;
            }
            result->count.store(index, std::memory_order_release);
        }
        catch (...)
        {
            result->failed++;
        }
    }
};
struct Factory : implements<Factory, IActivationFactory>
{
    IInspectable ActivateInstance() const
    {
        return make<Meter>();
    }
};
extern "C" __declspec(dllexport) HRESULT __stdcall DllGetActivationFactory(void *raw, void **output) noexcept
{
    *output = nullptr;
    try
    {
        UINT32 length = 0;
        auto name = WindowsGetStringRawBuffer(static_cast<HSTRING>(raw), &length);
        if (std::wstring_view(name, length) != L"WidgetRailProbe.Meter")
            return CLASS_E_CLASSNOTAVAILABLE;
        *output = detach_abi(make<Factory>());
        return S_OK;
    }
    catch (...)
    {
        return to_hresult();
    }
}
#pragma comment(linker, "/export:DllCanUnloadNow,PRIVATE")
STDAPI DllCanUnloadNow()
{
    return S_FALSE;
}
