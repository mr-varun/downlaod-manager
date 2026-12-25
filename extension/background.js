// VDM browser extension: catches downloads of the chosen file types and hands them to the VDM app.
importScripts("common.js");


// ------------------------------------------------------------ right-click menu

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({ id: "vdm-link", title: "Download with Saathi", contexts: ["link"] });
    chrome.contextMenus.create({ id: "vdm-media", title: "Download this with Saathi", contexts: ["video", "audio", "image"] });
    chrome.contextMenus.create({ id: "vdm-all", title: "Download all file links on this page with Saathi", contexts: ["page"] });
    chrome.contextMenus.create({ id: "vdm-video", title: "Download the video on this page with Saathi", contexts: ["page", "video", "frame"] });
  });
  vdmSend({ action: "ping" }).then(syncFromApp);
});

chrome.runtime.onStartup.addListener(() => {
  vdmSend({ action: "ping" }).then(syncFromApp);
});

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  const referrer = info.pageUrl || (tab && tab.url) || "";
  // Players often feed the video in pieces (a blob: address): then VDM looks for the real stream.
  const pieces = info.menuItemId === "vdm-media" && info.mediaType !== "image" && !/^https?:/i.test(info.srcUrl || "");
  if ((info.menuItemId === "vdm-video" || pieces) && tab && tab.id !== undefined) {
    await downloadVideoOnPage(tab, { frameUrl: info.frameUrl || referrer, pageUrl: referrer, src: info.srcUrl, frameId: info.frameId || 0 });
    return;
  }
  if (info.menuItemId === "vdm-link" || info.menuItemId === "vdm-media") {
    const url = info.menuItemId === "vdm-link" ? info.linkUrl : info.srcUrl;
    if (!/^https?:/i.test(url || "")) {
      notify("Saathi can't download this link", "Only http and https links can be sent to Saathi.");
      return;
    }
    const cookies = await vdmCookiesFor([url]);
    const resp = await vdmSend({ action: "add", url, referrer, userAgent: navigator.userAgent, source: "menu", cookies });
    if (!resp.ok) notify("Saathi didn't take the link", explain(resp));
    else syncFromApp(resp);
  } else if (info.menuItemId === "vdm-all" && tab && tab.id !== undefined) {
    await sendAllLinks(tab, referrer);
  }
});

async function sendAllLinks(tab, referrer) {
  const settings = await vdmSettings();
  let links = [];
  try {
    const results = await chrome.scripting.executeScript({
      target: { tabId: tab.id },
      func: () => Array.from(document.querySelectorAll("a[href]"), (a) => a.href)
    });
    links = (results && results[0] && results[0].result) || [];
  } catch (e) {
    notify("Saathi couldn't read this page", "The browser doesn't allow reading links on this page.");
    return;
  }
  const wanted = [...new Set(links.filter((u) => /^https?:/i.test(u) && settings.extensions.includes(vdmExtensionOf(u))))];
  if (wanted.length === 0) {
    notify("No file links found", "This page has no links to the file types Saathi catches.");
    return;
  }
  const cookies = await vdmCookiesFor(wanted);
  const resp = await vdmSend({ action: "addMany", urls: wanted, referrer, userAgent: navigator.userAgent, source: "menu", cookies });
  if (!resp.ok) notify("Saathi didn't take the links", explain(resp));
}

// ------------------------------------------------------------ catching downloads

chrome.downloads.onDeterminingFilename.addListener((item, suggest) => {
  maybeHandOver(item)
    .catch(() => false)
    .then((taken) => {
      if (!taken) {
        try { suggest(); } catch (_) { /* download already gone */ }
      }
    });
  return true; // we answer asynchronously
});

async function maybeHandOver(item) {
  const settings = await vdmSettings();
  if (!vdmShouldCatch(item, settings)) return false;
  const url = item.finalUrl || item.url;

  if (settings.skipNext) {
    await chrome.storage.local.set({ skipNext: false });
    return false;
  }

  const resp = await vdmSend({
    action: "add",
    url,
    referrer: item.referrer || "",
    filename: item.filename ? item.filename.split(/[\\/]/).pop() : null,
    fileSize: item.totalBytes > 0 ? item.totalBytes : null,
    mime: item.mime || null,
    userAgent: navigator.userAgent,
    source: "browser",
    cookies: item.incognito ? [] : await vdmCookiesFor([item.url, item.finalUrl])
  });

  if (!resp.ok) {
    if (!resp.notInstalled) notify("Downloading in the browser instead", explain(resp));
    return false;
  }
  syncFromApp(resp);
  try { await chrome.downloads.cancel(item.id); } catch (_) {}
  try { await chrome.downloads.erase({ id: item.id }); } catch (_) {}
  return true;
}

// ------------------------------------------------------------ videos on web pages

// The videos seen in each tab, kept in session storage because the browser stops this worker when idle.
const mediaKey = (tabId) => "media:" + tabId;
let mediaQueue = Promise.resolve(); // one change at a time, in the order things happened

async function tabMedia(tabId) {
  const key = mediaKey(tabId);
  return (await chrome.storage.session.get(key))[key] || [];
}

function changeMedia(tabId, change) {
  mediaQueue = mediaQueue.then(async () => {
    const list = change(await tabMedia(tabId));
    if (!list) return;
    await chrome.storage.session.set({ [mediaKey(tabId)]: list.slice(-60) });
    await showBadge(tabId, list);
  }).catch(() => {});
  return mediaQueue;
}

async function showBadge(tabId, list) {
  try {
    const tab = await chrome.tabs.get(tabId);
    const n = vdmVisibleMedia(list).length || (vdmYouTubeVideo(tab.url || "") ? 1 : 0);
    await chrome.action.setBadgeBackgroundColor({ tabId, color: "#DC2626" });
    await chrome.action.setBadgeText({ tabId, text: n ? String(n) : "" });
  } catch (_) { /* the tab is gone */ }
}

chrome.webRequest.onHeadersReceived.addListener((d) => {
  if (d.tabId < 0) return;
  if (d.type === "main_frame") { changeMedia(d.tabId, () => []); return; }
  if (d.statusCode < 200 || d.statusCode > 299) return;
  const header = (name) => (d.responseHeaders || []).find((h) => h.name.toLowerCase() === name)?.value || "";
  const media = vdmMediaFrom({
    url: d.url, contentType: header("content-type"), contentLength: header("content-length"), contentRange: header("content-range")
  });
  if (!media) return;
  media.frameId = d.frameId;
  media.origin = d.initiator || "";
  let isNew = false;
  changeMedia(d.tabId, (list) => {
    if (list.some((m) => m.url === media.url)) return null;
    isNew = true;
    return [...list, media];
  }).then(() => { if (isNew && media.kind === "hls") describeStream(d.tabId, media.url); });
}, { urls: ["http://*/*", "https://*/*"], types: ["main_frame", "xmlhttprequest", "media", "object", "other"] }, ["responseHeaders"]);

/** Reads a stream's playlist for the popup (qualities, length). When the site refuses, the stream is still listed. */
async function describeStream(tabId, url) {
  try {
    const resp = await fetch(url, { credentials: "include" });
    const info = resp.ok ? vdmReadPlaylist((await resp.text()).slice(0, 2000000), resp.url || url) : null;
    if (info) await changeMedia(tabId, (list) => list.map((m) => (m.url === url ? { ...m, ...info } : m)));
  } catch (_) { /* not readable from here */ }
}

chrome.tabs.onRemoved.addListener((tabId) => {
  mediaQueue = mediaQueue.then(() => chrome.storage.session.remove(mediaKey(tabId))).catch(() => {});
});

// YouTube changes videos without loading a new page.
chrome.tabs.onUpdated.addListener((tabId, change) => {
  if (change.url || change.status === "complete") tabMedia(tabId).then((list) => showBadge(tabId, list));
});

async function downloadVideoOnPage(tab, where) {
  const resp = await sendVideo(tab, vdmPickVideo(where, await tabMedia(tab.id)), where.frameUrl);
  if (!resp.ok) notify("Saathi didn't take the video", explain(resp));
  return resp;
}

async function sendVideo(tab, media, frameUrl) {
  const referrer = vdmReferrer(media.origin, frameUrl, tab.url);
  const message = {
    action: "add", url: media.url, media: media.kind, title: vdmVideoName(tab.title), referrer,
    userAgent: navigator.userAgent, source: "video",
    cookies: tab.incognito ? [] : await vdmCookiesFor([media.url, referrer])
  };
  if (media.kind === "file") {
    message.filename = `${message.title}.${media.ext || "mp4"}`;
    if (media.size > 0) message.fileSize = media.size;
  }
  return vdmSend(message);
}

chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  if (sender.id !== chrome.runtime.id) return undefined;
  if (msg?.type === "vdmVideo" && sender.tab) { // the button on a video
    downloadVideoOnPage(sender.tab, { frameUrl: sender.url, pageUrl: sender.tab.url, src: msg.src, frameId: sender.frameId }).then(reply);
    return true;
  }
  if (msg?.type === "vdmPopupVideo" && (sender.url || "").startsWith(chrome.runtime.getURL("popup.html"))) { // from the popup's list
    chrome.tabs.get(msg.tabId).then((tab) => sendVideo(tab, msg.media, tab.url)).then(reply, () => reply({ ok: false, error: "The tab is closed" }));
    return true;
  }
  return undefined;
});

// ------------------------------------------------------------ helpers

function syncFromApp(resp) {
  if (!resp || !resp.ok) return;
  const update = {};
  if (Array.isArray(resp.captureExtensions) && resp.captureExtensions.length > 0) {
    update.extensions = resp.captureExtensions.map((e) => String(e).toLowerCase());
  }
  if (Number.isFinite(resp.catchLargerThanMB)) update.catchLargerThanMB = resp.catchLargerThanMB;
  if (Object.keys(update).length) chrome.storage.local.set(update);
}

function explain(resp) {
  if (resp.notInstalled) return "Saathi isn't set up on this computer yet. Run VDM.exe once, then try again.";
  return resp.error || "Unknown problem";
}

function notify(title, message) {
  chrome.notifications.create({ type: "basic", iconUrl: "icons/icon128.png", title, message });
}
