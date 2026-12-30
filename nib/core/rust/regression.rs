use crate::{
    devices::TABLETS, engine::*, ipc::Host, profile::Profile, server::Server, windows::ACCEPT,
};
use std::time::Duration;
#[path = "synthetic.rs"]
mod synthetic;
fn fixture() -> Engine {
    let mut e = Engine::new();
    e.simulated_ms = Some(0.);
    e.service_us = Some(0.);
    let t = TABLETS.iter().find(|t| t.name == "Wacom CTL-472").unwrap();
    let id = t.ids.iter().find(|i| i.input == 10).unwrap();
    e.connect(t, id);
    e.screen.w = 1920;
    e.screen.h = 1080;
    let mut p = Profile::default();
    assert!(p.apply("tablet.area 152 95 76 47.5 180\ndisplay.area 1920 1080 960 540\nbind.tip mouse left\nbind.pen1 key LCtrl+Z\nbind.pen2 key LCtrl+X").is_empty());
    e.apply(p, false);
    e
}
fn pen(e: &mut Engine, t: u64, x: u16, flags: u8, pressure: u8) {
    let [a, b] = x.to_le_bytes();
    e.process(
        &[2, flags, a, b, 0, 12, pressure, 0, 0, 0],
        e.started + Duration::from_micros(t),
    );
}
#[test]
fn hello_keeps_profile_status_and_bindings() {
    let s = Server::default();
    assert!(s.state().ends_with("tablet none\nconflict-none"));
    *s.e.lock().unwrap() = fixture();
    for (saved, modified, status) in [
        (false, false, "default"),
        (true, false, "saved"),
        (false, true, "modified-default"),
        (true, true, "modified"),
    ] {
        let mut e = s.e.lock().unwrap();
        e.saved = saved;
        e.stored = e.base.clone();
        if modified {
            e.stored.threshold += 1.;
        }
        let text = e.base.text("Wacom CTL-472");
        drop(e);
        assert!(s.command("hello").ends_with(&format!(
            "profile-begin {status}\n{text}profile-end\nconflict-none"
        )));
    }
}
#[test]
fn shared_bindings_and_rejected_release() {
    let mut e = fixture();
    let capacity = e.output.held.capacity();
    pen(&mut e, 0, 5000, 198, 0);
    assert_eq!(e.output.held.capacity(), capacity);
    assert_eq!(e.output.held, [162, 90, 88]);
    pen(&mut e, 1000, 5000, 196, 0);
    assert_eq!(e.output.held, [162, 88]);
    ACCEPT.set(1);
    pen(&mut e, 2000, 5000, 128, 0);
    assert_eq!(e.output.held, [162]);
    ACCEPT.set(usize::MAX);
    e.retry();
    assert!(e.output.held.is_empty());
}
#[test]
fn profile_edit_and_lift() {
    let mut e = fixture();
    pen(&mut e, 0, 3400, 192, 127);
    let mut p = e.base.clone();
    p.tablet[4] = 0.;
    e.apply(p.clone(), false);
    assert_eq!(e.output.held, [256]);
    p.bindings[0].clear();
    e.apply(p, true);
    assert!(e.output.held.is_empty());
    pen(&mut e, 1000, 3400, 128, 0);
    assert!(e.pipe.last.is_none());
}
#[test]
fn failed_move_is_retried() {
    let mut e = fixture();
    for cursor in [false, true] {
        let mut p = e.base.clone();
        p.cursor = cursor;
        e.apply(p, false);
        let before = e.output.moves;
        ACCEPT.set(0);
        pen(&mut e, 0, 5000, 192, 0);
        assert_eq!(e.output.moves, before);
        ACCEPT.set(1);
        pen(&mut e, 1000, 5000, 192, 0);
        pen(&mut e, 2000, 5000, 192, 0);
        assert_eq!(e.output.moves, before + 1)
    }
}
#[test]
fn clock_and_prediction() {
    let mut e = fixture();
    let mut p = e.base.clone();
    p.apply("filter.resample on 2000 1 immediate");
    e.apply(p, false);
    for i in 0..4 {
        pen(&mut e, 1000 * i, 3000 + i as u16 * 500, 192, 0)
    }
    let predicted = e.pipe.tick(3.5).unwrap();
    assert!((predicted.0 - 45.).abs() <= 1.);
    assert_eq!(e.pipe.tick(3.9), None);
    pen(&mut e, 4000, 4400, 192, 0);
    assert!(e.pipe.deadline().is_none());
    let mut p = e.base.clone();
    p.apply("filter.devocub on 2 1000 3 1 0 1");
    e.apply(p, false);
    for i in 0..100 {
        pen(&mut e, 10000 + 1000 * i, 3000 + i as u16, 192, 0)
    }
    assert!(e.pipe.deadline().is_none());
    pen(&mut e, 150000, 7200, 192, 0);
    assert_eq!(e.pipe.tick(151.).unwrap().0, 72.);
}
#[test]
fn replay_and_heat() {
    let mut e = fixture();
    e.playing = true;
    e.capture = Some((e.base.clone(), vec![]));
    for i in 0..11999 {
        pen(&mut e, i * 1000, 2000 + (i % 10000) as u16, 192, 0)
    }
    assert_eq!(e.total, 11999);
    assert_eq!(e.output.moves, 11999);
    let h = e.heat.text(" 31");
    assert!(h.contains(" 11999 31\n") && h.contains("active-ms 11998\n") && h.contains("trail "));
    let (p, v) = e.capture.take().unwrap();
    assert_eq!(v.len(), 4001);
    let block = trace(v, p);
    assert_eq!(block.lines().count(), 4003);
    assert!(block.len() < 1048576);
}
#[test]
fn ipc_preview_disconnect() {
    let server = Server::default();
    *server.e.lock().unwrap() = fixture();
    assert_eq!(
        server.command("preview-begin\ntablet.area 50 40 76 47 0\nprofile-end"),
        "ok profile"
    );
    assert_eq!(server.e.lock().unwrap().pipe.p.tablet[0], 50.);
    server.disconnected();
    assert_eq!(server.e.lock().unwrap().pipe.p.tablet[0], 152.);
}
#[test]
fn parser_catalog() {
    assert_eq!(TABLETS.len(), 364);
    let pattern = r"^(?!202\d-\d{2}-\d{2})";
    assert!(!crate::devices::matches_string(pattern, "2026-12-27").unwrap());
    assert!(crate::devices::matches_string(pattern, "firmware").unwrap());
    for t in TABLETS {
        assert!(t.area.iter().all(|v| *v > 0.));
        for id in t.ids {
            for &(_, pat) in id.patterns {
                crate::devices::matches_string(pat, "").unwrap();
            }
        }
    }
}
// CI and published benchmarks must exercise the reader even on a clean PC.
// Two triangular sweeps at different speeds, hovering, without pen clicks.
fn test_reports() -> Vec<u8> {
    if let Some(path) = std::env::var_os("NIB_TEST_REPORTS") {
        let data = std::fs::read(path).unwrap();
        assert!(!data.is_empty() && data.len() % 10 == 0);
        return data;
    }
    let mut data = Vec::with_capacity(100_000);
    for i in 0..10_000u16 {
        let x = 2400 + (i % 1000).abs_diff(500) * 20;
        let y = 1350 + (i % 800).abs_diff(400) * 17;
        data.extend([2, 192]);
        data.extend(x.to_le_bytes());
        data.extend(y.to_le_bytes());
        data.extend([0; 4]);
    }
    data
}

#[test]
fn hover_reports() {
    let bytes = test_reports();
    let mut e = fixture();
    for (i, r) in bytes.chunks_exact(10).enumerate() {
        e.process(r, e.started + Duration::from_millis(i as u64));
        assert_eq!(e.total, i as u64 + 1);
    }
    assert!(e.output.moves > 0);
}
#[test]
#[ignore = "runs separately in CI"]
fn stress_reports() {
    for config in [
        "filter.quiet on 5 2 auto",
        "filter.resample on 2000 0.7 immediate",
        "filter.devocub on 3 1000 3 1 0 1",
    ] {
        let mut e = fixture();
        let mut p = e.base.clone();
        assert!(p.apply(config).is_empty());
        e.apply(p, false);
        for i in 0..250000 {
            pen(&mut e, i * 1000, (2000 + i % 8000) as u16, 192, 0);
            e.tick(i as f64 + 0.5);
            if i % 5000 == 0 {
                e.release();
            }
        }
        assert_eq!(e.total, 250000);
        assert_eq!(e.output.errors, 0);
    }
}

#[test]
fn overlapped_cancel_reuse_and_disconnect() {
    use crate::windows::{wide, Handle};
    use std::ptr::{null, null_mut};
    use windows_sys::Win32::{
        Foundation::*,
        Storage::FileSystem::*,
        System::{Pipes::*, Threading::*},
    };
    let path = wide(&format!(r"\\.\pipe\nib-read-{}", std::process::id()));
    unsafe {
        let r = CreateNamedPipeW(
            path.as_ptr(),
            PIPE_ACCESS_INBOUND | FILE_FLAG_OVERLAPPED,
            PIPE_REJECT_REMOTE_CLIENTS,
            1,
            64,
            64,
            0,
            null(),
        );
        assert_ne!(r, INVALID_HANDLE_VALUE);
        let reader = Handle(r);
        let w = CreateFileW(
            path.as_ptr(),
            GENERIC_WRITE,
            0,
            null(),
            OPEN_EXISTING,
            0,
            null_mut(),
        );
        assert_ne!(w, INVALID_HANDLE_VALUE);
        let writer = Handle(w);
        let events: [Handle; 4] = std::array::from_fn(|_| Handle::event());
        let read = |buf: &mut [u8; 10]| {
            crate::hid::nib_read(
                reader.0,
                events[3].0,
                buf.as_mut_ptr(),
                10,
                events[0].0,
                events[1].0,
                events[2].0,
            )
        };
        let mut data = [0; 10];
        for i in 0..3 {
            SetEvent(events[i].0);
            assert_eq!(read(&mut data), if i == 2 { -2 } else { 0 });
            ResetEvent(events[i].0);
        }
        let packet = [2u8, 192, 34, 0, 23, 0, 0, 0, 0, 0];
        let mut n = 0;
        assert_ne!(
            WriteFile(writer.0, packet.as_ptr(), 10, &mut n, null_mut()),
            0
        );
        assert_eq!(read(&mut data), 10);
        assert_eq!(packet, data);
        drop(writer);
        assert_eq!(read(&mut data), -1);
    }
}

#[test]
fn exact_quarter_turns_and_limit() {
    let mut e = fixture();
    let mut p = e.base.clone();
    p.limit = true;
    for angle in [0., 90., 180., 270., 13.5] {
        p.tablet[4] = angle;
        e.apply(p.clone(), false);
        let (sn, cs) = angle.to_radians().sin_cos();
        let allowed = |u: f64, v: f64| {
            e.pipe
                .project(76. + cs * u - sn * v, 47.5 + sn * u + cs * v, &e.screen)
                .is_some()
        };
        for i in 0..=15200 {
            let x = i as f64 / 100. - 76.;
            for sign in [-1., 1.] {
                assert!(allowed(x, sign * 47.5));
                assert!(!allowed(x, sign * 47.51));
                assert!(allowed(sign * 76., x * 0.625));
                assert!(!allowed(sign * 76.01, x * 0.625));
            }
        }
    }
}
#[test]
fn profile_transactions_and_modified_state() {
    let s = Server::default();
    let mut e = fixture();
    e.saved = true;
    e.stored = e.base.clone();
    *s.e.lock().unwrap() = e;
    let old = s.state();
    for bad in [
        "filter.quiet on banana bad",
        "filter.quiet on 1",
        "bind.tip key xyz",
        "tablet.area 1 1 2 3 nan",
    ] {
        assert!(s
            .command(&format!(
                "profile-begin\ntablet.area 80 45 76 48 180\n{bad}\nprofile-end"
            ))
            .starts_with("err "));
        assert_eq!(s.state(), old);
    }
    assert_eq!(
        s.command("preview-begin 37\ntablet.area 50 30 76 48 0\nprofile-end"),
        "ok profile 37"
    );
    assert_eq!(s.state(), old);
    s.disconnected();
    s.command("profile-begin\nbind.aux24 mouse right\nprofile-end");
    assert!(s.state().contains("profile-begin modified"));
    s.command("profile-begin\nbind.aux24 none\nprofile-end");
    assert_eq!(s.state(), old);
}
#[test]
fn dedicated_buttons() {
    use crate::devices::AuxKind::*;
    let tablet = TABLETS.iter().find(|t| t.name == "Wacom CTL-480").unwrap();
    assert_eq!(tablet.extra[0].input, 64);
    let mut packet = [0; 64];
    packet[1] = 2;
    packet[10] = 0x80;
    packet[11] = 0xf5;
    assert_eq!(tablet.extra[0].kind.buttons(&packet), Some(5));
    packet[2] = 0x81;
    assert_eq!(Wacom64.buttons(&packet), None);
    assert_eq!(Wacom64.buttons(&packet[..10]), None);
    assert_eq!(Intuos.buttons(&[17, 8, 0, 0, 0]), Some(8));
    assert_eq!(Bamboo.buttons(&[2, 16, 0, 0, 0]), Some(16));
    assert_eq!(Generic.buttons(&[3, 0, 0, 0xf2]), Some(2));
    assert_eq!(XpPen.buttons(&[0, 1, 2, 3, 0, 0, 0, 0]), Some(0x30201));
    let mut e = fixture();
    let mut p = e.base.clone();
    p.apply("bind.aux1 mouse right");
    e.apply(p, false);
    pen(&mut e, 0, 4000, 192, 127);
    e.aux_buttons(1);
    assert_eq!(e.output.held, [256, 257]);
    e.aux_buttons(0);
    assert_eq!(e.output.held, [256]);
}
#[test]
fn trace_2khz_and_reader_cost() {
    let mut e = fixture();
    e.capture = Some((e.base.clone(), vec![]));
    for i in 0..8100 {
        pen(&mut e, i * 500, 4000, 192, 0)
    }
    let (p, v) = e.capture.take().unwrap();
    assert_eq!(v.len(), 8001);
    assert_eq!(trace(v, p).lines().count(), 8003);
    let mut e = fixture();
    let mut p = e.base.clone();
    p.apply("filter.resample on 500 0.5");
    e.apply(p, false);
    e.set_debug(true);
    pen(&mut e, 0, 3000, 192, 0);
    pen(&mut e, 1000, 4000, 192, 0);
    let before = *e.timings.back().unwrap();
    assert!(before.sent_us.is_none());
    e.tick(5.);
    let after = *e.timings.back().unwrap();
    assert_eq!(before.reader_us, after.reader_us);
    assert!(after.sent_us.unwrap() >= 4000.);
}

#[test]
fn unfiltered_trace_keeps_noise_and_prediction() {
    let mut e = fixture();
    e.model.bands[1] = (6. * 500. * 0.012_f64.powi(2), 500.);
    pen(&mut e, 0, 4000, 192, 0);
    e.capture = Some((e.base.clone(), vec![]));
    for i in 1..60 {
        pen(&mut e, i * 1000, 4000 + i as u16 * 10, 192, 0);
    }
    let (profile, rows) = e.capture.take().unwrap();
    assert!((rows[0].3 - 0.012).abs() < 1e-8);
    let block = trace(rows, profile);
    let fields: Vec<_> = block.lines().nth(50).unwrap().split_whitespace().collect();
    assert_eq!(fields[1], fields[13]);
    assert!(fields[11].parse::<f64>().unwrap() > fields[1].parse::<f64>().unwrap());
}

#[test]
fn debug_lifetime_preserves_input_and_noise() {
    let s = Server::default();
    *s.e.lock().unwrap() = fixture();
    assert_eq!(s.command("debug on"), "ok debug on");
    {
        let mut e = s.e.lock().unwrap();
        for i in 0..5000 {
            pen(&mut e, i * 1000, 4000, 192, 127);
        }
        assert_eq!(e.timings.len(), 4096);
        assert!(e.latest.is_some());
        assert_eq!(e.output.held, [256]);
    }
    s.stats();
    assert_eq!(s.command("debug off"), "ok debug off");
    {
        let mut e = s.e.lock().unwrap();
        assert_eq!(e.timings.capacity(), 0);
        assert!(e.latest.is_none() && e.rates.is_empty());
        assert_eq!(e.output.held, [256]);
        let samples = e.model.bands[0].1;
        pen(&mut e, 5000000, 4000, 192, 127);
        assert!(e.model.bands[0].1 > samples);
        pen(&mut e, 5001000, 4100, 192, 0);
        assert!(e.output.held.is_empty() && e.timings.is_empty());
        assert_eq!(e.total, 5002);
    }
    s.command("debug on");
    pen(&mut s.e.lock().unwrap(), 5002000, 4200, 192, 0);
    s.command("debug on");
    assert_eq!(s.e.lock().unwrap().timings.len(), 1);
    s.disconnected();
    assert_eq!(s.e.lock().unwrap().timings.capacity(), 0);
}
