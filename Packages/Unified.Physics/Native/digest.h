#pragma once

#include "physics_world.h"

// Combine fixed-width words and contiguous arrays of initialized, padding-free values.
static inline uint64_t mix(uint64_t hash, uint64_t value) {
    hash ^= value + UINT64_C(0x9E3779B97F4A7C15);
    return ((hash << 27) | (hash >> 37)) * UINT64_C(0x94D049BB133111EB);
}

static inline uint64_t mix_bytes(uint64_t hash, const void* values, size_t size) {
    return mix(hash, b3Hash64NonZero(values, (int)size));
}

uint64_t solver_digest(const b3World* world);
