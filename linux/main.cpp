// SPDX-License-Identifier: GPL-3.0-only
#include "events.hpp"
#include <array>
#include <ctime>
#include <linux/uinput.h>
#include <sys/ioctl.h>
#include <fcntl.h>
#include <poll.h>
#include <unistd.h>
#include <csignal>
#include <iostream>
#include <system_error>
#include <cstdlib>
#include <cerrno>
#include <filesystem>

using namespace pen;
namespace gui_platform {
volatile sig_atomic_t stop;
void signalStop(int) { stop=1; }
int checked(int r,const char* msg) {
    if (r<0) throw std::system_error(errno,std::generic_category(),msg);
    return r;
}
struct File {
    int fd;
    File(const char* path,int flags):fd(checked(open(path,flags|O_CLOEXEC),path)) {}
    File(const File&)=delete;
    ~File(){ close(fd); }
};
input_absinfo axis(int fd,int code) {
    input_absinfo info{};
    checked(ioctl(fd,EVIOCGABS(code),&info),"read axis");
    return info;
}
using Bits=std::array<unsigned char,KEY_MAX/8+1>;
bool has(const Bits& b,int code) { return b[code/8] & (1u<<(code%8)); }
bool stylus(int fd) {
    Bits keys{},axes{};
    return ioctl(fd,EVIOCGBIT(EV_KEY,sizeof keys),keys.data())>=0 &&
           ioctl(fd,EVIOCGBIT(EV_ABS,sizeof axes),axes.data())>=0 &&
           has(keys,BTN_TOOL_PEN)&&has(axes,ABS_X)&&has(axes,ABS_Y);
}
Sample snapshot(int fd) {
    Bits b{};
    checked(ioctl(fd,EVIOCGKEY(sizeof b),b.data()),"read pen state");
    input_absinfo pressure{};
    ioctl(fd,EVIOCGABS(ABS_PRESSURE),&pressure);
    return {axis(fd,ABS_X).value,axis(fd,ABS_Y).value,has(b,BTN_TOOL_PEN),
            has(b,BTN_TOUCH),has(b,BTN_STYLUS),has(b,BTN_STYLUS2),pressure.value,has(b,BTN_TOOL_RUBBER)};
}
struct Pointer {
    File out{"/dev/uinput",O_WRONLY};
    explicit Pointer(bool extended=false) {
        int fd=out.fd;
        checked(ioctl(fd,UI_SET_EVBIT,EV_KEY),"enable buttons");
        for (int code:{BTN_LEFT,BTN_RIGHT,BTN_MIDDLE})
            checked(ioctl(fd,UI_SET_KEYBIT,code),"button");
        if (extended) for(int key:{BTN_SIDE,BTN_EXTRA}) checked(ioctl(fd,UI_SET_KEYBIT,key),"side button");
        checked(ioctl(fd,UI_SET_EVBIT,EV_ABS),"enable axes");
        for (int code:{ABS_X,ABS_Y}) {
            checked(ioctl(fd,UI_SET_ABSBIT,code),"axis");
            uinput_abs_setup a{};
            a.code=code; a.absinfo.maximum=65535;
            checked(ioctl(fd,UI_ABS_SETUP,&a),"absolute range");
        }
        uinput_setup dev{};
        std::strcpy(dev.name,"nib absolute pointer");
        dev.id={BUS_VIRTUAL,0x1,0x1,1};
        checked(ioctl(fd,UI_DEV_SETUP,&dev),"pointer setup");
        checked(ioctl(fd,UI_DEV_CREATE),"create pointer");
    }
    void send(Cursor c,bool in) {
        input_event events[6]{};
        size_t n=0;
        emit(c,in,[&](int type,int code,int value){
            auto& e=events[n++]; e.type=type; e.code=code; e.value=value;
        });
        ssize_t len=n*sizeof(input_event),r;
        do { r=write(out.fd,events,len); } while(r<0 && errno==EINTR);
        if (checked(r,"uinput write")!=len) throw std::runtime_error("short uinput write");
    }
    ~Pointer() {
        try { send({},false); } catch (...) {}
        ioctl(out.fd,UI_DEV_DESTROY);
    }
};
int listPens() {
    int n=0;
    for (auto& e:std::filesystem::directory_iterator("/dev/input")) {
        if (!e.path().filename().string().starts_with("event")) continue;
        int fd=open(e.path().c_str(),O_RDONLY|O_NONBLOCK|O_CLOEXEC);
        if (fd<0) continue;
        if (stylus(fd)) {
            char name[256]{};
            ioctl(fd,EVIOCGNAME(sizeof name-1),name);
            std::cout<<e.path().string()<<"  "<<name<<'\n'; ++n;
        }
        close(fd);
    }
    if (!n) std::cerr<<"No readable pen devices in /dev/input.\n";
    return n?0:1;
}
}

using namespace gui_platform;
#include "desktop.hpp"

int main(int argc,char** argv) try {
    if(argc==5 && (std::string_view(argv[1])=="--gui" || std::string_view(argv[1])=="--gui-test"))
        return gui::run(argv[2],std::stoi(argv[3]),std::stoi(argv[4]),std::string_view(argv[1])=="--gui-test");
    if (argc==2 && std::string_view(argv[1])=="--list") return listPens();
    if (argc<2 || std::string_view(argv[1])=="--help") {
        std::cout<<"nib-linux --list | /dev/input/eventN [--dry-run] [--click] [--buttons]\n"
          "  [--size W H] [--area W H CX CY] [--rotate 0|90|180|270]\n"
          "  [--quiet K] [--anti MM] [--smooth MS] [--radial MM] [--follow MM]\n"
          "  [--devocub MS [--predict]]\n";
        return argc<2?2:0;
    }
    Options opt;
    bool dry=false;
    double w=0,h=0;
    for (int i=2;i<argc;++i) {
        std::string_view arg=argv[i];
        auto num=[&](double lo=.001,double hi=10000.) {
            if (++i>=argc) throw std::invalid_argument("missing number");
            char* end=nullptr;
            double x=std::strtod(argv[i],&end);
            if (end==argv[i]||*end||!(lo<=x&&x<=hi)) throw std::invalid_argument("invalid number");
            return x;
        };
        auto& p=opt.p;
        if (arg=="--dry-run") dry=true;
        else if (arg=="--click") opt.click=true;
        else if (arg=="--buttons") opt.buttons=true;
        else if (arg=="--size") { w=num(); h=num(); }
        else if (arg=="--area") {
            opt.area=true; opt.width=num(); opt.height=num(); opt.cx=num(); opt.cy=num();
        } else if (arg=="--rotate") {
            double angle=num(0,270);
            if (std::fmod(angle,90)) throw std::invalid_argument("invalid rotation");
            opt.rotate=int(angle);
        } else if (arg=="--quiet") { p.quietOn=true; p.quietK=num(.01,100); }
        else if (arg=="--anti") { p.antichatterOn=true; p.antichatterMm=num(); }
        else if (arg=="--smooth") { p.smoothOn=true; p.smoothMs=num(); }
        else if (arg=="--radial") { p.radialOn=true; p.radialMm=num(); }
        else if (arg=="--follow") { p.rfOn=true; p.rfOuter=num(); }
        else if (arg=="--devocub") opt.latency=num(.01,1000);
        else if (arg=="--predict") opt.predict=true;
        else throw std::invalid_argument("unknown option: "+std::string(arg));
    }
    if (opt.predict && !opt.latency) throw std::invalid_argument("--predict needs --devocub");
    File source(argv[1],O_RDONLY|O_NONBLOCK);
    int fd=source.fd;
    if (!stylus(fd)) throw std::invalid_argument("select an evdev pen node with ABS_X/Y");
    int clock=CLOCK_MONOTONIC;
    checked(ioctl(fd,EVIOCSCLOCKID,&clock),"monotonic clock");
    auto range=[&](int code,double mm) {
        auto a=axis(fd,code);
        return Axis{a.minimum,a.maximum,mm?(double(a.maximum)-a.minimum)/mm:double(a.resolution)};
    };
    Engine engine(opt,range(ABS_X,w),range(ABS_Y,h));
    std::signal(SIGINT,signalStop);
    std::signal(SIGTERM,signalStop);
    std::optional<Pointer> pointer;
    if (!dry) {
        pointer.emplace();
        checked(ioctl(fd,EVIOCGRAB,1),"grab pen");
    }
    Frames frames;
    frames.init(snapshot(fd));
    pollfd wait{fd,POLLIN,0};
    while (!stop) {
        int rc=poll(&wait,1,100);
        if (rc<0&&errno==EINTR) continue;
        if (!checked(rc,"poll")) continue;
        if (wait.revents&(POLLERR|POLLHUP|POLLNVAL)) throw std::runtime_error("pen disconnected");
        input_event events[64];
        auto len=read(fd,events,sizeof events);
        if (len<0 && (errno==EAGAIN||errno==EINTR)) continue;
        if (!checked(len,"read pen") || len%sizeof(input_event)) throw std::runtime_error("invalid input stream");
        for (size_t i=0;i<size_t(len)/sizeof(input_event);++i) {
            auto& e=events[i];
            auto s=frames.push(e,[&]{return snapshot(fd);});
            if (!s) continue;
            auto t=int64_t(e.input_event_sec)*1000000000LL+e.input_event_usec*1000LL;
            Cursor c=engine.frame(*s,t);
            if (dry) std::cout<<t<<' '<<s->in<<' '<<c.x<<' '<<c.y<<' '<<c.left<<' '<<c.right<<' '<<c.middle<<'\n';
            else pointer->send(c,s->in);
        }
    }
    return 0; // closing the source descriptor also releases EVIOCGRAB
} catch (const std::exception& ex) {
    std::cerr<<"nib-linux: "<<ex.what()<<'\n';
    return 1;
}
