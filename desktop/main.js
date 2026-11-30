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
  on: true, holdMs: 300, plain: true, list: true, recent: true, table: true, accent: "314B8E", opacity: 10,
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
  data.opacity = Math.min(100, Math.max(10, Number(data.opacity) || 10));
  return data;
}

function saveSettings() {
  fs.mkdirSync(path.dirname(settingsPath()), { recursive: true });
  fs.writeFileSync(settingsPath(), JSON.stringify(settings, null, 2));
}

function logLine(line) {
  try {
    const file = path.join(app.getPath("userData"), "ctrl_v4.log");
    fs.mkdirSync(path.dirname(file), { recursive: true });
    fs.appendFileSync(file, new Date().toISOString() + "  " + line + "\n");
  } catch { /* the log is optional */ }
}

function runningUnderRosetta() {
  try {
    return execFileSync("/usr/sbin/sysctl", ["-n", "sysctl.proc_translated"], { encoding: "utf8" }).trim() === "1";
  } catch { return false; }
}

function installTap() {
  const cg = koffi.load("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics");
  const cf = koffi.load("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation");
  const Tap = koffi.proto("void *Tap(void *proxy, uint32 type, void *event, void *refcon)");
  const CGEventTapCreate = cg.func("void *CGEventTapCreate(uint32 tap, uint32 place, uint32 options, uint64 mask, Tap *callback, void *refcon)");
  const CGEventTapEnable = cg.func("void CGEventTapEnable(void *tap, bool enable)");
  const CGEventGetIntegerValueField = cg.func("int64 CGEventGetIntegerValueField(void *event, uint32 field)");
  const CGEventGetFlags = cg.func("uint64 CGEventGetFlags(void *event)");
  const CGEventCreateKeyboardEvent = cg.func("void *CGEventCreateKeyboardEvent(void *source, uint16 key, bool down)");
  const CGEventSetFlags = cg.func("void CGEventSetFlags(void *event, uint64 flags)");
  const CGEventSetIntegerValueField = cg.func("void CGEventSetIntegerValueField(void *event, uint32 field, int64 value)");
  const CGEventPost = cg.func("void CGEventPost(uint32 tap, void *event)");
  const CFMachPortCreateRunLoopSource = cf.func("void *CFMachPortCreateRunLoopSource(void *alloc, void *port, int64 order)");
  const CFRunLoopGetMain = cf.func("void *CFRunLoopGetMain()");
  const CFRunLoopAddSource = cf.func("void CFRunLoopAddSource(void *loop, void *source, void *mode)");
  const CFStringCreateWithCString = cf.func("void *CFStringCreateWithCString(void *alloc, str text, uint32 encoding)");
  const CFRelease = cf.func("void CFRelease(void *item)");
  try { cg.func("bool CGRequestListenEventAccess()")(); } catch { /* macOS before 10.15 */ }
  try { systemPreferences.isTrustedAccessibilityClient(true); } catch { /* older macOS */ }

  // Posted downstream of the session tap, so the paste is not seen again and cannot loop.
  const ANNOTATED = 2;
  function sendCommandV() {
    for (const down of [true, false]) {
      const event = CGEventCreateKeyboardEvent(null, V_CODE, down);
      CGEventSetFlags(event, CMD);
      CGEventSetIntegerValueField(event, USER_DATA, MARK);
      CGEventPost(ANNOTATED, event);
      CFRelease(event);
    }
  }
  global.sendCommandV = sendCommandV;

  function eventFlags(event) {
    const raw = CGEventGetFlags(event);
    return typeof raw === "bigint" ? raw : BigInt(raw);
  }

  function drop(event) {
    try {
      CGEventSetFlags(event, 0n);
      CGEventSetIntegerValueField(event, KEYCODE, 0xFF);
    } catch { /* returning null still drops it when the tap is active */ }
    return null;
  }

  tapCallback = koffi.register((proxy, type, event) => {
    try {
      if (type === TAP_TIMEOUT || type === 0xFFFFFFFF) {
        if (tap) CGEventTapEnable(tap, true);
        return event;
      }
      if (Number(CGEventGetIntegerValueField(event, USER_DATA)) === MARK) return event;
      const code = Number(CGEventGetIntegerValueField(event, KEYCODE));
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

  // Key down and key up. A number, not a BigInt: a zero mask would create a tap that never fires.
  const mask = (1 << KEY_DOWN) | (1 << KEY_UP);
  tap = CGEventTapCreate(1, 0, 0, mask, tapCallback, null);
  if (!tap) return false;
  tapSource = CFMachPortCreateRunLoopSource(null, tap, 0);
  const loop = CFRunLoopGetMain();
  const addMode = (symbol, name) => {
    let mode = null;
    try { mode = cf.symbol(symbol, "void*"); } catch { mode = null; }
    if (!mode) mode = CFStringCreateWithCString(null, name, 0x08000100);
    CFRunLoopAddSource(loop, tapSource, mode);
  };
  addMode("kCFRunLoopDefaultMode", "kCFRunLoopDefaultMode");
  addMode("kCFRunLoopCommonModes", "kCFRunLoopCommonModes");
  CGEventTapEnable(tap, true);
  return true;
}

function preview(text) {
  const line = String(text).replace(/\s+/g, " ").trim();
  return line.length > 48 ? line.slice(0, 48) + "…" : line;
}

function pushWheel() {
  if (!wheel || wheel.isDestroyed()) return;
  wheel.webContents.send("wheel", {
    sections: sections.map((item) => ({ id: item.id, label: item.label })),
    aim,
    accent: "#" + settings.accent,
    opacity: settings.opacity,
    history: history.items.map(preview),
    row: Math.max(historyRow, 0),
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

function placeWheel() {
  const cursor = screen.getCursorScreenPoint();
  const area = screen.getDisplayNearestPoint(cursor).workArea;
  const width = 420;
  const height = 640;
  const cx = Math.min(Math.max(cursor.x, area.x + width / 2), area.x + area.width - width / 2);
  const cy = Math.min(Math.max(cursor.y, area.y + 184), area.y + area.height - (height - 180));
  wheel.setBounds({ x: Math.round(cx - 210), y: Math.round(cy - 180), width, height });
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
  wheel.showInactive();
  pushWheel();
}

function chosenText() {
  if (aim < 0 || !sections[aim]) return null;
  if (sections[aim].id === "history") return history.items[Math.max(historyRow, 0)] || null;
  return sections[aim].text;
}

function finish(paste) {
  const text = paste ? chosenText() : null;
  open = false;
  pending = false;
  aim = -1;
  if (wheel && !wheel.isDestroyed()) wheel.hide();
  if (!text) return;
  suspended = true;
  const previous = clipboard.readText();
  clipboard.writeText(text);
  global.sendCommandV();
  setTimeout(() => {
    clipboard.writeText(previous);
    lastClip = previous;
    suspended = false;
  }, 180);
}

function track() {
  if (!open || !wheel || wheel.isDestroyed()) return;
  const cursor = screen.getCursorScreenPoint();
  const bounds = wheel.getBounds();
  const dx = cursor.x - (bounds.x + 210);
  const dy = cursor.y - (bounds.y + 180);
  const dist = Math.hypot(dx, dy);
  const count = sections.length;
  if (!count || dist < 30) { setAim(-1); return; }
  const localX = cursor.x - bounds.x;
  const rowY = cursor.y - (bounds.y + 180 + 128 + 16 + 28);
  const historyIndex = sections.findIndex((item) => item.id === "history");
  if (historyIndex >= 0 && history.items.length && localX >= 48 && localX <= 372 && rowY >= 0 && rowY <= 22 * history.items.length) {
    const row = Math.min(history.items.length - 1, Math.floor(rowY / 22));
    if (aim !== historyIndex) setAim(historyIndex);
    if (row !== historyRow) { historyRow = row; pushWheel(); }
    return;
  }
  const span = 360 / count;
  let rel = (Math.atan2(dy, dx) * 180 / Math.PI + 90 + span / 2) % 360;
  if (rel < 0) rel += 360;
  const next = Math.floor(rel / span) % count;
  if (aim >= 0 && sections[aim] && sections[aim].id === "history") {
    const onOtherLabel = next !== aim && dist >= 40 && dist <= 95;
    const towardMenu = dy > 30 && Math.abs(dx) < 220;
    if (towardMenu && !onOtherLabel) return;
  }
  setAim(next);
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
  if (value >= 10 && value <= 100) {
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
    { label: settings.on ? "Hold Command+V a moment longer" : "Off: Command+V is left alone", enabled: false },
    { label: "On", type: "checkbox", checked: !!settings.on, click: () => { settings.on = !settings.on; saveSettings(); } },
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
    { label: "Quit ctrl_v4", click: () => app.quit() },
  ]);
}

function askForPermission() {
  try { systemPreferences.isTrustedAccessibilityClient(true); } catch { /* older macOS */ }
  dialog.showMessageBox({
    type: "warning",
    message: "ctrl_v4 needs permission to see Command+V.",
    detail: "System Settings, Privacy & Security: enable ctrl_v4 under Input Monitoring and under Accessibility. Then quit ctrl_v4 and open it again. A copy still running does not receive the permission.",
    buttons: ["Open Settings", "Quit"],
  }).then(({ response }) => {
    if (response === 0) {
      shell.openExternal("x-apple.systempreferences:com.apple.settings.PrivacySecurity.extension?Privacy_ListenEvent");
    }
    app.quit();
  });
}

app.whenReady().then(() => {
  settings = loadSettings();
  if (runningUnderRosetta()) {
    logLine("refusing Intel build under Rosetta");
    dialog.showMessageBox({
      type: "warning",
      message: "This Mac needs the Apple Silicon build.",
      detail: "Эта копия собрана для Intel и запущена через Rosetta. Она не видит Command+V, поэтому текст вставляется как раньше, много раз.\n\nСкачайте ctrl_v4-" + app.getVersion() + "-arm64.dmg, запустите Install ctrl_v4.command и откройте уже эту копию.",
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
  wheel.setIgnoreMouseEvents(true);
  wheel.setAlwaysOnTop(true, "screen-saver");
  wheel.setVisibleOnAllWorkspaces(true, { visibleOnFullScreen: true });
  wheel.loadFile(path.join(__dirname, "wheel.html"));

  const icon = nativeImage.createFromPath(path.join(__dirname, "icon.png"));
  tray = new Tray(icon.resize({ width: 18, height: 18 }));
  tray.setToolTip("ctrl_v4");
  const pop = () => tray.popUpContextMenu(buildMenu());
  tray.on("click", pop);
  tray.on("right-click", pop);

  let hooked = false;
  try { hooked = installTap(); }
  catch (error) {
    logLine("keyboard tap failed: " + (error && error.message || error));
    dialog.showErrorBox("ctrl_v4", String(error && error.stack || error));
    app.quit();
    return;
  }
  logLine(hooked ? "keyboard tap on" : "keyboard tap was not created");
  if (!hooked) askForPermission();
  setInterval(() => {
    if (pending && !open && Date.now() - downAt >= settings.holdMs) showWheel();
    if (open) track();
    noteClip();
  }, 30);
});
