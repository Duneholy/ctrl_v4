const { app, BrowserWindow, Menu, Tray, clipboard, dialog, ipcMain, nativeImage, screen, shell, systemPreferences } = require("electron");
const { execFileSync } = require("child_process");
const fs = require("fs");
const path = require("path");
const koffi = require("koffi");
const { History, sectionsFor } = require("./logic");

const MARK = 0xC711;
const V_CODE = 9;
const ESC_CODE = 53;
const CMD = 0x100000n;
const SHIFT = 0x20000n;
const ALT = 0x80000n;
const CTRL = 0x40000n;
const KEY_DOWN = 10;
const KEY_UP = 11;
const TAP_TIMEOUT = 0xFFFFFFFE;
const USER_DATA = 42;
const KEYCODE = 9;

const defaults = {
  on: true, holdMs: 300, plain: true, list: true, recent: true, table: true, accent: "314B8E", opacity: 1,
  permissionHintDismissed: false,
};

let settings = { ...defaults };
const history = new History();
let tray = null;
let wheel = null;
let tap = null;
let tapCallback = null;
let tapSource = null;
let pending = false;
let chord = false;
let cancelled = false;
let open = false;
let downAt = 0;
let sections = [];
let aim = -1;
let historyRow = -1;
let lastClip = "";
let suspended = false;
let dialogOpen = false;
let wheelCapturing = false;
let mouseTap = null;
let mouseCallback = null;
let swallowMouseUp = false;

const DISK = { cx: 210, cy: 180, outer: 138, inner: 42 };
const LEFT_DOWN = 1;
const LEFT_UP = 2;
const RIGHT_DOWN = 3;
const RIGHT_UP = 4;
const OTHER_DOWN = 25;
const OTHER_UP = 26;

const gotLock = app.requestSingleInstanceLock();
if (!gotLock) app.quit();

function settingsPath() {
  return path.join(app.getPath("userData"), "settings.json");
}

function loadSettings() {
  const data = { ...defaults };
  try {
    const stored = JSON.parse(fs.readFileSync(settingsPath(), "utf8"));
    if (stored && typeof stored === "object") Object.assign(data, stored);
  } catch { /* first launch */ }
  data.holdMs = Math.min(1500, Math.max(150, Number(data.holdMs) || 300));
  const accent = String(data.accent || "314B8E").replace(/^#/, "");
  data.accent = /^[0-9A-Fa-f]{6}$/.test(accent) ? accent.toUpperCase() : "314B8E";
  data.opacity = Math.min(100, Math.max(1, Number(data.opacity) || 1));
  return data;
}

function saveSettings() {
  fs.mkdirSync(path.dirname(settingsPath()), { recursive: true });
  fs.writeFileSync(settingsPath(), JSON.stringify(settings, null, 2));
}

function logLine(line) {
  try {
    const file = path.join(app.getPath("userData"), "CtrlWheel.log");
    fs.mkdirSync(path.dirname(file), { recursive: true });
    fs.appendFileSync(file, new Date().toISOString() + "  " + line + "\n");
  } catch { /* the log is optional */ }
}

function runningUnderRosetta() {
  try {
    return execFileSync("/usr/sbin/sysctl", ["-n", "sysctl.proc_translated"], { encoding: "utf8" }).trim() === "1";
  } catch { return false; }
}

const coreGraphics = koffi.load("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics");
let CGPreflightListenEventAccess = null;
let CGRequestListenEventAccess = null;
let AXIsProcessTrusted = null;
try {
  CGPreflightListenEventAccess = coreGraphics.func("bool CGPreflightListenEventAccess()");
  CGRequestListenEventAccess = coreGraphics.func("bool CGRequestListenEventAccess()");
} catch { /* macOS before 10.15 */ }
try {
  const appServices = koffi.load("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices");
  AXIsProcessTrusted = appServices.func("bool AXIsProcessTrusted()");
} catch { /* older macOS */ }

let permissionDialogShown = false;
let lastPermissionLog = "";
let installTapFailLogged = false;

function permissionState() {
  let accessibility = false;
  try {
    accessibility = systemPreferences.isTrustedAccessibilityClient(false);
    if (!accessibility && AXIsProcessTrusted) accessibility = AXIsProcessTrusted();
  } catch { accessibility = false; }
  let inputMonitoring = true;
  try {
    if (CGPreflightListenEventAccess) inputMonitoring = CGPreflightListenEventAccess();
  } catch { inputMonitoring = true; }
  return { accessibility, inputMonitoring, ready: accessibility && inputMonitoring };
}

function permissionSummary(state) {
  const missing = [];
  if (!state.accessibility) {
    missing.push("Device management & data access / Управление устройством и доступ к данным");
  }
  if (!state.inputMonitoring) missing.push("Input Monitoring / Мониторинг ввода");
  return missing;
}

function openPrivacySettings(state = permissionState()) {
  if (!state.accessibility) {
    shell.openExternal("x-apple.systempreferences:com.apple.settings.PrivacySecurity.extension?Privacy_Accessibility");
    return;
  }
  if (!state.inputMonitoring) {
    shell.openExternal("x-apple.systempreferences:com.apple.settings.PrivacySecurity.extension?Privacy_ListenEvent");
    return;
  }
  shell.openExternal("x-apple.systempreferences:com.apple.settings.PrivacySecurity.extension?Privacy_Accessibility");
  setTimeout(() => {
    shell.openExternal("x-apple.systempreferences:com.apple.settings.PrivacySecurity.extension?Privacy_ListenEvent");
  }, 600);
}

function requestMissingPermissions() {
  const state = permissionState();
  if (!state.accessibility) {
    try { systemPreferences.isTrustedAccessibilityClient(true); } catch { /* older macOS */ }
  }
  if (!state.inputMonitoring && CGRequestListenEventAccess) {
    try { CGRequestListenEventAccess(); } catch { /* older macOS */ }
  }
}

const tapNative = { ready: false };

function initTapNative() {
  if (tapNative.ready) return;
  const cg = coreGraphics;
  const cf = koffi.load("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation");
  const Tap = koffi.proto("void *Tap(void *proxy, uint32 type, void *event, void *refcon)");
  tapNative.CGEventTapCreate = cg.func("void *CGEventTapCreate(uint32 tap, uint32 place, uint32 options, uint64 mask, Tap *callback, void *refcon)");
  tapNative.CGEventTapEnable = cg.func("void CGEventTapEnable(void *tap, bool enable)");
  tapNative.CGEventGetIntegerValueField = cg.func("int64 CGEventGetIntegerValueField(void *event, uint32 field)");
  tapNative.CGEventGetFlags = cg.func("uint64 CGEventGetFlags(void *event)");
  tapNative.CGEventCreateKeyboardEvent = cg.func("void *CGEventCreateKeyboardEvent(void *source, uint16 key, bool down)");
  tapNative.CGEventSetFlags = cg.func("void CGEventSetFlags(void *event, uint64 flags)");
  tapNative.CGEventSetIntegerValueField = cg.func("void CGEventSetIntegerValueField(void *event, uint32 field, int64 value)");
  tapNative.CGEventPost = cg.func("void CGEventPost(uint32 tap, void *event)");
  tapNative.CFMachPortCreateRunLoopSource = cf.func("void *CFMachPortCreateRunLoopSource(void *alloc, void *port, int64 order)");
  tapNative.CFRunLoopGetMain = cf.func("void *CFRunLoopGetMain()");
  tapNative.CFRunLoopAddSource = cf.func("void CFRunLoopAddSource(void *loop, void *source, void *mode)");
  tapNative.CFStringCreateWithCString = cf.func("void *CFStringCreateWithCString(void *alloc, str text, uint32 encoding)");
  tapNative.CFRelease = cf.func("void CFRelease(void *item)");
  tapNative.cf = cf;
  tapNative.Tap = Tap;

  const ANNOTATED = 2;
  function sendCommandV() {
    for (const down of [true, false]) {
      const event = tapNative.CGEventCreateKeyboardEvent(null, V_CODE, down);
      tapNative.CGEventSetFlags(event, CMD);
      tapNative.CGEventSetIntegerValueField(event, USER_DATA, MARK);
      tapNative.CGEventPost(ANNOTATED, event);
      tapNative.CFRelease(event);
    }
  }
  global.sendCommandV = sendCommandV;

  function eventFlags(event) {
    const raw = tapNative.CGEventGetFlags(event);
    return typeof raw === "bigint" ? raw : BigInt(raw);
  }

  function drop(event) {
    try {
      tapNative.CGEventSetFlags(event, 0n);
      tapNative.CGEventSetIntegerValueField(event, KEYCODE, 0xFF);
    } catch { /* returning null still drops it when the tap is active */ }
    return null;
  }

  tapCallback = koffi.register((proxy, type, event) => {
    try {
      if (type === TAP_TIMEOUT || type === 0xFFFFFFFF) {
        if (tap) tapNative.CGEventTapEnable(tap, true);
        return event;
      }
      if (Number(tapNative.CGEventGetIntegerValueField(event, USER_DATA)) === MARK) return event;
      const code = Number(tapNative.CGEventGetIntegerValueField(event, KEYCODE));
      const flags = eventFlags(event);
      const down = type === KEY_DOWN;
      const command = (flags & CMD) !== 0n;
      const extra = (flags & (SHIFT | ALT | CTRL)) !== 0n;
      if (code === V_CODE && (chord || (!open && down && command && !extra && settings.on && !dialogOpen))) {
        if (down && !chord) {
          chord = true;
          pending = true;
          downAt = Date.now();
          return drop(event);
        }
        if (down) return drop(event);
        const wasOpen = open;
        const skip = cancelled;
        chord = false;
        pending = false;
        cancelled = false;
        if (!skip) {
          if (wasOpen) setImmediate(() => finish(true));
          else setImmediate(sendCommandV);
        }
        return drop(event);
      }
      if (open && down && code === ESC_CODE) {
        cancelled = true;
        setImmediate(() => finish(false));
        return drop(event);
      }
    } catch { /* let the key through */ }
    return event;
  }, koffi.pointer(Tap));

  mouseCallback = koffi.register((proxy, type, event) => {
    try {
      if (type === TAP_TIMEOUT || type === 0xFFFFFFFF) {
        if (mouseTap) tapNative.CGEventTapEnable(mouseTap, true);
        return event;
      }
      if ((type === LEFT_UP || type === RIGHT_UP || type === OTHER_UP) && swallowMouseUp) {
        swallowMouseUp = false;
        return null;
      }
      if (!open || (type !== LEFT_DOWN && type !== RIGHT_DOWN && type !== OTHER_DOWN)) return event;
      const cursor = screen.getCursorScreenPoint();
      if (locate(cursor, false) === "outside") return event;
      swallowMouseUp = true;
      const picked = { x: cursor.x, y: cursor.y };
      if (type === LEFT_DOWN) setImmediate(() => pickAt(picked));
      else setImmediate(() => { cancelled = true; finish(false); });
      return null;
    } catch { /* let the click through */ }
    return event;
  }, koffi.pointer(Tap));

  tapNative.ready = true;
}

function addTapToRunLoop(port) {
  const source = tapNative.CFMachPortCreateRunLoopSource(null, port, 0);
  const loop = tapNative.CFRunLoopGetMain();
  // symbol() is the address of the exported pointer. CFRunLoop needs the CFString it points to.
  const common = koffi.decode(tapNative.cf.symbol("kCFRunLoopCommonModes", "void*"), "void*");
  const normal = koffi.decode(tapNative.cf.symbol("kCFRunLoopDefaultMode", "void*"), "void*");
  tapNative.CFRunLoopAddSource(loop, source, common);
  tapNative.CFRunLoopAddSource(loop, source, normal);
  return source;
}

function installTap() {
  if (tap) return true;
  initTapNative();
  const mask = (1 << KEY_DOWN) | (1 << KEY_UP);
  tap = tapNative.CGEventTapCreate(1, 0, 0, mask, tapCallback, null);
  if (!tap) return false;
  if (!tapSource) tapSource = addTapToRunLoop(tap);
  tapNative.CGEventTapEnable(tap, true);
  return true;
}

function installMouseTap() {
  if (mouseTap) return true;
  initTapNative();
  const mask = (1 << LEFT_DOWN) | (1 << LEFT_UP) | (1 << RIGHT_DOWN) | (1 << RIGHT_UP) | (1 << OTHER_DOWN) | (1 << OTHER_UP);
  mouseTap = tapNative.CGEventTapCreate(1, 0, 0, mask, mouseCallback, null);
  if (!mouseTap) {
    logLine("mouse tap was not created");
    return false;
  }
  addTapToRunLoop(mouseTap);
  tapNative.CGEventTapEnable(mouseTap, true);
  logLine("mouse tap on");
  return true;
}

function tryHookKeyboard() {
  if (tap) {
    if (!mouseTap) installMouseTap();
    return true;
  }
  const state = permissionState();
  const line = `accessibility=${state.accessibility} inputMonitoring=${state.inputMonitoring}`;
  if (line !== lastPermissionLog) {
    lastPermissionLog = line;
    logLine(`permissions ${line}`);
  }
  try {
    const hooked = installTap();
    if (hooked) {
      settings.permissionHintDismissed = false;
      saveSettings();
      logLine("keyboard tap on");
      installMouseTap();
    } else if (!installTapFailLogged) {
      installTapFailLogged = true;
      logLine("keyboard tap was not created");
    }
    return hooked;
  } catch (error) {
    logLine("keyboard tap failed: " + (error && error.message || error));
    return false;
  }
}

function preview(text) {
  const line = String(text).replace(/\s+/g, " ").trim();
  return line.length > 48 ? line.slice(0, 48) + "…" : line;
}

function cardFor(section) {
  if (!section) return null;
  if (section.id === "plain") {
    const text = section.text;
    return { title: "Plain text", meta: text.length + " characters, no formatting", body: text.slice(0, 500) };
  }
  if (section.id === "list") {
    const items = section.text.split("\n").filter(Boolean);
    return { title: "As a list", meta: items.length + (items.length === 1 ? " item" : " items") + " · one bullet per line", body: items.slice(0, 8).join("\n") };
  }
  if (section.id === "table") {
    const rows = section.text.split("\n").filter(Boolean);
    const cols = rows[0] ? rows[0].split("\t").length : 0;
    const body = rows.slice(0, 6).map((row) => row.split("\t").join("  ")).join("\n");
    return { title: "As a table", meta: rows.length + " rows × " + cols + " columns", body };
  }
  return null;
}

let panelsAbove = false;
let panelGap = 154;
let updateGlass;
let isManualLoginItem;
let nativeGlass = false;
try {
  const library = app.isPackaged ? path.join(process.resourcesPath, "WheelGlass.dylib")
    : path.join(__dirname, "../dist/native/WheelGlass.dylib");
  const native = koffi.load(library);
  updateGlass = native.func("int updateWheelGlass(void *view, int count, double frost, double centerY)");
  isManualLoginItem = native.func("int isManualLoginItem(void)");
} catch { /* The canvas also supports systems without AppKit glass. */ }

function pushWheel() {
  if (!wheel || wheel.isDestroyed()) return;
  const aimed = aim >= 0 ? sections[aim] : null;
  const row = Math.max(historyRow, 0);
  let pill = "Paste";
  if (aimed && aimed.id === "history" && history.items.length) pill = (row + 1) + " / " + history.items.length;
  else if (aimed) pill = aimed.label;
  wheel.webContents.send("wheel", {
    nativeGlass, centerY: DISK.cy, panelsAbove, panelGap,
    sections: sections.map((item) => ({ id: item.id, label: item.label })),
    aim,
    accent: "#" + settings.accent,
    opacity: settings.opacity,
    history: history.items.map(preview),
    row,
    pill,
    card: aimed && aimed.id !== "history" ? cardFor(aimed) : null,
  });
}

function setAim(next) {
  if (next === aim) return;
  aim = next;
  if (aim >= 0 && sections[aim] && sections[aim].id === "history") {
    if (historyRow < 0) historyRow = 0;
  } else historyRow = -1;
  pushWheel();
}

function setWheelCapture(on) {
  if (!wheel || wheel.isDestroyed() || wheelCapturing === on) return;
  wheelCapturing = on;
  if (on) wheel.setIgnoreMouseEvents(false);
  else wheel.setIgnoreMouseEvents(true, { forward: true });
}

function locate(cursor, apply) {
  if (!wheel || wheel.isDestroyed()) return "outside";
  const bounds = wheel.getBounds();
  const x = cursor.x - bounds.x;
  const y = cursor.y - bounds.y;
  const dx = x - DISK.cx;
  const dy = y - DISK.cy;
  const dist = Math.hypot(dx, dy);
  const count = sections.length;
  const historyIndex = sections.findIndex((item) => item.id === "history");
  const card = cardFor(sections[aim]);
  const historyOpen = historyIndex >= 0 && aim === historyIndex && history.items.length;
  const height = historyOpen ? 36 + 22 * history.items.length :
    card ? 52 + 18 * Math.min(8, card.body.split("\n").length) : 28;
  const menuTop = panelsAbove ? DISK.cy - panelGap - height : DISK.cy + panelGap;
  const rowY = y - (menuTop + 28);
  const onHistoryRow = historyIndex >= 0 && aim === historyIndex && history.items.length && x >= 48 && x <= 372 && rowY >= 0 && rowY <= 22 * history.items.length;
  if (onHistoryRow) {
    const row = Math.min(history.items.length - 1, Math.floor(rowY / 22));
    if (apply) {
      if (aim !== historyIndex) setAim(historyIndex);
      if (row !== historyRow) { historyRow = row; pushWheel(); }
    }
    return "history";
  }
  if (count && dist <= DISK.inner) {
    if (apply) setAim(-1);
    return "center";
  }
  for (let i = 0; i < count; i++) {
    const angle = -Math.PI / 2 + i * 2 * Math.PI / count;
    if (Math.hypot(dx - 92 * Math.cos(angle), dy - 92 * Math.sin(angle)) <= 46) {
      if (apply) setAim(i);
      return "section";
    }
  }
  if (aim >= 0 && sections[aim] && x >= 24 && x <= 396 && y >= menuTop) {
    if (y <= menuTop + height) return sections[aim].id === "history" ? "history" : "card";
  }
  return "outside";
}

function pointerOverWheel(cursor) {
  return locate(cursor, false) !== "outside";
}

function placeWheel() {
  const cursor = screen.getCursorScreenPoint();
  const area = screen.getDisplayNearestPoint(cursor).workArea;
  const width = 420;
  const centers = sections.map((_, i) => -92 * Math.cos(i * 2 * Math.PI / sections.length));
  const top = 50 - Math.min(...centers);
  const bottom = Math.max(18, 50 + Math.max(...centers));
  const panelHeight = Math.max(28, ...sections.map(section => {
    const card = cardFor(section);
    if (card) return 52 + 18 * Math.min(8, card.body.split("\n").length);
    return 36 + 22 * history.items.length;
  }));
  const below = area.y + area.height - cursor.y;
  panelsAbove = below < bottom + 16 + panelHeight && cursor.y - area.y > below;
  panelGap = (panelsAbove ? top : bottom) + 12;
  const upper = Math.ceil(top + (panelsAbove ? panelHeight + 16 : 0));
  const lower = Math.ceil(bottom + (panelsAbove ? 0 : panelHeight + 16));
  const cx = Math.min(Math.max(cursor.x, area.x + width / 2), area.x + area.width - width / 2);
  const cy = Math.min(Math.max(cursor.y, area.y + upper), area.y + area.height - lower);
  DISK.cy = upper;
  wheel.setBounds({ x: Math.round(cx - 210), y: Math.round(cy - upper), width, height: upper + lower });

}

function showWheel() {
  const text = clipboard.readText();
  sections = sectionsFor(text, settings, history);
  if (!sections.length) {
    pending = false;
    return;
  }
  pending = false;
  open = true;
  aim = -1;
  historyRow = -1;
  placeWheel();
  nativeGlass = !!updateGlass?.(koffi.decode(wheel.getNativeWindowHandle(), "void *"), sections.length, (settings.opacity - 1) / 99, DISK.cy);
  wheel.showInactive();
  pushWheel();
  setWheelCapture(pointerOverWheel(screen.getCursorScreenPoint()));
}

function chosenText() {
  if (aim < 0 || !sections[aim]) return null;
  if (sections[aim].id === "history") return history.items[Math.max(historyRow, 0)] || null;
  return sections[aim].text;
}

function pasteOriginal(how) {
  logLine("pasted original" + (how === "click" ? ", by click" : ""));
  if (global.sendCommandV) global.sendCommandV();
}

function pasteText(text, how) {
  suspended = true;
  const previous = clipboard.readText();
  clipboard.writeText(text);
  if (global.sendCommandV) global.sendCommandV();
  logLine("pasted " + text.length + " characters" + (how === "click" ? ", by click" : ""));
  setTimeout(() => {
    clipboard.writeText(previous);
    lastClip = previous;
    suspended = false;
  }, 180);
}

let wheelReleaseHold = 0;

function hideWheelNow() {
  wheelReleaseHold = 0;
  setWheelCapture(false);
  if (wheel && !wheel.isDestroyed()) wheel.hide();
}

function finish(paste, how) {
  if (!open) return;
  const original = paste && aim < 0;
  const text = paste && !original ? chosenText() : null;
  const holdRelease = how === "click" && !swallowMouseUp;
  open = false;
  pending = false;
  aim = -1;
  historyRow = -1;
  if (holdRelease) {
    const token = ++wheelReleaseHold;
    setWheelCapture(true);
    setTimeout(() => { if (wheelReleaseHold === token) hideWheelNow(); }, 700);
  } else hideWheelNow();
  if (original) pasteOriginal(how);
  else if (text) pasteText(text, how);
}

function pickAt(cursor) {
  if (!open) return;
  cancelled = true;
  locate(cursor, true);
  finish(true, "click");
}

function track() {
  if (!open || !wheel || wheel.isDestroyed()) return;
  const cursor = screen.getCursorScreenPoint();
  const zone = locate(cursor, true);
  setWheelCapture(zone !== "outside");
}

function noteClip() {
  if (suspended || open || pending) return;
  const text = clipboard.readText();
  if (text && text !== lastClip) {
    lastClip = text;
    history.note(text);
  }
}

function openDialog(kind, value) {
  return new Promise((resolve) => {
    let settled = false;
    const done = (result) => {
      if (settled) return;
      settled = true;
      dialogOpen = false;
      resolve(result);
    };
    dialogOpen = true;
    const win = new BrowserWindow({
      width: kind === "color" ? 380 : 360,
      height: kind === "color" ? 520 : 240,
      resizable: false,
      minimizable: false,
      maximizable: false,
      fullscreenable: false,
      title: kind === "color" ? "Section color" : "Section Transparency",
      backgroundColor: "#171717",
      webPreferences: {
        preload: path.join(__dirname, "preload.js"),
        contextIsolation: true,
        nodeIntegration: false,
      },
    });
    ipcMain.once("dialog-result", (_event, result) => {
      done(result);
      if (!win.isDestroyed()) win.close();
    });
    win.on("closed", () => done(null));
    win.loadFile(path.join(__dirname, "panel.html"), { query: { kind } });
    win.webContents.once("did-finish-load", () => win.webContents.send("dialog-init", value));
    win.show();
  });
}

async function pickColor() {
  const chosen = await openDialog("color", settings.accent);
  if (typeof chosen === "string" && /^[0-9A-F]{6}$/.test(chosen)) {
    settings.accent = chosen;
    saveSettings();
  }
}

async function pickTransparency() {
  const chosen = await openDialog("transparency", settings.opacity);
  const value = Number(chosen);
  if (value >= 1 && value <= 100) {
    settings.opacity = value;
    saveSettings();
  }
}

function buildMenu() {
  const hold = [200, 300, 400, 500, 700].map((ms) => ({
    label: ms === 300 ? ms + " ms (default)" : ms + " ms",
    type: "checkbox",
    checked: settings.holdMs === ms,
    click: () => { settings.holdMs = ms; saveSettings(); },
  }));
  const section = (label, key) => ({
    label,
    type: "checkbox",
    checked: settings[key] !== false,
    click: () => { settings[key] = settings[key] === false; saveSettings(); },
  });
  return Menu.buildFromTemplate([
    { label: "CtrlWheel, Duneholy", enabled: false },
    { label: tap ? "Keyboard hook: on" : "Keyboard hook: off", enabled: false },
    { label: settings.on ? "On" : "Off", type: "checkbox", checked: !!settings.on, click: () => { settings.on = !settings.on; saveSettings(); } },
    { label: "Hold for", submenu: hold },
    { label: "Sections", submenu: [
      section("As a table", "table"),
      section("Plain text", "plain"),
      section("As a list", "list"),
      section("Recent copies", "recent"),
    ] },
    { label: "Section color…", click: () => pickColor() },
    { label: "Section Transparency…", click: () => pickTransparency() },
    { type: "separator" },
    { label: "Permissions", submenu: [
      {
        label: "Launch at startup: " + (app.getLoginItemSettings().openAtLogin || isManualLoginItem?.() ? "Enabled" : "Disabled"),
        click: () => shell.openExternal("x-apple.systempreferences:com.apple.LoginItems-Settings.extension"),
      },
      { label: "Device management & data access", click: () => shell.openExternal("x-apple.systempreferences:com.apple.settings.PrivacySecurity.extension?Privacy_Accessibility") },
      { label: "Input Monitoring", click: () => shell.openExternal("x-apple.systempreferences:com.apple.settings.PrivacySecurity.extension?Privacy_ListenEvent") },
      { label: "Request macOS prompts once", click: () => requestMissingPermissions() },
      { label: "Retry keyboard hook", click: () => tryHookKeyboard() },
    ] },
    { type: "separator" },
    { label: "Quit CtrlWheel", click: () => app.quit() },
  ]);
}

function askForPermission(state = permissionState()) {
  if (permissionDialogShown || tap || settings.permissionHintDismissed) return;
  permissionDialogShown = true;
  dialogOpen = true;
  const missing = permissionSummary(state);
  const list = missing.length
    ? missing.map((item) => "• " + item).join("\n")
    : "• Device management & data access / Управление устройством и доступ к данным\n• Input Monitoring / Мониторинг ввода";
  dialog.showMessageBox({
    type: "warning",
    message: "CtrlWheel needs access to Command+V.",
    detail: "System Settings → Privacy & Security:\n" + list + "\n\nThere is no separate \"Universal Access\" item on recent macOS: use \"Device management & data access\".\nTurn CtrlWheel on in both places (after reinstall, toggle off and on). Tray → Permissions → Retry keyboard hook.",
    buttons: ["Open Settings", "Later"],
  }).then(({ response }) => {
    dialogOpen = false;
    settings.permissionHintDismissed = true;
    saveSettings();
    if (response === 0) openPrivacySettings(permissionState());
  });
}

ipcMain.on("wheel-release", () => {
  if (open || !wheelReleaseHold) return;
  hideWheelNow();
});

ipcMain.on("wheel-pick", (_event, point) => {
  if (!open || !wheel || wheel.isDestroyed() || !point) return;
  const bounds = wheel.getBounds();
  const cursor = { x: bounds.x + Number(point.x), y: bounds.y + Number(point.y) };
  if (locate(cursor, false) === "outside") return;
  if (Number(point.button) !== 0) {
    cancelled = true;
    finish(false);
    return;
  }
  pickAt(cursor);
});

app.whenReady().then(() => {
  settings = loadSettings();
  if (runningUnderRosetta()) {
    logLine("refusing Intel build under Rosetta");
    dialog.showMessageBox({
      type: "warning",
      message: "This Mac needs the Apple Silicon build.",
      detail: "Эта копия собрана для Intel и запущена через Rosetta. Она не видит Command+V, поэтому текст вставляется как раньше, много раз.\n\nСкачайте CtrlWheel-" + app.getVersion() + ".dmg, запустите Install CtrlWheel.command и откройте уже эту копию.",
      buttons: ["OK"],
    }).then(() => app.quit());
    return;
  }
  if (app.dock) app.dock.hide();
  wheel = new BrowserWindow({
    width: 420,
    height: 640,
    show: false,
    frame: false,
    transparent: true,
    resizable: false,
    movable: false,
    focusable: false,
    skipTaskbar: true,
    hasShadow: false,
    type: "panel",
    webPreferences: {
      preload: path.join(__dirname, "preload.js"),
      contextIsolation: true,
      nodeIntegration: false,
      backgroundThrottling: false,
    },
  });
  wheel.setIgnoreMouseEvents(true, { forward: true });
  wheel.setAlwaysOnTop(true, "screen-saver");
  wheel.setVisibleOnAllWorkspaces(true, { visibleOnFullScreen: true });
  wheel.loadFile(path.join(__dirname, "wheel.html"));

  const icon = nativeImage.createFromPath(path.join(__dirname, "icon.png"));
  tray = new Tray(icon.resize({ width: 18, height: 18 }));
  tray.setToolTip("CtrlWheel, Duneholy");
  const pop = () => tray.popUpContextMenu(buildMenu());
  tray.on("click", pop);
  tray.on("right-click", pop);

  const hooked = tryHookKeyboard();
  if (!hooked) askForPermission();
  setInterval(() => {
    if (!tap && tryHookKeyboard()) permissionDialogShown = false;
  }, 2000);
  setInterval(() => {
    if (pending && !open && Date.now() - downAt >= settings.holdMs) showWheel();
    if (open) track();
    noteClip();
  }, 30);
});
