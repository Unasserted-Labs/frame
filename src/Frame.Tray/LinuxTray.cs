using System.Runtime.InteropServices;

namespace Frame;

// A legacy XEmbed tray may be available on X11 or XWayland. GTK initialization alone
// does not imply that a panel exists. Track the actual embed state instead.
internal sealed class LinuxTray(string title, TrayMenuItem[] items, string iconName) : ThreadTray(title, items)
{
    const string Gtk = "libgtk-3.so.0";
    const string GObject = "libgobject-2.0.so.0";
    delegate void Handler(nint sender, nint data);
    delegate void NotifyHandler(nint sender, nint property, nint data);
    delegate void Popup(nint sender, uint button, uint time, nint data);

    [DllImport(Gtk)] static extern int gtk_init_check(nint argc, nint argv);
    [DllImport(Gtk)] static extern nint gtk_status_icon_new_from_icon_name(string name);
    [DllImport(Gtk)] static extern void gtk_status_icon_set_tooltip_text(nint icon, string text);
    [DllImport(Gtk)] static extern int gtk_status_icon_is_embedded(nint icon);
    [DllImport(Gtk)] static extern void gtk_status_icon_set_visible(nint icon, int visible);
    [DllImport("libglib-2.0.so.0")] static extern int g_main_context_iteration(nint context, int mayBlock);
    [DllImport("libglib-2.0.so.0")] static extern void g_main_context_wakeup(nint context);
    [DllImport(Gtk)] static extern nint gtk_menu_new();
    [DllImport(Gtk)] static extern nint gtk_menu_item_new_with_label(string label);
    [DllImport(Gtk)] static extern void gtk_menu_shell_append(nint menu, nint item);
    [DllImport(Gtk)] static extern void gtk_widget_show_all(nint widget);
    [DllImport(Gtk)] static extern void gtk_widget_destroy(nint widget);
    [DllImport(Gtk)] static extern void gtk_menu_popup_at_pointer(nint menu, nint eventPointer);
    [DllImport(GObject)] static extern nint g_object_ref_sink(nint obj);
    [DllImport(GObject)] static extern void g_object_unref(nint obj);
    [DllImport(GObject)] static extern ulong g_signal_connect_data(nint obj, string name, nint callback, nint data, nint destroy, int flags);

    static int active;
    private volatile bool running;

    protected override void Pump(Action ready)
    {
        if (Interlocked.Exchange(ref active, 1) != 0)
            throw new InvalidOperationException("A GTK tray is already running.");
        nint icon = 0, menu = 0;
        List<Delegate> callbacks = [];
        void Connect<T>(nint obj, string signal, T handler) where T : Delegate
        {
            callbacks.Add(handler);
            if (g_signal_connect_data(obj, signal, Marshal.GetFunctionPointerForDelegate<T>(handler), 0, 0, 0) == 0)
                throw new InvalidOperationException("Cannot connect GTK signal.");
        }

        try
        {
            if (gtk_init_check(0, 0) == 0)
                throw new PlatformNotSupportedException("GTK cannot open a display.");
            icon = gtk_status_icon_new_from_icon_name(iconName);
            menu = g_object_ref_sink(gtk_menu_new());
            gtk_status_icon_set_tooltip_text(icon, Title);
            Connect(icon, "activate", (Handler)((_, _) => Invoke(0, primary: true)));
            Connect(icon, "notify::embedded", (NotifyHandler)((_, _, _) => Visible = gtk_status_icon_is_embedded(icon) != 0));
            for (int i = 0; i < Items.Length; i++)
            {
                int index = i;
                var item = gtk_menu_item_new_with_label(Items[index].Label);
                Connect(item, "activate", (Handler)((_, _) => Invoke(index)));
                gtk_menu_shell_append(menu, item);
            }
            gtk_widget_show_all(menu);
            Connect(icon, "popup-menu", (Popup)((_, _, _, _) => gtk_menu_popup_at_pointer(menu, 0)));
            Visible = gtk_status_icon_is_embedded(icon) != 0;
            running = true;
            ready();
            // Wake the default GTK context directly. A queued idle can starve
            // behind regular events or quit a later tray if startup timed out.
            while (!Disposed) g_main_context_iteration(0, 1);
        }
        finally
        {
            running = false;
            if (icon != 0)
            {
                gtk_status_icon_set_visible(icon, 0);
                g_object_unref(icon);
            }
            if (menu != 0)
            {
                gtk_widget_destroy(menu);
                g_object_unref(menu);
            }
            GC.KeepAlive(callbacks);
            Volatile.Write(ref active, 0);
        }
    }

    protected override void RequestStop()
    {
        if (running) g_main_context_wakeup(0);
    }

    private protected override bool Notify(string message) =>
        RunUtility("/usr/bin/notify-send", "--", Title, message);
}
