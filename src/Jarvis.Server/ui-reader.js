// What's in a window, for JARVIS's Ubuntu agent (UiReader.cs): asks the app itself over the accessibility bus, as a screen reader does.
// GNOME offers that library to C, Python and JavaScript only, so like the GNOME extension this is a thin layer; every decision is in C#.
//   gjs -m ui-reader.js read PID TITLE                    → {ok, things: [{path, role, name, x, y, width, height, pressable}]}
//   gjs -m ui-reader.js press PID TITLE PATH ROLE NAME    → does the thing's own action, if it's still the same thing
// Text in password fields is never read.
import Atspi from 'gi://Atspi?version=2.0';
import GLib from 'gi://GLib';
import system from 'system';

const [mode, pidText, title, path, role, name] = system.programArgs;
const LIMIT = 400;
const until = GLib.get_monotonic_time() + 3500000;
const PRESS = new Set(['button', 'push button', 'toggle button', 'menu button', 'link', 'check box', 'radio button', 'switch', 'page tab', 'tab', 'menu', 'menu item',
    'check menu item', 'radio menu item', 'list item', 'combo box', 'entry', 'icon', 'table cell', 'tree item']);
const attempt = (f, other = null) => { try { return f() ?? other; } catch (e) { return other; } };
const say = o => print(JSON.stringify(o));
// Methods of an interface are called through its prototype. Looked up once, outside "attempt": if a new version moves them, that's an error, not an empty window.
const [countText, getText] = [Atspi.Text.prototype.get_character_count, Atspi.Text.prototype.get_text];
const [countActions, doAction] = [Atspi.Action.prototype.get_n_actions, Atspi.Action.prototype.do_action];
if (![countText, getText, countActions, doAction].every(f => typeof f === 'function')) throw new Error('the accessibility library has changed');

function findApp(pid) {
    const desktop = Atspi.get_desktop(0);
    const n = attempt(() => desktop.get_child_count(), 0);
    let titled = null;
    for (let i = 0; i < n; i++) {
        const app = attempt(() => desktop.get_child_at_index(i));
        if (!app) continue;
        if (attempt(() => app.get_process_id(), 0) === pid) return app;
        // An app in a sandbox may report another number: then its window's title decides.
        for (let j = 0; j < Math.min(attempt(() => app.get_child_count(), 0), 10) && title; j++)
            if (attempt(() => app.get_child_at_index(j)?.get_name()) === title) titled ??= app;
    }
    return titled;
}

function findWindow(app) {
    const windows = [];
    for (let i = 0; i < Math.min(attempt(() => app.get_child_count(), 0), 30); i++) {
        const w = attempt(() => app.get_child_at_index(i));
        if (w) windows.push([w, i]);
    }
    const active = ([w]) => attempt(() => w.get_state_set().contains(Atspi.StateType.ACTIVE), false);
    return windows.find(([w]) => title && attempt(() => w.get_name()) === title) ?? windows.find(active) ?? windows[0] ?? null;
}

const roleOf = o => attempt(() => o.get_role_name(), '');

function nameOf(o, itsRole) {
    const own = attempt(() => o.get_name(), '').trim();
    if (own || itsRole === 'password text') return own;
    const text = attempt(() => o.get_text_iface());
    if (!text) return '';
    const length = attempt(() => countText.call(text), 0);
    return length > 0 ? attempt(() => getText.call(text, 0, Math.min(length, 600)), '').replace(/\uFFFC/g, ' ').replace(/\s+/g, ' ').trim() : '';
}

function read(root, at) {
    const things = [];
    const queue = [[root, String(at), false, false]];
    let cut = false;
    const into = (o, where, web, hidden) => {
        const n = Math.min(attempt(() => o.get_child_count(), 0), 300);
        for (let i = 0; i < n; i++) {
            const child = attempt(() => o.get_child_at_index(i));
            if (child) queue.push([child, `${where}/${i}`, web, hidden]);
        }
    };
    while (queue.length) {
        if (things.length >= LIMIT || GLib.get_monotonic_time() > until) { cut = true; break; }
        const [o, where, web, hidden] = queue.shift();
        const states = attempt(() => o.get_state_set());
        const showing = o === root || !states || states.contains(Atspi.StateType.SHOWING);
        // On a web page a box without a size of its own says it isn't showing, while what's in it is. Two of those inside each other is really out of sight.
        if (!showing && (!web || hidden && !states.contains(Atspi.StateType.VISIBLE))) continue;
        const itsRole = roleOf(o);
        const page = web || itsRole === 'document web';
        if (!showing) { into(o, where, page, true); continue; }
        const label = nameOf(o, itsRole);
        const box = attempt(() => o.get_component_iface()?.get_extents(Atspi.CoordType.WINDOW));
        if (o !== root && (label || itsRole === 'document web') && (!box || box.width > 0)) {
            things.push({
                path: where, role: itsRole, name: label.slice(0, 600), pressable: PRESS.has(itsRole),
                x: box?.x ?? 0, y: box?.y ?? 0, width: box?.width ?? 0, height: box?.height ?? 0,
            });
        }
        // A button's label inside the button says nothing new.
        if (label && PRESS.has(itsRole) && !['list item', 'menu', 'combo box', 'page tab', 'table cell', 'tree item'].includes(itsRole)) continue;
        into(o, where, page, false);
    }
    // Whether places count from the frame or from the surface with its shadow differs between toolkits; the window's own size tells which.
    const all = attempt(() => root.get_component_iface()?.get_extents(Atspi.CoordType.WINDOW));
    return {ok: true, things, cut, window: all ? {x: all.x, y: all.y, width: all.width, height: all.height} : null};
}

function press(app) {
    let o = app;
    for (const i of path.split('/')) o = o ? attempt(() => o.get_child_at_index(Number(i))) : null;
    if (!o || roleOf(o) !== role || nameOf(o, role).slice(0, 600) !== name) return {ok: false, error: `${name} isn't there any more`};
    const action = attempt(() => o.get_action_iface());
    if (!action || attempt(() => countActions.call(action), 0) < 1) return {ok: false, error: 'no action', pointer: true};
    return attempt(() => doAction.call(action, 0), false) ? {ok: true} : {ok: false, error: 'it refused', pointer: true};
}

Atspi.init();
Atspi.set_timeout(700, 1500);
const app = findApp(Number(pidText));
if (!app) say({ok: false, error: 'the app has no accessibility'});
else if (mode === 'press') say(press(app));
else {
    const window = findWindow(app);
    say(window ? read(window[0], window[1]) : {ok: false, error: 'no window'});
}
