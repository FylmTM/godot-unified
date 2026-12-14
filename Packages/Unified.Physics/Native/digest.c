#include "digest.h"
#include "body.h"
#include "contact.h"
#include "island.h"
#include "joint.h"
#include "sensor.h"
#include "shape.h"
#include "solver_set.h"

#include <stddef.h>

// Keyframes contain pointers replaced by local registry indices, unused union storage,
// compiler padding and spare slots. Hash the corresponding live values before saving.
// RANGE covers adjacent scalar / vector fields through the last named member inclusive.
#define WORD(value) hash = mix(hash, (uint64_t)(value))
#define VALUE(value) hash = mix_bytes(hash, &(value), sizeof(value))
#define RANGE(type, ptr, first, last) hash = mix_bytes(hash, (const uint8_t*)(ptr) + offsetof(type, first), \
    offsetof(type, last) + sizeof((ptr)->last) - offsetof(type, first))
#define ARRAY(array) hash = mix_bytes(hash, (array).data, (array).count * sizeof(*(array).data))

_Static_assert(sizeof(b3BodySim) == 252 && sizeof(b3TreeNode) == 32 && sizeof(b3TreeProxy) == 24, "Check solver layouts");

static uint64_t pool(uint64_t hash, const b3IdPool* ids) {
    WORD(ids->nextIndex);
    ARRAY(ids->freeArray);
    return hash;
}

static uint64_t joint_simulations(uint64_t hash, const b3Array(b3JointSim)* joints) {
    WORD(joints->count);
    for (int i = 0; i < joints->count; ++i) {
        const b3JointSim* joint = joints->data + i;
        RANGE(b3JointSim, joint, jointId, localFrameB);
        RANGE(b3JointSim, joint, constraintHertz, constraintDampingRatio);
        RANGE(b3JointSim, joint, forceThreshold, fixedRotation);
        // Scratch masses, frames and springs are prepared again next step.
        switch (joint->type) {
            case b3_weldJoint:
                RANGE(b3WeldJoint, &joint->weldJoint, linearHertz, angularDampingRatio);
                RANGE(b3WeldJoint, &joint->weldJoint, linearImpulse, angularImpulse);
                break;
            case b3_revoluteJoint:
                RANGE(b3RevoluteJoint, &joint->revoluteJoint, linearImpulse, upperAngle);
                RANGE(b3RevoluteJoint, &joint->revoluteJoint, enableSpring, enableLimit);
                break;
            case b3_prismaticJoint:
                RANGE(b3PrismaticJoint, &joint->prismaticJoint, perpImpulse, upperTranslation);
                RANGE(b3PrismaticJoint, &joint->prismaticJoint, enableSpring, enableMotor);
                break;
            case b3_sphericalJoint:
                RANGE(b3SphericalJoint, &joint->sphericalJoint, linearImpulse, targetRotation);
                RANGE(b3SphericalJoint, &joint->sphericalJoint, enableSpring, enableTwistLimit);
                break;
            case b3_distanceJoint:
                RANGE(b3DistanceJoint, &joint->distanceJoint, length, motorImpulse);
                RANGE(b3DistanceJoint, &joint->distanceJoint, enableSpring, enableMotor);
                break;
            default: break; // Pair filters have only the common fields.
        }
    }
    return hash;
}

static uint64_t bodies(uint64_t hash, const b3World* world) {
    WORD(world->solverSets.count);
    for (int i = 0; i < world->solverSets.count; ++i) {
        const b3SolverSet* set = world->solverSets.data + i;
        WORD(set->setIndex);
        ARRAY(set->bodySims);
        WORD(set->bodyStates.count);
        for (int j = 0; j < set->bodyStates.count; ++j) {
            const b3BodyState* state = set->bodyStates.data + j;
            VALUE(state->linearVelocity);
            VALUE(state->angularVelocity);
            RANGE(b3BodyState, state, deltaPosition, deltaRotation);
        }
        hash = joint_simulations(hash, &set->jointSims);
        ARRAY(set->contactIndices);
        ARRAY(set->islandSims);
    }

    WORD(world->bodies.count);
    for (int i = 0; i < world->bodies.count; ++i) {
        const b3Body* body = world->bodies.data + i;
        WORD(body->generation);
        if (body->id == i) {
            RANGE(b3Body, body, setIndex, mass);
            WORD(body->flags);
            WORD(body->type);
        }
    }
    WORD(world->joints.count);
    for (int i = 0; i < world->joints.count; ++i) {
        const b3Joint* joint = world->joints.data + i;
        WORD(joint->generation);
        if (joint->jointId == i) {
            RANGE(b3Joint, joint, setIndex, islandIndex);
            WORD(joint->collideConnected);
        }
    }
    return hash;
}

static uint64_t shapes(uint64_t hash, const b3World* world) {
    WORD(world->shapes.count);
    for (int i = 0; i < world->shapes.count; ++i) {
        const b3Shape* shape = world->shapes.data + i;
        WORD(shape->generation);
        if (shape->id != i) {
            continue;
        }
        RANGE(b3Shape, shape, id, materialCount);
        VALUE(world->fatAABBs.data[i]);
        RANGE(b3SurfaceMaterial, &shape->material, friction, userMaterialId);
        RANGE(b3Filter, &shape->filter, categoryBits, groupIndex);
        WORD(shape->flags);
        // The solver hashes immutable geometry once at construction.
        switch (shape->type) {
            case b3_sphereShape: VALUE(shape->sphere); break;
            case b3_capsuleShape: VALUE(shape->capsule); break;
            case b3_hullShape: WORD(shape->hull->hash); break;
            case b3_meshShape:
                WORD(shape->mesh.data->hash);
                VALUE(shape->mesh.scale);
                break;
            default: return 0;
        }
    }
    return hash;
}

static uint64_t visitors(uint64_t hash, const b3Array(b3Visitor)* list) {
    WORD(list->count);
    for (int i = 0; i < list->count; ++i) {
        WORD(list->data[i].shapeId);
        WORD(list->data[i].generation);
    }
    return hash;
}

static uint64_t cache(uint64_t hash, const b3ContactCache* data, b3ShapeType visitor) {
    if (visitor == b3_hullShape) {
        VALUE(data->satCache);
    } else {
        const b3SimplexCache* simplex = &data->simplexCache;
        RANGE(b3SimplexCache, simplex, metric, count);
        hash = mix_bytes(hash, simplex->indexA, simplex->count);
        hash = mix_bytes(hash, simplex->indexB, simplex->count);
    }
    return hash;
}

static uint64_t contacts(uint64_t hash, const b3World* world) {
    WORD(world->sensors.count);
    for (int i = 0; i < world->sensors.count; ++i) {
        const b3Sensor* sensor = world->sensors.data + i;
        WORD(sensor->shapeId);
        hash = visitors(hash, &sensor->hits);
        hash = visitors(hash, &sensor->overlaps1);
        hash = visitors(hash, &sensor->overlaps2);
    }

    WORD(world->contacts.count);
    for (int i = 0; i < world->contacts.count; ++i) {
        const b3Contact* c = world->contacts.data + i;
        WORD(c->generation);
        if (c->contactId != i) {
            continue;
        }
        RANGE(b3Contact, c, setIndex, flags);
        RANGE(b3Contact, c, manifoldCount, friction);
        RANGE(b3Contact, c, restitution, tangentVelocity);
        for (int j = 0; j < c->manifoldCount; ++j) {
            const b3Manifold* m = c->manifolds + j;
            RANGE(b3Manifold, m, normal, pointCount);
            for (int k = 0; k < m->pointCount; ++k) {
                RANGE(b3ManifoldPoint, &m->points[k], anchorA, persisted);
            }
        }
        b3ShapeType other = world->shapes.data[c->shapeIdB].type;
        if (c->flags & b3_simMeshContact) {
            VALUE(c->meshContact.queryBounds);
            WORD(c->meshContact.triangleCache.count);
            for (int j = 0; j < c->meshContact.triangleCache.count; ++j) {
                const b3TriangleCache* triangle = c->meshContact.triangleCache.data + j;
                WORD(triangle->triangleIndex);
                if (other != b3_sphereShape) {
                    hash = cache(hash, &triangle->cache, other);
                }
            }
        } else if (world->shapes.data[c->shapeIdA].type == b3_hullShape) {
            hash = cache(hash, &c->convexContact.cache, other);
        }
    }
    return hash;
}

static uint64_t constraints(uint64_t hash, const b3World* world) {
    WORD(world->islands.count);
    for (int i = 0; i < world->islands.count; ++i) {
        const b3Island* island = world->islands.data + i;
        WORD(island->islandId);
        if (island->islandId == i) {
            WORD(island->setIndex);
            WORD(island->localIndex);
            WORD(island->constraintRemoveCount);
            ARRAY(island->bodies);
            ARRAY(island->contacts);
            ARRAY(island->joints);
        }
    }
    for (int i = 0; i < B3_GRAPH_COLOR_COUNT; ++i) {
        const b3GraphColor* color = world->constraintGraph.colors + i;
        hash = mix_bytes(hash, color->bodySet.bits, color->bodySet.blockCount * sizeof(uint64_t));
        hash = joint_simulations(hash, &color->jointSims);
        ARRAY(color->convexContacts);
        WORD(color->contacts.count);
        for (int j = 0; j < color->contacts.count; ++j) {
            const b3ContactSpec* spec = color->contacts.data + j;
            WORD(spec->contactId);
            WORD(spec->manifoldCount);
        }
    }
    return hash;
}

static uint64_t broad_phase(uint64_t hash, const b3BroadPhase* bp) {
    for (int i = 0; i < b3_bodyTypeCount; ++i) {
        const b3DynamicTree* tree = bp->trees + i;
        WORD(tree->pairFreeList);
        WORD(tree->proxyFreeList);
        WORD(tree->dfsOrdered);
        hash = mix_bytes(hash, tree->nodes, tree->nodeEnd * sizeof(b3TreeNode));
        hash = mix_bytes(hash, tree->parents, tree->nodeEnd * sizeof(int32_t));
        hash = mix_bytes(hash, tree->proxies, tree->proxyCapacity * sizeof(b3TreeProxy));
    }
    WORD(bp->pairSet.count);
    for (uint32_t i = 0; i < bp->pairSet.capacity; ++i) {
        const b3SetItem* item = bp->pairSet.items + i;
        if (item->hash) {
            WORD(i);
            WORD(item->key);
        }
    }
    return hash;
}

uint64_t solver_digest(const b3World* world) {
    // Apart from gravity the world settings are fixed by up_create and the solver revision.
    uint64_t hash = mix(UP_SOLVER_TAG, world->stepIndex);
    VALUE(world->gravity);
    VALUE(world->inv_h);
    VALUE(world->inv_dt);
    WORD(world->splitIslandId);
    hash = pool(hash, &world->bodyIdPool);
    hash = pool(hash, &world->shapeIdPool);
    hash = pool(hash, &world->contactIdPool);
    hash = pool(hash, &world->jointIdPool);
    hash = pool(hash, &world->islandIdPool);
    hash = pool(hash, &world->solverSetIdPool);
    hash = bodies(hash, world);
    hash = shapes(hash, world);
    hash = contacts(hash, world);
    hash = constraints(hash, world);
    return broad_phase(hash, &world->broadPhase);
}
