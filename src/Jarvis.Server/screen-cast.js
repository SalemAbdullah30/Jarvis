// Asks GNOME for this desktop's own picture, live, as a PipeWire stream, and prints which one it is. A thin reader, no logic: GNOME gives the picture only for as long as
// the program that asked is there, so it stays until it's stopped. Used by ScreenStream.cs.   gjs -m screen-cast.js [screen number, from 0]
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';

const bus = Gio.bus_get_sync(Gio.BusType.SESSION, null);
const CAST = 'org.gnome.Mutter.ScreenCast', SHOW = 'org.gnome.Mutter.DisplayConfig';
const loop = new GLib.MainLoop(null, false);
const call = (name, path, iface, method, args = null) => bus.call_sync(name, path, iface, method, args, null, 0, 5000, null).recursiveUnpack();

const [, monitors, logical] = call(SHOW, '/org/gnome/Mutter/DisplayConfig', SHOW, 'GetCurrentState');
const shown = logical.map(l => ({primary: l[4], connector: l[5][0][0], turned: l[3] % 2 === 1}));
const size = w => { // in the picture's own pixels, the way it hangs
    const mode = monitors.find(m => m[0][0] === w.connector)?.[1].find(m => m[6]['is-current']);
    return !mode ? {} : w.turned ? {width: mode[2], height: mode[1]} : {width: mode[1], height: mode[2]};
};
const wanted = ARGV.length > 0 ? shown[Number(ARGV[0])] : shown.find(l => l.primary) ?? shown[0];
if (!wanted) {
    print(JSON.stringify({error: monitors.length === 0 ? 'no screen is connected' : 'there is no such screen'}));
} else {
    const [session] = call(CAST, '/org/gnome/Mutter/ScreenCast', CAST, 'CreateSession', new GLib.Variant('(a{sv})', [{}]));
    const [stream] = call(CAST, session, `${CAST}.Session`, 'RecordMonitor',
        new GLib.Variant('(sa{sv})', [wanted.connector, {'cursor-mode': GLib.Variant.new_uint32(1)}]));
    bus.signal_subscribe(CAST, `${CAST}.Stream`, 'PipeWireStreamAdded', stream, null, 0,
        (_c, _s, _p, _i, _n, v) => print(JSON.stringify({node: v.deepUnpack()[0], connector: wanted.connector, ...size(wanted)})));
    bus.signal_subscribe(CAST, `${CAST}.Session`, 'Closed', session, null, 0, () => loop.quit());
    call(CAST, session, `${CAST}.Session`, 'Start');
    loop.run();
}
