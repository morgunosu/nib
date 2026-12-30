use nib_core::{devices::*, parsers::ParserId, profile::Profile, *};
use std::io::{self, BufRead, Read, Write};
fn main() {
    let args: Vec<_> = std::env::args().collect();
    let mode = args[1].as_str();
    let mut p = Profile::default();
    let mut input = io::stdin().lock();
    let mut out = io::BufWriter::new(io::stdout().lock());
    if mode == "tablets" {
        for t in TABLETS {
            for id in t.ids {
                println!(
                    "{}|{:04x}|{:04x}|{}|{}",
                    t.name,
                    id.vid,
                    id.pid,
                    id.input,
                    id.parser.name()
                )
            }
        }
        return;
    }
    if mode == "profile" {
        let mut s = String::new();
        input.read_to_string(&mut s).unwrap();
        for error in p.import_lines(&s) {
            eprintln!("{error}")
        }
        print!("{}", p.text("test"));
        return;
    }
    if mode == "parse" {
        let id = ParserId::lookup(&args[2]).unwrap();
        let mut state = parsers::State::default();
        for line in input.lines().map_while(Result::ok) {
            let data = line
                .as_bytes()
                .chunks_exact(2)
                .map_while(|pair| u8::from_str_radix(std::str::from_utf8(pair).ok()?, 16).ok())
                .collect::<Vec<_>>();
            let r = state.parse(id, &data);
            if r.oor {
                write!(out, "oor").unwrap()
            } else {
                if r.pen {
                    write!(
                        out,
                        "pen {} {} {} b{}:{}",
                        r.x, r.y, r.pressure, r.nButtons, r.buttons
                    )
                    .unwrap();
                    if r.hasEraser {
                        write!(out, " e{}", r.eraser as u8).unwrap()
                    }
                    if r.hasProx {
                        write!(out, " n{} h{}", r.inProx as u8, r.hover).unwrap()
                    }
                }
                if r.aux {
                    write!(
                        out,
                        "{}aux {}:{:x}",
                        if r.pen { " " } else { "" },
                        r.nAux,
                        r.auxBits
                    )
                    .unwrap()
                }
                if !r.aux && !r.pen {
                    write!(out, "none").unwrap()
                }
            }
            writeln!(out).unwrap()
        }
        return;
    }
    let a = |i: usize, d: f64| args.get(i).and_then(|v| v.parse().ok()).unwrap_or(d);
    match mode {
        "filters" => p.on[1..4].fill(true),
        "quiet" => {
            p.on[0] = true;
            p.params[0][0] = a(2, 5.);
            p.params[0][1] = a(3, 2.);
            p.auto = args.get(5).is_some_and(|s| s == "auto")
        }
        "devocub" => {
            for i in 0..6 {
                p.params[5][i] = a(i + 2, p.params[5][i])
            }
            p.on[6] = a(8, 0.) != 0.;
            for i in 0..4 {
                p.params[6][i] = a(9 + i, p.params[6][i])
            }
        }
        "radialfollow" => {
            for i in 0..5 {
                p.params[4][i] = a(i + 2, p.params[4][i])
            }
        }
        "noise" | "map" => {}
        _ => std::process::exit(2),
    }
    let mut dc = p.dc();
    let mut rf = p.follow();
    let cfg = p.config();
    let mut state = filters::State::default();
    let mut history = noise::History::default();
    let mut period = 7.5;
    let mut bands = [(0., 0.); 17];
    let mut last = None;
    for line in input.lines().map_while(Result::ok) {
        let v: Vec<f64> = line
            .split_whitespace()
            .filter_map(|s| s.parse().ok())
            .collect();
        if mode == "devocub" {
            if line.starts_with('r') {
                devocub::nib_dc_input(&mut dc, v[0] as f32, v[1] as f32)
            } else if line.starts_with('t') {
                let (mut x, mut y) = (0., 0.);
                devocub::nib_dc_tick(&mut dc, &mut x, &mut y);
                writeln!(out, "{x:.6} {y:.6}").unwrap()
            }
            continue;
        }
        if v.len() < 3 {
            continue;
        }
        let (mut x, mut y, t) = (v[0], v[1], v[2]);
        match mode {
            "noise" => {
                let b = if v[2] > 0. {
                    0
                } else {
                    1 + (v[3] as usize).min(63) / 4
                };
                let (sum, n) = &mut bands[b];
                noise::nib_noise(
                    &mut history,
                    &mut period,
                    x,
                    y,
                    v[4] - last.replace(v[4]).unwrap_or(v[4]),
                    sum,
                    n,
                );
                continue;
            }
            "map" => {
                p.tablet.copy_from_slice(&v[..5]);
                p.display.copy_from_slice(&v[5..9]);
                p.clip = v[13] != 0.;
                p.limit = v[14] != 0.;
                let m = p.map(v[9..13].try_into().unwrap());
                if !nib_project(&m, v[15] * m.sx, v[16] * m.sy, &mut x, &mut y) {
                    writeln!(out, "drop").unwrap();
                    continue;
                }
            }
            "radialfollow" => {
                let (mut a, mut b) = (x as f32, y as f32);
                radial_follow::nib_follow(&mut rf, &mut a, &mut b, t);
                x = a as f64;
                y = b as f64
            }
            _ => {
                let prev = last.replace(t);
                filters::nib_filter(
                    &cfg,
                    &mut state,
                    &mut x,
                    &mut y,
                    t - prev.unwrap_or(t),
                    a(4, 0.02),
                    prev.is_none(),
                );
            }
        }
        writeln!(out, "{x:.6} {y:.6}").unwrap()
    }
    if mode == "noise" {
        for (i, (sum, n)) in bands.into_iter().enumerate() {
            if n > 0. {
                println!("{i} {n:.0} {:.3}", (sum / (6. * n)).sqrt() * 1000.)
            }
        }
        println!("period {period:.4}")
    }
}
