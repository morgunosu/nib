// SPDX-License-Identifier: GPL-3.0-only
#include "pen.hpp"
#include <cassert>
#include <iostream>
#ifdef __linux__
#include "events.hpp"
#endif

using namespace pen;
int main() {
    Axis x{10,15210,100},y{20,9520,100};
    int64_t t=nib::qpf();
    Options o;
    Engine raw(o,x,y);
    assert((raw.frame({7610,4770,true,true,true,true},t)==Cursor{32768,32768}));
    o.click=o.buttons=true;
    for (int rot:{0,90,180,270}) {
        o.rotate=rot;
        Engine e(o,x,y);
        assert((e.frame({10,20,true,true,true,true},t)==Cursor{
            rot==90||rot==180?65535:0,rot==180||rot==270?65535:0,true,true,true}));
        assert(e.frame({},t)==Cursor{});
    }
    o.area=true; o.width=60; o.height=35; o.cx=76; o.cy=47.5; o.rotate=0;
    Engine clipped(o,x,y);
    assert((clipped.frame({15210,20,true},t)==Cursor{65535,0}));
    bool rejected=false;
    try { Engine invalid(o,{0,0,0},y); } catch(const std::invalid_argument&) {rejected=true;}
    assert(rejected);
    o.area=false;
    for (int hz:{100,133,266,500,700,1000}) {
        for (int i=0;i<8;++i) {
            Options f;
            f.p.quietOn=i==0||i==7;
            f.p.antichatterOn=i==1||i==7;
            f.p.smoothOn=i==2||i==7;
            f.p.radialOn=i==3||i==7;
            f.p.rfOn=i==4||i==7;
            f.latency=i>=5?15:0;
            f.predict=i>=6;
            Engine e(f,x,y);
            for (int j=0;j<10000;++j) {
                t+=nib::qpf()/hz;
                Cursor c=e.frame({7610+int(5000*std::sin(j*.01)),4770+int(3000*std::cos(j*.01)),true},t);
                assert(c.x>=0&&c.x<=65535&&c.y>=0&&c.y<=65535);
            }
            e.frame({},t);
            assert((e.frame({15210,9520,true},t)==Cursor{65535,65535}));
        }
    }
    std::cout<<"mapping, clipping, lift, buttons and 480000 filter frames passed\n";
#ifdef __linux__
    Frames frames;
    int recovery=0;
    auto push=[&](int type,int code,int value){
        input_event e{};
        e.type=type; e.code=code; e.value=value;
        return frames.push(e,[&]{++recovery; return Sample{30,40,true};});
    };
    assert(!push(EV_KEY,BTN_TOOL_PEN,1));
    assert(!push(EV_KEY,BTN_TOUCH,1));
    assert(!push(EV_ABS,ABS_X,42));
    auto a=push(EV_SYN,SYN_REPORT,0);
    assert(a&&a->x==42&&a->in&&a->tip);
    assert(!push(EV_ABS,ABS_Y,43));
    assert(push(EV_SYN,SYN_REPORT,0)->x==42);
    assert(!push(EV_SYN,SYN_DROPPED,0)->in);
    assert(!push(EV_KEY,BTN_TOUCH,1));
    a=push(EV_SYN,SYN_REPORT,0);
    assert(recovery==1&&a->x==30&&!a->tip);
    int count=0;
    emit({},false,[&](int type,int,int value){assert(type!=EV_ABS&&!value);++count;});
    assert(count==4);
    std::cout<<"evdev frames, SYN_DROPPED recovery and release passed\n";
#endif
}
