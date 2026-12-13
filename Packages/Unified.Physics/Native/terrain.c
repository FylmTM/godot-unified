#include "box3d/box3d.h"
#include "terrain.h"
#include "platform.h"

#include <stdlib.h>
#include <string.h>

void release_terrain(terrain* item) {
    if (b3AtomicFetchAddInt(&item->references, -1) == 1) {
        b3DestroyMesh(item->data);
        free(item);
    }
}

void clear_terrain(terrain_list* meshes) {
    for (int i = 0; i < meshes->count; ++i) {
        release_terrain(meshes->data[i]);
    }
    meshes->count = 0;
}

void copy_terrain(terrain_list* dst, const terrain_list* src) {
    size_t size = src->count * sizeof(terrain_ref);
    if (dst->count == src->count && (!size || !memcmp(dst->data, src->data, size))) {
        return;
    }
    clear_terrain(dst);
    b3Array_Resize(*dst, src->count);
    for (int i = 0; i < src->count; ++i) {
        dst->data[i] = src->data[i];
        b3AtomicFetchAddInt(&dst->data[i]->references, 1);
    }
}

// Use the pinned keyframe writer with only its geometry indexing replaced.
// Its b3Recording argument is the first member of our catalog. Mesh slots
// precede the hull registry so immutable meshes need no hashing or copying.
static uint32_t mesh_slot(b3Recording* rec, const b3MeshData* data) {
    geometry* catalog = (geometry*)rec;
    terrain_list* meshes = &catalog->meshes;
    int slot = catalog->cursor;
    if (slot < 0 || slot >= meshes->count || meshes->data[slot]->data != data) {
        catalog->cursor = -1;
        return UINT32_MAX;
    }
    return (uint32_t)catalog->cursor++;
}

static uint32_t hull_slot(b3Recording* rec, const b3HullData* hull) {
    return (uint32_t)((geometry*)rec)->meshes.count + b3RecInternHull(rec, hull);
}

#define b3RecInternMesh mesh_slot
#define b3RecInternHull hull_slot
#define b3SerializeWorld up_write_keyframe
#define b3DeserializeIntoShell up_read_keyframe
#include "world_snapshot.c"
#undef b3DeserializeIntoShell
#undef b3SerializeWorld
#undef b3RecInternHull
#undef b3RecInternMesh

int save_geometry(b3World* world, b3RecBuffer* bytes, geometry* catalog) {
    catalog->cursor = 0;
    int size = up_write_keyframe(world, bytes, &catalog->hulls);
    return size > 0 && catalog->cursor == catalog->meshes.count;
}
