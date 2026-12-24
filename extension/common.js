// Shared by the background worker and the popup.
const VDM_HOST = "com.varun.vdm";

const VDM_DEFAULTS = {
  enabled: true,
  skipNext: false,
  minSizeKB: 0,
  extensions: [
    "zip", "rar", "7z", "tar", "gz", "bz2", "xz", "iso", "img",
    "exe", "msi", "msix", "apk", "dmg", "deb", "rpm",
    "mp4", "mkv", "avi", "mov", "wmv", "flv", "webm", "m4v",
    "mp3", "flac", "wav", "aac", "m4a", "ogg",
    "pdf", "epub", "doc", "docx", "xls", "xlsx", "ppt", "pptx",
    "bin", "torrent"
  ]
};

async function vdmSettings() {
  const stored = await chrome.storage.local.get(VDM_DEFAULTS);
  return { ...VDM_DEFAULTS, ...stored };
}

/** Sends one message to the VDM app through the native host. Never throws. */
function vdmSend(message) {
  return new Promise((resolve) => {
    try {
      chrome.runtime.sendNativeMessage(VDM_HOST, message, (response) => {
        if (chrome.runtime.lastError) {
          resolve({ ok: false, error: chrome.runtime.lastError.message, notInstalled: true });
        } else {
          resolve(response || { ok: false, error: "No answer from VDM" });
        }
      });
    } catch (e) {
      resolve({ ok: false, error: String(e), notInstalled: true });
    }
  });
}

function vdmExtensionOf(nameOrUrl) {
  if (!nameOrUrl) return "";
  let name = nameOrUrl;
  try {
    const u = new URL(nameOrUrl);
    name = decodeURIComponent(u.pathname.split("/").pop() || "");
  } catch (_) { /* plain file name */ }
  name = name.split(/[\\/]/).pop();
  const dot = name.lastIndexOf(".");
  return dot > 0 ? name.slice(dot + 1).toLowerCase() : "";
}
