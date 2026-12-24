// VDM browser extension: catches downloads of the chosen file types and hands them to the VDM app.
importScripts("common.js");

const MIME_EXT = {
  "application/zip": "zip", "application/x-zip-compressed": "zip", "application/x-7z-compressed": "7z",
  "application/vnd.rar": "rar", "application/x-rar-compressed": "rar", "application/x-msdownload": "exe",
  "application/x-msi": "msi", "application/x-iso9660-image": "iso", "application/pdf": "pdf",
  "video/mp4": "mp4", "video/x-matroska": "mkv", "video/webm": "webm", "audio/mpeg": "mp3",
  "application/vnd.android.package-archive": "apk"
};

// ------------------------------------------------------------ right-click menu

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({ id: "vdm-link", title: "Download with VDM", contexts: ["link"] });
    chrome.contextMenus.create({ id: "vdm-media", title: "Download this with VDM", contexts: ["video", "audio", "image"] });
    chrome.contextMenus.create({ id: "vdm-all", title: "Download all file links on this page with VDM", contexts: ["page"] });
  });
  vdmSend({ action: "ping" }).then(syncFromApp);
});

chrome.runtime.onStartup.addListener(() => {
  vdmSend({ action: "ping" }).then(syncFromApp);
});

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  const referrer = info.pageUrl || (tab && tab.url) || "";
  if (info.menuItemId === "vdm-link" || info.menuItemId === "vdm-media") {
    const url = info.menuItemId === "vdm-link" ? info.linkUrl : info.srcUrl;
    if (!/^https?:/i.test(url || "")) {
      notify("VDM can't download this link", "Only http and https links can be sent to VDM.");
      return;
    }
    const resp = await vdmSend({ action: "add", url, referrer, userAgent: navigator.userAgent, source: "menu" });
    if (!resp.ok) notify("VDM didn't take the link", explain(resp));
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
    notify("VDM couldn't read this page", "The browser doesn't allow reading links on this page.");
    return;
  }
  const wanted = [...new Set(links.filter((u) => /^https?:/i.test(u) && settings.extensions.includes(vdmExtensionOf(u))))];
  if (wanted.length === 0) {
    notify("No file links found", "This page has no links to the file types VDM catches.");
    return;
  }
  const resp = await vdmSend({ action: "addMany", urls: wanted, referrer, userAgent: navigator.userAgent, source: "menu" });
  if (!resp.ok) notify("VDM didn't take the links", explain(resp));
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
  if (!settings.enabled) return false;
  if (item.byExtensionId) return false; // started by an extension, not a person
  const url = item.finalUrl || item.url || "";
  if (!/^https?:/i.test(url)) return false; // blob:, data: and file: links stay in the browser
  if (item.state && item.state !== "in_progress") return false;

  const ext = vdmExtensionOf(item.filename) || vdmExtensionOf(url) || MIME_EXT[(item.mime || "").split(";")[0]] || "";
  if (!settings.extensions.includes(ext)) return false;
  if (settings.minSizeKB > 0 && item.totalBytes > 0 && item.totalBytes < settings.minSizeKB * 1024) return false;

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
    source: "browser"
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

// ------------------------------------------------------------ helpers

function syncFromApp(resp) {
  if (resp && resp.ok && Array.isArray(resp.captureExtensions) && resp.captureExtensions.length > 0) {
    chrome.storage.local.set({ extensions: resp.captureExtensions.map((e) => String(e).toLowerCase()) });
  }
}

function explain(resp) {
  if (resp.notInstalled) return "VDM isn't set up on this computer yet. Run VDM.exe once, then try again.";
  return resp.error || "Unknown problem";
}

function notify(title, message) {
  chrome.notifications.create({ type: "basic", iconUrl: "icons/icon128.png", title, message });
}
