// AppKit needs a main thread even when the owner is a headless .NET service.
// Private pipes carry UTF-8 JSON string arrays in and fixed event names plus
// numbers out. No user text enters argv, script source, or the return channel.
#import <AppKit/AppKit.h>
#import <dispatch/dispatch.h>
#import "macos-notifications.h"
#include <math.h>
#include <stdio.h>
#include <stdlib.h>

@interface FRTray : NSObject <NSPopoverDelegate>
@property(nonatomic, strong) NSStatusItem *item;
@property(nonatomic, strong) NSMenu *menu;
@property(nonatomic, strong) NSPopover *popover;
@property(nonatomic) NSInteger revision;
@property(nonatomic) BOOL primary;
@property(nonatomic) BOOL disconnected;
- (void)receive:(NSArray<NSString *> *)command;
- (void)cancelMenuOnDisconnect:(id)sender;
- (void)stop;
@end

@implementation FRTray
- (void)start:(NSArray<NSString *> *)args {
    _item = [NSStatusBar.systemStatusBar statusItemWithLength:NSVariableStatusItemLength];
    NSStatusBarButton *button = _item.button;
    if (!button) { [self stop]; return; }
    button.title = args[2];
    button.toolTip = args[1];
    [button setAccessibilityLabel:args[1]];
    button.target = self;
    button.action = @selector(activate:);
    [button sendActionOn:NSEventMaskLeftMouseUp | NSEventMaskRightMouseUp];
    _primary = args[3].boolValue;
    _menu = [[NSMenu alloc] initWithTitle:args[1]];
    _menu.autoenablesItems = NO;
    for (NSUInteger i = 4; i < args.count; i++) {
        NSMenuItem *entry = [_menu addItemWithTitle:args[i] action:@selector(selectItem:) keyEquivalent:@""];
        entry.tag = i - 4;
        entry.target = self;
    }
    printf("ready %d\n", frHasNotificationIdentity() ? 1 : 0);
}

- (void)activate:(NSStatusBarButton *)button {
    NSEvent *event = NSApp.currentEvent;
    if (!_primary || event.type == NSEventTypeRightMouseUp || (event.modifierFlags & NSEventModifierFlagControl)) {
        [_popover close];
        puts("menu");
        return;
    }
    if (_popover.shown) { [_popover close]; return; }
    NSRect rect = [button.window convertRectToScreen:[button convertRect:button.bounds toView:nil]];
    CGFloat top = NSMaxY(NSScreen.screens.firstObject.frame);
    printf("activate %.0f %.0f %.0f %.0f\n", floor(NSMinX(rect)), floor(top - NSMaxY(rect)),
           ceil(NSMaxX(rect)), ceil(top - NSMinY(rect)));
}

- (void)selectItem:(NSMenuItem *)sender { printf("invoke %ld\n", (long)sender.tag); }

- (void)openMenu:(NSString *)states {
    if (_disconnected || (NSUInteger)_menu.numberOfItems != states.length) return;
    for (NSMenuItem *entry in _menu.itemArray)
        entry.state = [states characterAtIndex:entry.tag] == '1' ? NSControlStateValueOn : NSControlStateValueOff;
    NSStatusBarButton *button = _item.button;
    [_menu popUpMenuPositioningItem:nil atLocation:NSMakePoint(0, NSMaxY(button.bounds)) inView:button];
}

- (void)choose:(NSButton *)sender {
    // An old button may finish tracking after a refresh replaced its card.
    if (!_popover.shown || ![sender isDescendantOf:_popover.contentViewController.view]) return;
    printf("action %ld %ld\n", (long)_revision, (long)sender.tag);
    [_popover close];
}

- (void)popoverDidClose:(NSNotification *)note {
    if (_popover != note.object) return;
    printf("closed %ld\n", (long)_revision);
    _popover = nil;
}

- (void)show:(NSArray<NSString *> *)args {
    NSTextField *heading = [NSTextField wrappingLabelWithString:args[2]];
    heading.font = [NSFont boldSystemFontOfSize:NSFont.systemFontSize];
    NSTextField *detail = [NSTextField wrappingLabelWithString:args[3]];
    detail.textColor = NSColor.secondaryLabelColor;
    heading.preferredMaxLayoutWidth = detail.preferredMaxLayoutWidth = 300;
    NSStackView *stack = [NSStackView stackViewWithViews:@[heading, detail]];
    stack.orientation = NSUserInterfaceLayoutOrientationVertical;
    stack.alignment = NSLayoutAttributeLeading;
    stack.spacing = 8;
    stack.edgeInsets = NSEdgeInsetsMake(16, 16, 16, 16);
    for (NSUInteger i = 4; i < args.count; i++) {
        NSButton *button = [NSButton buttonWithTitle:args[i] target:self action:@selector(choose:)];
        button.tag = i - 4;
        button.toolTip = args[i];
        if (!button.tag) button.keyEquivalent = @"\r";
        [stack addArrangedSubview:button];
    }
    for (NSView *view in stack.arrangedSubviews)
        [view.widthAnchor constraintEqualToConstant:300].active = YES;
    stack.frame = (NSRect){NSZeroPoint, stack.fittingSize};
    if (!_popover) {
        _popover = [NSPopover new];
        _popover.behavior = NSPopoverBehaviorTransient;
        _popover.animates = NO;
        _popover.delegate = self;
    }
    _revision = args[1].integerValue;
    NSViewController *controller = [NSViewController new];
    controller.view = stack;
    _popover.contentViewController = controller;
    if (!_popover.shown) {
        NSStatusBarButton *button = _item.button;
        if (@available(macOS 14.0, *)) [NSApp activate];
        else [NSApp activateIgnoringOtherApps:YES];
        [_popover showRelativeToRect:button.bounds ofView:button preferredEdge:NSMinYEdge];
        [stack.window makeKeyWindow];
    }
}

- (void)receive:(NSArray<NSString *> *)args {
    NSString *op = args.firstObject;
    if (!_item) {
        if ([op isEqual:@"start"] && args.count >= 5) [self start:args];
        else [self stop];
    } else if ([op isEqual:@"menu"] && args.count == 2) [self openMenu:args[1]];
    else if ([op isEqual:@"notify"] && args.count == 2) frNotify(_menu.title, args[1]);
    else if ([op isEqual:@"dismiss"]) [_popover close];
    else if ([op isEqual:@"refresh"]) {
        if (_popover.shown) printf("refresh %ld\n", (long)_revision);
    } else if (args.count >= 5 && args.count <= 7 &&
               ([op isEqual:@"show"] || ([op isEqual:@"update"] && _popover.shown))) [self show:args];
}

- (void)cancelMenuOnDisconnect:(id)sender {
    _disconnected = YES;
    [_menu cancelTracking];
}

- (void)stop {
    [self cancelMenuOnDisconnect:nil];
    [_popover close];
    if (_item) [NSStatusBar.systemStatusBar removeStatusItem:_item];
    [NSApp terminate:nil];
}
@end

static void readOwner(FRTray *tray) {
    char *line = NULL;
    size_t size = 0;
    ssize_t length;
    while ((length = getline(&line, &size, stdin)) > 0) @autoreleasepool {
        NSData *data = [NSData dataWithBytes:line length:length];
        NSArray *command = [NSJSONSerialization JSONObjectWithData:data options:0 error:NULL];
        if (![command isKindOfClass:NSArray.class]) break;
        for (id arg in command) if (![arg isKindOfClass:NSString.class]) { command = nil; break; }
        if (!command) break;
        dispatch_async(dispatch_get_main_queue(), ^{ [tray receive:command]; });
    }
    free(line);
    // EOF also fires on an owner's crash. Never leave an orphan status item.
    // A synchronous popup holds the main queue until menu tracking ends.
    // Cancel inside its nested run loop so the queued stop can run.
    [tray performSelectorOnMainThread:@selector(cancelMenuOnDisconnect:) withObject:nil
                       waitUntilDone:NO modes:@[NSEventTrackingRunLoopMode]];
    dispatch_async(dispatch_get_main_queue(), ^{ [tray stop]; });
}

int main(void) {
    @autoreleasepool {
        setvbuf(stdout, NULL, _IOLBF, 0);
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];
        FRTray *tray = [FRTray new];
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{ readOwner(tray); });
        [NSApp run];
    }
    return 0;
}
