// The phone side of Saathi. It only ever sends a key's id; what the key opens stays on the PC.
"use strict";
const store = { get: () => { try { return localStorage.getItem("key"); } catch { return null; } }, set: (v) => { try { v ? localStorage.setItem("key", v) : localStorage.removeItem("key"); } catch {} } };
const hash = new URLSearchParams(location.hash.slice(1));
// #k keeps the phone paired when the page is put on the Home Screen, which has its own storage. #p is the one-time code from the QR.
let key = hash.get("k") || store.get(), code = hash.get("p"), ws, alive = 0, retry = 0, noteTimer, page = 0;

function note(text) {
  const n = $("note");
  n.textContent = text;
  n.classList.add("on");
  clearTimeout(noteTimer);
  noteTimer = setTimeout(() => n.classList.remove("on"), 2600);
}
const send = (m) => { if (ws && ws.readyState === 1) { ws.send(JSON.stringify(m)); return true; } return false; };

function setOnline(on) {
  if (!on) forgetHeld(); // the PC lets go of everything when the connection ends
  $("dot").classList.toggle("on", on);
  $("dot").setAttribute("aria-label", on ? "Connected" : "Connecting");
  document.body.classList.toggle("off", !on);
}

function askForCode(message) {
  $("pair").hidden = false;
  if (message) $("pairText").textContent = message;
  $("pairForm").querySelector("button").disabled = false;
}

function pair(c) {
  code = c; // kept until the PC answers, so a lost connection asks again
  $("pair").hidden = false;
  $("pairText").textContent = "Now press Allow on the PC.";
  $("pairForm").querySelector("button").disabled = true;
  send({ t: "pair", code: c, name: /iPhone/.test(navigator.userAgent) ? "iPhone" : /iPad/.test(navigator.userAgent) ? "iPad" : "Phone" });
}

function connect() {
  clearTimeout(retry);
  if (ws) { ws.onclose = ws.onmessage = null; ws.close(); }
  ws = new WebSocket("wss://" + location.host + "/ws");
  alive = Date.now();
  ws.onopen = () => { alive = Date.now(); if (code) pair(code); else send({ t: "hello", key: key || "" }); };
  ws.onclose = () => { setOnline(false); retry = setTimeout(connect, 1000); };
  ws.onmessage = (e) => {
    alive = Date.now();
    const m = JSON.parse(e.data);
    if (m.t === "pad") { $("pair").hidden = true; draw(m.pad); setOnline(true); }
    else if (m.t === "paired") {
      key = m.key;
      code = null;
      store.set(key);
      history.replaceState(null, "", "#k=" + key);
      note("Connected. Use Share, then Add to Home Screen.");
    }
    else if (m.t === "unknown") { key = null; store.set(null); history.replaceState(null, "", "/"); askForCode(); }
    else if (m.t === "refused") { code = null; askForCode(m.why); }
    else if (m.t === "done") done(m);
  };
}

function done(m) {
  for (const b of document.querySelectorAll(".key")) {
    if (b.dataset.id !== m.id) continue;
    b.classList.remove("busy");
    b.classList.add(m.ok ? "ok" : "bad");
    setTimeout(() => b.classList.remove("ok", "bad"), 700);
  }
  if (!m.ok || m.message) note(m.message || "That didn't work");
}

function tile(k) {
  const b = document.createElement("button");
  b.className = "key";
  b.dataset.id = k.id;
  const t = document.createElement("span");
  t.className = "tile";
  if (k.icon) { const i = new Image(); i.alt = ""; i.src = "data:image/png;base64," + k.icon; t.append(i); }
  else { t.textContent = [...k.name][0].toUpperCase(); let h = 0; for (const c of k.name) h = (h * 31 + c.codePointAt(0)) % 5; b.classList.add("c" + (h + 1)); }
  const n = document.createElement("span");
  n.className = "name";
  n.textContent = k.name;
  b.append(t, n);
  b.onclick = () => {
    if (b.classList.contains("busy")) return;
    if (!send({ t: "press", id: k.id })) { note("Not connected to the PC"); return; }
    b.classList.add("busy");
    setTimeout(() => b.classList.remove("busy"), 6000);
  };
  return b;
}

function draw(pad) {
  const pages = $("pages"), tabs = $("tabs");
  showTools(pad.tools || ["devpad"]);
  pages.replaceChildren(...pad.pages.map((p) => {
    const d = document.createElement("div");
    d.className = "page";
    if (p.keys.length) d.append(...p.keys.map(tile));
    else { const e = document.createElement("div"); e.className = "empty"; e.textContent = "No keys here yet. Add them in Saathi on the PC."; d.append(e); }
    return d;
  }));
  tabs.replaceChildren(...pad.pages.map((p, i) => {
    const b = document.createElement("button");
    b.textContent = p.name;
    b.onclick = () => pages.scrollTo({ left: i * pages.clientWidth, behavior: "smooth" });
    return b;
  }));
  page = Math.min(page, pad.pages.length - 1);
  pages.scrollLeft = page * pages.clientWidth;
  mark();
}
function mark() {
  [...$("tabs").children].forEach((b, i) => b.classList.toggle("on", i === page));
}
$("pages").addEventListener("scroll", () => {
  const p = $("pages"), i = Math.round(p.scrollLeft / (p.clientWidth || 1));
  if (i !== page) { page = i; mark(); const b = $("tabs").children[i]; if (b) b.scrollIntoView({ inline: "nearest", block: "nearest" }); }
});
addEventListener("resize", () => { $("pages").scrollLeft = page * $("pages").clientWidth; });

$("pairForm").onsubmit = (e) => { e.preventDefault(); const c = $("code").value.trim(); if (c) { $("code").value = ""; $("code").blur(); pair(c); } };
// iOS stops the page in the background: reconnect at once when it's back, and when the PC stops answering.
document.addEventListener("visibilitychange", () => { if (!document.hidden && (!ws || ws.readyState !== 1 || Date.now() - alive > 6000)) connect(); });
setInterval(() => { if (document.hidden || !ws || ws.readyState !== 1) return; if (Date.now() - alive > 9000) { setOnline(false); connect(); } else send({ t: "ping" }); }, 3000);
setOnline(false);
connect();
