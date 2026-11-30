// Runs the real hud/index.html + hud/hud.js in jsdom with a fake JARVIS settings API.
const fs = require('fs'), path = require('path');
const { JSDOM } = require('jsdom');
const hud = process.argv[2];
const html = fs.readFileSync(path.join(hud, 'index.html'), 'utf8');
const js = fs.readFileSync(path.join(hud, 'hud.js'), 'utf8');
let failures = 0;
const ok = (cond, msg) => { if (cond) console.log('PASS ' + msg); else { failures++; console.log('FAIL ' + msg); } };

function settings(done, extra = {}) {
  return {
    values: {
      owner_name: 'Sir', push_to_talk: { key: 'XButton2', mode: 'toggle', enabled: true, silence_stop_seconds: 1, no_speech_seconds: 8, max_seconds: 30 },
      audio: { microphone_name: '' }, voice: { enabled: true, voices: ['models\\piper\\en_GB-jarvis-high.onnx'], engine: 'kokoro', kokoro_voice: 'bm_fable' },
      onboarding: { done }, ...extra,
    },
    options: { microphones: ['Headset Earphone (Arctis Nova 7)'], voices: ['kokoro:bm_fable', 'kokoro:bf_emma', 'en_GB-alan-medium'], voice_current: 'kokoro:bm_fable' },
    user_settings_file: 'config\\user-settings.json',
    ptt_key_display: 'Mouse 5',
  };
}

async function run(done, scenario) {
  const posted = [];
  const dom = new JSDOM(html, { url: 'http://127.0.0.1:47000/?k=testkey', runScripts: 'outside-only', pretendToBeVisual: true });
  const w = dom.window;
  w.fetch = async (url, opts = {}) => {
    const body = opts.body ? JSON.parse(opts.body) : undefined;
    if (opts.method === 'POST') { posted.push({ url, body }); return { ok: true, status: 200, json: async () => ({ ok: true }) }; }
    return { ok: true, status: 200, json: async () => settings(done) };
  };
  w.HTMLElement.prototype.scrollIntoView = () => {};
  const noop = new Proxy(function () {}, { get: (t, k) => (k === Symbol.toPrimitive ? () => 0 : noop), apply: () => noop, set: () => true });
  w.HTMLCanvasElement.prototype.getContext = () => noop;
  w.eval(js.replace('"use strict";', ''));
  await new Promise((r) => setTimeout(r, 60));
  await scenario(w, posted);
  w.close();
}

(async () => {
  await run(false, async (w, posted) => {
    const $ = (id) => w.document.getElementById(id);
    ok(!$('welcome').classList.contains('hidden'), 'new install: welcome is shown');
    ok($('welcomeKicker').textContent.includes('step 1 of 4'), 'welcome starts at step 1');
    ok(/^Good (morning|afternoon|evening)\, Sir\.$|^Working late, Sir\.$/.test($('greeting').textContent), 'greeting uses the owner name: ' + $('greeting').textContent);
    ok(!$('greeting').textContent.includes('Salem'), 'greeting never says Salem');
    // invalid name is refused on the name step
    $('wName').value = 'Bad<name>';
    $('welcomeForm').dispatchEvent(new w.Event('submit', { cancelable: true }));
    ok($('welcomeMsg').textContent.includes('letters only'), 'an invalid name is refused with a plain message');
    ok($('welcomeKicker').textContent.includes('step 1 of 4'), 'an invalid name keeps the user on step 1');
    // valid name, then through the steps
    $('wName').value = "Mary-Jane O'Neil";
    $('welcomeForm').dispatchEvent(new w.Event('submit', { cancelable: true }));
    ok($('welcomeKicker').textContent.includes('step 2 of 4'), 'valid name moves to the microphone step');
    ok($('wMic').options[0].textContent === 'Windows default microphone', 'microphone list starts with the Windows default');
    $('wMic').value = '';
    $('welcomeForm').dispatchEvent(new w.Event('submit', { cancelable: true }));
    $('welcomeForm').dispatchEvent(new w.Event('submit', { cancelable: true }));
    ok($('welcomeKicker').textContent.includes('step 4 of 4'), 'reaches the talk button step');
    ok($('welcomeNext').textContent === 'Finish', 'last step says Finish');
    // a key pressed in the capture is taken as the talk button
    $('wCapture').click();
    w.dispatchEvent(new w.KeyboardEvent('keydown', { code: 'F13', key: 'F13', bubbles: true, cancelable: true }));
    ok($('wKey').value === 'F13', 'pressing a key sets the talk button');
    $('welcomeForm').dispatchEvent(new w.Event('submit', { cancelable: true }));
    await new Promise((r) => setTimeout(r, 20));
    const post = posted.find((p) => p.body && p.body.onboarding);
    ok(!!post, 'finishing posts to the settings API');
    ok(post && post.url === '/api/settings', 'the settings endpoint is used: ' + (post && post.url));
    ok(post && post.body.owner_name === "Mary-Jane O'Neil", 'owner name is saved');
    ok(post && post.body.audio.microphone_name === '', 'Windows default microphone is saved as empty');
    ok(post && post.body.push_to_talk.key === 'F13' && post.body.push_to_talk.enabled === true, 'talk button and enabled flag are saved');
    ok(post && post.body.onboarding.done === true, 'onboarding.done is set');
    ok(post && post.body.voice.engine === 'kokoro' && post.body.voice.kokoro_voice === 'bm_fable', 'kokoro voice is saved as engine + voice name');
  });

  await run(false, async (w, posted) => {
    const $ = (id) => w.document.getElementById(id);
    $('welcomeSkip').click();
    await new Promise((r) => setTimeout(r, 20));
    const post = posted.find((p) => p.body && p.body.onboarding);
    ok(post && Object.keys(post.body).join() === 'onboarding' && post.body.onboarding.done === true, 'skip only marks the welcome done (no other values change)');
  });

  await run(true, async (w) => {
    const $ = (id) => w.document.getElementById(id);
    ok($('welcome').classList.contains('hidden'), 'finished install: welcome stays hidden');
  });

  await run(false, async (w) => {
    const $ = (id) => w.document.getElementById(id);
    $('welcomeBack'); // exists
    ok(!$('welcome').classList.contains('hidden'), 'welcome visible again on step 1 for a new install');
    ok($('welcomeBack').classList.contains('hidden'), 'Back is hidden on the first step');
  });

  console.log(failures === 0 ? '\nALL HUD WELCOME CHECKS PASSED' : `\n${failures} HUD WELCOME CHECK(S) FAILED`);
  process.exit(failures === 0 ? 0 : 1);
})().catch((e) => { console.error(e); process.exit(1); });
