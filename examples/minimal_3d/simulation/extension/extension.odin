package minimal_3d_extension

import "unified:godot"

import g "../minimal_3d"

GLUE := godot.Glue(g.Game, View, MultiView) {
	sample_input = sample_input,
	fill_frame   = fill_frame,
	data         = Data,
	// Local controls predict immediately. Let corrections decay over one tick. Teammates follow final poses.
	view_policy  = {{View_Player, {remote = .Verified, smoothing = {tau_s = 1.0 / g.TICK_HZ}}}},
}

@(export, link_name = "minimal_3d_init")
minimal_3d_init :: proc "c" (
	get_proc_address: godot.Get_Proc_Address,
	library: godot.Class_Library,
	initialization: ^godot.Initialization,
) -> godot.Init_Result {
	return godot.init(&g.GAME, GLUE, get_proc_address, library, initialization)
}
