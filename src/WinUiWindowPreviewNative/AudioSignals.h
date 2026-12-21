#pragma once
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <numbers>

// Independent of Media Foundation so arbitrary packet sizes, gaps and stereo
// cancellation can be tested without a sound device. No samples leave this class.
namespace wrail::audio
{
    struct Levels
    {
        float rms{}, peak{};
        float bands[16]{};
    };
    static_assert(sizeof(Levels) == 18 * sizeof(float));

    class Analyzer
    {
        static constexpr unsigned Size = 2048;
        static constexpr double Tau = 2 * std::numbers::pi;
        struct Complex { float re, im; };
        std::array<Complex, Size> scratch{};
        std::array<Complex, Size / 2> roots{};
        std::array<unsigned, Size> reversed{};
        std::array<unsigned, Size / 2> bucket{};
        std::array<float, Size> window{};
        std::array<float, Size> left{}, right{};
        unsigned rate{}, channels{}, count{}, length{};
        double energy{}, normalization{};
        float peak{};
        int64_t start{};

        void Spectrum(const float* data, Levels& levels) noexcept
        {
            // Radix-2 transform with precomputed bit reversal and twiddles.
            for (unsigned i = 0; i < Size; ++i)
                scratch[reversed[i]] = {i < length ? data[i] * window[i] : 0.f, 0.f};
            for (unsigned half = 1; half < Size; half *= 2)
            {
                for (unsigned base = 0; base < Size; base += half * 2)
                {
                    for (unsigned i = 0; i < half; ++i)
                    {
                        auto a = scratch[base + i];
                        auto b = scratch[base + i + half];
                        auto w = roots[i * (Size / 2 / half)];
                        float re = b.re * w.re - b.im * w.im;
                        float im = b.re * w.im + b.im * w.re;
                        scratch[base + i] = {a.re + re, a.im + im};
                        scratch[base + i + half] = {a.re - re, a.im - im};
                    }
                }
            }
            for (unsigned i = 1; i < Size / 2; ++i)
            {
                auto v = scratch[i];
                levels.bands[bucket[i]] += v.re * v.re + v.im * v.im;
            }
        }

    public:
        Analyzer() noexcept
        {
            for (unsigned i = 0; i < Size; ++i)
                reversed[i] = (reversed[i / 2] >> 1) | ((i & 1) * (Size / 2));
            for (unsigned i = 0; i < Size / 2; ++i)
                roots[i] = {float(std::cos(Tau * i / Size)), float(-std::sin(Tau * i / Size))};
        }

        void Reset() noexcept { count = 0; peak = 0; energy = 0; }

        bool Configure(unsigned hz, unsigned channelCount) noexcept
        {
            Reset();
            length = 0;
            if (hz < 8000 || hz > 48000 || (channelCount != 1 && channelCount != 2)) return false;
            rate = hz;
            channels = channelCount;
            length = hz / 40;
            double power = 0;
            for (unsigned i = 0; i < length; ++i)
            {
                window[i] = float(.5 - .5 * std::cos(Tau * i / length));
                power += window[i] * window[i];
            }
            normalization = 2.0 / (power * Size * channels);
            // 16 logarithmic frequency bands. The outer two include the tails.
            constexpr unsigned edges[] = {60, 90, 130, 180, 250, 360, 510, 720, 1020,
                                          1450, 2050, 2900, 4100, 5800, 8200};
            for (unsigned i = 0; i < Size / 2; ++i)
                bucket[i] = unsigned(std::upper_bound(std::begin(edges), std::end(edges), i * hz / Size) - std::begin(edges));
            return true;
        }

        template<class Publish>
        void Feed(int64_t ticks, const float* pcm, unsigned frames, Publish publish) noexcept
        {
            if (!length || !pcm || ticks < 0 || ticks > INT64_MAX - 100000000 || frames > rate) return;
            if (count && std::abs(ticks - (start + int64_t(count) * 10000000 / rate)) > 20000) Reset();
            auto sample = [](float x) { return std::isfinite(x) ? std::clamp(x, -1.f, 1.f) : 0.f; };
            for (unsigned i = 0; i < frames; ++i)
            {
                if (!count) start = ticks + int64_t(i) * 10000000 / rate;
                auto a = left[count] = sample(*pcm++);
                auto b = right[count] = channels == 2 ? sample(*pcm++) : 0.f;
                energy += a * a + b * b;
                peak = std::max({peak, std::abs(a), std::abs(b)});
                if (++count != length) continue;
                Levels levels{};
                if (peak > 0)
                {
                    levels.rms = float(std::sqrt(energy / (length * channels)));
                    levels.peak = peak;
                    Spectrum(left.data(), levels);
                    if (channels == 2) Spectrum(right.data(), levels);
                    for (auto& v : levels.bands) v = float(std::min(1., std::sqrt(v * normalization)));
                }
                publish(start, levels);
                Reset();
            }
        }
    };
}
