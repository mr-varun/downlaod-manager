// The touchpad and keyboard. app.js has the connection: send() is from there.
"use strict";
const $ = (id) => document.getElementById(id);
const saved = (name, fallback) => { try { return localStorage.getItem(name) ?? fallback; } catch { return fallback; } };
const save = (name, value) => { try { localStorage.setItem(name, value); } catch {} };

// ---------------------------------------------------------------- Dev Pad or mouse + keyboard

let tool = saved("tool", "devpad"), toolsOn = [];

function showTools(on) {
  toolsOn = on;
  const used = on.includes(tool) ? tool : on[0];
  $("pages").hidden = $("tabs").hidden = used !== "devpad";
  $("mouse").hidden = $("panels").hidden = used !== "input";
  $("tools").hidden = on.length < 2;
  for (const b of $("tools").children) b.classList.toggle("on", b.dataset.tool === used);
  if (used !== "input") { $("live").blur(); letGo(); }
  watchPc();
}

// ---------------------------------------------------------------- keys

const KEYS = [
  { n: "Esc", k: "esc" }, { n: "Tab", k: "tab" }, { n: "Del", k: "del", r: 1 }, { n: "Home", k: "home" }, { n: "↑", k: "up", r: 1 }, { n: "End", k: "end" },
  { n: "Ctrl", mod: "ctrl" }, { n: "Shift", mod: "shift" }, { n: "⌫", k: "back", r: 1 }, { n: "←", k: "left", r: 1 }, { n: "↓", k: "down", r: 1 }, { n: "→", k: "right", r: 1 },
  { n: "Alt", mod: "alt" }, { n: "Win", mod: "win" }, { n: "Enter", k: "enter" }, { n: "Space", k: "space", r: 1 }, { n: "PgUp", k: "pgup", r: 1 }, { n: "PgDn", k: "pgdn", r: 1 },
  { n: "Copy", k: "c", m: ["ctrl"] }, { n: "Paste", k: "v", m: ["ctrl"] }, { n: "Undo", k: "z", m: ["ctrl"] }, { n: "Start", k: "win" }, { n: "Switch", k: "tab", m: ["ctrl", "alt"] }, { n: "Desktop", k: "d", m: ["win"] },
];
const FKEYS = [
  { n: "F1", k: "f1" }, { n: "F2", k: "f2" }, { n: "F3", k: "f3" }, { n: "F4", k: "f4" }, { n: "F5", k: "f5" }, { n: "F6", k: "f6" },
  { n: "F7", k: "f7" }, { n: "F8", k: "f8" }, { n: "F9", k: "f9" }, { n: "F10", k: "f10" }, { n: "F11", k: "f11" }, { n: "F12", k: "f12" },
  { n: "Ctrl", mod: "ctrl" }, { n: "Shift", mod: "shift" }, { n: "Alt", mod: "alt" }, { n: "Win", mod: "win" }, { n: "PrtSc", k: "print" }, { n: "Ins", k: "ins" },
  { n: "Cut", k: "x", m: ["ctrl"] }, { n: "All", k: "a", m: ["ctrl"] }, { n: "Save", k: "s", m: ["ctrl"] }, { n: "Find", k: "f", m: ["ctrl"] }, { n: "Menu", k: "menu" }, { n: "Close", k: "f4", m: ["alt"] },
];
const MEDIA = [
  { n: "Previous", k: "prev" }, { n: "Play / pause", k: "play" }, { n: "Next", k: "next" },
  { n: "Mute", k: "mute" }, { n: "Volume −", k: "voldown", r: 1 }, { n: "Volume +", k: "volup", r: 1 },
];
const STRIP = [
  { n: "Esc", k: "esc" }, { n: "Tab", k: "tab" }, { n: "Ctrl", mod: "ctrl" }, { n: "Alt", mod: "alt" }, { n: "Shift", mod: "shift" }, { n: "Win", mod: "win" },
  { n: "←", k: "left", r: 1 }, { n: "↑", k: "up", r: 1 }, { n: "↓", k: "down", r: 1 }, { n: "→", k: "right", r: 1 },
];

// Ctrl, Alt, Shift and Win are really held down on the PC, so they also work with clicks and scrolling.
// Tap: held for the next key or click. Double tap: held until tapped again.
const mods = new Map(); // name -> "once" | "lock"
let modTime = 0;

function paintMods() {
  for (const b of document.querySelectorAll("[data-mod]")) {
    b.classList.toggle("on", mods.has(b.dataset.mod));
    b.classList.toggle("lock", mods.get(b.dataset.mod) === "lock");
    b.setAttribute("aria-pressed", mods.has(b.dataset.mod));
  }
}
function tapMod(name) {
  const now = Date.now(), quick = now - modTime < 350;
  modTime = now;
  if (!mods.has(name)) { mods.set(name, "once"); send({ t: "hold", k: name, down: true }); }
  else if (quick && mods.get(name) === "once") mods.set(name, "lock");
  else { mods.delete(name); send({ t: "hold", k: name, down: false }); }
  paintMods();
}
function used() { // a key or a click was sent: the ones held for one key are let go
  for (const [name, how] of [...mods]) if (how === "once") { mods.delete(name); send({ t: "hold", k: name, down: false }); }
  paintMods();
}
function press(k, m, n) {
  send(n > 1 ? { t: "key", k, mods: m || [], n } : { t: "key", k, mods: m || [] });
  used();
}

let repeating;
const stopRepeat = () => { clearTimeout(repeating); repeating = null; };

function keyButton(d) {
  const b = document.createElement("button");
  b.textContent = d.n;
  if (d.mod) b.dataset.mod = d.mod;
  // preventDefault keeps the phone's keyboard open while these are used.
  b.addEventListener("touchstart", (e) => {
    e.preventDefault();
    b.classList.add("down");
    if (d.mod) { tapMod(d.mod); return; }
    press(d.k, d.m);
    stopRepeat();
    if (d.r) { const again = () => { if (send({ t: "key", k: d.k, mods: [] })) repeating = setTimeout(again, 45); }; repeating = setTimeout(again, 420); }
  }, { passive: false });
  for (const end of ["touchend", "touchcancel"]) b.addEventListener(end, (e) => { if (e.cancelable) e.preventDefault(); b.classList.remove("down"); stopRepeat(); });
  return b;
}

const PANELS = [["Touchpad", null], ["Keys", KEYS], ["F keys", FKEYS], ["Media", MEDIA], ["Text", null]];
let panel = +saved("panel", 0) || 0;

function slider(label, name, fallback) {
  const l = document.createElement("label"), i = document.createElement("input");
  l.textContent = label;
  Object.assign(i, { type: "range", min: 0.4, max: 3, step: 0.1, value: saved(name, fallback) });
  i.oninput = () => save(name, i.value);
  l.append(i);
  return l;
}

function drawPanel() {
  const p = $("panel"), [name, keys] = PANELS[panel] || PANELS[0];
  p.className = name === "Media" ? "keys three" : keys ? "keys" : "";
  if (keys) p.replaceChildren(...keys.map(keyButton));
  else if (name === "Text") {
    const t = document.createElement("textarea"), row = document.createElement("div");
    t.placeholder = "Type or dictate here, then send it to the PC";
    t.value = draft;
    t.oninput = () => { draft = t.value; };
    t.onfocus = () => document.body.classList.add("writing");
    t.onblur = () => document.body.classList.remove("writing");
    const go = (label, enter) => {
      const b = document.createElement("button");
      b.textContent = label;
      b.onmousedown = (e) => e.preventDefault(); // keeps the phone's keyboard open
      b.onclick = () => {
        if (!t.value && !enter) return;
        if (!sendText(t.value)) { note("Not connected to the PC"); return; } // the text stays here
        if (enter) press("enter");
        t.value = draft = "";
      };
      return b;
    };
    row.append(go("Send", false), go("Send + Enter", true));
    p.className = "text";
    p.replaceChildren(t, row);
  } else {
    p.className = "speed";
    p.replaceChildren(slider("Pointer speed", "speed", 2), slider("Scroll speed", "scroll", 1));
  }
  [...$("panels").children].forEach((b, i) => b.classList.toggle("on", i === panel));
  paintMods();
}
let draft = "";

// ---------------------------------------------------------------- typing

const plain = (s) => s.replace(/[\u201c\u201d]/g, '"').replace(/[\u2018\u2019]/g, "'").replace(/\u2014/g, "--").replace(/\u2026/g, "...").replace(/\u00a0/g, " ").replace(/\u200b/g, "");

function sendText(s) {
  const letters = [...s];
  for (let i = 0; i < letters.length; i += 400) if (!send({ t: "text", s: letters.slice(i, i + 400).join("") })) return false;
  return true;
}

/** What to do on the PC when the text on the phone changed: how many letters to take back, and what to type. */
function difference(before, after) {
  const a = [...before], b = [...after];
  let i = 0;
  while (i < a.length && i < b.length && a[i] === b[i]) i++;
  return { back: a.length - i, text: b.slice(i).join("") };
}

// The hidden box always has one invisible letter in it, so Backspace on an empty box is noticed too.
const EMPTY = "\u200b";
let typed = "", composing = false;
function clearLive() { typed = ""; $("live").value = EMPTY; try { $("live").setSelectionRange(1, 1); } catch {} }

function onLive() {
  const live = $("live"), now = plain(live.value);
  let { back, text } = difference(typed, now);
  if (!live.value.includes(EMPTY) && !typed && !now) back = 1;
  typed = now;
  if (back) press("back", null, back);
  if (text && mods.size) for (const c of text) { if (c === "\n") press("enter"); else if (/^[a-z0-9;=,\-./`[\]\\']$/i.test(c)) press(c.toLowerCase()); else sendText(c === " " ? " " : c); }
  else if (text) sendText(text);
  if (!composing && (!live.value.includes(EMPTY) || text.includes("\n") || typed.length > 400)) clearLive();
}

function forgetHeld() { mods.clear(); paintMods(); stopRepeat(); leftDown = false; clearTimeout(tapTimer); tapTimer = null; glide = 0; }
function letGo() { // before the page goes to the background
  for (const name of mods.keys()) send({ t: "hold", k: name, down: false });
  if (leftDown || tapTimer) button("left", false);
  for (const b of document.querySelectorAll("#clicks .down")) { button(b.dataset.b, false); b.classList.remove("down"); }
  forgetHeld();
}

// ---------------------------------------------------------------- touchpad

const button = (b, down) => send({ t: "button", b, down });
const click = (b) => { button(b, true); button(b, false); used(); };
const fingers = new Map();
let most = 0, began = 0, moved = false, mode = null, waitX = 0, waitY = 0, frame = 0, glide = 0;
let tapTimer = null;   // the left button is still down after a tap: a second touch makes it a double click or a drag
let leftDown = false;  // that second touch is on
let travelX = 0, travelY = 0, spread = 0, spread0 = 0, speeds = [];

function middle() {
  let x = 0, y = 0;
  for (const f of fingers.values()) { x += f.x; y += f.y; }
  return [x / fingers.size, y / fingers.size];
}
function apart() { const [a, b] = [...fingers.values()]; return Math.hypot(a.x - b.x, a.y - b.y); }
const round = (v) => Math.round(v * 100) / 100;

function flush() { // everything since the last picture in one message
  cancelAnimationFrame(frame);
  frame = 0;
  if (!waitX && !waitY) return;
  const speed = +saved("speed", 2);
  send({ t: "move", x: round(waitX * speed), y: round(waitY * speed) });
  waitX = waitY = 0;
}
function scroll(dx, dy) { const s = 2.4 * +saved("scroll", 1); send({ t: "scroll", x: round(-dx * s), y: round(dy * s) }); }

function touchStart(e) {
  e.preventDefault();
  glide = 0;
  if (fingers.size === 0) {
    most = 0; moved = false; mode = null; travelX = travelY = 0; speeds = []; began = Date.now();
    if (tapTimer) { clearTimeout(tapTimer); tapTimer = null; leftDown = true; }
  }
  for (const t of e.changedTouches) fingers.set(t.identifier, { x: t.clientX, y: t.clientY });
  most = Math.max(most, fingers.size);
  if (fingers.size === 2) spread0 = spread = apart();
}

function touchMove(e) {
  e.preventDefault();
  if (!fingers.size) return;
  const [x0, y0] = middle();
  for (const t of e.changedTouches) if (fingers.has(t.identifier)) fingers.set(t.identifier, { x: t.clientX, y: t.clientY });
  const [x1, y1] = middle(), dx = x1 - x0, dy = y1 - y0;
  travelX += dx; travelY += dy;
  const far = Math.hypot(travelX, travelY);
  if (most === 1) {
    if (!moved && far < 5) return;
    if (!moved) { moved = true; return; }
    waitX += dx; waitY += dy;
    if (!frame) frame = requestAnimationFrame(flush);
  } else if (most === 2 && fingers.size === 2) {
    const now = apart();
    if (!mode) {
      if (Math.abs(now - spread0) > 28 && Math.abs(now - spread0) > far * 1.5) mode = "zoom";
      else if (far > 7) mode = "scroll";
      else return;
      moved = true;
      spread = now;
    }
    if (mode === "zoom") { send({ t: "zoom", y: round((now - spread) * 2.4) }); spread = now; return; }
    const up = Math.abs(dy) * 1.5 >= Math.abs(dx);
    scroll(up ? 0 : dx, up ? dy : 0);
    speeds.push([performance.now(), up ? dy : 0]);
  } else if (most === 3 && far > 45 && !mode) {
    mode = "swipe";
    moved = true;
    if (Math.abs(travelY) > Math.abs(travelX)) press(travelY < 0 ? "tab" : "d", ["win"]);     // up: all windows, down: desktop
    else press(travelX < 0 ? "right" : "left", ["win", "ctrl"]);                              // sideways: other desktop
  }
}

function touchEnd(e) {
  if (e.cancelable) e.preventDefault();
  for (const t of e.changedTouches) fingers.delete(t.identifier);
  if (fingers.size) return;
  flush();
  const tap = e.type === "touchend" && !moved && Date.now() - began < 260;
  if (leftDown) { // the second touch after a tap
    leftDown = false;
    button("left", false);
    if (tap && most === 1) click("left"); else used();
    return;
  }
  if (tap && most === 1) { button("left", true); tapTimer = setTimeout(() => { tapTimer = null; button("left", false); used(); }, 170); }
  else if (tap && most === 2) click("right");
  else if (tap && most === 3) click("middle");
  else if (mode === "scroll" && e.type === "touchend") startGlide();
  else if (mode === "zoom") used();
}

function startGlide() { // the scroll runs on a little, like on the phone itself
  const now = performance.now(), last = speeds.filter(([t]) => now - t < 90);
  if (last.length < 2) return;
  let v = last.reduce((s, [, d]) => s + d, 0) / 90 * 16, before = now;
  if (Math.abs(v) < 2) return;
  const me = glide = now;
  const step = (t) => {
    if (glide !== me || Math.abs(v) < 0.4) return;
    const frames = Math.min(4, Math.max(0, (t - before) / 16));
    before = t;
    scroll(0, v * frames);
    v *= Math.pow(0.95, frames);
    requestAnimationFrame(step);
  };
  requestAnimationFrame(step);
}

// ---------------------------------------------------------------- start

const panels = document.createElement("nav");
panels.id = "panels";
panels.hidden = true;
$("tabs").after(panels);
panels.append(...PANELS.map(([name], i) => {
  const b = document.createElement("button");
  b.textContent = name;
  b.onclick = () => { panel = i; save("panel", i); $("live").blur(); drawPanel(); };
  return b;
}));
drawPanel();

const strip = document.createElement("div");
strip.id = "strip";
strip.append(...STRIP.map(keyButton));
$("panel").after(strip);

for (const b of $("tools").children) b.onclick = () => { tool = b.dataset.tool; save("tool", tool); showTools(toolsOn); };
for (const [name, f] of [["touchstart", touchStart], ["touchmove", touchMove], ["touchend", touchEnd], ["touchcancel", touchEnd]])
  $("touch").addEventListener(name, f, { passive: false });
for (const b of document.querySelectorAll("#clicks [data-b]")) {
  b.addEventListener("touchstart", (e) => { e.preventDefault(); flush(); b.classList.add("down"); button(b.dataset.b, true); }, { passive: false });
  for (const end of ["touchend", "touchcancel"]) b.addEventListener(end, (e) => { if (e.cancelable) e.preventDefault(); if (!b.classList.contains("down")) return; b.classList.remove("down"); flush(); button(b.dataset.b, false); used(); });
}

const live = $("live");
live.addEventListener("compositionstart", () => { composing = true; });
live.addEventListener("compositionend", () => { composing = false; onLive(); });
live.addEventListener("input", onLive);
$("type").onclick = () => { if (document.activeElement === live) live.blur(); else { clearLive(); live.focus({ preventScroll: true }); } };
live.onfocus = () => document.body.classList.add("typing");
live.onblur = () => document.body.classList.remove("typing");

// The phone's keyboard covers the page instead of making it smaller: follow the part that can be seen.
function fit() { if (window.visualViewport) { document.body.style.height = visualViewport.height + "px"; scrollTo(0, 0); } }
if (window.visualViewport) { visualViewport.addEventListener("resize", fit); visualViewport.addEventListener("scroll", () => scrollTo(0, 0)); }
document.addEventListener("visibilitychange", () => { if (document.hidden) letGo(); });
addEventListener("pagehide", letGo);
