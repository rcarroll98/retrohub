#include <cstdio>
#include <cmath>

#include "retrohub_emu_internal.h"

#include <objc/message.h>
#include <objc/runtime.h>

#import <AppKit/AppKit.h>
#import <QuartzCore/QuartzCore.h>
#import <dispatch/dispatch.h>

extern "C" void rh_ps2_log(const char* message);

// The core's Metal renderer is the desktop build, so it calls NSView
// setWantsLayer/setLayer. Mac Catalyst gives us a UIView, which crashes on
// those selectors. Host an NSView over that UIView and hand the NSView over.

static id MsgId(id obj, const char* name)
{
	if (!obj || !name)
		return nil;
	SEL sel = sel_registerName(name);
	if (!((BOOL (*)(id, SEL, SEL))objc_msgSend)(obj, sel_registerName("respondsToSelector:"), sel))
		return nil;
	return ((id (*)(id, SEL))objc_msgSend)(obj, sel);
}

static CGRect MsgRect(id obj, const char* name)
{
	SEL sel = sel_registerName(name);
	return ((CGRect (*)(id, SEL))objc_msgSend)(obj, sel);
}

static CGRect MsgConvert(id obj, CGRect rect)
{
	SEL sel = sel_registerName("convertRect:toView:");
	return ((CGRect (*)(id, SEL, CGRect, id))objc_msgSend)(obj, sel, rect, nil);
}

static void LogClass(const char* label, id obj)
{
	char line[256];
	const char* name = obj ? object_getClassName(obj) : "nil";
	std::snprintf(line, sizeof line, "%s %s", label, name);
	rh_ps2_log(line);
}

static NSWindow* HostWindow(id surface, bool log_window)
{
	id ui_window = MsgId(surface, "window");
	if (log_window)
		LogClass("ui window", ui_window);
	const char* outer[] = {"_nsWindow", "nsWindow", "attachedWindow", "_attachedWindow", "_hostWindow", "hostWindow"};
	const char* inner[] = {"attachedWindow", "_attachedWindow", "nsWindow", "_nsWindow", "window"};
	id roots[8];
	int count = 0;
	if (ui_window)
		roots[count++] = ui_window;
	for (const char* name : outer) {
		id value = MsgId(ui_window, name);
		if (value && count < 8)
			roots[count++] = value;
	}
	for (int i = 0; i < count; i++) {
		if ([roots[i] isKindOfClass:[NSWindow class]])
			return (NSWindow*)roots[i];
		for (const char* name : inner) {
			id value = MsgId(roots[i], name);
			if ([value isKindOfClass:[NSWindow class]])
				return (NSWindow*)value;
		}
	}
	if (NSApp.keyWindow)
		return NSApp.keyWindow;
	if (NSApp.mainWindow)
		return NSApp.mainWindow;
	return NSApp.windows.firstObject;
}

static NSView* MatchingBackingView(id surface)
{
	const char* names[] = {
		"_nsView", "nsView", "_hostView", "hostView", "_backingView", "backingView",
		"_view", "attachedView", "_sceneView", "sceneView"};
	CGRect bounds = MsgRect(surface, "bounds");
	for (const char* name : names) {
		id value = MsgId(surface, name);
		if (![value isKindOfClass:[NSView class]])
			continue;
		NSRect frame = [(NSView*)value bounds];
		if (std::fabs(frame.size.width - bounds.size.width) < 2.0 &&
			std::fabs(frame.size.height - bounds.size.height) < 2.0) {
			LogClass("backing nsview", value);
			return (NSView*)value;
		}
	}
	return nil;
}

@interface RHMetalHostView : NSView
- (void)syncLayerFrame;
@end

@implementation RHMetalHostView
{
	BOOL _syncingLayer;
	BOOL _syncScheduled;
}

- (void)setFrame:(NSRect)frame
{
	[super setFrame:frame];
	[self scheduleLayerSync];
}

- (void)setFrameSize:(NSSize)newSize
{
	[super setFrameSize:newSize];
	[self scheduleLayerSync];
}

- (void)setLayer:(CALayer*)layer
{
	[super setLayer:layer];
	// PCSX2 installs the CAMetalLayer with setLayer: and never sets its frame.
	// A layer-hosting view does not resize that layer when this view grows.
	[self scheduleLayerSync];
}

- (void)scheduleLayerSync
{
	// Setting the layer frame inside an in-flight Core Animation layout never
	// returns: the commit lays the view out again. Apply it on the next turn.
	if (_syncScheduled || _syncingLayer)
		return;
	_syncScheduled = YES;
	dispatch_async(dispatch_get_main_queue(), ^{
		self->_syncScheduled = NO;
		[self syncLayerFrame];
	});
}

- (void)syncLayerFrame
{
	if (_syncingLayer)
		return;
	CALayer* layer = self.layer;
	if (!layer)
		return;
	NSRect target = self.frame;
	if (NSEqualRects(layer.frame, target))
		return;
	_syncingLayer = YES;
	layer.frame = target;
	_syncingLayer = NO;
}
@end

static RHMetalHostView* g_metal_view = nil;
static id g_metal_host = nil;

static void* ResolveOnMainThread(void* surface)
{
	if (!surface)
		return nullptr;

	id obj = (__bridge id)surface;
	bool first = g_metal_view == nil || g_metal_host != obj;
	if (first)
		LogClass("render surface class", obj);
	if ([obj isKindOfClass:[NSView class]])
		return surface;

	if (NSView* backing = MatchingBackingView(obj))
		return (__bridge void*)backing;

	NSWindow* window = HostWindow(obj, first);
	NSView* content = window.contentView;
	if (!content) {
		rh_ps2_log("render surface has no AppKit window");
		return nullptr;
	}

	CGRect bounds = MsgRect(obj, "bounds");
	CGRect in_window = MsgConvert(obj, bounds);
	id ui_window = MsgId(obj, "window");
	CGRect window_bounds = ui_window ? MsgRect(ui_window, "bounds") : CGRectZero;
	NSRect content_bounds = content.bounds;
	// convertRect:toView: stays in UIKit points. The AppKit content view is the
	// scaled Mac window (about 0.77 for an iPad-idiom Catalyst app, 1 when the
	// app is built for Mac). Copying the UIKit rect across, then subtracting
	// the height gap, leaves the picture low and to the right of center.
	CGFloat scale = 1;
	if (window_bounds.size.width > 1 && content_bounds.size.width > 1)
		scale = content_bounds.size.width / window_bounds.size.width;
	else if (window_bounds.size.height > 1 && content_bounds.size.height > 1)
		scale = content_bounds.size.height / window_bounds.size.height;
	if (scale < 0.2 || scale > 5)
		scale = 1;
	CGFloat width = in_window.size.width > 1 ? in_window.size.width * scale : 640;
	CGFloat height = in_window.size.height > 1 ? in_window.size.height * scale : 448;
	CGFloat x = in_window.origin.x * scale;
	CGFloat y = content.isFlipped
		? in_window.origin.y * scale
		: content_bounds.size.height - (in_window.origin.y * scale) - height;
	NSRect frame = NSMakeRect(x, y, width, height);
	NSRect visible = NSIntersectionRect(frame, content_bounds);
	if (visible.size.width >= 2.0 && visible.size.height >= 2.0)
		frame = visible;
	if (std::fabs(frame.origin.x - content_bounds.origin.x) < 2 &&
		std::fabs(frame.origin.y - content_bounds.origin.y) < 2 &&
		std::fabs(frame.size.width - content_bounds.size.width) < 4 &&
		std::fabs(frame.size.height - content_bounds.size.height) < 4)
		frame = content_bounds;

	if (g_metal_view && g_metal_host != obj) {
		[g_metal_view removeFromSuperview];
		[g_metal_view release];
		g_metal_view = nil;
		g_metal_host = nil;
	}
	if (!g_metal_view) {
		g_metal_view = [[RHMetalHostView alloc] initWithFrame:frame];
		g_metal_host = obj;
		rh_ps2_log("render surface hosted on a new NSView");
	}
	// Re-parent only when needed. addSubview on every layout reenters UIKit
	// layout for as long as fullscreen is held.
	if (g_metal_view.superview != content)
		[content addSubview:g_metal_view positioned:NSWindowAbove relativeTo:nil];
	g_metal_view.frame = frame;
	// setLayer: makes this a layer-hosting view. AppKit does not move that
	// CAMetalLayer when the view frame changes, so the picture stays the size
	// of the play slot after fullscreen grows the view. The frame is applied
	// on the next main-queue turn so this layout can finish.
	CGFloat backing = 1;
	if (g_metal_view.window)
		backing = g_metal_view.window.backingScaleFactor;
	if (backing < 1)
		backing = 1;
	const int pixels_w = (int)llround(g_metal_view.bounds.size.width * backing);
	const int pixels_h = (int)llround(g_metal_view.bounds.size.height * backing);
	// Drawable size follows this view. A stale play-slot size (full width, 280
	// tall) pillarboxes 4:3 into a strip and then stretches that strip across
	// the window.
	rh_ps2_note_view_pixels(pixels_w, pixels_h);
	static NSRect logged = NSZeroRect;
	static bool have_log = false;
	if (!have_log ||
		std::fabs(logged.origin.x - frame.origin.x) > 0.5 ||
		std::fabs(logged.origin.y - frame.origin.y) > 0.5 ||
		std::fabs(logged.size.width - frame.size.width) > 0.5 ||
		std::fabs(logged.size.height - frame.size.height) > 0.5) {
		logged = frame;
		have_log = true;
		NSRect layer_frame = NSZeroRect;
		if (CALayer* layer = g_metal_view.layer)
			layer_frame = layer.frame;
		char line[360];
		std::snprintf(line, sizeof line,
			"metal view frame %.0f,%.0f %.0fx%.0f scale %.3f px %dx%d layer %.0f,%.0f %.0fx%.0f ui %.0f,%.0f %.0fx%.0f",
			frame.origin.x, frame.origin.y, frame.size.width, frame.size.height, scale,
			pixels_w, pixels_h,
			layer_frame.origin.x, layer_frame.origin.y, layer_frame.size.width, layer_frame.size.height,
			in_window.origin.x, in_window.origin.y, in_window.size.width, in_window.size.height);
		rh_ps2_log(line);
		RHMetalHostView* settled = g_metal_view;
		dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.35 * NSEC_PER_SEC)), dispatch_get_main_queue(), ^{
			if (settled != g_metal_view)
				return;
			CALayer* layer = settled.layer;
			CALayer* presented = layer.presentationLayer;
			NSRect model = layer ? layer.frame : NSZeroRect;
			NSRect shown = presented ? presented.frame : NSZeroRect;
			NSRect super_bounds = layer.superlayer ? layer.superlayer.bounds : NSZeroRect;
			char later[360];
			std::snprintf(later, sizeof later,
				"layer settle view %.0f,%.0f %.0fx%.0f model %.0f,%.0f %.0fx%.0f shown %.0f,%.0f %.0fx%.0f super %.0f,%.0f %.0fx%.0f hidden %d",
				settled.frame.origin.x, settled.frame.origin.y, settled.frame.size.width, settled.frame.size.height,
				model.origin.x, model.origin.y, model.size.width, model.size.height,
				shown.origin.x, shown.origin.y, shown.size.width, shown.size.height,
				super_bounds.origin.x, super_bounds.origin.y, super_bounds.size.width, super_bounds.size.height,
				settled.hidden ? 1 : 0);
			rh_ps2_log(later);
		});
	}
	return (__bridge void*)g_metal_view;
}

extern "C" void* rh_ps2_macos_view(void* surface)
{
	if (!surface)
		return nullptr;
	if ([NSThread isMainThread])
		return ResolveOnMainThread(surface);
	__block void* resolved = nullptr;
	dispatch_sync(dispatch_get_main_queue(), ^{
		resolved = ResolveOnMainThread(surface);
	});
	return resolved;
}

extern "C" void rh_macos_run_sync(void (*fn)(void*), void* arg)
{
	if (!fn)
		return;
	if ([NSThread isMainThread]) {
		fn(arg);
		return;
	}
	dispatch_sync(dispatch_get_main_queue(), ^{
		fn(arg);
	});
}
