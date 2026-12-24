// VDM browser extension: catches downloads of the chosen file types and hands them to the VDM app.
importScripts("common.js");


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
    const cookies = await vdmCookiesFor([url]);
    const resp = await vdmSend({ action: "add", url, referrer, userAgent: navigator.userAgent, source: "menu", cookies });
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
  const cookies = await vdmCookiesFor(wanted);
  const resp = await vdmSend({ action: "addMany", urls: wanted, referrer, userAgent: navigator.userAgent, source: "menu", cookies });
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
  if (resp.notInstalled) return "VDM isn't set up on this computer yet. Run VDM.exe once, then try again.";
  return resp.error || "Unknown problem";
}

function notify(title, message) {
  chrome.notifications.create({ type: "basic", iconUrl: "icons/icon128.png", title, message });
}
