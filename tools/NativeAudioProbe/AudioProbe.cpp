#define NOMINMAX
#include <windows.h>

#include <array>
#include <atomic>
#include <cmath>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <psapi.h>
#include <roapi.h>
#include <string>
#include <vector>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Media.Core.h>
#include <winrt/Windows.Media.Effects.h>
#include <winrt/Windows.Media.Playback.h>
#include <winrt/Windows.Media.MediaProperties.h>
#include <winrt/Windows.Media.Transcoding.h>
#include <winrt/Windows.Media.h>
#include <winrt/Windows.Storage.h>
using namespace winrt;
using namespace winrt::Windows::Foundation;
using namespace winrt::Windows::Foundation::Collections;
using namespace winrt::Windows::Media;
using namespace winrt::Windows::Media::Playback;
using namespace winrt::Windows::Media::Core;
using namespace winrt::Windows::Storage;
using namespace std::chrono_literals;
#include "Readings.h"
extern "C" __declspec(dllimport) Results *__stdcall MeterResults(unsigned slot);
static long long ticks()
{
    LARGE_INTEGER q;
    QueryPerformanceCounter(&q);
    return q.QuadPart;
}
static unsigned long long cpu()
{
    FILETIME x, y, k, u;
    GetProcessTimes(GetCurrentProcess(), &x, &y, &k, &u);
    return (static_cast<unsigned long long>(k.dwHighDateTime) + u.dwHighDateTime) * 4294967296ULL + k.dwLowDateTime +
           u.dwLowDateTime;
}
static size_t memory()
{
    PROCESS_MEMORY_COUNTERS_EX counters{};
    counters.cb = sizeof(counters);
    GetProcessMemoryInfo(GetCurrentProcess(), reinterpret_cast<PROCESS_MEMORY_COUNTERS *>(&counters), counters.cb);
    return counters.PrivateUsage / 1024;
}
static std::filesystem::path tone(int hz)
{
    auto path = std::filesystem::absolute(std::to_string(hz) + ".wav");
    std::ofstream file(path, std::ios::binary);
    auto w = [&](unsigned value, int n = 4) { file.write(reinterpret_cast<char *>(&value), n); };
    const unsigned frames = 48000 * 8;
    file << "RIFF";
    w(36 + frames * 4);
    file << "WAVEfmt ";
    w(16);
    w(1, 2);
    w(2, 2);
    w(48000);
    w(192000);
    w(4, 2);
    w(16, 2);
    file << "data";
    w(frames * 4);
    for (unsigned i = 0; i < frames; i++)
    {
        int value = (i >= 48000 && i < 72000) || (i >= 192000 && i < 216000)
                        ? 0
                        : int(8192 * sin(6.283185307179586 * hz * i / 48000));
        w(value, 2);
        w(value, 2);
    }
    return path;
}
// Use only readings already available at this tick. Ignore samples before a
// discontinuity and drop the visual immediately when a player is paused.
struct Envelope
{
    double value = 0.;
    long long previous = -1;
    unsigned from = 0;
    double read(Results const &samples, unsigned count, long long position, bool playing, long long now)
    {
        double step = previous < 0 ? 0 : double(now - previous);
        previous = now;
        if (!playing)
            return value = 0.;
        for (unsigned k = count; k > from; --k)
        {
            auto const &sample = samples.values[k - 1];
            if (sample.offset < 0 || sample.offset > position)
                continue;
            if (position - sample.offset >= 25)
                break;
            auto target = sample.rms;
            value += (target - value) * (1 - exp(-step / (target > value ? 35. : 70.)));
            return value;
        }
        return value = 0.;
    }
};
static StorageFile makeSource(int hz, std::string const &format)
{
    using namespace winrt::Windows::Media::MediaProperties;
    using namespace winrt::Windows::Media::Transcoding;
    auto file = StorageFile::GetFileFromPathAsync(tone(hz).wstring()).get();
    if (format == "wav")
        return file;
    auto profile = format == "flac"  ? MediaEncodingProfile::CreateFlac(AudioEncodingQuality::High)
                   : format == "mp3" ? MediaEncodingProfile::CreateMp3(AudioEncodingQuality::High)
                                     : MediaEncodingProfile::CreateM4a(AudioEncodingQuality::High);
    auto folder = file.GetParentAsync().get();
    auto output =
        folder.CreateFileAsync(to_hstring(std::to_string(hz) + "." + format), CreationCollisionOption::FailIfExists)
            .get();
    auto work = MediaTranscoder().PrepareFileTranscodeAsync(file, output, profile).get();
    if (!work.CanTranscode())
        throw hresult_error(E_FAIL, L"Test encoder unavailable");
    work.TranscodeAsync().get();
    return output;
}
int main(int argc, char **argv)
try
{
    if (argc != 3 || (std::string(argv[1]) != "baseline" && std::string(argv[1]) != "optional"))
        return 4;
    if (std::filesystem::exists("400.wav") || std::filesystem::exists("2400.wav") ||
        std::filesystem::exists("positions.csv") || std::filesystem::exists("audio.csv"))
        return 5;
    std::string format = argv[2];
    if (format != "wav" && format != "flac" && format != "mp3" && format != "m4a")
        return 5;
    init_apartment(apartment_type::multi_threaded);
    LARGE_INTEGER freq;
    QueryPerformanceFrequency(&freq);
    const bool use = std::string(argv[1]) == "optional";
    if (use)
    {
        com_ptr<::IInspectable> effect;
        check_hresult(
            RoActivateInstance(static_cast<HSTRING>(get_abi(hstring(L"WidgetRailProbe.Meter"))), effect.put()));
        printf("activation=%d\n", effect != nullptr);
    }
    std::atomic<unsigned> failed = 0;
    std::atomic<int> error = 0;
    std::array<MediaPlayer, 2> players;
    auto start = ticks();
    for (unsigned i = 0; i < 2; i++)
    {
        auto &p = players[i];
        p.AutoPlay(false);
        p.IsMuted(true);
        p.Volume(0.);
        p.CommandManager().IsEnabled(false);
        p.SystemMediaTransportControls().IsEnabled(false);
        p.MediaFailed([&](auto const &, MediaPlayerFailedEventArgs const &e) {
            failed++;
            error = e.ExtendedErrorCode().value;
        });
        auto file = makeSource(i ? 2400 : 400, format);
        if (use)
        {
            PropertySet properties;
            properties.Insert(L"channel", box_value(i));
            p.AddAudioEffect(L"WidgetRailProbe.Meter", true, properties);
        }
        p.Source(MediaPlaybackItem(MediaSource::CreateFromStorageFile(file)));
    }
    Envelope output[2];
    std::ofstream log("positions.csv");
    log << "ms,state0,ms0,reads0,level0,state1,ms1,reads1,level1,privateKiB\n";
    long long cost = cpu();
    start = ticks();
    for (auto &p : players)
        p.Play();
    bool pause = false, seek = false, play = false;
    size_t peak = 0;
    while (!failed)
    {
        auto t = (ticks() - start) * 1000 / freq.QuadPart;
        if (t >= 5200)
            break;
        if (t >= 1900 && !pause)
        {
            players[0].Pause();
            pause = true;
        }
        if (t >= 2350 && !seek)
        {
            output[0].from = MeterResults(0)->count.load();
            players[0].PlaybackSession().Position(4050ms);
            seek = true;
        }
        if (t >= 2700 && !play)
        {
            players[0].Play();
            play = true;
        }
        log << t;
        for (unsigned i = 0; i < 2; i++)
        {
            auto s = players[i].PlaybackSession();
            auto state = s.PlaybackState();
            auto position = s.Position().count() / 10000;
            auto count = MeterResults(i)->count.load(std::memory_order_acquire);
            log << "," << int(state) << "," << position << "," << count << ","
                << output[i].read(*MeterResults(i), count, position, state == MediaPlaybackState::Playing, t);
        }
        auto bytes = memory();
        peak = std::max(peak, bytes);
        log << "," << bytes << "\n";
        Sleep(20);
    }
    printf("cpu_ms=%.2f peak_private_kib=%zu failures=%u hr=%x\n", (cpu() - cost) / 10000., peak, failed.load(),
           error.load());
    std::ofstream results("audio.csv");
    results << "track,ms,pts,cost_us,frames,rms,low,high\n";
    for (unsigned i = 0; i < 2; i++)
    {
        auto &p = players[i];
        p.Pause();
        p.Close();
        auto r = MeterResults(i);
        auto n = r->count.load();
        printf("slot=%u reads=%u errors=%u discards=%u callbacks=%u\n", i, n, r->failed.load(), r->discarded.load(),
               r->received.load());
        for (unsigned j = 0; j < n; j++)
        {
            auto v = r->values[j];
            results << i << "," << (v.when - start) * 1000 / freq.QuadPart << "," << v.offset << ","
                    << v.cost * 1.e6 / freq.QuadPart << "," << v.frames << "," << v.rms << "," << v.low << "," << v.high
                    << "\n";
        }
    }
    return failed ? 3 : 0;
}
catch (hresult_error const &err)
{
    printf("hr=%x %ls\n", err.code().value, err.message().c_str());
    return 2;
}
