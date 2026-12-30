#include "frame.h"

#include <gtk/gtk.h>
#include <gdk/gdkx.h>
#include <libnotify/notify.h>
#include "linux-webkit.h"
#include <stdlib.h>
#include <string.h>

// All state except the wake source belongs to the GTK main thread. Signal
// closures hold numeric ids, never pointers to windows that a nested modal
// loop or a managed callback may already have destroyed.
_Static_assert(sizeof(uintptr_t) >= sizeof(uint64_t), "FRAME requires 64-bit Linux");
typedef struct {
    GtkWidget *window;
    WebKitWebView *view;
    gboolean visible, committed, ready;
    guint64 navigation, provisional;
    gint64 trace_start;
} FrameGtkWindow;

static GHashTable *windows;
static GMainLoop *loop;
static frame_callback callback;
static void *context;
static gboolean stopping;
static char *notification_name;
static gboolean owns_notifications;
static GMutex wake_lock;
static guint wake_source;
static gboolean accepting;
static gint overlay_loop;

static gpointer key(uint64_t id) { return (gpointer)(uintptr_t)id; }
static FrameGtkWindow *find(gpointer id) { return windows ? g_hash_table_lookup(windows, id) : NULL; }

// Optional startup diagnostics go to stderr. Never include URLs or bridge data.
static void trace(gpointer id, const char *stage)
{
    FrameGtkWindow *w = find(id);
    if (w && w->trace_start)
        g_printerr("FRAME GTK %" G_GUINT64_FORMAT " %s %.2f ms\n", (guint64)(uintptr_t)id, stage,
                   (g_get_monotonic_time() - w->trace_start) / 1000.0);
}

static int emit(gpointer id, int event, const char *uri, const char *data)
{
    if (!callback || (id && event != FRAME_CLOSED && !find(id))) return 0;
    return callback(context, (uint64_t)(uintptr_t)id, event, uri, data);
}

static gboolean dispatch(gpointer unused)
{
    (void)unused;
    g_mutex_lock(&wake_lock);
    wake_source = 0;
    g_mutex_unlock(&wake_lock);
    if (!stopping) emit(NULL, FRAME_DISPATCH, NULL, NULL);
    return G_SOURCE_REMOVE;
}

int frame_wake(void)
{
    // g_main_context_invoke may inline a call from the UI thread. An idle
    // source always runs after the current callback returns.
    g_mutex_lock(&wake_lock);
    if (accepting && !wake_source)
        wake_source = g_idle_add_full(g_atomic_int_get(&overlay_loop) ? G_PRIORITY_DEFAULT_IDLE : G_PRIORITY_DEFAULT,
                                     dispatch, NULL, NULL);
    int queued = wake_source != 0;
    g_mutex_unlock(&wake_lock);
    return queued;
}

void frame_stop(void)
{
    if (!loop || stopping) return;
    stopping = TRUE;
    g_mutex_lock(&wake_lock);
    accepting = FALSE;
    if (wake_source) g_source_remove(wake_source);
    wake_source = 0;
    g_mutex_unlock(&wake_lock);

    GList *ids = g_hash_table_get_keys(windows);
    for (GList *it = ids; it; it = it->next) {
        FrameGtkWindow *w = find(it->data);
        if (w) gtk_widget_destroy(w->window);
    }
    g_list_free(ids);
    g_main_loop_quit(loop);
}

int frame_run(void *opaque, frame_callback fn, const char *name, int notifications)
{
    if (loop || !fn || !name || !gtk_init_check(NULL, NULL)) return 0;
    loop = g_main_loop_new(NULL, FALSE);
    windows = g_hash_table_new_full(g_direct_hash, g_direct_equal, NULL, g_free);
    callback = fn;
    context = opaque;
    stopping = FALSE;
    g_atomic_int_set(&overlay_loop, FALSE);
    if (notifications) notification_name = g_strdup(name);
    g_mutex_lock(&wake_lock);
    accepting = TRUE;
    g_mutex_unlock(&wake_lock);
    emit(NULL, FRAME_STARTED, NULL, NULL);
    if (!stopping) g_main_loop_run(loop);
    frame_stop();
    callback = NULL;
    context = NULL;
    g_clear_pointer(&windows, g_hash_table_unref);
    g_clear_pointer(&loop, g_main_loop_unref);
    if (owns_notifications) notify_uninit();
    owns_notifications = FALSE;
    g_clear_pointer(&notification_name, g_free);
    return 1;
}

static gboolean deleting(GtkWidget *widget, GdkEvent *event, gpointer id)
{
    (void)widget;
    (void)event;
    return emit(id, FRAME_CLOSE_REQUEST, NULL, NULL) != 1 || !find(id);
}

static void destroyed(GtkWidget *widget, gpointer id)
{
    (void)widget;
    if (windows && g_hash_table_remove(windows, id)) emit(id, FRAME_CLOSED, NULL, NULL);
}

static void visibility(GtkWidget *widget, gpointer id)
{
    FrameGtkWindow *w = find(id);
    if (!w || stopping || gtk_widget_in_destruction(widget)) return;
    gboolean visible = gtk_widget_get_mapped(widget) &&
        !(gdk_window_get_state(gtk_widget_get_window(widget)) & GDK_WINDOW_STATE_ICONIFIED);
    if (visible == w->visible) return;
    w->visible = visible;
    emit(id, visible ? FRAME_SHOWN : FRAME_HIDDEN, NULL, NULL);
}

static gboolean state_changed(GtkWidget *widget, GdkEventWindowState *event, gpointer id)
{
    if (event->changed_mask & GDK_WINDOW_STATE_ICONIFIED) visibility(widget, id);
    return FALSE;
}

static GtkWidget *create_window(gpointer id, const char *title, WebKitWebView *view)
{
    FrameGtkWindow *w = g_new0(FrameGtkWindow, 1);
    w->window = gtk_window_new(GTK_WINDOW_TOPLEVEL);
    w->view = view;
    g_hash_table_insert(windows, id, w);
    gtk_window_set_title(GTK_WINDOW(w->window), title);
    g_signal_connect(w->window, "delete-event", G_CALLBACK(deleting), id);
    g_signal_connect(w->window, "destroy", G_CALLBACK(destroyed), id);
    g_signal_connect(w->window, "map", G_CALLBACK(visibility), id);
    g_signal_connect(w->window, "unmap", G_CALLBACK(visibility), id);
    g_signal_connect(w->window, "window-state-event", G_CALLBACK(state_changed), id);
    return w->window;
}

static void panel_clicked(GtkButton *button, gpointer id)
{
    (void)button;
    emit(id, FRAME_PANEL_ACTION, NULL, NULL);
}

int frame_panel(uint64_t number, const char *title, const char *text, const char *action)
{
    gpointer id = key(number);
    if (!windows || stopping || !id || find(id) || !title || !text || !action) return 0;
    GtkWidget *window = create_window(id, title, NULL);
    gtk_window_set_position(GTK_WINDOW(window), GTK_WIN_POS_CENTER);
    gtk_window_set_default_size(GTK_WINDOW(window), 360, 140);
    GtkWidget *box = gtk_box_new(GTK_ORIENTATION_VERTICAL, 16);
    gtk_container_set_border_width(GTK_CONTAINER(box), 20);
    GtkWidget *label = gtk_label_new(text);
    gtk_label_set_line_wrap(GTK_LABEL(label), TRUE);
    gtk_label_set_xalign(GTK_LABEL(label), 0);
    GtkWidget *button = gtk_button_new_with_label(action);
    gtk_widget_set_halign(button, GTK_ALIGN_END);
    g_signal_connect(button, "clicked", G_CALLBACK(panel_clicked), id);
    gtk_box_pack_start(GTK_BOX(box), label, TRUE, TRUE, 0);
    gtk_box_pack_end(GTK_BOX(box), button, FALSE, FALSE, 0);
    gtk_container_add(GTK_CONTAINER(window), box);
    gtk_widget_show_all(window);
    return 1;
}

// WebKit asks for a decision even when a link or location.href repeats the
// current fragment. No commit follows, so check policy without starting a load.
static gboolean repeats_anchor(WebKitWebView *view, WebKitNavigationAction *action, const char *uri)
{
    if (!strchr(uri, '#') || g_strcmp0(uri, web.webkit_web_view_get_uri(view)) ||
        web.webkit_navigation_action_is_redirect(action)) return FALSE;
    WebKitNavigationType type = web.webkit_navigation_action_get_navigation_type(action);
    if (type != WEBKIT_NAVIGATION_TYPE_LINK_CLICKED && type != WEBKIT_NAVIGATION_TYPE_OTHER) return FALSE;
    const char *method = web.webkit_uri_request_get_http_method(web.webkit_navigation_action_get_request(action));
    return !g_strcmp0(method, "GET") || (!method && g_str_has_prefix(uri, "file:"));
}

static gboolean decide_policy(WebKitWebView *view, WebKitPolicyDecision *decision,
                              WebKitPolicyDecisionType type, gpointer id)
{
    gboolean allow = FALSE;
    if (type == WEBKIT_POLICY_DECISION_TYPE_NAVIGATION_ACTION ||
        type == WEBKIT_POLICY_DECISION_TYPE_NEW_WINDOW_ACTION) {
        WebKitNavigationAction *action = web.webkit_navigation_policy_decision_get_navigation_action(
            (WebKitNavigationPolicyDecision *)decision);
        const char *uri = web.webkit_uri_request_get_uri(web.webkit_navigation_action_get_request(action));
        if (type == WEBKIT_POLICY_DECISION_TYPE_NEW_WINDOW_ACTION)
            emit(id, FRAME_POPUP, uri, NULL);
        else if (uri) {
            trace(id, "navigation");
            FrameGtkWindow *w = find(id);
            int event = w && w->ready && repeats_anchor(view, action, uri)
                ? FRAME_CHECK_DOCUMENT : FRAME_NAVIGATING;
            allow = emit(id, event, uri, NULL) == 1;
            // WebKitGTK serializes load signals, but may ask for the next
            // decision before reporting cancellation of the running load.
            if (allow && event == FRAME_NAVIGATING && find(id) &&
                !web.webkit_navigation_action_is_redirect(action)) w->navigation++;
        }
    } else if (type == WEBKIT_POLICY_DECISION_TYPE_RESPONSE) {
        WebKitResponsePolicyDecision *response = (WebKitResponsePolicyDecision *)decision;
        allow = web.webkit_response_policy_decision_is_mime_type_supported(response);
        if (web.webkit_response_policy_decision_is_main_frame_main_resource(response)) {
            // Recheck the final URI after redirects. An error page must not
            // inherit a document challenge simply because its URI is trusted.
            WebKitURIResponse *resource = web.webkit_response_policy_decision_get_response(response);
            const char *uri = web.webkit_uri_response_get_uri(resource);
            guint status = web.webkit_uri_response_get_status_code(resource);
            if (status >= 400 || !allow) {
                char code[12];
                g_snprintf(code, sizeof(code), "%u", status);
                emit(id, FRAME_LOAD_FAILED, uri, status >= 400 ? code : NULL);
                allow = FALSE;
            } else allow = uri && emit(id, FRAME_NAVIGATING, uri, NULL) == 1;
        }
    }
    if (allow && find(id) && !stopping) web.webkit_policy_decision_use(decision);
    else web.webkit_policy_decision_ignore(decision);
    return TRUE;
}

static void load_changed(WebKitWebView *view, WebKitLoadEvent event, gpointer id)
{
    FrameGtkWindow *w = find(id);
    if (!w) return;
    const char *uri = web.webkit_web_view_get_uri(view);
    if (event == WEBKIT_LOAD_STARTED) {
        w->committed = FALSE;
        w->provisional = w->navigation;
    }
    if (event == WEBKIT_LOAD_COMMITTED) {
        trace(id, "commit");
        w->provisional = 0;
        w->ready = FALSE;
        w->committed = TRUE;
        emit(id, FRAME_LOADING, uri, NULL);
    } else if (event == WEBKIT_LOAD_FINISHED && w->committed) {
        trace(id, "finished");
        w->committed = FALSE;
        w->ready = TRUE;
        emit(id, FRAME_LOADED, uri, NULL);
    }
}

static gboolean load_failed(WebKitWebView *view, WebKitLoadEvent event, const char *uri,
                            GError *error, gpointer id)
{
    FrameGtkWindow *w = find(id);
    if (!w) return TRUE;
    // FINISHED follows both successful and failed loads. Never authorize
    // the default WebKit error page, even when its displayed URI is trusted.
    w->committed = FALSE;
    guint64 provisional = w->provisional;
    w->provisional = 0;
    if (g_error_matches(error, web.webkit_network_error_quark(), WEBKIT_NETWORK_ERROR_CANCELLED) ||
        g_error_matches(error, web.webkit_policy_error_quark(), WEBKIT_POLICY_ERROR_FRAME_LOAD_INTERRUPTED_BY_POLICY_CHANGE)) {
        if (event == WEBKIT_LOAD_STARTED && w->ready && provisional && provisional == w->navigation)
            emit(id, FRAME_NAVIGATION_CANCELLED, web.webkit_web_view_get_uri(view), NULL);
    } else emit(id, FRAME_LOAD_FAILED, uri, NULL);
    return TRUE;
}

static void terminated(WebKitWebView *view, WebKitWebProcessTerminationReason reason, gpointer id)
{
    (void)view;
    const char *detail = NULL;
    switch (reason) {
        case WEBKIT_WEB_PROCESS_CRASHED: detail = "crashed"; break;
        case WEBKIT_WEB_PROCESS_EXCEEDED_MEMORY_LIMIT: detail = "out-of-memory"; break;
        case WEBKIT_WEB_PROCESS_TERMINATED_BY_API: detail = "terminated"; break;
        default: break;
    }
    emit(id, FRAME_RENDERER_EXITED, NULL, detail);
}

static void message_received(WebKitUserContentManager *manager, WebKitJavascriptResult *result, gpointer id)
{
    (void)manager;
    FrameGtkWindow *w = find(id);
    // After a redirect get_uri can already name the provisional destination
    // while the old script is still running. This isn't a same-page hash change.
    if (!w || w->provisional) return;
    JSCValue *value = web.webkit_javascript_result_get_js_value(result);
    if (!value || !web.jsc_value_is_string(value)) return;
    GBytes *bytes = web.jsc_value_to_string_as_bytes(value);
    gsize size;
    const char *raw = g_bytes_get_data(bytes, &size);
    // The managed protocol accepts <=65536 UTF-16 code units. Reject embedded
    // NULs so truncation at the ABI cannot turn malformed input into JSON.
    if (size && size <= 3 * 65536 && g_utf8_validate(raw, (gssize)size, NULL)) {
        if (w->trace_start) {
            trace(id, "first-message");
            w->trace_start = 0;
        }
        char *message = g_strndup(raw, size);
        // WebKitGTK reports a value, not a sender frame. The managed side
        // requires a fresh token delivered only into the top-level context.
        emit(id, FRAME_MESSAGE, web.webkit_web_view_get_uri(w->view), message);
        g_free(message);
    }
    g_bytes_unref(bytes);
}

static gboolean deny_permission(WebKitWebView *view, WebKitPermissionRequest *request, gpointer id)
{
    (void)view;
    (void)id;
    web.webkit_permission_request_deny(request);
    return TRUE;
}

static gboolean deny_file(WebKitWebView *view, WebKitFileChooserRequest *request, gpointer id)
{
    (void)view;
    (void)id;
    web.webkit_file_chooser_request_cancel(request);
    return TRUE;
}

static gboolean deny_menu(WebKitWebView *view, WebKitContextMenu *menu, GdkEvent *event,
                          WebKitHitTestResult *hit, gpointer id)
{
    (void)view;
    (void)menu;
    (void)event;
    (void)hit;
    (void)id;
    return TRUE;
}

static gboolean inspect_key(WebKitWebView *view, GdkEventKey *event, gpointer unused)
{
    (void)unused;
    if (event->keyval != GDK_KEY_F12 || (event->state & gtk_accelerator_get_default_mod_mask())) return FALSE;
    web.webkit_web_inspector_show(web.webkit_web_view_get_inspector(view));
    return TRUE;
}

typedef struct {
    GdkWindow *parent;
    int x, y, last_x, last_y;
} OverlayPosition;

static void free_position(gpointer data)
{
    OverlayPosition *position = data;
    g_object_unref(position->parent);
    g_free(position);
}

static gboolean follow_owner(GtkWidget *widget, GdkFrameClock *clock, gpointer data)
{
    (void)clock;
    OverlayPosition *position = data;
    if (gdk_window_is_destroyed(position->parent)) {
        gtk_widget_destroy(widget);
        return G_SOURCE_REMOVE;
    }
    int x, y;
    gdk_window_get_origin(position->parent, &x, &y);
    if (x != position->last_x || y != position->last_y) {
        gtk_window_move(GTK_WINDOW(widget), x + position->x, y + position->y);
        position->last_x = x;
        position->last_y = y;
    }
    return G_SOURCE_CONTINUE;
}

static int open_web_window(uint64_t number, const frame_options *options, gboolean developer_tools,
                           GdkWindow *owner)
{
    gpointer id = key(number);
    if (!windows || stopping || !id || find(id) || !options || !options->source || !options->title) return 0;
    gint64 start = g_getenv("FRAME_TRACE_STARTUP") ? g_get_monotonic_time() : 0;
    if (!load_webkit()) return 0;
    if (start)
        g_printerr("FRAME GTK %" G_GUINT64_FORMAT " webkit-ready %.2f ms\n", (guint64)number,
                   (g_get_monotonic_time() - start) / 1000.0);
    WebKitUserContentManager *manager = web.webkit_user_content_manager_new();
    g_signal_connect(manager, "script-message-received::frame", G_CALLBACK(message_received), id);
    if (!web.webkit_user_content_manager_register_script_message_handler(manager, "frame")) {
        g_object_unref(manager);
        return 0;
    }
    WebKitWebView *view = g_object_new(web.webkit_web_view_get_type(),
        "user-content-manager", manager, "is-ephemeral", options->ephemeral != 0, NULL);
    g_object_unref(manager);
    WebKitSettings *settings = web.webkit_web_view_get_settings(view);
    web.webkit_settings_set_enable_developer_extras(settings, developer_tools);
    web.webkit_settings_set_disable_web_security(settings, FALSE);
    web.webkit_settings_set_allow_file_access_from_file_urls(settings, FALSE);
    web.webkit_settings_set_allow_universal_access_from_file_urls(settings, FALSE);
    web.webkit_settings_set_allow_top_navigation_to_data_urls(settings, FALSE);
    web.webkit_settings_set_javascript_can_open_windows_automatically(settings, FALSE);
    web.webkit_settings_set_javascript_can_access_clipboard(settings, FALSE);
    web.webkit_settings_set_enable_media_stream(settings, FALSE);
    web.webkit_settings_set_enable_webrtc(settings, FALSE);
    web.webkit_settings_set_media_playback_requires_user_gesture(settings, TRUE);
    if (options->user_agent) web.webkit_settings_set_user_agent(settings, options->user_agent);

    g_signal_connect(view, "decide-policy", G_CALLBACK(decide_policy), id);
    g_signal_connect(view, "load-changed", G_CALLBACK(load_changed), id);
    g_signal_connect(view, "load-failed", G_CALLBACK(load_failed), id);
    g_signal_connect(view, "web-process-terminated", G_CALLBACK(terminated), id);
    g_signal_connect(view, "permission-request", G_CALLBACK(deny_permission), id);
    g_signal_connect(view, "run-file-chooser", G_CALLBACK(deny_file), id);
    g_signal_connect(view, "context-menu", G_CALLBACK(deny_menu), id);
    if (developer_tools) g_signal_connect(view, "key-press-event", G_CALLBACK(inspect_key), NULL);
    GtkWidget *window = create_window(id, options->title, view);
    find(id)->trace_start = start;
    trace(id, "created");
    GtkWindow *top = GTK_WINDOW(window);
    gtk_window_set_default_size(top, options->width, options->height);
    gtk_widget_set_size_request(window, options->min_width, options->min_height);
    gtk_window_set_decorated(top, !options->borderless);
    if (options->icon) gtk_window_set_icon_from_file(top, options->icon, NULL);
    if (options->positioned) gtk_window_move(top, options->x, options->y);
    else gtk_window_set_position(top, GTK_WIN_POS_CENTER);
    if (owner) {
        GdkRGBA clear = {0};
        web.webkit_web_view_set_background_color(view, &clear);
        gtk_widget_set_visual(window, gdk_screen_get_rgba_visual(gtk_widget_get_screen(window)));
        gtk_widget_set_app_paintable(window, TRUE);
        gtk_window_set_skip_taskbar_hint(top, TRUE);
        gtk_window_set_skip_pager_hint(top, TRUE);
        gtk_window_set_focus_on_map(top, FALSE);
        gtk_window_set_accept_focus(top, FALSE);
        gtk_window_set_type_hint(top, GDK_WINDOW_TYPE_HINT_UTILITY);
        gtk_widget_realize(window);
        gdk_window_set_transient_for(gtk_widget_get_window(window), owner);
        OverlayPosition *p = g_new0(OverlayPosition, 1);
        *p = (OverlayPosition){g_object_ref(owner), options->x, options->y, G_MININT, G_MININT};
        follow_owner(window, NULL, p);
        gtk_widget_add_tick_callback(window, follow_owner, p, free_position);
    }
    gtk_container_add(GTK_CONTAINER(window), GTK_WIDGET(view));
    // Start the initial navigation before mapping the top-level window.
    // Otherwise the renderer may wait on an empty first frame.
    gtk_widget_show(GTK_WIDGET(view));
    if (find(id)) web.webkit_web_view_load_uri(view, options->source);
    if (find(id)) gtk_widget_show_all(window);
    trace(id, "mapped");
    return 1;
}

int frame_open_overlay(uint64_t number, const frame_options *options, intptr_t owner)
{
    GdkDisplay *display = gdk_display_get_default();
    GdkScreen *screen = gdk_screen_get_default();
    if (!owner || !GDK_IS_X11_DISPLAY(display) || !gdk_screen_is_composited(screen) ||
        !gdk_screen_get_rgba_visual(screen)) return 0;
    GdkWindow *parent = gdk_x11_window_foreign_new_for_display(display, (Window)owner);
    if (!parent) return 0;
    // A continuous render loop must yield to GTK layout, paint and WebKit IPC.
    g_atomic_int_set(&overlay_loop, TRUE);
    int result = open_web_window(number, options, FALSE, parent);
    g_object_unref(parent);
    return result;
}

int frame_open(uint64_t number, const frame_options *options)
{
    return open_web_window(number, options, FALSE, NULL);
}

int frame_open_inspectable(uint64_t number, const frame_options *options)
{
    return open_web_window(number, options, TRUE, NULL);
}

static void post_message(WebKitWebView *view, const char *message)
{
    // The script is constant. WebKit binds the payload as a typed argument.
    GVariantDict args;
    g_variant_dict_init(&args, NULL);
    g_variant_dict_insert(&args, "payload", "s", message);
    GVariant *values = g_variant_ref_sink(g_variant_dict_end(&args));
    web.webkit_web_view_call_async_javascript_function(view, "window.__frameReceive(payload);", -1,
        values, NULL, NULL, NULL, NULL, NULL);
    g_variant_unref(values);
}

int frame_command_window(uint64_t number, int command, int a, int b, const char *data)
{
    gpointer id = key(number);
    FrameGtkWindow *w = find(id);
    if (!w) return 0;
    GtkWindow *top = GTK_WINDOW(w->window);
    switch (command) {
    case FRAME_SHOW: gtk_widget_show(w->window); break;
    case FRAME_HIDE: gtk_widget_hide(w->window); break;
    case FRAME_MINIMIZE: gtk_window_iconify(top); break;
    case FRAME_FOCUS:
        gtk_widget_show(w->window);
        if (find(id)) gtk_window_present(top);
        break;
    case FRAME_RESIZE:
        if (a <= 0 || b <= 0) return 0;
        gtk_window_resize(top, a, b);
        break;
    case FRAME_CLOSE: gtk_widget_destroy(w->window); break;
    case FRAME_SEND:
        if (!w->view || !data) return 0;
        post_message(w->view, data);
        break;
    case FRAME_ZOOM:
        if (!w->view || a < 50 || a > 200) return 0;
        web.webkit_web_view_set_zoom_level(w->view, a / 100.0);
        break;
    case FRAME_FULLSCREEN:
        if (a) gtk_window_fullscreen(top);
        else gtk_window_unfullscreen(top);
        break;
    case FRAME_SUSPEND:
    case FRAME_RESUME:
        // WebKitGTK throttles unmapped pages itself. It has no public
        // per-WebView equivalent to WebView2's TrySuspend.
        break;
    default: return 0;
    }
    return 1;
}

static char *choose_path(uint64_t number, GtkFileChooserAction action, const char *suggested_name)
{
    static gboolean picking;
    gpointer id = key(number);
    FrameGtkWindow *w = find(id);
    if (!w || stopping || picking) return NULL;
    picking = TRUE;
    gboolean save = action == GTK_FILE_CHOOSER_ACTION_SAVE;
    const char *title = save ? "Save As" :
        (action == GTK_FILE_CHOOSER_ACTION_SELECT_FOLDER ? "Select folder" : "Select file");
    GtkWidget *dialog = gtk_file_chooser_dialog_new(title, GTK_WINDOW(w->window), action,
        "_Cancel", GTK_RESPONSE_CANCEL, save ? "_Save" : "_Open", GTK_RESPONSE_ACCEPT, NULL);
    // A managed stop can destroy the parent during gtk_dialog_run.
    g_object_ref_sink(dialog);
    gtk_window_set_destroy_with_parent(GTK_WINDOW(dialog), TRUE);
    if (save) {
        gtk_file_chooser_set_do_overwrite_confirmation(GTK_FILE_CHOOSER(dialog), TRUE);
        if (suggested_name) gtk_file_chooser_set_current_name(GTK_FILE_CHOOSER(dialog), suggested_name);
    }
    char *result = NULL;
    if (gtk_dialog_run(GTK_DIALOG(dialog)) == GTK_RESPONSE_ACCEPT && find(id) && !stopping) {
        char *filename = gtk_file_chooser_get_filename(GTK_FILE_CHOOSER(dialog));
        char *utf8 = filename ? g_filename_to_utf8(filename, -1, NULL, NULL, NULL) : NULL;
        if (utf8) {
            size_t length = strlen(utf8) + 1;
            result = malloc(length);
            if (result) memcpy(result, utf8, length);
        }
        g_free(utf8);
        g_free(filename);
    }
    gtk_widget_destroy(dialog);
    g_object_unref(dialog);
    picking = FALSE;
    return result;
}

char *frame_choose(uint64_t number, int folder)
{
    return choose_path(number, folder ? GTK_FILE_CHOOSER_ACTION_SELECT_FOLDER : GTK_FILE_CHOOSER_ACTION_OPEN, NULL);
}

char *frame_save_file(uint64_t number, const char *suggested_name)
{
    return choose_path(number, GTK_FILE_CHOOSER_ACTION_SAVE, suggested_name);
}

void frame_free(char *value) { free(value); }

int frame_notify(const char *title, const char *message)
{
    if (!notification_name || stopping || !title || !message) return 0;
    if (!notify_is_initted()) {
        if (!notify_init(notification_name)) return 0;
        owns_notifications = TRUE;
    }
    char *body = g_markup_escape_text(message, -1);
    NotifyNotification *notification = notify_notification_new(title, body, NULL);
    g_free(body);
    if (!notification) return 0;
    int ok = notify_notification_show(notification, NULL);
    g_object_unref(notification);
    return ok;
}
