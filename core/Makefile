# nib core - build with mingw-w64 (gcc 13+):  mingw32-make -C core
CXX      ?= g++
WINDRES  ?= windres
OUT      := build

CXXFLAGS := -std=c++20 -O3 -flto=4 -pipe -Wall -Wextra -Wno-unused-parameter -Wno-cast-function-type \
            -DUNICODE -D_UNICODE -D_WIN32_WINNT=0x0A00 -fno-rtti -march=x86-64-v2
LDFLAGS  := -O3 -flto=4 -static -s -Wl,--gc-sections -Wl,--no-insert-timestamp
LIBS     := -ladvapi32 -lhid -lsetupapi -lcfgmgr32 -lavrt -lwinmm -lole32 -lshell32 -luuid

SRC  := src/main.cpp src/common.cpp src/log.cpp src/hid.cpp src/profile.cpp src/output.cpp src/engine.cpp src/ipc.cpp \
        src/parsers.cpp src/devices.gen.cpp
OBJ  := $(patsubst src/%.cpp,$(OUT)/%.o,$(SRC))
HDR  := $(wildcard src/*.h)

all: $(OUT)/nib-core.exe $(OUT)/nibtest.exe $(OUT)/ipctest.exe $(OUT)/resampletest.exe

$(OUT):
	mkdir $(OUT)

$(OUT)/%.o: src/%.cpp $(HDR) Makefile | $(OUT)
	$(CXX) $(CXXFLAGS) -c $< -o $@

$(OUT)/nib-core.res.o: nib-core.rc ../assets/nib.ico | $(OUT)
	$(WINDRES) $< -O coff -o $@

$(OUT)/nib-core.exe: $(OBJ) $(OUT)/nib-core.res.o
	$(CXX) -mwindows $^ -o $@ $(LDFLAGS) $(LIBS)

$(OUT)/nibtest.exe: test/nibtest.cpp $(OUT)/common.o $(OUT)/profile.o $(OUT)/parsers.o $(OUT)/devices.gen.o $(OUT)/log.o $(HDR) | $(OUT)
	$(CXX) $(CXXFLAGS) test/nibtest.cpp $(OUT)/common.o $(OUT)/profile.o $(OUT)/parsers.o $(OUT)/devices.gen.o $(OUT)/log.o \
	    -o $@ $(LDFLAGS) -lole32 -lshell32 -luuid

# the pipe server on its own test pipe, around an engine that is never started (tests/DiffTest drives it)
IPCTEST_OBJ := $(OUT)/common.o $(OUT)/log.o $(OUT)/hid.o $(OUT)/profile.o $(OUT)/output.o $(OUT)/engine.o \
               $(OUT)/parsers.o $(OUT)/devices.gen.o

$(OUT)/ipc-test.o: src/ipc.cpp $(HDR) Makefile | $(OUT)
	$(CXX) $(CXXFLAGS) -DNIB_TEST_PIPE -c $< -o $@

$(OUT)/ipctest.exe: test/ipctest.cpp $(OUT)/ipc-test.o $(IPCTEST_OBJ) $(HDR) | $(OUT)
	$(CXX) $(CXXFLAGS) test/ipctest.cpp $(OUT)/ipc-test.o $(IPCTEST_OBJ) -o $@ $(LDFLAGS) $(LIBS)

RESAMPLE_OBJ := $(filter-out $(OUT)/output.o,$(IPCTEST_OBJ))
$(OUT)/resampletest.exe: test/resampletest.cpp src/output.cpp $(RESAMPLE_OBJ) $(HDR) | $(OUT)
	$(CXX) $(CXXFLAGS) test/resampletest.cpp $(RESAMPLE_OBJ) -o $@ $(LDFLAGS) $(LIBS)

clean:
	rm -rf $(OUT)

.PHONY: all clean
