// JARVIS Tab Control (Brave / Chromium, Manifest V3).
// - Talks ONLY to JARVIS on this PC: ws://127.0.0.1:<port>, with the secret token JARVIS
//   wrote into config.js when it created this folder.
// - "scripting" and site permissions are optional and user-granted from the popup (one site at a
//   time, only when the user clicks Allow in the popup). With that grant JARVIS can read which links, results
//   and videos are visible, click the one the owner names, and scroll — inside the page only. It never
//   moves the mouse or types, and it never reads form fields or passwords.
// - It only answers JARVIS's authenticated requests and reads back actual browser/player state.
if (typeof importScripts === "function") importScripts("config.js");
const api = globalThis.browser || globalThis.chrome;
// Protocol 12: "guide" (the page's clickable things with their positions, for "show me how").
// Protocol 11: "paste_image" (a screenshot pasted into a page the owner named). Protocol 10: "page" (visible items, click, scroll). Protocol 9: youtube_media reply fields. Bump it whenever a reply's fields change, so JARVIS
// can tell an old connected copy from the current one.
const PROTOCOL_VERSION = 15;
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

// Serialized into the page by scripting.executeScript, only on sites the owner allowed. Finds what is
// visible on screen right now (top to bottom, then left to right), clicks the one asked for, or
// scrolls. Reads only titles and link addresses; never form fields.
async function pageOperation(op, kind, number, text, direction, amount) {
  const vh = window.innerHeight, vw = window.innerWidth;
  const host = location.hostname;
  const youtube = /(^|\.)youtube\.com$/.test(host);
  const clean = (t) => (t || "").replace(/\s+/g, " ").trim();
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

  // Space hidden under a fixed header (YouTube's top bar and its chip row).
  let topInset = 0;
  for (const bar of document.querySelectorAll("#masthead-container, ytd-masthead, header, [role=banner], ytd-feed-filter-chip-bar-renderer, #chips-wrapper")) {
    const st = getComputedStyle(bar);
    if (st.position !== "fixed" && st.position !== "sticky") continue;
    const r = bar.getBoundingClientRect();
    if (r.top <= 4 && r.bottom < vh * 0.35 && r.width > vw * 0.5) topInset = Math.max(topInset, r.bottom);
  }
  const visible = (el) => {
    const r = el.getBoundingClientRect();
    if (r.width < 4 || r.height < 4) return 0;
    const st = getComputedStyle(el);
    if (st.visibility === "hidden" || st.display === "none" || Number(st.opacity) < 0.05) return 0;
    const top = Math.max(topInset, r.top), bottom = Math.min(vh, r.bottom);
    const left = Math.max(0, r.left), right = Math.min(vw, r.right);
    if (bottom <= top || right <= left) return 0;
    return ((bottom - top) * (right - left)) / (r.width * r.height);
  };
  const inChrome = (el) => !!el.closest("nav, header, footer, [role=navigation], [role=banner], [role=contentinfo], #guide, ytd-mini-guide-renderer, tp-yt-app-drawer");
  const item = (el, target, title) => ({ el, target, title: clean(title).slice(0, 160), href: target.href || "" });

  function videos() {
    if (youtube) {
      const cards = [...document.querySelectorAll(
        "ytd-rich-item-renderer, ytd-video-renderer, ytd-compact-video-renderer, ytd-grid-video-renderer, " +
        "ytd-playlist-video-renderer, ytd-reel-item-renderer, ytm-shorts-lockup-view-model, yt-lockup-view-model")]
        .filter((c) => !c.closest("ytd-ad-slot-renderer, ytd-in-feed-ad-layout-renderer, ytd-promoted-video-renderer") &&
                       !c.querySelector("ytd-ad-slot-renderer, ytd-display-ad-renderer, ytd-in-feed-ad-layout-renderer"));
      const outer = cards.filter((c) => !cards.some((o) => o !== c && o.contains(c)));
      return outer.map((card) => {
        const link = card.querySelector("a#video-title-link, a#video-title, a.yt-lockup-metadata-view-model-wiz__title, " +
          "a.yt-lockup-view-model-wiz__title, a[href*='/watch'], a[href*='/shorts/']");
        if (!link) return null;
        const titleEl = card.querySelector("#video-title, .yt-lockup-metadata-view-model-wiz__title, h3") || link;
        return item(card, link, titleEl.getAttribute("title") || titleEl.textContent || link.getAttribute("aria-label"));
      }).filter(Boolean);
    }
    return [...document.querySelectorAll("a[href]")]
      .filter((a) => /\/watch|\/video|\/shorts\/|vimeo\.com\/\d+/i.test(a.href) && !inChrome(a))
      .map((a) => item(a, a, a.textContent || a.getAttribute("aria-label") || a.title));
  }

  function results() {
    let anchors = [];
    if (/(^|\.)google\./.test(host)) anchors = [...document.querySelectorAll("#search a:has(h3), #rso a:has(h3)")];
    else if (/bing\.com$/.test(host)) anchors = [...document.querySelectorAll("#b_results li.b_algo h2 a")];
    else if (/duckduckgo\.com$/.test(host)) anchors = [...document.querySelectorAll("a[data-testid='result-title-a']")];
    else if (/search\.brave\.com$/.test(host)) anchors = [...document.querySelectorAll("#results [data-type='web'] a[href^='http']:not([href*='search.brave.com']), #results .snippet a.heading-serpresult")]
      .filter((a) => clean(a.textContent).length > 8);
    if (anchors.length === 0) anchors = [...document.querySelectorAll("main a:has(h2), main a:has(h3), main h2 a, main h3 a, article h2 a, article h3 a")];
    return anchors.filter((a) => !inChrome(a))
      .map((a) => item(a, a, (a.querySelector("h3, h2, .title") || a).textContent));
  }

  function links() {
    const found = results();
    if (found.length) return found;
    return [...document.querySelectorAll("a[href]")]
      .filter((a) => /^https?:/.test(a.href) && clean(a.textContent).length >= 2 && !inChrome(a))
      .map((a) => item(a, a, a.textContent || a.getAttribute("aria-label")));
  }

  function buttons() {
    return [...document.querySelectorAll("button, [role=button], input[type=submit], input[type=button], [role=tab], [role=menuitem]")]
      .filter((b) => !b.disabled && b.type !== "password")
      .map((b) => item(b, b, b.getAttribute("aria-label") || b.value || b.textContent || b.title));
  }

  function collect(which) {
    const list = which === "videos" ? videos() : which === "results" ? results() : which === "buttons" ? buttons()
      : which === "any" ? [...links(), ...buttons()] : links();
    const seen = new Set();
    const shown = list.filter((i) => {
      const key = i.href || i.title;
      if (!i.title && !i.href) return false;
      if (seen.has(key)) return false;
      seen.add(key);
      i.fraction = visible(i.el);
      return i.fraction >= 0.5;
    });
    shown.forEach((i) => { const r = i.el.getBoundingClientRect(); i.top = r.top; i.left = r.left; i.height = r.height; });
    shown.sort((a, b) => a.top - b.top);
    const rows = [];
    for (const i of shown) {
      const row = rows[rows.length - 1];
      if (row && i.top < row.top + Math.min(row.height, i.height) * 0.5) row.items.push(i);
      else rows.push({ top: i.top, height: i.height, items: [i] });
    }
    return rows.flatMap((r) => r.items.sort((a, b) => a.left - b.left));
  }

  function describe(list) {
    return list.slice(0, 20).map((i, n) => ({ n: n + 1, title: i.title, href: i.href }));
  }

  if (op === "items") {
    return { ok: true, url: location.href, kind, items: describe(collect(kind)), scrollY: Math.round(scrollY) };
  }

  if (op === "click") {
    const list = collect(kind);
    let chosen = null;
    if (Number.isInteger(number) && number !== 0) {
      chosen = number > 0 ? list[number - 1] : list[list.length + number];
      if (!chosen) return { ok: false, error_code: "PAGE_NO_SUCH_ITEM", count: list.length,
        error: `Only ${list.length} ${kind} are visible on screen right now.`, items: describe(list) };
    } else if (text) {
      const want = clean(text).toLowerCase();
      const words = want.split(" ").filter((w) => w.length > 1);
      const pool = list.length ? list : collect("any");
      let best = 0;
      for (const i of pool) {
        const t = i.title.toLowerCase();
        const score = t === want ? 100 : t.includes(want) ? 50 + want.length / Math.max(1, t.length) : words.filter((w) => t.includes(w)).length / Math.max(1, words.length) * 40;
        if (score > best) { best = score; chosen = i; }
      }
      if (best < 20) return { ok: false, error_code: "PAGE_NO_SUCH_ITEM", error: `Nothing visible matches "${text}".`, items: describe(list) };
    } else {
      return { ok: false, error_code: "PAGE_BAD_REQUEST", error: "Say which one: a number or its words." };
    }
    const target = chosen.target;
    const outline = target.style.outline, offset = target.style.outlineOffset;
    target.style.outline = "3px solid #3ad7ff";
    target.style.outlineOffset = "2px";
    await sleep(350);
    target.style.outline = outline;
    target.style.outlineOffset = offset;
    const before = location.href;
    target.click();
    return { ok: true, clicked: { title: chosen.title, href: chosen.href }, before };
  }

  if (op === "scroll") {
    const screens = Math.min(Math.max(Number(amount) || 1, 0.25), 10);
    const area = String(text || "").toLowerCase(); // "left" (a sidebar such as ChatGPT's chats), "right", or the main part
    const canScroll = (el) => !!el && el.scrollHeight > el.clientHeight + 4;
    const scrollableAt = (x, y) => {
      let el = document.elementFromPoint(x, y);
      while (el && el !== document.body && el !== document.documentElement) {
        if (/(auto|scroll|overlay)/.test(getComputedStyle(el).overflowY) && canScroll(el)) return el;
        el = el.parentElement;
      }
      return null;
    };
    let scroller = document.scrollingElement || document.documentElement;
    if (area === "left" || area === "right") {
      const x = area === "left" ? vw * 0.08 : vw * 0.92;
      scroller = [0.3, 0.5, 0.7].map((f) => scrollableAt(x, vh * f)).find(Boolean) || scroller;
    } else if (!canScroll(scroller)) {
      // Apps like ChatGPT scroll a panel, not the page: the panel in the middle, else the biggest one on screen.
      scroller = scrollableAt(vw / 2, vh / 2) || scroller;
      if (!canScroll(scroller)) {
        let best = null, bestArea = 0;
        for (const fx of [0.2, 0.5, 0.8]) for (const fy of [0.3, 0.6]) {
          const el = scrollableAt(vw * fx, vh * fy);
          const a = el ? el.clientWidth * el.clientHeight : 0;
          if (a > bestArea) { best = el; bestArea = a; }
        }
        if (best) scroller = best;
      }
    }
    const beforeY = scroller.scrollTop;
    const view = scroller === document.scrollingElement || scroller === document.documentElement ? vh : scroller.clientHeight;
    if (direction === "top") scroller.scrollTo({ top: 0, behavior: "instant" });
    else if (direction === "bottom") scroller.scrollTo({ top: scroller.scrollHeight, behavior: "instant" });
    else scroller.scrollBy({ top: (direction === "up" ? -1 : 1) * view * 0.8 * screens, behavior: "instant" });
    await sleep(300);
    const afterY = scroller.scrollTop;
    return { ok: true, moved: Math.round(afterY - beforeY), atTop: afterY <= 2,
             atBottom: afterY + view >= scroller.scrollHeight - 4 };
  }
  return { ok: false, error_code: "PAGE_BAD_REQUEST", error: "unknown page operation" };
}

// Serialized into the page by scripting.executeScript, only on sites the owner allowed. Pastes an image
// into the page's message box the way a paste would (a paste event carrying the file), with a drop
// or the page's own file picker as fallbacks. Optionally types a message and presses the page's Send.
async function pasteImageInPage(base64, text, send) {
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const bin = atob(base64);
  const bytes = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
  const file = new File([bytes], `screenshot-${new Date().toISOString().slice(0, 19).replace(/[:T]/g, "-")}.png`, { type: "image/png" });
  const visible = (el) => { const r = el.getBoundingClientRect(); return r.width > 20 && r.height > 10 && getComputedStyle(el).visibility !== "hidden"; };
  const editable = (el) => el && (el.isContentEditable || el.tagName === "TEXTAREA" || (el.tagName === "INPUT" && /^(text|search|)$/.test(el.type)));
  let target = editable(document.activeElement) && visible(document.activeElement) ? document.activeElement : null;
  if (!target) {
    target = [...document.querySelectorAll("#prompt-textarea, [contenteditable='true'][role='textbox'], div.ProseMirror[contenteditable='true'], [contenteditable='true'], textarea:not([readonly]):not([disabled])")]
      .find(visible) || null;
  }
  const transfer = () => { const dt = new DataTransfer(); dt.items.add(file); return dt; };
  let how = null;
  if (target) {
    target.focus();
    const paste = new ClipboardEvent("paste", { clipboardData: transfer(), bubbles: true, cancelable: true });
    target.dispatchEvent(paste);
    if (paste.defaultPrevented) how = "pasted";
    if (!how) {
      const drop = new DragEvent("drop", { dataTransfer: transfer(), bubbles: true, cancelable: true });
      target.dispatchEvent(drop);
      if (drop.defaultPrevented) how = "dropped";
    }
  }
  if (!how) {
    const input = [...document.querySelectorAll("input[type=file]")].find((i) => !i.disabled && (!i.accept || /image|\*/.test(i.accept)));
    if (input) {
      input.files = transfer().files;
      input.dispatchEvent(new Event("input", { bubbles: true }));
      input.dispatchEvent(new Event("change", { bubbles: true }));
      how = "attached";
    }
  }
  if (!how) return { ok: false, error_code: "PASTE_NO_TARGET", error: "This page has no message box or upload button I can put the image in." };
  if (text && target) {
    await sleep(250);
    target.focus();
    document.execCommand("insertText", false, text);
  }
  let sent = false;
  if (send) {
    // Wait for the upload to finish (the Send button is disabled until then), at most 20 s.
    for (let i = 0; i < 40 && !sent; i++) {
      await sleep(500);
      const button = [...document.querySelectorAll("button[data-testid='send-button'], button[aria-label='Send message'], button[aria-label='Send prompt'], button[aria-label*='Send' i], button[type=submit]")]
        .find((b) => visible(b) && !b.disabled && b.getAttribute("aria-disabled") !== "true");
      if (button) { button.click(); sent = true; }
    }
  }
  return { ok: true, how, sent, site: location.hostname, title: document.title };
}

// Types text into the message box of a page (DOM text insertion, never OS keystrokes). Sends only when asked.
// Runs in the page (only when the owner asks "what's this page about"): the readable text, newest layout first.
function readPage(max) {
  const pick = document.querySelector("article") || document.querySelector("main") || document.body;
  const text = (pick?.innerText || "").replace(/[ \t]+/g, " ").replace(/\n{3,}/g, "\n\n").trim();
  return { ok: true, kind: "page", title: document.title, url: location.href, text: text.slice(0, max) };
}

// Runs in YouTube's own page world (to reach its player): title, description and, if there is one, the transcript.
async function youtubeTranscript(max) {
  try {
    const player = document.getElementById("movie_player");
    const response = player && typeof player.getPlayerResponse === "function" ? player.getPlayerResponse() : window.ytInitialPlayerResponse;
    const details = response?.videoDetails || {};
    const tracks = response?.captions?.playerCaptionsTracklistRenderer?.captionTracks || [];
    const track = tracks.find((t) => /^en/.test(t.languageCode) && t.kind !== "asr") || tracks.find((t) => /^en/.test(t.languageCode)) || tracks[0];
    let transcript = "";
    if (track?.baseUrl) {
      try {
        const reply = await fetch(track.baseUrl + "&fmt=json3", { credentials: "include" });
        if (reply.ok) {
          const data = await reply.json();
          transcript = (data.events || []).map((e) => (e.segs || []).map((s) => s.utf8 || "").join("")).join(" ").replace(/\s+/g, " ").trim();
        }
      } catch { transcript = ""; }
    }
    return { ok: true, kind: "video", title: details.title || document.title, url: location.href,
             description: (details.shortDescription || "").slice(0, 3000), language: track?.languageCode || null, text: transcript.slice(0, max) };
  } catch (error) {
    return { ok: false, error_code: "PAGE_UNAVAILABLE", error: String(error?.message || error).slice(0, 160) };
  }
}

async function typeInPage(text, send, clear) {
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const visible = (el) => { const r = el.getBoundingClientRect(); return r.width > 20 && r.height > 10 && getComputedStyle(el).visibility !== "hidden"; };
  const editable = (el) => el && (el.isContentEditable || el.tagName === "TEXTAREA" || (el.tagName === "INPUT" && /^(text|search|)$/.test(el.type)));
  let target = editable(document.activeElement) && visible(document.activeElement) ? document.activeElement : null;
  if (!target) {
    target = [...document.querySelectorAll("#prompt-textarea, [contenteditable='true'][role='textbox'], div.ProseMirror[contenteditable='true'], [contenteditable='true'], textarea:not([readonly]):not([disabled])")]
      .find(visible) || null;
  }
  if (!target) return { ok: false, error_code: "PASTE_NO_TARGET", error: "This page has no message box I can type in." };
  target.focus();
  const now = () => (target.isContentEditable ? target.textContent : target.value) || "";
  if (clear) {
    // "delete that": empty this box only (select its own contents, then delete), never the rest of the page
    if (target.isContentEditable) {
      const range = document.createRange();
      range.selectNodeContents(target);
      const sel = getSelection(); sel.removeAllRanges(); sel.addRange(range);
    } else {
      target.select();
    }
    document.execCommand("delete", false);
    if (now().trim().length > 0 && (target.tagName === "TEXTAREA" || target.tagName === "INPUT")) {
      const proto = target.tagName === "TEXTAREA" ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
      Object.getOwnPropertyDescriptor(proto, "value").set.call(target, "");
      target.dispatchEvent(new Event("input", { bubbles: true }));
    }
    if (!text) return { ok: now().trim().length === 0, cleared: true, how: "cleared", sent: false, site: location.hostname, title: document.title,
      error: now().trim().length === 0 ? undefined : "The box didn't empty." };
  }
  document.execCommand("insertText", false, text);
  if (!now().includes(text)) {
    if (target.tagName !== "TEXTAREA" && target.tagName !== "INPUT") {
      return { ok: false, error_code: "PAGE_UNAVAILABLE", error: "The page didn't accept the text." };
    }
    const proto = target.tagName === "TEXTAREA" ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
    Object.getOwnPropertyDescriptor(proto, "value").set.call(target, now() + text);
    target.dispatchEvent(new Event("input", { bubbles: true }));
  }
  let sent = false;
  if (send) {
    for (let i = 0; i < 20 && !sent; i++) {
      await sleep(500);
      const button = [...document.querySelectorAll("button[data-testid='send-button'], button[aria-label='Send message'], button[aria-label='Send prompt'], button[aria-label*='Send' i], button[type=submit]")]
        .find((b) => visible(b) && !b.disabled && b.getAttribute("aria-disabled") !== "true");
      if (button) { button.click(); sent = true; }
    }
  }
  return { ok: true, how: "typed", sent, site: location.hostname, title: document.title };
}

// Serialized into the page for "show me how": lists the clickable things now in view with their
// positions (CSS pixels in the viewport), tags them so the guide can follow one as the page scrolls,
// and clicks one on request ("do it for me"). Reads names only, never what's typed in fields.
function guideInPage(op, n) {
  const clean = (t) => (t || "").replace(/\s+/g, " ").trim().slice(0, 70);
  const vw = innerWidth, vh = innerHeight;
  if (op === "elements") {
    document.querySelectorAll("[data-jarvis-guide]").forEach((el) => el.removeAttribute("data-jarvis-guide"));
    const sel = "a[href], button, [role=button], [role=link], [role=tab], [role=menuitem], [role=checkbox], [role=switch], " +
      "input:not([type=hidden]), select, textarea, summary, [contenteditable=true], [tabindex]:not([tabindex='-1'])[aria-label]";
    const out = [];
    for (const el of document.querySelectorAll(sel)) {
      const r = el.getBoundingClientRect();
      if (r.width < 6 || r.height < 6 || r.bottom < 0 || r.top > vh || r.right < 0 || r.left > vw) continue;
      const st = getComputedStyle(el);
      if (st.visibility === "hidden" || st.display === "none" || Number(st.opacity) < 0.1) continue;
      const tag = el.tagName.toLowerCase();
      const type = (el.getAttribute("type") || "").toLowerCase();
      const name = clean(el.getAttribute("aria-label") || (tag === "input" || tag === "textarea" ? el.getAttribute("placeholder") || (el.labels && el.labels[0] && el.labels[0].innerText) : "") ||
        el.innerText || el.getAttribute("title") || el.getAttribute("alt") || (type === "submit" || type === "button" ? el.value : ""));
      if (!name) continue;
      const kind = tag === "a" || el.getAttribute("role") === "link" ? "link" : tag === "input" && /^(checkbox|radio)$/.test(type) ? "checkbox"
        : tag === "input" || tag === "textarea" || el.isContentEditable ? "text box" : tag === "select" ? "dropdown"
        : el.getAttribute("role") === "tab" ? "tab" : "button";
      out.push({ el, name, kind, x: r.left, y: r.top, w: r.width, h: r.height });
      if (out.length >= 70) break;
    }
    out.sort((a, b) => Math.round(a.y / 12) - Math.round(b.y / 12) || a.x - b.x);
    return { ok: true, innerWidth: vw, innerHeight: vh, url: location.href, title: document.title,
      items: out.map((o, i) => { o.el.setAttribute("data-jarvis-guide", String(i + 1));
        return { n: i + 1, name: o.name, kind: o.kind, x: Math.round(o.x), y: Math.round(o.y), w: Math.round(o.w), h: Math.round(o.h) }; }) };
  }
  const el = document.querySelector(`[data-jarvis-guide="${Number(n)}"]`);
  if (op === "rect") {
    if (!el || !el.isConnected) return { ok: true, gone: true };
    const r = el.getBoundingClientRect();
    const st = getComputedStyle(el);
    const hidden = r.width < 2 || r.height < 2 || st.visibility === "hidden" || st.display === "none";
    return { ok: true, gone: hidden, innerWidth: vw, x: Math.round(r.left), y: Math.round(r.top), w: Math.round(r.width), h: Math.round(r.height), url: location.href };
  }
  if (op === "click") {
    if (!el) return { ok: false, error: "That item isn't on the page any more." };
    if (el.isContentEditable || /^(input|textarea|select)$/i.test(el.tagName)) { el.focus(); return { ok: true, focused: true }; }
    el.click();
    return { ok: true };
  }
  return { ok: false, error: "unknown guide operation" };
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
          // executeScript refuses undefined arguments, so absent values go as null.
          args: [args.action, args.seconds ?? null, args.percent ?? null],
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
    case "page": {
      const ops = new Set(["items", "click", "scroll"]);
      const kinds = new Set(["links", "results", "videos", "buttons", "any"]);
      if (!Number.isInteger(args.tabId) || !ops.has(args.op)) throw new Error("invalid page request");
      const kind = kinds.has(args.kind) ? args.kind : "links";
      const tab = await api.tabs.get(args.tabId);
      let url;
      try { url = new URL(tab.url || ""); } catch { url = null; }
      if (!url || !["http:", "https:"].includes(url.protocol)) {
        return { ok: false, error_code: "PAGE_NOT_SUPPORTED", error: "This tab isn't a normal web page." };
      }
      const granted = await api.permissions.contains({ permissions: ["scripting"], origins: [`${url.origin}/*`] });
      if (!granted) {
        return { ok: false, error_code: "PAGE_PERMISSION_REQUIRED", site: url.hostname,
          error: `Page control isn't allowed on ${url.hostname} yet.` };
      }
      let injected;
      try {
        injected = await api.scripting.executeScript({
          target: { tabId: args.tabId },
          func: pageOperation,
          args: [args.op, kind, Number.isInteger(args.number) ? args.number : null,
                 typeof args.text === "string" ? args.text.slice(0, 200) : null,
                 typeof args.direction === "string" ? args.direction : "down",
                 typeof args.amount === "number" ? args.amount : 1],
        });
      } catch (error) {
        return { ok: false, error_code: "PAGE_UNAVAILABLE",
          error: `The page didn't answer (${String(error?.message || error).slice(0, 160)}).` };
      }
      const result = injected?.[0]?.result;
      if (!result || typeof result !== "object") return { ok: false, error_code: "PAGE_UNAVAILABLE", error: "The page returned nothing." };
      if (args.op === "click" && result.ok) {
        // Give the click a moment; if a plain link didn't open, load its address in the same tab.
        await new Promise((r) => setTimeout(r, 1200));
        const after = await api.tabs.get(args.tabId).catch(() => null);
        const href = result.clicked?.href || "";
        if (after && after.url === result.before && /^https?:\/\//.test(href) && href !== result.before) {
          await api.tabs.update(args.tabId, { url: href });
          result.fallback = "navigated";
        }
        result.tab = after ? tabInfo(after) : null;
      }
      return result;
    }
    case "guide": {
      if (!Number.isInteger(args.tabId) || !["elements", "rect", "click"].includes(args.op)) throw new Error("invalid guide request");
      const tab = await api.tabs.get(args.tabId);
      let url;
      try { url = new URL(tab.url || ""); } catch { url = null; }
      if (!url || !["http:", "https:"].includes(url.protocol)) return { ok: false, error_code: "PAGE_NOT_SUPPORTED", error: "Not a web page." };
      const granted = await api.permissions.contains({ permissions: ["scripting"], origins: [`${url.origin}/*`] });
      if (!granted) return { ok: false, error_code: "PAGE_PERMISSION_REQUIRED", site: url.hostname, error: `Page control isn't allowed on ${url.hostname} yet.` };
      try {
        const injected = await api.scripting.executeScript({ target: { tabId: args.tabId }, func: guideInPage, args: [args.op, Number.isInteger(args.n) ? args.n : 0] });
        return injected?.[0]?.result || { ok: false, error: "The page returned nothing." };
      } catch (error) {
        return { ok: false, error_code: "PAGE_UNAVAILABLE", error: `The page didn't answer (${String(error?.message || error).slice(0, 160)}).` };
      }
    }
    case "paste_image": {
      if (!Number.isInteger(args.tabId) || typeof args.png !== "string" || args.png.length < 100) throw new Error("invalid paste request");
      const tab = await api.tabs.get(args.tabId);
      let url;
      try { url = new URL(tab.url || ""); } catch { url = null; }
      if (!url || !["http:", "https:"].includes(url.protocol)) {
        return { ok: false, error_code: "PAGE_NOT_SUPPORTED", error: "That tab isn't a normal web page." };
      }
      const granted = await api.permissions.contains({ permissions: ["scripting"], origins: [`${url.origin}/*`] });
      if (!granted) {
        return { ok: false, error_code: "PAGE_PERMISSION_REQUIRED", site: url.hostname, error: `Page control isn't allowed on ${url.hostname} yet.` };
      }
      try {
        const injected = await api.scripting.executeScript({
          target: { tabId: args.tabId },
          func: pasteImageInPage,
          args: [args.png, typeof args.text === "string" ? args.text.slice(0, 2000) : null, args.send === true],
        });
        return injected?.[0]?.result || { ok: false, error_code: "PAGE_UNAVAILABLE", error: "The page returned nothing." };
      } catch (error) {
        return { ok: false, error_code: "PAGE_UNAVAILABLE", error: `The page didn't answer (${String(error?.message || error).slice(0, 160)}).` };
      }
    }
    case "type": {
      if (!Number.isInteger(args.tabId) || typeof args.text !== "string" || (args.text.length === 0 && args.clear !== true)) throw new Error("invalid type request");
      const tab = await api.tabs.get(args.tabId);
      let url;
      try { url = new URL(tab.url || ""); } catch { url = null; }
      if (!url || !["http:", "https:"].includes(url.protocol)) {
        return { ok: false, error_code: "PAGE_NOT_SUPPORTED", error: "That tab isn't a normal web page." };
      }
      const granted = await api.permissions.contains({ permissions: ["scripting"], origins: [`${url.origin}/*`] });
      if (!granted) {
        return { ok: false, error_code: "PAGE_PERMISSION_REQUIRED", site: url.hostname, error: `Page control isn't allowed on ${url.hostname} yet.` };
      }
      try {
        const injected = await api.scripting.executeScript({
          target: { tabId: args.tabId },
          func: typeInPage,
          args: [args.text.slice(0, 2000), args.send === true, args.clear === true],
        });
        return injected?.[0]?.result || { ok: false, error_code: "PAGE_UNAVAILABLE", error: "The page returned nothing." };
      } catch (error) {
        return { ok: false, error_code: "PAGE_UNAVAILABLE", error: `The page didn't answer (${String(error?.message || error).slice(0, 160)}).` };
      }
    }
    case "read": {
      if (!Number.isInteger(args.tabId)) throw new Error("invalid read request");
      const tab = await api.tabs.get(args.tabId);
      let url;
      try { url = new URL(tab.url || ""); } catch { url = null; }
      if (!url || !["http:", "https:"].includes(url.protocol)) {
        return { ok: false, error_code: "PAGE_NOT_SUPPORTED", error: "That tab isn't a normal web page." };
      }
      const granted = await api.permissions.contains({ permissions: ["scripting"], origins: [`${url.origin}/*`] });
      if (!granted) {
        return { ok: false, error_code: "PAGE_PERMISSION_REQUIRED", site: url.hostname, error: `Page reading isn't allowed on ${url.hostname} yet.` };
      }
      const max = Math.min(Math.max(Number(args.max) || 16000, 1000), 30000);
      const video = /(^|\.)youtube\.com$/.test(url.hostname) && url.pathname === "/watch";
      try {
        const injected = await api.scripting.executeScript({
          target: { tabId: args.tabId },
          world: video ? "MAIN" : "ISOLATED",
          func: video ? youtubeTranscript : readPage,
          args: [max],
        });
        return injected?.[0]?.result || { ok: false, error_code: "PAGE_UNAVAILABLE", error: "The page returned nothing." };
      } catch (error) {
        return { ok: false, error_code: "PAGE_UNAVAILABLE", error: `The page didn't answer (${String(error?.message || error).slice(0, 160)}).` };
      }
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
