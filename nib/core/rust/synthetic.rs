// SPDX-License-Identifier: GPL-3.0-only
//! CTL-472 synthetic checks. No real mouse or keyboard events are sent.
use super::*;

// Generated or recorded 10-byte CTL-472 packets, paced by the real clock. Output is mocked.
// 'hello' requests state 3 us before each packet to expose contention; it is
// not a model of normal UI traffic. No printing or allocation in the reader loop.
#[test]
#[ignore = "paced latency benchmark"]
fn paced_latency() {
    use std::{hint, thread, time::Instant};
    let bytes = test_reports();
    const N: usize = 10000;
    for load in ["game", "debug", "hello"] {
        let s = Server::default();
        let mut engine = configured("filter.quiet on 5 2 auto");
        engine.simulated_ms = None;
        engine.playing = load == "game";
        engine.set_debug(load != "game");
        *s.e.lock().unwrap() = engine;
        let mut wait = Vec::with_capacity(N);
        let mut total = Vec::with_capacity(N);
        let mut late = 0;
        let origin = Instant::now() + Duration::from_millis(20);
        let count = thread::scope(|scope| {
            let worker = scope.spawn(|| {
                let mut calls = 0;
                if load == "game" {
                    return calls;
                }
                for i in (0..N + 1000).step_by(if load == "debug" { 100 } else { 1 }) {
                    let due = origin + Duration::from_millis(i as u64) - Duration::from_micros(3);
                    while Instant::now() < due {
                        hint::spin_loop();
                    }
                    if load == "debug" {
                        hint::black_box(s.stats());
                    } else {
                        hint::black_box(s.state());
                    }
                    calls += 1;
                }
                calls
            });
            for (i, packet) in bytes
                .as_chunks::<10>()
                .0
                .iter()
                .cycle()
                .take(N + 1000)
                .enumerate()
            {
                let due = origin + Duration::from_millis(i as u64);
                while Instant::now() < due {
                    hint::spin_loop();
                }
                let start = Instant::now();
                let mut e = s.e.lock().unwrap();
                let acquired = Instant::now();
                let before = e.pipe.deadline();
                e.process_report(
                    packet,
                    start,
                    acquired.duration_since(start).as_secs_f64() * 1e6,
                );
                hint::black_box((before, e.pipe.deadline()));
                drop(e);
                let elapsed = start.elapsed();
                if i >= 1000 {
                    late += usize::from(start.duration_since(due) >= Duration::from_millis(1));
                    wait.push(acquired.duration_since(start).as_nanos());
                    total.push(elapsed.as_nanos());
                }
            }
            worker.join().unwrap()
        });
        let e = s.e.lock().unwrap();
        assert_eq!(e.total, (N + 1000) as u64);
        assert_eq!(e.output.errors, 0);
        assert_eq!(
            count,
            match load {
                "game" => 0,
                "debug" => 110,
                _ => 11000,
            }
        );
        for (metric, mut data) in [("wait", wait), ("reader", total)] {
            data.sort_unstable();
            let ns = [500, 950, 990, 999, 1000].map(|p| data[(N * p).div_ceil(1000) - 1]);
            println!("paced {load} {metric} ns p50/95/99/999/max={ns:?} late={late} calls={count} moves={}",e.output.moves);
        }
    }
}

fn configured(conf: &str) -> Engine {
    let mut e = fixture();
    let mut p = e.base.clone();
    assert!(p.apply(conf).is_empty());
    e.apply(p, false);
    e
}
#[test]
fn audit_virtual_clock() {
    let mut e = configured("filter.resample on 500 0.5");
    e.set_debug(true);
    pen(&mut e, 0, 3000, 192, 0);
    pen(&mut e, 1_000_000, 3000, 192, 0);
    pen(&mut e, 1_001_000, 4000, 192, 0);
    e.tick(1002.);
    let v = e.timings.back().unwrap();
    println!(
        "virtual 1 ms wait -> reader={} us, latency={:?} us",
        v.reader_us, v.sent_us
    );
    assert!((v.sent_us.unwrap() - 1000.).abs() < 0.001);
}
#[test]
fn audit_original_open() {
    let bytes = test_reports();
    let mut e = fixture();
    e.set_debug(true);
    e.service_us = None;
    for (i, b) in bytes.chunks_exact(10).cycle().take(1000000).enumerate() {
        e.process(b, e.started + Duration::from_millis(i as u64));
    }
    let zero = e.timings.iter().filter(|v| v.reader_us == 0.).count();
    println!(
        "samples={} zero={} last_t_ms={} virtual_ms={}",
        e.timings.len(),
        zero,
        e.timings.back().unwrap().ms,
        e.now()
    );
    assert_eq!(e.timings.len(), 4096);
    assert!(zero < e.timings.len());
    assert!(e.now() >= 999999.);
    assert!(e
        .timings
        .iter()
        .all(|v| v.sent_us.is_none_or(|us| us >= 0.)));
}
#[test]
fn audit_trace_after_lift() {
    let mut e = configured("filter.smooth on 10");
    e.capture = Some((e.base.clone(), vec![]));
    pen(&mut e, 0, 3000, 192, 0);
    pen(&mut e, 1000, 3000, 128, 0);
    pen(&mut e, 2000, 9000, 192, 0);
    let (p, v) = e.capture.take().unwrap();
    let x = e.audit_target();
    let block = trace(v, p);
    let f = block
        .lines()
        .nth(2)
        .unwrap()
        .split_whitespace()
        .nth(13)
        .unwrap()
        .parse::<f64>()
        .unwrap();
    println!("live={x} mm trace={f} mm");
    assert!((x - f).abs() < 0.0001);
}
#[test]
fn audit_projection() {
    let mut e = configured("output.method setcursorpos\ntablet.area 1920 1080 960 540 0");
    e.screen.x = 0;
    e.screen.y = 0;
    for x in 0..1920 {
        let pos = e.pipe.project(x as f64, 540., &e.screen).unwrap();
        assert_eq!(pos.pixel, (x, 540));
    }
    for y in 0..1080 {
        assert_eq!(
            e.pipe.project(960., y as f64, &e.screen).unwrap().pixel,
            (960, y)
        );
    }
    let mut e = configured("output.method setcursorpos");
    e.screen.x = 0;
    e.screen.y = 0;
    e.process(&[2, 192, 176, 29, 142, 18, 0, 0, 0, 0], e.started);
    assert_eq!(crate::windows::LAST_PIXEL.get(), Some((960, 540)));
    let center = e.pipe.project(76., 47.5, &e.screen).unwrap();
    assert_eq!(center.pixel, (960, 540));
    assert_eq!(center.absolute, (32767, 32767));
    assert_eq!(
        e.pipe.project(0., 0., &e.screen).unwrap().pixel,
        (1919, 1079)
    );
    assert_eq!(e.pipe.project(152., 95., &e.screen).unwrap().pixel, (0, 0));
    e.screen.x = -1920;
    e.screen.y = -120;
    e.screen.w = 3840;
    let pos = e.pipe.project(0., 0., &e.screen).unwrap();
    assert_eq!(
        e.screen.desktop_pixel(pos.pixel.0, pos.pixel.1),
        Some((-1, 959))
    );
    println!(
        "center={:?} absolute={:?}, all 1920 x and 1080 y pixels matched",
        center.pixel, center.absolute
    );
}
#[test]
fn audit_outside() {
    let mut e = configured("tablet.area 20 20 76 30 0\narea.limit on");
    pen(&mut e, 0, 7600, 192, 0);
    pen(&mut e, 1000, 2000, 192, 127);
    println!("outside: moves={} held={:?}", e.output.moves, e.output.held);
    assert_eq!(e.output.moves, 1);
    pen(&mut e, 2000, 2000, 128, 0);
    assert!(e.output.held.is_empty());
}
#[test]
fn audit_slow_reader() {
    let mut e = configured("filter.resample on 2000 0.7 immediate");
    e.service_us = Some(650.);
    for i in 0..6 {
        pen(&mut e, i * 1000, 3000 + i as u16 * 30, 192, 0);
    }
    assert_eq!(e.pipe.deadline(), None);
    assert!(e.timings.is_empty());
}
#[test]
fn audit_full_profile_roundtrip() {
    let s = Server::default();
    let e = fixture();
    let text = e.base.text("Wacom CTL-472");
    *s.e.lock().unwrap() = e;
    assert!(s
        .command("profile-begin\nbind.aux1 mouse right\nprofile-end")
        .starts_with("ok"));
    assert!(s
        .command(&format!("profile-begin\n{text}profile-end"))
        .starts_with("ok"));
    let mut e = s.e.lock().unwrap();
    e.aux_buttons(1);
    println!(
        "full profile IPC: aux1={:?}, held={:?}",
        e.base.bindings[5], e.output.held
    );
    assert!(e.output.held.is_empty());
}
#[test]
fn audit_stop_then_resume() {
    let mut e = configured("filter.resample on 2000 0.7 immediate");
    for i in 0..6 {
        pen(&mut e, i * 1000, 3000 + i as u16 * 30, 192, 0);
    }
    pen(&mut e, 6000, 3000, 128, 0);
    let n = e.output.moves;
    e.tick(6.5);
    assert_eq!(n, e.output.moves);
    pen(&mut e, 7000, 4000, 192, 0);
    assert_eq!(n + 1, e.output.moves);
}
#[test]
fn audit_debug_equivalence() {
    for cfg in [
        "",
        "filter.smooth on 3",
        "filter.quiet on 5 2 auto",
        "filter.resample on 2000 0.7 immediate",
        "filter.devocub on 2 1000 3 1 0 1",
    ] {
        let mut a = configured(cfg);
        let mut b = configured(cfg);
        b.set_debug(true);
        for i in 0..20000u64 {
            for e in [&mut a, &mut b] {
                pen(
                    e,
                    i * 1000,
                    1000 + (i % 7000) as u16,
                    if i % 1200 == 1199 { 128 } else { 192 },
                    if i % 70 < 10 { 127 } else { 0 },
                );
                if let Some(t) = e.pipe.deadline() {
                    if t < (i + 1) as f64 {
                        e.tick(t)
                    }
                }
            }
            assert_eq!(a.output.moves, b.output.moves);
            assert_eq!(a.output.held, b.output.held);
            assert_eq!(a.model.bands, b.model.bands);
        }
    }
}

#[test]
fn audit_lift_sweep() {
    let mut wrong = vec![];
    for gap in 2..=50 {
        let mut e = configured("filter.smooth on 10");
        e.capture = Some((e.base.clone(), vec![]));
        pen(&mut e, 0, 3000, 192, 0);
        pen(&mut e, 1000, 3000, 128, 0);
        pen(&mut e, gap * 1000, 9000, 192, 0);
        let (p, v) = e.capture.take().unwrap();
        let block = trace(v, p);
        let f = block
            .lines()
            .nth(2)
            .unwrap()
            .split_whitespace()
            .nth(13)
            .unwrap()
            .parse::<f64>()
            .unwrap();
        assert!(block.lines().nth(2).unwrap().ends_with(" 1"));
        if (e.audit_target() - f).abs() > 0.0001 {
            wrong.push(gap);
        }
    }
    println!("mismatched gaps ms={wrong:?}");
    assert!(wrong.is_empty());
}
#[test]
fn audit_clock_with_delayed_send() {
    // A known output cost must be counted once, after the timer deadline.
    let mut e = configured("filter.resample on 2000 0.7 immediate");
    e.set_debug(true);
    e.service_us = Some(25.);
    for i in 0..4 {
        pen(&mut e, 1_000_000 + i * 1000, 3000 + i as u16 * 30, 192, 0);
    }
    let deadline = e.pipe.deadline().unwrap();
    e.tick(deadline);
    println!(
        "future start deadline={deadline}ms moves={}",
        e.output.moves
    );
    assert_eq!(e.output.moves, 5);
    assert!((e.now() - deadline - 0.025).abs() < 1e-8);
}
#[test]
fn audit_original_stats() {
    let s = Server::default();
    s.e.lock().unwrap().simulated_ms = Some(1000.);
    for i in 0..1000 {
        let t = i as f64;
        s.e.lock().unwrap().timings.push_back(timing(t, t as f32));
    }
    let msg = s.stats();
    let fields: Vec<_> = msg.lines().next().unwrap().split_whitespace().collect();
    assert_eq!(&fields[18..22], &["949.00", "989.00", "998.00", "999.00"]);
    assert!(fields[22].parse::<f64>().unwrap() >= fields[14].parse::<f64>().unwrap());
    let e = s.e.lock().unwrap();
    let now = e.now();
    let outside = e.timings.iter().filter(|r| r.ms > now).count();
    println!(
        "future rows={outside} at now={now}ms, {}",
        msg.lines().next().unwrap()
    );
    assert_eq!(outside, 0);
    drop(e);
    assert_eq!(msg.split_whitespace().nth(16), Some("1000"));
    s.e.lock().unwrap().simulated_ms = Some(499.5);
    assert_eq!(s.stats().split_whitespace().nth(16), Some("500"));
    s.e.lock().unwrap().simulated_ms = Some(2001.);
    assert_eq!(s.stats().split_whitespace().nth(16), Some("0"));
    assert!(s
        .stats()
        .lines()
        .next()
        .unwrap()
        .ends_with(" 0.00 0.00 0.00 0.00 0.00"));
}

fn timing(t: f64, wait_us: f32) -> Timing {
    Timing {
        ms: t + (t * 1.45).sin() * 0.05,
        reader_us: ((t * 1.33).sin() * 30. + 50.) as f32,
        sent_us: Some((60. + (t * 0.63).cos() * 15.) as f32),
        wait_us,
    }
}

/// Only the outer stopwatch measures throughput. Synthetic packet timestamps
/// drive the filters and must never be subtracted from the real wall clock.
#[test]
#[ignore = "HID throughput benchmark"]
fn optbench() {
    let bytes = test_reports();
    for config in [
        "",
        "open",
        "playing",
        "filter.quiet on 5 2 auto",
        "filter.resample on 2000 0.7 immediate",
    ] {
        let mut e = fixture();
        let mut p = e.base.clone();
        if config == "open" {
            e.set_debug(true);
        } else if config == "playing" {
            e.playing = true;
        } else {
            assert!(p.apply(config).is_empty());
        }
        e.apply(p, false);
        e.service_us = None;
        let start = std::time::Instant::now();
        for (i, r) in bytes.chunks_exact(10).cycle().take(1000000).enumerate() {
            let stamp = e.started + Duration::from_millis(i as u64);
            e.process(std::hint::black_box(r), stamp);
            while let Some(at) = e.pipe.deadline().filter(|&due| due < (i + 1) as f64) {
                e.tick(at.max(e.now()));
            }
        }
        let elapsed = start.elapsed();
        assert_eq!(e.total, 1_000_000);
        assert!(e.output.moves > 0);
        assert_eq!(e.output.errors, 0);
        println!(
            "case {config:?} {:.2} ns {}",
            elapsed.as_nanos() as f64 / 1_000_000.,
            e.output.moves
        );
    }
    let s = Server::default();
    s.e.lock().unwrap().simulated_ms = Some(1000.);
    for i in 0..1000 {
        let t = i as f64;
        s.e.lock().unwrap().timings.push_back(timing(t, 0.));
    }
    let start = std::time::Instant::now();
    for _ in 0..3000 {
        std::hint::black_box(s.stats());
    }
    println!(
        "case stats {:.2} us",
        start.elapsed().as_secs_f64() * 1e6 / 3000.
    );
}
