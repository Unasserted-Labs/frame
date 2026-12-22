"""Own the tray on an isolated Xvfb screen and drive the real GtkStatusIcon."""
import time
from Xlib import X, Xatom, display, protocol
from Xlib.ext import xtest


class TrayDriver:
    def __init__(self):
        self.display = d = display.Display()
        self.screen = d.screen()
        self.root = self.screen.root
        self.icon = None
        name = d.intern_atom('_NET_SYSTEM_TRAY_S0')
        if d.get_selection_owner(name) != X.NONE:
            raise RuntimeError('Tray test requires an isolated X screen')
        self.window = self.root.create_window(
            2, 2, 32, 32, 0, X.CopyFromParent, override_redirect=True,
            event_mask=X.StructureNotifyMask | X.SubstructureNotifyMask)
        self.window.change_property(d.intern_atom('_NET_SYSTEM_TRAY_ORIENTATION'), Xatom.CARDINAL, 32, [0])
        self.window.set_selection_owner(name, X.CurrentTime)
        self.window.map()
        self.root.send_event(protocol.event.ClientMessage(
            window=self.root, client_type=d.intern_atom('MANAGER'),
            data=(32, [X.CurrentTime, name, self.window.id, 0, 0])), event_mask=X.StructureNotifyMask)
        d.sync()

    def wait_for_icon(self, timeout=10):
        if self.icon:
            return
        d = self.display
        end = time.monotonic() + timeout
        dock = d.intern_atom('_NET_SYSTEM_TRAY_OPCODE')
        while time.monotonic() < end:
            while d.pending_events():
                event = d.next_event()
                if event.type == X.ClientMessage and event.client_type == dock and event.data[1][1] == 0:
                    self.icon = d.create_resource_object('window', event.data[1][2])
                    self.icon.reparent(self.window, 0, 0)
                    self.icon.configure(width=32, height=32)
                    self.icon.send_event(protocol.event.ClientMessage(
                        window=self.icon, client_type=d.intern_atom('_XEMBED'),
                        data=(32, [X.CurrentTime, 0, 0, self.window.id, 0])))
                    self.icon.map()
                    d.sync()
                    time.sleep(.12)
                    return
            time.sleep(.03)
        raise TimeoutError('No tray icon registered')

    def _click(self, x, y, button=1):
        d = self.display
        xtest.fake_input(d, X.MotionNotify, x=x, y=y)
        d.sync()
        time.sleep(.06)
        xtest.fake_input(d, X.ButtonPress, button)
        xtest.fake_input(d, X.ButtonRelease, button)
        d.sync()

    def open(self):
        self.wait_for_icon()
        self.window.raise_window()
        self._click(13, 13)

    def _menu(self, item):
        self.wait_for_icon()
        self.window.raise_window()
        self._click(13, 13, 3)
        end = time.monotonic() + 3
        while time.monotonic() < end:
            for win in reversed(self.root.query_tree().children):
                if not win.get_attributes().override_redirect or win.get_attributes().map_state != X.IsViewable:
                    continue
                rect = win.get_geometry()
                if rect.width > 80 and 40 < rect.height < 260 and rect.x < 60 and rect.y < 60:
                    self._click(rect.x + rect.width // 2, rect.y + (2 * item + 1) * rect.height // 6)
                    return
            time.sleep(.04)
        raise TimeoutError('Tray menu did not open')

    def workspace(self):
        """Open the full workspace even when a primary click opens a panel."""
        self._menu(0)

    def review(self):
        self._menu(1)

    def quit(self):
        self._menu(2)

    def close(self):
        self.display.close()
