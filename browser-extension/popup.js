const api = globalThis.browser || globalThis.chrome;
const originLabel = document.getElementById("origin");
const statusLabel = document.getElementById("status");
const allowSite = document.getElementById("allow-site");
const removeSite = document.getElementById("remove-site");
let originPattern = "";
let site = "";

// Permission is per site, and only the site on screen is ever asked for (one click, one site).
async function refresh() {
  const [tab] = await api.tabs.query({ active: true, currentWindow: true });
  let url;
  try { url = new URL(tab?.url || ""); } catch { url = null; }
  if (!url || !["http:", "https:"].includes(url.protocol)) {
    originLabel.textContent = "This browser page can't be controlled.";
    statusLabel.textContent = "";
    allowSite.disabled = removeSite.disabled = true;
    return;
  }
  site = url.origin;
  originPattern = `${site}/*`;
  originLabel.textContent = `Site: ${url.hostname}`;
  const granted = await api.permissions.contains({ permissions: ["scripting"], origins: [originPattern] });
  statusLabel.textContent = granted
    ? "JARVIS can click, scroll and control video on this site."
    : "JARVIS can switch and close this tab, but can't click on this page until you allow it.";
  allowSite.disabled = granted;
  removeSite.disabled = !granted;
}

async function change(request, okText, failText) {
  try {
    statusLabel.textContent = (await request()) ? okText : failText;
  } catch {
    statusLabel.textContent = failText;
  }
  await refresh();
}

allowSite.addEventListener("click", () => site && change(
  () => api.permissions.request({ permissions: ["scripting"], origins: [originPattern] }),
  `Allowed on ${site}.`, `Not allowed on ${site}.`));
removeSite.addEventListener("click", () => site && change(
  () => api.permissions.remove({ origins: [originPattern] }),
  `Removed ${site}.`, `Couldn't remove ${site}.`));

refresh().catch(() => { statusLabel.textContent = "Could not inspect this browser page."; });
