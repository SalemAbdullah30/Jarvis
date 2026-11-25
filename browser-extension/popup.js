const api = globalThis.browser || globalThis.chrome;
const originLabel = document.getElementById("origin");
const statusLabel = document.getElementById("status");
const allowSite = document.getElementById("allow-site");
const allowAll = document.getElementById("allow-all");
const removeSite = document.getElementById("remove-site");
const EVERY_SITE = ["https://*/*", "http://*/*"];
let originPattern = "";
let site = "";

async function refresh() {
  const [tab] = await api.tabs.query({ active: true, currentWindow: true });
  let url;
  try { url = new URL(tab?.url || ""); } catch { url = null; }
  const everywhere = await api.permissions.contains({ permissions: ["scripting"], origins: EVERY_SITE });
  allowAll.disabled = everywhere;
  allowAll.textContent = everywhere ? "Allowed on every site" : "Allow JARVIS on every site";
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
  removeSite.disabled = !granted || everywhere;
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
allowAll.addEventListener("click", () => change(
  () => api.permissions.request({ permissions: ["scripting"], origins: EVERY_SITE }),
  "Allowed on every site.", "Not allowed."));
removeSite.addEventListener("click", () => site && change(
  () => api.permissions.remove({ origins: [originPattern] }),
  `Removed ${site}.`, `Couldn't remove ${site}.`));

refresh().catch(() => { statusLabel.textContent = "Could not inspect this browser page."; });
