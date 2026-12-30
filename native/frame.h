#pragma once
#include <stdint.h>

#ifdef _WIN32
#define FRAME_API __declspec(dllexport)
#else
#define FRAME_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

// All strings are UTF-8 and borrowed for the call only. No exceptions cross the ABI.
// The context is a per-loop opaque token. Window ids are nonzero, unique for
// the life of the loop. The callback returns 1 to allow NAVIGATING, 0 to deny.
enum frame_event {
    FRAME_STARTED = 1, FRAME_DISPATCH, FRAME_NAVIGATING, FRAME_LOADING,
    FRAME_LOADED, FRAME_POPUP, FRAME_MESSAGE, FRAME_CLOSED, FRAME_FAILED,
    FRAME_CLOSE_REQUEST, FRAME_HIDDEN, FRAME_SHOWN, FRAME_PANEL_ACTION,
    FRAME_CHECK_DOCUMENT, // Stateless request filter. Return 1 to allow.
    FRAME_LOAD_FAILED, // data: optional decimal HTTP status. Revoke this document.
    FRAME_RENDERER_EXITED, // data: crashed, out-of-memory, terminated, launch-failed or null.
    FRAME_QUIT, // User requested application termination. Stop only when the callback returns 1.
    FRAME_NAVIGATION_CANCELLED // Latest provisional navigation stopped. uri: surviving page.
};
typedef int (*frame_callback)(void *context, uint64_t id, int event,
    const char *uri, const char *data);
typedef struct frame_options {
    const char *title, *source, *icon, *user_agent;
    int width, height, min_width, min_height, x, y, positioned, borderless;
    int flyout, anchor_right, anchor_bottom; // x,y are the icon's top left.
    int ephemeral; // Non-persistent website data. Does not isolate windows by account.
} frame_options;
enum frame_command {
    FRAME_SHOW = 1, FRAME_HIDE, FRAME_MINIMIZE, FRAME_FOCUS, FRAME_RESIZE,
    FRAME_CLOSE, FRAME_SEND, FRAME_ZOOM, FRAME_FULLSCREEN, FRAME_SUSPEND, FRAME_RESUME
};
// One loop per process. Callback STARTED after setup, pump until frame_stop.
// FRAME_DISPATCH drains the managed queue. Only frame_wake can be called off-thread.
// Managed code decides when to stop. Stop also destroys remaining windows.
// Return 1 for success, 0 for failure on all int functions. No callbacks after run.
FRAME_API int frame_run(void *context, frame_callback callback, const char *app_name, int notifications);
FRAME_API int frame_wake(void);
FRAME_API void frame_stop(void);
// Open creates and shows the window. It is called by the managed first Show.
// Before a user close emit CLOSE_REQUEST. Return 0 means cancelled or already handled.
// Command CLOSE unconditionally destroys. Emit CLOSED exactly once when destroyed.
// HIDDEN and SHOWN report visibility changes. FAILED with id zero is fatal. Nonzero ids fail only that view.
FRAME_API int frame_open(uint64_t id, const frame_options *options);
// A separate opt-in keeps frame_options ABI-compatible. Older callers always open without inspection.
FRAME_API int frame_open_inspectable(uint64_t id, const frame_options *options);
FRAME_API int frame_open_overlay(uint64_t id, const frame_options *options, intptr_t owner);
FRAME_API int frame_command_window(uint64_t id, int command, int a, int b, const char *data);
// Picker returns malloc-owned UTF-8 or null. Folder = 1, file = 0.
FRAME_API char *frame_choose(uint64_t id, int folder);
// Save As takes an optional suggested filename. It never writes the file.
FRAME_API char *frame_save_file(uint64_t id, const char *suggested_name);
FRAME_API void frame_free(char *value);
FRAME_API int frame_notify(const char *title, const char *message);
// Browser-free status panel. One button, uses the given text. Notify
// PANEL_ACTION on press. Same close semantics as windows, no web navigation.
FRAME_API int frame_panel(uint64_t id, const char *title, const char *text, const char *action);
#ifdef __cplusplus
}
#endif
