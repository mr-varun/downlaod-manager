const $ = (id) => document.getElementById(id);

async function init() {
  const settings = await vdmSettings();
  $("enabled").checked = settings.enabled;
  $("videoButton").checked = settings.videoButton;
  showTypes(settings.extensions, settings.catchLargerThanMB);
  showVideos();
  if (settings.skipNext) markSkip();

  const resp = await vdmSend({ action: "ping" });
  if (resp.ok) {
    $("status").textContent = `Connected to Saathi ${resp.version || ""}`.trim();
    $("status").className = "status ok";
    if (Array.isArray(resp.captureExtensions) && resp.captureExtensions.length) {
      const big = Number.isFinite(resp.catchLargerThanMB) ? resp.catchLargerThanMB : settings.catchLargerThanMB;
      await chrome.storage.local.set({ extensions: resp.captureExtensions, catchLargerThanMB: big });
      showTypes(resp.captureExtensions, big);
    }
  } else if (resp.notInstalled) {
    $("status").textContent = "Saathi isn't set up yet. Run VDM.exe once.";
    $("status").className = "status bad";
  } else {
    $("status").textContent = "Saathi is closed. It opens when a download is caught.";
    $("status").className = "status";
  }

  const tabs = await chrome.tabs.query({ active: true, currentWindow: true });
  if (tabs[0] && /^https?:/.test(tabs[0].url || "") && vdmExtensionOf(tabs[0].url)) $("url").value = tabs[0].url;
}

function showTypes(extensions, bigMB) {
  $("types").textContent = extensions.join(", ");
  $("big").textContent = bigMB > 0 ? `Also any other file bigger than ${bigMB} MB.` : "";
}

async function showVideos() {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  if (!tab || !/^https?:/.test(tab.url || "")) return;
  const key = "media:" + tab.id;
  const list = vdmVisibleMedia((await chrome.storage.session.get(key))[key] || []);
  const yt = vdmYouTubeVideo(tab.url);
  if (yt) list.unshift({ kind: "site", url: yt, label: "YouTube video, all qualities" });
  else if (!list.length && vdmOnVideoSite(tab.url)) list.push({ kind: "site", url: tab.url, label: "Look for the video on this page" });
  for (const media of list.slice(0, 12)) $("videoList").append(videoRow(tab, media));
  $("videos").hidden = list.length === 0;
}

function videoRow(tab, media) {
  const row = document.createElement("div");
  row.className = "video";
  const text = document.createElement("div");
  text.className = "video-text";
  const name = document.createElement("div");
  name.className = "video-name";
  name.textContent = vdmVideoName(tab.title);
  name.title = media.url;
  const info = document.createElement("div");
  info.className = "hint";
  info.textContent = media.label || videoInfo(media);
  text.append(name, info);
  const button = document.createElement("button");
  button.textContent = "Download";
  button.disabled = !!media.live;
  button.addEventListener("click", async () => {
    button.disabled = true;
    const resp = await chrome.runtime.sendMessage({ type: "vdmPopupVideo", tabId: tab.id, media });
    button.textContent = resp && resp.ok ? "Sent" : "Failed";
    if (!resp || !resp.ok) {
      $("status").textContent = (resp && resp.error) || "Saathi didn't take the video";
      $("status").className = "status bad";
    }
  });
  row.append(text, button);
  return row;
}

function videoInfo(m) {
  const parts = [m.kind === "file" ? (m.ext || "video").toUpperCase() : m.kind === "hls" ? "Stream" : "DASH stream"];
  if (m.live) parts.push("live, can't be downloaded");
  if (m.heights && m.heights.length) parts.push(m.heights.map((h) => h + "p").join(", "));
  if (m.duration > 0) {
    const s = Math.round(m.duration);
    parts.push(`${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}`);
  }
  if (m.size > 0) parts.push((m.size / 1048576).toFixed(1) + " MB");
  return parts.join(" · ");
}

function markSkip() {
  $("skip").textContent = "The next download will stay in the browser";
  $("skip").classList.add("done");
}

$("enabled").addEventListener("change", (e) => chrome.storage.local.set({ enabled: e.target.checked }));

$("videoButton").addEventListener("change", (e) => chrome.storage.local.set({ videoButton: e.target.checked }));

$("skip").addEventListener("click", async () => {
  await chrome.storage.local.set({ skipNext: true });
  markSkip();
});

$("add").addEventListener("click", async () => {
  const url = $("url").value.trim();
  if (!/^https?:\/\//i.test(url)) {
    $("url").focus();
    return;
  }
  const tabs = await chrome.tabs.query({ active: true, currentWindow: true });
  const cookies = await vdmCookiesFor([url]);
  const resp = await vdmSend({ action: "add", url, referrer: (tabs[0] && tabs[0].url) || "", userAgent: navigator.userAgent, source: "popup", cookies });
  $("status").textContent = resp.ok ? "Sent to Saathi" : (resp.error || "Saathi didn't take the link");
  $("status").className = resp.ok ? "status ok" : "status bad";
  if (resp.ok) $("url").value = "";
});

$("open").addEventListener("click", () => vdmSend({ action: "show" }));

init();
