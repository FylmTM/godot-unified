// The ring holds complete States. A large table's unused item suffix is already zero in both
// States, except when the destination previously held a larger population. Always copy all slot
// generations, even after despawn_all. The portable image and checksum still see the whole block.
package sim

@(require) import "base:builtin"
@(require) import "base:intrinsics"
@(require) import "base:runtime"

@(private)
Item_Run :: struct {
	start, stride, capacity, water: int,
}

// Compile offsets once. Only direct fields of State qualify. Unions, arrays, nested values and
// small tables keep the ordinary copy path.
@(private)
item_runs :: proc($State: typeid) -> [dynamic]Item_Run {
	runs := make([dynamic]Item_Run)
	info, is_struct := runtime.type_info_base(type_info_of(State)).variant.(runtime.Type_Info_Struct)
	if !is_struct || .raw_union in info.flags do return runs
	for i in 0 ..< int(info.field_count) {
		fields, ok := table_fields_of(info.types[i])
		if !ok || fields.item_size * fields.capacity < 4096 do continue
		start := int(info.offsets[i])
		builtin.append(&runs, Item_Run{start, fields.item_size, fields.capacity, start + fields.high_water})
	}
	return runs
}

@(private)
used_items :: #force_inline proc(run: Item_Run, base: [^]u8) -> int {
	water := int((^i32)(&base[run.water])^)
	return water if water >= 0 && water <= run.capacity else run.capacity
}

@(private)
copy_checkpoint :: proc(dst, src: ^$State, runs: []Item_Run) {
	if len(runs) == 0 {
		dst^ = src^
		return
	}
	d, s := ([^]u8)(dst), ([^]u8)(src)
	offset := 0
	for run in runs {
		n := used_items(run, s)
		if n == run.capacity do continue
		old := used_items(run, d)
		end := run.start + n * run.stride
		if end > offset do intrinsics.mem_copy_non_overlapping(&d[offset], &s[offset], end - offset)
		if old > n do runtime.mem_zero(&d[end], (old - n) * run.stride)
		offset = run.start + run.capacity * run.stride
	}
	intrinsics.mem_copy_non_overlapping(&d[offset], &s[offset], size_of(State) - offset)
}
