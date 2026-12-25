// Shared by the background worker and the popup.
const VDM_HOST = "com.varun.vdm";

const VDM_DEFAULTS = {
  enabled: true,
  skipNext: false,
  minSizeKB: 0,
  videoButton: true,    // show "Download this video" on videos in web pages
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
          resolve(response || { ok: false, error: "No answer from Saathi" });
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

// ------------------------------------------------------------ videos on web pages

// Sites whose videos only VDM's page reader (yt-dlp) can get. Same list as VideoSites.cs in the app.
const VDM_VIDEO_HOSTS = [
  "youtube.com", "youtu.be", "youtube-nocookie.com", "vimeo.com", "dailymotion.com", "dai.ly", "twitch.tv",
  "facebook.com", "fb.watch", "instagram.com", "twitter.com", "x.com", "tiktok.com", "reddit.com", "v.redd.it",
  "soundcloud.com", "bilibili.com", "rumble.com", "streamable.com", "ted.com", "vk.com", "ok.ru", "bitchute.com",
  "odysee.com", "bandcamp.com", "mixcloud.com", "linkedin.com", "pinterest.com", "imgur.com", "9gag.com"
];

function vdmOnVideoSite(url) {
  let host;
  try { host = new URL(url).hostname.toLowerCase(); } catch (_) { return false; }
  return VDM_VIDEO_HOSTS.some((h) => host === h || host.endsWith("." + h));
}

/** The address of the YouTube video this page (or embedded player) shows, or "". */
function vdmYouTubeVideo(url) {
  let u;
  try { u = new URL(url); } catch (_) { return ""; }
  const host = u.hostname.toLowerCase();
  if (host === "youtu.be") return /^\/[\w-]{6,}/.test(u.pathname) ? url : "";
  if (!/(^|\.)youtube(-nocookie)?\.com$/.test(host)) return "";
  if (u.pathname === "/watch") return u.searchParams.get("v") ? "https://www.youtube.com/watch?v=" + encodeURIComponent(u.searchParams.get("v")) : "";
  const m = /^\/(?:shorts|live|embed)\/([\w-]{6,})/.exec(u.pathname);
  return m ? "https://www.youtube.com/watch?v=" + m[1] : "";
}

const VDM_MEDIA_EXT = ["mp4", "webm", "m4v", "mov", "mkv", "flv", "avi", "mp3", "m4a", "ogg", "ogv", "wav", "flac", "aac"];
const VDM_MIN_MEDIA = 1024 * 1024; // smaller ones are clicks, previews and stream pieces

/**
 * Is this answer from a web server a video VDM can download? Pure.
 * info: { url, contentType, contentLength, contentRange }.  Returns { kind, url, ext, size } or null.
 */
function vdmMediaFrom(info) {
  const url = info.url || "";
  if (!/^https?:/i.test(url)) return null;
  if (/(^|\.)googlevideo\.com$/i.test(new URL(url).hostname)) return null; // YouTube's pieces: the page itself is offered
  const mime = vdmMime(info.contentType);
  const ext = vdmExtensionOf(url);
  if (mime.includes("mpegurl") || (ext === "m3u8" && mime !== "text/html")) return { kind: "hls", url, ext: "ts", size: 0 };
  if (mime === "application/dash+xml" || (ext === "mpd" && mime !== "text/html")) return { kind: "site", url, ext: "mp4", size: 0 };
  if (["ts", "m4s", "cmfv", "cmfa", "aac"].includes(ext) || mime === "video/mp2t") return null; // pieces of a stream
  const isMedia = /^(video|audio)\//.test(mime) ||
    (VDM_MEDIA_EXT.includes(ext) && (mime === "" || mime === "application/octet-stream" || mime === "binary/octet-stream"));
  if (!isMedia) return null;
  const range = /\/(\d+)\s*$/.exec(info.contentRange || "");
  const size = range ? Number(range[1]) : Number(info.contentLength) || 0;
  if (size > 0 && size < VDM_MIN_MEDIA) return null;
  return { kind: "file", url, ext: VDM_MEDIA_EXT.includes(ext) ? ext : VDM_MIME_EXT[mime] || "mp4", size };
}

/** Reads what the popup shows from an HLS playlist: qualities, the playlists it lists, length, live or DRM. */
function vdmReadPlaylist(text, baseUrl) {
  if (!/^\uFEFF?\s*#EXTM3U/.test(text || "")) return null;
  const lines = text.split(/\r?\n/).map((l) => l.trim()).filter(Boolean);
  const abs = (u) => { try { return new URL(u, baseUrl).href; } catch (_) { return ""; } };
  const out = { master: false, heights: [], children: [], duration: 0, live: false, protected: false };
  let variant = false;
  for (const l of lines) {
    if (l.startsWith("#EXT-X-STREAM-INF:")) {
      out.master = variant = true;
      const r = /RESOLUTION=(\d+)x(\d+)/.exec(l);
      if (r) out.heights.push(Math.min(Number(r[1]), Number(r[2])));
    } else if (l.startsWith("#EXT-X-MEDIA:") || l.startsWith("#EXT-X-I-FRAME-STREAM-INF:")) {
      const u = /URI="([^"]+)"/.exec(l);
      if (u) out.children.push(abs(u[1]));
    } else if (l.startsWith("#EXTINF:")) out.duration += parseFloat(l.slice(8)) || 0;
    else if (l.startsWith("#EXT-X-KEY:") && !/METHOD=(NONE|AES-128)/.test(l)) out.protected = true;
    else if (!l.startsWith("#") && variant) { out.children.push(abs(l)); variant = false; }
  }
  out.heights = [...new Set(out.heights)].sort((a, b) => b - a);
  out.live = !out.master && !lines.some((l) => l.startsWith("#EXT-X-ENDLIST") || l === "#EXT-X-PLAYLIST-TYPE:VOD");
  return out;
}

/** The videos worth showing: no single qualities of a stream whose full list is also there, no DRM, newest first. */
function vdmVisibleMedia(list) {
  const children = new Set(list.flatMap((m) => m.children || []));
  return list.filter((m) => !children.has(m.url) && !m.protected).reverse();
}

/**
 * What "Download this video" on a page should send to VDM. Pure.
 * where: { frameUrl, pageUrl, src, frameId }, list: the videos seen in this tab.
 */
function vdmPickVideo(where, list) {
  const yt = vdmYouTubeVideo(where.frameUrl) || vdmYouTubeVideo(where.pageUrl);
  if (yt) return { kind: "site", url: yt };
  const src = /^https?:/i.test(where.src || "") ? where.src : "";
  const seen = vdmVisibleMedia(list);
  if (src) {
    const known = seen.find((m) => m.url === src);
    if (known) return known;
    if (vdmExtensionOf(src) === "m3u8") return { kind: "hls", url: src };
    return { kind: "file", url: src, ext: VDM_MEDIA_EXT.includes(vdmExtensionOf(src)) ? vdmExtensionOf(src) : "mp4" };
  }
  // On the big video sites the page reader knows the right video better than the traffic does.
  if (vdmOnVideoSite(where.frameUrl)) return { kind: "site", url: where.frameUrl };
  const here = seen.filter((m) => m.frameId === where.frameId);
  const pool = here.length ? here : seen;
  return pool.find((m) => m.kind === "hls") || pool.find((m) => m.kind === "site") ||
    [...pool].sort((a, b) => (b.size || 0) - (a.size || 0))[0] ||
    { kind: "site", url: where.frameUrl || where.pageUrl };
}

/** The page to name as the video's source. A player in a frame of another site counts as that site. */
function vdmReferrer(origin, frameUrl, pageUrl) {
  const from = (u) => { try { return new URL(u).origin; } catch (_) { return ""; } };
  if (!/^https?:/i.test(origin || "")) return frameUrl || pageUrl || "";
  return [frameUrl, pageUrl].find((u) => u && from(u) === origin) || origin + "/";
}

/** A page title as a file name: "(3) My clip - YouTube" becomes "My clip". */
function vdmVideoName(title) {
  const t = String(title || "").replace(/^\(\d+\+?\)\s*/, "").replace(/ - YouTube$/, "")
    .replace(/[\\/:*?"<>|\u0000-\u001f]/g, " ").replace(/\s+/g, " ").trim().slice(0, 150);
  return t || "video";
}

if (typeof module !== "undefined") {
  module.exports = { VDM_DEFAULTS, vdmShouldCatch, vdmFileType, vdmExtensionOf, vdmMediaFrom, vdmReadPlaylist, vdmVisibleMedia, vdmPickVideo, vdmYouTubeVideo, vdmReferrer, vdmVideoName };
}
