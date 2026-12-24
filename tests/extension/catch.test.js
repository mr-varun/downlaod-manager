// Tests the extension's "should VDM take this download?" rule.  Run: node --test tests/extension
const test = require("node:test");
const assert = require("node:assert");
const { VDM_DEFAULTS, vdmShouldCatch, vdmFileType } = require("../../extension/common.js");

const MB = 1024 * 1024;
const settings = { ...VDM_DEFAULTS };
const dl = (over) => ({ url: "https://example.com/get", filename: "", mime: "", totalBytes: 0, state: "in_progress", ...over });

test("file types in the list are caught, by name, link or content type", () => {
  assert.ok(vdmShouldCatch(dl({ filename: "C:\\Users\\x\\Downloads\\setup.EXE" }), settings));
  assert.ok(vdmShouldCatch(dl({ url: "https://example.com/files/movie.mkv?token=1" }), settings));
  assert.ok(vdmShouldCatch(dl({ finalUrl: "https://cdn.example.com/a/b/song.mp3" }), settings));
  assert.ok(vdmShouldCatch(dl({ mime: "application/x-7z-compressed; charset=binary" }), settings));
  assert.equal(vdmFileType(dl({ mime: "application/vnd.openxmlformats-officedocument.wordprocessingml.document" })), "docx");
});

test("any other big file is caught so nothing large is missed", () => {
  assert.ok(vdmShouldCatch(dl({ filename: "backup.vhdx", totalBytes: 50 * MB }), settings));
  assert.ok(vdmShouldCatch(dl({ mime: "application/octet-stream", totalBytes: 5 * MB }), settings));
  assert.ok(!vdmShouldCatch(dl({ mime: "application/octet-stream", totalBytes: 5 * MB - 1 }), settings));
  assert.ok(!vdmShouldCatch(dl({ filename: "data.bak", totalBytes: 0 }), settings), "unknown size stays in the browser");
  assert.ok(!vdmShouldCatch(dl({ filename: "page.html", mime: "text/html", totalBytes: 50 * MB }), settings));
  assert.ok(!vdmShouldCatch(dl({ filename: "backup.vhdx", totalBytes: 50 * MB }), { ...settings, catchLargerThanMB: 0 }));
});

test("small files and downloads VDM can't take stay in the browser", () => {
  assert.ok(!vdmShouldCatch(dl({ filename: "notes.txt", totalBytes: 2000 }), settings));
  assert.ok(!vdmShouldCatch(dl({ url: "blob:https://example.com/1", filename: "a.zip" }), settings));
  assert.ok(!vdmShouldCatch(dl({ url: "data:application/zip;base64,AA", filename: "a.zip" }), settings));
  assert.ok(!vdmShouldCatch(dl({ filename: "a.zip", byExtensionId: "abc" }), settings));
  assert.ok(!vdmShouldCatch(dl({ filename: "a.zip", state: "complete" }), settings));
  assert.ok(!vdmShouldCatch(dl({ filename: "a.zip" }), { ...settings, enabled: false }));
  assert.ok(!vdmShouldCatch(dl({ filename: "a.zip", totalBytes: 100 }), { ...settings, minSizeKB: 1 }));
});
