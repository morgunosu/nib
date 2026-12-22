// SPDX-License-Identifier: GPL-3.0-only
#include <X11/Xlib.h>
#include <X11/Xutil.h>
#include <X11/keysym.h>
#include <memory>
struct Lab {
    Display* d=XOpenDisplay(nullptr);
    Window w{};
    XImage* image{};
    ~Lab(){
        if(image){image->data=nullptr; XDestroyImage(image);}
        if(w) XDestroyWindow(d,w);
        if(d) XCloseDisplay(d);
    }
};
extern "C" Lab* lab_create(int x,int y,int width,int height,char* pixels) {
    auto a=std::make_unique<Lab>();
    auto d=a->d;
    if(!d||!pixels) return nullptr;
    int s=DefaultScreen(d);
    if(DefaultDepth(d,s)!=24) return nullptr;
    a->image=XCreateImage(d,DefaultVisual(d,s),24,ZPixmap,0,pixels,width,height,32,width*4);
    if(!a->image || a->image->bits_per_pixel!=32) return nullptr;
    XSetWindowAttributes attr{};
    attr.override_redirect=True;
    attr.event_mask=KeyPressMask|FocusChangeMask;
    a->w=XCreateWindow(d,RootWindow(d,s),x,y,width,height,0,CopyFromParent,InputOutput,
        CopyFromParent,CWOverrideRedirect|CWEventMask,&attr);
    XStoreName(d,a->w,"nib lab");
    char blank=0;
    auto pix=XCreateBitmapFromData(d,a->w,&blank,1,1);
    XColor c{};
    auto cursor=XCreatePixmapCursor(d,pix,pix,&c,&c,0,0);
    XDefineCursor(d,a->w,cursor);
    XFreeCursor(d,cursor); XFreePixmap(d,pix);
    XMapRaised(d,a->w);
    XSetInputFocus(d,a->w,RevertToPointerRoot,CurrentTime);
    // Mapping can queue a transient FocusOut before our own FocusIn.
    XSync(d,True);
    return a.release();
}
extern "C" void lab_close(Lab* a){delete a;}
extern "C" int lab_stop(Lab* a){
    while(XPending(a->d)){
        XEvent e{};
        XNextEvent(a->d,&e);
        if(e.type==KeyPress && XLookupKeysym(&e.xkey,0)==XK_Escape) return 1;
        if(e.type==FocusOut && e.xfocus.mode==NotifyNormal) {
            Window active; int revert;
            XGetInputFocus(a->d,&active,&revert);
            if(active!=a->w && active!=PointerRoot && active!=None) return 1;
        }
    }
    return 0;
}
extern "C" void lab_show(Lab* a){
    XPutImage(a->d,a->w,DefaultGC(a->d,DefaultScreen(a->d)),a->image,0,0,0,0,a->image->width,a->image->height);
    XSync(a->d,False);
}
