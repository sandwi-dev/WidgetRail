#include <windows.h>
#include <mfapi.h>
#include <mferror.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <winrt/base.h>
#include <algorithm>
#include <cstdint>
#include <cmath>
#include <vector>

namespace
{
    constexpr LONGLONG second = 10'000'000;
    constexpr LONGLONG maximumDuration = 20 * 60 * second;

    // The caller keeps a pin on the file and its parents through this call.
    // A byte stream avoids handing an arbitrary URL to the source resolver.
    HRESULT ReadPeaks(const wchar_t* path, LONGLONG duration, HANDLE cancel, BYTE* peaks, UINT32 bins)
    {
        if (!path || !cancel || !peaks || bins < 2 || bins > 1024 ||
            duration <= 0 || duration > maximumDuration) return E_INVALIDARG;
        const auto deadline = GetTickCount64() + 12'000;
        const auto check = [&] {
            if (WaitForSingleObject(cancel, 0) != WAIT_TIMEOUT)
                winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_CANCELLED));
            if (GetTickCount64() >= deadline) winrt::throw_hresult(HRESULT_FROM_WIN32(ERROR_TIMEOUT));
        };
        check();
        winrt::check_hresult(MFStartup(MF_VERSION));
        struct Shutdown { ~Shutdown() { MFShutdown(); } } shutdown;
        winrt::com_ptr<IMFByteStream> stream;
        winrt::check_hresult(MFCreateFile(MF_ACCESSMODE_READ, MF_OPENMODE_FAIL_IF_NOT_EXIST,
            MF_FILEFLAGS_NONE, path, stream.put()));
        winrt::com_ptr<IMFSourceReader> reader;
        winrt::check_hresult(MFCreateSourceReaderFromByteStream(stream.get(), nullptr, reader.put()));
        constexpr DWORD audio = static_cast<DWORD>(MF_SOURCE_READER_FIRST_AUDIO_STREAM);
        winrt::check_hresult(reader->SetStreamSelection(static_cast<DWORD>(MF_SOURCE_READER_ALL_STREAMS), FALSE));
        winrt::check_hresult(reader->SetStreamSelection(audio, TRUE));

        winrt::com_ptr<IMFMediaType> desired;
        winrt::check_hresult(MFCreateMediaType(desired.put()));
        winrt::check_hresult(desired->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio));
        winrt::check_hresult(desired->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM));
        winrt::check_hresult(reader->SetCurrentMediaType(audio, nullptr, desired.get()));
        winrt::com_ptr<IMFMediaType> format;
        winrt::check_hresult(reader->GetCurrentMediaType(audio, format.put()));
        const auto bits = MFGetAttributeUINT32(format.get(), MF_MT_AUDIO_BITS_PER_SAMPLE, 0);
        const auto rate = MFGetAttributeUINT32(format.get(), MF_MT_AUDIO_SAMPLES_PER_SECOND, 0);
        const auto channels = MFGetAttributeUINT32(format.get(), MF_MT_AUDIO_NUM_CHANNELS, 0);
        const auto stride = MFGetAttributeUINT32(format.get(), MF_MT_AUDIO_BLOCK_ALIGNMENT, 0);
        if ((bits != 16 && bits != 24 && bits != 32) || rate < 8000 || rate > 192000 ||
            channels == 0 || channels > 8 || stride != (bits / 8) * channels) return MF_E_INVALIDMEDIATYPE;
        // A single clipped sample can otherwise fill an entire second of
        // the drawing. Accumulate energy across decoder packet boundaries.
        struct Window
        {
            UINT64 squares{}, burst{}, loudest{};
            UINT32 count{}, pending{};
            int peak{};
        };
        std::vector<Window> windows(bins);
        // A short drum hit must remain legible in multi-second bins. Carry
        // 40 ms energy windows across packet boundaries and zero-pad tails.
        const auto burstFrames = static_cast<UINT32>(std::clamp<LONGLONG>(
            duration * rate / second / bins, 1, rate / 25));
        std::fill_n(peaks, bins, BYTE{});
        DWORD samples = 0;
        LONGLONG through = 0;
        UINT64 decoded = 0;
        for (;;)
        {
            check();
            if (++samples > 250'000) return MF_E_INVALID_FILE_FORMAT;
            DWORD flags{};
            LONGLONG timestamp{};
            winrt::com_ptr<IMFSample> sample;
            winrt::check_hresult(reader->ReadSample(audio, 0, nullptr, &flags, &timestamp, sample.put()));
            if ((flags & (MF_SOURCE_READERF_ERROR | MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED)) ||
                timestamp < -second || timestamp > duration + second) return MF_E_INVALID_FILE_FORMAT;
            if (sample)
            {
                DWORD bytes{};
                winrt::check_hresult(sample->GetTotalLength(&bytes));
                if (bytes > 4 * 1024 * 1024 || bytes % stride) return MF_E_INVALID_FILE_FORMAT;
                decoded += bytes;
                if (decoded > 512ull * 1024 * 1024) return MF_E_INVALID_FILE_FORMAT;
                winrt::com_ptr<IMFMediaBuffer> buffer;
                winrt::check_hresult(sample->ConvertToContiguousBuffer(buffer.put()));
                BYTE* data{};
                DWORD available{};
                winrt::check_hresult(buffer->Lock(&data, nullptr, &available));
                struct Unlock { IMFMediaBuffer* b; ~Unlock() { b->Unlock(); } } unlock{ buffer.get() };
                if (!data || available != bytes) return MF_E_INVALID_FILE_FORMAT;
                const auto frames = bytes / stride;
                // Split at timeline boundaries, avoiding division for every sample.
                for (DWORD i = 0; i < frames;)
                {
                    check();
                    auto time = std::max<LONGLONG>(0, timestamp + i * second / rate);
                    if (time >= duration) break;
                    auto slot = static_cast<UINT32>(time * bins / duration);
                    auto edge = (duration * (slot + 1) + bins - 1) / bins;
                    auto& window = windows[slot];
                    auto stop = static_cast<DWORD>(std::clamp<LONGLONG>(
                        ((edge - timestamp) * rate + second - 1) / second, i + 1, frames));
                    stop = std::min(stop, i + burstFrames - window.pending);
                    UINT64 energy = 0;
                    int peak = 0;
                    // The upper 16 bits of signed little-endian PCM are sufficient
                    // for an eight-bit display. Keep opposite stereo phases intact.
                    for (DWORD j = i * stride + bits / 8 - 2; j < stop * stride; j += bits / 8)
                    {
                        int value = static_cast<int16_t>(data[j] | (data[j + 1] << 8));
                        peak = std::max(peak, std::abs(value));
                        energy += static_cast<UINT64>(value * value);
                    }
                    window.squares += energy;
                    window.burst += energy;
                    window.pending += stop - i;
                    if (window.pending == burstFrames)
                    {
                        window.loudest = std::max(window.loudest, window.burst);
                        window.burst = 0;
                        window.pending = 0;
                    }
                    window.count += (stop - i) * channels;
                    window.peak = std::max(window.peak, peak);
                    i = stop;
                }
                through = std::max(through, timestamp + frames * second / rate);
            }
            if (flags & MF_SOURCE_READERF_ENDOFSTREAM) break;
        }
        check();
        // Some players expose a whole-second timeline for a fractional
        // recording. The seek bar uses that shorter duration. We already
        // discard samples beyond its end above rather than squeezing them
        // into the final bin. Tolerate at most the missing fractional second.
        const auto tail = duration % second == 0 ? second : second / 4;
        if (!decoded || through < duration - std::min(second / 4, duration / 10) ||
            through > duration + tail) return MF_E_INVALID_FILE_FORMAT;
        for (UINT32 bin = 0; bin < bins; ++bin)
        {
            const auto& window = windows[bin];
            if (!window.count) continue;
            // Calibrate a steady sine to its peak amplitude, but keep a
            // small contribution from sharp transients such as percussion.
            const double sustained = std::min<double>(window.peak, std::sqrt(2.0 * window.squares / window.count));
            const double burst = std::min<double>(window.peak, std::sqrt(
                2.0 * std::max(window.loudest, window.burst) / (burstFrames * channels)));
            const auto level = static_cast<int>((.5 * sustained + .4 * std::max(burst, sustained) + .1 * window.peak) / 128.0);
            peaks[bin] = static_cast<BYTE>(std::min(255, level));
        }
        return S_OK;
    }
}

extern "C" __declspec(dllexport) HRESULT __stdcall WrailReadAudioPeaks(
    const wchar_t* path, LONGLONG duration, HANDLE cancel, BYTE* peaks, UINT32 bins) noexcept
{
    try { return ReadPeaks(path, duration, cancel, peaks, bins); }
    catch (...) { return winrt::to_hresult(); }
}
