use nib_core::{
    ipc::{self, Host},
    server::Server,
};
use std::{
    io::{self, BufRead, Write},
    sync::Arc,
    thread,
    time::{Duration, Instant},
};
fn main() {
    let s = Arc::new(Server::default());
    let server = s.clone();
    thread::spawn(move || ipc::serve(server, true).unwrap());
    println!("ready");
    io::stdout().flush().unwrap();
    for line in io::stdin().lock().lines().map_while(Result::ok) {
        match line.as_str() {
            "fixture" if std::env::var_os("NIB_IPC_FIXTURE").is_some() => {
                let t = nib_core::devices::TABLETS
                    .iter()
                    .find(|t| t.name == "Wacom CTL-472")
                    .unwrap();
                s.attach(t, &t.ids[0]).unwrap();
                println!("attached");
            }
            "connected" => {
                for _ in 0..500 {
                    if s.bus.connected() {
                        break;
                    }
                    thread::sleep(Duration::from_millis(10))
                }
                println!(
                    "{}",
                    if s.bus.connected() {
                        "connected"
                    } else {
                        "no client"
                    }
                )
            }
            "preview" => {
                let mut e = s.e.lock().unwrap();
                e.apply(Default::default(), true);
                println!("{}", if e.preview { "previewing" } else { "missing" })
            }
            "quit" => break,
            "stats" => s.bus.send(s.stats()),
            l if l.starts_with("flood ") => {
                let n = l[6..].parse::<usize>().unwrap();
                let mut slow = 0;
                let pad = "x".repeat(100);
                for i in 0..n {
                    let t = Instant::now();
                    s.bus.send(format!("flood {i} {pad}"));
                    slow = slow.max(t.elapsed().as_micros())
                }
                println!("flooded {n} slowest {slow} us")
            }
            l if l.starts_with("log ") => s.bus.send(l),
            _ => {}
        }
        io::stdout().flush().unwrap()
    }
    s.disconnected();
    assert!(!s.e.lock().unwrap().preview)
}
