"""Tk wheel and the color dialog with a Select button. Used by the Linux build."""

from __future__ import annotations

import math
import tkinter as tk

from logic import hex_rgb, hsv_to_rgb, rgb_to_hsv, section_at

WHEEL = 280
RADIUS = 120


def transparency_dialog(master: tk.Misc, current: int) -> int | None:
    """Slider from 10% to 100%. 100% is fully opaque. None if closed without OK."""
    chosen: dict[str, int | None] = {"value": None}
    start = max(10, min(100, int(current)))
    win = tk.Toplevel(master)
    win.title("Section Transparency")
    win.resizable(False, False)
    win.configure(bg="#171717")
    win.transient(master)
    win.grab_set()
    tk.Label(win, text="Section Transparency", fg="white", bg="#171717", font=("Segoe UI", 14)).pack(padx=24, pady=(18, 4))
    tk.Label(win, text="100% is fully opaque", fg="#c8c8c8", bg="#171717").pack(padx=24, anchor="w")
    readout = tk.Label(win, text=f"{start}%", fg="white", bg="#171717", font=("Segoe UI", 16))
    readout.pack(padx=24, anchor="w", pady=(8, 0))
    scale = tk.Scale(win, from_=10, to=100, orient="horizontal", showvalue=False, bg="#171717",
                      fg="white", highlightthickness=0, length=300, troughcolor="#2a2a2e",
                      command=lambda raw: readout.configure(text=f"{int(float(raw))}%"))
    scale.set(start)
    scale.pack(padx=24, pady=(4, 0))

    def accept() -> None:
        chosen["value"] = max(10, min(100, int(scale.get())))
        win.destroy()

    tk.Button(win, text="OK", command=accept, fg="white", bg="#314B8E", activebackground="#314B8E",
              bd=0, padx=12, pady=8).pack(fill="x", padx=24, pady=(16, 20))
    win.bind("<Return>", lambda _e: accept())
    win.bind("<Escape>", lambda _e: win.destroy())
    win.protocol("WM_DELETE_WINDOW", win.destroy)
    win.wait_window()
    return chosen["value"]


def _disk_stipple(opacity: int) -> str | None:
    if opacity >= 95:
        return None
    if opacity >= 70:
        return "gray75"
    if opacity >= 40:
        return "gray50"
    if opacity >= 25:
        return "gray25"
    return "gray12"


def color_dialog(master: tk.Misc, current: str) -> str | None:
    """Circular hue/saturation wheel, a brightness slider, and Select. None if closed."""
    chosen: dict[str, str | None] = {"value": None}
    r, g, b = hex_rgb(current)
    hue, sat, val = rgb_to_hsv(r, g, b)

    win = tk.Toplevel(master)
    win.title("Section color")
    win.resizable(False, False)
    win.configure(bg="#171717")
    win.transient(master)
    win.grab_set()

    tk.Label(win, text="Section color", fg="white", bg="#171717", font=("Segoe UI", 14)).pack(padx=24, pady=(18, 8))
    canvas = tk.Canvas(win, width=WHEEL, height=WHEEL, bg="#171717", highlightthickness=0)
    canvas.pack(padx=24)

    state = {"h": hue, "s": sat, "v": val}

    def paint() -> None:
        canvas.delete("wheel")
        cx = cy = WHEEL / 2
        for y in range(WHEEL):
            for x in range(0, WHEEL, 2):
                dx, dy = x - cx, y - cy
                dist = math.hypot(dx, dy)
                if dist > RADIUS:
                    continue
                h = (math.atan2(dy, dx) / (math.pi * 2) + 1) % 1
                s = min(1.0, dist / RADIUS)
                rr, gg, bb = hsv_to_rgb(h, s, state["v"])
                color = f"#{rr:02x}{gg:02x}{bb:02x}"
                canvas.create_line(x, y, x + 2, y, fill=color, tags="wheel")
        ang = state["h"] * math.pi * 2
        dist = state["s"] * RADIUS
        mx, my = cx + math.cos(ang) * dist, cy + math.sin(ang) * dist
        canvas.create_oval(mx - 7, my - 7, mx + 7, my + 7, outline="white", width=2, tags="wheel")

    def show() -> None:
        rr, gg, bb = hsv_to_rgb(state["h"], state["s"], state["v"])
        color = f"#{rr:02x}{gg:02x}{bb:02x}"
        swatch.configure(bg=color)
        hex_label.configure(text=color.upper())
        select.configure(bg=color, activebackground=color)

    def pick(event: tk.Event) -> None:
        dx, dy = event.x - WHEEL / 2, event.y - WHEEL / 2
        dist = math.hypot(dx, dy)
        if dist > RADIUS and dist > 0:
            dx *= RADIUS / dist
            dy *= RADIUS / dist
            dist = RADIUS
        state["s"] = 0 if RADIUS <= 0 else dist / RADIUS
        state["h"] = (math.atan2(dy, dx) / (math.pi * 2) + 1) % 1
        paint()
        show()

    def accept() -> None:
        rr, gg, bb = hsv_to_rgb(state["h"], state["s"], state["v"])
        chosen["value"] = f"{rr:02X}{gg:02X}{bb:02X}"
        win.destroy()

    canvas.bind("<Button-1>", pick)
    canvas.bind("<B1-Motion>", pick)
    paint()

    tk.Label(win, text="Brightness", fg="#989898", bg="#171717").pack(anchor="w", padx=24, pady=(10, 0))
    scale = tk.Scale(win, from_=0, to=1, resolution=0.01, orient="horizontal", showvalue=False,
                      bg="#171717", fg="white", highlightthickness=0, length=WHEEL, troughcolor="#2a2a2e")
    scale.set(val)
    scale.configure(command=lambda raw: (state.update(v=float(raw)), paint(), show()))
    scale.pack(padx=24)

    row = tk.Frame(win, bg="#171717")
    row.pack(fill="x", padx=24, pady=(12, 0))
    swatch = tk.Frame(row, width=28, height=28, bg=current if current.startswith("#") else "#" + current)
    swatch.pack(side="left")
    swatch.pack_propagate(False)
    hex_label = tk.Label(row, fg="white", bg="#171717", font=("Segoe UI", 12))
    hex_label.pack(side="left", padx=12)

    select = tk.Button(win, text="Select", command=accept, fg="white", bd=0, padx=12, pady=8, cursor="hand2")
    select.pack(fill="x", padx=24, pady=(16, 20))
    show()
    win.bind("<Return>", lambda _e: accept())
    win.bind("<Escape>", lambda _e: win.destroy())
    win.protocol("WM_DELETE_WINDOW", win.destroy)
    win.wait_window()
    return chosen["value"]


class Wheel:
    """Flat disk. The disk fill is 90% transparent; the aimed section is a thin stroke of the chosen color."""

    def __init__(self, root: tk.Tk) -> None:
        self.win = tk.Toplevel(root)
        self.win.overrideredirect(True)
        self.win.attributes("-topmost", True)
        try:
            self.win.attributes("-transparentcolor", "#010101")
        except tk.TclError:
            pass
        self.canvas = tk.Canvas(self.win, width=420, height=560, bg="#010101", highlightthickness=0)
        self.canvas.pack()
        self.win.withdraw()
        self.history: list[str] = []
        self.row = 0

    def show(self, x: int, y: int, sections: list[tuple[str, str, str]], history: list[str], accent: str, opacity: int = 10) -> None:
        self.history = history
        self.row = 0
        self.opacity = opacity
        self.win.geometry(f"+{int(x - 210)}+{int(y - 180)}")
        self.draw(sections, -1, accent)
        self.win.deiconify()

    def hide(self) -> None:
        self.win.withdraw()

    def draw(self, sections: list[tuple[str, str, str]], aim: int, accent: str) -> None:
        self.canvas.delete("all")
        cx, cy, outer, inner = 210, 180, 128, 50
        r, g, b = hex_rgb(accent)
        # Tk has no per-pixel alpha. The stipple follows the 10–100 opacity slider.
        stipple = _disk_stipple(getattr(self, "opacity", 10))
        disk = {"outline": "", "fill": "#d8d8d8"}
        if stipple:
            disk["stipple"] = stipple
        self.canvas.create_oval(cx - outer, cy - outer, cx + outer, cy + outer, **disk)
        self.canvas.create_oval(cx - inner, cy - inner, cx + inner, cy + inner, outline="", fill="#010101")
        count = len(sections)
        if count == 0:
            return
        span = 360 / count
        for i, (_id, label, _text) in enumerate(sections):
            start = 90 - (i * span + span / 2)
            extent = -span
            width = 2 if i == aim else 1
            outline = f"#{r:02x}{g:02x}{b:02x}" if i == aim else "#ffffff"
            self.canvas.create_arc(
                cx - outer, cy - outer, cx + outer, cy + outer,
                start=start, extent=extent, style="arc", outline=outline, width=width,
            )
            mid = math.radians(-90 + i * span)
            lx = cx + math.cos(mid) * (inner + outer) / 2
            ly = cy + math.sin(mid) * (inner + outer) / 2
            self.canvas.create_text(lx, ly, text=label, fill="white", font=("Segoe UI", 9), width=70)
        if aim >= 0 and sections[aim][0] == "history" and self.history:
            top = cy + outer + 16
            self.canvas.create_rectangle(40, top, 380, top + 22 + 22 * len(self.history), fill="#171717", outline="#383838")
            self.canvas.create_text(50, top + 12, text="Recent copies", fill="#989898", anchor="w", font=("Segoe UI", 8))
            for i, text in enumerate(self.history):
                y = top + 28 + i * 22
                bg = f"#{r:02x}{g:02x}{b:02x}" if i == self.row else ""
                if bg:
                    self.canvas.create_rectangle(48, y - 10, 372, y + 10, fill=bg, outline="")
                preview = text.replace("\n", " ")
                if len(preview) > 48:
                    preview = preview[:48] + "…"
                self.canvas.create_text(56, y, text=preview, fill="white", anchor="w", font=("Segoe UI", 9))

    def aim(self, pointer: tuple[int, int], count: int) -> int:
        left = self.win.winfo_rootx()
        top = self.win.winfo_rooty()
        dx = pointer[0] - (left + 210)
        dy = pointer[1] - (top + 180)
        index = section_at(dx, dy, count)
        if index < 0:
            return -1
        return index

    def history_row_at(self, pointer: tuple[int, int]) -> int | None:
        if not self.history:
            return None
        left = self.win.winfo_rootx()
        top = self.win.winfo_rooty()
        x = pointer[0] - left
        y = pointer[1] - (top + 180 + 128 + 16 + 28)
        if 48 <= x <= 372 and 0 <= y <= 22 * len(self.history):
            return min(len(self.history) - 1, int(y // 22))
        return None

