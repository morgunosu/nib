FROM ubuntu:24.04 AS test
RUN apt-get update && apt-get install -y --no-install-recommends g++ make linux-libc-dev
WORKDIR /src
COPY core/src/*.h core/src/
COPY core/src/common.cpp core/src/profile.cpp core/src/
COPY linux/ linux/
RUN make -C linux test
CMD ["./linux/test-linux"]
