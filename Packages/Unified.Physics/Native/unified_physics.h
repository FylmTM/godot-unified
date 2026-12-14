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
UP_API uint64_t up_add_hull(up_world* world, const up_body_def* def, const up_vec3* vertices, int vertex_count);
UP_API uint64_t up_add_mesh(up_world* world, const up_body_def* def, const up_vec3* vertices, int vertex_count,
                            const int32_t* indices, int index_count);
UP_API int up_remove(up_world* world, uint64_t body);
UP_API int up_read(up_world* world, uint64_t body, up_state* state);
UP_API int up_pose(up_world* world, uint64_t body, up_vec3 position, up_quat rotation);
UP_API int up_velocity(up_world* world, uint64_t body, up_vec3 linear, up_vec3 angular);
UP_API int up_enabled(up_world* world, uint64_t body, int enabled);
UP_API int up_awake(up_world* world, uint64_t body, int awake);
UP_API int up_filter(up_world* world, uint64_t body, uint64_t category, uint64_t mask);
UP_API int up_gravity_scale(up_world* world, uint64_t body, float scale);
UP_API int up_mass(up_world* world, uint64_t body, float* mass);
// 0 local to world, 1 world to local, 2 velocity at world point.
UP_API int up_point(up_world* world, uint64_t body, up_vec3 point, int operation, up_vec3* result);
UP_API int up_force(up_world* world, uint64_t body, up_vec3 force, int impulse);
UP_API int up_force_at(up_world* world, uint64_t body, up_vec3 force, up_vec3 point, int impulse);
typedef struct {
    int32_t kind, limited;
    up_vec3 pivot, axis; // distance joints use the two world anchors here
    float lower, upper, length, swing, hertz, damping;
} up_joint_def;
UP_API uint64_t up_joint(up_world* world, uint64_t body_a, uint64_t body_b, const up_joint_def* def);
UP_API int up_valid_joint(up_world* world, uint64_t joint, uint64_t body_a, uint64_t body_b);
UP_API int up_joint_load(up_world* world, uint64_t joint, float* force, float* torque);
UP_API int up_drive(up_world* world, uint64_t joint, float speed, float maximum);
UP_API int up_travel(up_world* world, uint64_t joint, float* value);
UP_API int up_release(up_world* world, uint64_t joint);
UP_API int up_step(up_world* world, float dt, int substeps);
// Output is borrowed until step, restore or destruction. Order by phase, sensor, A, B.
// Two sensors can each observe the other. Exits refer to the original owners.
UP_API int up_events(up_world* world, const up_event** events);
// Casts ignore initial overlaps. Equal positive fractions favor the smaller entity ID.
typedef struct {
    uint64_t mask, category, ignore;
    int32_t sensors;
} up_query_filter;
UP_API int up_cast(up_world* world, up_vec3 origin, up_vec3 translation, float radius, up_query_filter options, up_hit* hit);
// Return total matching count. Insufficient capacity leaves output untouched.
UP_API int up_overlap(up_world* world, up_vec3 center, float radius, up_query_filter options, uint64_t* entities, int capacity);
// Caller-owned, reusable snapshots. Restored handles resolve in the destination world.
UP_API up_snapshot* up_snapshot_create(void);
UP_API void up_snapshot_destroy(up_snapshot* snapshot);
UP_API int up_snapshot_copy(const up_snapshot* src, up_snapshot* dst);
UP_API int up_save(up_world* world, up_snapshot* snapshot);
UP_API int up_restore(up_world* world, const up_snapshot* snapshot);
// Write a saved world to bytes for a late joiner on the same build. Returns the size, writing only when it fits.
UP_API int up_snapshot_export(const up_snapshot* snapshot, uint8_t* bytes, int capacity);
// Read bytes written by up_snapshot_export. Returns 0 for a truncated or mismatched snapshot and leaves the snapshot
// unusable. Mesh and hull contents are not validated, so only load snapshots from the room's own referee.
UP_API int up_snapshot_import(up_snapshot* snapshot, const uint8_t* bytes, int size);
UP_API uint64_t up_digest(up_world* world);
