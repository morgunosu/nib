# nib for Linux · experimental

A native C++20 command-line driver for absolute pointing in osu!. The Linux kernel decodes the tablet through evdev. nib reads pen frames, filters positions in millimetres and creates an absolute virtual mouse through uinput. The Windows build and profiles are independent.

## Prebuilt binary

[Download the Linux x86-64 archive](https://github.com/morgunosu/nib/releases/download/v0.6.3/nib-0.6.3-5b-linux-x86_64.tar.gz). Extract it and run `./nib-linux --list` from the extracted `nib-linux` directory. In the examples below replace `./linux/nib-linux` with `./nib-linux` when using the binary. The archive includes the source tree in `source.tar.gz`.

## Build and test

On Ubuntu 24.04, from the repository root:

```sh
sudo apt update
sudo apt install build-essential linux-libc-dev
make -C linux test
./linux/nib-linux --list
```

Alternatively run the hardware-free tests with `docker build -f linux/Dockerfile .`. The build tests mapping, buttons, filter state, pen lifts, evdev frames, event loss and output encoding. Containers and WSL are for build tests. Test real cursor movement in a native Linux desktop session.

## First run

Keep the kernel Wacom driver loaded. Close other userspace tablet drivers. The device must expose ABS_X, ABS_Y and BTN_TOOL_PEN. Only use an event node listed by the program. Replace event7 below with your own pen node. Device numbers can change after reconnecting.

```sh
./linux/nib-linux /dev/input/event7 --dry-run --rotate 180
```

Move the pen. Each line gives monotonic nanoseconds, proximity, X and Y (0–65535), then left, right and middle button states. Dry run leaves the normal desktop input path alone. Press Ctrl+C to stop.

For live output, load the uinput module if required with `sudo modprobe uinput`. The process needs read access to the selected pen node and write access to /dev/uinput. Grant access only to trusted processes. Avoid global permissions on input devices. For a temporary session, an administrator can use the following with the correct pen node and the acl package installed:

```sh
sudo setfacl -m "u:$USER:r" /dev/input/event7
sudo setfacl -m "u:$USER:w" /dev/uinput
./linux/nib-linux /dev/input/event7 --rotate 180 --quiet 5
```

The live driver grabs only the selected pen. Ctrl+C, disconnect or exit releases it. Restart after reconnecting. Remove temporary ACL entries with `sudo setfacl -x "u:$USER" /dev/input/event7 /dev/uinput` only if you added them and had no earlier entries. No permanent service or system rules are installed.

## Controls

- Full area and hover movement by default. Use `--size 152 95` to supply CTL-472 physical dimensions if evdev reports no resolution.
- `--area 65 36.56 76 47.5` sets width, height, centre X and centre Y in mm. Positions outside the area clamp to its edges. Rotation is clockwise in steps of 90 degrees.
- `--click` enables left click on tip contact. `--buttons` maps the two barrel switches to right and middle click.
- Filters run in order: `--quiet 5`, `--anti 0.5`, `--smooth 2`, `--radial 0.3`, `--follow 1`, `--devocub 15` with optional `--predict`. Quiet uses an in-memory noise estimate. Devocub updates once per pen frame using the measured interval. Start with one filter.
- Raw input example for the full CTL-472 area rotated by 180 degrees: `./linux/nib-linux /dev/input/event7 --size 152 95 --rotate 180`.

## Scope

Desktop mapping depends on compositor support for absolute mice. The Linux backend has no Windows UI, statistics, Immediate timer, pressure output, eraser, express keys or persistent profile import. It requires a kernel-supported tablet. The Windows benchmark does not describe Linux latency. Physical CTL-472 testing on Linux is still pending.

GPL-3.0-only. See [license](../LICENSE), [credits](../THIRD-PARTY.txt) and [shared filter sources](../core/src/).
