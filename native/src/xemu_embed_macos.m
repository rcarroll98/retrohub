#import <AppKit/AppKit.h>
#import <stdint.h>
#import <math.h>
#import <objc/runtime.h>
#import <stdio.h>

/* SDL adopts whatever NSWindow owns the view passed to
   SDL_PROP_WINDOW_CREATE_COCOA_VIEW_POINTER, then calls setContentView:
   and can resize and center that window. A child window is not clipped to
   the play view, which is why the black surface covered the screen.
   Hand SDL a borderless window that is never ordered on screen. As soon as
   SDL has captured that window, move the drawable into the existing host
   NSView and size it to the host bounds. This file never sends setWantsLayer
   to a UIView. SDL's desktop OpenGL path calls
   setWantsBestResolutionOpenGLSurface on the drawable NSView. */

static NSWindow *g_window;
static NSView *g_host;
static NSView *g_picture;
static NSView *g_placeholder;
static NSSize g_synced;
static int g_ready;
static int g_parking;
static int g_logged;
static int g_pump;
static int g_pump_gen;
static int g_quiesced;
static void (*g_pad_flush)(void);

extern void xemu_embed_pump(void);

@interface RHXemuEmbedWindow : NSWindow
@end

static void ReparentPicture(void);
static void LogPlacement(void);

static int XemuTitle(NSWindow *window)
{
    NSString *title = window.title;
    return title.length > 0 && [title hasPrefix:@"xemu"];
}

static void HideStrayWindows(void)
{
    NSArray<NSWindow *> *windows = [NSApp.windows copy];
    for (NSWindow *window in windows) {
        if (window == g_window)
            continue;
        if (g_host && window == g_host.window)
            continue;
        if (!XemuTitle(window))
            continue;
        if (window.parentWindow)
            [window.parentWindow removeChildWindow:window];
        window.alphaValue = 0;
        [window orderOut:nil];
        if (!g_logged)
            fprintf(stderr, "xemu: hid extra window \"%s\"\n", window.title.UTF8String);
    }
}

static void ReparentPicture(void)
{
    NSRect bounds;
    if (g_parking || !g_host || !g_picture)
        return;
    g_parking = 1;
    if (!g_placeholder)
        g_placeholder = [[NSView alloc] initWithFrame:NSMakeRect(0, 0, 2, 2)];
    if (g_window && g_window.contentView == g_picture)
        [g_window setContentView:g_placeholder];
    bounds = g_host.bounds;
    if (bounds.size.width < 2 || bounds.size.height < 2)
        bounds = NSMakeRect(0, 0, 2, 2);
    bounds.origin = NSZeroPoint;
    if (g_picture.superview != g_host) {
        [g_picture removeFromSuperview];
        g_picture.autoresizingMask = NSViewWidthSizable | NSViewHeightSizable;
        g_picture.frame = bounds;
        [g_host addSubview:g_picture positioned:NSWindowAbove relativeTo:nil];
    } else if (!NSEqualRects(g_picture.frame, bounds)) {
        g_picture.frame = bounds;
    }
    if ([g_host respondsToSelector:@selector(setClipsToBounds:)])
        g_host.clipsToBounds = YES;
    if (g_window) {
        if (g_window.parentWindow)
            [g_window.parentWindow removeChildWindow:g_window];
        g_window.alphaValue = 0;
        [g_window orderOut:nil];
    }
    HideStrayWindows();
    g_parking = 0;
    LogPlacement();
}

static void LogPlacement(void)
{
    NSRect frame;
    NSRect bounds;
    const char *super_name;
    if (g_logged || !g_picture || g_picture.superview != g_host)
        return;
    g_logged = 1;
    frame = g_picture.frame;
    bounds = g_host.bounds;
    super_name = object_getClassName(g_picture.superview);
    fprintf(stderr,
        "xemu: picture inside play view frame %.0fx%.0f host %.0fx%.0f superview %s extra visible %d\n",
        frame.size.width, frame.size.height, bounds.size.width, bounds.size.height,
        super_name ? super_name : "nil",
        g_window.isVisible ? 1 : 0);
}

@implementation RHXemuEmbedWindow

- (BOOL)canBecomeKeyWindow
{
    return NO;
}

- (BOOL)canBecomeMainWindow
{
    return NO;
}

- (void)orderFront:(id)sender
{
    if (g_quiesced) {
        self.alphaValue = 0;
        [super orderOut:nil];
        return;
    }
    if (!g_ready) {
        [super orderFront:sender];
        return;
    }
    ReparentPicture();
}

- (void)orderFrontRegardless
{
    if (g_quiesced) {
        self.alphaValue = 0;
        [super orderOut:nil];
        return;
    }
    if (!g_ready) {
        [super orderFrontRegardless];
        return;
    }
    ReparentPicture();
}

- (void)makeKeyAndOrderFront:(id)sender
{
    if (g_quiesced) {
        self.alphaValue = 0;
        [super orderOut:nil];
        return;
    }
    if (!g_ready) {
        [super makeKeyAndOrderFront:sender];
        return;
    }
    ReparentPicture();
}

- (void)setIsVisible:(BOOL)flag
{
    if (g_quiesced) {
        self.alphaValue = 0;
        [super setIsVisible:NO];
        [super orderOut:nil];
        return;
    }
    if (!g_ready) {
        [super setIsVisible:flag];
        return;
    }
    [super setIsVisible:NO];
    self.alphaValue = 0;
    if (flag)
        ReparentPicture();
}

- (void)setFrame:(NSRect)frameRect display:(BOOL)flag
{
    (void)flag;
    if (g_quiesced) {
        frameRect.origin = NSMakePoint(-10000, -10000);
        self.alphaValue = 0;
        [super setFrame:frameRect display:NO];
        [super orderOut:nil];
        return;
    }
    if (!g_ready || g_parking) {
        [super setFrame:frameRect display:NO];
        return;
    }
    frameRect.origin = NSMakePoint(-10000, -10000);
    self.alphaValue = 0;
    [super setFrame:frameRect display:NO];
    [super orderOut:nil];
    ReparentPicture();
}

- (void)setFrameOrigin:(NSPoint)point
{
    (void)point;
    if (!g_ready || g_parking) {
        [super setFrameOrigin:point];
        return;
    }
    self.alphaValue = 0;
    [super setFrameOrigin:NSMakePoint(-10000, -10000)];
    [super orderOut:nil];
}

- (void)setContentMinSize:(NSSize)size
{
    (void)size;
    [super setContentMinSize:NSMakeSize(1, 1)];
}

- (void)setLevel:(NSInteger)level
{
    (void)level;
    [super setLevel:NSNormalWindowLevel];
}

- (void)setContentView:(NSView *)view
{
    [super setContentView:view];
    if (g_quiesced || !g_ready || g_parking || !g_host || !view || view == g_placeholder)
        return;
    g_picture = view;
    ReparentPicture();
}

@end

void *xemu_cocoa_embed_view(void *host_view)
{
    NSView *host = (__bridge NSView *)host_view;
    NSRect bounds;
    NSView *picture;
    if (!host || ![host isKindOfClass:[NSView class]] || host.window == nil)
        return 0;
    g_ready = 0;
    g_quiesced = 0;
    g_logged = 0;
    g_synced = NSZeroSize;
    g_host = host;
    bounds = host.bounds;
    if (bounds.size.width < 2 || bounds.size.height < 2)
        bounds.size = NSMakeSize(640, 480);
    g_window = [[RHXemuEmbedWindow alloc] initWithContentRect:NSMakeRect(-10000, -10000, bounds.size.width, bounds.size.height)
                                                    styleMask:NSWindowStyleMaskBorderless
                                                      backing:NSBackingStoreBuffered
                                                        defer:NO];
    g_window.opaque = NO;
    g_window.hasShadow = NO;
    g_window.backgroundColor = NSColor.clearColor;
    g_window.alphaValue = 0;
    g_window.ignoresMouseEvents = YES;
    g_window.excludedFromWindowsMenu = YES;
    g_window.releasedWhenClosed = NO;
    picture = [[NSView alloc] initWithFrame:NSMakeRect(0, 0, bounds.size.width, bounds.size.height)];
    g_picture = picture;
    [g_window setContentView:picture];
    [g_window orderOut:nil];
    /* SDL reads [view window] before setContentView:. The view must still
       belong to this hidden window at that moment, then setContentView:
       parents it into the host. */
    g_ready = 1;
    return (__bridge void *)picture;
}

void xemu_cocoa_embed_quiesce(void)
{
    /* Stop is in progress. A later pump must not call setContentSize:
       that posts windowDidResize on this thread, and joining the
       emulator there deadlocks against the GL context. */
    g_quiesced = 1;
}

void xemu_cocoa_embed_detach(void)
{
    NSView *picture;
    g_quiesced = 1;
    g_ready = 0;
    g_parking = 1;
    picture = g_picture;
    g_picture = nil;
    g_placeholder = nil;
    g_host = nil;
    g_synced = NSZeroSize;
    if (g_window) {
        g_window.alphaValue = 0;
        [g_window orderOut:nil];
    }
    if (picture)
        [picture removeFromSuperview];
    g_parking = 0;
}

void xemu_cocoa_embed_sync(void)
{
    NSRect bounds;
    if (g_quiesced || !g_window || !g_host)
        return;
    ReparentPicture();
    bounds = g_host.bounds;
    if (bounds.size.width < 2 || bounds.size.height < 2)
        return;
    /* Compare the host, not the hidden window. SDL's minimum size clamps a
       short play slot, so the window content size never equals the host and
       a content-size check called setContentSize on every pump. One call per
       host size is enough: windowDidResize copies the drawable bounds, and
       the pump draws that size on the next turn. */
    if (fabs(g_synced.width - bounds.size.width) <= 0.5 &&
        fabs(g_synced.height - bounds.size.height) <= 0.5)
        return;
    fprintf(stderr, "xemu: host resize %.0fx%.0f\n",
        bounds.size.width, bounds.size.height);
    g_parking = 1;
    [g_window setContentSize:bounds.size];
    [g_window setFrameOrigin:NSMakePoint(-10000, -10000)];
    g_window.alphaValue = 0;
    [g_window orderOut:nil];
    g_parking = 0;
    g_synced = bounds.size;
}

void xemu_cocoa_embed_close(void)
{
    xemu_cocoa_embed_detach();
    /* SDL_DestroyWindow already closed this window. Drop the retain
       without closing it again. */
    g_window = nil;
    g_logged = 0;
}

static void pump_main(void *raw)
{
    int gen = (int)(intptr_t)raw;
    if (!g_pump || gen != g_pump_gen)
        return;
    /* Pad state is applied before the pump takes the GL context. */
    if (g_pad_flush && !g_quiesced)
        g_pad_flush();
    xemu_embed_pump();
    if (!g_pump || gen != g_pump_gen)
        return;
    dispatch_async_f(dispatch_get_main_queue(), raw, pump_main);
}

void xemu_cocoa_pump_start(void)
{
    int gen;
    if (g_pump)
        return;
    g_pump = 1;
    gen = ++g_pump_gen;
    dispatch_async_f(dispatch_get_main_queue(), (void *)(intptr_t)gen, pump_main);
}

void xemu_cocoa_pump_stop(void)
{
    g_pump = 0;
    g_pump_gen++;
}

void xemu_cocoa_set_pad_flush(void (*fn)(void))
{
    g_pad_flush = fn;
}
