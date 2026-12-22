// SPDX-License-Identifier: GPL-3.0-only
#pragma once
#include "mapper.h"
#include "trace.h"
#include "keys.h"
#include <memory>
#include <fstream>
#include <sstream>
#include <sys/stat.h>

namespace gui {
using namespace nib;
using std::string;
using std::cout;
namespace fs=std::filesystem;

inline int keyCode(unsigned vk) {
    static constexpr int letters[]={KEY_A,KEY_B,KEY_C,KEY_D,KEY_E,KEY_F,KEY_G,KEY_H,KEY_I,KEY_J,
        KEY_K,KEY_L,KEY_M,KEY_N,KEY_O,KEY_P,KEY_Q,KEY_R,KEY_S,KEY_T,KEY_U,KEY_V,KEY_W,KEY_X,KEY_Y,KEY_Z};
    if(vk>='A'&&vk<='Z') return letters[vk-'A'];
    if(vk>='1'&&vk<='9') return KEY_1+vk-'1';
    if(vk>=112&&vk<=121) return KEY_F1+vk-112;
    if(vk>=124&&vk<=135) return KEY_F13+vk-124;
    static constexpr int keypad[]={KEY_KP0,KEY_KP1,KEY_KP2,KEY_KP3,KEY_KP4,KEY_KP5,KEY_KP6,KEY_KP7,KEY_KP8,KEY_KP9};
    if(vk>=96&&vk<=105) return keypad[vk-96];
    switch(vk){
    case '0':return KEY_0; case 122:return KEY_F11; case 123:return KEY_F12;
    case 0x20:return KEY_SPACE; case 13:return KEY_ENTER; case 27:return KEY_ESC;
    case 9:return KEY_TAB; case 8:return KEY_BACKSPACE; case 45:return KEY_INSERT;
    case 46:return KEY_DELETE; case 36:return KEY_HOME; case 35:return KEY_END;
    case 33:return KEY_PAGEUP; case 34:return KEY_PAGEDOWN; case 38:return KEY_UP;
    case 37:return KEY_LEFT; case 39:return KEY_RIGHT; case 40:return KEY_DOWN;
    case 160:return KEY_LEFTSHIFT; case 161:return KEY_RIGHTSHIFT;
    case 162:return KEY_LEFTCTRL; case 163:return KEY_RIGHTCTRL;
    case 164:return KEY_LEFTALT; case 165:return KEY_RIGHTALT;
    case 91:return KEY_LEFTMETA; case 92:return KEY_RIGHTMETA; case 93:return KEY_MENU;
    case 20:return KEY_CAPSLOCK; case 145:return KEY_SCROLLLOCK; case 144:return KEY_NUMLOCK;
    case 44:return KEY_SYSRQ; case 19:return KEY_PAUSE; case 189:return KEY_MINUS;
    case 187:return KEY_EQUAL; case 219:return KEY_LEFTBRACE; case 221:return KEY_RIGHTBRACE;
    case 220:return KEY_BACKSLASH; case 186:return KEY_SEMICOLON; case 222:return KEY_APOSTROPHE;
    case 188:return KEY_COMMA; case 190:return KEY_DOT; case 191:return KEY_SLASH; case 192:return KEY_GRAVE;
    case 106:return KEY_KPASTERISK; case 107:return KEY_KPPLUS; case 109:return KEY_KPMINUS;
    case 110:return KEY_KPDOT; case 111:return KEY_KPSLASH; case 173:return KEY_MUTE;
    case 174:return KEY_VOLUMEDOWN; case 175:return KEY_VOLUMEUP; case 176:return KEY_NEXTSONG;
    case 177:return KEY_PREVIOUSSONG; case 178:return KEY_STOPCD; case 179:return KEY_PLAYPAUSE;
    default:return 0;
    }
}
struct Keyboard {
    File file{"/dev/uinput",O_WRONLY};
    Keyboard(){
        int fd=file.fd;
        checked(ioctl(fd,UI_SET_EVBIT,EV_KEY),"keyboard");
        for(auto k:kKeys) if(int code=keyCode(k.vk)) checked(ioctl(fd,UI_SET_KEYBIT,code),"key");
        uinput_setup dev{};
        std::strcpy(dev.name,"nib pen bindings");dev.id={BUS_VIRTUAL,1,2,1};
        checked(ioctl(fd,UI_DEV_SETUP,&dev),"keyboard setup");
        checked(ioctl(fd,UI_DEV_CREATE),"create keyboard");
    }
    ~Keyboard(){ioctl(file.fd,UI_DEV_DESTROY);}
};
struct Buttons {
    std::array<bool,6> mouse{};
    std::array<bool,256> keys{};
    void add(const Action& a){
        if(a.kind==ActKind::mouse && a.mouse<mouse.size()) mouse[a.mouse]=true;
        if(a.kind==ActKind::key) for(int i=0;i<a.nkeys;++i) keys[a.vk[i]]=true;
    }
};
struct Packet {
    input_event ev[48]{};
    int count=0;
    void put(int type,int code,int value){
        if(count>=48) throw std::runtime_error("too many bindings");
        auto& e=ev[count++]; e.type=type; e.code=code; e.value=value;
    }
    void flush(int fd){
        if(!count)return;
        put(EV_SYN,SYN_REPORT,0);
        ssize_t n=count*sizeof(input_event),r;
        do{r=write(fd,ev,n);}while(r<0&&errno==EINTR);
        if(checked(r,"write uinput")!=n)throw std::runtime_error("short write");
    }
};
struct Output {
    std::optional<Pointer> pointer;
    std::optional<Keyboard> keyboard;
    Buttons held;
    int x=-1,y=-1;
    void send(int px,int py,Buttons next) {
        Packet mouse,keys;
        if(px>=0&&(x!=px||y!=py)){
            mouse.put(EV_ABS,ABS_X,px); mouse.put(EV_ABS,ABS_Y,py);
        }
        for(int i=1;i<=5;i++)if(held.mouse[i]!=next.mouse[i])
            mouse.put(EV_KEY,BTN_LEFT+i-1,next.mouse[i]);
        if(held.keys!=next.keys){
            for(int pass=0;pass<4;pass++) for(int v=1;v<256;v++){
                bool mod=(v>=160&&v<=165)||v==91||v==92;
                if(held.keys[v]!=next.keys[v] && pass==(next.keys[v]?(mod?2:3):(mod?1:0)))
                    if(int code=keyCode(v)) keys.put(EV_KEY,code,next.keys[v]);
            }
        }
        if(pointer){
            if(keys.count){
                if(!keyboard) keyboard.emplace();
                keys.flush(keyboard->file.fd);
            }
            mouse.flush(pointer->out.fd);
        }
        x=px;y=py;held=next;
    }
    ~Output(){try{send(-1,-1,{});}catch(...){}}
};

inline void saveText(const fs::path& path,const string& data) {
    auto tmp=path; tmp+=".tmp.XXXXXX";
    string name=tmp.string();
    int fd=checked(mkstemp(name.data()),"temporary profile");
    ssize_t n=write(fd,data.data(),data.size());
    int status=close(fd);
    if(n!=ssize_t(data.size())||status||rename(name.c_str(),path.c_str())){
        unlink(name.c_str()); throw std::runtime_error("could not save profile");
    }
}
struct TracePoint {int64_t time;double x,y,noise;};
struct Session {
    Output out;
    Mapper map;
    Profile saved,edited,active,traceProfile;
    NoiseModel noise;
    Filters filters;
    RadialFollow follow;
    Devocub dc;
    DevocubClock dcClock;
    Motion motion;
    PredictionBudget budget;
    Frames frames;
    Axis ax{0,15200,100},ay{0,9500,100};
    fs::path dir,path;
    string name="test pen",id="056a 037a";
    int width,height,pressure=2047;
    bool debug=false,record=false,configured=false;
    std::vector<TracePoint> trace;
    std::array<unsigned,96*60> heat{};
    int64_t last=0,next=0,lastPrint=0,recordAt=0;
    double period=0,fx=0,fy=0,vx=0,vy=0;
    int band=1;
    Buttons buttons;
    uint64_t total=0,sent=0;
    std::vector<double> delays;
    int64_t pending=0;
    struct Center { double x=0,y=0; unsigned n=0; };
    std::vector<Center> centers;
    double activeMs=0;
    void clearHeat(){ heat.fill(0); centers.clear(); activeMs=0; }
    std::vector<double> intervals,costs;
    Sample recent{};
    Session(fs::path base,int w,int h):dir(base/"tablets"),width(w),height(h) {
        fs::create_directories(dir);
    }
    void reset(){
        pending=0;
        last=next=0; fx=fy=vx=vy=0;
        filters.reset(); follow.reset(); dc.reset(); dcClock={}; motion={}; budget={};
        noise.reset_history(); buttons={}; out.send(-1,-1,{});
    }
    void apply(Profile p){
        if(!(p.tablet.w>0&&p.tablet.h>0&&p.display.w>0&&p.display.h>0)) throw std::runtime_error("invalid area");
        reset();active=p;
        map.build(p,ax.size(),ay.size(),ax.hi-ax.lo,ay.hi-ay.lo);
        filters.configure(p);
        follow.configure(p.rfOuter,p.rfInner,p.rfSmoothing,p.rfKnee,p.rfLeak);
        dc.configure(p.dcLatency,p.dcHz,p.dcStrength,p.dcMultiplier,p.dcOffsetX,p.dcOffsetY,p.dcPredict,
            p.dcPStrength,p.dcPSharpness,p.dcPOffsetX,p.dcPOffsetY);
        if(out.pointer && !out.keyboard && (p.tip.kind==ActKind::key || p.eraser.kind==ActKind::key ||
           p.pen[0].kind==ActKind::key || p.pen[1].kind==ActKind::key)) out.keyboard.emplace();
    }
    void load(){
        TabletSpec tab{}; tab.widthMm=ax.size();tab.heightMm=ay.size();
        Profile p=profile_default(tab,width,height);
        bool exists=fs::exists(path);
        if(exists){
            std::ifstream f(path);
            if(!f||fs::file_size(path)>65536) throw std::runtime_error("profile unreadable");
            std::ostringstream buf; buf<<f.rdbuf();
            string warn;profile_from_text(buf.str(),p,warn);
            if(!warn.empty())cout<<"warn check profile settings\n";
        }
        apply(p);edited=saved=p;
        cout<<"profile-begin "<<(exists?"saved":"default")<<"\n"<<profile_to_text(p,name)<<"profile-end\n"<<std::flush;
    }
    void announce(){
        path=dir/(id.substr(0,4)+"-"+id.substr(5)+".conf");
        cout<<"tablet "<<id<<' '<<ax.size()<<' '<<ay.size()<<' '<<ax.hi-ax.lo<<' '<<ay.hi-ay.lo
            <<' '<<pressure<<" 2 0 0 "<<name<<"\nlog connected to "<<name<<'\n';
        load(); configured=true;
        std::ifstream model(path.string()+".noise");
        double n,v;
        for(int i=0;i<NoiseModel::kBuckets&&model>>n>>v;i++)
            if(std::isfinite(n)&&std::isfinite(v)&&n>=0&&v>=0){noise.n[i]=n;noise.s2[i]=v;}
    }
    void saveNoise(){
        std::ostringstream model;
        model.precision(17);
        for(int i=0;i<NoiseModel::kBuckets;i++) model<<noise.n[i].load()<<' '<<noise.s2[i].load()<<'\n';
        saveText(path.string()+".noise",model.str());
    }
    ~Session(){if(configured)try{saveNoise();}catch(...){}}
    void position(double a,double b){
        double x,y;
        if(!map.to_px(a,b,x,y)||!std::isfinite(x)||!std::isfinite(y)){
            out.send(-1,-1,{});return;
        }
        int prevX=out.x,prevY=out.y;
        out.send(int(std::round(65535*std::clamp(x/width,0.,1.))),
                 int(std::round(65535*std::clamp(y/height,0.,1.))),buttons);
        if(prevX!=out.x||prevY!=out.y){
            if(pending && delays.size()<4096) delays.push_back(ticks_to_ms(qpc()-pending)*1000);
            pending=0;
        }
        sent++;
    }
    int64_t tick()const{return int64_t(1e9/(active.dcOn?active.dcHz:active.rsHz));}
    void timer(int64_t now){
        if(!next||now<next)return;
        double age=ticks_to_ms(now-last);
        if(!last||age>=std::max(3.,1.5*period)){next=0;return;}
        if(active.dcOn){
            float x,y;dc.tick(x,y);position(x,y);
        }else if(active.rsImmediate){
            int64_t interval=int64_t(period*1e6);
            if(!budget.allows(now,last,interval)){next=0;return;}
            float k=motion.lead(age,period,active.rsPredict);
            if(k>0){position(fx+k*motion.vx,fy+k*motion.vy);budget.complete(qpc(),last,interval,qpf());}
            if(age>=period*.5){next=0;return;}
        }else{
            double k=std::min(age,period)+(active.rsPredict-1)*period;
            position(fx+k*vx,fy+k*vy);
        }
        next+=tick();if(next<=now)next=now+tick();
    }
    void frame(Sample s,int64_t t){
        recent=s;
        if(!s.in){reset();return;}
        int64_t begin=qpc();
        double d=last?ticks_to_ms(t-last):0;
        if(d<=0||d>=30){reset();d=0;}
        if(d>0){period=period?.9*period+.1*d:d;if(intervals.size()<4096)intervals.push_back(d);}
        last=t;total++;pending=begin;
        double a=ax.mm(s.x),b=ay.mm(s.y);
        band=s.tip?0:1;
        noise.feed(a,b,band,d);
        double sigma=noise.sigma_or(band,.03);
        if(record && trace.size()<5600 && t-recordAt<4000000000LL) trace.push_back({t,a,b,sigma});
        int i=std::clamp(int(a*96/ax.size()),0,95)+96*std::clamp(int(b*60/ay.size()),0,59);
        heat[i]++;
        if(centers.empty() || int(activeMs/10000)!=int((activeMs+d)/10000)){
            if(centers.size()==360) centers.erase(centers.begin());
            centers.emplace_back();
        }
        activeMs+=d;
        auto& center=centers.back();center.x+=a;center.y+=b;center.n++;
        filters.apply(a,b,t,sigma);
        if(active.rfOn){float x=a,y=b;follow.filter(x,y,ticks_to_ms(t));a=x;b=y;}
        if(d>0){vx=(a-fx)/d;vy=(b-fy)/d;motion.step(a-fx,b-fy,d,period);}
        fx=a;fy=b;
        buttons={};
        if(s.tip&&(pressure<=0||s.pressure*100.>=pressure*active.tipThreshold)) buttons.add(s.eraser?active.eraser:active.tip);
        if(s.side)buttons.add(active.pen[0]);
        if(s.top)buttons.add(active.pen[1]);
        if(active.dcOn){
            dc.consume(a,b);
            if(dcClock.observe(d,1000./active.dcHz)||!next){
                float x,y;dc.tick(x,y);position(x,y);
                next=dcClock.matched?0:t+tick();
            }
        }else if(active.rsOn&&!active.rsImmediate){
            if(!next){position(a,b);next=t+tick();}
        }else{
            position(a,b);
            if(active.rsOn){
                int64_t interval=int64_t(period*1e6);
                budget.readerDone(qpc(),t,interval,qpf());
                next=budget.schedule(t,interval,tick())&&active.rsPredict>0?t+tick():0;
            }
        }
        if(costs.size()<4096) costs.push_back(ticks_to_ms(qpc()-begin)*1000);
    }
    int64_t statsStart=0;
    void report(int64_t now){
        if(!statsStart) statsStart=now;
        if(!lastPrint){lastPrint=now;return;}
        double ms=ticks_to_ms(now-lastPrint);
        if(ms<100)return;
        lastPrint=now;
        auto quant=[](std::vector<double>& v,int p){
            return v.empty()?0.:v[(v.size()-1)*p/100];
        };
        ms=ticks_to_ms(now-statsStart);
        if(ms>=1000){
            statsStart=now;
            std::sort(intervals.begin(),intervals.end());std::sort(costs.begin(),costs.end());
            double avg=0,jitter=0,cost=0;
            for(double x:intervals)avg+=x/intervals.size();
            for(double x:intervals)jitter+=(x-avg)*(x-avg)/intervals.size();
            for(double x:costs)cost+=x/costs.size();
            double hz=costs.size()*1000./ms;
            if(debug){
                std::sort(delays.begin(),delays.end());
                cout<<"stats "<<hz<<' '<<avg<<' '<<quant(intervals,0)<<' '<<quant(intervals,100)<<' '
                    <<quant(intervals,99)<<' '<<sqrt(jitter)<<' '<<(intervals.empty()?0.:1000/intervals.front())
                    <<' '<<total<<' '<<cost<<' '<<quant(costs,100)<<' '<<sent*1000./ms
                    <<' '<<quant(delays,50)<<' '<<quant(delays,95)<<' '<<quant(delays,99)
                    <<' '<<delays.size()<<' '<<costs.size()<<'\n';
            }
            intervals.clear();costs.clear();delays.clear();sent=0;pending=0;
        }
        cout<<"pen "<<recent.in<<' '<<recent.x-ax.lo<<' '<<recent.y-ay.lo<<' '<<recent.pressure
            <<' '<<(int(recent.side)+2*recent.top)<<' '<<recent.eraser<<" 0 0 evdev\n";
        cout<<"noise "<<band<<' '<<int(filters.lastQuietRadius.load()*1000);
        for(int i=0;i<NoiseModel::kBuckets;i++)cout<<' '<<noise.n[i].load()<<' '<<noise.sigma(i)*1000;
        cout<<'\n'<<std::flush;
    }
    void heatmap(unsigned id){
        unsigned peak=*std::max_element(heat.begin(),heat.end());
        uint64_t count=0,col[96]{},row[60]{};
        for(size_t i=0;i<heat.size();i++){count+=heat[i];col[i%96]+=heat[i];row[i/96]+=heat[i];}
        cout<<"heat-begin 96 60 "<<peak<<' '<<count<<' '<<id<<'\n';
        for(size_t i=0;i<heat.size();i++){
            int level=heat[i]?std::clamp(int(ceil(62*log1p(heat[i])/log1p(peak))),1,63):0;
            cout<<"0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz-_"[level];
            if(i%96==95)cout<<'\n';
        }
        cout<<"colsum";for(auto v:col)cout<<' '<<v;
        cout<<"\nrowsum";for(auto v:row)cout<<' '<<v;
        cout<<"\nactive-ms "<<int64_t(activeMs);
        for(auto c:centers)cout<<"\ntrail "<<c.x/c.n<<' '<<c.y/c.n<<' '<<c.n;
        cout<<"\nheat-end\n";
    }
};

inline int run(const fs::path& config,int width,int height,bool test){
    if(width<1||height<1)return 2;
    umask(0077);
    std::signal(SIGINT,signalStop);std::signal(SIGTERM,signalStop);
    std::signal(SIGPIPE,SIG_IGN);
    cout<<"hello nib-core "<<kVersion<<" "<<kCodename<<"\nlog linux evdev / uinput\n"<<std::flush;
    std::unique_ptr<File> source;
    std::unique_ptr<Session> pen;
    int64_t retry=0;
    string input,block,kind,warning;
    bool debug=false;
    auto detach=[&]{
        pen.reset();source.reset();retry=qpc()+qpf();
        cout<<"tablet none\n"<<std::flush;
    };
    auto connect=[&]{
        auto session=std::make_unique<Session>(config,width,height);
        if(!test){
            const char* chosen=getenv("NIB_DEVICE");
            for(auto& node:fs::directory_iterator("/dev/input")){
                if(!node.path().filename().string().starts_with("event"))continue;
                if(chosen&&node.path()!=chosen) continue;
                if(access(node.path().c_str(),R_OK))continue;
                auto candidate=std::make_unique<File>(node.path().c_str(),O_RDONLY|O_NONBLOCK);
                if(stylus(candidate->fd)){source=std::move(candidate);break;}
            }
            if(!source) throw std::runtime_error("no readable evdev pen · check /dev/input access");
            int fd=source->fd;
            int clock=CLOCK_MONOTONIC; checked(ioctl(fd,EVIOCSCLOCKID,&clock),"monotonic clock");
            input_id ids{};checked(ioctl(fd,EVIOCGID,&ids),"tablet id");
            char id[16],label[256]{};
            snprintf(id,sizeof id,"%04x %04x",ids.vendor,ids.product);
            session->id=id;ioctl(fd,EVIOCGNAME(sizeof label-1),label);
            session->name=*label?label:"Linux pen";
            for(char& c:session->name)if((unsigned char)c<32||c=='/'||c=='\\')c='_';
            auto range=[&](int code){
                auto a=axis(fd,code);
                return Axis{a.minimum,a.maximum,double(a.resolution)};
            };
            session->ax=range(ABS_X);session->ay=range(ABS_Y);
            if(session->id=="056a 037a"){
                session->name="Wacom CTL-472";
                session->ax.resolution=(session->ax.hi-session->ax.lo)/152.;
                session->ay.resolution=(session->ay.hi-session->ay.lo)/95.;
            }
            input_absinfo info{};ioctl(fd,EVIOCGABS(ABS_PRESSURE),&info);session->pressure=info.maximum;
            session->ax.size();session->ay.size();
            session->out.pointer.emplace();
            checked(ioctl(fd,EVIOCGRAB,1),"grab pen");
            session->frames.init(snapshot(fd));
        }
        session->debug=debug;
        session->announce();pen=std::move(session);warning.clear();
    };
    auto command=[&](string line){
        if(!line.empty()&&line.back()=='\r')line.pop_back();
        if(line=="quit"){stop=1;return;}
        if(line=="detect"){detach();retry=0;return;}
        if(line.starts_with("desktop ")){
            std::istringstream args(line.substr(8));int w,h;
            if(args>>w>>h && w>0&&h>0){
                width=w;height=h;
                if(pen){pen->width=w;pen->height=h;}
            }
            return;
        }
        if(line.starts_with("debug ")){debug=line=="debug on";if(pen)pen->debug=debug;return;}
        if(!pen)return;
        auto& p=*pen;
        if(line=="profile-begin"||line=="preview-begin"){block.clear();kind=line;}
        else if(line=="profile-end"&&!kind.empty()){
            string warn;Profile next=p.edited;
            profile_from_text(block,next,warn);
            bool edit=kind=="profile-begin";kind.clear();
            p.apply(next);if(edit)p.edited=next;
            if(!warn.empty())cout<<"warn invalid profile fields\n";
            cout<<"ok profile\n";
        }else if(!kind.empty()){
            if(block.size()+line.size()>65536) throw std::runtime_error("oversized profile");
            block+=line+'\n';
        }else if(line=="save"){
            saveText(p.path,profile_to_text(p.edited,p.name));p.saved=p.edited;cout<<"ok save\n";
        }else if(line=="reload")p.load();
        else if(line=="preview-end")p.apply(p.edited);
        else if(line=="noise-reset"){p.noise.reset();p.saveNoise();}
        else if(line=="heat-reset")p.clearHeat();
        else if(line.starts_with("heat "))p.heatmap(std::stoul(line.substr(5)));
        else if(line=="trace-start"){p.trace.clear();p.recordAt=qpc();p.traceProfile=p.active;p.record=true;}
        else if(line=="trace-read"){p.record=false;cout<<filter_trace(p.trace,p.traceProfile)<<'\n';}
        else if(test&&line=="simulate"){
            auto start=qpc();
            for(int i=0;i<1000;++i){
                int64_t t=start+i*1000000LL;
                p.frame({2000+i*10,4750,true,false,false,false},t);
                p.timer(t+500000);
            }
            cout<<"sample "<<p.out.x<<' '<<p.out.y<<" reports "<<p.total<<" sends "<<p.sent<<'\n';
            p.frame({},start+1000000000);
        }
    };
    while(!stop&&cout){
        if(!pen&&qpc()>=retry){
            try{connect();}
            catch(const std::exception& e){
                source.reset();retry=qpc()+2*qpf();
                if(warning!=e.what()){
                    warning=e.what();
                    cout<<"tablet none\nlog "<<warning<<"\nwarn "<<warning<<'\n'<<std::flush;
                }
            }
        }
        pollfd fds[2]={{STDIN_FILENO,POLLIN,0},{source?source->fd:-1,POLLIN,0}};
        int64_t due=pen&&pen->next?std::clamp<int64_t>(pen->next-qpc(),0,100000000):100000000;
        timespec wait{0,long(due)};
        int rc=ppoll(fds,2,&wait,nullptr);
        if(rc<0&&errno==EINTR)continue;
        checked(rc,"poll");
        if(fds[0].revents){
            char buf[8192];auto n=read(STDIN_FILENO,buf,sizeof buf);
            if(n<=0)break;
            input.append(buf,n);
            size_t end;
            while((end=input.find('\n'))!=string::npos){
                try{command(input.substr(0,end));}
                catch(const std::exception& e){kind.clear();cout<<"err "<<e.what()<<'\n';}
                input.erase(0,end+1);
            }
            if(input.size()>65536)break;
            cout.flush();
        }
        if(stop||!pen)continue;
        if(source&&fds[1].revents){
            input_event events[64];
            auto len=read(source->fd,events,sizeof events);
            if(len<0&&(errno==EAGAIN||errno==EINTR))continue;
            if(len<=0||len%sizeof(input_event)){detach();continue;}
            for(size_t i=0;i<size_t(len)/sizeof(input_event);i++){
                auto& e=events[i];
                if(auto s=pen->frames.push(e,[&]{return snapshot(source->fd);}))
                    pen->frame(*s,int64_t(e.input_event_sec)*1000000000LL+e.input_event_usec*1000LL);
            }
        }
        if(!test)pen->timer(qpc());
        pen->report(qpc());
    }
    return 0;
}
} // namespace gui
