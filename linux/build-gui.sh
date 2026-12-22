#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
out="${1:-$PWD/linux/build/gui}"
mkdir -p "$out"
make -C linux test
python3 linux/test-gui.py linux/nib-linux
dotnet publish ui/Nib.csproj -c Release -p:LinuxGui=true -r linux-x64 --self-contained true -o "$out"
g++ -std=c++20 -O2 -Wall -Wextra -shared -fPIC linux/gui/lab.cpp -lX11 -o "$out/libnib-lab.so"
install -m 755 linux/nib-linux "$out/"
cp LICENSE THIRD-PARTY.txt linux/README.md "$out/"
