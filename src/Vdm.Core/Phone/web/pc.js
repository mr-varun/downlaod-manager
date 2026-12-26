// The PC page at the end of the Dev Pad, and the sheet that comes up from the bottom. send() is from app.js.
"use strict";

// ---------------------------------------------------------------- a sheet with a few choices

function sheet(title, choices) {
  const back = document.createElement("div"), box = document.createElement("div"), h = document.createElement("p");
  back.id = "sheet";
  h.textContent = title;
  box.append(h);
  const close = () => back.remove();
  for (const [text, action, kind] of [...choices, ["Cancel", null, "cancel"]]) {
    const b = document.createElement("button");
    b.textContent = text;
    if (kind) b.className = kind;
    b.onclick = () => { close(); action?.(); };
    box.append(b);
  }
  back.append(box);
  // Not at once: the finger that opened it is still on the screen.
  const opened = Date.now();
  back.onclick = (e) => { if (e.target === back && Date.now() - opened > 400) close(); };
  document.getElementById("sheet")?.remove();
  document.body.append(back);
}

// ---------------------------------------------------------------- the PC page

const pcPage = document.createElement("div");
pcPage.className = "page pc";
pcPage.innerHTML = `
  <section class="card"><div class="vol"><button data-a="mute" aria-label="Mute">🔊</button><input id="volume" type="range" min="0" max="100" aria-label="Volume"><b id="volText"></b></div>
  <div class="row"><button data-a="prev" aria-label="Previous">⏮</button><button data-a="play" aria-label="Play or pause">⏯</button><button data-a="next" aria-label="Next">⏭</button></div></section>
  <section class="card stats"><div><span>Processor</span><b id="cpu">–</b><i><u id="cpuBar"></u></i></div><div><span>Memory</span><b id="mem">–</b><i><u id="memBar"></u></i></div><div id="batBox"><span id="batName">Battery</span><b id="bat">–</b><i><u id="batBar"></u></i></div></section>
  <section class="card"><h2>Downloads</h2><div id="loads"></div><div class="row" id="loadButtons"><button data-a="pause">Pause all</button><button data-a="resume">Resume all</button></div></section>
  <div class="row big"><button data-a="lock">🔒 Lock</button><button data-a="screenoff">🌙 Screen off</button></div>`;
for (const b of pcPage.querySelectorAll("[data-a]")) b.onclick = () => { if (!send({ t: "pc", a: b.dataset.a })) note("Not connected to the PC"); };

const el = (id) => pcPage.querySelector("#" + id);
let volumeTouched = 0, volumeSent = 0, volumeLater;
el("volume").oninput = () => {
  volumeTouched = Date.now();
  const v = +el("volume").value;
  el("volText").textContent = v;
  clearTimeout(volumeLater);
  const go = () => { volumeSent = Date.now(); send({ t: "pc", a: "volume", v }); };
  if (Date.now() - volumeSent > 70) go(); else volumeLater = setTimeout(go, 70); // the last value always gets there
};

function showPc(m) {
  const p = m.pc;
  el("volume").disabled = p.volume === null;
  if (Date.now() - volumeTouched > 1200) { el("volume").value = p.volume ?? 0; el("volText").textContent = p.volume ?? "–"; }
  pcPage.querySelector("[data-a=mute]").textContent = p.muted || p.volume === 0 ? "🔇" : "🔊";
  const bar = (id, v) => { el(id).textContent = v + "%"; el(id + "Bar").style.width = v + "%"; el(id + "Bar").classList.toggle("hot", id === "bat" ? v < 20 : v > 85); };
  bar("cpu", p.cpu);
  bar("mem", p.memory);
  el("mem").title = p.memoryText;
  el("batBox").hidden = p.battery === null;
  if (p.battery !== null) { bar("bat", p.battery); el("batName").textContent = p.charging ? "Battery ⚡" : "Battery"; }
  el("loads").replaceChildren(...(m.downloads.length ? m.downloads.map((d) => {
    const row = document.createElement("div"), name = document.createElement("span"), state = document.createElement("small"), i = document.createElement("i"), u = document.createElement("u");
    row.className = "load";
    name.textContent = d.name;
    state.textContent = d.percent + "%  " + d.status;
    u.style.width = d.percent + "%";
    i.append(u);
    row.append(name, state, i);
    return row;
  }) : [Object.assign(document.createElement("small"), { textContent: "No downloads waiting." })]));
  if (m.more) el("loads").append(Object.assign(document.createElement("small"), { textContent: `and ${m.more} more` }));
  el("loadButtons").hidden = !m.downloads.length;
  pcPage.querySelector("[data-a=pause]").disabled = !m.running;
}

// The PC sends the numbers only while they are looked at.
let watching = false;
function watchPc() {
  const on = !document.hidden && !$("pages").hidden && $("pages").children[page] === pcPage;
  if (on !== watching && send({ t: "watch", on })) watching = on;
}
document.addEventListener("visibilitychange", () => setTimeout(watchPc, 50));
