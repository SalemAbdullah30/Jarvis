// The pictures he asked to see, on the screen. Run by the desktop helper, which writes to its input: one line of JSON
// ({"live":bool,"pictures":[{"caption":"…","length":n}]}) and then the pictures' bytes, one after the other. It answers each with a line
// once they're really drawn. Esc or a click closes it, and so does the end of its input. No picture is written anywhere.
import Gdk from 'gi://Gdk?version=4.0';
import Gio from 'gi://Gio';
import GioUnix from 'gi://GioUnix';
import GLib from 'gi://GLib';
import Gtk from 'gi://Gtk?version=4.0';

Gio._promisify(Gio.DataInputStream.prototype, 'read_line_async', 'read_line_finish_utf8');
Gio._promisify(Gio.InputStream.prototype, 'read_bytes_async', 'read_bytes_finish');

const app = new Gtk.Application({application_id: 'org.jarvis.Pictures', flags: Gio.ApplicationFlags.NON_UNIQUE});
const say = what => print(JSON.stringify(what));

async function exactly(input, length) {
    const parts = new Uint8Array(length);
    let at = 0;
    while (at < length) {
        const got = (await input.read_bytes_async(length - at, GLib.PRIORITY_DEFAULT, null)).toArray();
        if (got.length === 0) throw new Error('cut short');
        parts.set(got, at);
        at += got.length;
    }
    return new GLib.Bytes(parts);
}

app.connect('activate', () => {
    const css = new Gtk.CssProvider();
    css.load_from_string(`window { background: #000; } .caption { color: #fff; background: rgba(0,0,0,.6); border-radius: 12px; padding: 8px 18px; margin: 24px; font-size: 26px; }
        .live { color: #fff; background: #c01c28; border-radius: 12px; padding: 6px 16px; margin: 24px; font-size: 24px; font-weight: bold; }`);
    Gtk.StyleContext.add_provider_for_display(Gdk.Display.get_default(), css, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION);
    const window = new Gtk.ApplicationWindow({application: app, title: 'JARVIS pictures', default_width: 1280, default_height: 720});
    const row = new Gtk.Box({homogeneous: true, spacing: 8});
    const over = new Gtk.Overlay({child: row});
    const live = new Gtk.Label({label: '● LIVE', halign: Gtk.Align.END, valign: Gtk.Align.START, css_classes: ['live'], visible: false});
    over.add_overlay(live);
    window.set_child(over);
    const keys = new Gtk.EventControllerKey();
    keys.connect('key-pressed', (_k, key) => { if (key === Gdk.KEY_Escape) window.close(); return key === Gdk.KEY_Escape; });
    window.add_controller(keys);
    const click = new Gtk.GestureClick();
    click.connect('released', () => window.close());
    window.add_controller(click);
    let slots = [];
    const show = (pictures, isLive) => {
        if (slots.length !== pictures.length) {
            for (const s of slots) row.remove(s.box);
            slots = pictures.map(() => {
                const picture = new Gtk.Picture({content_fit: Gtk.ContentFit.CONTAIN, hexpand: true, vexpand: true});
                const caption = new Gtk.Label({halign: Gtk.Align.START, valign: Gtk.Align.END, css_classes: ['caption']});
                const box = new Gtk.Overlay({child: picture});
                box.add_overlay(caption);
                row.append(box);
                return {box, picture, caption};
            });
        }
        pictures.forEach((p, i) => { slots[i].picture.set_paintable(p.texture); slots[i].caption.set_label(p.caption); slots[i].caption.visible = p.caption.length > 0; });
        live.visible = isLive;
        if (!window.get_mapped()) { window.fullscreen(); window.present(); }
        // Two frames on: the one with these pictures has been drawn.
        let frames = 0;
        window.add_tick_callback(() => {
            if (++frames < 3) return GLib.SOURCE_CONTINUE;
            say({shown: pictures.length, width: window.get_width(), height: window.get_height()});
            return GLib.SOURCE_REMOVE;
        });
    };
    (async () => {
        const input = new Gio.DataInputStream({base_stream: new GioUnix.InputStream({fd: 0, close_fd: false}), buffer_size: 1 << 16});
        for (;;) {
            const [line] = await input.read_line_async(GLib.PRIORITY_DEFAULT, null);
            if (line === null) break;
            const said = JSON.parse(line);
            const pictures = [];
            for (const p of said.pictures) pictures.push({caption: p.caption, bytes: await exactly(input, p.length)});
            try {
                for (const p of pictures) p.texture = Gdk.Texture.new_from_bytes(p.bytes);
            } catch (e) {
                say({error: 'a picture can\'t be read'});
                continue;
            }
            show(pictures, said.live === true);
        }
        app.quit();
    })().catch(e => { printerr(e.message); app.quit(); });
});
app.run([]);
