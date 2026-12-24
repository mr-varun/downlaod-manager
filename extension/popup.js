const $ = (id) => document.getElementById(id);

async function init() {
  const settings = await vdmSettings();
  $("enabled").checked = settings.enabled;
  $("types").textContent = settings.extensions.join(", ");
  if (settings.skipNext) markSkip();

  const resp = await vdmSend({ action: "ping" });
  if (resp.ok) {
    $("status").textContent = `Connected to VDM ${resp.version || ""}`.trim();
    $("status").className = "status ok";
    if (Array.isArray(resp.captureExtensions) && resp.captureExtensions.length) {
      await chrome.storage.local.set({ extensions: resp.captureExtensions });
      $("types").textContent = resp.captureExtensions.join(", ");
    }
  } else if (resp.notInstalled) {
    $("status").textContent = "VDM isn't set up yet. Run VDM.exe once.";
    $("status").className = "status bad";
  } else {
    $("status").textContent = "VDM is closed. It opens when a download is caught.";
    $("status").className = "status";
  }

  const tabs = await chrome.tabs.query({ active: true, currentWindow: true });
  if (tabs[0] && /^https?:/.test(tabs[0].url || "") && vdmExtensionOf(tabs[0].url)) $("url").value = tabs[0].url;
}

function markSkip() {
  $("skip").textContent = "The next download will stay in the browser";
  $("skip").classList.add("done");
}

$("enabled").addEventListener("change", (e) => chrome.storage.local.set({ enabled: e.target.checked }));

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
  const resp = await vdmSend({ action: "add", url, referrer: (tabs[0] && tabs[0].url) || "", userAgent: navigator.userAgent, source: "popup" });
  $("status").textContent = resp.ok ? "Sent to VDM" : (resp.error || "VDM didn't take the link");
  $("status").className = resp.ok ? "status ok" : "status bad";
  if (resp.ok) $("url").value = "";
});

$("open").addEventListener("click", () => vdmSend({ action: "show" }));

init();
