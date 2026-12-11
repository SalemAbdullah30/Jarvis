// JARVIS HUD. Talks only to JARVIS on this PC (same address), with the session key it was opened with.
// Window titles, tab titles and replies are shown with textContent only: they are data, never markup.
"use strict";

const KEY = new URLSearchParams(location.search).get("k") || sessionStorage.getItem("jarvisKey") || "";
sessionStorage.setItem("jarvisKey", KEY);
const $ = (id) => document.getElementById(id);

async function api(path, body) {
  const res = await fetch("/api/" + path, {
    method: body === undefined ? "GET" : "POST",
    headers: { "X-Jarvis-Key": KEY, "Content-Type": "application/json" },
    body: body === undefined ? undefined : JSON.stringify(body),
    cache: "no-store",
  });
  let data = {};
  try { data = await res.json(); } catch { /* empty */ }
  if (!res.ok) {
    const msg = data.message || (data.problems && data.problems.join(" ")) || data.error || `HTTP ${res.status}`;
    throw new Error(msg);
  }
  return data;
}

function el(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (k === "class") node.className = v;
    else if (k === "text") node.textContent = v;
    else if (k.startsWith("on")) node.addEventListener(k.slice(2), v);
    else if (k === "style") node.setAttribute("style", v);
    else node.setAttribute(k, v);
  }
  for (const c of children) if (c !== null && c !== undefined) node.append(c);
  return node;
}

let toastTimer;
function toast(text, bad = false) {
  const t = $("toast");
  t.textContent = text;
  t.classList.toggle("bad", bad);
  t.classList.add("show");
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.remove("show"), 3200);
}

async function act(path, body, okText) {
  try {
    const r = await api(path, body);
    if (okText !== null) toast(okText || r.message || "Done.");
    return r;
  } catch (e) {
    toast(e.message, true);
    return null;
  }
}

// ---------------------------------------------------------------- clock
function tickClock() {
  const now = new Date();
  $("clockTime").textContent = now.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  $("clockDate").textContent = now.toLocaleDateString([], { weekday: "long", day: "numeric", month: "long" });
}

// ---------------------------------------------------------------- state
const STATE_TEXT = { ready: "Ready", listening: "Listening", thinking: "Thinking", speaking: "Speaking", paused: "Paused" };
let state = { state: "ready", mic_level: 0, gaming: false };
let connected = false;

async function pollState() {
  try {
    state = await api("state");
    if (!connected) { connected = true; $("overlay").classList.add("hidden"); }
    renderState();
  } catch {
    connected = false;
    $("stateText").textContent = "JARVIS isn't answering";
  }
}

function renderState() {
  document.body.dataset.state = state.state;
  document.body.dataset.gaming = String(state.gaming);
  $("stateText").textContent = state.gaming && state.state === "ready" ? "Gaming" : STATE_TEXT[state.state] || state.state;
  $("modeChip").textContent = state.mode;
  $("gameChip").classList.toggle("hidden", !state.game);
  $("gameChip").textContent = state.game ? "Game: " + state.game : "";
  const ptt = state.ptt || {};
  $("pttHint").textContent = ptt.enabled
    ? `${ptt.mode === "hold" ? "Hold" : "Tap"} ${ptt.key}, or click the ring, to talk`
    : "Push-to-talk is paused";
  $("pttToggle").checked = !!ptt.enabled;
  for (const b of document.querySelectorAll("#modeSeg button"))
    b.classList.toggle("active", b.dataset.mode === modeKey(state.chosen_mode));
  $("modeHint").textContent = state.gaming
    ? "A game is running: JARVIS stays quiet and keeps the GPU free."
    : { Standby: "Models unload after each answer.", Normal: "Model stays warm for a while after use.", "Maximum AI": "Model stays loaded for instant answers." }[state.mode] || "";

  const last = state.last || {};
  $("capYou").textContent = last.heard || "";
  const j = $("capJarvis");
  j.textContent = last.problem || last.reply || (last.heard === "" ? "I didn't catch any words." : "");
  j.classList.toggle("problem", !!last.problem);
  $("stopSpeaking").classList.toggle("hidden", state.state !== "speaking");

  setPill("pillSpeech", state.speech_running ? "on" : "idle", state.speech_running ? "Hearing: loaded" : "Hearing: starts on use");
  setPill("pillVoice", state.voice ? "on" : "off", state.voice ? "Voice: " + state.voice : "Voice: not set up");
  setPill("pillBrave", state.browser ? "on" : "off", state.browser ? "Brave: connected" : "Brave: not connected");
  renderTimers(state.timers || []);
  renderLinks(state.links);
  if (drawerOpen) renderMicMeter();
}

// ---------------------------------------------------------------- connections (the same reading the island shows)
let btBusy = false;
function renderLinks(l) {
  if (!l) return;
  $("netTitle").textContent = l.network_title || "Network";
  $("netDetail").textContent = l.network_detail || "";
  $("netIcon").querySelector("use").setAttribute("href", "#i-" + ({ wifi: "wifi", ethernet: "eth" }[l.network_kind] || "off"));
  $("btDetail").textContent = l.bluetooth_detail || "";
  const t = $("btToggle");
  if (!btBusy) t.checked = l.bluetooth_on === true;
  t.disabled = !l.loaded || l.bluetooth_on == null;
  const devices = l.devices || [];
  const sig = devices.join("|") + "/" + l.bluetooth_on;
  const list = $("btDevices");
  if (list.dataset.sig === sig) return;
  list.dataset.sig = sig;
  list.replaceChildren(...(devices.length ? devices.map((d) => el("li", {},
    svgUse("i-head"), el("span", { text: d }), el("span", { text: "Connected" })))
    : [el("li", { class: "empty", text: l.bluetooth_on === false ? "Bluetooth is off." : "No Bluetooth device connected." })]));
}
// An icon from the page's own set: a copy of the hidden template, pointed at the symbol.
function svgUse(id) {
  const s = $("iconTemplate").cloneNode(true);
  s.removeAttribute("id");
  s.classList.remove("hidden");
  s.querySelector("use").setAttribute("href", "#" + id);
  return s;
}
function greet() {
  const h = new Date().getHours();
  const who = ownerName;
  $("greeting").textContent = (h < 5 ? `Working late, ${who}.` : h < 12 ? `Good morning, ${who}.` : h < 18 ? `Good afternoon, ${who}.` : `Good evening, ${who}.`);
}

function modeKey(chosen) {
  return { Standby: "standby", Normal: "normal", MaximumAI: "maximum_ai" }[chosen] || "normal";
}

function setPill(id, cls, title) {
  const p = $(id);
  p.className = "pill " + cls;
  p.title = title;
}

// ---------------------------------------------------------------- system
function setGauge(id, value, max, text, warnAt, hotAt) {
  const g = $(id);
  const v = value == null ? 0 : Math.max(0, Math.min(1, value / max));
  g.querySelector(".value").style.strokeDashoffset = String(264 * (1 - v));
  g.querySelector("b").textContent = value == null ? "--" : text;
  g.classList.toggle("warn", value != null && value >= warnAt && value < hotAt);
  g.classList.toggle("hot", value != null && value >= hotAt);
}

async function pollSystem() {
  try {
    const s = await api("system");
    setGauge("gCpu", s.cpu, 100, Math.round(s.cpu) + "%", 70, 90);
    const gpu = s.gpu;
    setGauge("gGpu", gpu ? gpu.load : null, 100, gpu ? Math.round(gpu.load) + "%" : "", 80, 95);
    setGauge("gTemp", gpu ? gpu.temp : null, 100, gpu ? Math.round(gpu.temp) + "°" : "", 75, 85);
    $("ramBar").style.width = s.ram_load + "%";
    $("ramText").textContent = `${s.ram_used} / ${Math.round(s.ram_total)} GB`;
    $("vramBar").style.width = gpu ? (100 * gpu.vram_used / gpu.vram_total) + "%" : "0";
    $("vramText").textContent = gpu ? `${gpu.vram_used} / ${Math.round(gpu.vram_total)} GB` : "no NVIDIA";
    const list = $("topList");
    list.replaceChildren(...(s.top || []).slice(0, 5).map((p) =>
      el("li", {}, el("b", { text: p.name }), el("span", { class: "num", text: p.mb >= 1024 ? (p.mb / 1024).toFixed(1) + " GB" : p.mb + " MB" }))));
    const m = s.model || {};
    setPill("pillModel", !m.ollama ? "off" : m.loaded ? "on" : "idle",
      !m.ollama ? "Ollama isn't running" : `${m.name}: ${m.loaded ? "loaded in video memory" : "not loaded (loads on use)"}`);
  } catch { /* shown by state */ }
}

// ---------------------------------------------------------------- timers
function fmt(sec) {
  const h = Math.floor(sec / 3600), m = Math.floor(sec % 3600 / 60), s = sec % 60;
  return h ? `${h}:${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}` : `${m}:${String(s).padStart(2, "0")}`;
}

let timerSig = "";
function renderTimers(timers) {
  const list = $("timerList");
  const sig = timers.map((t) => t.label).join("|");
  if (sig !== timerSig) {
    timerSig = sig;
    list.replaceChildren(...(timers.length ? timers.map((t) =>
      el("li", { "data-label": t.label },
        el("span", { text: t.label }),
        el("span", { class: "num left" }),
        el("button", { text: "Cancel", onclick: () => act("timer", { cancel: t.label }) }),
        el("div", { class: "bar" }, el("i")))) : [el("li", { class: "empty", text: "No timers running." })]));
  }
  for (const t of timers) {
    const li = list.querySelector(`li[data-label="${CSS.escape(t.label)}"]`);
    if (!li) continue;
    li.querySelector(".left").textContent = fmt(t.left);
    li.querySelector(".bar i").style.width = (100 * (1 - t.left / Math.max(1, t.total))) + "%";
  }
}

// ---------------------------------------------------------------- desktop
let selectedWindow = null;
async function pollDesktop() {
  try {
    const d = await api("desktop");
    const map = $("monitorMap");
    const ms = d.monitors || [];
    if (ms.length) {
      const minX = Math.min(...ms.map((m) => m.left)), maxX = Math.max(...ms.map((m) => m.left + m.width));
      const minY = Math.min(...ms.map((m) => m.top)), maxY = Math.max(...ms.map((m) => m.top + m.height));
      const w = map.clientWidth || 340, h = 96;
      const scale = Math.min(w / (maxX - minX), h / (maxY - minY));
      const offX = (w - (maxX - minX) * scale) / 2;
      map.replaceChildren(...ms.map((m) => el("div", {
        class: "monitor" + (m.primary ? " primary" : ""),
        style: `left:${offX + (m.left - minX) * scale}px;top:${(m.top - minY) * scale}px;width:${m.width * scale - 4}px;height:${m.height * scale - 4}px`,
        title: m.label,
      }, el("b", { text: String(m.number) }), el("span", { text: m.primary ? "main" : `${m.width}×${m.height}` }))));
    }
    const wins = d.windows || [];
    if (selectedWindow && !wins.some((x) => x.handle === selectedWindow.handle)) selectedWindow = null;
    $("windowList").replaceChildren(...(wins.length ? wins.map((x) => el("li", {
      class: selectedWindow && selectedWindow.handle === x.handle ? "selected" : "",
      title: x.title,
      onclick: () => { selectedWindow = x; renderWinSel(); pollDesktop(); },
    }, el("span", { class: "app", text: x.app }), el("span", { class: "title", text: x.title }),
      el("span", { class: "mon", title: `Monitor ${x.monitor}${x.state === "normal" ? "" : ", " + x.state}`,
        text: (x.state === "normal" ? "" : (x.state === "maximized" ? "max" : "min") + " · ") + "M" + x.monitor }))) :
      [el("li", { class: "empty", text: "No app windows open." })]));
    renderWinSel();
  } catch { /* shown by state */ }
}

function renderWinSel() {
  $("winSel").textContent = selectedWindow ? `${selectedWindow.app} — ${selectedWindow.title}` : "Select a window";
  for (const b of document.querySelectorAll("#winActions button")) b.disabled = !selectedWindow;
}

// ---------------------------------------------------------------- Brave tabs
async function pollTabs() {
  try {
    const t = await api("tabs");
    const list = $("tabList");
    if (!t.connected) {
      list.replaceChildren(el("li", { class: "empty", text: "Brave isn't connected. Open Brave with the JARVIS Tab Control extension on." }));
      return;
    }
    const items = [];
    (t.windows || []).forEach((w, i) => {
      if (t.windows.length > 1) items.push(el("li", { class: "group", text: i === 0 ? "Window in use" : `Window ${i + 1}` }));
      for (const tab of w.tabs) {
        items.push(el("li", {
          class: tab.active ? "active" : "", title: tab.title,
          onclick: () => act("tab", { action: "activate", tab_id: tab.id }, null).then(pollTabs),
        }, el("span", { class: "idx", text: String(tab.index) }),
          el("span", { class: "t" }, document.createTextNode(tab.title || "New tab"), el("small", { text: tab.site })),
          el("button", { class: "x", text: "✕", "aria-label": "Close tab", onclick: (e) => { e.stopPropagation(); act("tab", { action: "close", tab_id: tab.id }, null).then(pollTabs); } })));
      }
    });
    list.replaceChildren(...(items.length ? items : [el("li", { class: "empty", text: "No tabs open." })]));
  } catch { /* shown by state */ }
}

// ---------------------------------------------------------------- sound
async function readVolume() {
  try {
    const r = await api("volume");
    const m = /(\d+)%/.exec(r.message || "");
    if (m) { $("volume").value = m[1]; $("volText").textContent = m[1] + "%"; }
    $("muteBtn").textContent = /muted/.test(r.message) ? "Unmute" : "Mute";
  } catch { /* ignore */ }
}

// ---------------------------------------------------------------- launch and favourites
const FAV_KEY = "jarvisFavs";
function favs() { try { return JSON.parse(localStorage.getItem(FAV_KEY)) || []; } catch { return []; } }
function saveFavs(list) { try { localStorage.setItem(FAV_KEY, JSON.stringify(list)); } catch { /* ignore */ } }
let games = new Set();

function renderFavs() {
  const list = favs();
  $("favs").replaceChildren(...(list.length ? list.map((name) => el("button", {
    title: "Launch " + name, onclick: () => launch(name),
  }, document.createTextNode(name), el("span", {
    class: "rm", text: "✕", title: "Remove",
    onclick: (e) => { e.stopPropagation(); saveFavs(favs().filter((n) => n !== name)); renderFavs(); },
  }))) : [el("span", { class: "hint", text: "Launch something, then press ★ to pin it here." })]),
  el("button", { text: "★", title: "Pin what's in the launch box", onclick: () => {
    const name = $("launchInput").value.trim();
    if (!name) return toast("Type an app or game in the launch box first.");
    if (!favs().includes(name)) saveFavs([...favs(), name]);
    renderFavs();
  } }));
}

async function launch(name) {
  await act("launch", { name, game: games.has(name) }, `Launching ${name}…`);
}

async function loadLaunchList() {
  try {
    const r = await api("apps");
    games = new Set((r.games || []).map((g) => g.name));
    const opts = [...(r.games || []).map((g) => el("option", { value: g.name, label: `${g.name} (${g.store})` })),
      ...(r.apps || []).map((a) => el("option", { value: a }))];
    $("launchList").replaceChildren(...opts);
  } catch { /* ignore */ }
}

// ---------------------------------------------------------------- the core (the same ring the island wears)
const COLORS = { ready: [127, 219, 255], listening: [127, 219, 255], thinking: [169, 155, 255], speaking: [234, 247, 255], paused: [110, 120, 134], gaming: [169, 155, 255] };
let shown = [127, 219, 255], level = 0, voiceLevel = 0, t0 = performance.now(), raf = 0;

function drawOrb(now) {
  raf = requestAnimationFrame(drawOrb);
  const c = $("orb"), ctx = c.getContext("2d");
  const W = c.width, cx = W / 2, cy = W / 2, R = W * 0.44;
  const key = state.gaming && state.state === "ready" ? "gaming" : state.state;
  const target = COLORS[key] || COLORS.ready;
  shown = shown.map((v, i) => v + (target[i] - v) * 0.1);
  const [r, g, b] = shown.map(Math.round);
  const col = (a) => `rgba(${r},${g},${b},${a})`;
  const t = (now - t0) / 1000;
  level += ((key === "listening" ? Math.min(1, (state.mic_level || 0) * 10) : 0) - level) * 0.3;
  voiceLevel += ((key === "speaking" ? 0.5 + 0.5 * Math.abs(Math.sin(t * 7)) : 0) - voiceLevel) * 0.2;
  const breathe = key === "ready" ? 0.72 + 0.28 * Math.sin(t * 1.8) : 1;
  ctx.clearRect(0, 0, W, W);
  ctx.lineCap = "round";
  const top = -Math.PI / 2;

  // outer ring
  ctx.lineWidth = W * 0.03;
  if (key === "ready" || key === "gaming") {
    ctx.strokeStyle = col(0.8 * breathe);
    ctx.setLineDash([W * 0.05, W * 0.04]);
    ctx.beginPath(); ctx.arc(cx, cy, R, 0, Math.PI * 2); ctx.stroke();
    ctx.setLineDash([]);
  } else {
    ctx.strokeStyle = col(key === "speaking" ? 0.95 : 0.22);
    ctx.beginPath(); ctx.arc(cx, cy, R, 0, Math.PI * 2); ctx.stroke();
    if (key === "listening") {
      ctx.strokeStyle = col(1);
      ctx.beginPath(); ctx.arc(cx, cy, R, top, top + Math.max(0.12, Math.min(1, 0.12 + level)) * Math.PI * 2); ctx.stroke();
    } else if (key === "thinking") {
      const a = t * 2.6;
      ctx.strokeStyle = col(1);
      ctx.beginPath(); ctx.arc(cx, cy, R, a, a + 1.7); ctx.stroke();
    }
  }

  if (key === "speaking") {
    // his voice as five bars inside the ring
    ctx.fillStyle = col(1);
    for (let k = 0; k < 5; k++) {
      const wave = 0.35 + 0.65 * (0.5 + 0.5 * Math.sin(t * 9 + k * 1.3));
      const bh = R * 0.95 * (0.25 + voiceLevel * 0.75) * wave + W * 0.02;
      const x = cx - R * 0.5 + k * R * 0.25;
      ctx.beginPath(); ctx.roundRect(x - W * 0.012, cy - bh / 2, W * 0.024, bh, W * 0.012); ctx.fill();
    }
    return;
  }
  // inner ring and the centre
  ctx.lineWidth = W * 0.022;
  ctx.strokeStyle = col((key === "thinking" ? 0.7 : 1) * breathe);
  ctx.beginPath(); ctx.arc(cx, cy, R * 0.58, 0, Math.PI * 2); ctx.stroke();
  ctx.fillStyle = col(breathe);
  ctx.beginPath(); ctx.arc(cx, cy, R * (0.22 + level * 0.08), 0, Math.PI * 2); ctx.fill();
}

// ---------------------------------------------------------------- settings
let drawerOpen = false, settings = null, capturedKey = null, pttMode = "toggle";
const KEYMAP = {
  ControlLeft: "Left Ctrl", ControlRight: "Right Ctrl", AltLeft: "Left Alt", AltRight: "Right Alt",
  ShiftLeft: "Left Shift", ShiftRight: "Right Shift", MetaLeft: "Left Win", MetaRight: "Right Win",
  CapsLock: "Caps Lock", Pause: "Pause", ScrollLock: "Scroll Lock", Insert: "Insert", Home: "Home", End: "End",
  PageUp: "Page Up", PageDown: "Page Down", Delete: "Delete", Tab: "Tab", Space: "Space", Backquote: "Backquote",
  ContextMenu: "Menu", NumpadAdd: "Numpad Plus", NumpadSubtract: "Numpad Minus", NumpadMultiply: "Numpad Multiply",
  NumpadDivide: "Numpad Divide", NumpadDecimal: "Numpad Decimal", MediaPlayPause: "Media Play Pause", Escape: "Escape",
};
function keyName(e) {
  if (KEYMAP[e.code]) return KEYMAP[e.code];
  let m;
  if ((m = /^F(\d{1,2})$/.exec(e.code))) return "F" + m[1];
  if ((m = /^Key([A-Z])$/.exec(e.code))) return m[1];
  if ((m = /^Digit(\d)$/.exec(e.code))) return m[1];
  if ((m = /^Numpad(\d)$/.exec(e.code))) return "Numpad " + m[1];
  return null;
}
const MOUSE = { 1: "Middle", 3: "Mouse 4", 4: "Mouse 5" };

function bindRange(id, out, fmtFn) {
  const r = $(id), o = $(out);
  const update = () => {
    o.textContent = fmtFn(Number(r.value));
    const min = Number(r.min || 0), max = Number(r.max || 100);
    r.style.setProperty("--fill", (100 * (Number(r.value) - min) / Math.max(1e-9, max - min)) + "%");
  };
  r.addEventListener("input", update);
  return update;
}
const rangeUpdaters = [];

function fillSelect(id, values, current, labels) {
  const s = $(id);
  s.replaceChildren(...values.map((v, i) => el("option", { value: v, text: labels ? labels[i] : v })));
  s.value = current;
}

// ---------------------------------------------------------------- answers, memory, voice check

let vcNoise = null, vcThreshold = null;

// ---------------------------------------------------------------- iPhone app (phone link)
let phoneTimer = null;

function renderPhone(p) {
  if (!p) return;
  $("p_on").checked = p.enabled;
  const where = p.addresses.length ? p.addresses.map((a) => a + ":" + p.port).join(" or ") : "no home network found";
  $("p_where").textContent = !p.enabled ? "Off." : p.running ? "On. In the app, this PC is " + where + "." : "On, but it couldn't start: see the log.";
  $("p_pair").disabled = !p.running;
  $("p_list").replaceChildren(...(p.phones.length ? p.phones.map((ph) => el("li", {},
    el("span", { text: ph.name + " · paired " + ph.added }),
    el("button", { type: "button", text: "Forget", onclick: async () => renderPhone(await act("phone", { action: "forget", id: ph.id }, "Forgotten.")) }))) : [el("li", { class: "empty", text: "No phones paired yet." })]));
}

async function loadPhone() {
  try { renderPhone(await api("phone")); } catch { /* the PC side is older: nothing to show */ }
}

function showPhoneCode(p) {
  const box = $("p_code");
  clearInterval(phoneTimer);
  if (!p || !p.code) { box.hidden = true; return; }
  let left = p.seconds;
  const where = p.addresses.length ? p.addresses[0] + ":" + p.port : "";
  const paint = () => {
    box.replaceChildren(el("b", { text: p.code }), el("span", { text: `In the JARVIS app, type this PC's address ${where} and this code. ${Math.floor(left / 60)}:${String(left % 60).padStart(2, "0")} left.` }));
    if (left-- <= 0) { clearInterval(phoneTimer); box.hidden = true; loadPhone(); }
  };
  box.hidden = false;
  paint();
  phoneTimer = setInterval(paint, 1000);
}

async function loadHelper() {
  let h;
  try { h = await api("helper"); } catch { return; }
  $("m_detailed").checked = h.modes.detailed;
  $("m_quiet").checked = h.modes.quiet;
  $("m_muted").checked = h.modes.muted;
  $("m_call").textContent = h.modes.call ? `${h.modes.call} is using the mic: JARVIS is quiet and not listening for "Jarvis" until it stops.` : "";
  const list = $("memList");
  list.replaceChildren(...(h.memory.length ? h.memory.map((f) => el("li", {},
    el("span", { text: f.text }),
    el("button", { type: "button", text: "Forget", onclick: async () => { await api("memory/forget", { id: f.id }); loadHelper(); } }))) : [el("li", { class: "empty", text: "Nothing yet. Say \"remember that…\" or add one here." })]));
  $("vcPrint").textContent = !h.voice_only_ready ? "Voice recognition files are missing: run Setup JARVIS.cmd again (it adds only what's missing)."
    : h.voiceprint >= 3 ? `Your voice only: on (${h.voiceprint} recordings). Other voices can't wake JARVIS or talk in a conversation.`
    : `Your voice only: ${h.voiceprint} of 3 recordings. Do step 2 ${3 - h.voiceprint} more time(s) to turn it on.`;
}

function bindHelper() {
  const mode = (id, on, off) => $(id).addEventListener("change", async (e) => {
    try { const r = await api("answer-mode", { mode: e.target.checked ? on : off }); toast(r.message); } catch (err) { toast(err.message, true); }
    loadHelper();
  });
  mode("m_detailed", "detailed", "brief");
  mode("m_quiet", "quiet", "talk");
  mode("m_muted", "mute", "talk");
  $("updCheck").addEventListener("click", async () => {
    $("updStatus").textContent = "Checking GitHub…";
    const r = await api("update/check", {});
    $("updStatus").textContent = r?.message ?? "Couldn't check for updates.";
  });
  $("updApply").addEventListener("click", async () => {
    $("updStatus").textContent = "Updating… JARVIS will close and come back in a minute or two.";
    const r = await api("update/apply", {});
    $("updStatus").textContent = r?.message ?? "Couldn't start the update.";
  });
  $("memAddBtn").addEventListener("click", async () => {
    const text = $("memAdd").value.trim();
    if (!text) return;
    try { const r = await api("memory/add", { text }); toast(r.message); $("memAdd").value = ""; } catch (err) { toast(err.message, true); }
    loadHelper();
  });
  const out = $("vcOut");
  const step = async (button, wait, fn) => {
    const b = $(button);
    b.disabled = true;
    out.textContent = wait;
    try { out.textContent = await fn(); } catch (err) { out.textContent = err.message; }
    b.disabled = false;
    loadHelper();
  };
  $("vcNoise").addEventListener("click", () => step("vcNoise", "Listening to the room for 2 seconds… stay quiet.", async () => {
    const r = await api("voice-check/noise", {});
    vcNoise = r.noise;
    return `Room noise: ${r.noise.toFixed(4)}. Now step 2.`;
  }));
  $("vcSpeech").addEventListener("click", () => step("vcSpeech",
    "Read this out loud now (5 seconds):\n“Jarvis, open Steam and show me the weather for this weekend.”", async () => {
    const r = await api("voice-check/speech", { noise: vcNoise ?? 0.003 });
    vcThreshold = r.threshold;
    $("vcApply").disabled = Math.abs(r.threshold - r.current_threshold) < 0.0005;
    return `Mic: ${r.device}\nYour voice: ${r.speech.toFixed(4)}  ·  suggested threshold ${r.threshold.toFixed(3)} (now ${r.current_threshold.toFixed(3)})\n${r.verdict}` +
      (r.heard ? `\nHeard: “${r.heard}”` : "\nSpeech-to-text didn't answer.") +
      (r.voiceprint_problem ? `\nVoiceprint: ${r.voiceprint_problem}` : r.voiceprint ? `\nVoiceprint: ${r.voiceprint} recording(s).` : "");
  }));
  $("vcVoice").addEventListener("click", () => step("vcVoice", "Speaking…", async () => {
    await api("voice-check/voice", {});
    return "Did you hear him clearly? If not, check the output device in Windows sound settings.";
  }));
  $("vcWake").addEventListener("click", () => step("vcWake", "Say “Jarvis” now (10 seconds)…", async () => {
    const r = await api("voice-check/wake", {});
    if (!r.heard) return "I didn't hear “Jarvis”. Try a little louder, or lower the wake sensitivity slider.";
    return r.match == null ? "Heard “Jarvis”." : `Heard “Jarvis”. Voice match ${r.match} (${r.match >= 0.45 ? "that's you" : "below the bar: do step 2 again"}).`;
  }));
  $("vcApply").addEventListener("click", async () => {
    if (vcThreshold == null) return;
    try { await api("settings", { audio: { speech_threshold: vcThreshold } }); toast("Saved. JARVIS is restarting…"); restarting(); } catch (err) { toast(err.message, true); }
  });
  $("vcReset").addEventListener("click", async () => {
    await api("voice-check/reset-voiceprint", {});
    toast("Forgot your voice. Anyone can wake JARVIS until you record it again.");
    loadHelper();
  });
  // The phone link is switched at once (not with the Save bar): it opens or closes a network door.
  $("p_on").addEventListener("change", async (e) => {
    const r = await act("phone", { action: e.target.checked ? "enable" : "disable" });
    if (r) renderPhone(r); else loadPhone();
  });
  $("p_pair").addEventListener("click", async () => showPhoneCode(await act("phone", { action: "pair" }, null)));
}

async function openSettings() {
  try {
    settings = await api("settings");
  } catch (e) {
    toast(e.message, true);
    return;
  }
  const v = settings.values, o = settings.options;
  capturedKey = v.push_to_talk.key;
  $("keyCapture").textContent = settings.ptt_key_display || capturedKey;
  pttMode = v.push_to_talk.mode;
  for (const b of document.querySelectorAll("#pttModeSeg button")) b.classList.toggle("active", b.dataset.v === pttMode);
  $("s_silence").value = v.push_to_talk.silence_stop_seconds;
  $("s_nospeech").value = v.push_to_talk.no_speech_seconds;
  $("s_max").value = v.push_to_talk.max_seconds;

  const mics = o.microphones || [];
  fillSelect("s_mic", ["", ...mics], mics.find((m) => v.audio.microphone_name && m.toLowerCase().includes(v.audio.microphone_name.toLowerCase())) || "", ["Windows default", ...mics]);
  $("s_threshold").value = v.audio.speech_threshold;
  $("s_tones").checked = v.audio.tones;
  $("s_tonevol").value = v.audio.tone_volume;
  $("s_saveclip").checked = v.audio.save_last_clip;

  loadHelper();
  $("s_voiceon").checked = v.voice.enabled;
  $("s_wake").checked = v.wake_word.enabled;
  $("s_wakethr").value = v.wake_word.threshold;
  const voices = o.voices || [];
  const currentVoice = voices.includes(o.voice_current) ? o.voice_current : voices[0] || "";
  fillSelect("s_voice", voices, currentVoice, voices.map(voiceLabel));
  $("s_speed").value = v.voice.speed;
  $("s_notify").checked = v.voice.show_notification;

  const models = o.models || [v.model.name];
  fillSelect("s_model", models.includes(v.model.name) ? models : [v.model.name, ...models], v.model.name);
  $("s_warm").value = v.model.keep_warm_minutes;
  $("s_memory").value = v.model.memory_turns;
  $("s_forget").value = v.model.forget_after_minutes;

  $("s_monorder").value = v.desktop.monitor_order;
  $("monitorNow").textContent = "Now: " + (o.monitors || []).join(" · ");
  $("s_gamedetect").checked = v.gaming.detect;
  $("s_gamefolders").value = (v.gaming.game_folders || []).join("\n");
  $("s_startup").checked = settings.start_with_windows;
  $("s_startmode").value = v.start_mode;
  $("s_brave").checked = v.browser.enabled;
  renderShortcuts();
  loadPhrases();
  $("settingsFile").textContent = "Changes are saved in " + settings.user_settings_file + " (your jarvis.json stays as it is).";

  rangeUpdaters.forEach((u) => u());
  renderMicMeter();
  drawerOpen = true;
  markClean();
}

function closeSettings() {
  stopCapture();
}

// ---------------------------------------------------------------- pages and the save bar
const SETTINGS_PAGES = new Set(["voice", "brain", "shortcuts", "desktop"]);
const INSTANT = new Set(["p_on", "m_detailed", "m_quiet", "m_muted", "s_startup", "memAdd", "phraseSay", "phraseDoes", "askInput", "pttToggle", "btToggle", "volume", "timerMin", "timerLabel", "newTabInput", "launchInput"]);
let dirty = false, page = "home";

function showPage(name) {
  if (!document.querySelector(`.page[data-page="${name}"]`)) name = "home";
  page = name;
  document.body.dataset.page = name;
  for (const p of document.querySelectorAll(".page")) p.hidden = p.dataset.page !== name;
  for (const a of document.querySelectorAll("[data-nav]")) {
    a.classList.toggle("active", a.dataset.nav === name);
    if (a.dataset.nav === name) a.setAttribute("aria-current", "page"); else a.removeAttribute("aria-current");
  }
  if (SETTINGS_PAGES.has(name) && !settings) openSettings();
  if (name === "answers" || name === "memory") loadHelper();
  if (name === "voice") loadPhone();
  if (name !== "voice") stopCapture();
  document.querySelector(".content").scrollTop = 0;
  renderSaveBar();
}

function markDirty() { if (!settings) return; dirty = true; renderSaveBar(); }
function markClean() { dirty = false; renderSaveBar(); }
function renderSaveBar() {
  const show = dirty || $("saveMsg").classList.contains("bad");
  $("saveBar").hidden = !show;
  if (dirty && !$("saveMsg").classList.contains("bad"))
    $("saveMsg").replaceChildren(el("b", { text: "Unsaved changes" }), " · saving restarts JARVIS (about ten seconds)");
}

function renderMicMeter() {
  const max = 0.08;
  $("micMeter").style.width = Math.min(100, 100 * (state.mic_level || 0) / max) + "%";
  $("micMark").style.left = Math.min(100, 100 * Number($("s_threshold").value) / max) + "%";
}

function startCapture() {
  const b = $("keyCapture");
  b.classList.add("waiting");
  b.textContent = "Press a key or mouse button…";
  window.addEventListener("keydown", onCaptureKey, true);
  window.addEventListener("mousedown", onCaptureMouse, true);
  window.addEventListener("mouseup", swallow, true);
  window.addEventListener("auxclick", swallow, true);
}
function stopCapture() {
  const b = $("keyCapture");
  b.classList.remove("waiting");
  if (capturedKey) b.textContent = capturedKey === settings?.values?.push_to_talk?.key && settings.ptt_key_display ? settings.ptt_key_display : capturedKey;
  window.removeEventListener("keydown", onCaptureKey, true);
  window.removeEventListener("mousedown", onCaptureMouse, true);
  setTimeout(() => {
    window.removeEventListener("mouseup", swallow, true);
    window.removeEventListener("auxclick", swallow, true);
  }, 300);
}
function swallow(e) { e.preventDefault(); e.stopPropagation(); }
function onCaptureKey(e) {
  e.preventDefault();
  e.stopPropagation();
  const name = keyName(e);
  if (!name) { toast("That key can't be used; try another (F13–F24 or a mouse side button work well)."); return; }
  capturedKey = name;
  stopCapture();
  markDirty();
}
function onCaptureMouse(e) {
  if (e.button === 0 && e.target === $("keyCapture")) return; // the click that started capture
  e.preventDefault();
  e.stopPropagation();
  if (e.button === 0 || e.button === 2) { toast("Left and right click can't be used: they'd fire on every click."); return; }
  capturedKey = MOUSE[e.button] || null;
  if (!capturedKey) { toast("That mouse button isn't supported."); return; }
  stopCapture();
  markDirty();
}

// ---------------------------------------------------------------- shortcuts and taught phrases

const MOD_WORDS = { ctrl_alt: "Ctrl+Alt", ctrl_shift: "Ctrl+Shift", ctrl_alt_shift: "Ctrl+Alt+Shift", win_shift: "Win+Shift" };
let shortcutRows = [], phrases = [];

function renderShortcuts() {
  const v = settings.values, o = settings.options;
  const mods = o.shortcut_modifiers || [];
  $("s_shortcuts").checked = v.notes.shortcuts;
  fillSelect("s_shortcutmods", mods.map((m) => m.id), v.notes.shortcut_modifiers, mods.map((m) => m.label));
  const keys = o.shortcut_keys || [];
  const chosen = v.notes.shortcut_keys || {};
  shortcutRows = (o.shortcuts || []).map((a) => {
    const select = el("select", { id: "sk_" + a.id, onchange: updateShortcuts });
    select.replaceChildren(...keys.map((k) => el("option", { value: k, text: k })));
    select.value = chosen[a.id] || a.default;
    const combo = el("span", { class: "combo" });
    const row = el("div", { class: "shortcut-row" }, el("span", { text: a.label }), el("div", { class: "row" }, select, combo));
    return { id: a.id, label: a.label, def: a.default, select, combo, row };
  });
  $("shortcutList").replaceChildren(...shortcutRows.map((r) => r.row));
  updateShortcuts();
}

// Shows each shortcut's combination and flags any two actions that share one, before Save is pressed.
function updateShortcuts() {
  const on = $("s_shortcuts").checked;
  const mods = $("s_shortcutmods").value;
  const word = MOD_WORDS[mods] || mods;
  $("shortcutList").classList.toggle("off", !on);
  const groups = {};
  for (const r of shortcutRows) {
    r.combo.textContent = `${word}+${r.select.value}`;
    (groups[r.select.value] ||= []).push(r);
  }
  const clashes = [];
  for (const [key, rows] of Object.entries(groups)) {
    const clash = rows.length > 1;
    for (const r of rows) r.row.classList.toggle("clash", clash);
    if (clash) clashes.push(`${word}+${key} is used for both ${rows.map((r) => r.label.toLowerCase()).join(" and ")}.`);
  }
  const note = $("shortcutNote");
  note.classList.toggle("bad", clashes.length > 0);
  note.textContent = clashes.length ? clashes.join(" ")
    : "Shortcuts use keyboard keys, so mouse buttons can't be used. Changes apply after Save and restart.";
}

function resetShortcuts() {
  for (const r of shortcutRows) r.select.value = r.def;
  updateShortcuts();
}

function loadPhrases() {
  phrases = (settings.values.commands?.phrases || []).map((p) => ({ say: p.say, does: p.does }));
  drawPhrases();
}

function drawPhrases() {
  $("phraseList").replaceChildren(...(phrases.length ? phrases.map((p, i) => el("li", {},
    el("span", {}, el("b", { text: p.say }), " → " + p.does),
    el("button", { type: "button", text: "Remove", onclick: () => { phrases.splice(i, 1); drawPhrases(); markDirty(); } }))) : [el("li", { class: "empty", text: "No phrases yet." })]));
}

function addPhrase() {
  const say = $("phraseSay").value.trim().toLowerCase().replace(/[.!?]+$/, "").trim();
  const does = $("phraseDoes").value.trim();
  if (!say || !does) { toast("Type what you'll say and what JARVIS should do.", true); return; }
  if (phrases.some((p) => p.say === say)) { toast(`"${say}" is already taught. Remove it first to change it.`, true); return; }
  if (phrases.length >= 50) { toast("Up to 50 phrases.", true); return; }
  phrases.push({ say, does });
  $("phraseSay").value = "";
  $("phraseDoes").value = "";
  drawPhrases();
  markDirty();
}

const KOKORO_LABELS = {
  bm_fable: "Fable", bm_george: "George", bm_lewis: "Lewis", bm_daniel: "Daniel", bf_emma: "Emma",
  bf_isabella: "Isabella", bf_alice: "Alice", bf_lily: "Lily", am_michael: "Michael", am_adam: "Adam", af_heart: "Heart", af_bella: "Bella",
};

function voiceLabel(v) {
  if (!v.startsWith("kokoro:")) return `${v} · Piper`;
  const name = v.slice(7);
  const who = name[0] === "b" ? "British" : "American";
  return `${KOKORO_LABELS[name] || name} · ${who} ${name[1] === "m" ? "man" : "woman"} · Kokoro`;
}

function collectSettings() {
  const v = settings.values;
  const voice = $("s_voice").value;
  const kokoro = voice.startsWith("kokoro:");
  const voices = voice && !kokoro ? [`models\\piper\\${voice}.onnx`, ...(v.voice.voices || []).filter((p) => !p.endsWith(`${voice}.onnx`))] : v.voice.voices;
  const micFull = $("s_mic").value;
  return {
    start_mode: $("s_startmode").value,
    push_to_talk: {
      key: capturedKey, mode: pttMode,
      silence_stop_seconds: Number($("s_silence").value), no_speech_seconds: Number($("s_nospeech").value), max_seconds: Number($("s_max").value),
    },
    audio: {
      microphone_name: micFull ? micFull.replace(/^Microphone \(/, "").replace(/\)?\s*$/, "").trim() || micFull : "",
      speech_threshold: Number($("s_threshold").value), tones: $("s_tones").checked,
      tone_volume: Number($("s_tonevol").value), save_last_clip: $("s_saveclip").checked,
    },
    voice: {
      enabled: $("s_voiceon").checked, voices, speed: Number($("s_speed").value), show_notification: $("s_notify").checked,
      engine: kokoro ? "kokoro" : "piper", kokoro_voice: kokoro ? voice.slice(7) : v.voice.kokoro_voice,
    },
    wake_word: { enabled: $("s_wake").checked, threshold: Number($("s_wakethr").value) },
    model: {
      name: $("s_model").value, keep_warm_minutes: Number($("s_warm").value),
      memory_turns: Number($("s_memory").value), forget_after_minutes: Number($("s_forget").value),
    },
    desktop: { monitor_order: $("s_monorder").value },
    gaming: { detect: $("s_gamedetect").checked, game_folders: $("s_gamefolders").value.split("\n").map((s) => s.trim()).filter(Boolean) },
    browser: { enabled: $("s_brave").checked },
    notes: {
      shortcuts: $("s_shortcuts").checked,
      shortcut_modifiers: $("s_shortcutmods").value,
      shortcut_keys: Object.fromEntries(shortcutRows.map((r) => [r.id, r.select.value])),
    },
    commands: { phrases },
  };
}

async function saveSettings() {
  const msg = $("saveMsg");
  msg.className = "";
  msg.textContent = "Saving…";
  $("saveBar").hidden = false;
  try {
    await api("settings", collectSettings());
    msg.textContent = "Saved. JARVIS is restarting…";
    restarting();
  } catch (e) {
    msg.className = "bad";
    msg.textContent = e.message;
    renderSaveBar();
  }
}

function restarting(text = "Restarting JARVIS…") {
  $("overlayText").textContent = text;
  $("overlay").classList.remove("hidden");
  connected = false;
  closeSettings();
}

// ---------------------------------------------------------------- first-run welcome
// Shown until it is finished or skipped (settings: onboarding.done). Saves through the same settings API as the
// drawer, so the same checks apply and JARVIS restarts once with the new values.
const WELCOME_KEYS = ["Mouse 5", "Mouse 4", "Middle", "Caps Lock", "F13"];
const WELCOME_KEY_LABELS = {
  "Mouse 5": "Mouse 5 (side button, forward)", "Mouse 4": "Mouse 4 (side button, back)",
  "Middle": "Middle mouse button", "Caps Lock": "Caps Lock", "F13": "F13",
};
const WELCOME_LAST = 3;
const NAME_OK = /^[\p{L} '\-]{1,40}$/u;
let ownerName = "Sir", welcomeStep = 0, welcomeSettings = null;

function welcomeMsg(text = "", bad = false) {
  const m = $("welcomeMsg");
  m.textContent = text;
  m.classList.toggle("bad", bad);
}

function showWelcomeStep(i) {
  welcomeStep = Math.max(0, Math.min(WELCOME_LAST, i));
  for (const s of document.querySelectorAll(".welcome-step")) s.classList.toggle("hidden", Number(s.dataset.step) !== welcomeStep);
  $("welcomeKicker").textContent = `Welcome · step ${welcomeStep + 1} of ${WELCOME_LAST + 1}`;
  $("welcomeBack").classList.toggle("hidden", welcomeStep === 0);
  $("welcomeNext").textContent = welcomeStep === WELCOME_LAST ? "Finish" : "Next";
  welcomeMsg("");
}

function fillWelcome(s) {
  const v = s.values, o = s.options || {};
  $("wName").value = v.owner_name && v.owner_name !== "Sir" ? v.owner_name : "";
  const mics = o.microphones || [];
  fillSelect("wMic", ["", ...mics], "", ["Windows default microphone", ...mics]);
  const voices = o.voices || [];
  const current = voices.includes(o.voice_current) ? o.voice_current : voices[0] || "";
  fillSelect("wVoice", voices, current, voices.map(voiceLabel));
  const saved = v.push_to_talk.key === "XButton2" ? "Mouse 5" : v.push_to_talk.key;
  const keys = WELCOME_KEYS.includes(saved) ? WELCOME_KEYS : [saved, ...WELCOME_KEYS];
  fillSelect("wKey", keys, saved, keys.map((k) => WELCOME_KEY_LABELS[k] || k));
  $("wPtt").checked = v.push_to_talk.enabled !== false;
}

// Press any key or mouse button for the talk button (Escape cancels). Same names the drawer uses.
function startWelcomeCapture() {
  const b = $("wCapture");
  b.classList.add("waiting");
  b.textContent = "Press a key or mouse button…";
  const stop = (name) => {
    window.removeEventListener("keydown", onKey, true);
    window.removeEventListener("mousedown", onMouse, true);
    b.classList.remove("waiting");
    b.textContent = "Press a key…";
    if (!name) return;
    const sel = $("wKey");
    if (![...sel.options].some((o) => o.value === name)) sel.append(el("option", { value: name, text: name }));
    sel.value = name;
  };
  const onKey = (e) => {
    e.preventDefault();
    e.stopPropagation();
    stop(e.key === "Escape" ? null : keyName(e));
  };
  const onMouse = (e) => {
    const name = MOUSE[e.button];
    if (!name) return;
    e.preventDefault();
    e.stopPropagation();
    stop(name);
  };
  window.addEventListener("keydown", onKey, true);
  window.addEventListener("mousedown", onMouse, true);
}

function welcomeChanges(skip) {
  if (skip) return { onboarding: { done: true } };
  const v = welcomeSettings.values;
  const name = $("wName").value.trim();
  const voice = $("wVoice").value;
  const kokoro = voice.startsWith("kokoro:");
  const changes = {
    audio: { microphone_name: $("wMic").value },
    push_to_talk: { enabled: $("wPtt").checked, key: $("wKey").value },
    onboarding: { done: true },
  };
  if (name) changes.owner_name = name;
  if (voice) {
    changes.voice = kokoro
      ? { engine: "kokoro", kokoro_voice: voice.slice(7) }
      : { engine: "piper", voices: [`models\\piper\\${voice}.onnx`, ...(v.voice.voices || []).filter((p) => !p.endsWith(`${voice}.onnx`))] };
  }
  return changes;
}

async function finishWelcome(skip) {
  if (!skip) {
    const name = $("wName").value.trim();
    if (name && !NAME_OK.test(name)) return welcomeMsg("Use letters only, up to 40 (like Alex or Mary-Jane).", true);
    if (!$("wKey").value) return welcomeMsg("Choose the talk button, or turn push-to-talk off.", true);
  }
  const next = $("welcomeNext"), skipBtn = $("welcomeSkip");
  next.disabled = skipBtn.disabled = true;
  welcomeMsg("Saving…");
  try {
    await api("settings", welcomeChanges(skip));
    $("welcome").classList.add("hidden");
    restarting("Saved. JARVIS is restarting…");
  } catch (e) {
    welcomeMsg(e.message, true);
  } finally {
    next.disabled = skipBtn.disabled = false;
  }
}

function wireWelcome() {
  $("welcomeForm").addEventListener("submit", (e) => {
    e.preventDefault();
    if (welcomeStep === 0) {
      const name = $("wName").value.trim();
      if (name && !NAME_OK.test(name)) return welcomeMsg("Use letters only, up to 40 (like Alex or Mary-Jane).", true);
    }
    if (welcomeStep < WELCOME_LAST) showWelcomeStep(welcomeStep + 1);
    else finishWelcome(false);
  });
  $("welcomeBack").addEventListener("click", () => showWelcomeStep(welcomeStep - 1));
  $("welcomeSkip").addEventListener("click", () => finishWelcome(true));
  $("wPreview").addEventListener("click", () => act("voice-preview", { voice: $("wVoice").value }, null));
  $("wCapture").addEventListener("click", startWelcomeCapture);
}

// Reads the settings once JARVIS answers (it may still be starting), then greets by name and shows the welcome if needed.
async function startUp(tries = 0) {
  let s;
  try {
    s = await api("settings");
  } catch {
    if (tries < 40) setTimeout(() => startUp(tries + 1), 1500);
    return;
  }
  ownerName = s.values.owner_name || "Sir";
  greet();
  if (!s.values.onboarding || !s.values.onboarding.done) {
    welcomeSettings = s;
    fillWelcome(s);
    showWelcomeStep(0);
    $("welcome").classList.remove("hidden");
    $("wName").focus();
  }
}

// ---------------------------------------------------------------- wiring
function wire() {
  $("orbButton").addEventListener("click", () => act("talk", {}, null));
  $("stopSpeaking").addEventListener("click", () => act("stop-speaking", {}, null));
  $("askForm").addEventListener("submit", (e) => {
    e.preventDefault();
    const text = $("askInput").value.trim();
    if (!text) return;
    $("askInput").value = "";
    act("ask", { text }, null);
  });
  for (const b of document.querySelectorAll("#modeSeg button"))
    b.addEventListener("click", () => act("mode", { mode: b.dataset.mode }, `Mode: ${b.textContent}.`).then(pollState));
  $("pttToggle").addEventListener("change", (e) => act("pause", { paused: !e.target.checked }, null).then(pollState));

  for (const b of document.querySelectorAll(".timer-add button"))
    b.addEventListener("click", () => act("timer", { seconds: Number(b.dataset.min) * 60, label: "" }));
  $("timerForm").addEventListener("submit", (e) => {
    e.preventDefault();
    const min = Number($("timerMin").value);
    if (!min) return toast("How many minutes?");
    act("timer", { seconds: Math.round(min * 60), label: $("timerLabel").value.trim() });
    $("timerMin").value = ""; $("timerLabel").value = "";
  });

  for (const b of document.querySelectorAll("#winActions button"))
    b.addEventListener("click", () => {
      if (!selectedWindow) return;
      act("window", { handle: selectedWindow.handle, action: b.dataset.act, monitor: "other" }).then(() => setTimeout(pollDesktop, 300));
    });

  $("newTabForm").addEventListener("submit", (e) => {
    e.preventDefault();
    const text = $("newTabInput").value.trim();
    const looksLikeSite = /^[\w-]+(\.[\w-]+)+(\/\S*)?$/.test(text) || /^https?:\/\//i.test(text) || /^\w+$/.test(text);
    act("tab", looksLikeSite ? { action: "new", site: text } : { action: "new", search: text }, null).then(pollTabs);
    $("newTabInput").value = "";
  });

  for (const b of document.querySelectorAll("[data-media]"))
    b.addEventListener("click", () => act("media", { action: b.dataset.media }, null));
  $("muteBtn").addEventListener("click", () => act("volume", { action: $("muteBtn").textContent === "Mute" ? "mute" : "unmute" }, null).then(readVolume));
  let volTimer;
  $("volume").addEventListener("input", (e) => {
    $("volText").textContent = e.target.value + "%";
    clearTimeout(volTimer);
    volTimer = setTimeout(() => act("volume", { action: "set", percent: Number(e.target.value) }, null), 120);
  });

  $("launchForm").addEventListener("submit", (e) => {
    e.preventDefault();
    const name = $("launchInput").value.trim();
    if (name) launch(name);
  });

  for (const a of document.querySelectorAll("[data-nav]"))
    a.addEventListener("click", (e) => { e.preventDefault(); history.replaceState(null, "", "#" + a.dataset.nav); showPage(a.dataset.nav); });
  const changed = (e) => { if (e.target.closest(".page") && !INSTANT.has(e.target.id) && !e.target.closest('[data-page="home"]')) markDirty(); };
  document.addEventListener("input", changed);
  document.addEventListener("change", changed);
  $("undoSettings").addEventListener("click", async () => { settings = null; $("saveMsg").className = ""; await openSettings(); toast("Changes undone."); });
  $("btToggle").addEventListener("change", async (e) => {
    btBusy = true;
    try { await api("bluetooth", {}); toast(e.target.checked ? "Turning Bluetooth on…" : "Turning Bluetooth off…"); }
    catch (err) { toast(err.message, true); }
    setTimeout(() => { btBusy = false; }, 4000);
  });
  $("keyCapture").addEventListener("click", startCapture);
  for (const b of document.querySelectorAll("#pttModeSeg button"))
    b.addEventListener("click", () => {
      pttMode = b.dataset.v;
      for (const x of document.querySelectorAll("#pttModeSeg button")) x.classList.toggle("active", x === b);
      markDirty();
    });
  rangeUpdaters.push(
    bindRange("s_silence", "o_silence", (v) => v.toFixed(1) + " s"),
    bindRange("s_nospeech", "o_nospeech", (v) => v + " s"),
    bindRange("s_max", "o_max", (v) => v + " s"),
    bindRange("s_wakethr", "o_wakethr", (v) => v.toFixed(2)),
    bindRange("s_threshold", "o_threshold", (v) => v.toFixed(3)),
    bindRange("s_tonevol", "o_tonevol", (v) => Math.round(v * 100) + "%"),
    bindRange("s_speed", "o_speed", (v) => v.toFixed(2) + "×"),
    bindRange("s_warm", "o_warm", (v) => v + " min"),
    bindRange("s_memory", "o_memory", (v) => v + " turns"),
    bindRange("s_forget", "o_forget", (v) => v + " min"),
  );
  $("s_threshold").addEventListener("input", renderMicMeter);
  $("previewVoice").addEventListener("click", () => act("voice-preview", { voice: $("s_voice").value }, null));
  $("s_startup").addEventListener("change", (e) => act("startup", { enabled: e.target.checked }));
  for (const b of document.querySelectorAll("[data-folder]"))
    b.addEventListener("click", () => act("open-folder", { which: b.dataset.folder }, null));
  $("restartBtn").addEventListener("click", () => act("restart", {}, null).then(() => restarting()));
  $("quitBtn").addEventListener("click", () => act("quit", {}, null).then(() => restarting("JARVIS has quit. You can close this window.")));
  $("s_shortcuts").addEventListener("change", updateShortcuts);
  $("s_shortcutmods").addEventListener("change", updateShortcuts);
  $("resetShortcuts").addEventListener("click", resetShortcuts);
  $("addPhrase").addEventListener("click", addPhrase);
  $("phraseDoes").addEventListener("keydown", (e) => { if (e.key === "Enter") addPhrase(); });
  $("saveSettings").addEventListener("click", saveSettings);
  wireWelcome();
  bindHelper();
  document.addEventListener("keydown", (e) => { if (e.key === "Escape" && $("keyCapture").classList.contains("waiting")) stopCapture(); });
  // Mouse side buttons would navigate this window back/forward; it has nowhere to go.
  window.addEventListener("mouseup", (e) => { if (e.button === 3 || e.button === 4) e.preventDefault(); });
}

// ---------------------------------------------------------------- loops (paused while the window is hidden)
const loops = [];
function every(ms, fn) { fn(); loops.push(setInterval(() => { if (!document.hidden) fn(); }, ms)); }
document.addEventListener("visibilitychange", () => {
  if (document.hidden) { cancelAnimationFrame(raf); raf = 0; }
  else if (!raf) raf = requestAnimationFrame(drawOrb);
});

wire();
showPage((location.hash || "#home").slice(1));
window.addEventListener("hashchange", () => showPage((location.hash || "#home").slice(1)));
greet();
startUp();
every(60000, greet);
renderFavs();
renderWinSel();
tickClock();
every(1000, tickClock);
every(400, pollState);
every(2000, pollSystem);
every(2500, pollDesktop);
every(2500, pollTabs);
every(5000, readVolume);
loadLaunchList();
raf = requestAnimationFrame(drawOrb);
