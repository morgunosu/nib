// SPDX-License-Identifier: GPL-3.0-only
use windows_sys::Win32::{
    Foundation::*,
    Storage::FileSystem::ReadFile,
    System::{Threading::WaitForMultipleObjects, IO::*},
};
type Handle = HANDLE;
/// # Safety
/// Caller holds the device and all four events, and loans a writable cap-byte buffer.
/// No pending request may outlive the local OVERLAPPED, including during unplug.
pub unsafe fn nib_read(
    h: Handle,
    event: Handle,
    b: *mut u8,
    cap: u32,
    stop: Handle,
    wake: Handle,
    control: Handle,
) -> i32 {
    let mut ov = OVERLAPPED::default();
    ov.hEvent = event;
    let ov = &raw mut ov;
    let mut got = 0;
    unsafe {
        if ReadFile(h, b, cap, &mut got, ov) != 0 {
            return got as i32;
        }
        if GetLastError() != ERROR_IO_PENDING {
            return -1;
        }
        let handles = [stop, wake, control, event];
        let reason = WaitForMultipleObjects(4, handles.as_ptr(), 0, u32::MAX);
        if reason == 3 {
            return if GetOverlappedResult(h, ov, &mut got, 1) != 0 {
                got as i32
            } else {
                -1
            };
        }
        let error = if reason == u32::MAX {
            GetLastError()
        } else {
            0
        };
        CancelIoEx(h, ov);
        let completed = GetOverlappedResult(h, ov, &mut got, 1) != 0;
        if reason == 2 {
            // A profile edit can race a completed pen report. Deliver that report first.
            if completed {
                return got as i32;
            }
            return if GetLastError() == ERROR_OPERATION_ABORTED {
                -2
            } else {
                -1
            };
        }
        if error != 0 {
            SetLastError(error);
            return -1;
        }
        0
    }
}
