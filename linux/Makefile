CXX ?= g++
CPPFLAGS += -I../core/src
CXXFLAGS ?= -O2
CXXFLAGS += -std=c++20 -Wall -Wextra -Wpedantic
HEADERS = pen.hpp events.hpp $(wildcard ../core/src/*.h)

.PHONY: all test
all: nib-linux
nib-linux: main.cpp $(HEADERS)
	$(CXX) $(CPPFLAGS) $(CXXFLAGS) $< -o $@
test-linux: test.cpp $(HEADERS)
	$(CXX) $(CPPFLAGS) $(CXXFLAGS) $< -o $@
test: nib-linux test-linux
	./test-linux
	./nib-linux --help
	! ./nib-linux /dev/null --dry-run
	! ./nib-linux /dev/null --rotate 45
	! ./nib-linux /dev/null --area nan 20 10 10
