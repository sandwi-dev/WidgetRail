#pragma once
#include <atomic>

// Bounded test trace of a generated signal. One writer per player,
// one reader. No captured PCM, endpoints or user media in this test.
struct Reading
{
    long long when, offset, cost;
    int frames;
    float rms, low, high;
};
struct Results
{
    std::atomic_uint received{}, count{}, discarded{}, failed{}, closed{};
    Reading values[2000];
};
static_assert(std::atomic_uint::is_always_lock_free);
