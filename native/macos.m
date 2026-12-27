// AppKit and WKWebView, built with ARC. Only the wake token crosses threads.
#import <AppKit/AppKit.h>
#import <CoreFoundation/CoreFoundation.h>
#import <WebKit/WebKit.h>
#import <dispatch/dispatch.h>
#include <stdatomic.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include "frame.h"
#import "macos-notifications.h"

@class FRSurface;
static NSMutableDictionary<NSNumber *, FRSurface *> *windows;
static WKWebsiteDataStore *ephemeralStore;
static NSSavePanel *picker;
static uint64_t pickerOwner;
static frame_callback callback;
static void *context;
static BOOL notificationsEnabled;
static uint64_t generation;
static _Atomic(uint64_t) running;

// Window zero measures AppKit setup from frame_run. Each WebView has its own
// clock from frame_open through the first accepted message. No URLs or payloads.
static uint64_t startTrace(void) {
    const char *enabled = getenv("FRAME_TRACE_STARTUP");
    return enabled && !strcmp(enabled, "1") ? clock_gettime_nsec_np(CLOCK_UPTIME_RAW) : 0;
}

static void traceStartup(uint64_t start, uint64_t key, const char *stage) {
    if (!start) return;
    double ms = (clock_gettime_nsec_np(CLOCK_UPTIME_RAW) - start) / 1e6;
    fprintf(stderr, "FRAME %s %llu %s %.3f ms\n", key ? "WKWebView" : "AppKit",
            (unsigned long long)key, stage, ms);
}

static NSString *string(const char *s) { return s ? [NSString stringWithUTF8String:s] : nil; }
static int emit(uint64_t key, int event, NSURL *url, NSString *data) {
    if (!callback || (!running && event != FRAME_CLOSED)) return 0;
    return callback(context, key, event, url.absoluteString.UTF8String, data.UTF8String);
}

static BOOL localURL(NSURL *url, NSURL *source) {
    if (!url || url.user || url.password) return NO;
    if (url.isFileURL)
        return !url.host.length && !url.port && url.path.isAbsolutePath &&
            (!source || (source.isFileURL && [url.path isEqualToString:source.path]));
    NSInteger port = url.port ? url.port.integerValue : 80;
    return [url.scheme isEqualToString:@"http"] && [url.host isEqualToString:@"127.0.0.1"] &&
        port > 0 && port <= 65535 &&
        (!source || (!source.isFileURL && port == (source.port ? source.port.integerValue : 80)));
}

// An exact link or location.href repeat invokes policy but never commits.
// A reload of the same URL must still start a new document lifetime.
static BOOL repeatsAnchor(WKWebView *view, WKNavigationAction *action) {
    NSURL *url = action.request.URL;
    NSString *method = action.request.HTTPMethod;
    return url.fragment != nil && [url.absoluteString isEqualToString:view.URL.absoluteString] &&
        (action.navigationType == WKNavigationTypeLinkActivated || action.navigationType == WKNavigationTypeOther) &&
        ([method isEqualToString:@"GET"] || (!method && url.isFileURL));
}

// A borderless NSWindow normally refuses keyboard focus.
@interface FRWindow : NSWindow
@end
@implementation FRWindow
- (BOOL)canBecomeKeyWindow { return YES; }
- (BOOL)canBecomeMainWindow { return YES; }
@end

// The status item may live in the companion process. A borderless, transient
// panel can anchor directly to its screen rect without a dummy owner window.
@interface FRWebFlyout : NSPanel
@property(nonatomic) NSRect anchor;
- (void)place;
- (void)dismiss;
@end

@implementation FRWebFlyout
- (BOOL)canBecomeKeyWindow { return YES; }
- (BOOL)canBecomeMainWindow { return NO; }
- (void)place {
    NSScreen *screen = NSScreen.mainScreen;
    for (NSScreen *candidate in NSScreen.screens)
        if (NSIntersectsRect(candidate.frame, _anchor)) { screen = candidate; break; }
    NSRect work = NSInsetRect(screen.visibleFrame, 6, 6);
    NSSize size = self.frame.size;
    CGFloat x = NSMidX(_anchor) - size.width / 2;
    CGFloat y = NSMinY(_anchor) - 6 - size.height;
    [self setFrameOrigin:NSMakePoint(MAX(NSMinX(work), MIN(x, NSMaxX(work) - size.width)),
                                    MAX(NSMinY(work), MIN(y, NSMaxY(work) - size.height)))];
}
- (void)dismiss {
    if (self.visible && [self.delegate windowShouldClose:self]) [self close];
}
- (void)sendEvent:(NSEvent *)event {
    if (event.type == NSEventTypeKeyDown && event.keyCode == 53) { [self dismiss]; return; }
    [super sendEvent:event];
}
@end

@interface FRSurface : NSObject <NSWindowDelegate, WKNavigationDelegate, WKUIDelegate, WKScriptMessageHandler>
@property(nonatomic) uint64_t key;
@property(nonatomic) uint64_t traceStart;
@property(nonatomic, strong) NSWindow *window;
@property(nonatomic, strong) WKWebView *web;
@property(nonatomic, strong) NSURL *source, *approved;
@property(nonatomic, strong) WKNavigation *provisional, *commit;
@property(nonatomic) BOOL visible, ready, suspended;
- (void)dispose;
- (void)show;
- (void)visibility:(BOOL)visible;
@end

@implementation FRSurface
- (BOOL)live { return running && windows[@(_key)] == self; }
- (void)visibility:(BOOL)visible {
    if (_visible == visible || !self.live) return;
    _visible = visible;
    emit(_key, visible ? FRAME_SHOWN : FRAME_HIDDEN, nil, nil);
}
- (void)show {
    if ([_window isKindOfClass:FRWebFlyout.class]) [(FRWebFlyout *)_window place];
    if (_window.miniaturized) [_window deminiaturize:nil];
    if (!NSApp.active) {
        if (@available(macOS 14.0, *)) [NSApp activate];
        else [NSApp activateIgnoringOtherApps:YES];
    }
    [_window makeKeyAndOrderFront:nil];
    if (_web) [_window makeFirstResponder:_web];
    [self visibility:YES];
}
- (void)windowDidResignKey:(NSNotification *)note {
    if (![_window isKindOfClass:FRWebFlyout.class] || picker) return;
    // Do not tear down WKWebView during AppKit focus negotiation.
    dispatch_async(dispatch_get_main_queue(), ^{
        if (self.live && self.visible && !self.window.keyWindow && !picker)
            [(FRWebFlyout *)self.window dismiss];
    });
}
- (void)windowDidMiniaturize:(NSNotification *)note { [self visibility:NO]; }
- (void)windowDidDeminiaturize:(NSNotification *)note { [self visibility:YES]; }
- (BOOL)windowShouldClose:(NSWindow *)sender {
    return emit(_key, FRAME_CLOSE_REQUEST, nil, nil) == 1 && self.live;
}
- (void)windowWillClose:(NSNotification *)note { [self dispose]; }
- (void)dispose {
    uint64_t key = _key;
    if (windows[@(key)] != self) return;
    if (pickerOwner == key) [picker cancel:nil];
    _window.delegate = nil;
    _web.navigationDelegate = nil;
    _web.UIDelegate = nil;
    // WKUserContentController retains its message handler.
    [_web.configuration.userContentController removeScriptMessageHandlerForName:@"frame"];
    [_web stopLoading];
    _web = nil;
    [windows removeObjectForKey:@(key)];
    emit(key, FRAME_CLOSED, nil, nil);
}
- (void)press:(id)sender {
    if (self.live) emit(_key, FRAME_PANEL_ACTION, nil, nil);
}

- (BOOL)authorize:(NSURL *)url repeatedAnchor:(BOOL)repeat {
    int event = repeat ? FRAME_CHECK_DOCUMENT : FRAME_NAVIGATING;
    BOOL allowed = self.live && localURL(url, _source);
    if (allowed) {
        traceStartup(_traceStart, _key, "document-check");
        allowed = emit(_key, event, url, nil) == 1 && self.live;
        traceStartup(_traceStart, _key, "document-checked");
    }
    if (!repeat) _approved = allowed ? url : nil;
    return allowed;
}
- (void)webView:(WKWebView *)view decidePolicyForNavigationAction:(WKNavigationAction *)action
        decisionHandler:(void (^)(WKNavigationActionPolicy))decide {
    WKNavigationActionPolicy policy = WKNavigationActionPolicyCancel;
    @try {
        if (self.live && action.sourceFrame.mainFrame && !action.shouldPerformDownload) {
            NSURL *target = action.request.URL;
            if (!action.targetFrame) {
                if (_ready && action.navigationType == WKNavigationTypeLinkActivated && target)
                    emit(_key, FRAME_POPUP, target, nil);
            } else if (action.targetFrame.mainFrame) {
                BOOL repeat = _ready && repeatsAnchor(view, action);
                if ([self authorize:target repeatedAnchor:repeat]) {
                    // The previous load can report cancellation between this approval
                    // and didStartProvisionalNavigation for the new request.
                    if (!repeat) _provisional = nil;
                    traceStartup(_traceStart, _key, "navigation");
                    policy = WKNavigationActionPolicyAllow;
                }
            }
        }
    } @catch (NSException *error) { policy = WKNavigationActionPolicyCancel; }
    decide(policy);
}
- (void)webView:(WKWebView *)view decidePolicyForNavigationResponse:(WKNavigationResponse *)response
        decisionHandler:(void (^)(WKNavigationResponsePolicy))decide {
    WKNavigationResponsePolicy policy = WKNavigationResponsePolicyCancel;
    BOOL failed = NO;
    NSString *status = nil;
    @try {
        NSURL *url = response.response.URL;
        BOOL httpError = [response.response isKindOfClass:NSHTTPURLResponse.class] &&
            ((NSHTTPURLResponse *)response.response).statusCode >= 400;
        // Redirects may have a different final URL. Authorize before commit.
        if (self.live && response.forMainFrame && response.canShowMIMEType && !httpError &&
            localURL(url, _source) && ([url isEqual:_approved] || [self authorize:url repeatedAnchor:NO]))
            policy = WKNavigationResponsePolicyAllow;
        else if (response.forMainFrame) {
            failed = _approved != nil && (httpError || !response.canShowMIMEType);
            if (httpError) status = @(((NSHTTPURLResponse *)response.response).statusCode).stringValue;
            _approved = nil;
        }
    } @catch (NSException *error) { policy = WKNavigationResponsePolicyCancel; }
    decide(policy);
    if (failed && self.live) emit(_key, FRAME_LOAD_FAILED, response.response.URL, status);
}
- (WKWebView *)webView:(WKWebView *)view createWebViewWithConfiguration:(WKWebViewConfiguration *)config
        forNavigationAction:(WKNavigationAction *)action windowFeatures:(WKWindowFeatures *)features {
    return nil; // Never create a native popup, even for approved external links.
}
- (void)webView:(WKWebView *)view didStartProvisionalNavigation:(WKNavigation *)navigation {
    if (self.live) _provisional = navigation;
}
- (void)webView:(WKWebView *)view didReceiveServerRedirectForProvisionalNavigation:(WKNavigation *)navigation {
    // An approved redirect gets another action policy check, then continues
    // the same WKNavigation without a second didStartProvisionalNavigation.
    if (self.live && _approved && !_provisional) _provisional = navigation;
}
- (void)webView:(WKWebView *)view didCommitNavigation:(WKNavigation *)navigation {
    if (!self.live) return;
    _provisional = nil;
    _ready = NO;
    _commit = navigation;
    traceStartup(_traceStart, _key, "commit");
    emit(_key, FRAME_LOADING, view.URL, nil);
}
- (void)webView:(WKWebView *)view didFinishNavigation:(WKNavigation *)navigation {
    if (!self.live || !_commit || navigation != _commit) return;
    _commit = nil;
    if (!localURL(view.URL, _source)) return;
    _ready = YES;
    traceStartup(_traceStart, _key, "finished");
    emit(_key, FRAME_LOADED, view.URL, nil);
}
- (void)webView:(WKWebView *)view didFailNavigation:(WKNavigation *)navigation withError:(NSError *)error {
    if (_commit != navigation || !_commit) return;
    _commit = nil;
    if (self.live && error.code != NSURLErrorCancelled)
        emit(_key, FRAME_LOAD_FAILED, view.URL, nil);
}
- (void)webView:(WKWebView *)view didFailProvisionalNavigation:(WKNavigation *)navigation withError:(NSError *)error {
    if (!self.live || !_provisional || _provisional != navigation) return;
    _provisional = nil;
    NSURL *failed = _approved;
    _approved = nil;
    // A vetoed redirect clears the approval. In either cancellation path
    // only an already finished, still local document can survive.
    if (!failed || error.code == NSURLErrorCancelled) {
        if (_ready && localURL(view.URL, _source))
            emit(_key, FRAME_NAVIGATION_CANCELLED, view.URL, nil);
    } else emit(_key, FRAME_LOAD_FAILED, failed, nil);
}
- (void)webViewWebContentProcessDidTerminate:(WKWebView *)view {
    _ready = NO;
    _approved = nil;
    _provisional = nil;
    _commit = nil;
    if (self.live) emit(_key, FRAME_RENDERER_EXITED, nil, nil);
}
- (void)webView:(WKWebView *)view requestMediaCapturePermissionForOrigin:(WKSecurityOrigin *)origin
        initiatedByFrame:(WKFrameInfo *)frame type:(WKMediaCaptureType)type
        decisionHandler:(void (^)(WKPermissionDecision))decide {
    decide(WKPermissionDecisionDeny);
}
- (void)webView:(WKWebView *)view runOpenPanelWithParameters:(WKOpenPanelParameters *)params
        initiatedByFrame:(WKFrameInfo *)frame completionHandler:(void (^)(NSArray<NSURL *> *))complete {
    complete(nil); // Only an explicit managed picker may access the filesystem.
}
- (void)userContentController:(WKUserContentController *)controller didReceiveScriptMessage:(WKScriptMessage *)message {
    if (!self.live || !_ready || message.webView != _web || !message.frameInfo.mainFrame ||
        ![message.name isEqualToString:@"frame"] || ![message.body isKindOfClass:NSString.class]) return;
    NSString *payload = message.body;
    NSURL *sender = message.frameInfo.request.URL;
    if (!payload.length || payload.length > 65536 || !localURL(sender, _source) ||
        !localURL(_web.URL, _source) || [payload rangeOfString:@"\0"].location != NSNotFound) return;
    if (_traceStart) {
        traceStartup(_traceStart, _key, "first-message");
        _traceStart = 0;
    }
    emit(_key, FRAME_MESSAGE, sender, payload);
}
@end

// Keep application termination inside the managed lifetime rather than letting
// AppKit exit() a process that may still be draining managed services.
@interface FRApplicationDelegate : NSObject <NSApplicationDelegate>
@end
@implementation FRApplicationDelegate
- (BOOL)applicationShouldTerminateAfterLastWindowClosed:(NSApplication *)app { return NO; }
- (NSApplicationTerminateReply)applicationShouldTerminate:(NSApplication *)app {
    if (emit(0, FRAME_QUIT, nil, nil) == 1) frame_stop();
    return NSTerminateCancel;
}
@end

static void installMenu(NSString *name) {
    NSMenu *bar = [NSMenu new];
    NSMenu *app = [[NSMenu alloc] initWithTitle:name];
    [bar addItemWithTitle:name action:nil keyEquivalent:@""].submenu = app;
    [app addItemWithTitle:@"Close Window" action:@selector(performClose:) keyEquivalent:@"w"];
    [app addItemWithTitle:[@"Quit " stringByAppendingString:name] action:@selector(terminate:) keyEquivalent:@"q"];
    NSMenu *edit = [[NSMenu alloc] initWithTitle:@"Edit"];
    [bar addItemWithTitle:@"Edit" action:nil keyEquivalent:@""].submenu = edit;
    [edit addItemWithTitle:@"Undo" action:@selector(undo:) keyEquivalent:@"z"];
    [edit addItemWithTitle:@"Redo" action:@selector(redo:) keyEquivalent:@"Z"];
    [edit addItemWithTitle:@"Cut" action:@selector(cut:) keyEquivalent:@"x"];
    [edit addItemWithTitle:@"Copy" action:@selector(copy:) keyEquivalent:@"c"];
    [edit addItemWithTitle:@"Paste" action:@selector(paste:) keyEquivalent:@"v"];
    [edit addItemWithTitle:@"Select All" action:@selector(selectAll:) keyEquivalent:@"a"];
    NSApp.mainMenu = bar;
}

int frame_run(void *ctx, frame_callback fn, const char *app_name, int notifications) {
    if (!NSThread.isMainThread || !fn || callback) return 0;
    uint64_t start = startTrace();
    @autoreleasepool {
        int ok = 0;
        FRApplicationDelegate *delegate __attribute__((objc_precise_lifetime)) = [FRApplicationDelegate new];
        @try {
            NSString *name = string(app_name);
            if (!name.length) return 0;
            [NSApplication sharedApplication];
            if ([NSApp activationPolicy] != NSApplicationActivationPolicyRegular)
                [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
            NSApp.delegate = delegate;
            traceStartup(start, 0, "application");
            installMenu(name);
            traceStartup(start, 0, "menu");
            windows = [NSMutableDictionary dictionary];
            callback = fn;
            context = ctx;
            notificationsEnabled = notifications != 0;
            uint64_t token = ++generation;
            running = token;
            dispatch_async(dispatch_get_main_queue(), ^{
                if (running != token) return;
                traceStartup(start, 0, "started");
                emit(0, FRAME_STARTED, nil, nil);
            });
            [NSApp run];
            ok = 1;
        } @catch (NSException *error) { ok = 0; }
        @finally {
            running = 0;
            @try {
                for (FRSurface *surface in windows.allValues) {
                    [surface.window close];
                    [surface dispose];
                }
                NSApp.delegate = nil;
            } @catch (NSException *error) { ok = 0; }
            callback = NULL;
            context = NULL;
            windows = nil;
            ephemeralStore = nil;
        }
        return ok;
    }
}

int frame_wake(void) {
    uint64_t token = running;
    if (!token) return 0;
    // A picker opened by STARTED or DISPATCH can hold the serial main queue
    // until it returns. The main run loop also services common modes in runModal.
    CFRunLoopRef main = CFRunLoopGetMain();
    CFRunLoopPerformBlock(main, kCFRunLoopCommonModes, ^{
        @autoreleasepool {
            if (running == token) emit(0, FRAME_DISPATCH, nil, nil);
        }
    });
    CFRunLoopWakeUp(main);
    return 1;
}

static void stopApplication(void) {
    uint64_t token = generation;
    // Always unwind the current callback first, including FRAME_STARTED.
    dispatch_async(dispatch_get_main_queue(), ^{
        if (generation != token || !callback) return;
        [NSApp stop:nil];
        // stop: takes effect only after an actual event has been dispatched.
        NSEvent *event = [NSEvent otherEventWithType:NSEventTypeApplicationDefined location:NSZeroPoint
            modifierFlags:0 timestamp:0 windowNumber:0 context:nil subtype:0 data1:0 data2:0];
        [NSApp postEvent:event atStart:YES];
    });
}

void frame_stop(void) {
    if (!NSThread.isMainThread || !running) return;
    running = 0;
    if (!pickerOwner) { stopApplication(); return; }
    // Calling stop: inside runModal stops only the panel. Cancel it in its
    // own mode and let choosePath schedule the application stop on return.
    uint64_t token = generation;
    CFRunLoopRef main = CFRunLoopGetMain();
    CFRunLoopPerformBlock(main, (__bridge CFStringRef)NSModalPanelRunLoopMode, ^{
        if (generation == token && callback) [picker cancel:nil];
    });
    CFRunLoopWakeUp(main);
}

static FRSurface *createSurface(uint64_t key, NSString *title, int width, int height, BOOL borderless, BOOL flyout) {
    if (!key || !running || !title.length || windows[@(key)] || width <= 0 || height <= 0) return nil;
    NSWindowStyleMask style = borderless ? NSWindowStyleMaskBorderless :
        NSWindowStyleMaskTitled | NSWindowStyleMaskClosable | NSWindowStyleMaskMiniaturizable | NSWindowStyleMaskResizable;
    FRSurface *s = [FRSurface new];
    s.key = key;
    NSRect rect = NSMakeRect(0, 0, width, height);
    // Allocate the WindowServer backing on first show, after the content,
    // placement and (for web windows) initial load request are in place.
    if (flyout) {
        FRWebFlyout *panel = [[FRWebFlyout alloc] initWithContentRect:rect styleMask:NSWindowStyleMaskBorderless
            backing:NSBackingStoreBuffered defer:YES];
        panel.level = NSPopUpMenuWindowLevel;
        panel.hidesOnDeactivate = NO;
        panel.excludedFromWindowsMenu = YES;
        panel.collectionBehavior = NSWindowCollectionBehaviorTransient | NSWindowCollectionBehaviorMoveToActiveSpace |
            NSWindowCollectionBehaviorFullScreenAuxiliary;
        s.window = panel;
    } else s.window = [[FRWindow alloc] initWithContentRect:rect styleMask:style
        backing:NSBackingStoreBuffered defer:YES];
    if (!s.window) return nil;
    s.window.releasedWhenClosed = NO;
    s.window.title = title;
    s.window.delegate = s;
    windows[@(key)] = s;
    return s;
}

static int openWebWindow(uint64_t key, const frame_options *o, BOOL developerTools) {
    if (!NSThread.isMainThread || !o || !o->source || o->width < o->min_width ||
        o->height < o->min_height || o->min_width < 1 || o->min_height < 1) return 0;
    uint64_t start = startTrace();
    FRSurface *s = nil;
    @try {
        NSURL *url = [NSURL URLWithString:string(o->source)];
        if (!localURL(url, nil)) return 0;
        s = createSurface(key, string(o->title), o->width, o->height, o->borderless != 0, o->flyout != 0);
        if (!s) return 0;
        s.traceStart = start;
        traceStartup(start, key, "created");
        s.source = url;
        s.window.contentMinSize = NSMakeSize(o->min_width, o->min_height);
        WKWebViewConfiguration *config = [WKWebViewConfiguration new];
        if (o->ephemeral) {
            if (!ephemeralStore) ephemeralStore = WKWebsiteDataStore.nonPersistentDataStore;
            config.websiteDataStore = ephemeralStore;
        } else config.websiteDataStore = WKWebsiteDataStore.defaultDataStore;
        config.preferences.javaScriptCanOpenWindowsAutomatically = NO;
        config.mediaTypesRequiringUserActionForPlayback = WKAudiovisualMediaTypeAll;
        [config.userContentController addScriptMessageHandler:s name:@"frame"];
        s.web = [[WKWebView alloc] initWithFrame:s.window.contentView.bounds configuration:config];
        if (!s.web) { [s dispose]; return 0; }
        if (@available(macOS 13.3, *)) s.web.inspectable = developerTools;
        traceStartup(start, key, "webkit-ready");
        s.web.navigationDelegate = s;
        s.web.UIDelegate = s;
        if (o->user_agent) s.web.customUserAgent = string(o->user_agent);
        s.window.contentView = s.web;
        traceStartup(start, key, "navigate");
        WKNavigation *load = url.isFileURL
            ? [s.web loadFileURL:url allowingReadAccessToURL:url.URLByDeletingLastPathComponent]
            : [s.web loadRequest:[NSURLRequest requestWithURL:url]];
        if (!load) { [s dispose]; return 0; }
        traceStartup(start, key, "requested");
        // Let WebKit start while AppKit positions the window and reads the icon.
        if (o->flyout || o->positioned) {
            CGFloat top = NSMaxY(NSScreen.screens.firstObject.frame);
            if (o->flyout) {
                ((FRWebFlyout *)s.window).anchor = NSMakeRect(o->x, top - o->anchor_bottom,
                    (CGFloat)o->anchor_right - o->x, (CGFloat)o->anchor_bottom - o->y);
            } else [s.window setFrameTopLeftPoint:NSMakePoint(o->x, top - o->y)];
        } else [s.window center];
        if (o->icon) {
            NSImage *icon = [[NSImage alloc] initWithContentsOfFile:string(o->icon)];
            if (icon) NSApp.applicationIconImage = icon;
        }
        [s show];
        traceStartup(start, key, "mapped");
        return 1;
    } @catch (NSException *error) { [s dispose]; return 0; }
}

int frame_open(uint64_t key, const frame_options *o) {
    return openWebWindow(key, o, NO);
}

int frame_open_inspectable(uint64_t key, const frame_options *o) {
    return openWebWindow(key, o, YES);
}

int frame_panel(uint64_t key, const char *title, const char *text, const char *action) {
    if (!NSThread.isMainThread || !text || !action) return 0;
    FRSurface *s = nil;
    @try {
        s = createSurface(key, string(title), 380, 150, NO, NO);
        if (!s) return 0;
        s.window.contentMinSize = NSMakeSize(320, 140);
        [s.window center];
        NSView *box = s.window.contentView;
        NSTextField *label = [NSTextField wrappingLabelWithString:string(text)];
        NSButton *button = [NSButton buttonWithTitle:string(action) target:s action:@selector(press:)];
        button.keyEquivalent = @"\r";
        label.translatesAutoresizingMaskIntoConstraints = NO;
        button.translatesAutoresizingMaskIntoConstraints = NO;
        [box addSubview:label];
        [box addSubview:button];
        [NSLayoutConstraint activateConstraints:@[
            [label.topAnchor constraintEqualToAnchor:box.topAnchor constant:20],
            [label.leadingAnchor constraintEqualToAnchor:box.leadingAnchor constant:20],
            [label.trailingAnchor constraintEqualToAnchor:box.trailingAnchor constant:-20],
            [button.topAnchor constraintGreaterThanOrEqualToAnchor:label.bottomAnchor constant:12],
            [button.bottomAnchor constraintEqualToAnchor:box.bottomAnchor constant:-16],
            [button.trailingAnchor constraintEqualToAnchor:box.trailingAnchor constant:-16],
            [button.leadingAnchor constraintGreaterThanOrEqualToAnchor:box.leadingAnchor constant:16]
        ]];
        [s show];
        return 1;
    } @catch (NSException *error) { [s dispose]; return 0; }
}

int frame_command_window(uint64_t key, int command, int a, int b, const char *data) {
    if (!NSThread.isMainThread || !running) return 0;
    @try {
        FRSurface *s = windows[@(key)];
        if (!s) return 0;
        NSWindow *window = s.window;
        switch (command) {
            case FRAME_SHOW: case FRAME_FOCUS: [s show]; break;
            case FRAME_HIDE: [window orderOut:nil]; [s visibility:NO]; break;
            case FRAME_MINIMIZE: [window miniaturize:nil]; break;
            case FRAME_RESIZE:
                if (a <= 0 || b <= 0) return 0;
                [window setContentSize:NSMakeSize(MAX(a, window.contentMinSize.width),
                                                  MAX(b, window.contentMinSize.height))];
                if ([window isKindOfClass:FRWebFlyout.class]) [(FRWebFlyout *)window place];
                break;
            case FRAME_CLOSE: [window close]; break;
            case FRAME_SEND: {
                NSString *payload = string(data);
                if (!s.ready || !payload || !localURL(s.web.URL, s.source)) return 0;
                [s.web callAsyncJavaScript:@"window.__frameReceive(raw)"
                    arguments:@{@"raw":payload} inFrame:nil inContentWorld:WKContentWorld.pageWorld
                    completionHandler:nil];
                break;
            }
            case FRAME_ZOOM:
                if (!s.web || a < 50 || a > 200) return 0;
                s.web.pageZoom = a / 100.0;
                break;
            case FRAME_FULLSCREEN:
                if (((window.styleMask & NSWindowStyleMaskFullScreen) != 0) != (a != 0))
                    [window toggleFullScreen:nil];
                break;
            case FRAME_SUSPEND: case FRAME_RESUME: {
                // Public WebKit has no whole-page freeze. Pair media suspension
                // with orderOut: so AppKit can throttle an occluded WebView.
                BOOL pause = command == FRAME_SUSPEND;
                if (s.web && pause != s.suspended) {
                    [s.web setAllMediaPlaybackSuspended:pause completionHandler:nil];
                    s.suspended = pause;
                }
                break;
            }
            default: return 0;
        }
        return 1;
    } @catch (NSException *error) { return 0; }
}

typedef NS_ENUM(NSInteger, FRPickMode) { FRPickFile, FRPickFolder, FRPickSave };

static char *choosePath(uint64_t key, FRPickMode mode, const char *suggestedName) {
    if (!NSThread.isMainThread || !running || pickerOwner) return NULL;
    @try {
        FRSurface *owner = windows[@(key)];
        if (!owner.window) return NULL;
        pickerOwner = key;
        if (mode == FRPickSave) {
            picker = NSSavePanel.savePanel;
            picker.canCreateDirectories = YES;
            if (suggestedName) picker.nameFieldStringValue = string(suggestedName);
        } else {
            NSOpenPanel *open = NSOpenPanel.openPanel;
            open.canChooseDirectories = mode == FRPickFolder;
            open.canChooseFiles = mode == FRPickFile;
            open.allowsMultipleSelection = NO;
            picker = open;
        }
        // Creating the panel can itself pump a close or lifetime stop.
        if (!running || windows[@(key)] != owner) return NULL;
        if ([picker runModal] != NSModalResponseOK || !running || windows[@(key)] != owner) return NULL;
        const char *path = picker.URL.path.UTF8String;
        return path ? strdup(path) : NULL;
    } @catch (NSException *error) { return NULL; }
    @finally {
        pickerOwner = 0;
        picker = nil;
        if (!running) stopApplication();
    }
}

char *frame_choose(uint64_t key, int folder) {
    return choosePath(key, folder ? FRPickFolder : FRPickFile, NULL);
}

char *frame_save_file(uint64_t key, const char *suggestedName) {
    return choosePath(key, FRPickSave, suggestedName);
}

void frame_free(char *value) { free(value); }

// Capability checks can happen before frame_run and on worker threads.
FRAME_API int frame_can_notify(void) {
    @autoreleasepool {
        @try { return frHasNotificationIdentity() ? 1 : 0; }
        @catch (NSException *error) { return 0; }
    }
}

int frame_notify(const char *title, const char *message) {
    if (!NSThread.isMainThread || !running || !notificationsEnabled || !title || !message) return 0;
    @try {
        return frNotify(string(title), string(message));
    } @catch (NSException *error) { return 0; }
}
