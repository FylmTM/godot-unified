// The headless binary's Windows setup: a 1 ms timer resolution and no power throttling, whatever the window in front.
package modes

import win "core:sys/windows"

foreign import kernel32 "system:Kernel32.lib"

@(default_calling_convention = "system", private)
foreign kernel32 {
	SetProcessInformation :: proc(process: win.HANDLE, class: i32, info: rawptr, size: u32) -> win.BOOL ---
}

// PROCESS_POWER_THROTTLING_STATE
@(private)
Power_Throttling_State :: struct {
	version, control_mask, state_mask: u32,
}

// Sleep(1) on Windows waits a whole scheduler tick (~15.6 ms) unless the timer resolution is raised; the relay and
// client loops sleep in 1 ms steps. And the binary opts out of power throttling (execution speed and timer
// resolution): Windows 11 gives a console process behind another window EcoQoS, which on a hybrid CPU moves it to the
// efficiency cores partway through a run (`uni bench`'s heavy rows measured 2-3x slower there) and ignores its timer
// resolution request.
@(private)
platform_init :: proc() {
	win.timeBeginPeriod(1)
	PROCESS_POWER_THROTTLING :: 4 // PROCESS_INFORMATION_CLASS.ProcessPowerThrottling
	EXECUTION_SPEED :: 0x1
	IGNORE_TIMER_RESOLUTION :: 0x4
	// control: the policies we decide; state 0: not throttled
	throttling := Power_Throttling_State{1, EXECUTION_SPEED | IGNORE_TIMER_RESOLUTION, 0}
	_ = SetProcessInformation(win.GetCurrentProcess(), PROCESS_POWER_THROTTLING, &throttling, size_of(throttling)) // Windows 8+; best effort
}
