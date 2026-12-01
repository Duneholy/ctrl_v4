#!/usr/bin/env python3
"""CtrlWheel for Linux (X11). Hold Ctrl+V to open the wheel. A quick Ctrl+V pastes as usual."""

from __future__ import annotations

import subprocess
import sys
import threading
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "shared"))

import tkinter as tk
from Xlib import X, XK, display
from Xlib.ext import xtest

from logic import History, load_settings, save_settings, sections_for
from ui_tk import Wheel, color_dialog, transparency_dialog

MARK = 0xC711
V_KEYSYM = XK.string_to_keysym("v")


def clip_get() -> str:
    try:
        out = subprocess.run(["xclip", "-selection", "clipboard", "-o"], capture_output=True, timeout=1)
        return out.stdout.decode("utf-8", "replace")
    except (OSError, subprocess.TimeoutExpired):
        return ""


def clip_set(text: str) -> None:
    subprocess.run(["xclip", "-selection", "clipboard"], input=text.encode("utf-8"), timeout=1)


class App:
    def __init__(self) -> None:
        self.settings = load_settings()
        self.history = History()
        self.display = display.Display()
        self.root_win = self.display.screen().root
        self.v_code = self.display.keysym_to_keycode(V_KEYSYM)
        self.ctrl_code = self.display.keysym_to_keycode(XK.XK_Control_L)
        self.ctrl_r = self.display.keysym_to_keycode(XK.XK_Control_R)
        self.esc = self.display.keysym_to_keycode(XK.XK_Escape)
        self._grab_v()

        self.tk = tk.Tk()
        self.tk.withdraw()
        self.wheel = Wheel(self.tk)
        self.pending = False
        self.open = False
        self.down_at = 0.0
        self.sections: list[tuple[str, str, str]] = []
        self._last_clip = ""
        self._icon = None
        self.tk.after(30, self.pump)
        threading.Thread(target=self.tray, daemon=True).start()

    def _grab_v(self) -> None:
        masks = [X.ControlMask, X.ControlMask | X.LockMask, X.ControlMask | X.Mod2Mask, X.ControlMask | X.LockMask | X.Mod2Mask]
        for mask in masks:
            self.root_win.grab_key(self.v_code, mask, False, X.GrabModeAsync, X.GrabModeSync)
        self.display.sync()

    def tray(self) -> None:
        try:
            import pystray
            from PIL import Image
        except ImportError:
            return
        icon_path = ROOT / "src" / "CtrlWheel" / "CtrlWheel.png"
        image = Image.open(icon_path).convert("RGBA") if icon_path.exists() else Image.new("RGBA", (64, 64), (49, 75, 142, 255))

        def menu():
            s = self.settings
            return pystray.Menu(
                pystray.MenuItem("CtrlWheel", None, enabled=False),
                pystray.MenuItem("On", lambda: self.toggle("on"), checked=lambda _i: s["on"]),
                pystray.MenuItem("Sections", pystray.Menu(
                    pystray.MenuItem("As a table", lambda: self.toggle("table"), checked=lambda _i: s["table"]),
                    pystray.MenuItem("Plain text", lambda: self.toggle("plain"), checked=lambda _i: s["plain"]),
                    pystray.MenuItem("As a list", lambda: self.toggle("list"), checked=lambda _i: s["list"]),
                    pystray.MenuItem("Recent copies", lambda: self.toggle("recent"), checked=lambda _i: s["recent"]),
                )),
                pystray.MenuItem("Section color…", lambda: self.tk.after(0, self.pick_color)),
                pystray.MenuItem("Section Transparency…", lambda: self.tk.after(0, self.pick_transparency)),
                pystray.MenuItem("Quit CtrlWheel", lambda: self.tk.after(0, self.tk.destroy)),
            )

        self._icon = pystray.Icon("CtrlWheel", image, "CtrlWheel", menu)
        self._icon.run()

    def toggle(self, key: str) -> None:
        self.settings[key] = not self.settings[key]
        save_settings(self.settings)

    def pick_color(self) -> None:
        picked = color_dialog(self.tk, self.settings["accent"])
        if picked:
            self.settings["accent"] = picked
            save_settings(self.settings)

    def pick_transparency(self) -> None:
        picked = transparency_dialog(self.tk, self.settings.get("opacity", 10))
        if picked:
            self.settings["opacity"] = picked
            save_settings(self.settings)

    def note_clip(self) -> None:
        text = clip_get()
        if text and text != self._last_clip:
            self._last_clip = text
            self.history.note(text)

    def send_ctrl_v(self) -> None:
        for code, kind in (
            (self.ctrl_code, X.KeyPress), (self.v_code, X.KeyPress),
            (self.v_code, X.KeyRelease), (self.ctrl_code, X.KeyRelease),
        ):
            xtest.fake_input(self.display, kind, code)
        self.display.sync()

    def deliver(self, text: str) -> None:
        previous = clip_get()
        clip_set(text)
        self.send_ctrl_v()
        time.sleep(0.15)
        clip_set(previous)
        self._last_clip = previous

    def pointer(self) -> tuple[int, int]:
        p = self.root_win.query_pointer()
        return p.root_x, p.root_y

    def open_wheel(self) -> None:
        self.note_clip()
        text = clip_get()
        self.sections = sections_for(text, self.settings, self.history)
        if not self.sections:
            self.pending = False
            self.send_ctrl_v()
            return
        self.open = True
        self.pending = False
        x, y = self.pointer()
        self.wheel.show(x, y, self.sections, self.history.items, self.settings["accent"], self.settings.get("opacity", 10))
        self.root_win.grab_keyboard(True, X.GrabModeAsync, X.GrabModeAsync, X.CurrentTime)
        self._allow(X.AsyncKeyboard, X.CurrentTime)

    def close_wheel(self, paste: bool) -> None:
        aim = -1
        if paste:
            aim = self.wheel.aim(self.pointer(), len(self.sections))
            row = self.wheel.history_row_at(self.pointer())
            if row is not None and aim >= 0 and self.sections[aim][0] == "history":
                text = self.history.items[row]
            elif aim >= 0:
                text = self.sections[aim][2]
                if self.sections[aim][0] == "history":
                    text = self.history.items[self.wheel.row]
            else:
                text = None
        else:
            text = None
        self.wheel.hide()
        self.open = False
        self.pending = False
        self.display.ungrab_keyboard(X.CurrentTime)
        self._allow(X.AsyncKeyboard, X.CurrentTime)
        if text:
            self.deliver(text)

    def on_key(self, ev) -> None:
        code = ev.detail
        down = ev.type == X.KeyPress
        ctrl = ev.state & X.ControlMask
        if self.pending and down and code == self.v_code:
            self._allow(X.AsyncKeyboard, ev.time)
            return
        if not self.open and down and code == self.v_code and ctrl and self.settings.get("on", True):
            self.pending = True
            self.down_at = time.monotonic()
            self._allow(X.AsyncKeyboard, ev.time)
            return
        if self.pending and not down and code == self.v_code:
            self.pending = False
            self._allow(X.AsyncKeyboard, ev.time)
            self.send_ctrl_v()
            return
        if self.open and not down and code == self.v_code:
            self.close_wheel(True)
            return
        if self.open and down and code == self.esc:
            self.close_wheel(False)
            return
        self._allow(X.ReplayKeyboard, ev.time)

    def _allow(self, mode, when) -> None:
        try:
            self.display.allow_events(mode, when)
            self.display.sync()
        except Exception:
            pass

    def pump(self) -> None:
        try:
            if self.pending and not self.open and (time.monotonic() - self.down_at) * 1000 >= self.settings["holdMs"]:
                self.open_wheel()
            if self.open:
                aim = self.wheel.aim(self.pointer(), len(self.sections))
                row = self.wheel.history_row_at(self.pointer())
                if row is not None:
                    self.wheel.row = row
                self.wheel.opacity = self.settings.get("opacity", 10)
                self.wheel.draw(self.sections, aim, self.settings["accent"])
            while self.display.pending_events():
                ev = self.display.next_event()
                if ev.type in (X.KeyPress, X.KeyRelease):
                    self.on_key(ev)
                else:
                    self._allow(X.ReplayKeyboard, X.CurrentTime)
            if int(time.monotonic() * 2) != getattr(self, "_tick", None):
                self._tick = int(time.monotonic() * 2)
                if not self.open:
                    self.note_clip()
        except Exception:
            pass
        if self.tk.winfo_exists():
            self.tk.after(30, self.pump)

    def run(self) -> None:
        self.tk.mainloop()
        if self._icon is not None:
            self._icon.stop()


if __name__ == "__main__":
    App().run()
