// Exercise actual AppKit controls in the GUI session without synthesizing
// system input or asking the runner for accessibility permissions.
#define main companionMain
#import "../../native/macos-tray.m"
#undef main
#import "../../native/macos.m"
#include <assert.h>

static FRTray *tray;
static int quitRequests;
static int closed;
static int modalWakes;
static BOOL stopInPicker;

static void exerciseSavePanel(uint64_t owner) {
    // Called from the main dispatch queue or from an earlier FRAME wake.
    // The nested panel loop must deliver a wake before this call returns.
    __block BOOL observed = NO;
    NSTimer *wake = [NSTimer timerWithTimeInterval:0.25 repeats:YES block:^(NSTimer *timer) {
        if (pickerOwner != owner || !picker) return;
        assert(![picker isKindOfClass:NSOpenPanel.class]);
        assert([picker.nameFieldStringValue.stringByDeletingPathExtension isEqual:@"Notes"]);
        observed = YES;
        [timer invalidate];
        assert(frame_wake());
    }];
    [NSRunLoop.mainRunLoop addTimer:wake forMode:NSModalPanelRunLoopMode];
    assert(frame_save_file(owner, "Notes.txt") == NULL);
    [wake invalidate];
    assert(observed && modalWakes == 1 && !picker && !pickerOwner);
    assert(stopInPicker ? !running : windows[@(owner)].live);
}

static void exerciseTray(void) {
    // Run after the menu bar has had a turn to lay out its new status item.
    assert(tray.item.button.window);
    [tray activate:tray.item.button];
    [tray receive:@[@"show", @"1", @"Starting", @"One moment", @"Open"]];
    assert(tray.popover.shown);
    NSStackView *previous = (NSStackView *)tray.popover.contentViewController.view;
    NSButton *stale = (NSButton *)previous.arrangedSubviews.lastObject;
    [tray receive:@[@"refresh"]];
    [tray receive:@[@"update", @"2", @"Ready", @"Two items", @"Review", @"Settings"]];
    [tray choose:stale];
    assert(tray.popover.shown);
    NSStackView *stack = (NSStackView *)tray.popover.contentViewController.view;
    NSButton *button = (NSButton *)stack.arrangedSubviews.lastObject;
    assert([button.title isEqual:@"Settings"]);
    assert(button.tag == 1);
    [button performClick:nil];
    assert(!tray.popover.shown);
    [tray.menu performActionForItemAtIndex:0];
    [NSStatusBar.systemStatusBar removeStatusItem:tray.item];

    // Exercise both storage policies, actual panel styling, a close request
    // from Escape and the AppKit termination action used by Command-Q.
    const char *source = [NSURL fileURLWithPath:@"samples/Minimal/index.html"].absoluteString.UTF8String;
    frame_options options = {.title = "Test", .source = source, .width = 360, .height = 240,
        .min_width = 320, .min_height = 240, .flyout = 1, .anchor_right = 32, .anchor_bottom = 22, .ephemeral = 1};
    assert(frame_open(1, &options));
    FRSurface *first = windows[@1];
    assert(!first.web.configuration.websiteDataStore.persistent);
    if (@available(macOS 13.3, *)) assert(!first.web.inspectable);
    assert([first.window isKindOfClass:NSPanel.class]);
    NSEvent *escape = [NSEvent keyEventWithType:NSEventTypeKeyDown location:NSZeroPoint modifierFlags:0
        timestamp:0 windowNumber:first.window.windowNumber context:nil characters:@"\e"
        charactersIgnoringModifiers:@"\e" isARepeat:NO keyCode:53];
    [first.window sendEvent:escape];
    assert(closed == 1);
    options.flyout = options.ephemeral = 0;
    assert(frame_open_inspectable(2, &options));
    assert(windows[@2].web.configuration.websiteDataStore.persistent);
    if (@available(macOS 13.3, *)) assert(windows[@2].web.inspectable);
    exerciseSavePanel(2);
    [NSApp terminate:nil];
    assert(quitRequests == 1 && running && closed == 1 && windows[@2].live);
    [NSApp terminate:nil];
}

static int receiveEvent(void *ctx, uint64_t key, int event, const char *uri, const char *data) {
    switch (event) {
        case FRAME_STARTED:
            if (stopInPicker) {
                assert(frame_panel(2, "Test", "Ready", "Close"));
                assert(frame_wake());
                break;
            }
            tray = [FRTray new];
            [tray receive:@[@"start", @"FRAME", @"F", @"1", @"Open", @"Quit"]];
            dispatch_after(dispatch_time(DISPATCH_TIME_NOW, NSEC_PER_MSEC * 250), dispatch_get_main_queue(), ^{
                exerciseTray();
            });
            break;
        case FRAME_CLOSED: closed++; break;
        case FRAME_DISPATCH:
            if (stopInPicker && !picker) {
                exerciseSavePanel(2);
                break;
            }
            assert(picker && pickerOwner == 2);
            modalWakes++;
            if (stopInPicker) frame_stop();
            else [picker cancel:nil];
            break;
        case FRAME_QUIT: return ++quitRequests > 1;
        case FRAME_FAILED: abort();
    }
    return 1;
}

int main(int argc, const char *argv[]) {
    stopInPicker = argc == 2 && !strcmp(argv[1], "--modal-stop");
    assert(frame_can_notify() == 0); // No bundle identity in this command-line test.
    assert(frame_run(NULL, receiveEvent, "FRAME", 0));
    if (stopInPicker) {
        assert(closed == 1 && modalWakes == 1);
        return 0;
    }
    assert(quitRequests == 2 && closed == 2);
    puts("AppKit tray, flyout, storage and quit checks passed");
    return 0;
}
