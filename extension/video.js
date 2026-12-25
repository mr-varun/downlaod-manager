// Shows a "Download this video" button on the video under the mouse, like IDM.
(() => {
  if (window.__vdmVideoButton) return;
  window.__vdmVideoButton = true;

  const MIN_WIDTH = 200, MIN_HEIGHT = 110;
  let enabled = true;
  let host = null, button = null, label = null;
  let current = null;       // the video the button belongs to
  let hideTimer = 0, lastLook = 0;
  const dismissed = new WeakSet();

  chrome.storage.local.get({ videoButton: true }).then((s) => { enabled = s.videoButton; }, () => {});
  chrome.storage.onChanged.addListener((c, area) => {
    if (area === "local" && c.videoButton) { enabled = c.videoButton.newValue !== false; if (!enabled) hide(); }
  });

  function build() {
    host = document.createElement("div");
    host.style.cssText = "all:initial;position:fixed;z-index:2147483647;display:none";
    const root = host.attachShadow({ mode: "closed" }); // the page's own styles and scripts can't reach the button
    const style = document.createElement("style");
    style.textContent = `
      .bar { display: flex; font: 600 13px "Segoe UI", sans-serif; border-radius: 6px; overflow: hidden; box-shadow: 0 2px 8px rgba(0,0,0,.35); }
      button { all: unset; cursor: pointer; color: #fff; background: #2563EB; padding: 7px 12px; white-space: nowrap; }
      button:hover, button:focus-visible { background: #1D4ED8; }
      .close { padding: 7px 9px; border-left: 1px solid rgba(255,255,255,.3); }`;
    const bar = document.createElement("div");
    bar.className = "bar";
    button = document.createElement("button");
    button.append(label = document.createTextNode("⬇ Download this video"));
    const close = document.createElement("button");
    close.className = "close";
    close.textContent = "×";
    close.title = "Hide for this video";
    bar.append(button, close);
    root.append(style, bar);
    button.addEventListener("click", send);
    close.addEventListener("click", (e) => { stop(e); if (current) dismissed.add(current); hide(); });
    for (const t of ["mousedown", "pointerdown", "dblclick"]) host.addEventListener(t, (e) => e.stopPropagation());
  }

  function stop(e) { e.preventDefault(); e.stopPropagation(); }

  async function send(e) {
    stop(e);
    if (!e.isTrusted || !current) return; // only a real click by the user, never the page's own script
    label.data = "Sending to Saathi…";
    let ok = false;
    try {
      const resp = await chrome.runtime.sendMessage({ type: "vdmVideo", src: current.currentSrc || current.src || "" });
      ok = !!(resp && resp.ok);
    } catch (_) { /* the extension was reloaded: this page needs a refresh */ }
    label.data = ok ? "Opened in Saathi" : "Saathi didn't answer";
    setTimeout(() => { label.data = "⬇ Download this video"; }, 2500);
  }

  function hide() {
    if (host) host.style.display = "none";
    current = null;
  }

  function videoAt(x, y) {
    // Players put their controls over the video, so look at positions instead of the element under the mouse.
    for (const v of document.querySelectorAll("video")) {
      const r = v.getBoundingClientRect();
      if (r.width >= MIN_WIDTH && r.height >= MIN_HEIGHT && x >= r.left && x <= r.right && y >= r.top && y <= r.bottom && !dismissed.has(v)) return v;
    }
    return null;
  }

  function show(video) {
    if (!host) build();
    // In full screen only the full-screen element is visible.
    const parent = document.fullscreenElement && document.fullscreenElement.tagName !== "VIDEO" ? document.fullscreenElement : document.documentElement;
    if (host.parentNode !== parent) parent.append(host);
    current = video;
    host.style.display = "block";
    const r = video.getBoundingClientRect();
    host.style.top = Math.max(8, r.top + 8) + "px";
    host.style.left = Math.max(8, Math.min(r.right, innerWidth) - host.offsetWidth - 8) + "px";
    clearTimeout(hideTimer);
    hideTimer = setTimeout(hide, 3000);
  }

  document.addEventListener("mousemove", (e) => {
    if (!enabled || e.timeStamp - lastLook < 150) return;
    lastLook = e.timeStamp;
    const v = videoAt(e.clientX, e.clientY);
    if (v) show(v);
  }, { capture: true, passive: true });

  addEventListener("scroll", () => { if (current) hide(); }, { capture: true, passive: true });
})();
