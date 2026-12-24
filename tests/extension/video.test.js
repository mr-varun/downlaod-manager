// Tests how the extension finds videos on web pages.  Run: node --test tests/extension
const test = require("node:test");
const assert = require("node:assert");
const { vdmMediaFrom, vdmReadPlaylist, vdmVisibleMedia, vdmPickVideo, vdmYouTubeVideo, vdmReferrer, vdmVideoName } = require("../../extension/common.js");

const MB = 1024 * 1024;

test("streams and video files are found; pieces and small clips are not", () => {
  assert.equal(vdmMediaFrom({ url: "https://c.example/x/master.m3u8?t=1", contentType: "text/plain" }).kind, "hls");
  assert.equal(vdmMediaFrom({ url: "https://c.example/play?id=1", contentType: "application/vnd.apple.mpegurl; charset=utf-8" }).kind, "hls");
  assert.equal(vdmMediaFrom({ url: "https://c.example/v.mpd", contentType: "application/dash+xml" }).kind, "site");
  assert.deepEqual(vdmMediaFrom({ url: "https://c.example/v?id=2", contentType: "video/webm", contentLength: "1000", contentRange: "bytes 0-999/" + 9 * MB }),
    { kind: "file", url: "https://c.example/v?id=2", ext: "webm", size: 9 * MB });
  assert.equal(vdmMediaFrom({ url: "https://c.example/a.mp4", contentType: "application/octet-stream", contentLength: String(3 * MB) }).size, 3 * MB);
  assert.equal(vdmMediaFrom({ url: "https://c.example/a.mp4", contentType: "video/mp4" }).size, 0, "unknown size is still offered");

  assert.equal(vdmMediaFrom({ url: "https://c.example/ding.mp3", contentType: "audio/mpeg", contentLength: "20000" }), null);
  assert.equal(vdmMediaFrom({ url: "https://c.example/seg1.ts", contentType: "video/mp2t", contentLength: String(3 * MB) }), null);
  assert.equal(vdmMediaFrom({ url: "https://c.example/seg1.m4s", contentType: "video/mp4", contentLength: String(3 * MB) }), null);
  assert.equal(vdmMediaFrom({ url: "https://r1.googlevideo.com/videoplayback", contentType: "video/mp4", contentLength: String(3 * MB) }), null);
  assert.equal(vdmMediaFrom({ url: "https://c.example/v.m3u8", contentType: "text/html" }), null);
  assert.equal(vdmMediaFrom({ url: "blob:https://c.example/1", contentType: "video/mp4" }), null);
});

const master = vdmReadPlaylist('#EXTM3U\r\n#EXT-X-STREAM-INF:BANDWIDTH=1,RESOLUTION=640x360\r\nlow.m3u8\r\n#EXT-X-STREAM-INF:BANDWIDTH=9,RESOLUTION=1920x1080\r\n/hd.m3u8\r\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="a",URI="snd.m3u8"\r\n', "https://c.example/a/master.m3u8");

test("playlists give the qualities, the length, and live or DRM", () => {
  assert.deepEqual(master.heights, [1080, 360]);
  assert.deepEqual(master.children, ["https://c.example/a/low.m3u8", "https://c.example/hd.m3u8", "https://c.example/a/snd.m3u8"]);
  assert.ok(master.master && !master.live);
  const vod = vdmReadPlaylist("#EXTM3U\n#EXTINF:4.5,\na.ts\n#EXTINF:5.5,\nb.ts\n#EXT-X-ENDLIST\n", "https://c.example/");
  assert.equal(vod.duration, 10);
  assert.ok(!vod.live && !vod.protected);
  assert.ok(vdmReadPlaylist("#EXTM3U\n#EXTINF:4,\na.ts\n", "https://c.example/").live);
  assert.ok(vdmReadPlaylist('#EXTM3U\n#EXT-X-KEY:METHOD=SAMPLE-AES,URI="skd://x"\n#EXTINF:4,\na.ts\n', "https://c.example/").protected);
  assert.equal(vdmReadPlaylist("<html>", "https://c.example/"), null);
});

test("the list hides single qualities of a stream, and shows the newest first", () => {
  const list = [
    { kind: "hls", url: "https://c.example/a/master.m3u8", ...master },
    { kind: "hls", url: "https://c.example/hd.m3u8" },
    { kind: "hls", url: "https://c.example/drm.m3u8", protected: true },
    { kind: "file", url: "https://c.example/b.mp4", size: 5 * MB }
  ];
  assert.deepEqual(vdmVisibleMedia(list).map((m) => m.url), ["https://c.example/b.mp4", "https://c.example/a/master.m3u8"]);
});

test("the button picks the right video", () => {
  const list = [
    { kind: "hls", url: "https://c.example/main.m3u8", frameId: 0 },
    { kind: "hls", url: "https://c.example/frame.m3u8", frameId: 5 },
    { kind: "file", url: "https://c.example/ad.mp4", frameId: 0, size: 2 * MB }
  ];
  const at = (over) => ({ frameUrl: "https://site.example/p", pageUrl: "https://site.example/p", src: "blob:x", frameId: 0, ...over });
  assert.equal(vdmPickVideo(at(), list).url, "https://c.example/main.m3u8");
  assert.equal(vdmPickVideo(at({ frameId: 5 }), list).url, "https://c.example/frame.m3u8");
  assert.equal(vdmPickVideo(at({ src: "https://c.example/ad.mp4" }), list).size, 2 * MB);
  assert.deepEqual(vdmPickVideo(at({ src: "https://c.example/new.webm?x=1" }), []), { kind: "file", url: "https://c.example/new.webm?x=1", ext: "webm" });
  assert.deepEqual(vdmPickVideo(at(), []), { kind: "site", url: "https://site.example/p" });
  assert.equal(vdmPickVideo(at({ frameUrl: "https://vimeo.com/123" }), list).url, "https://vimeo.com/123");
  assert.equal(vdmPickVideo(at({ frameUrl: "https://www.youtube.com/embed/abcdef12345?rel=0" }), list).url, "https://www.youtube.com/watch?v=abcdef12345");
});

test("the source page is the frame the video plays in", () => {
  const page = "https://news.example/story?id=1", frame = "https://player.example/embed/9";
  assert.equal(vdmReferrer("https://player.example", frame, page), frame);
  assert.equal(vdmReferrer("https://player.example", page, page), "https://player.example/", "from the popup only the page is known");
  assert.equal(vdmReferrer("https://news.example", undefined, page), page);
  assert.equal(vdmReferrer(undefined, undefined, page), page);
  assert.equal(vdmReferrer("null", frame, page), frame);
});

test("YouTube addresses and titles", () => {
  assert.equal(vdmYouTubeVideo("https://m.youtube.com/watch?list=PL1&v=abcdef12345&t=5"), "https://www.youtube.com/watch?v=abcdef12345");
  assert.equal(vdmYouTubeVideo("https://www.youtube.com/shorts/abcdef12345"), "https://www.youtube.com/watch?v=abcdef12345");
  assert.equal(vdmYouTubeVideo("https://youtu.be/abcdef12345"), "https://youtu.be/abcdef12345");
  assert.equal(vdmYouTubeVideo("https://www.youtube.com/feed/history"), "");
  assert.equal(vdmYouTubeVideo("https://notyoutube.com/watch?v=abcdef12345"), "");
  assert.equal(vdmVideoName('(3) What? A "clip": 1/2 - YouTube'), "What A clip 1 2");
  assert.equal(vdmVideoName(""), "video");
});
