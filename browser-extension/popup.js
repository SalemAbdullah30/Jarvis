const api = globalThis.browser || globalThis.chrome;
const originLabel = document.getElementById("origin");
const mediaStatusLabel = document.getElementById("media-status");
const allowMediaButton = document.getElementById("allow-media");
const removeMediaButton = document.getElementById("remove-media");
let originPattern = "";
let site = "";
let youtubeSite = false;

async function refresh() {
  const [tab] = await api.tabs.query({ active: true, currentWindow: true });
  let url;
  try { url = new URL(tab?.url || ""); } catch { url = null; }
  if (!url || !["http:", "https:"].includes(url.protocol)) {
    originLabel.textContent = "This browser page has no JARVIS controls.";
    mediaStatusLabel.textContent = "YouTube controls are available only on an HTTPS YouTube page.";
    return;
  }
  site = url.origin;
  originPattern = `${site}/*`;
  originLabel.textContent = `Site: ${site}`;
  youtubeSite = url.protocol === "https:" &&
    (url.hostname === "youtube.com" || url.hostname.endsWith(".youtube.com"));
  allowMediaButton.disabled = true;
  removeMediaButton.disabled = true;
  if (!youtubeSite) {
    mediaStatusLabel.textContent = "YouTube controls are available only on an HTTPS YouTube page.";
    return;
  }
  const mediaGranted = await api.permissions.contains({
    permissions: ["scripting"], origins: [originPattern],
  });
  mediaStatusLabel.textContent = mediaGranted
    ? `Playback control is enabled only for ${site}.`
    : `Playback control is off for ${site}. JARVIS cannot control the player until you grant it.`;
  allowMediaButton.disabled = mediaGranted;
  removeMediaButton.disabled = !mediaGranted;
}

allowMediaButton.addEventListener("click", async () => {
  if (!youtubeSite || !site) return;
  try {
    const granted = await api.permissions.request({
      permissions: ["scripting"], origins: [originPattern],
    });
    mediaStatusLabel.textContent = granted
      ? `YouTube playback control granted only for ${site}.`
      : `YouTube playback control was not granted for ${site}.`;
    await refresh();
  } catch {
    mediaStatusLabel.textContent = `The browser did not grant YouTube playback control for ${site}.`;
  }
});

removeMediaButton.addEventListener("click", async () => {
  if (!youtubeSite || !site) return;
  try {
    const removed = await api.permissions.remove({
      permissions: ["scripting"], origins: [originPattern],
    });
    mediaStatusLabel.textContent = removed
      ? `YouTube playback permission was removed for ${site}.`
      : `YouTube playback permission could not be removed for ${site}.`;
    await refresh();
  } catch {
    mediaStatusLabel.textContent = `The browser could not remove YouTube permission for ${site}.`;
  }
});

refresh().catch(() => { mediaStatusLabel.textContent = "Could not inspect this browser page."; });
