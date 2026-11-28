#+build windows
// Windows only: netcode.sleep_until's waitable timer, one per thread, closed by netcode.sleep_end.
package test_netcode

import win "core:sys/windows"
import "core:testing"
import "core:thread"

import "unified:netcode"

// A thread that slept and ends with netcode.sleep_end leaves no OS handle behind: its own timer's handle is closed.
// Counted on the timer object itself (through a duplicate the test holds), so other tests' handles never reach it.
@(test)
a_thread_that_slept_leaves_no_handle :: proc(t: ^testing.T) {
	Seen :: struct {
		timer_held, ended: bool,
		while_held, after: u32, // handles to the timer object, the test's duplicate included
	}
	seen: Seen
	worker := thread.create_and_start_with_data(&seen, proc(data: rawptr) {
		seen := (^Seen)(data)
		netcode.sleep_until(netcode.now_us() + 100)
		timer := netcode.sleep_timer_handle()
		self := win.GetCurrentProcess()
		duplicate: win.HANDLE
		if timer == nil || !win.DuplicateHandle(self, timer, self, &duplicate, 0, false, win.DUPLICATE_SAME_ACCESS) {
			netcode.sleep_end()
			return
		}
		defer win.CloseHandle(duplicate)
		seen.timer_held = true
		seen.while_held = object_handles(duplicate)
		netcode.sleep_end()
		seen.ended = netcode.sleep_timer_handle() == nil
		seen.after = object_handles(duplicate)
	})
	thread.join(worker)
	thread.destroy(worker)
	testing.expect(t, seen.timer_held, "sleep_until made no timer to duplicate")
	testing.expect(t, seen.ended, "sleep_end left the thread's timer set")
	testing.expectf(
		t,
		seen.while_held == 2 && seen.after == 1,
		"handles to the timer: %d while the thread held it (want 2), %d after sleep_end (want 1)",
		seen.while_held,
		seen.after,
	)
}

foreign import ntdll "system:ntdll.lib"
@(default_calling_convention = "system")
foreign ntdll {
	NtQueryObject :: proc(handle: win.HANDLE, class: u32, info: rawptr, length: u32, returned: ^u32) -> i32 ---
}

// winternl.h's PUBLIC_OBJECT_BASIC_INFORMATION (class ObjectBasicInformation, 0).
Object_Basic_Information :: struct {
	attributes, granted_access, handle_count, pointer_count: u32,
	reserved:                                                [10]u32,
}

// How many handles refer to the object `handle` refers to (0 if the query fails).
object_handles :: proc(handle: win.HANDLE) -> u32 {
	info: Object_Basic_Information
	if NtQueryObject(handle, 0, &info, size_of(info), nil) < 0 {
		return 0
	}
	return info.handle_count
}
