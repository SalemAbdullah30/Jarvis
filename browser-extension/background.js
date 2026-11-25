// JARVIS Tab Control (Brave / Chromium, Manifest V3).
// - Talks ONLY to JARVIS on this PC: ws://127.0.0.1:<port>, with the secret token JARVIS
//   wrote into config.js when it created this folder.
// - "scripting" and the exact current site permission are optional and user-granted from the
//   popup. Page scripts are limited to YouTube media controls after the user's separate grant.
// - It only answers JARVIS's authenticated requests and reads back actual browser/player state.
if (typeof importScripts === "function") importScripts("config.js");
const api = globalThis.browser || globalThis.chrome;
// Protocol 9: youtube_media reply fields. Bump it whenever a reply's fields change, so JARVIS
// can tell an old connected copy from the current one.
const PROTOCOL_VERSION = 9;
const EXTENSION_VERSION = (api.runtime.getManifest?.() || {}).version || "";

let socket = null;
let retry = 1000;

function send(message) {
  if (socket && socket.readyState === WebSocket.OPEN) socket.send(JSON.stringify(message));
}

function connect() {
  if (socket) return;
  try {
    socket = new WebSocket(`ws://127.0.0.1:${JARVIS.port}/jarvis?token=${JARVIS.token}`);
  } catch (error) {
    socket = null;
    setTimeout(connect, retry);
    return;
  }
  socket.onopen = () => { retry = 1000; send({ type: "hello", version: PROTOCOL_VERSION,
    extension: EXTENSION_VERSION }); };
  socket.onmessage = async (event) => {
    let request;
    try { request = JSON.parse(event.data); } catch { return; }
    if (!request || typeof request.id !== "number" || typeof request.action !== "string") return;
    let reply;
    try {
      reply = { id: request.id, ok: true, result: await handle(request.action, request.args || {}) };
    } catch (error) {
      reply = { id: request.id, ok: false, error: String((error && error.message) || error) };
    }
    send(reply);
  };
  socket.onclose = () => {
    socket = null;
    retry = Math.min(retry * 2, 30000);
    setTimeout(connect, retry);
  };
  socket.onerror = () => { try { socket.close(); } catch {} };
}

// An open WebSocket with traffic keeps the service worker alive (Chrome 116+); the alarm
// wakes it to reconnect after Brave suspends it or JARVIS restarts.
setInterval(() => send({ type: "ping" }), 20000);
api.alarms.create("jarvis-reconnect", { periodInMinutes: 0.5 });
api.alarms.onAlarm.addListener(() => connect());
api.runtime.onStartup.addListener(() => connect());
api.runtime.onInstalled.addListener(() => connect());
connect();

function safeUrl(url) {
  if (url === undefined || url === null || url === "") return undefined;  // Brave's new tab page
  if (typeof url !== "string" || !/^https?:\/\//i.test(url)) throw new Error("only http(s) addresses");
  return url;
}

function tabInfo(tab) {
  return { id: tab.id, windowId: tab.windowId, index: tab.index, title: tab.title || "",
           url: tab.url || tab.pendingUrl || "", active: tab.active, pinned: tab.pinned };
}

function isYoutubeUrl(value) {
  try {
    const url = new URL(value || "");
    return url.protocol === "https:" &&
      (url.hostname === "youtube.com" || url.hostname.endsWith(".youtube.com"));
  } catch { return false; }
}

function selectionSnapshot(windowId) {
  return Promise.all([
    api.tabs.query({ windowId, active: true }),
    api.windows.getLastFocused({ windowTypes: ["normal"] }).catch(() => null),
  ]).then(([tabs, focused]) => ({
    activeTabId: tabs[0]?.id ?? null,
    focusedWindowId: focused?.id ?? null,
  }));
}

// Serialized into YouTube's main frame by scripting.executeScript. No DOM clicks, keyboard
// events, page commands, or player UI automation: only HTMLMediaElement's standard API.
async function youtubeMediaOperation(action, seconds, percent) {
  const player = document.querySelector("#movie_player");
  const videos = player
    ? [...player.querySelectorAll("video.html5-main-video")].filter((video) => video.isConnected)
    : [];
  if (videos.length === 0) {
    return { ok: false, error_code: "YOUTUBE_PLAYER_UNAVAILABLE",
      error: "The YouTube main video player is not ready." };
  }
  if (videos.length !== 1) {
    return { ok: false, error_code: "YOUTUBE_PLAYER_AMBIGUOUS",
      error: "More than one YouTube main video player is present." };
  }
  const video = videos[0];
  const state = () => ({
    paused: Boolean(video.paused),
    currentTime: Number.isFinite(video.currentTime) ? video.currentTime : null,
    duration: Number.isFinite(video.duration) ? video.duration : null,
    volume: Number.isFinite(video.volume) ? video.volume : null,
    muted: Boolean(video.muted),
    title: String(document.title || "").replace(/\s*[-|]\s*YouTube\s*$/i, "").trim(),
    readyState: Number(video.readyState),
  });
  const before = state();
  try {
    if (action === "play") {
      await video.play(); // One attempt only. Preserve the browser's autoplay decision.
      await new Promise((resolve) => setTimeout(resolve, 120));
    } else if (action === "pause") {
      video.pause();
    } else if (action === "seek_forward" || action === "seek_backward") {
      if (!Number.isFinite(video.duration) || video.duration <= 0 ||
          !Number.isFinite(video.currentTime)) {
        return { ok: false, error_code: "YOUTUBE_SEEK_UNAVAILABLE",
          error: "Seeking is unavailable until the video duration is known.", before };
      }
      const direction = action === "seek_forward" ? 1 : -1;
      const requested = video.currentTime + direction * seconds;
      const target = Math.min(video.duration, Math.max(0, requested));
      if (Math.abs(target - video.currentTime) < 0.05) {
        return { ok: false, error_code: "YOUTUBE_SEEK_LIMIT",
          error: direction > 0 ? "The video is already at its end." : "The video is already at its start.",
          before };
      }
      video.currentTime = target;
      if (!Number.isFinite(video.currentTime) || Math.abs(video.currentTime - target) > 1) {
        return { ok: false, error_code: "YOUTUBE_STATE_UNVERIFIED",
          error: "The video did not accept the requested seek position.", before,
          state: state() };
      }
    } else if (action === "set_volume") {
      video.volume = percent / 100;
    } else if (action === "mute") {
      video.muted = true;
    } else if (action === "unmute") {
      video.muted = false;
    } else if (action !== "status") {
      return { ok: false, error_code: "INVALID_ARGUMENT", error: "Unknown media action." };
    }
  } catch (error) {
    const name = String(error?.name || "");
    if (action === "play" && name === "NotAllowedError") {
      return { ok: false, error_code: "YOUTUBE_AUTOPLAY_BLOCKED",
        error: "HTMLMediaElement.play() was rejected with NotAllowedError.", before };
    }
    return { ok: false, error_code: "YOUTUBE_STATE_UNVERIFIED",
      error: `HTMLMediaElement rejected the operation (${name || "unknown error"}).`, before };
  }
  const after = state();
  const verified = action === "play" ? after.paused === false
    : action === "pause" ? after.paused === true
    : action === "set_volume" ? after.volume !== null && Math.abs(after.volume - percent / 100) < 0.011
    : action === "mute" ? after.muted === true
    : action === "unmute" ? after.muted === false
    : action === "seek_forward" || action === "seek_backward"
      ? after.currentTime !== null && before.currentTime !== null &&
        (action === "seek_forward" ? after.currentTime >= before.currentTime
          : after.currentTime <= before.currentTime)
      : action === "status";
  return verified
    ? { ok: true, before, state: after,
        seek_limited: (action === "seek_forward" || action === "seek_backward") &&
          Math.abs((after.currentTime - before.currentTime) -
            (action === "seek_forward" ? seconds : -seconds)) > 1 }
    : { ok: false, error_code: "YOUTUBE_STATE_UNVERIFIED",
        error: "The YouTube player state did not match the requested action.", before, state: after };
}

async function handle(action, args) {
  switch (action) {
    case "list": {
      const windows = await api.windows.getAll({ populate: true, windowTypes: ["normal"] });
      let last = null;
      try { last = await api.windows.getLastFocused({ windowTypes: ["normal"] }); } catch {}
      return windows.map((w) => ({
        id: w.id, focused: w.focused, lastFocused: !!last && last.id === w.id, state: w.state,
        left: w.left, top: w.top, width: w.width, height: w.height,
        tabs: (w.tabs || []).map(tabInfo),
      }));
    }
    case "youtube_media": {
      const actions = new Set(["status", "play", "pause", "seek_forward", "seek_backward",
                               "set_volume", "mute", "unmute"]);
      if (!Number.isInteger(args.tabId) || !Number.isInteger(args.windowId) ||
          !actions.has(args.action)) throw new Error("invalid YouTube media request");
      if ((args.action === "seek_forward" || args.action === "seek_backward") &&
          (!Number.isInteger(args.seconds) || args.seconds < 1 || args.seconds > 600)) {
        throw new Error("invalid YouTube seek distance");
      }
      if (args.action === "set_volume" &&
          (!Number.isInteger(args.percent) || args.percent < 0 || args.percent > 100)) {
        throw new Error("invalid YouTube volume");
      }
      const before = await api.tabs.get(args.tabId);
      if (before.windowId !== args.windowId) {
        return { ok: false, error_code: "YOUTUBE_TAB_STALE",
          error: "The tab moved to another browser window." };
      }
      if (!isYoutubeUrl(before.url || before.pendingUrl)) {
        return { ok: false, error_code: "YOUTUBE_NOT_SUPPORTED",
          error: "Only HTTPS youtube.com video pages are supported." };
      }
      const origin = new URL(before.url || before.pendingUrl).origin;
      const originPattern = `${origin}/*`;
      const granted = await api.permissions.contains({
        permissions: ["scripting"], origins: [originPattern],
      });
      if (!granted) {
        return { ok: false, error_code: "YOUTUBE_PERMISSION_REQUIRED",
          error: `JARVIS has no user-granted scripting permission for ${origin}.` };
      }
      const selectionBefore = await selectionSnapshot(args.windowId);
      let injected;
      try {
        injected = await api.scripting.executeScript({
          target: { tabId: args.tabId },
          func: youtubeMediaOperation,
          args: [args.action, args.seconds, args.percent],
        });
      } catch (error) {
        const detail = String(error?.message || error);
        if (/frame|tab|receiving end|cannot access|discarded/i.test(detail)) {
          return { ok: false, error_code: "YOUTUBE_PLAYER_UNAVAILABLE",
            error: "The YouTube page is unavailable or has not finished loading." };
        }
        return { ok: false, error_code: "YOUTUBE_STATE_UNVERIFIED",
          error: `The browser rejected script execution (${detail.slice(0, 180)}).` };
      }
      const operation = injected?.[0]?.result;
      const after = await api.tabs.get(args.tabId).catch(() => null);
      if (!after || after.windowId !== args.windowId || after.url !== before.url) {
        return { ok: false, error_code: "YOUTUBE_TAB_STALE",
          error: "The YouTube tab closed or navigated during the operation." };
      }
      const selectionAfter = await selectionSnapshot(args.windowId);
      if (selectionAfter.activeTabId !== selectionBefore.activeTabId ||
          selectionAfter.focusedWindowId !== selectionBefore.focusedWindowId) {
        return { ok: false, error_code: "YOUTUBE_BROWSER_SELECTION_CHANGED",
          error: "The active browser tab or focused browser window changed during the operation.",
          before: operation?.before, state: operation?.state,
          active_tab_preserved: selectionAfter.activeTabId === selectionBefore.activeTabId,
          focused_window_preserved: selectionAfter.focusedWindowId === selectionBefore.focusedWindowId };
      }
      if (!operation || typeof operation !== "object") {
        return { ok: false, error_code: "YOUTUBE_PLAYER_UNAVAILABLE",
          error: "The YouTube player returned no state." };
      }
      return { ...operation, tab: tabInfo(after),
        active_tab_preserved: true, focused_window_preserved: true };
    }
    case "activate": {
      const tab = await api.tabs.update(args.tabId, { active: true });
      await api.windows.update(tab.windowId, { focused: true });
      return tabInfo(await api.tabs.get(args.tabId));
    }
    case "create": {
      const tab = await api.tabs.create({ url: safeUrl(args.url), active: true,
                                          windowId: args.windowId || undefined });
      await api.windows.update(tab.windowId, { focused: true });
      return tabInfo(await api.tabs.get(tab.id));
    }
    case "navigate": {
      await api.tabs.update(args.tabId, { url: safeUrl(args.url) });
      return tabInfo(await api.tabs.get(args.tabId));
    }
    case "close": {
      await api.tabs.remove(args.tabId);
      try { await api.tabs.get(args.tabId); return { closed: false }; }
      catch { return { closed: true }; }
    }
    case "move": {
      if (args.windowId) {
        await api.tabs.move(args.tabId, { windowId: args.windowId, index: -1 });
        await api.tabs.update(args.tabId, { active: true });
        await api.windows.update(args.windowId, { focused: true });
      } else {
        await api.windows.create({ tabId: args.tabId, focused: true });
      }
      return tabInfo(await api.tabs.get(args.tabId));
    }
    default:
      throw new Error("unknown action");
  }
}
