// Shared by the background worker and the popup.
const VDM_HOST = "com.varun.vdm";

const VDM_DEFAULTS = {
  enabled: true,
  skipNext: false,
  minSizeKB: 0,
  catchLargerThanMB: 5, // also catch any other file at least this big; VDM's settings replace it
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

// File type from the server's content type, when the name doesn't have one.
const VDM_MIME_EXT = {
  "application/zip": "zip", "application/x-zip-compressed": "zip", "application/x-7z-compressed": "7z",
  "application/vnd.rar": "rar", "application/x-rar-compressed": "rar", "application/x-tar": "tar",
  "application/gzip": "gz", "application/x-gzip": "gz", "application/x-bzip2": "bz2", "application/x-xz": "xz",
  "application/x-msdownload": "exe", "application/x-msdos-program": "exe", "application/vnd.microsoft.portable-executable": "exe",
  "application/x-msi": "msi", "application/x-ms-installer": "msi", "application/x-iso9660-image": "iso",
  "application/x-apple-diskimage": "dmg", "application/vnd.android.package-archive": "apk",
  "application/vnd.debian.binary-package": "deb", "application/x-rpm": "rpm",
  "application/pdf": "pdf", "application/epub+zip": "epub", "application/msword": "doc",
  "application/vnd.openxmlformats-officedocument.wordprocessingml.document": "docx",
  "application/vnd.ms-excel": "xls", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet": "xlsx",
  "application/vnd.ms-powerpoint": "ppt", "application/vnd.openxmlformats-officedocument.presentationml.presentation": "pptx",
  "application/x-bittorrent": "torrent",
  "video/mp4": "mp4", "video/x-matroska": "mkv", "video/webm": "webm", "video/quicktime": "mov",
  "video/x-msvideo": "avi", "video/x-ms-wmv": "wmv", "video/x-flv": "flv", "video/mpeg": "mpg",
  "audio/mpeg": "mp3", "audio/flac": "flac", "audio/x-flac": "flac", "audio/wav": "wav", "audio/x-wav": "wav",
  "audio/aac": "aac", "audio/mp4": "m4a", "audio/x-m4a": "m4a", "audio/ogg": "ogg"
};

function vdmMime(mime) {
  return String(mime || "").split(";")[0].trim().toLowerCase();
}

/** The file type of a browser download: from its name, then its link, then the server's content type. */
function vdmFileType(info) {
  return vdmExtensionOf(info.filename) || vdmExtensionOf(info.finalUrl) || vdmExtensionOf(info.url) ||
    VDM_MIME_EXT[vdmMime(info.mime)] || "";
}

/**
 * Decides if VDM takes a browser download. Pure, so it can be tested without a browser.
 * info: { url, finalUrl, filename, mime, totalBytes, byExtensionId, state }
 */
function vdmShouldCatch(info, settings) {
  if (!settings.enabled || info.byExtensionId) return false; // off, or started by an extension, not a person
  const url = info.finalUrl || info.url || "";
  if (!/^https?:/i.test(url)) return false; // blob:, data: and file: links stay in the browser
  if (info.state && info.state !== "in_progress") return false;
  const size = info.totalBytes > 0 ? info.totalBytes : 0;
  if (settings.extensions.includes(vdmFileType(info))) {
    return !(settings.minSizeKB > 0 && size > 0 && size < settings.minSizeKB * 1024);
  }
  // Any other big file, so no large download is missed. Web pages saved by the user stay in the browser.
  const mime = vdmMime(info.mime);
  return settings.catchLargerThanMB > 0 && size >= settings.catchLargerThanMB * 1024 * 1024 &&
    mime !== "text/html" && mime !== "application/xhtml+xml";
}

/** The browser's cookies for these links, so downloads that need a sign-in work in VDM. Never throws. */
async function vdmCookiesFor(urls) {
  const found = new Map();
  for (const u of [...new Set(urls.filter((x) => /^https?:/i.test(x || "")))].slice(0, 20)) {
    try {
      for (const c of await chrome.cookies.getAll({ url: u })) {
        found.set(`${c.domain}|${c.path}|${c.name}`, {
          name: c.name, value: c.value, domain: c.domain, path: c.path, secure: c.secure, hostOnly: c.hostOnly
        });
      }
    } catch (_) { /* no permission for this site */ }
  }
  return [...found.values()];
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

if (typeof module !== "undefined") {
  module.exports = { VDM_DEFAULTS, vdmShouldCatch, vdmFileType, vdmExtensionOf };
}
