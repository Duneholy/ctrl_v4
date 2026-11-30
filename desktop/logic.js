/** Sections, the last 10 copies, and the saved highlight color. No network. */

const CAP = 10;
const BULLET = /^\s*(?:[-*•·–—▪◦○●]|\d{1,3}[.)]|[a-zA-Z][.)])\s+/;

function listItems(text) {
  return String(text).replace(/\r\n/g, "\n").replace(/\r/g, "\n").split("\n")
    .map((line) => line.replace(BULLET, "").trim())
    .filter(Boolean);
}

function asList(text) {
  return listItems(text).map((item) => "• " + item).join("\n");
}

function parseTable(text) {
  const lines = String(text).replace(/\r\n/g, "\n").replace(/\r/g, "\n").split("\n").filter((line) => line.trim());
  if (lines.length < 2) return null;
  let rows;
  if (lines.every((line) => line.includes("\t"))) rows = lines.map((line) => line.split("\t"));
  else if (lines.every((line) => line.split(",").length > 1) && lines.every((line) => !line.includes("\t"))) {
    rows = lines.map((line) => line.split(","));
  } else {
    rows = lines.map((line) => line.trim().split(/\s{2,}/));
    if (rows.some((row) => row.length < 2)) return null;
  }
  const width = rows[0].length;
  if (width < 2 || rows.some((row) => row.length !== width)) return null;
  return rows;
}

function asTable(rows) {
  return rows.map((row) => row.map((cell) => cell.trim()).join("\t")).join("\n");
}

class History {
  constructor() { this.items = []; }
  note(text) {
    text = String(text).replace(/\r\n/g, "\n").replace(/\r/g, "\n");
    if (!text.trim()) return;
    if (text.length > 200000) text = text.slice(0, 200000);
    const at = this.items.indexOf(text);
    if (at >= 0) this.items.splice(at, 1);
    this.items.unshift(text);
    if (this.items.length > CAP) this.items.length = CAP;
  }
}

function sectionsFor(text, settings, history) {
  const found = [];
  if (String(text).trim()) {
    const rows = settings.table !== false ? parseTable(text) : null;
    if (rows) found.push({ id: "table", label: "As a table", text: asTable(rows) });
    if (settings.plain !== false) found.push({ id: "plain", label: "Plain text", text });
    if (settings.list !== false && listItems(text).length) found.push({ id: "list", label: "As a list", text: asList(text) });
  }
  if (settings.recent !== false && history.items.length) found.push({ id: "history", label: "Recent", text: history.items[0] });
  return found;
}

function sectionAt(dx, dy, count, inner = 50) {
  if (count <= 0 || Math.hypot(dx, dy) < inner * 0.6) return -1;
  const span = 360 / count;
  let angle = (Math.atan2(dy, dx) * 180 / Math.PI + 90) % 360;
  if (angle < 0) angle += 360;
  return Math.floor((angle + span / 2) % 360 / span) % count;
}

function hexRgb(value) {
  const hex = String(value || "").trim().replace(/^#/, "");
  return [parseInt(hex.slice(0, 2), 16), parseInt(hex.slice(2, 4), 16), parseInt(hex.slice(4, 6), 16)];
}

module.exports = { History, asList, hexRgb, listItems, parseTable, sectionAt, sectionsFor };
