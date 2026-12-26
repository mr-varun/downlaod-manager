// The only page served without HTTPS: it helps the phone trust the PC's certificate, then goes to the real page.
"use strict";
const link = document.body.dataset.link;
document.getElementById("link").textContent = link.replace(/\/$/, "");
// Firefox, Chrome and others on the iPhone only save the certificate as a file.
if (/iPhone|iPad/.test(navigator.userAgent) && /FxiOS|CriOS|EdgiOS|OPiOS|OPT\/|DuckDuckGo|Brave/.test(navigator.userAgent)) {
  document.getElementById("safari").hidden = false;
  document.getElementById("toSafari").href = "x-safari-" + location.href;
  document.getElementById("here").textContent = location.origin;
}
let busy = false, tries = 0;

async function look() {
  if (busy || document.hidden) return;
  busy = true;
  const stop = new AbortController(), timer = setTimeout(() => stop.abort(), 6000);
  try {
    // Works only when the phone finds the PC by its name and trusts the certificate.
    await fetch(link + "icon.png?" + Date.now(), { mode: "no-cors", cache: "no-store", signal: stop.signal });
    location.replace(link + location.hash); // the one-time code goes along
    return;
  } catch {
    if (++tries === 1) { document.getElementById("now").hidden = true; document.getElementById("steps").hidden = false; }
  } finally { clearTimeout(timer); busy = false; }
}
look();
setInterval(look, 2500);
document.addEventListener("visibilitychange", look);
