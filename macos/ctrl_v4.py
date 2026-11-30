#!/usr/bin/env python3
"""ctrl_v4 for macOS. Hold Command+V to open the wheel. A quick Command+V pastes as usual."""

from __future__ import annotations

import math
import subprocess
import sys
import threading
import time
from pathlib import Path

if getattr(sys, "frozen", False):
    sys.path.insert(0, sys._MEIPASS)
else:
    sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "shared"))

import AppKit
import Quartz
from AppKit import (
    NSApplication,
    NSApplicationActivationPolicyAccessory,
    NSBezierPath,
    NSButton,
    NSColor,
    NSColorPanel,
    NSFloatingWindowLevel,
    NSFont,
    NSMakeRect,
    NSMenu,
    NSMenuItem,
    NSObject,
    NSScreen,
    NSSlider,
    NSStatusBar,
    NSTextField,
    NSVariableStatusItemLength,
    NSView,
    NSWindow,
    NSWindowStyleMaskBorderless,
)
from Foundation import NSString, NSTimer

from logic import History, hex_rgb, load_settings, save_settings, section_at, sections_for

V_CODE = 9
MARK = 0xC711
OUTER = 128
INNER = 50


def clip_get() -> str:
    try:
        return subprocess.run(["pbpaste"], capture_output=True, timeout=1).stdout.decode("utf-8", "replace")
    except (OSError, subprocess.TimeoutExpired):
        return ""


def clip_set(text: str) -> None:
    subprocess.run(["pbcopy"], input=text.encode("utf-8"), timeout=1)


def post_key(keycode: int, down: bool, command: bool) -> None:
    event = Quartz.CGEventCreateKeyboardEvent(None, keycode, down)
    if command:
        Quartz.CGEventSetFlags(event, Quartz.kCGEventFlagMaskCommand)
    Quartz.CGEventSetIntegerValueField(event, Quartz.kCGEventSourceUserData, MARK)
    Quartz.CGEventPost(Quartz.kCGHIDEventTap, event)


def send_command_v() -> None:
    post_key(V_CODE, True, True)
    post_key(V_CODE, False, True)


class WheelView(NSView):
    def initWithApp_(self, app):
        self = self.initWithFrame_(NSMakeRect(0, 0, 420, 560))
        if self is None:
            return None
        self.app = app
        self.sections = []
        self.aim = -1
        return self

    def drawRect_(self, _rect):
        NSColor.clearColor().set()
        path = NSBezierPath.bezierPathWithOvalInRect_(NSMakeRect(210 - OUTER, 560 - 180 - OUTER, OUTER * 2, OUTER * 2))
        hole = NSBezierPath.bezierPathWithOvalInRect_(NSMakeRect(210 - INNER, 560 - 180 - INNER, INNER * 2, INNER * 2))
        path.appendBezierPath_(hole)
        path.setWindingRule_(1)
        # 90% transparent, flat. No wide light rim.
        opacity = max(10, min(100, int(self.app.settings.get("opacity", 10)))) / 100
        NSColor.colorWithCalibratedWhite_alpha_(0.96, opacity).set()
        path.fill()
        r, g, b = hex_rgb(self.app.settings["accent"])
        accent = NSColor.colorWithCalibratedRed_green_blue_alpha_(r / 255, g / 255, b / 255, opacity)
        quiet = NSColor.colorWithCalibratedWhite_alpha_(1, opacity * 0.45)
        count = len(self.sections)
        if count == 0:
            return
        span = 360 / count
        for i, (_id, label, _text) in enumerate(self.sections):
            (accent if i == self.aim else quiet).set()
            arc = NSBezierPath.bezierPath()
            arc.appendBezierPathWithArcWithCenter_radius_startAngle_endAngle_clockwise_(
                (210, 560 - 180), OUTER, 90 - (i * span + span / 2), 90 - ((i + 1) * span - span / 2), True)
            arc.setLineWidth_(2 if i == self.aim else 1)
            arc.stroke()
            mid = (90 - i * span) * math.pi / 180
            x = 210 + math.cos(mid) * (INNER + OUTER) / 2
            y = 560 - 180 + math.sin(mid) * (INNER + OUTER) / 2
            attrs = {AppKit.NSForegroundColorAttributeName: NSColor.whiteColor(), AppKit.NSFontAttributeName: NSFont.systemFontOfSize_(11)}
            NSString.stringWithString_(label).drawAtPoint_withAttributes_((x - 28, y - 6), attrs)


class App(NSObject):
    def init(self):
        self = super().init()
        if self is None:
            return None
        self.settings = load_settings()
        self.history = History()
        self.last_clip = ""
        self.pending = False
        self.open = False
        self.down_at = 0.0
        self.sections = []
        self.tap = None
        self.wheel = None
        self.status = None
        return self

    def start(self):
        screen = NSScreen.mainScreen().frame()
        self.wheel = NSWindow.alloc().initWithContentRect_styleMask_backing_defer_(
            NSMakeRect(0, 0, 420, 560), NSWindowStyleMaskBorderless, 2, False)
        self.wheel.setOpaque_(False)
        self.wheel.setBackgroundColor_(NSColor.clearColor())
        self.wheel.setLevel_(NSFloatingWindowLevel)
        self.wheel.setIgnoresMouseEvents_(True)
        view = WheelView.alloc().initWithApp_(self)
        self.view = view
        self.wheel.setContentView_(view)
        self._screen_h = screen.size.height

        bar = NSStatusBar.systemStatusBar()
        item = bar.statusItemWithLength_(NSVariableStatusItemLength)
        item.button().setTitle_("ctrl_v4")
        menu = NSMenu.alloc().init()
        self._add(menu, "Section color…", "openColor:")
        self._add(menu, "Section Transparency…", "openTransparency:")
        self._add(menu, "Quit ctrl_v4", "quit:")
        item.setMenu_(menu)
        self.status = item

        mask = Quartz.CGEventMaskBit(Quartz.kCGEventKeyDown) | Quartz.CGEventMaskBit(Quartz.kCGEventKeyUp)
        self.tap = Quartz.CGEventTapCreate(Quartz.kCGSessionEventTap, Quartz.kCGHeadInsertEventTap, 0, mask, self._tap, None)
        if self.tap is None:
            AppKit.NSAlert.alloc().init().setMessageText_("ctrl_v4 needs permission to watch Command+V")
            return
        source = Quartz.CFMachPortCreateRunLoopSource(None, self.tap, 0)
        Quartz.CFRunLoopAddSource(Quartz.CFRunLoopGetCurrent(), source, Quartz.kCFRunLoopCommonModes)
        Quartz.CGEventTapEnable(self.tap, True)
        NSTimer.scheduledTimerWithTimeInterval_target_selector_userInfo_repeats_(0.03, self, "tick:", None, True)
        threading.Thread(target=self._watch_clip, daemon=True).start()

    def _add(self, menu, title, action):
        item = NSMenuItem.alloc().initWithTitle_action_keyEquivalent_(title, action, "")
        item.setTarget_(self)
        menu.addItem_(item)

    def _watch_clip(self):
        while True:
            text = clip_get()
            if text and text != self.last_clip:
                self.last_clip = text
                self.history.note(text)
            time.sleep(0.5)

    def openColor_(self, _sender):
        panel = NSColorPanel.sharedColorPanel()
        mode = getattr(AppKit, "NSColorPanelModeWheel", getattr(AppKit, "NSWheelModeColorPanel", 6))
        panel.setMode_(mode)
        panel.setShowsAlpha_(False)
        button = NSButton.alloc().initWithFrame_(NSMakeRect(0, 0, 180, 32))
        button.setTitle_("Select")
        button.setBezelStyle_(1)
        button.setTarget_(self)
        button.setAction_("selectColor:")
        panel.setAccessoryView_(button)
        r, g, b = hex_rgb(self.settings["accent"])
        panel.setColor_(NSColor.colorWithCalibratedRed_green_blue_alpha_(r / 255, g / 255, b / 255, 1))
        panel.orderFront_(None)

    def openTransparency_(self, _sender):
        if getattr(self, "_trans", None) is None:
            win = NSWindow.alloc().initWithContentRect_styleMask_backing_defer_(
                NSMakeRect(0, 0, 340, 168), 1 | 2, 2, False)
            win.setTitle_("Section Transparency")
            label = NSTextField.alloc().initWithFrame_(NSMakeRect(20, 118, 300, 22))
            label.setStringValue_("100% is fully opaque")
            label.setBezeled_(False)
            label.setDrawsBackground_(False)
            label.setEditable_(False)
            label.setSelectable_(False)
            readout = NSTextField.alloc().initWithFrame_(NSMakeRect(20, 86, 300, 28))
            readout.setBezeled_(False)
            readout.setDrawsBackground_(False)
            readout.setEditable_(False)
            readout.setSelectable_(False)
            readout.setFont_(NSFont.systemFontOfSize_(20))
            slider = NSSlider.alloc().initWithFrame_(NSMakeRect(20, 58, 300, 24))
            slider.setMinValue_(10)
            slider.setMaxValue_(100)
            slider.setContinuous_(True)
            slider.setTarget_(self)
            slider.setAction_("transparencyMoved:")
            ok = NSButton.alloc().initWithFrame_(NSMakeRect(180, 16, 140, 32))
            ok.setTitle_("OK")
            ok.setBezelStyle_(1)
            ok.setTarget_(self)
            ok.setAction_("selectTransparency:")
            for view in (label, readout, slider, ok):
                win.contentView().addSubview_(view)
            self._trans = win
            self._transReadout = readout
            self._transSlider = slider
        self._transSlider.setDoubleValue_(self.settings.get("opacity", 10))
        self.transparencyMoved_(self._transSlider)
        self._trans.center()
        self._trans.makeKeyAndOrderFront_(None)
        NSApplication.sharedApplication().activateIgnoringOtherApps_(True)

    def transparencyMoved_(self, sender):
        percent = max(10, min(100, int(round(sender.doubleValue()))))
        self._transReadout.setStringValue_(f"{percent}%")

    def selectTransparency_(self, _sender):
        percent = max(10, min(100, int(round(self._transSlider.doubleValue()))))
        self.settings["opacity"] = percent
        save_settings(self.settings)
        self._trans.orderOut_(None)

    def selectColor_(self, _sender):
        color = NSColorPanel.sharedColorPanel().color().colorUsingColorSpaceName_("NSCalibratedRGBColorSpace")
        self.settings["accent"] = f"{round(color.redComponent() * 255):02X}{round(color.greenComponent() * 255):02X}{round(color.blueComponent() * 255):02X}"
        save_settings(self.settings)
        NSColorPanel.sharedColorPanel().close()

    def quit_(self, _sender):
        NSApplication.sharedApplication().terminate_(None)

    def _tap(self, _proxy, etype, event, _ref):
        try:
            if etype == Quartz.kCGEventTapDisabledByTimeout:
                Quartz.CGEventTapEnable(self.tap, True)
                return event
            if Quartz.CGEventGetIntegerValueField(event, Quartz.kCGEventSourceUserData) == MARK:
                return event
            code = Quartz.CGEventGetIntegerValueField(event, Quartz.kCGKeyboardEventKeycode)
            flags = Quartz.CGEventGetFlags(event)
            down = etype == Quartz.kCGEventKeyDown
            command = bool(flags & Quartz.kCGEventFlagMaskCommand)
            if self.pending and down and code == V_CODE:
                return None
            if not self.open and down and code == V_CODE and command and self.settings.get("on", True):
                self.pending = True
                self.down_at = time.monotonic()
                return None
            if self.pending and not down and code == V_CODE:
                self.pending = False
                send_command_v()
                return None
            if self.open and not down and code == V_CODE:
                self._finish(True)
                return None
            if self.open and down and code == 53:
                self._finish(False)
                return None
        except Exception:
            return event
        return event

    def tick_(self, _timer):
        if self.pending and not self.open and (time.monotonic() - self.down_at) * 1000 >= self.settings["holdMs"]:
            self._show()
        if self.open:
            loc = AppKit.NSEvent.mouseLocation()
            frame = self.wheel.frame()
            cx = frame.origin.x + 210
            cy = frame.origin.y + (560 - 180)
            self.view.aim = section_at(loc.x - cx, cy - loc.y, len(self.sections))
            self.view.setNeedsDisplay_(True)

    def _show(self):
        text = clip_get()
        self.sections = sections_for(text, self.settings, self.history)
        self.view.sections = self.sections
        if not self.sections:
            self.pending = False
            send_command_v()
            return
        loc = AppKit.NSEvent.mouseLocation()
        self.wheel.setFrameOrigin_((loc.x - 210, loc.y - (560 - 180)))
        self.open = True
        self.pending = False
        self.wheel.orderFrontRegardless()
        self.view.setNeedsDisplay_(True)

    def _finish(self, paste: bool):
        text = None
        if paste and self.view.aim >= 0:
            text = self.sections[self.view.aim][2]
        self.wheel.orderOut_(None)
        self.open = False
        self.pending = False
        if text:
            previous = clip_get()
            clip_set(text)
            send_command_v()
            time.sleep(0.15)
            clip_set(previous)
            self.last_clip = previous


def main() -> None:
    app = NSApplication.sharedApplication()
    app.setActivationPolicy_(NSApplicationActivationPolicyAccessory)
    delegate = App.alloc().init()
    delegate.start()
    app.run()


if __name__ == "__main__":
    main()
