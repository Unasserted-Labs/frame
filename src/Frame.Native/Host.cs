using System.Runtime.InteropServices;

namespace Frame;

// Keep layout and ordinals in sync with native/frame.h. Strings from callbacks are
// borrowed until the callback returns. Only the picker transfers ownership.
internal enum HostEvent
{
    Started = 1, Dispatch, Navigating, Loading, Loaded, Popup, Message, Closed,
    Failed, CloseRequest, Hidden, Shown, PanelAction, CheckDocument, LoadFailed, RendererExited, Quit,
    NavigationCancelled
}

internal enum Command
{
    Show = 1, Hide, Minimize, Focus, Resize, Close, Send, Zoom, FullScreen, Suspend, Resume
}

[StructLayout(LayoutKind.Sequential)]
internal struct HostOptions
{
    public nint Title, Source, Icon, UserAgent;
    public int Width, Height, MinWidth, MinHeight, X, Y, Positioned, Borderless;
    public int Flyout, AnchorRight, AnchorBottom, Ephemeral;
}

internal static partial class Host
{
    private const string Dll = "frame_host";

    [LibraryImport(Dll, EntryPoint = "frame_run", StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial int Run(nint context,
        delegate* unmanaged[Cdecl]<nint, ulong, HostEvent, nint, nint, int> callback, string name, int notifications);

    [LibraryImport(Dll, EntryPoint = "frame_wake")]
    internal static partial int Wake();

    [LibraryImport(Dll, EntryPoint = "frame_stop")]
    internal static partial void Stop();

    [LibraryImport(Dll, EntryPoint = "frame_open")]
    internal static partial int Open(ulong id, in HostOptions options);

    [LibraryImport(Dll, EntryPoint = "frame_open_inspectable")]
    internal static partial int OpenInspectable(ulong id, in HostOptions options);

    [LibraryImport(Dll, EntryPoint = "frame_open_overlay")]
    internal static partial int OpenOverlay(ulong id, in HostOptions options, nint owner);

    [LibraryImport(Dll, EntryPoint = "frame_command_window", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int Execute(ulong id, Command command, int a, int b, string? data);

    [LibraryImport(Dll, EntryPoint = "frame_choose")]
    internal static partial nint Choose(ulong id, int folder);

    [LibraryImport(Dll, EntryPoint = "frame_save_file", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint ChooseSaveFile(ulong id, string? suggestedName);

    [LibraryImport(Dll, EntryPoint = "frame_free")]
    internal static partial void Free(nint text);

    // Only AppKit requires a bundle identity before a request can be submitted.
    [LibraryImport(Dll, EntryPoint = "frame_can_notify")]
    internal static partial int MacCanNotify();

    [LibraryImport(Dll, EntryPoint = "frame_notify", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int Notify(string title, string message);

    [LibraryImport(Dll, EntryPoint = "frame_panel", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int Panel(ulong id, string title, string text, string action);
}
