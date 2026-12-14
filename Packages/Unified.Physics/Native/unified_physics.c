#include "unified_physics.h"

#include "box3d/box3d.h"
#include "physics_world.h"
#include "body.h"
#include "terrain.h"
#include "digest.h"

#include <limits.h>
#include <math.h>
#include <stddef.h>
#include <stdlib.h>
#include <string.h>

_Static_assert(sizeof(up_body_def) == 96 && sizeof(up_state) == 60, "Body ABI changed");
_Static_assert(offsetof(up_body_def, locks) == 92, "Motion lock ABI changed");
_Static_assert(sizeof(up_event) == 24 && sizeof(up_hit) == 40, "Query ABI changed");

enum { EXIT, ENTER, STAY };

// Retain the entity IDs from entry. By exit either shape may be gone, even
// when the solver only detects the exit on the step following the removal.
typedef struct {
    uint64_t shape_a, shape_b;
    up_event event;
} pair;

b3DeclareArrayNative(pair);
b3DeclareArrayNative(up_event);
b3DeclareArrayNative(b3RegistrySlot);
b3DeclareArrayNative(uint16_t);

struct up_world {
    b3WorldId id;
    b3Array(pair) active;
    b3Array(up_event) events;
    b3Array(uint64_t) overlaps;
    b3Array(b3RegistrySlot) slots;
    b3Array(uint16_t) joint_epochs;
    terrain_list meshes;
};

struct up_snapshot {
    b3RecBuffer state;
    geometry catalog;
    b3Array(pair) active;
    b3Array(b3SensorEndTouchEvent) sensor_exits;
    b3Array(b3ContactEndTouchEvent) contact_exits;
    b3Array(uint16_t) joint_epochs;
};

static b3Vec3 vec(up_vec3 v) {
    return (b3Vec3){v.x, v.y, v.z};
}

static up_vec3 export_vec(b3Vec3 v) {
    return (up_vec3){v.x, v.y, v.z};
}

static b3Quat quat(up_quat q) {
    return (b3Quat){{q.x, q.y, q.z}, q.w};
}

up_world* up_create(up_vec3 gravity, int worker_count) {
    if (!b3IsValidVec3(vec(gravity)) || worker_count < 1 || worker_count > B3_MAX_WORKERS) {
        return NULL;
    }
    up_world* world = calloc(1, sizeof(*world));
    if (!world) {
        return NULL;
    }
    b3WorldDef def = b3DefaultWorldDef();
    def.workerCount = (uint32_t)worker_count;
    def.gravity = vec(gravity);
    world->id = b3CreateWorld(&def);
    if (B3_IS_NULL(world->id)) {
        free(world);
        return NULL;
    }
    return world;
}

void up_destroy(up_world* world) {
    if (world) {
        b3DestroyWorld(world->id);
        b3Array_Destroy(world->active);
        b3Array_Destroy(world->events);
        b3Array_Destroy(world->overlaps);
        b3Array_Destroy(world->slots);
        b3Array_Destroy(world->joint_epochs);
        clear_terrain(&world->meshes);
        b3Array_Destroy(world->meshes);
        free(world);
    }
}

// World indices are process-local. Only the slot and generation travel with a frame.
static bool resolve(const up_world* world, uint64_t handle, b3BodyId* id) {
    if (!world || (handle >> 16) > INT32_MAX) {
        return false;
    }
    *id = (b3BodyId){(int32_t)(handle >> 16), world->id.index1 - 1, (uint16_t)handle};
    return b3Body_IsValid(*id);
}

static uint64_t body_handle(b3BodyId body) {
    return ((uint64_t)body.index1 << 16) | body.generation;
}

static bool valid_body(const up_body_def* d, bool mesh) {
    if (!d || d->motion < 0 || d->motion > 2 || (d->locks & ~63) ||
        !b3IsValidVec3(vec(d->position)) || !b3IsValidQuat(quat(d->rotation))) {
        return false;
    }
    if (!isfinite(d->density) || d->density < 0 || (d->motion == b3_dynamicBody && d->density == 0) ||
        !isfinite(d->friction) || d->friction < 0 || !isfinite(d->restitution) || d->restitution < 0) {
        return false;
    }
    if (mesh) {
        return d->motion == b3_staticBody && !d->sensor;
    }
    up_vec3 size = d->size;
    if (!b3IsValidVec3(vec(size)) || size.x < 0.001f) {
        return false;
    }
    switch (d->shape) {
        case 0: return true;
        case 1: return size.y >= 0.001f && size.z >= 0.001f;
        case 2: return size.y > 0.5f * B3_MIN_CAPSULE_LENGTH;
        default: return false;
    }
}

static uint64_t create_body(up_world* world, const up_body_def* def, terrain* mesh, const b3HullData* hull) {
    b3BodyDef bd = b3DefaultBodyDef();
    bd.type = (b3BodyType)def->motion;
    bd.position = vec(def->position);
    bd.rotation = quat(def->rotation);
    bd.isEnabled = def->enabled != 0;
    int locks = def->locks;
    bd.motionLocks = (b3MotionLocks){locks & 1, locks & 2, locks & 4, locks & 8, locks & 16, locks & 32};
    b3BodyId body = b3CreateBody(world->id, &bd);
    if (B3_IS_NULL(body)) {
        return 0;
    }
    b3ShapeDef sd = b3DefaultShapeDef();
    sd.density = def->density;
    sd.baseMaterial.friction = def->friction;
    sd.baseMaterial.restitution = def->restitution;
    // The integer material tag survives snapshots and is returned by raycasts.
    sd.baseMaterial.userMaterialId = def->entity;
    sd.filter.categoryBits = def->category;
    sd.filter.maskBits = def->mask;
    sd.isSensor = def->sensor != 0;
    sd.enableContactEvents = true;
    sd.enableSensorEvents = true;
    up_vec3 size = def->size;
    b3ShapeId shape;
    if (mesh) {
        shape = b3CreateMeshShape(body, &sd, mesh->data, b3Vec3_one);
        mesh->shape_index = shape.index1;
    } else if (hull) {
        shape = b3CreateHullShape(body, &sd, hull);
    } else if (def->shape == 0) {
        b3Sphere sphere = {{0}, size.x};
        shape = b3CreateSphereShape(body, &sd, &sphere);
    } else if (def->shape == 1) {
        b3BoxHull box = b3MakeBoxHull(size.x, size.y, size.z);
        shape = b3CreateHullShape(body, &sd, &box.base);
    } else {
        b3Capsule capsule = {{0, -size.y, 0}, {0, size.y, 0}, size.x};
        shape = b3CreateCapsuleShape(body, &sd, &capsule);
    }
    if (B3_IS_NULL(shape)) {
        b3DestroyBody(body);
        return 0;
    }
    return body_handle(body);
}

uint64_t up_add(up_world* world, const up_body_def* def) {
    return world && valid_body(def, false) ? create_body(world, def, NULL, NULL) : 0;
}

uint64_t up_add_hull(up_world* world, const up_body_def* def, const up_vec3* vertices, int vertex_count) {
    // At most 3V - 6 edges. Keep that below the solver's 128-edge limit without simplifying the input.
    if (!world || !valid_body(def, true) || !vertices || vertex_count < 4 || vertex_count > 44) {
        return 0;
    }
    b3Vec3 points[44];
    for (int i = 0; i < vertex_count; ++i) {
        points[i] = vec(vertices[i]);
        if (!b3IsValidVec3(points[i])) {
            return 0;
        }
    }
    b3HullData* hull = b3CreateHull(points, vertex_count, vertex_count);
    if (!hull) {
        return 0;
    }
    uint64_t id = create_body(world, def, NULL, hull);
    b3DestroyHull(hull);
    return id;
}

uint64_t up_add_mesh(up_world* world, const up_body_def* def, const up_vec3* vertices, int vertex_count,
                     const int32_t* indices, int index_count) {
    if (!world || !valid_body(def, true) || !vertices || vertex_count < 3 || !indices || index_count < 3 || index_count % 3) {
        return 0;
    }
    for (int i = 0; i < vertex_count; ++i) {
        if (!b3IsValidVec3(vec(vertices[i]))) {
            return 0;
        }
    }
    for (int i = 0; i < index_count; ++i) {
        if (indices[i] < 0 || indices[i] >= vertex_count) {
            return 0;
        }
    }
    // b3CreateMesh makes private copies before building the triangle tree.
    b3MeshDef md = {
        .vertices = (b3Vec3*)vertices, .vertexCount = vertex_count,
        .indices = (int32_t*)indices, .triangleCount = index_count / 3,
        .identifyEdges = true
    };
    b3MeshData* data = b3CreateMesh(&md, NULL, 0);
    if (!data || data->triangleCount != md.triangleCount) {
        if (data) {
            b3DestroyMesh(data);
        }
        return 0;
    }
    terrain* item = calloc(1, sizeof(*item));
    if (!item) {
        b3DestroyMesh(data);
        return 0;
    }
    item->references.value = 1;
    item->data = data;
    item->body = create_body(world, def, item, NULL);
    if (!item->body) {
        release_terrain(item);
        return 0;
    }
    // Keep the keyframe writer's shape order even after slot reuse. Pay for
    // reordering on terrain edits so each save is a single forward walk.
    terrain_list* meshes = &world->meshes;
    int i = meshes->count;
    b3Array_Push(*meshes, item);
    while (i > 0 && meshes->data[i - 1]->shape_index > item->shape_index) {
        meshes->data[i] = meshes->data[i - 1];
        --i;
    }
    meshes->data[i] = item;
    return item->body;
}

int up_remove(up_world* world, uint64_t body) {
    b3BodyId id;
    if (!resolve(world, body, &id)) {
        return 0;
    }
    terrain_list* meshes = &world->meshes;
    bool check_mesh = meshes->count && b3Body_GetType(id) == b3_staticBody;
    b3DestroyBody(id);
    if (check_mesh) {
        for (int i = 0; i < meshes->count; ++i) {
            if (meshes->data[i]->body == body) {
                release_terrain(meshes->data[i]);
                --meshes->count;
                memmove(meshes->data + i, meshes->data + i + 1, (meshes->count - i) * sizeof(terrain_ref));
                break;
            }
        }
    }
    return 1;
}

int up_read(up_world* world, uint64_t body, up_state* state) {
    b3BodyId id;
    if (!state || !resolve(world, body, &id)) {
        return 0;
    }
    b3Quat q = b3Body_GetRotation(id);
    state->position = export_vec(b3Body_GetPosition(id));
    state->rotation = (up_quat){q.v.x, q.v.y, q.v.z, q.s};
    state->linear = export_vec(b3Body_GetLinearVelocity(id));
    state->angular = export_vec(b3Body_GetAngularVelocity(id));
    state->enabled = b3Body_IsEnabled(id);
    state->awake = b3Body_IsAwake(id);
    return 1;
}

int up_pose(up_world* world, uint64_t body, up_vec3 position, up_quat rotation) {
    b3BodyId id;
    if (!resolve(world, body, &id) || !b3IsValidVec3(vec(position)) || !b3IsValidQuat(quat(rotation))) {
        return 0;
    }
    b3Body_SetTransform(id, vec(position), quat(rotation));
    return 1;
}

int up_velocity(up_world* world, uint64_t body, up_vec3 linear, up_vec3 angular) {
    b3BodyId id;
    if (!resolve(world, body, &id) || !b3IsValidVec3(vec(linear)) || !b3IsValidVec3(vec(angular)) ||
        b3Body_GetType(id) == b3_staticBody || !b3Body_IsEnabled(id)) {
        return 0;
    }
    b3Body_SetLinearVelocity(id, vec(linear));
    b3Body_SetAngularVelocity(id, vec(angular));
    return 1;
}

int up_enabled(up_world* world, uint64_t body, int enabled) {
    b3BodyId id;
    if (!resolve(world, body, &id)) {
        return 0;
    }
    if (enabled) {
        b3Body_Enable(id);
    } else {
        b3Body_Disable(id);
    }
    return 1;
}

int up_awake(up_world* world, uint64_t body, int awake) {
    b3BodyId id;
    if (!resolve(world, body, &id) || b3Body_GetType(id) == b3_staticBody || !b3Body_IsEnabled(id)) {
        return 0;
    }
    b3Body_SetAwake(id, awake != 0);
    return 1;
}

int up_filter(up_world* world, uint64_t body, uint64_t category, uint64_t mask) {
    b3BodyId id;
    b3ShapeId shape;
    if (!resolve(world, body, &id) || b3Body_GetShapes(id, &shape, 1) != 1) {
        return 0;
    }
    b3Shape_SetFilter(shape, (b3Filter){.categoryBits = category, .maskBits = mask}, true);
    return 1;
}

int up_gravity_scale(up_world* world, uint64_t body, float scale) {
    b3BodyId id;
    if (!resolve(world, body, &id) || !isfinite(scale) || b3Body_GetType(id) != b3_dynamicBody) {
        return 0;
    }
    b3Body_SetGravityScale(id, scale);
    if (b3Body_IsEnabled(id)) {
        b3Body_SetAwake(id, true);
    }
    return 1;
}

int up_mass(up_world* world, uint64_t body, float* mass) {
    b3BodyId id;
    if (!mass || !resolve(world, body, &id)) {
        return 0;
    }
    *mass = b3Body_GetMass(id);
    return 1;
}

int up_point(up_world* world, uint64_t body, up_vec3 point, int operation, up_vec3* result) {
    b3BodyId id;
    if (!result || !resolve(world, body, &id) || !b3IsValidVec3(vec(point))) {
        return 0;
    }
    switch (operation) {
        case 0: *result = export_vec(b3Body_GetWorldPoint(id, vec(point))); break;
        case 1: *result = export_vec(b3Body_GetLocalPoint(id, vec(point))); break;
        case 2: *result = export_vec(b3Body_GetWorldPointVelocity(id, vec(point))); break;
        default: return 0;
    }
    return b3IsValidVec3(vec(*result));
}

int up_force(up_world* world, uint64_t body, up_vec3 force, int impulse) {
    b3BodyId id;
    if (!resolve(world, body, &id) || !b3IsValidVec3(vec(force)) || b3Body_GetType(id) != b3_dynamicBody || !b3Body_IsEnabled(id)) {
        return 0;
    }
    if (impulse) {
        b3Body_ApplyLinearImpulseToCenter(id, vec(force), true);
    } else {
        b3Body_ApplyForceToCenter(id, vec(force), true);
    }
    return 1;
}

int up_force_at(up_world* world, uint64_t body, up_vec3 force, up_vec3 point, int impulse) {
    b3BodyId id;
    if (!resolve(world, body, &id) || !b3IsValidVec3(vec(force)) || !b3IsValidVec3(vec(point)) ||
        b3Body_GetType(id) != b3_dynamicBody || !b3Body_IsEnabled(id)) {
        return 0;
    }
    if (impulse) {
        b3Body_ApplyLinearImpulse(id, vec(force), vec(point), true);
    } else {
        b3Body_ApplyForce(id, vec(force), vec(point), true);
    }
    return 1;
}

// A frequently dropped and re-grabbed object can wrap a solver generation in
// one session. Store the upper 16 bits only once a slot actually wraps.
static uint16_t joint_epoch(const up_world* world, int index) {
    return index < world->joint_epochs.count ? world->joint_epochs.data[index] : 0;
}

static bool resolve_joint(const up_world* world, uint64_t handle, b3JointId* id) {
    uint32_t slot = (uint32_t)(handle >> 32);
    if (!world || slot == 0 || slot > INT32_MAX || (uint16_t)(handle >> 16) != joint_epoch(world, (int)slot - 1)) {
        return false;
    }
    *id = (b3JointId){(int32_t)slot, world->id.index1 - 1, (uint16_t)handle};
    return b3Joint_IsValid(*id);
}

enum { WELD, HINGE, SLIDER, SOCKET, DISTANCE, FILTER };

uint64_t up_joint(up_world* world, uint64_t body_a, uint64_t body_b, const up_joint_def* def) {
    b3BodyId a, b;
    if (!def || body_a == body_b || !resolve(world, body_a, &a) || !resolve(world, body_b, &b) ||
        !b3Body_IsEnabled(a) || !b3Body_IsEnabled(b) ||
        (b3Body_GetType(a) != b3_dynamicBody && b3Body_GetType(b) != b3_dynamicBody) ||
        !b3IsValidVec3(vec(def->pivot)) || !b3IsValidVec3(vec(def->axis)) ||
        !isfinite(def->lower) || !isfinite(def->upper) || def->lower > def->upper ||
        !isfinite(def->hertz) || def->hertz < 0 || !isfinite(def->damping) || def->damping < 0) {
        return 0;
    }
    b3WeldJointDef weld = b3DefaultWeldJointDef();
    b3JointDef base = weld.base;
    base.bodyIdA = a;
    base.bodyIdB = b;
    base.collideConnected = false;
    if (def->kind == WELD) {
        base.localFrameA.p = b3Body_GetLocalPoint(a, b3Body_GetPosition(b));
        base.localFrameA.q = b3InvMulQuat(b3Body_GetRotation(a), b3Body_GetRotation(b));
    } else if (def->kind == DISTANCE) {
        base.localFrameA.p = b3Body_GetLocalPoint(a, vec(def->pivot));
        base.localFrameB.p = b3Body_GetLocalPoint(b, vec(def->axis));
    } else if (def->kind != FILTER) {
        // Build coincident frames. Sliders travel on local X, hinges and sockets twist around Z.
        b3Vec3 axis = b3Normalize(vec(def->axis));
        if (!b3IsNormalized(axis)) {
            return 0;
        }
        b3Quat q = b3ComputeQuatBetweenUnitVectors(def->kind == SLIDER ? b3Vec3_axisX : b3Vec3_axisZ, axis);
        base.localFrameA.p = b3Body_GetLocalPoint(a, vec(def->pivot));
        base.localFrameB.p = b3Body_GetLocalPoint(b, vec(def->pivot));
        base.localFrameA.q = b3InvMulQuat(b3Body_GetRotation(a), q);
        base.localFrameB.q = b3InvMulQuat(b3Body_GetRotation(b), q);
    }

    b3JointId joint;
    switch (def->kind) {
        case WELD:
            weld.base = base;
            joint = b3CreateWeldJoint(world->id, &weld);
            break;
        case HINGE: {
            b3RevoluteJointDef hinge = b3DefaultRevoluteJointDef();
            hinge.base = base;
            hinge.enableLimit = def->limited;
            hinge.lowerAngle = def->lower;
            hinge.upperAngle = def->upper;
            hinge.enableSpring = def->hertz > 0;
            hinge.hertz = def->hertz;
            hinge.dampingRatio = def->damping;
            joint = b3CreateRevoluteJoint(world->id, &hinge);
            break;
        }
        case SLIDER: {
            b3PrismaticJointDef slider = b3DefaultPrismaticJointDef();
            slider.base = base;
            slider.enableLimit = def->limited;
            slider.lowerTranslation = def->lower;
            slider.upperTranslation = def->upper;
            slider.enableSpring = def->hertz > 0;
            slider.hertz = def->hertz;
            slider.dampingRatio = def->damping;
            joint = b3CreatePrismaticJoint(world->id, &slider);
            break;
        }
        case SOCKET: {
            if (!isfinite(def->swing) || def->swing > B3_PI * 0.5f) {
                return 0;
            }
            b3SphericalJointDef socket = b3DefaultSphericalJointDef();
            socket.base = base;
            socket.enableTwistLimit = def->limited;
            socket.lowerTwistAngle = def->lower;
            socket.upperTwistAngle = def->upper;
            socket.enableConeLimit = def->swing >= 0;
            socket.coneAngle = socket.enableConeLimit ? def->swing : 0;
            socket.enableSpring = def->hertz > 0;
            socket.hertz = def->hertz;
            socket.dampingRatio = def->damping;
            joint = b3CreateSphericalJoint(world->id, &socket);
            break;
        }
        case DISTANCE: {
            if (!isfinite(def->length) || def->length <= 0) {
                return 0;
            }
            b3DistanceJointDef distance = b3DefaultDistanceJointDef();
            distance.base = base;
            distance.length = def->length;
            distance.enableSpring = def->hertz > 0;
            distance.hertz = def->hertz;
            distance.dampingRatio = def->damping;
            joint = b3CreateDistanceJoint(world->id, &distance);
            break;
        }
        case FILTER: {
            b3FilterJointDef filter = b3DefaultFilterJointDef();
            filter.base = base;
            joint = b3CreateFilterJoint(world->id, &filter);
            break;
        }
        default: return 0;
    }
    if (B3_IS_NULL(joint)) {
        return 0;
    }
    b3Joint_WakeBodies(joint);
    int index = joint.index1 - 1;
    if (joint.generation == 0) {
        while (world->joint_epochs.count <= index) {
            b3Array_Push(world->joint_epochs, 0);
        }
        ++world->joint_epochs.data[index];
    }
    return ((uint64_t)joint.index1 << 32) | ((uint64_t)joint_epoch(world, index) << 16) | joint.generation;
}

int up_valid_joint(up_world* world, uint64_t joint, uint64_t body_a, uint64_t body_b) {
    b3JointId id;
    return resolve_joint(world, joint, &id) &&
        body_handle(b3Joint_GetBodyA(id)) == body_a && body_handle(b3Joint_GetBodyB(id)) == body_b;
}

int up_joint_load(up_world* world, uint64_t joint, float* force, float* torque) {
    b3JointId id;
    if (!force || !torque || !resolve_joint(world, joint, &id)) {
        return 0;
    }
    *force = b3Length(b3Joint_GetConstraintForce(id));
    *torque = b3Length(b3Joint_GetConstraintTorque(id));
    return isfinite(*force) && isfinite(*torque);
}

int up_drive(up_world* world, uint64_t joint, float speed, float maximum) {
    b3JointId id;
    if (!isfinite(speed) || !isfinite(maximum) || maximum < 0 || !resolve_joint(world, joint, &id)) {
        return 0;
    }
    switch (b3Joint_GetType(id)) {
        case b3_revoluteJoint:
            b3RevoluteJoint_SetMaxMotorTorque(id, maximum);
            b3RevoluteJoint_SetMotorSpeed(id, speed);
            b3RevoluteJoint_EnableMotor(id, maximum > 0);
            break;
        case b3_prismaticJoint:
            b3PrismaticJoint_SetMaxMotorForce(id, maximum);
            b3PrismaticJoint_SetMotorSpeed(id, speed);
            b3PrismaticJoint_EnableMotor(id, maximum > 0);
            break;
        default: return 0;
    }
    b3Joint_WakeBodies(id);
    return 1;
}

int up_travel(up_world* world, uint64_t joint, float* value) {
    b3JointId id;
    if (!value || !resolve_joint(world, joint, &id)) {
        return 0;
    }
    switch (b3Joint_GetType(id)) {
        case b3_revoluteJoint: *value = b3RevoluteJoint_GetAngle(id); break;
        case b3_prismaticJoint: *value = b3PrismaticJoint_GetTranslation(id); break;
        case b3_distanceJoint: *value = b3DistanceJoint_GetCurrentLength(id); break;
        default: return 0;
    }
    return isfinite(*value);
}

int up_release(up_world* world, uint64_t joint) {
    b3JointId id;
    if (!resolve_joint(world, joint, &id)) {
        return 0;
    }
    // Reconsider the previously suppressed pair even when both bodies are motionless.
    b3Joint_SetCollideConnected(id, true);
    b3DestroyJoint(id, true);
    return 1;
}

static int compare_id(uint64_t a, uint64_t b) {
    return (a > b) - (a < b);
}

static int compare_pair(const void* lhs, const void* rhs) {
    const pair* a = lhs;
    const pair* b = rhs;
    int first = compare_id(a->shape_a, b->shape_a);
    return first ? first : compare_id(a->shape_b, b->shape_b);
}

static int compare_event(const void* lhs, const void* rhs) {
    const up_event* a = lhs;
    const up_event* b = rhs;
    if (a->phase != b->phase) {
        return a->phase - b->phase;
    }
    if (a->sensor != b->sensor) {
        return a->sensor - b->sensor;
    }
    int first = compare_id(a->a, b->a);
    return first ? first : compare_id(a->b, b->b);
}

static pair key(b3ShapeId a, b3ShapeId b, bool sensor) {
    uint64_t x = ((uint64_t)a.index1 << 16) | a.generation;
    uint64_t y = ((uint64_t)b.index1 << 16) | b.generation;
    if (!sensor && x > y) {
        return (pair){.shape_a = y, .shape_b = x};
    }
    return (pair){.shape_a = x, .shape_b = y};
}

uint64_t up_digest(up_world* world) {
    const b3World* solver = b3GetWorldFromId(world->id);
    uint64_t hash = solver_digest(solver);
    _Static_assert(sizeof(pair) == 40, "Pair must have no padding");
    hash = mix_bytes(hash, world->active.data, world->active.count * sizeof(pair));
    hash = mix_bytes(hash, world->joint_epochs.data, world->joint_epochs.count * sizeof(uint16_t));
    // Exits reference old generations. Omit the process-local world index.
    int slot = solver->endEventArrayIndex;
    hash = mix(hash, solver->sensorEndEvents[slot].count);
    for (int i = 0; i < solver->sensorEndEvents[slot].count; ++i) {
        const b3SensorEndTouchEvent* e = solver->sensorEndEvents[slot].data + i;
        pair p = key(e->sensorShapeId, e->visitorShapeId, true);
        hash = mix(mix(hash, p.shape_a), p.shape_b);
    }
    hash = mix(hash, solver->contactEndEvents[slot].count);
    for (int i = 0; i < solver->contactEndEvents[slot].count; ++i) {
        const b3ContactEndTouchEvent* e = solver->contactEndEvents[slot].data + i;
        pair p = key(e->shapeIdA, e->shapeIdB, false);
        hash = mix(mix(hash, p.shape_a), p.shape_b);
    }
    return hash;
}

static void end_pair(up_world* world, b3ShapeId a, b3ShapeId b, bool sensor) {
    pair lookup = key(a, b, sensor);
    if (world->active.count > 0) {
        pair* old = bsearch(&lookup, world->active.data, world->active.count, sizeof(pair), compare_pair);
        if (old) {
            old->event.phase = EXIT;
        }
    }
}

static void begin_pair(up_world* world, b3ShapeId a, b3ShapeId b, bool sensor) {
    pair p = key(a, b, sensor);
    uint64_t x = b3Shape_GetSurfaceMaterial(a).userMaterialId;
    uint64_t y = b3Shape_GetSurfaceMaterial(b).userMaterialId;
    p.event = !sensor && x > y ? (up_event){y, x, 0, ENTER} : (up_event){x, y, sensor, ENTER};
    b3Array_Push(world->events, p.event);
    p.event.phase = STAY;
    b3Array_Push(world->active, p);
}

int up_step(up_world* world, float dt, int substeps) {
    if (!world || !isfinite(dt) || dt <= 0 || substeps < 1 || substeps > 128 || !isfinite(substeps / dt)) {
        return 0;
    }
    b3World_Step(world->id, dt, substeps);
    b3ContactEvents c = b3World_GetContactEvents(world->id);
    b3SensorEvents s = b3World_GetSensorEvents(world->id);
    // A sorted stream consisting entirely of stays is already the correct output
    // if no pair changed. Restore clears events, forcing a rebuild when required.
    if (!c.endCount && !s.endCount && !c.beginCount && !s.beginCount && world->events.count == world->active.count &&
        (!world->events.count || world->events.data[0].phase == STAY)) {
        return 1;
    }
    for (int i = 0; i < c.endCount; ++i) {
        end_pair(world, c.endEvents[i].shapeIdA, c.endEvents[i].shapeIdB, false);
    }
    for (int i = 0; i < s.endCount; ++i) {
        end_pair(world, s.endEvents[i].sensorShapeId, s.endEvents[i].visitorShapeId, true);
    }
    b3Array_Clear(world->events);
    int live = 0;
    for (int i = 0; i < world->active.count; ++i) {
        pair p = world->active.data[i];
        b3Array_Push(world->events, p.event);
        if (p.event.phase != EXIT) {
            world->active.data[live++] = p;
        }
    }
    world->active.count = live;
    for (int i = 0; i < c.beginCount; ++i) {
        begin_pair(world, c.beginEvents[i].shapeIdA, c.beginEvents[i].shapeIdB, false);
    }
    for (int i = 0; i < s.beginCount; ++i) {
        begin_pair(world, s.beginEvents[i].sensorShapeId, s.beginEvents[i].visitorShapeId, true);
    }
    if ((s.beginCount || c.beginCount) && world->active.count > 1) {
        qsort(world->active.data, world->active.count, sizeof(pair), compare_pair);
    }
    if (world->events.count > 1) {
        qsort(world->events.data, world->events.count, sizeof(up_event), compare_event);
    }
    return 1;
}

int up_events(up_world* world, const up_event** events) {
    if (!world || !events) {
        return -1;
    }
    *events = world->events.data;
    return world->events.count;
}

typedef struct {
    up_query_filter options;
    bool found;
    up_hit hit;
} ray_query;

static float ray_candidate(b3ShapeId shape, b3Pos point, b3Vec3 normal, float fraction, uint64_t entity,
                           int triangle, int child, void* context) {
    (void)triangle;
    (void)child;
    ray_query* query = context;
    if (entity == query->options.ignore || (!query->options.sensors && b3Shape_IsSensor(shape)) || fraction <= 0) {
        return 1;
    }
    if (!query->found || fraction < query->hit.fraction ||
        (fraction == query->hit.fraction && entity < query->hit.entity)) {
        query->hit = (up_hit){entity, export_vec(point), export_vec(normal), fraction};
        query->found = true;
    }
    // Clipping at the current fraction can hide an equal-distance hit.
    return 1;
}

static b3QueryFilter filter(up_query_filter options) {
    b3QueryFilter f = b3DefaultQueryFilter();
    f.categoryBits = options.category;
    f.maskBits = options.mask;
    return f;
}

int up_cast(up_world* world, up_vec3 origin, up_vec3 translation, float radius, up_query_filter options, up_hit* hit) {
    if (!world || !hit || !b3IsValidVec3(vec(origin)) || !b3IsValidVec3(vec(translation)) ||
        !isfinite(radius) || radius < 0 || b3LengthSquared(vec(translation)) == 0) {
        return 0;
    }
    ray_query query = {.options = options};
    if (radius == 0) {
        b3World_CastRay(world->id, vec(origin), vec(translation), filter(options), ray_candidate, &query);
    } else {
        b3ShapeProxy sphere = {&b3Vec3_zero, 1, radius};
        b3World_CastShape(world->id, vec(origin), &sphere, vec(translation), filter(options), ray_candidate, &query);
    }
    *hit = query.hit;
    return query.found;
}

typedef struct {
    up_world* world;
    up_query_filter options;
} overlap_query;

static bool overlap_candidate(b3ShapeId shape, void* context) {
    overlap_query* query = context;
    if (query->options.sensors || !b3Shape_IsSensor(shape)) {
        uint64_t entity = b3Shape_GetSurfaceMaterial(shape).userMaterialId;
        if (entity != query->options.ignore) {
            b3Array_Push(query->world->overlaps, entity);
        }
    }
    return true;
}

static int compare_entity(const void* lhs, const void* rhs) {
    return compare_id(*(const uint64_t*)lhs, *(const uint64_t*)rhs);
}

int up_overlap(up_world* world, up_vec3 center, float radius, up_query_filter options, uint64_t* entities, int capacity) {
    if (!world || !b3IsValidVec3(vec(center)) || !isfinite(radius) || radius <= 0 || capacity < 0 || (!entities && capacity)) {
        return -1;
    }
    b3Array_Clear(world->overlaps);
    b3ShapeProxy sphere = {&b3Vec3_zero, 1, radius};
    overlap_query query = {world, options};
    b3World_OverlapShape(world->id, vec(center), &sphere, filter(options), overlap_candidate, &query);
    int count = world->overlaps.count;
    if (count > 0 && count <= capacity) {
        memcpy(entities, world->overlaps.data, count * sizeof(*entities));
        qsort(entities, count, sizeof(*entities), compare_entity);
    }
    return count;
}

up_snapshot* up_snapshot_create(void) {
    return calloc(1, sizeof(up_snapshot));
}

void up_snapshot_destroy(up_snapshot* snapshot) {
    if (snapshot) {
        b3RecBufFree(&snapshot->state);
        b3FreeRegistry(&snapshot->catalog.hulls.registry);
        clear_terrain(&snapshot->catalog.meshes);
        b3Array_Destroy(snapshot->catalog.meshes);
        b3Array_Destroy(snapshot->active);
        b3Array_Destroy(snapshot->sensor_exits);
        b3Array_Destroy(snapshot->contact_exits);
        b3Array_Destroy(snapshot->joint_epochs);
        free(snapshot);
    }
}

#define COPY_ARRAY(dst, src) do { \
    b3Array_Resize((dst), (src).count); \
    if ((src).count) { \
        memcpy((dst).data, (src).data, (src).count * sizeof(*(src).data)); \
    } \
} while (0)

int up_snapshot_copy(const up_snapshot* src, up_snapshot* dst) {
    if (!src || !dst || src->state.size == 0) {
        return 0;
    }
    if (src == dst) {
        return 1;
    }
    dst->state.size = 0;
    b3RecBufAppend(&dst->state, src->state.data, src->state.size);
    b3FreeRegistry(&dst->catalog.hulls.registry);
    for (int i = 0; i < src->catalog.hulls.registry.entries.count; ++i) {
        const b3GeometryEntry* entry = &src->catalog.hulls.registry.entries.data[i];
        b3AppendGeometry(&dst->catalog.hulls.registry, entry->kind, entry->contentHash, entry->bytes, entry->byteCount);
    }
    copy_terrain(&dst->catalog.meshes, &src->catalog.meshes);
    COPY_ARRAY(dst->active, src->active);
    COPY_ARRAY(dst->sensor_exits, src->sensor_exits);
    COPY_ARRAY(dst->contact_exits, src->contact_exits);
    COPY_ARRAY(dst->joint_epochs, src->joint_epochs);
    return 1;
}

int up_save(up_world* world, up_snapshot* snapshot) {
    if (!world || !snapshot) {
        return 0;
    }
    b3World* solver = b3GetWorldFromId(world->id);
    snapshot->state.size = 0;
    // Keep repeated saves warm. Bound the number of obsolete hulls when shapes change.
    if (snapshot->catalog.hulls.registry.entries.count > solver->shapes.count) {
        b3FreeRegistry(&snapshot->catalog.hulls.registry);
    }
    copy_terrain(&snapshot->catalog.meshes, &world->meshes);
    if (!save_geometry(solver, &snapshot->state, &snapshot->catalog)) {
        snapshot->state.size = 0;
        return 0;
    }
    // A removal between steps can have a queued exit. The recorder saves only
    // the buffer index. Exits detected later still need the old pair's owners.
    int i = solver->endEventArrayIndex;
    COPY_ARRAY(snapshot->active, world->active);
    COPY_ARRAY(snapshot->sensor_exits, solver->sensorEndEvents[i]);
    COPY_ARRAY(snapshot->contact_exits, solver->contactEndEvents[i]);
    COPY_ARRAY(snapshot->joint_epochs, world->joint_epochs);
    return 1;
}

// Bytes are written in host order. Peers share a build, so structures copy as they are.
typedef struct {
    uint8_t* data;
    int capacity;
    int size;
} writer;

static void put(writer* out, const void* value, int size) {
    if (size > 0 && out->size <= out->capacity - size) {
        memcpy(out->data + out->size, value, (size_t)size);
    }
    out->size = out->size > INT_MAX - size ? INT_MAX : out->size + size;
}

static void put_int(writer* out, int value) {
    put(out, &value, sizeof(value));
}

#define PUT_ARRAY(out, array) do { \
    put_int((out), (array).count); \
    put((out), (array).data, (array).count * (int)sizeof(*(array).data)); \
} while (0)

enum { SNAPSHOT_FORMAT = 0x31535055 }; // UPS1

int up_snapshot_export(const up_snapshot* snapshot, uint8_t* bytes, int capacity) {
    if (!snapshot || snapshot->state.size == 0 || capacity < 0 || (!bytes && capacity)) {
        return -1;
    }
    writer out = {bytes, capacity, 0};
    put_int(&out, SNAPSHOT_FORMAT);
    put_int(&out, snapshot->state.size);
    put(&out, snapshot->state.data, snapshot->state.size);
    const terrain_list* meshes = &snapshot->catalog.meshes;
    put_int(&out, meshes->count);
    for (int i = 0; i < meshes->count; ++i) {
        const terrain* item = meshes->data[i];
        put_int(&out, item->shape_index);
        put(&out, &item->body, sizeof(item->body));
        put_int(&out, item->data->byteCount);
        put(&out, item->data, item->data->byteCount);
    }
    const b3GeometryRegistry* hulls = &snapshot->catalog.hulls.registry;
    put_int(&out, hulls->entries.count);
    for (int i = 0; i < hulls->entries.count; ++i) {
        const b3GeometryEntry* entry = &hulls->entries.data[i];
        put(&out, &entry->contentHash, sizeof(entry->contentHash));
        put_int(&out, entry->kind);
        put_int(&out, entry->byteCount);
        put(&out, entry->bytes, entry->byteCount);
    }
    PUT_ARRAY(&out, snapshot->active);
    PUT_ARRAY(&out, snapshot->sensor_exits);
    PUT_ARRAY(&out, snapshot->contact_exits);
    PUT_ARRAY(&out, snapshot->joint_epochs);
    return out.size == INT_MAX ? -1 : out.size;
}

typedef struct {
    const uint8_t* data;
    int size;
    int offset;
    bool ok;
} reader;

static const uint8_t* take(reader* in, int size) {
    if (!in->ok || size < 0 || size > in->size - in->offset) {
        in->ok = false;
        return NULL;
    }
    const uint8_t* at = in->data + in->offset;
    in->offset += size;
    return at;
}

static int take_int(reader* in) {
    int value = 0;
    const uint8_t* at = take(in, sizeof(value));
    if (at) {
        memcpy(&value, at, sizeof(value));
    }
    return value;
}

#define TAKE_ARRAY(in, array) do { \
    int count_ = take_int(in); \
    int bytes_ = count_ < 0 || count_ > INT_MAX / (int)sizeof(*(array).data) ? -1 : count_ * (int)sizeof(*(array).data); \
    const uint8_t* at_ = take((in), bytes_); \
    if (at_) { \
        b3Array_Resize((array), count_); \
        if (count_) { \
            memcpy((array).data, at_, (size_t)bytes_); \
        } \
    } \
} while (0)

int up_snapshot_import(up_snapshot* snapshot, const uint8_t* bytes, int size) {
    if (!snapshot || !bytes || size <= 0) {
        return 0;
    }
    reader in = {bytes, size, 0, true};
    snapshot->state.size = 0;
    b3FreeRegistry(&snapshot->catalog.hulls.registry);
    clear_terrain(&snapshot->catalog.meshes);
    if (take_int(&in) != SNAPSHOT_FORMAT) {
        return 0;
    }
    int state = take_int(&in);
    const uint8_t* keyframe = take(&in, state);
    if (!keyframe || state == 0) {
        return 0;
    }
    b3RecBufAppend(&snapshot->state, keyframe, state);
    int meshes = take_int(&in);
    for (int i = 0; in.ok && i < meshes; ++i) {
        int shape = take_int(&in);
        const uint8_t* body = take(&in, sizeof(uint64_t));
        int count = take_int(&in);
        const uint8_t* blob = take(&in, count);
        b3MeshData header;
        if (!blob || count < (int)sizeof(header)) {
            in.ok = false;
            break;
        }
        memcpy(&header, blob, sizeof(header));
        if (header.byteCount != count) {
            in.ok = false;
            break;
        }
        terrain* item = calloc(1, sizeof(*item));
        b3MeshData* data = b3Alloc(count);
        if (!item || !data) {
            free(item);
            if (data) {
                b3Free(data, count);
            }
            in.ok = false;
            break;
        }
        memcpy(data, blob, (size_t)count);
        item->references.value = 1;
        item->shape_index = shape;
        memcpy(&item->body, body, sizeof(item->body));
        item->data = data;
        b3Array_Push(snapshot->catalog.meshes, item);
    }
    int hulls = in.ok ? take_int(&in) : 0;
    for (int i = 0; in.ok && i < hulls; ++i) {
        const uint8_t* hash = take(&in, sizeof(uint64_t));
        int kind = take_int(&in);
        int count = take_int(&in);
        const uint8_t* blob = take(&in, count);
        if (!blob || kind != b3_geometryHull) {
            in.ok = false;
            break;
        }
        uint64_t content;
        memcpy(&content, hash, sizeof(content));
        b3AppendGeometry(&snapshot->catalog.hulls.registry, b3_geometryHull, content, blob, count);
    }
    TAKE_ARRAY(&in, snapshot->active);
    TAKE_ARRAY(&in, snapshot->sensor_exits);
    TAKE_ARRAY(&in, snapshot->contact_exits);
    TAKE_ARRAY(&in, snapshot->joint_epochs);
    if (!in.ok || in.offset != in.size) {
        snapshot->state.size = 0;
        return 0;
    }
    return 1;
}

int up_restore(up_world* world, const up_snapshot* snapshot) {
    if (!world || !snapshot || snapshot->state.size == 0) {
        return 0;
    }
    b3World* solver = b3GetWorldFromId(world->id);
    const b3GeometryRegistry* hulls = &snapshot->catalog.hulls.registry;
    const terrain_list* meshes = &snapshot->catalog.meshes;
    b3Array_Resize(world->slots, meshes->count + hulls->entries.count);
    for (int i = 0; i < meshes->count; ++i) {
        b3MeshData* mesh = meshes->data[i]->data;
        world->slots.data[i] = (b3RegistrySlot){b3_geometryMesh, mesh->byteCount, (uint8_t*)mesh};
    }
    for (int i = 0; i < hulls->entries.count; ++i) {
        const b3GeometryEntry* e = &hulls->entries.data[i];
        if (e->kind != b3_geometryHull) {
            return 0;
        }
        world->slots.data[meshes->count + i] = (b3RegistrySlot){e->kind, e->byteCount, e->bytes};
    }
    b3RecReader reader = {.slots = world->slots.data, .slotCount = world->slots.count};
    if (!b3DeserializeIntoShell(snapshot->state.data, snapshot->state.size, solver, &reader)) {
        return 0;
    }

    copy_terrain(&world->meshes, meshes);
    COPY_ARRAY(world->active, snapshot->active);
    COPY_ARRAY(world->joint_epochs, snapshot->joint_epochs);
    b3Array_Clear(world->events);
    b3Array_Clear(solver->bodyMoveEvents);
    // A force-sleep before the next step can mark the last move as "fell asleep".
    // Its event index belongs to the source world and the output buffer was discarded.
    for (int i = 0; i < solver->bodies.count; ++i) {
        solver->bodies.data[i].bodyMoveIndex = B3_NULL_INDEX;
    }
    b3Array_Clear(solver->sensorBeginEvents);
    b3Array_Clear(solver->contactBeginEvents);
    b3Array_Clear(solver->contactHitEvents);
    b3Array_Clear(solver->jointEvents);
    int slot = solver->endEventArrayIndex;
    b3Array_Clear(solver->sensorEndEvents[1 - slot]);
    b3Array_Clear(solver->contactEndEvents[1 - slot]);
    COPY_ARRAY(solver->sensorEndEvents[slot], snapshot->sensor_exits);
    COPY_ARRAY(solver->contactEndEvents[slot], snapshot->contact_exits);
    for (int i = 0; i < snapshot->sensor_exits.count; ++i) {
        b3SensorEndTouchEvent* e = &solver->sensorEndEvents[slot].data[i];
        e->sensorShapeId.world0 = e->visitorShapeId.world0 = solver->worldId;
    }
    for (int i = 0; i < snapshot->contact_exits.count; ++i) {
        b3ContactEndTouchEvent* e = &solver->contactEndEvents[slot].data[i];
        e->shapeIdA.world0 = e->shapeIdB.world0 = e->contactId.world0 = solver->worldId;
    }
    return 1;
}
