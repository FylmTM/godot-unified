#pragma once

#include "world_snapshot.h"

// Shapes borrow their mesh. Snapshots and worlds each retain a reference to
// every live terrain, including when a predicted replacement reuses the slot.
typedef struct {
    b3AtomicInt references;
    int shape_index;
    uint64_t body;
    b3MeshData* data;
} terrain;

typedef terrain* terrain_ref;
b3DeclareArrayNative(terrain_ref);
typedef b3Array(terrain_ref) terrain_list;

typedef struct {
    b3Recording hulls;
    terrain_list meshes;
    int cursor;
} geometry;

void release_terrain(terrain* item);
void copy_terrain(terrain_list* dst, const terrain_list* src);
void clear_terrain(terrain_list* meshes);
int save_geometry(b3World* world, b3RecBuffer* bytes, geometry* catalog);
