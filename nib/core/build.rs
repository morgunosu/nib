use std::{env, path::PathBuf, process::Command};
fn main() {
    println!("cargo:rerun-if-changed=nib-core.rc");
    println!("cargo:rerun-if-changed=../assets/nib.ico");
    let out = PathBuf::from(env::var_os("OUT_DIR").unwrap()).join("version.o");
    let status = Command::new("windres")
        .args(["-i", "nib-core.rc", "-O", "coff", "-o"])
        .arg(&out)
        .status()
        .expect("windres required for the Windows icon and version");
    assert!(status.success(), "resource compilation failed");
    println!("cargo:rustc-link-arg-bin=nib-core={}", out.display());
}
