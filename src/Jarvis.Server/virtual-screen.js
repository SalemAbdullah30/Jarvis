// Gives this GNOME desktop a 1920x1080 screen of its own while no real one is connected, and takes it away when one is (jarvis-screen.service, one per signed-in desktop).
// GNOME keeps such a screen only for as long as the program that asked for it is there, so this one stays. It draws nothing itself: GNOME makes the picture, and only when
// something reads it (ScreenStream.cs). No driver and no rights beyond the session's own.   gjs -m virtual-screen.js
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import System from 'system';

const CAST = 'org.gnome.Mutter.ScreenCast', SHOW = 'org.gnome.Mutter.DisplayConfig', SHOW_AT = '/org/gnome/Mutter/DisplayConfig';
const NOTE = `${GLib.getenv('XDG_RUNTIME_DIR')}/jarvis-screen`; // there while the screen is ours, for the JARVIS helper
const bus = Gio.bus_get_sync(Gio.BusType.SESSION, null);
const loop = new GLib.MainLoop(null, false);
const call = (name, path, iface, method, args = null) => bus.call_sync(name, path, iface, method, args, null, 0, 5000, null).recursiveUnpack();
const bool = GLib.Variant.new_boolean, number = GLib.Variant.new_double;
let session = null, closed = 0, leaving = 0, said = '';

function say(what) {
    if (what !== said) print(what);
    said = what;
}

function drop() {
    if (closed) bus.signal_unsubscribe(closed);
    closed = 0;
    const old = session;
    session = null;
    GLib.unlink(NOTE);
    try { if (old) call(CAST, old, `${CAST}.Session`, 'Stop'); } catch (e) { /* GNOME ended it first */ }
}

function make() {
    [session] = call(CAST, '/org/gnome/Mutter/ScreenCast', CAST, 'CreateSession', new GLib.Variant('(a{sv})', [{}]));
    closed = bus.signal_subscribe(CAST, `${CAST}.Session`, 'Closed', session, null, 0, () => { drop(); look(); });
    // Scale 1: GNOME 50.1 can crash on a virtual screen whose size doesn't divide by its scale (Ubuntu bug 2174817).
    const mode = {size: new GLib.Variant('(uu)', [1920, 1080]), 'refresh-rate': number(30), 'is-preferred': bool(true), 'preferred-scale': number(1)};
    call(CAST, session, `${CAST}.Session`, 'RecordVirtual', new GLib.Variant('(a{sv})',
        [{'cursor-mode': GLib.Variant.new_uint32(0), 'is-platform': bool(true), modes: new GLib.Variant('aa{sv}', [mode])}]));
    call(CAST, session, `${CAST}.Session`, 'Start');
    GLib.file_set_contents(NOTE, 'virtual');
}

function look() {
    try {
        const [, monitors] = call(SHOW, SHOW_AT, SHOW, 'GetCurrentState');
        const real = monitors.map(m => m[0]).filter(([, vendor]) => vendor !== 'MetaVendor');
        if (real.length === 0) {
            if (leaving) GLib.source_remove(leaving);
            leaving = 0;
            if (!session) make();
            say('No screen is connected: this desktop is on a virtual one, 1920x1080.');
        } else if (session && !leaving) {
            // A moment, so a cable that's just being pushed in doesn't throw the windows to and fro.
            leaving = GLib.timeout_add(0, 1500, () => { leaving = 0; drop(); look(); return false; });
        } else if (!session) {
            say(`A screen is connected (${real.map(r => r[0]).join(', ')}).`);
        }
    } catch (e) {
        drop();
        say(`No virtual screen right now: ${e.message}`); // while the desktop is locked, for one; tried again
    }
}

GLib.unlink(NOTE);
bus.signal_subscribe(SHOW, SHOW, 'MonitorsChanged', SHOW_AT, null, 0, look);
GLib.timeout_add_seconds(0, 5, () => { if (!session) look(); return true; });
look();
loop.run();
System.exit(0);
