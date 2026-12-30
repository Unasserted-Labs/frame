#pragma once

#include <dlfcn.h>
#include <webkit2/webkit2.h>

#if !WEBKIT_CHECK_VERSION(2, 40, 0)
#error "FRAME requires WebKitGTK 4.1 version 2.40 or later"
#endif

// A tray or GTK status panel must not map the browser libraries. Use their
// installed headers for signatures, and resolve all functions (including
// JavaScriptCore from WebKit's dependencies) on the first web window only.
#define FRAME_WEBKIT_API(X) \
    X(jsc_value_is_string) \
    X(jsc_value_to_string_as_bytes) \
    X(webkit_file_chooser_request_cancel) \
    X(webkit_get_major_version) \
    X(webkit_get_minor_version) \
    X(webkit_javascript_result_get_js_value) \
    X(webkit_navigation_action_get_navigation_type) \
    X(webkit_navigation_action_get_request) \
    X(webkit_navigation_action_is_redirect) \
    X(webkit_navigation_policy_decision_get_navigation_action) \
    X(webkit_network_error_quark) \
    X(webkit_permission_request_deny) \
    X(webkit_policy_decision_ignore) \
    X(webkit_policy_decision_use) \
    X(webkit_policy_error_quark) \
    X(webkit_response_policy_decision_get_response) \
    X(webkit_response_policy_decision_is_main_frame_main_resource) \
    X(webkit_response_policy_decision_is_mime_type_supported) \
    X(webkit_settings_set_allow_file_access_from_file_urls) \
    X(webkit_settings_set_allow_top_navigation_to_data_urls) \
    X(webkit_settings_set_allow_universal_access_from_file_urls) \
    X(webkit_settings_set_disable_web_security) \
    X(webkit_settings_set_enable_developer_extras) \
    X(webkit_settings_set_enable_media_stream) \
    X(webkit_settings_set_enable_webrtc) \
    X(webkit_settings_set_javascript_can_access_clipboard) \
    X(webkit_settings_set_javascript_can_open_windows_automatically) \
    X(webkit_settings_set_media_playback_requires_user_gesture) \
    X(webkit_settings_set_user_agent) \
    X(webkit_uri_request_get_http_method) \
    X(webkit_uri_request_get_uri) \
    X(webkit_uri_response_get_status_code) \
    X(webkit_uri_response_get_uri) \
    X(webkit_user_content_manager_new) \
    X(webkit_user_content_manager_register_script_message_handler) \
    X(webkit_web_inspector_show) \
    X(webkit_web_view_call_async_javascript_function) \
    X(webkit_web_view_get_inspector) \
    X(webkit_web_view_get_settings) \
    X(webkit_web_view_get_uri) \
    X(webkit_web_view_set_background_color) \
    X(webkit_web_view_load_uri) \
    X(webkit_web_view_get_type) \
    X(webkit_web_view_set_zoom_level)

typedef struct {
#define DECLARE(name) __typeof__(&name) name;
    FRAME_WEBKIT_API(DECLARE)
#undef DECLARE
} WebKitApi;

static WebKitApi web;

// GTK thread only. Publish a complete table or leave the host usable for
// native windows. Registered GTypes and workers outlive individual WebViews,
// so the successful dlopen reference must be held for the process lifetime.
static gboolean load_webkit(void)
{
    if (web.webkit_get_major_version) return TRUE;
    void *handle = dlopen("libwebkit2gtk-4.1.so.0", RTLD_NOW | RTLD_LOCAL);
    if (!handle) {
        g_printerr("FRAME requires WebKitGTK 4.1 (2.40+) for web content: %s\n", dlerror());
        return FALSE;
    }
    WebKitApi api;
#define RESOLVE(name) if (!(api.name = dlsym(handle, #name))) goto missing;
    FRAME_WEBKIT_API(RESOLVE)
#undef RESOLVE
    if (api.webkit_get_major_version() < 2 ||
        (api.webkit_get_major_version() == 2 && api.webkit_get_minor_version() < 40)) goto missing;
    web = api;
    return TRUE;

missing:
    g_printerr("FRAME requires WebKitGTK 4.1 (2.40+) for web content.\n");
    dlclose(handle);
    return FALSE;
}

#undef FRAME_WEBKIT_API
