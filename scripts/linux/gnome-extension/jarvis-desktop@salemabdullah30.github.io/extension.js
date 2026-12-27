// JARVIS desktop control: the one piece of JARVIS in JavaScript, because on GNOME's Wayland only a GNOME Shell
// extension may list, focus, close and arrange other apps' windows, take a screenshot, or click and type. It does
// nothing by itself: it answers JARVIS's desktop helper (same user, same session) on the session bus at
// org.gnome.Shell /org/jarvis/Desktop, interface org.jarvis.Desktop. Every method returns a JSON string.
// Written for GNOME 46 to 50; where GNOME changed a call between versions, both forms are tried.

import Clutter from 'gi://Clutter';
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import Meta from 'gi://Meta';
import Shell from 'gi://Shell';
import St from 'gi://St';
import * as Config from 'resource:///org/gnome/shell/misc/config.js';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import {Extension} from 'resource:///org/gnome/shell/extensions/extension.js';

// 2: where windows are and Place, workspaces, the clipboard, holding a mouse button (for dragging).
const VERSION = 2;

const IFACE = `
<node>
  <interface name="org.jarvis.Desktop">
    <method name="Version"><arg type="s" direction="out" name="json"/></method>
    <method name="Windows"><arg type="s" direction="out" name="json"/></method>
    <method name="Apps"><arg type="s" direction="out" name="json"/></method>
    <method name="App">
      <arg type="s" direction="in" name="id"/><arg type="s" direction="in" name="action"/>
      <arg type="s" direction="out" name="json"/>
    </method>
    <method name="Window">
      <arg type="s" direction="in" name="id"/><arg type="s" direction="in" name="action"/>
      <arg type="s" direction="out" name="json"/>
    </method>
    <method name="Place">
      <arg type="s" direction="in" name="id"/>
      <arg type="i" direction="in" name="x"/><arg type="i" direction="in" name="y"/>
      <arg type="i" direction="in" name="width"/><arg type="i" direction="in" name="height"/>
      <arg type="s" direction="out" name="json"/>
    </method>
    <method name="Workspace"><arg type="i" direction="in" name="index"/><arg type="s" direction="out" name="json"/></method>
    <method name="Clipboard">
      <arg type="s" direction="in" name="action"/><arg type="s" direction="in" name="text"/>
      <arg type="s" direction="out" name="json"/>
    </method>
    <method name="Screenshot">
      <arg type="s" direction="in" name="path"/><arg type="s" direction="out" name="json"/>
    </method>
    <method name="Input">
      <arg type="s" direction="in" name="request"/><arg type="s" direction="out" name="json"/>
    </method>
    <method name="Notify">
      <arg type="s" direction="in" name="title"/><arg type="s" direction="in" name="body"/>
      <arg type="s" direction="out" name="json"/>
    </method>
  </interface>
</node>`;

const json = value => JSON.stringify(value);
const fail = message => json({ok: false, error: String(message)});
const done = (message, extra = {}) => json({ok: true, message, ...extra});

function tryCalls(...calls) {
    let last = null;
    for (const call of calls) {
        try {
            return call();
        } catch (e) {
            last = e;
        }
    }
    throw last;
}

function isMaximized(w) {
    return tryCalls(
        () => w.is_maximized(),
        () => w.maximized_horizontally && w.maximized_vertically,
        () => w.get_maximized() !== 0);
}

function normalWindows() {
    return global.display.list_all_windows()
        .filter(w => w.get_window_type() === Meta.WindowType.NORMAL && !w.is_skip_taskbar())
        .sort((a, b) => b.get_user_time() - a.get_user_time());
}

function describe(w) {
    const app = Shell.WindowTracker.get_default().get_window_app(w);
    let workspace = -1;
    try { workspace = w.get_workspace()?.index() ?? -1; } catch (e) { /* on all workspaces */ }
    const f = w.get_frame_rect();
    const b = w.get_buffer_rect(); // the app's own surface, shadow included: what its buttons' positions count from
    return {
        id: String(w.get_id()),
        title: w.get_title() ?? '',
        app: app?.get_name() ?? w.get_wm_class() ?? '',
        app_id: app?.get_id() ?? '',
        focused: global.display.focus_window === w,
        minimized: w.minimized,
        maximized: Boolean(isMaximized(w)),
        fullscreen: w.is_fullscreen(),
        monitor: w.get_monitor(),
        workspace,
        pid: w.get_pid(),
        resizable: w.allows_resize() || Boolean(isMaximized(w)) || w.is_fullscreen(), // both only for now
        frame: {x: f.x, y: f.y, width: f.width, height: f.height},
        surface: {x: b.x, y: b.y, width: b.width, height: b.height},
    };
}

/** Each screen with the part of it windows may use (without the top bar and the dock). */
function screens() {
    const primary = global.display.get_primary_monitor();
    const list = [];
    for (let i = 0; i < global.display.get_n_monitors(); i++) {
        const g = global.display.get_monitor_geometry(i);
        const a = Main.layoutManager.getWorkAreaForMonitor(i);
        list.push({
            index: i, primary: i === primary, scale: global.display.get_monitor_scale(i),
            x: g.x, y: g.y, width: g.width, height: g.height,
            work: {x: a.x, y: a.y, width: a.width, height: a.height},
        });
    }
    return list;
}

function findWindow(id) {
    // "this" is the window in front, and only that: never guess a window in the background.
    if (id === 'active' || id === '') return global.display.focus_window ?? null;
    return normalWindows().find(w => String(w.get_id()) === id) ?? null;
}

function backend() {
    return tryCalls(
        () => global.stage.context.get_backend(),
        () => global.stage.get_context().get_backend(),
        () => Clutter.get_default_backend());
}

// Key names JARVIS sends ("ctrl", "f11", "page up", "a") → Clutter key values.
const KEYS = {
    ctrl: 'Control_L', control: 'Control_L', alt: 'Alt_L', shift: 'Shift_L', super: 'Super_L', windows: 'Super_L',
    cmd: 'Super_L', escape: 'Escape', esc: 'Escape', enter: 'Return', return: 'Return', space: 'space',
    spacebar: 'space', tab: 'Tab', backspace: 'BackSpace', delete: 'Delete', home: 'Home', end: 'End',
    'page up': 'Page_Up', pageup: 'Page_Up', 'page down': 'Page_Down', pagedown: 'Page_Down',
    up: 'Up', down: 'Down', left: 'Left', right: 'Right', plus: 'plus', minus: 'minus',
};

function keyval(name) {
    const n = name.trim().toLowerCase();
    if (/^f([1-9]|1[0-2])$/.test(n)) return Clutter[`KEY_${n.toUpperCase()}`];
    if (KEYS[n]) return Clutter[`KEY_${KEYS[n]}`];
    if ([...n].length === 1) return Clutter.unicode_to_keysym(n.codePointAt(0));
    const direct = Clutter[`KEY_${name.trim()}`];
    if (direct !== undefined) return direct;
    throw new Error(`I don't know the key "${name}"`);
}

export default class JarvisDesktop extends Extension {
    enable() {
        this._dbus = Gio.DBusExportedObject.wrapJSObject(IFACE, this);
        this._dbus.export(Gio.DBus.session, '/org/jarvis/Desktop');
        const seat = backend().get_default_seat();
        this._pointer = seat.create_virtual_device(Clutter.InputDeviceType.POINTER_DEVICE);
        this._keyboard = seat.create_virtual_device(Clutter.InputDeviceType.KEYBOARD_DEVICE);
    }

    disable() {
        if (this._held) this._pointer?.notify_button(GLib.get_monotonic_time(), Clutter.BUTTON_PRIMARY, Clutter.ButtonState.RELEASED);
        this._held = false;
        this._dbus?.unexport();
        this._dbus = null;
        this._pointer = null;
        this._keyboard = null;
    }

    Version() {
        return json({ok: true, version: VERSION, shell: Config.PACKAGE_VERSION});
    }

    Windows() {
        try {
            const [width, height] = global.display.get_size();
            const [px, py] = global.get_pointer();
            const spaces = global.workspace_manager;
            return json({
                ok: true, version: VERSION,
                screen: {width, height, monitors: global.display.get_n_monitors(), list: screens()},
                workspaces: {count: spaces.get_n_workspaces(), active: spaces.get_active_workspace_index()},
                pointer: {x: px, y: py},
                windows: normalWindows().map(describe),
            });
        } catch (e) {
            return fail(e);
        }
    }

    Apps() {
        try {
            const system = Shell.AppSystem.get_default();
            const running = new Set(system.get_running().map(a => a.get_id()));
            const apps = system.get_installed()
                .filter(info => { try { return info.should_show(); } catch (e) { return true; } })
                .map(info => ({id: info.get_id(), name: info.get_display_name?.() ?? info.get_name(), running: running.has(info.get_id())}));
            return json({ok: true, apps});
        } catch (e) {
            return fail(e);
        }
    }

    App(id, action) {
        try {
            const app = Shell.AppSystem.get_default().lookup_app(id);
            if (!app) return fail(`no app called ${id}`);
            const name = app.get_name();
            switch (action) {
            case 'activate':
                app.activate();
                return done(`${name} is in front`);
            case 'new':
                app.open_new_window(-1);
                return done(`opened a new ${name} window`);
            case 'quit':
                if (app.get_state() === Shell.AppState.STOPPED) return done(`${name} wasn't open`);
                if (!app.request_quit()) app.get_windows().forEach(w => w.delete(global.get_current_time()));
                return done(`closed ${name}`);
            default:
                return fail(`unknown app action ${action}`);
            }
        } catch (e) {
            return fail(e);
        }
    }

    Window(id, action) {
        try {
            const w = findWindow(id);
            if (!w) return fail(id === 'active' || id === '' ? "there's no window in front" : 'that window is gone');
            const t = global.get_current_time();
            const title = w.get_title() ?? 'the window';
            switch (action) {
            case 'focus':
                if (w.minimized) w.unminimize();
                Main.activateWindow(w, t);
                return done(`${title} is in front`);
            case 'close':
                w.delete(t);
                return done(`closed ${title}`);
            case 'minimize':
                w.minimize();
                return done(`minimized ${title}`);
            case 'maximize':
                if (w.minimized) w.unminimize();
                tryCalls(() => w.maximize(Meta.MaximizeFlags.BOTH), () => w.maximize());
                return done(`maximized ${title}`);
            case 'restore':
                if (w.minimized) w.unminimize();
                if (w.is_fullscreen()) w.unmake_fullscreen();
                if (isMaximized(w)) tryCalls(() => w.unmaximize(Meta.MaximizeFlags.BOTH), () => w.unmaximize());
                return done(`restored ${title}`);
            case 'fullscreen':
                if (w.minimized) w.unminimize();
                w.make_fullscreen();
                Main.activateWindow(w, t);
                return done(`${title} is full screen`);
            case 'unfullscreen':
                w.unmake_fullscreen();
                return done(`${title} isn't full screen any more`);
            default: {
                const space = /^workspace:(\d+)$/.exec(action);
                if (space) {
                    w.change_workspace_by_index(Number(space[1]), true);
                    return done(`moved ${title} to workspace ${Number(space[1]) + 1}`);
                }
                const monitor = /^monitor:(\d+)$/.exec(action);
                if (monitor) {
                    w.move_to_monitor(Number(monitor[1]));
                    return done(`moved ${title} to screen ${Number(monitor[1]) + 1}`);
                }
                return fail(`unknown window action ${action}`);
            }
            }
        } catch (e) {
            return fail(e);
        }
    }

    // The frame he sees (no shadow) goes exactly there. An app may keep a minimum size, so what came of it is read back.
    Place(id, x, y, width, height) {
        try {
            const w = findWindow(id);
            if (!w) return fail(id === 'active' || id === '' ? "there's no window in front" : 'that window is gone');
            if (width < 1 || height < 1) return fail("that isn't a size");
            if (w.minimized) w.unminimize();
            if (w.is_fullscreen()) w.unmake_fullscreen();
            if (isMaximized(w) || w.maximized_horizontally || w.maximized_vertically)
                tryCalls(() => w.unmaximize(Meta.MaximizeFlags.BOTH), () => w.unmaximize());
            w.move_resize_frame(true, x, y, width, height);
            return done('placed');
        } catch (e) {
            return fail(e);
        }
    }

    Workspace(index) {
        try {
            const spaces = global.workspace_manager;
            const space = index < 0 ? null : spaces.get_workspace_by_index(index);
            if (!space) return fail(`there are only ${spaces.get_n_workspaces()} workspaces`);
            space.activate(global.get_current_time());
            return done(`on workspace ${index + 1}`);
        } catch (e) {
            return fail(e);
        }
    }

    ClipboardAsync([action, text], invocation) {
        const reply = answer => invocation.return_value(new GLib.Variant('(s)', [answer]));
        try {
            const clipboard = St.Clipboard.get_default();
            if (action === 'set') {
                clipboard.set_text(St.ClipboardType.CLIPBOARD, text);
                reply(done('copied'));
            } else {
                clipboard.get_text(St.ClipboardType.CLIPBOARD, (_source, found) => reply(done('read', {text: found ?? ''})));
            }
        } catch (e) {
            reply(fail(e));
        }
    }

    ScreenshotAsync([path], invocation) {
        const reply = text => invocation.return_value(new GLib.Variant('(s)', [text]));
        try {
            if (!path.startsWith('/') || path.includes('..')) {
                reply(fail('the screenshot path must be a plain absolute path'));
                return;
            }
            // GNOME 50 crashes when asked for a picture while there's no screen.
            if (global.display.get_n_monitors() < 1) {
                reply(fail('there is no screen right now'));
                return;
            }
            const file = Gio.File.new_for_path(path);
            const stream = file.replace(null, false, Gio.FileCreateFlags.REPLACE_DESTINATION, null);
            const shot = new Shell.Screenshot();
            shot.screenshot(false, stream, (source, result) => {
                try {
                    source.screenshot_finish(result);
                    stream.close(null);
                    const [w, h] = global.display.get_size();
                    reply(done('took a screenshot', {path, width: w, height: h}));
                } catch (e) {
                    reply(fail(e));
                }
            });
        } catch (e) {
            reply(fail(e));
        }
    }

    // {"type":"click","x":100,"y":200,"button":1,"count":1} · {"type":"move","x":..,"y":..}
    // {"type":"scroll","direction":"down","steps":3} · {"type":"keys","keys":["ctrl","t"]} · {"type":"text","text":"hello"}
    Input(request) {
        try {
            const r = JSON.parse(request);
            const now = () => GLib.get_monotonic_time();
            switch (r.type) {
            case 'move':
                this._pointer.notify_absolute_motion(now(), r.x, r.y);
                return done('moved the pointer');
            case 'click': {
                const button = r.button === 3 ? Clutter.BUTTON_SECONDARY : r.button === 2 ? Clutter.BUTTON_MIDDLE : Clutter.BUTTON_PRIMARY;
                if (typeof r.x === 'number' && typeof r.y === 'number') this._pointer.notify_absolute_motion(now(), r.x, r.y);
                for (let i = 0; i < (r.count ?? 1); i++) {
                    this._pointer.notify_button(now(), button, Clutter.ButtonState.PRESSED);
                    this._pointer.notify_button(now(), button, Clutter.ButtonState.RELEASED);
                }
                return done('clicked');
            }
            case 'button': // held down or let go: the helper drags with it, step by step
                this._pointer.notify_button(now(), Clutter.BUTTON_PRIMARY, r.down ? Clutter.ButtonState.PRESSED : Clutter.ButtonState.RELEASED);
                this._held = Boolean(r.down);
                return done(r.down ? 'button down' : 'button up');
            case 'scroll': {
                const direction = {up: Clutter.ScrollDirection.UP, down: Clutter.ScrollDirection.DOWN,
                    left: Clutter.ScrollDirection.LEFT, right: Clutter.ScrollDirection.RIGHT}[r.direction] ?? Clutter.ScrollDirection.DOWN;
                for (let i = 0; i < Math.min(r.steps ?? 3, 30); i++)
                    this._pointer.notify_discrete_scroll(now(), direction, Clutter.ScrollSource.WHEEL);
                return done(`scrolled ${r.direction ?? 'down'}`);
            }
            case 'keys': {
                // Keys and text go to the window in front; with none, they'd go nowhere, so say so.
                if (!global.display.focus_window) return fail("there's no window in front to press keys in");
                const values = r.keys.map(keyval);
                for (const v of values) this._keyboard.notify_keyval(now(), v, Clutter.KeyState.PRESSED);
                for (const v of [...values].reverse()) this._keyboard.notify_keyval(now(), v, Clutter.KeyState.RELEASED);
                return done(`pressed ${r.keys.join('+')}`);
            }
            case 'text': {
                if (!global.display.focus_window) return fail("there's no window in front to type into");
                for (const ch of String(r.text)) {
                    const v = ch === '\n' ? Clutter.KEY_Return : Clutter.unicode_to_keysym(ch.codePointAt(0));
                    this._keyboard.notify_keyval(now(), v, Clutter.KeyState.PRESSED);
                    this._keyboard.notify_keyval(now(), v, Clutter.KeyState.RELEASED);
                }
                return done(`typed ${[...String(r.text)].length} characters`);
            }
            default:
                return fail(`unknown input ${r.type}`);
            }
        } catch (e) {
            return fail(e);
        }
    }

    Notify(title, body) {
        try {
            Main.notify(title, body);
            return done('shown');
        } catch (e) {
            return fail(e);
        }
    }
}
