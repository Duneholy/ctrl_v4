"""Sections, the last 10 copies, and the saved highlight color. No network."""

from __future__ import annotations

import json
import math
import re
import sys
from pathlib import Path

CAP = 10
DISK_ALPHA = 26  # 90% transparent


def settings_dir() -> Path:
    if sys.platform == "darwin":
        path = Path.home() / "Library" / "Application Support" / "CtrlWheel"
    else:
        path = Path.home() / ".config" / "CtrlWheel"
    path.mkdir(parents=True, exist_ok=True)
    return path


def load_settings() -> dict:
    path = settings_dir() / "settings.json"
    minimum_opacity = 1 if sys.platform == "darwin" else 10
    data = {
        "on": True,
        "holdMs": 300,
        "plain": True,
        "list": True,
        "recent": True,
        "table": True,
        "accent": "314B8E",
        "opacity": minimum_opacity,
    }
    try:
        if path.exists():
            stored = json.loads(path.read_text(encoding="utf-8"))
            if isinstance(stored, dict):
                data.update(stored)
    except (OSError, json.JSONDecodeError):
        pass
    data["holdMs"] = min(1500, max(150, int(data.get("holdMs") or 300)))
    accent = str(data.get("accent") or "314B8E").strip().lstrip("#")
    data["accent"] = accent.upper() if re.fullmatch(r"[0-9A-Fa-f]{6}", accent) else "314B8E"
    try:
        opacity = int(data.get("opacity", minimum_opacity))
    except (TypeError, ValueError):
        opacity = minimum_opacity
    data["opacity"] = min(100, max(minimum_opacity, opacity))
    return data


def save_settings(data: dict) -> None:
    path = settings_dir() / "settings.json"
    path.write_text(json.dumps(data, indent=2), encoding="utf-8")


class History:
    def __init__(self) -> None:
        self.items: list[str] = []

    def note(self, text: str) -> None:
        text = text.replace("\r\n", "\n").replace("\r", "\n")
        if not text.strip() or len(text) > 200_000:
            if len(text) > 200_000:
                text = text[:200_000]
            elif not text.strip():
                return
        if text in self.items:
            self.items.remove(text)
        self.items.insert(0, text)
        del self.items[CAP:]


_BULLET = re.compile(r"^\s*(?:[-*•·–—▪◦○●]|\d{1,3}[.)]|[a-zA-Z][.)])\s+")


def list_items(text: str) -> list[str]:
    lines = text.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    return [item for item in (_BULLET.sub("", line).strip() for line in lines) if item]


def as_list(text: str) -> str:
    return "\n".join("• " + item for item in list_items(text))


def parse_table(text: str) -> list[list[str]] | None:
    lines = [line for line in text.replace("\r\n", "\n").replace("\r", "\n").split("\n") if line.strip()]
    if len(lines) < 2:
        return None
    if all("\t" in line for line in lines):
        rows = [line.split("\t") for line in lines]
    elif all(line.count(",") >= 1 for line in lines) and not any("\t" in line for line in lines):
        rows = [line.split(",") for line in lines]
    else:
        split = [re.split(r"\s{2,}", line.strip()) for line in lines]
        if any(len(row) < 2 for row in split):
            return None
        rows = split
    width = len(rows[0])
    if width < 2 or any(len(row) != width for row in rows):
        return None
    return rows


def as_table(rows: list[list[str]]) -> str:
    return "\n".join("\t".join(cell.strip() for cell in row) for row in rows)


def sections_for(text: str, settings: dict, history: History) -> list[tuple[str, str, str]]:
    """(id, label, text to paste), in wheel order."""
    found: list[tuple[str, str, str]] = []
    if text.strip():
        rows = parse_table(text) if settings.get("table", True) else None
        if rows:
            found.append(("table", "As a table", as_table(rows)))
        if settings.get("plain", True):
            found.append(("plain", "Plain text", text))
        if settings.get("list", True) and list_items(text):
            found.append(("list", "As a list", as_list(text)))
    if settings.get("recent", True) and history.items:
        found.append(("history", "Recent", history.items[0]))
    return found


def section_at(dx: float, dy: float, count: int, inner: float = 50) -> int:
    """dy is positive downward. -1 is the centre, which pastes nothing."""
    if count <= 0 or math.hypot(dx, dy) < inner * 0.6:
        return -1
    span = 360.0 / count
    angle = (math.degrees(math.atan2(dy, dx)) + 90) % 360
    return int((angle + span / 2) % 360 / span) % count


def hex_rgb(value: str) -> tuple[int, int, int]:
    value = value.strip().lstrip("#")
    return int(value[0:2], 16), int(value[2:4], 16), int(value[4:6], 16)


def hsv_to_rgb(h: float, s: float, v: float) -> tuple[int, int, int]:
    h = h % 1
    s = min(1.0, max(0.0, s))
    v = min(1.0, max(0.0, v))
    c = v * s
    x = c * (1 - abs((h * 6) % 2 - 1))
    m = v - c
    i = int(h * 6) % 6
    r, g, b = ((c, x, 0), (x, c, 0), (0, c, x), (0, x, c), (x, 0, c), (c, 0, x))[i]
    return round((r + m) * 255), round((g + m) * 255), round((b + m) * 255)


def rgb_to_hsv(r: int, g: int, b: int) -> tuple[float, float, float]:
    rf, gf, bf = r / 255, g / 255, b / 255
    hi = max(rf, gf, bf)
    lo = min(rf, gf, bf)
    d = hi - lo
    if d < 1e-6:
        h = 0.0
    elif hi == rf:
        h = ((gf - bf) / d) % 6
    elif hi == gf:
        h = (bf - rf) / d + 2
    else:
        h = (rf - gf) / d + 4
    h /= 6
    if h < 0:
        h += 1
    sat = 0 if hi <= 0 else d / hi
    return h, sat, hi
