// JARVIS code box: the problems he found in himself and the choices (fix them himself, Claude, Codex), the change he
// proposes, and the live output while something works. Talks only to JARVIS on this PC with the session key.
// Everything shown comes from logs, code or tools: it is set with textContent only, never as markup.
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
  if (!res.ok) throw new Error(data.message || data.error || `HTTP ${res.status}`);
  return data;
}

const LABELS = {
  self: "Fix them yourself",
  claude: "Send to Claude",
  codex: "Send to Codex",
  apply: "Apply",
  cancel: "Throw it away",
  stop: "Stop",
  restart: "Restart JARVIS with it",
  close: "Close",
};
const PRIMARY = new Set(["self", "apply", "restart"]);

let version = -1;
let picked = null; // ticked issues, by index (null: all)
let toastTimer;

function toast(text, bad = false) {
  const t = $("toast");
  t.textContent = text;
  t.className = "toast" + (bad ? " bad" : "");
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.add("hidden"), 4200);
}

async function act(action) {
  try {
    const r = await api("box/action", { action, picked: picked === null ? undefined : picked });
    if (r.message) toast(r.message);
  } catch (e) {
    toast(e.message, true);
  }
  refresh();
}

function render(s) {
  $("title").textContent = s.title || "JARVIS";
  $("text").textContent = s.text || "";
  $("dot").className = "dot " + (s.busy ? "busy" : s.kind === "result" && /fail|didn't|couldn't|error|stopped/i.test(s.title) ? "bad" : s.kind === "result" ? "good" : "");

  const list = $("issues");
  list.replaceChildren();
  $("issuesWrap").classList.toggle("hidden", !(s.kind === "issues" && s.issues.length));
  if (s.kind === "issues") {
    s.issues.forEach((issue, i) => {
      const li = document.createElement("li");
      const box = document.createElement("input");
      box.type = "checkbox";
      box.checked = picked === null || picked.includes(i);
      box.disabled = issue.kind === "setup";
      box.addEventListener("change", () => {
        const all = [...list.querySelectorAll("input")].map((b, j) => (b.checked && !b.disabled ? j : -1)).filter((j) => j >= 0);
        picked = all;
      });
      const body = document.createElement("div");
      body.className = "issue";
      const head = document.createElement("div");
      head.className = "summary";
      const tag = document.createElement("span");
      tag.className = "tag " + issue.kind;
      tag.textContent = issue.kind;
      head.append(tag, document.createTextNode(" " + issue.summary));
      const seen = document.createElement("div");
      seen.className = "seen";
      seen.textContent = issue.seen + (issue.heard ? ` · you said "${issue.heard}"` : "");
      const log = document.createElement("div");
      log.className = "evidence";
      log.textContent = issue.evidence;
      body.append(head, seen, log);
      li.append(box, body);
      list.append(li);
    });
  }

  const pre = $("lines");
  const showLines = s.lines.length > 0 && s.kind !== "issues";
  $("linesWrap").classList.toggle("hidden", !showLines);
  if (showLines) {
    const atBottom = pre.scrollTop + pre.clientHeight >= pre.scrollHeight - 30;
    pre.replaceChildren(...s.lines.map((line) => {
      const span = document.createElement("span");
      span.className = line.startsWith("+ ") ? "add" : line.startsWith("- ") ? "del" : /\.(cs|js|ps1|html|css)$/.test(line) ? "file" : "";
      span.textContent = line + "\n";
      return span;
    }));
    if (atBottom || s.kind !== "proposal") pre.scrollTop = pre.scrollHeight;
  }

  const bar = $("actions");
  bar.replaceChildren();
  for (const a of s.actions) {
    const b = document.createElement("button");
    b.type = "button";
    b.textContent = LABELS[a] || a;
    if (PRIMARY.has(a)) b.className = "primary";
    if ((a === "claude" && !s.claude) || (a === "codex" && !s.codex)) {
      b.title = `${a === "claude" ? "Claude Code" : "Codex"} isn't installed on this PC`;
      b.classList.add("missing");
    }
    b.addEventListener("click", () => act(a));
    bar.append(b);
  }
  if (!s.actions.length && !s.busy) {
    const b = document.createElement("button");
    b.type = "button";
    b.textContent = "Close";
    b.addEventListener("click", () => window.close());
    bar.append(b);
  }
}

async function refresh() {
  try {
    const s = await api("box");
    if (s.version !== version) {
      if (s.kind !== "issues") picked = null;
      version = s.version;
      render(s);
    }
  } catch (e) {
    $("title").textContent = "JARVIS isn't answering";
    $("text").textContent = e.message;
  }
}

refresh();
setInterval(refresh, 700);
