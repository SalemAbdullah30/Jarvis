// A screenshot made small enough to send: gjs -m picture-shrink.js from.png to.jpg 1920
import GdkPixbuf from 'gi://GdkPixbuf';
import system from 'system';

const [from, to, most] = system.programArgs;
const [, width] = GdkPixbuf.Pixbuf.get_file_info(from);
const small = GdkPixbuf.Pixbuf.new_from_file_at_scale(from, Math.min(width, Number(most)), -1, true);
// JPEG has no see-through: drawn onto a plain picture first.
const plain = GdkPixbuf.Pixbuf.new(GdkPixbuf.Colorspace.RGB, false, 8, small.get_width(), small.get_height());
plain.fill(0xff);
small.composite(plain, 0, 0, small.get_width(), small.get_height(), 0, 0, 1, 1, GdkPixbuf.InterpType.NEAREST, 255);
plain.savev(to, 'jpeg', ['quality'], ['85']);
