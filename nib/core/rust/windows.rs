use crate::devices::*;
use std::{
    mem::size_of,
    ptr::{null, null_mut},
    time::Duration,
};
use windows_sys::Win32::{
    Devices::{DeviceAndDriverInstallation::*, HumanInterfaceDevice::*},
    Foundation::*,
    Graphics::Gdi::*,
    Storage::FileSystem::*,
    System::{Threading::*, IO::*},
    UI::{Input::KeyboardAndMouse::*, WindowsAndMessaging::*},
};
pub struct Handle(pub HANDLE);
impl Drop for Handle {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.0);
        }
    }
}
impl Handle {
    pub fn event() -> Self {
        let h = unsafe { CreateEventW(null(), 1, 0, null()) };
        assert!(!h.is_null());
        Self(h)
    }
}
pub fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}
fn string(h: HANDLE, i: u8) -> Option<String> {
    let mut b = [0u16; 256];
    unsafe { HidD_GetIndexedString(h, i as u32, b.as_mut_ptr().cast(), 510) }
        .then(|| String::from_utf16_lossy(&b[..b.iter().position(|&x| x == 0).unwrap_or(255)]))
}
struct Device {
    container: Option<[u8; 16]>,
    path: Vec<u16>,
    vid: u16,
    pid: u16,
    interface: i32,
    caps: HIDP_CAPS,
}
fn open(path: &[u16], access: u32, flags: u32) -> Option<Handle> {
    let h = unsafe {
        CreateFileW(
            path.as_ptr(),
            access,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            null(),
            OPEN_EXISTING,
            flags,
            null_mut(),
        )
    };
    (h != INVALID_HANDLE_VALUE).then(|| Handle(h))
}
fn enumerate() -> Vec<Device> {
    unsafe {
        let mut guid = std::mem::zeroed();
        HidD_GetHidGuid(&mut guid);
        let set = SetupDiGetClassDevsW(
            &guid,
            null(),
            null_mut(),
            DIGCF_PRESENT | DIGCF_DEVICEINTERFACE,
        );
        let mut all = Vec::new();
        if set == -1 {
            return all;
        }
        for i in 0.. {
            let mut iface = SP_DEVICE_INTERFACE_DATA::default();
            iface.cbSize = size_of::<SP_DEVICE_INTERFACE_DATA>() as u32;
            if SetupDiEnumDeviceInterfaces(set, null(), &guid, i, &mut iface) == 0 {
                break;
            }
            let mut buf = [0u32; 1024];
            buf[0] = size_of::<SP_DEVICE_INTERFACE_DETAIL_DATA_W>() as u32;
            let mut info = SP_DEVINFO_DATA::default();
            info.cbSize = size_of::<SP_DEVINFO_DATA>() as u32;
            if SetupDiGetDeviceInterfaceDetailW(
                set,
                &iface,
                buf.as_mut_ptr().cast(),
                4096,
                null_mut(),
                &mut info,
            ) == 0
            {
                continue;
            }
            let path = std::slice::from_raw_parts(buf.as_ptr().add(1).cast::<u16>(), 2046);
            let Some(n) = path.iter().position(|&c| c == 0) else {
                continue;
            };
            let path = &path[..=n];
            let s = String::from_utf16_lossy(path).to_ascii_lowercase();
            let parse =
                |key: &str, len| u16::from_str_radix(s.split_once(key)?.1.get(..len)?, 16).ok();
            let (Some(vid), Some(pid)) = (parse("vid_", 4), parse("pid_", 4)) else {
                continue;
            };
            if !TABLETS.iter().any(|t| {
                t.ids.iter().any(|id| id.vid == vid && id.pid == pid)
                    || t.extra.iter().any(|id| id.vid == vid && id.pid == pid)
            }) {
                continue;
            }
            let Some(h) = open(path, 0, 0) else { continue };
            let mut pp = 0;
            let mut caps = HIDP_CAPS::default();
            if !HidD_GetPreparsedData(h.0, &mut pp) {
                continue;
            }
            let ok = HidP_GetCaps(pp, &mut caps) == HIDP_STATUS_SUCCESS;
            HidD_FreePreparsedData(pp);
            if ok {
                use windows_sys::Win32::Devices::Properties::{
                    DEVPKEY_Device_ContainerId, DEVPROP_TYPE_GUID,
                };
                let mut guid = [0u8; 16];
                let mut ty = 0;
                let found = SetupDiGetDevicePropertyW(
                    set,
                    &info,
                    &DEVPKEY_Device_ContainerId,
                    &mut ty,
                    guid.as_mut_ptr(),
                    16,
                    null_mut(),
                    0,
                );
                all.push(Device {
                    container: (found != 0 && ty == DEVPROP_TYPE_GUID && guid != [0; 16])
                        .then_some(guid),
                    path: path.to_vec(),
                    vid,
                    pid,
                    interface: parse("&mi_", 2).map_or(-1, i32::from),
                    caps,
                })
            }
        }
        SetupDiDestroyDeviceInfoList(set);
        all
    }
}
pub struct AuxReader {
    pub handle: std::os::windows::io::OwnedHandle,
    pub id: &'static AuxId,
}
fn aux_reader(t: &'static Tablet, pen: &Device, all: &[Device]) -> Option<AuxReader> {
    use std::os::windows::io::FromRawHandle;
    let container = pen.container?;
    for id in t.extra {
        for d in all {
            if d.container != Some(container)
                || d.path == pen.path
                || (d.vid, d.pid) != (id.vid, id.pid)
                || d.caps.InputReportByteLength != id.input
                || (id.output >= 0 && id.output != i32::from(d.caps.OutputReportByteLength))
            {
                continue;
            }
            let Some(h) = open(&d.path, GENERIC_READ, FILE_FLAG_OVERLAPPED) else {
                continue;
            };
            for &i in id.strings {
                string(h.0, i);
            }
            let raw = h.0;
            std::mem::forget(h);
            // The worker owns the newly opened handle until its last read is drained.
            return Some(AuxReader {
                handle: unsafe { std::os::windows::io::OwnedHandle::from_raw_handle(raw) },
                id,
            });
        }
    }
    None
}
pub struct Reader {
    pub aux: Option<AuxReader>,
    pub handle: Handle,
    pub tablet: &'static Tablet,
    pub id: &'static Id,
    pub len: usize,
}
fn pad(data: &[u8], len: u16) -> Vec<u8> {
    let mut v = data.to_vec();
    v.resize(data.len().max(len as usize), 0);
    v
}
fn feature(h: HANDLE, d: &Device, data: &[u8]) -> bool {
    let v = pad(data, d.caps.FeatureReportByteLength);
    unsafe { HidD_SetFeature(h, v.as_ptr().cast(), v.len() as u32) }
}
pub fn detect(init: bool) -> Option<Reader> {
    let all = enumerate();
    for precise in [true, false] {
        for t in TABLETS {
            for id in t.ids {
                if precise == id.patterns.is_empty() {
                    continue;
                }
                for d in &all {
                    let c = &d.caps;
                    if d.vid != id.vid
                        || d.pid != id.pid
                        || id.input >= 0 && id.input != c.InputReportByteLength as i32
                        || id.output >= 0 && id.output != c.OutputReportByteLength as i32
                        || id.interface >= 0 && id.interface != d.interface
                        || c.InputReportByteLength == 0
                    {
                        continue;
                    }
                    if !id.patterns.iter().all(|&(i, p)| {
                        open(&d.path, 0, 0)
                            .and_then(|h| string(h.0, i))
                            .is_some_and(|s| matches_string(p, &s).unwrap_or(false))
                    }) {
                        continue;
                    }
                    let Some(h) = open(
                        &d.path,
                        if init {
                            GENERIC_READ | GENERIC_WRITE
                        } else {
                            GENERIC_READ
                        },
                        FILE_FLAG_OVERLAPPED,
                    )
                    .or_else(|| open(&d.path, GENERIC_READ, FILE_FLAG_OVERLAPPED)) else {
                        continue;
                    };
                    if init {
                        for &i in id.strings {
                            string(h.0, i);
                        }
                        for &data in id.features {
                            std::thread::sleep(Duration::from_millis(t.delay));
                            if !feature(h.0, d, data) {
                                for other in &all {
                                    if other.pid == id.pid
                                        && other.vid == id.vid
                                        && other.path != d.path
                                        && other.caps.FeatureReportByteLength > 0
                                        && open(&other.path, GENERIC_READ | GENERIC_WRITE, 0)
                                            .is_some_and(|x| feature(x.0, other, data))
                                    {
                                        break;
                                    }
                                }
                            }
                        }
                        for &data in id.writes {
                            unsafe {
                                let v = pad(data, c.OutputReportByteLength);
                                let event = Handle::event();
                                let mut ov = OVERLAPPED::default();
                                ov.hEvent = event.0;
                                let mut n = 0;
                                if WriteFile(h.0, v.as_ptr(), v.len() as u32, &mut n, &mut ov) == 0
                                    && GetLastError() == ERROR_IO_PENDING
                                {
                                    if WaitForSingleObject(event.0, 1000) != WAIT_OBJECT_0 {
                                        CancelIoEx(h.0, &ov);
                                    }
                                    GetOverlappedResult(h.0, &ov, &mut n, 1);
                                }
                            }
                        }
                    }
                    return Some(Reader {
                        aux: if init { aux_reader(t, d, &all) } else { None },
                        handle: h,
                        tablet: t,
                        id,
                        len: c.InputReportByteLength as usize,
                    });
                }
            }
        }
    }
    None
}
#[derive(Clone, Default, PartialEq)]
pub struct Screen {
    pub x: i32,
    pub y: i32,
    pub w: i32,
    pub h: i32,
    pub monitors: Vec<[i32; 5]>,
}
impl Screen {
    pub fn desktop_pixel(&self, x: i32, y: i32) -> Option<(i32, i32)> {
        Some((self.x.checked_add(x)?, self.y.checked_add(y)?))
    }
}
unsafe extern "system" fn monitor(h: HMONITOR, _: HDC, _: *mut RECT, p: LPARAM) -> i32 {
    let s = &mut *(p as *mut Screen);
    let mut m = MONITORINFO::default();
    m.cbSize = size_of::<MONITORINFO>() as u32;
    if GetMonitorInfoW(h, &mut m) != 0 {
        let r = m.rcMonitor;
        s.monitors.push([
            r.left - s.x,
            r.top - s.y,
            r.right - r.left,
            r.bottom - r.top,
            (m.dwFlags & 1) as i32,
        ])
    }
    1
}
impl Screen {
    pub fn current() -> Self {
        unsafe {
            let mut s = Self {
                x: GetSystemMetrics(76),
                y: GetSystemMetrics(77),
                w: GetSystemMetrics(78),
                h: GetSystemMetrics(79),
                monitors: vec![],
            };
            EnumDisplayMonitors(
                null_mut(),
                null(),
                Some(monitor),
                (&mut s as *mut Self) as isize,
            );
            s
        }
    }
    pub fn text(&self) -> String {
        let mut s = format!("screen {} {} {} {}\n", self.x, self.y, self.w, self.h);
        for [x, y, w, h, p] in &self.monitors {
            s += &format!("monitor {x} {y} {w} {h} {p}\n")
        }
        s + "screen-end"
    }
}
pub fn movement(x: i32, y: i32) -> INPUT {
    let mut i = INPUT::default();
    i.Anonymous.mi = MOUSEINPUT {
        dx: x,
        dy: y,
        dwFlags: MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK,
        ..Default::default()
    };
    i
}
pub fn action(code: u16, down: bool) -> INPUT {
    let mut i = INPUT::default();
    if code >= 256 {
        let flag = [
            MOUSEEVENTF_LEFTDOWN,
            MOUSEEVENTF_RIGHTDOWN,
            MOUSEEVENTF_MIDDLEDOWN,
            MOUSEEVENTF_XDOWN,
            MOUSEEVENTF_XDOWN,
        ][code as usize - 256];
        i.Anonymous.mi = MOUSEINPUT {
            dwFlags: if down { flag } else { flag << 1 },
            mouseData: code.saturating_sub(258) as u32,
            ..Default::default()
        };
    } else {
        i.r#type = INPUT_KEYBOARD;
        let sc = unsafe { MapVirtualKeyW(code as u32, MAPVK_VK_TO_VSC_EX) };
        i.Anonymous.ki = KEYBDINPUT {
            wVk: if sc == 0 { code } else { 0 },
            wScan: (sc & 255) as u16,
            dwFlags: if down { 0 } else { KEYEVENTF_KEYUP }
                | if sc != 0 { KEYEVENTF_SCANCODE } else { 0 }
                | if sc >> 8 == 224 {
                    KEYEVENTF_EXTENDEDKEY
                } else {
                    0
                },
            ..Default::default()
        };
    }
    i
}
#[cfg(not(test))]
pub fn send(batch: &[INPUT]) -> usize {
    unsafe {
        SendInput(
            batch.len() as u32,
            batch.as_ptr(),
            size_of::<INPUT>() as i32,
        ) as usize
    }
}
#[cfg(not(test))]
pub fn position(s: &Screen, x: i32, y: i32) -> bool {
    match s.desktop_pixel(x, y) {
        Some((x, y)) => unsafe { SetCursorPos(x, y) != 0 },
        _ => false,
    }
}

#[cfg(test)]
thread_local! {pub static ACCEPT: std::cell::Cell<usize> = const {std::cell::Cell::new(usize::MAX)};}
#[cfg(test)]
pub fn send(batch: &[INPUT]) -> usize {
    ACCEPT.get().min(batch.len())
}
#[cfg(test)]
thread_local! {pub static LAST_PIXEL: std::cell::Cell<Option<(i32,i32)>> = const {std::cell::Cell::new(None)};}
#[cfg(test)]
pub fn position(screen: &Screen, x: i32, y: i32) -> bool {
    let pixel = screen.desktop_pixel(x, y);
    LAST_PIXEL.set(pixel);
    pixel.is_some() && ACCEPT.get() > 0
}
