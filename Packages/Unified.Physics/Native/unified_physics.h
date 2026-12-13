#pragma once

#include <stdint.h>

#if defined(_WIN32) && defined(unified_physics_EXPORTS)
#define UP_API __declspec(dllexport)
#elif defined(_WIN32)
#define UP_API __declspec(dllimport)
#else
#define UP_API __attribute__((visibility("default")))
#endif

typedef struct up_world up_world;
typedef struct up_snapshot up_snapshot;
typedef struct { float x, y, z; } up_vec3;
typedef struct { float x, y, z, w; } up_quat;

typedef struct {
    uint64_t entity, category, mask;
    up_vec3 position;
    up_quat rotation;
    up_vec3 size; // sphere radius x, box half extents, Y capsule radius x and segment half length y
    float density, friction, restitution;
    int32_t motion; // 0 static, 1 kinematic, 2 dynamic
    int32_t shape; // 0 sphere, 1 box, 2 capsule
    int32_t sensor, enabled;
    int32_t locks; // bits 0..2 linear XYZ, 3..5 angular XYZ
} up_body_def;

typedef struct {
    up_vec3 position;
    up_quat rotation;
    up_vec3 linear, angular;
    int32_t awake, enabled;
} up_state;

typedef struct {
    uint64_t a, b; // sensor first, otherwise ascending entity IDs
    int32_t sensor, phase; // 0 exit, 1 enter, 2 stay
} up_event;

typedef struct {
    uint64_t entity;
    up_vec3 point, normal;
    float fraction;
} up_hit;

// Serialize create/destroy globally. Other calls are sequential per world.
// Supply one body per entity. Handles are local to a world and copies of that world.
// The worker count includes the caller (1..32). Restore keeps the destination's pool.
UP_API up_world* up_create(up_vec3 gravity, int worker_count);
UP_API void up_destroy(up_world* world);
UP_API uint64_t up_add(up_world* world, const up_body_def* def);
// Static solid terrain. Vertices and counterclockwise triangle indices are copied on creation.
UP_API uint64_t up_add_mesh(up_world* world, const up_body_def* def, const up_vec3* vertices, int vertex_count,
                            const int32_t* indices, int index_count);
UP_API int up_remove(up_world* world, uint64_t body);
UP_API int up_read(up_world* world, uint64_t body, up_state* state);
UP_API int up_pose(up_world* world, uint64_t body, up_vec3 position, up_quat rotation);
UP_API int up_velocity(up_world* world, uint64_t body, up_vec3 linear, up_vec3 angular);
UP_API int up_enabled(up_world* world, uint64_t body, int enabled);
UP_API int up_awake(up_world* world, uint64_t body, int awake);
UP_API int up_force(up_world* world, uint64_t body, up_vec3 force, int impulse);
// Preserve the current relative pose. Destroying either body releases the weld.
UP_API uint64_t up_weld(up_world* world, uint64_t body_a, uint64_t body_b);
UP_API int up_valid_joint(up_world* world, uint64_t joint, uint64_t body_a, uint64_t body_b);
UP_API int up_release(up_world* world, uint64_t joint);
UP_API int up_step(up_world* world, float dt, int substeps);
// Output is borrowed until step, restore or destruction. Order by phase, sensor, A, B.
// Two sensors can each observe the other. Exits refer to the original owners.
UP_API int up_events(up_world* world, const up_event** events);
// Casts ignore initial overlaps. Equal positive fractions favor the smaller entity ID.
UP_API int up_ray(up_world* world, up_vec3 origin, up_vec3 translation, uint64_t mask, int sensors, up_hit* hit);
UP_API int up_sphere_cast(up_world* world, up_vec3 origin, up_vec3 translation, float radius, uint64_t mask, int sensors, up_hit* hit);
// Return total matching count. Insufficient capacity leaves output untouched.
UP_API int up_overlap(up_world* world, up_vec3 center, float radius, uint64_t mask, int sensors, uint64_t* entities, int capacity);
// Caller-owned, reusable snapshots. Restored handles resolve in the destination world.
UP_API up_snapshot* up_snapshot_create(void);
UP_API void up_snapshot_destroy(up_snapshot* snapshot);
UP_API int up_snapshot_copy(const up_snapshot* src, up_snapshot* dst);
UP_API int up_save(up_world* world, up_snapshot* snapshot);
UP_API int up_restore(up_world* world, const up_snapshot* snapshot);
