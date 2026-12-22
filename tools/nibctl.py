#!/usr/bin/env python3
"""
nibctl - talk to nib core from a terminal.

  nibctl.py                 print state (tablet, screen, profile, conflicts)
  nibctl.py debug [sec]     stream stats / pen lines for a few seconds
  nibctl.py send <cmd;...>  send raw protocol lines (';' separated), print replies for 1 s
  nibctl.py log             print the core's recent log

single threaded on purpose: a synchronous pipe handle serialises reads and writes,
so we only read what PeekNamedPipe says is already there.
"""
import ctypes
import msvcrt
import sys
import time

PIPE = r"\\.\pipe\nib-core"
k32 = ctypes.windll.kernel32


def open_pipe(timeout=3.0):
    end = time.time() + timeout
    while True:
        try:
            return open(PIPE, "r+b", buffering=0)
        except OSError:
            if time.time() > end:
                sys.exit("nib core is not running")
            time.sleep(0.1)


class Conn:
    def __init__(self):
        self.f = open_pipe()
        self.h = msvcrt.get_osfhandle(self.f.fileno())
        self.buf = b""

    def send(self, line):
        data = line.encode()
        if len(data) > 16384:
            raise ValueError("command too long")
        self.f.write(data + b"\n")

    def pump(self, seconds):
        out, end = [], time.time() + seconds
        while time.time() < end:
            avail = ctypes.c_ulong(0)
            if not k32.PeekNamedPipe(self.h, None, 0, None, ctypes.byref(avail), None):
                break
            if avail.value:
                self.buf += self.f.read(min(65536, avail.value))
                while b"\n" in self.buf:
                    line, self.buf = self.buf.split(b"\n", 1)
                    if len(line) > 65536 or len(out) >= 32768:
                        raise ValueError("oversized reply")
                    out.append(line.decode("utf-8", "replace"))
                if len(self.buf) > 65536:
                    raise ValueError("oversized line")
            else:
                time.sleep(0.01)
        return out


def main():
    args = sys.argv[1:]
    mode = args[0] if args else "state"
    c = Conn()
    first = c.pump(0.6)
    if mode == "debug":
        c.send("debug on")
        lines = c.pump(float(args[1]) if len(args) > 1 else 3)
        c.send("debug off")
        lines += c.pump(0.2)
        print("\n".join(l for l in lines if l.startswith(("stats", "pen", "ok", "err"))))
    elif mode == "send":
        for cmd in " ".join(args[1:]).split(";"):
            c.send(cmd.strip())
        print("\n".join(l for l in c.pump(1.0) if not l.startswith("log ")))
    elif mode == "log":
        print("\n".join(l[4:] for l in first if l.startswith("log ")))
    else:
        print("\n".join(l for l in first if not l.startswith("log ")))
    sys.stdout.flush()


if __name__ == "__main__":
    main()
