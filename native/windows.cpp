// Windows provider. Only the wake-up HWND is shared with producer threads.
// WebView2 and all window state stay on the STA that enters frame_run.
#ifndef UNICODE
#define UNICODE
#endif
#ifndef _UNICODE
#define _UNICODE
#endif
#define NOMINMAX
#include <windows.h>
#include <windowsx.h>
#include <dcomp.h>
#pragma comment(lib, "dcomp")
#include <shellapi.h>
#include <shlobj.h>
#include <shobjidl.h>
#include <wrl.h>
#include <WebView2.h>
#include <WebView2EnvironmentOptions.h>
#include "frame.h"
#include "webview2-minimum.h"

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <memory>
#include <string>
#include <unordered_map>
#include <vector>

#pragma comment(lib, "user32")
#pragma comment(lib, "gdi32")
#pragma comment(lib, "ole32")
#pragma comment(lib, "oleaut32")
#pragma comment(lib, "shell32")
#pragma comment(lib, "shlwapi")
#pragma comment(lib, "version")
#pragma comment(lib, "advapi32")
#pragma comment(lib, "uuid")

namespace {
using Microsoft::WRL::Callback;
using Microsoft::WRL::ComPtr;
constexpr wchar_t WindowClass[] = L"UnassertedLabs.Frame.Host.1";
constexpr UINT Dispatch = WM_APP + 121;
constexpr int PanelButton = 101;
constexpr UINT_PTR DismissFlyout = 1;
std::atomic<HWND> dispatcher{nullptr};

void check(HRESULT hr) { if (FAILED(hr)) throw hr; }

std::wstring wide(const char* text) {
    if (!text || !*text) return {};
    const int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text, -1, nullptr, 0);
    if (!n) throw E_INVALIDARG;
    std::wstring result(n, L'\0');
    if (!MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text, -1, result.data(), n)) throw E_INVALIDARG;
    result.pop_back();
    return result;
}

std::string utf8(const wchar_t* text) {
    if (!text || !*text) return {};
    const int n = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, text, -1, nullptr, 0, nullptr, nullptr);
    if (!n) throw E_INVALIDARG;
    std::string result(n, '\0');
    if (!WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, text, -1, result.data(), n, nullptr, nullptr))
        throw E_INVALIDARG;
    result.pop_back();
    return result;
}

struct ComText {
    LPWSTR value = nullptr;
    ~ComText() { CoTaskMemFree(value); }
};

constexpr char RuntimeIncompatible[] = "webview2-incompatible";

// Check the environment the loader actually selected, including any policy
// override. This avoids a second runtime discovery on the launch path.
const char* environmentFailure(HRESULT result, ICoreWebView2Environment* env) noexcept {
    if (result == HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND) ||
        result == HRESULT_FROM_WIN32(ERROR_PRODUCT_UNINSTALLED)) return "webview2-missing";
    if (result == E_NOINTERFACE) return RuntimeIncompatible;
    if (FAILED(result) || !env) return "Unable to create the WebView2 environment.";
    ComText version;
    int order = 0;
    // The SDK handles version components numerically and recognizes channel suffixes.
    if (FAILED(env->get_BrowserVersionString(&version.value)) || !version.value ||
        FAILED(CompareBrowserVersions(version.value, L"" FRAME_WEBVIEW2_MINIMUM, &order)) || order < 0)
        return RuntimeIncompatible;
    return nullptr;
}

struct Window : std::enable_shared_from_this<Window> {
    uint64_t id;
    HWND handle = nullptr;
    HWND owner = nullptr;
    ComPtr<IDCompositionDevice> composition;
    ComPtr<IDCompositionTarget> target;
    ComPtr<IDCompositionVisual> visual;
    ComPtr<ICoreWebView2CompositionController> input;
    HICON icon = nullptr;
    HWND label = nullptr, button = nullptr;
    HFONT font = nullptr;
    bool panel = false, visible = false, fullscreen = false, closed = false;
    bool suspendRequested = false, attaching = false, flyout = false;
    RECT anchor{};
    int minWidth = 1, minHeight = 1, zoom = 100;
    LONG_PTR oldStyle = 0;
    WINDOWPLACEMENT placement{sizeof(WINDOWPLACEMENT)};
    std::wstring source, userAgent;
    ComPtr<ICoreWebView2Controller> controller;
    ComPtr<ICoreWebView2> web;
    UINT64 navigation = 0;
    bool committed = false, ready = false, ephemeral = false, developerTools = false;
    using Clock = std::chrono::steady_clock;
    Clock::time_point traceStart{};

    explicit Window(uint64_t key) : id(key) {
        if (GetEnvironmentVariableW(L"FRAME_TRACE_STARTUP", nullptr, 0))
            traceStart = Clock::now();
    }
    // Cumulative time since open. Keep diagnostics off the sample protocol.
    void trace(const char* stage) const noexcept {
        if (traceStart == Clock::time_point{}) return;
        const std::chrono::duration<double, std::milli> elapsed = Clock::now() - traceStart;
        std::fprintf(stderr, "FRAME WebView2 %llu %s %.2f ms\n",
            static_cast<unsigned long long>(id), stage, elapsed.count());
    }
    ~Window() {
        if (icon) DestroyIcon(icon);
        if (font) DeleteObject(font);
    }

    void layout();
    void visibility();
    void memoryTarget();
    void requestSuspend();
    void full(bool enabled);
    void attach(ICoreWebView2Environment* environment);

private:
    void configureWebView();
    void bindWindowKeys();
    void bindNavigation();
    void bindBridge();
    void bindBrowserPolicy();
    void bind();
};

struct Loop {
    void* context;
    frame_callback callback;
    std::wstring name;
    bool notifications = false, stopping = false, loading = false, iconAdded = false;
    std::unordered_map<uint64_t, std::shared_ptr<Window>> windows;
    ComPtr<ICoreWebView2Environment> environment;
    ComPtr<IFileDialog> dialog;
    uint64_t dialogOwner = 0;
    NOTIFYICONDATAW notification{sizeof(NOTIFYICONDATAW)};
    int send(uint64_t id, int type, const char* uri = nullptr, const char* data = nullptr) const {
        return callback(context, id, type, uri, data);
    }
    void browser(const std::shared_ptr<Window>& window);
};

std::shared_ptr<Loop> loop;

void fail(uint64_t id, const char* detail) noexcept {
    if (loop && !loop->stopping) loop->send(id, FRAME_FAILED, nullptr, detail);
}

// Weak captures avoid cycles through the COM event sources. A closing HWND
// may outlive pending creation or suspension callbacks.
template<typename Body>
HRESULT withWindow(const std::weak_ptr<Window>& weak, Body body) noexcept {
    if (auto w = weak.lock(); w && !w->closed && loop && !loop->stopping) {
        try { body(*w); }
        catch (HRESULT hr) {
            // Keep required COM interface checks even after the version gate.
            fail(w->id, hr == E_NOINTERFACE ? RuntimeIncompatible : "WebView2 operation failed.");
            return hr;
        }
        catch (...) {
            fail(w->id, "WebView2 operation failed.");
            return E_FAIL;
        }
    }
    return S_OK;
}

void Window::requestSuspend() {
    suspendRequested = true;
    if (!web || visible) return;
    ComPtr<ICoreWebView2_3> idle;
    if (FAILED(web.As(&idle))) return;
    // A pending request can finish after the user restored the window.
    idle->TrySuspend(Callback<ICoreWebView2TrySuspendCompletedHandler>(
        [weak = weak_from_this()](HRESULT result, BOOL suspended) -> HRESULT {
            return withWindow(weak, [&](Window& w) {
                if (SUCCEEDED(result) && suspended && !w.suspendRequested) {
                    ComPtr<ICoreWebView2_3> active;
                    if (SUCCEEDED(w.web.As(&active))) active->Resume();
                }
            });
        }).Get());
}

void Window::memoryTarget() {
    // Optional on older WebView2 runtimes. This is a hint, not an eviction.
    ComPtr<ICoreWebView2_19> memory;
    if (web && SUCCEEDED(web.As(&memory)))
        memory->put_MemoryUsageTargetLevel(visible ? COREWEBVIEW2_MEMORY_USAGE_TARGET_LEVEL_NORMAL
                                                  : COREWEBVIEW2_MEMORY_USAGE_TARGET_LEVEL_LOW);
}

void Window::visibility() {
    bool shown = IsWindowVisible(handle) && !IsIconic(handle);
    if (closed || shown == visible) return;
    visible = shown;
    if (shown) suspendRequested = false;
    if (controller) controller->put_IsVisible(shown);
    memoryTarget();
    loop->send(id, shown ? FRAME_SHOWN : FRAME_HIDDEN);
}

void Window::layout() {
    RECT area{};
    if (!GetClientRect(handle, &area)) return;
    if (controller) controller->put_Bounds(area);
    if (button) {
        const UINT dpi = GetDpiForWindow(handle);
        const int pad = MulDiv(16, dpi, 96), h = MulDiv(32, dpi, 96);
        MoveWindow(label, pad, pad, area.right - pad * 2, area.bottom - pad * 3 - h, TRUE);
        MoveWindow(button, pad, area.bottom - h - pad, area.right - pad * 2, h, TRUE);
    }
}

void Window::full(bool enabled) {
    if (owner || flyout || fullscreen == enabled) return;
    if (enabled) {
        MONITORINFO info{sizeof(MONITORINFO)};
        if (!GetWindowPlacement(handle, &placement) ||
            !GetMonitorInfoW(MonitorFromWindow(handle, MONITOR_DEFAULTTONEAREST), &info)) throw E_FAIL;
        fullscreen = true;
        oldStyle = GetWindowLongPtrW(handle, GWL_STYLE);
        SetWindowLongPtrW(handle, GWL_STYLE, (oldStyle & ~WS_OVERLAPPEDWINDOW) | WS_POPUP);
        const RECT& r = info.rcMonitor;
        SetWindowPos(handle, nullptr, r.left, r.top, r.right-r.left, r.bottom-r.top,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    } else {
        fullscreen = false;
        SetWindowLongPtrW(handle, GWL_STYLE, oldStyle);
        SetWindowPlacement(handle, &placement);
        SetWindowPos(handle, nullptr, 0, 0, 0, 0,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_NOSIZE | SWP_NOMOVE);
    }
}

void Window::configureWebView() {
    ComPtr<ICoreWebView2Settings> base;
    check(web->get_Settings(&base));
    ComPtr<ICoreWebView2Settings4> settings;
    check(base.As(&settings));
    check(settings->put_AreHostObjectsAllowed(FALSE));
    check(settings->put_AreDevToolsEnabled(developerTools));
    check(settings->put_AreDefaultContextMenusEnabled(FALSE));
    check(settings->put_AreDefaultScriptDialogsEnabled(FALSE));
    check(settings->put_AreBrowserAcceleratorKeysEnabled(FALSE));
    check(settings->put_IsGeneralAutofillEnabled(FALSE));
    check(settings->put_IsPasswordAutosaveEnabled(FALSE));
    check(settings->put_IsStatusBarEnabled(FALSE));
    check(settings->put_IsWebMessageEnabled(TRUE));
    if (!userAgent.empty()) check(settings->put_UserAgent(userAgent.c_str()));
}

// Controller.Close disconnects all the handlers together. Every registration
// retains only a weak reference to its owning window.
void Window::bindWindowKeys() {
    EventRegistrationToken token{};
    const auto weak = weak_from_this();
    // A focused WebView receives keys in its child HWND. Leave the COM
    // callback before closing the controller or destroying its parent.
    check(controller->add_AcceleratorKeyPressed(Callback<ICoreWebView2AcceleratorKeyPressedEventHandler>(
        [weak](ICoreWebView2Controller*, ICoreWebView2AcceleratorKeyPressedEventArgs* args) -> HRESULT {
            return withWindow(weak, [&](Window& w) {
                UINT key = 0;
                COREWEBVIEW2_KEY_EVENT_KIND kind{};
                check(args->get_VirtualKey(&key));
                check(args->get_KeyEventKind(&kind));
                if (kind != COREWEBVIEW2_KEY_EVENT_KIND_KEY_DOWN) return;
                if (w.flyout && key == VK_ESCAPE) {
                    check(args->put_Handled(TRUE));
                    PostMessageW(w.handle, WM_CLOSE, 0, 0);
                } else if (w.developerTools && key == VK_F12) {
                    // Allow only this shortcut, leaving browser accelerators disabled.
                    ComPtr<ICoreWebView2AcceleratorKeyPressedEventArgs2> accelerator;
                    check(args->QueryInterface(IID_PPV_ARGS(&accelerator)));
                    check(accelerator->put_IsBrowserAcceleratorKeyEnabled(TRUE));
                }
            });
        }).Get(), &token));
}

void Window::bindNavigation() {
    EventRegistrationToken token{};
    const auto weak = weak_from_this();
    // A navigation veto prevents a commit, but Chromium can initiate the
    // request concurrently. Filter documents before network I/O as well.
    // Reuse FRAME's stateless allowlist without mutating pending navigation.
    ComPtr<ICoreWebView2_22> requests;
    check(web.As(&requests));
    check(requests->AddWebResourceRequestedFilterWithRequestSourceKinds(
        L"*", COREWEBVIEW2_WEB_RESOURCE_CONTEXT_DOCUMENT,
        COREWEBVIEW2_WEB_RESOURCE_REQUEST_SOURCE_KINDS_ALL));
    check(web->add_WebResourceRequested(Callback<ICoreWebView2WebResourceRequestedEventHandler>(
        [weak](ICoreWebView2*, ICoreWebView2WebResourceRequestedEventArgs* args) -> HRESULT {
            return withWindow(weak, [&](Window& w) {
                w.trace("document-check");
                ComPtr<ICoreWebView2WebResourceRequest> request;
                ComText uri;
                bool allowed = false;
                if (SUCCEEDED(args->get_Request(&request)) && request &&
                    SUCCEEDED(request->get_Uri(&uri.value)) && uri.value) {
                    allowed = loop->send(w.id, FRAME_CHECK_DOCUMENT, utf8(uri.value).c_str()) == 1;
                }
                w.trace("document-checked");
                if (allowed) return;
                ComPtr<ICoreWebView2WebResourceResponse> denied;
                check(loop->environment->CreateWebResourceResponse(nullptr, 403,
                    L"Forbidden", L"Cache-Control: no-store", &denied));
                check(args->put_Response(denied.Get()));
            });
        }).Get(), &token));
    check(web->add_NavigationStarting(Callback<ICoreWebView2NavigationStartingEventHandler>(
        [weak](ICoreWebView2*, ICoreWebView2NavigationStartingEventArgs* args) -> HRESULT {
            HRESULT hr = args->put_Cancel(TRUE);
            if (FAILED(hr)) return hr;
            return withWindow(weak, [&](Window& w) {
                ComText target;
                UINT64 next = 0;
                BOOL redirected = FALSE;
                check(args->get_Uri(&target.value));
                check(args->get_NavigationId(&next));
                check(args->get_IsRedirected(&redirected));
                // Redirects retain their request's id. A late one must not
                // supersede a newer approved navigation.
                if (redirected && next != w.navigation) return;
                if (loop->send(w.id, FRAME_NAVIGATING, utf8(target.value).c_str()) != 1 || w.closed) return;
                w.trace("navigation");
                w.navigation = next;
                w.committed = false;
                check(args->put_Cancel(FALSE));
            });
        }).Get(), &token));
    check(web->add_FrameNavigationStarting(Callback<ICoreWebView2NavigationStartingEventHandler>(
        [](ICoreWebView2*, ICoreWebView2NavigationStartingEventArgs* args) -> HRESULT {
            return args->put_Cancel(TRUE);
        }).Get(), &token));
    check(web->add_ContentLoading(Callback<ICoreWebView2ContentLoadingEventHandler>(
        [weak](ICoreWebView2* sender, ICoreWebView2ContentLoadingEventArgs* args) -> HRESULT {
            return withWindow(weak, [&](Window& w) {
                UINT64 current = 0;
                BOOL error = TRUE;
                check(args->get_NavigationId(&current));
                check(args->get_IsErrorPage(&error));
                if (current != w.navigation) return;
                w.trace("commit");
                w.committed = !error;
                w.ready = false;
                ComText source;
                check(sender->get_Source(&source.value));
                loop->send(w.id, FRAME_LOADING, utf8(source.value).c_str());
            });
        }).Get(), &token));
    check(web->add_NavigationCompleted(Callback<ICoreWebView2NavigationCompletedEventHandler>(
        [weak](ICoreWebView2* sender, ICoreWebView2NavigationCompletedEventArgs* args) -> HRESULT {
            return withWindow(weak, [&](Window& w) {
                UINT64 current = 0;
                BOOL ok = FALSE;
                check(args->get_NavigationId(&current));
                if (current != w.navigation) return;
                const bool committed = w.committed;
                w.committed = false;
                check(args->get_IsSuccess(&ok));
                ComPtr<ICoreWebView2NavigationCompletedEventArgs2> response;
                check(args->QueryInterface(IID_PPV_ARGS(&response)));
                int status = 0;
                check(response->get_HttpStatusCode(&status));
                if (!ok || status >= 400) {
                    COREWEBVIEW2_WEB_ERROR_STATUS reason{};
                    if (!ok) check(args->get_WebErrorStatus(&reason));
                    if (GetEnvironmentVariableW(L"FRAME_TRACE_STARTUP", nullptr, 0))
                        std::fprintf(stderr, "FRAME WebView2 navigation error=%d http=%d committed=%d ready=%d\n",
                            static_cast<int>(reason), status, committed, w.ready);
                    // Stopping a provisional request (including window.stop()) can
                    // report CONNECTION_ABORTED before the next NavigationStarting.
                    // ContentLoading clears ready even when an error page commits.
                    const bool cancelled = reason == COREWEBVIEW2_WEB_ERROR_STATUS_OPERATION_CANCELED;
                    if (w.ready && !committed && status < 400 &&
                        (cancelled || reason == COREWEBVIEW2_WEB_ERROR_STATUS_CONNECTION_ABORTED)) {
                        ComText source;
                        check(sender->get_Source(&source.value));
                        loop->send(w.id, FRAME_NAVIGATION_CANCELLED, utf8(source.value).c_str());
                        return;
                    }
                    if (cancelled && status < 400) return;
                    w.ready = false;
                    loop->send(w.id, FRAME_LOAD_FAILED, nullptr,
                        status >= 400 ? std::to_string(status).c_str() : nullptr);
                    return;
                }
                if (!committed) return;
                w.trace("finished");
                ComText source;
                check(sender->get_Source(&source.value));
                w.ready = true;
                loop->send(w.id, FRAME_LOADED, utf8(source.value).c_str());
            });
        }).Get(), &token));
}

void Window::bindBridge() {
    EventRegistrationToken token{};
    const auto weak = weak_from_this();
    check(web->add_WebMessageReceived(Callback<ICoreWebView2WebMessageReceivedEventHandler>(
        [weak](ICoreWebView2*, ICoreWebView2WebMessageReceivedEventArgs* args) -> HRESULT {
            return withWindow(weak, [&](Window& w) {
                if (!w.ready) return;
                ComText source, message;
                if (FAILED(args->TryGetWebMessageAsString(&message.value)) ||
                    !message.value || wcsnlen(message.value, 65537) > 65536) return;
                check(args->get_Source(&source.value));
                if (w.traceStart != Clock::time_point{}) {
                    w.trace("first-message");
                    w.traceStart = {};
                }
                loop->send(w.id, FRAME_MESSAGE, utf8(source.value).c_str(), utf8(message.value).c_str());
            });
        }).Get(), &token));
    check(web->add_NewWindowRequested(Callback<ICoreWebView2NewWindowRequestedEventHandler>(
        [weak](ICoreWebView2*, ICoreWebView2NewWindowRequestedEventArgs* args) -> HRESULT {
            HRESULT hr = args->put_Handled(TRUE);
            if (FAILED(hr)) return hr;
            return withWindow(weak, [&](Window& w) {
                BOOL user = FALSE;
                ComText target;
                if (w.ready && SUCCEEDED(args->get_IsUserInitiated(&user)) && user &&
                    SUCCEEDED(args->get_Uri(&target.value)))
                    loop->send(w.id, FRAME_POPUP, utf8(target.value).c_str());
            });
        }).Get(), &token));
}

const char* terminationReason(ICoreWebView2ProcessFailedEventArgs* args) noexcept {
    // Optional diagnostics must never turn an exit into a WebView operation failure.
    ComPtr<ICoreWebView2ProcessFailedEventArgs2> details;
    COREWEBVIEW2_PROCESS_FAILED_REASON reason{};
    if (FAILED(args->QueryInterface(IID_PPV_ARGS(&details))) ||
        FAILED(details->get_Reason(&reason))) return nullptr;
    switch (reason) {
        case COREWEBVIEW2_PROCESS_FAILED_REASON_CRASHED: return "crashed";
        case COREWEBVIEW2_PROCESS_FAILED_REASON_OUT_OF_MEMORY: return "out-of-memory";
        case COREWEBVIEW2_PROCESS_FAILED_REASON_TERMINATED: return "terminated";
        case COREWEBVIEW2_PROCESS_FAILED_REASON_LAUNCH_FAILED: return "launch-failed";
        default: return nullptr;
    }
}

void Window::bindBrowserPolicy() {
    EventRegistrationToken token{};
    const auto weak = weak_from_this();
    check(web->add_PermissionRequested(Callback<ICoreWebView2PermissionRequestedEventHandler>(
        [](ICoreWebView2*, ICoreWebView2PermissionRequestedEventArgs* args) -> HRESULT {
            return args->put_State(COREWEBVIEW2_PERMISSION_STATE_DENY);
        }).Get(), &token));
    ComPtr<ICoreWebView2_18> secure;
    check(web.As(&secure));
    check(secure->add_DownloadStarting(Callback<ICoreWebView2DownloadStartingEventHandler>(
        [](ICoreWebView2*, ICoreWebView2DownloadStartingEventArgs* args) -> HRESULT {
            return args->put_Cancel(TRUE);
        }).Get(), &token));
    check(secure->add_LaunchingExternalUriScheme(Callback<ICoreWebView2LaunchingExternalUriSchemeEventHandler>(
        [](ICoreWebView2*, ICoreWebView2LaunchingExternalUriSchemeEventArgs* args) -> HRESULT {
            return args->put_Cancel(TRUE);
        }).Get(), &token));
    check(web->add_ProcessFailed(Callback<ICoreWebView2ProcessFailedEventHandler>(
        [weak](ICoreWebView2*, ICoreWebView2ProcessFailedEventArgs* args) -> HRESULT {
            return withWindow(weak, [&](Window& w) {
                COREWEBVIEW2_PROCESS_FAILED_KIND kind{};
                check(args->get_ProcessFailedKind(&kind));
                if (kind == COREWEBVIEW2_PROCESS_FAILED_KIND_BROWSER_PROCESS_EXITED ||
                    kind == COREWEBVIEW2_PROCESS_FAILED_KIND_RENDER_PROCESS_EXITED) {
                    w.ready = w.committed = false;
                    loop->send(w.id, FRAME_RENDERER_EXITED, nullptr, terminationReason(args));
                }
            });
        }).Get(), &token));
}

void Window::bind() {
    configureWebView();
    if (flyout || developerTools) bindWindowKeys();
    bindNavigation();
    bindBridge();
    bindBrowserPolicy();
    trace("navigate");
    check(web->Navigate(source.c_str()));
}

void Window::attach(ICoreWebView2Environment* environment) {
    if (attaching || closed || panel) return;
    trace("environment-ready");
    attaching = true;
    auto completed = Callback<ICoreWebView2CreateCoreWebView2ControllerCompletedHandler>(
        [weak = weak_from_this()](HRESULT hr, ICoreWebView2Controller* controller) -> HRESULT {
            const auto w = weak.lock();
            if (!w || w->closed || !loop || loop->stopping) {
                if (controller) controller->Close();
                return S_OK;
            }
            return withWindow(weak, [&](Window& window) {
                check(hr);
                if (!controller) throw E_FAIL;
                window.trace("controller-ready");
                window.controller = controller;
                check(controller->get_CoreWebView2(&window.web));
                window.layout();
                check(controller->put_ZoomFactor(window.zoom / 100.0));
                check(controller->put_IsVisible(window.visible));
                if (!window.visible) window.memoryTarget();
                window.bind();
                if (window.visible && GetForegroundWindow() == window.handle)
                    controller->MoveFocus(COREWEBVIEW2_MOVE_FOCUS_REASON_PROGRAMMATIC);
                if (!window.visible && window.suspendRequested) window.requestSuspend();
            });
        });
    if (ephemeral) {
        ComPtr<ICoreWebView2Environment10> factory;
        check(environment->QueryInterface(IID_PPV_ARGS(&factory)));
        ComPtr<ICoreWebView2ControllerOptions> settings;
        check(factory->CreateCoreWebView2ControllerOptions(&settings));
        check(settings->put_IsInPrivateModeEnabled(TRUE));
        if (!owner) {
            check(factory->CreateCoreWebView2ControllerWithOptions(handle, settings.Get(), completed.Get()));
            return;
        }
        // The overlay owns only its DWM visual. Never touch the parent's graphics device.
        auto composed = Callback<ICoreWebView2CreateCoreWebView2CompositionControllerCompletedHandler>(
            [weak = weak_from_this(), completed](HRESULT hr, ICoreWebView2CompositionController* view) -> HRESULT {
                ComPtr<ICoreWebView2Controller> base;
                if (FAILED(hr) || !view) return completed->Invoke(FAILED(hr) ? hr : E_FAIL, nullptr);
                if (FAILED(hr = view->QueryInterface(IID_PPV_ARGS(&base)))) return completed->Invoke(hr, nullptr);
                auto w = weak.lock();
                if (!w || w->closed || !loop || loop->stopping) return base->Close();
                return withWindow(weak, [&](Window& window) {
                    window.input = view;
                    check(DCompositionCreateDevice(nullptr, IID_PPV_ARGS(&window.composition)));
                    check(window.composition->CreateTargetForHwnd(window.handle, TRUE, &window.target));
                    check(window.composition->CreateVisual(&window.visual));
                    check(window.target->SetRoot(window.visual.Get()));
                    check(view->put_RootVisualTarget(window.visual.Get()));
                    ComPtr<ICoreWebView2Controller2> background;
                    check(base.As(&background));
                    check(background->put_DefaultBackgroundColor(COREWEBVIEW2_COLOR{0, 0, 0, 0}));
                    check(window.composition->Commit());
                    check(completed->Invoke(S_OK, base.Get()));
                });
            });
        check(factory->CreateCoreWebView2CompositionControllerWithOptions(handle, settings.Get(), composed.Get()));
    } else {
        check(environment->CreateCoreWebView2Controller(handle, completed.Get()));
    }
}

// Create the browser lazily. The panel and an idle message loop don't start
// Edge processes. Simultaneous first opens join the same environment creation.
void Loop::browser(const std::shared_ptr<Window>& window) {
    if (environment) return window->attach(environment.Get());
    if (loading) return;
    ComText local;
    check(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &local.value));
    const auto profile = std::wstring(local.value) + L"\\" + name + L"\\WebView2";
    // Some runtimes do not complete the environment callback when a file
    // occupies the profile directory. Fail this window before starting COM work.
    // A configured WebView2 override takes precedence over our default path.
    if (!GetEnvironmentVariableW(L"WEBVIEW2_USER_DATA_FOLDER", nullptr, 0)) {
        const auto attributes = GetFileAttributesW(profile.c_str());
        if (attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY))
            throw HRESULT_FROM_WIN32(ERROR_FILE_EXISTS);
    }
    // Advertise the actual target SDK compatibility version to the runtime.
    auto options = Microsoft::WRL::Make<CoreWebView2EnvironmentOptions>();
    if (!options) throw E_OUTOFMEMORY;
    loading = true;
    window->trace("environment-start");
    const auto result = CreateCoreWebView2EnvironmentWithOptions(nullptr, profile.c_str(), options.Get(),
        Callback<ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler>(
        [weak = std::weak_ptr<Loop>(loop)](HRESULT hr, ICoreWebView2Environment* env) -> HRESULT {
            auto owner = weak.lock();
            if (!owner || owner->stopping) return S_OK;
            owner->loading = false;
            try {
                std::vector<std::shared_ptr<Window>> pending;
                for (auto& [id, w] : owner->windows)
                    if (!w->panel && !w->closed) pending.push_back(w);
                if (const auto* error = environmentFailure(hr, env)) {
                    for (auto& w : pending) fail(w->id, error);
                    return S_OK;
                }
                owner->environment = env;
                for (auto& w : pending) {
                    if (owner->stopping) break;
                    try { w->attach(env); }
                    catch (...) { fail(w->id, "Unable to create a WebView2 controller."); }
                }
                return S_OK;
            } catch (...) { fail(0, "Unable to attach the Windows WebView."); return E_FAIL; }
        }).Get());
    if (FAILED(result)) {
        loading = false;
        fail(window->id, environmentFailure(result, nullptr));
    }
}

LRESULT CALLBACK procedure(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) noexcept {
    if (msg == WM_NCCREATE) {
        auto* win = static_cast<Window*>(reinterpret_cast<CREATESTRUCTW*>(lp)->lpCreateParams);
        if (win) {
            win->handle = hwnd;
            SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(win));
        }
    }
    auto* ptr = reinterpret_cast<Window*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    if (!ptr) {
        if (msg == Dispatch && hwnd == dispatcher.load() && loop && !loop->stopping) {
            loop->send(0, FRAME_DISPATCH);
            return 0;
        }
        return DefWindowProcW(hwnd, msg, wp, lp);
    }
    auto w = ptr->weak_from_this().lock();
    if (!w) return DefWindowProcW(hwnd, msg, wp, lp);
    if (w->owner) {
        if (msg == WM_MOUSEACTIVATE) return MA_NOACTIVATE;
        if (msg == WM_ERASEBKGND) return 1;
        if (msg == WM_TIMER && wp == 2) {
            // Follow the owner's client origin, including borderless fullscreen.
            POINT origin{};
            RECT rect{};
            if (!IsWindow(w->owner)) { DestroyWindow(hwnd); return 0; }
            if (ClientToScreen(w->owner, &origin) && GetWindowRect(hwnd, &rect)) {
                const auto dpi = GetDpiForWindow(w->owner);
                const int x = origin.x + MulDiv(w->anchor.left, dpi, 96);
                const int y = origin.y + MulDiv(w->anchor.top, dpi, 96);
                if (rect.left != x || rect.top != y)
                    SetWindowPos(hwnd, nullptr, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
            }
            return 0;
        }
        if (w->input && ((msg >= WM_MOUSEFIRST && msg <= WM_MOUSELAST) || msg == WM_MOUSELEAVE)) {
            POINT p{GET_X_LPARAM(lp), GET_Y_LPARAM(lp)};
            DWORD data = 0;
            if (msg == WM_MOUSEWHEEL || msg == WM_MOUSEHWHEEL) {
                ScreenToClient(hwnd, &p);
                data = static_cast<DWORD>(GET_WHEEL_DELTA_WPARAM(wp));
            }
            if (msg >= WM_XBUTTONDOWN && msg <= WM_XBUTTONDBLCLK) data = GET_XBUTTON_WPARAM(wp);
            if (msg == WM_MOUSEMOVE) {
                TRACKMOUSEEVENT leave{sizeof(leave), TME_LEAVE, hwnd, 0};
                TrackMouseEvent(&leave);
            }
            if (msg == WM_LBUTTONDOWN) SetCapture(hwnd);
            if (msg == WM_LBUTTONUP && GetCapture() == hwnd) ReleaseCapture();
            w->input->SendMouseInput(static_cast<COREWEBVIEW2_MOUSE_EVENT_KIND>(msg),
                static_cast<COREWEBVIEW2_MOUSE_EVENT_VIRTUAL_KEYS>(LOWORD(wp)), data, p);
            return 0;
        }
    }
    switch (msg) {
    case WM_ACTIVATE:
        if (w->flyout) {
            KillTimer(hwnd, DismissFlyout);
            if (LOWORD(wp) == WA_INACTIVE && w->visible && !loop->dialog) {
                // Explorer takes focus on mouse down. Let the tray's select
                // callback toggle this instance before the fallback dismissal.
                POINT p{};
                const bool icon = GetCursorPos(&p) && PtInRect(&w->anchor, p);
                SetTimer(hwnd, DismissFlyout, icon ? GetDoubleClickTime() : 1, nullptr);
            }
        }
        break;
    case WM_TIMER:
        if (w->flyout && wp == DismissFlyout) {
            KillTimer(hwnd, DismissFlyout);
            if (w->visible && GetActiveWindow() != hwnd && !loop->dialog)
                PostMessageW(hwnd, WM_CLOSE, 0, 0);
            return 0;
        }
        break;
    case WM_KEYDOWN:
        if (w->flyout && wp == VK_ESCAPE) { PostMessageW(hwnd, WM_CLOSE, 0, 0); return 0; }
        break;
    case WM_CLOSE:
        if (!w->closed && loop->send(w->id, FRAME_CLOSE_REQUEST) && !w->closed) DestroyWindow(hwnd);
        return 0;
    case WM_DESTROY:
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
        w->closed = true;
        w->handle = nullptr;
        if (loop->dialog && loop->dialogOwner == w->id)
            loop->dialog->Close(HRESULT_FROM_WIN32(ERROR_CANCELLED));
        if (w->input) w->input->put_RootVisualTarget(nullptr);
        w->input.Reset();
        if (w->controller) w->controller->Close();
        w->web.Reset();
        w->controller.Reset();
        loop->windows.erase(w->id);
        loop->send(w->id, FRAME_CLOSED);
        return 0;
    case WM_COMMAND:
        if (w->panel && LOWORD(wp) == PanelButton && HIWORD(wp) == BN_CLICKED)
            loop->send(w->id, FRAME_PANEL_ACTION);
        return 0;
    case WM_SETFOCUS:
        if (w->controller) w->controller->MoveFocus(COREWEBVIEW2_MOVE_FOCUS_REASON_PROGRAMMATIC);
        if (w->button) SetFocus(w->button);
        return 0;
    case WM_WINDOWPOSCHANGED:
        // Let DefWindowProc generate WM_SIZE and WM_MOVE.
        w->visibility();
        break;
    case WM_SIZE:
        w->layout();
        w->visibility();
        return 0;
    case WM_MOVE:
        if (w->controller) w->controller->NotifyParentWindowPositionChanged();
        return 0;
    case WM_DPICHANGED: {
        const RECT* r = reinterpret_cast<const RECT*>(lp);
        SetWindowPos(hwnd, nullptr, r->left, r->top, r->right-r->left, r->bottom-r->top,
            SWP_NOZORDER | SWP_NOACTIVATE);
        return 0;
    }
    case WM_GETMINMAXINFO: {
        if (!w->fullscreen && !w->flyout) {
            auto* limits = reinterpret_cast<MINMAXINFO*>(lp);
            const UINT dpi = GetDpiForWindow(hwnd);
            limits->ptMinTrackSize.x = MulDiv(w->minWidth, dpi, 96);
            limits->ptMinTrackSize.y = MulDiv(w->minHeight, dpi, 96);
        }
        return 0;
    }
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

void sizeWindow(Window& w, int width, int height, bool center) {
    const auto dpi = GetDpiForWindow(w.handle);
    const int cx = MulDiv(std::max(width, w.minWidth), dpi, 96);
    const int cy = MulDiv(std::max(height, w.minHeight), dpi, 96);
    if (cx <= 0 || cy <= 0) throw E_INVALIDARG;
    if (w.owner) {
        POINT origin{};
        if (!ClientToScreen(w.owner, &origin) || !SetWindowPos(w.handle, nullptr,
            origin.x + MulDiv(w.anchor.left, dpi, 96), origin.y + MulDiv(w.anchor.top, dpi, 96),
            cx, cy, SWP_NOZORDER | SWP_NOACTIVATE)) throw E_FAIL;
        return;
    }
    MONITORINFO mi{sizeof(MONITORINFO)};
    RECT rect{};
    if (!GetMonitorInfoW(MonitorFromWindow(w.handle, MONITOR_DEFAULTTONEAREST), &mi) ||
        !GetWindowRect(w.handle, &rect)) throw E_FAIL;
    const RECT& work = mi.rcWork;
    if (w.flyout) {
        RECT icon = w.anchor;
        SIZE size{std::min<LONG>(cx, work.right-work.left), std::min<LONG>(cy, work.bottom-work.top)};
        POINT point{icon.right, icon.top};
        RECT popup{};
        if (!CalculatePopupWindowPosition(&point, &size, TPM_RIGHTALIGN | TPM_BOTTOMALIGN | TPM_WORKAREA,
                                          &icon, &popup)) throw E_FAIL;
        const LONG x = std::clamp(popup.left, work.left, work.right-size.cx);
        const LONG y = std::clamp(popup.top, work.top, work.bottom-size.cy);
        if (!SetWindowPos(w.handle, nullptr, x, y, size.cx, size.cy, SWP_NOZORDER | SWP_NOACTIVATE))
            throw E_FAIL;
        return;
    }
    const int x = center ? work.left + (work.right - work.left - cx) / 2 : rect.left;
    const int y = center ? work.top + (work.bottom - work.top - cy) / 2 : rect.top;
    const int left = std::max<LONG>(work.left, std::min<LONG>(x, work.right - cx));
    const int top = std::max<LONG>(work.top, std::min<LONG>(y, work.bottom - cy));
    if (!SetWindowPos(w.handle, nullptr, left, top, cx, cy, SWP_NOZORDER | SWP_NOACTIVATE)) throw E_FAIL;
}

void panelControls(Window& w, const char* text, const char* action) {
    auto instance = GetModuleHandleW(nullptr);
    w.label = CreateWindowExW(0, L"STATIC", wide(text).c_str(),
        WS_CHILD | WS_VISIBLE | SS_LEFT | SS_NOPREFIX, 0, 0, 1, 1, w.handle, nullptr, instance, nullptr);
    w.button = CreateWindowExW(0, L"BUTTON", wide(action).c_str(),
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | BS_DEFPUSHBUTTON, 0, 0, 1, 1, w.handle,
        reinterpret_cast<HMENU>(static_cast<INT_PTR>(PanelButton)), instance, nullptr);
    if (!w.label || !w.button) throw E_FAIL;
    NONCLIENTMETRICSW metrics{sizeof(NONCLIENTMETRICSW)};
    if (SystemParametersInfoForDpi(SPI_GETNONCLIENTMETRICS, sizeof(metrics), &metrics, 0, GetDpiForWindow(w.handle))) {
        w.font = CreateFontIndirectW(&metrics.lfMessageFont);
        SendMessageW(w.label, WM_SETFONT, reinterpret_cast<WPARAM>(w.font), TRUE);
        SendMessageW(w.button, WM_SETFONT, reinterpret_cast<WPARAM>(w.font), TRUE);
    }
    w.layout();
}

int openWindow(uint64_t id, const frame_options& o, bool developerTools,
               const char* text = nullptr, const char* action = nullptr, HWND owner = nullptr) {
    if (!loop || loop->stopping || !id || loop->windows.contains(id)) return 0;
    auto w = std::make_shared<Window>(id);
    w->owner = owner;
    w->source = wide(o.source);
    w->userAgent = wide(o.user_agent);
    w->minWidth = o.min_width;
    w->minHeight = o.min_height;
    w->panel = action != nullptr;
    w->flyout = o.flyout != 0;
    w->ephemeral = o.ephemeral != 0;
    w->developerTools = developerTools;
    w->anchor = {o.x, o.y, o.anchor_right, o.anchor_bottom};
    const auto title = wide(o.title);
    loop->windows.emplace(id, w);
    try {
        const DWORD style = o.borderless ? WS_POPUP : WS_OVERLAPPEDWINDOW;
        const DWORD extended = owner ? WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_NOREDIRECTIONBITMAP :
            w->flyout ? WS_EX_TOOLWINDOW | WS_EX_TOPMOST : 0;
        auto hwnd = CreateWindowExW(extended, WindowClass, title.c_str(), style | WS_CLIPCHILDREN,
            o.positioned ? o.x : CW_USEDEFAULT, o.positioned ? o.y : CW_USEDEFAULT,
            w->flyout ? 1 : o.width, w->flyout ? 1 : o.height, owner, nullptr, GetModuleHandleW(nullptr), w.get());
        if (!hwnd) throw E_FAIL;
        w->trace("created");
        sizeWindow(*w, o.width, o.height, !o.positioned);
        if (o.icon && *o.icon) {
            w->icon = static_cast<HICON>(LoadImageW(nullptr, wide(o.icon).c_str(), IMAGE_ICON, 0, 0,
                LR_LOADFROMFILE | LR_DEFAULTSIZE));
            if (w->icon) {
                SendMessageW(hwnd, WM_SETICON, ICON_BIG, reinterpret_cast<LPARAM>(w->icon));
                SendMessageW(hwnd, WM_SETICON, ICON_SMALL, reinterpret_cast<LPARAM>(w->icon));
            }
        }
        if (w->panel) panelControls(*w, text, action);
        else {
            // Keep the HWND alive until the managed failure handler chooses
            // Retry or Close, even if creation failed before the COM callback.
            try { loop->browser(w); }
            catch (...) { fail(id, "Could not initialize the WebView2 runtime or profile."); }
        }
        if (owner && !SetTimer(hwnd, 2, 16, nullptr)) throw E_FAIL;
        ShowWindow(hwnd, owner ? SW_SHOWNOACTIVATE : SW_SHOW);
        if (w->flyout) SetForegroundWindow(hwnd);
        w->visibility();
        w->trace("mapped");
        return 1;
    } catch (...) {
        if (w->handle) DestroyWindow(w->handle);
        loop->windows.erase(id);
        return 0;
    }
}

struct Apartment {
    HRESULT hr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    DPI_AWARENESS_CONTEXT previous = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    ~Apartment() {
        if (previous) SetThreadDpiAwarenessContext(previous);
        if (SUCCEEDED(hr)) CoUninitialize();
    }
};

} // namespace

int frame_run(void* context, frame_callback callback, const char* app_name, int notifications) {
    if (!callback || loop) return 0;
    Apartment apartment;
    if (FAILED(apartment.hr)) return 0;
    WNDCLASSW wc{};
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpfnWndProc = procedure;
    wc.lpszClassName = WindowClass;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.hIcon = LoadIconW(nullptr, IDI_APPLICATION);
    wc.hbrBackground = GetSysColorBrush(COLOR_WINDOW);
    if (!RegisterClassW(&wc)) return 0;
    int ok = 0;
    try {
        loop = std::make_shared<Loop>();
        loop->context = context;
        loop->callback = callback;
        loop->notifications = notifications != 0;
        loop->name = wide(app_name);
        if (loop->name.empty() || loop->name.find_first_of(L"\\/:*?\"<>|") != std::wstring::npos ||
            loop->name.back() == L'.' || loop->name.back() == L' ') throw E_INVALIDARG;
        HWND wake = CreateWindowExW(0, WindowClass, L"", 0, 0, 0, 0, 0, HWND_MESSAGE,
            nullptr, wc.hInstance, nullptr);
        if (!wake) throw E_FAIL;
        dispatcher.store(wake);
        loop->send(0, FRAME_STARTED);
        ok = 1;
        while (!loop->stopping) {
            MSG msg{};
            const auto result = GetMessageW(&msg, nullptr, 0, 0);
            if (result <= 0) { ok = result == 0; break; }
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    } catch (...) { ok = 0; }
    const auto wake = dispatcher.exchange(nullptr);
    if (loop) {
        loop->stopping = true;
        if (loop->iconAdded) Shell_NotifyIconW(NIM_DELETE, &loop->notification);
        while (!loop->windows.empty()) {
            auto w = loop->windows.begin()->second;
            if (!w->handle || !DestroyWindow(w->handle)) {
                loop->windows.erase(w->id);
                ok = 0;
            }
        }
        loop->environment.Reset();
    }
    if (wake) DestroyWindow(wake);
    UnregisterClassW(WindowClass, wc.hInstance);
    loop.reset();
    return ok;
}

int frame_wake() {
    const auto target = dispatcher.load();
    return target && PostMessageW(target, Dispatch, 0, 0);
}

void frame_stop() {
    if (!loop || loop->stopping) return;
    loop->stopping = true;
    if (loop->dialog) loop->dialog->Close(HRESULT_FROM_WIN32(ERROR_CANCELLED));
    frame_wake();
}

int frame_open_overlay(uint64_t id, const frame_options* options, intptr_t owner) {
    auto parent = reinterpret_cast<HWND>(owner);
    DWORD pid = 0;
    if (!parent || !GetWindowThreadProcessId(parent, &pid) || pid != GetCurrentProcessId()) return 0;
    try { return options && options->source && openWindow(id, *options, false, nullptr, nullptr, parent); }
    catch (...) { return 0; }
}

int frame_open(uint64_t id, const frame_options* options) {
    try { return options && options->source && openWindow(id, *options, false); }
    catch (...) { return 0; }
}

int frame_open_inspectable(uint64_t id, const frame_options* options) {
    try { return options && options->source && openWindow(id, *options, true); }
    catch (...) { return 0; }
}

int frame_panel(uint64_t id, const char* title, const char* text, const char* action) {
    try {
        frame_options o{};
        o.title = title;
        o.width = 380;
        o.height = 220;
        o.min_width = 260;
        o.min_height = 180;
        return action && openWindow(id, o, false, text, action);
    } catch (...) { return 0; }
}

int frame_command_window(uint64_t id, int command, int a, int b, const char* data) {
    try {
        if (!loop) return 0;
        auto entry = loop->windows.find(id);
        if (entry == loop->windows.end()) return 0;
        auto w = entry->second;
        const HWND hwnd = w->handle;
        if (!hwnd || w->closed) return 0;
        switch (command) {
        case FRAME_SHOW:
        case FRAME_FOCUS:
            ShowWindow(hwnd, w->owner ? SW_SHOWNOACTIVATE : IsIconic(hwnd) ? SW_RESTORE : SW_SHOW);
            w->visibility();
            if (command == FRAME_FOCUS && !w->closed) {
                SetForegroundWindow(hwnd);
                SetFocus(hwnd);
            }
            break;
        case FRAME_HIDE:
            if (w->flyout) KillTimer(hwnd, DismissFlyout);
            ShowWindow(hwnd, SW_HIDE);
            w->visibility();
            break;
        case FRAME_MINIMIZE:
            ShowWindow(hwnd, SW_MINIMIZE);
            w->visibility();
            break;
        case FRAME_RESIZE:
            sizeWindow(*w, a, b, false);
            break;
        case FRAME_CLOSE:
            return DestroyWindow(hwnd) != FALSE;
        case FRAME_SEND:
            return w->web && w->ready && SUCCEEDED(w->web->PostWebMessageAsString(wide(data).c_str()));
        case FRAME_ZOOM:
            w->zoom = a;
            if (w->controller) check(w->controller->put_ZoomFactor(a / 100.0));
            break;
        case FRAME_FULLSCREEN:
            w->full(a != 0);
            break;
        case FRAME_SUSPEND:
            if (!w->visible) w->requestSuspend();
            break;
        case FRAME_RESUME: {
            w->suspendRequested = false;
            ComPtr<ICoreWebView2_3> active;
            if (w->web && SUCCEEDED(w->web.As(&active))) active->Resume();
            break;
        }
        default: return 0;
        }
        return 1;
    } catch (...) { return 0; }
}

enum class PickMode { File, Folder, Save };

static char* choosePath(uint64_t id, PickMode mode, const char* suggestedName) {
    try {
        if (!loop || loop->stopping || loop->dialog) return nullptr;
        auto pos = loop->windows.find(id);
        if (pos == loop->windows.end()) return nullptr;
        auto w = pos->second;
        ComPtr<IFileDialog> picker;
        const auto& clsid = mode == PickMode::Save ? CLSID_FileSaveDialog : CLSID_FileOpenDialog;
        check(CoCreateInstance(clsid, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&picker)));
        FILEOPENDIALOGOPTIONS options{};
        check(picker->GetOptions(&options));
        options |= FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_NOCHANGEDIR | FOS_DONTADDTORECENT;
        if (mode == PickMode::Save) {
            options |= FOS_OVERWRITEPROMPT | FOS_NOTESTFILECREATE;
            if (suggestedName) check(picker->SetFileName(wide(suggestedName).c_str()));
        } else options |= mode == PickMode::Folder ? FOS_PICKFOLDERS : FOS_FILEMUSTEXIST;
        check(picker->SetOptions(options));
        if (w->closed || loop->stopping) return nullptr;
        loop->dialog = picker;
        loop->dialogOwner = id;
        const HRESULT hr = picker->Show(w->handle);
        loop->dialogOwner = 0;
        loop->dialog.Reset();
        if (FAILED(hr) || w->closed || loop->stopping) return nullptr;
        ComPtr<IShellItem> item;
        check(picker->GetResult(&item));
        ComText file;
        check(item->GetDisplayName(SIGDN_FILESYSPATH, &file.value));
        return _strdup(utf8(file.value).c_str());
    } catch (...) { return nullptr; }
}

char* frame_choose(uint64_t id, int folder) {
    return choosePath(id, folder ? PickMode::Folder : PickMode::File, nullptr);
}

char* frame_save_file(uint64_t id, const char* suggestedName) {
    return choosePath(id, PickMode::Save, suggestedName);
}

void frame_free(char* value) { std::free(value); }

int frame_notify(const char* title, const char* message) {
    try {
        if (!loop || !loop->notifications || loop->stopping) return 0;
        auto& info = loop->notification;
        if (!loop->iconAdded) {
            info.hWnd = dispatcher.load();
            info.uID = 1;
            info.uFlags = NIF_ICON | NIF_TIP;
            info.hIcon = LoadIconW(nullptr, IDI_APPLICATION);
            wcsncpy_s(info.szTip, loop->name.c_str(), _TRUNCATE);
            if (!Shell_NotifyIconW(NIM_ADD, &info)) return 0;
            loop->iconAdded = true;
        }
        info.uFlags = NIF_INFO;
        info.dwInfoFlags = NIIF_INFO;
        wcsncpy_s(info.szInfoTitle, wide(title).c_str(), _TRUNCATE);
        wcsncpy_s(info.szInfo, wide(message).c_str(), _TRUNCATE);
        return Shell_NotifyIconW(NIM_MODIFY, &info) != FALSE;
    } catch (...) { return 0; }
}
