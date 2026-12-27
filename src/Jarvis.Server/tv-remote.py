"""The Android TV's remote control for the JARVIS service: a thin layer over the androidtvremote2 library (Android TV Remote protocol v2), no logic.

Started by TvLink.cs as "python3 -I tv-remote.py LIBRARY FOLDER" and gone with it. One JSON object a line, in and out; no network port of its own.
In:  start {address, id, seen} | key {name} | link {url} | find | pair {address} | code {code}      every one with a number, "n"
Out: {n, ok, problem}, and {state: {...}} whenever the TV reports something.
FOLDER holds the certificate he paired (cert.pem, key.pem). The library doesn't look at who answers, so that's done here: the TV must show the
certificate it had when it was paired.
"""
import asyncio
import hashlib
import json
import os
import sys
import threading

LIBRARY, FOLDER = sys.argv[1], sys.argv[2]
sys.path.insert(0, LIBRARY)
from androidtvremote2 import AndroidTVRemote, CannotConnect, ConnectionClosed, InvalidAuth  # noqa: E402

os.umask(0o077)
SERVICE = "_androidtvremote2._tcp"


def out(**what):
    sys.stdout.write(json.dumps(what) + "\n")
    sys.stdout.flush()


def look_around(seconds=4):
    """The Android TVs on the home network, from Ubuntu's own Avahi: [{name, address, id}]. The id stays the same when the address changes."""
    from gi.repository import Gio, GLib

    context, found = GLib.MainContext.new(), {}
    context.push_thread_default()
    try:
        bus, loop = Gio.bus_get_sync(Gio.BusType.SYSTEM), GLib.MainLoop.new(context, False)
        avahi = "org.freedesktop.Avahi"

        def new(_bus, _who, _path, _interface, signal, values):
            if signal != "ItemNew":
                return
            card, protocol, name, kind, domain, _flags = values.unpack()
            try:
                got = bus.call_sync(avahi, "/", avahi + ".Server", "ResolveService", GLib.Variant("(iisssiu)", (card, protocol, name, kind, domain, 0, 0)), None, 0, 2500, None).unpack()
            except GLib.Error:
                return
            notes = dict(bytes(t).decode("utf-8", "replace").partition("=")[::2] for t in got[9])
            found[got[7]] = {"name": name, "address": got[7], "id": notes.get("bt", "").upper()}

        listening = bus.signal_subscribe(avahi, avahi + ".ServiceBrowser", None, None, None, 0, new)
        bus.call_sync(avahi, "/", avahi + ".Server", "ServiceBrowserNew", GLib.Variant("(iissu)", (-1, 0, SERVICE, "local", 0)), None, 0, 2500, None)
        end = GLib.timeout_source_new(seconds * 1000)
        end.set_callback(lambda *_: loop.quit())
        end.attach(context)
        loop.run()
        bus.signal_unsubscribe(listening)
    except GLib.Error:
        pass
    finally:
        context.pop_thread_default()
    return list(found.values())


async def around():
    """In a thread of its own: GLib's loop and this one don't mix."""
    done, loop = asyncio.get_running_loop().create_future(), asyncio.get_running_loop()
    threading.Thread(target=lambda: (r := look_around(), loop.call_soon_threadsafe(done.set_result, r)), daemon=True).start()
    return await done


class Tv:
    def __init__(self):
        self.remote = self.pairing = self.running = None
        self.address = self.id = self.seen = ""
        self.problem = "starting"
        self.connected = False
        self.again = asyncio.Event()

    def make(self, address):
        return AndroidTVRemote("Jarvis", FOLDER + "/cert.pem", FOLDER + "/key.pem", address)

    def tell(self, *_):
        r, volume = self.remote, (self.remote.volume_info if self.remote else None) or {}
        out(state={"connected": self.connected, "address": self.address, "problem": self.problem, "on": r.is_on if r and self.connected else None, "app": (r.current_app or "") if r and self.connected else "",
                   "volume": volume.get("level"), "volume_max": volume.get("max"), "muted": bool(volume.get("muted"))})

    async def run(self):
        wait, failed = 1, 0
        while True:
            self.again.clear()
            try:
                self.remote = r = self.make(self.address)
                await asyncio.wait_for(r.async_connect(), 10)
                shown = hashlib.sha256(r._transport.get_extra_info("ssl_object").getpeercert(True)).hexdigest()
                if self.seen and shown != self.seen:
                    raise CannotConnect("another device answers at the TV's address")
                for add in (r.add_is_on_updated_callback, r.add_current_app_updated_callback, r.add_volume_info_updated_callback):
                    add(self.tell)
                self.connected, self.problem, wait, failed = True, None, 1, 0
                self.tell()
                await r._remote_message_protocol.on_con_lost
                self.problem = "the connection was lost"
            except InvalidAuth:
                self.problem, wait = "not paired", 300
            except (CannotConnect, ConnectionClosed, asyncio.TimeoutError) as e:
                self.problem = str(e) if "another device" in str(e) else "it doesn't answer"
                failed += 1
            finally:
                self.connected = False
                r.disconnect()
            self.tell()
            if failed >= 2 and self.id:  # perhaps the router gave it another address
                for tv in await around():
                    if tv["id"] == self.id and tv["address"] != self.address:
                        self.address, wait = tv["address"], 0
            try:
                await asyncio.wait_for(self.again.wait(), wait)
            except asyncio.TimeoutError:
                pass
            wait = min(max(wait, 1) * 2, 30) if self.problem != "not paired" else 300

    async def do(self, ask):
        what = ask["do"]
        if what == "start":
            self.address, self.id, self.seen = ask["address"], ask.get("id", ""), ask.get("seen", "")
            if self.running:
                self.running.cancel()
            self.running = asyncio.create_task(self.run())
        elif what == "again":
            self.again.set()
        elif what == "key":
            if not self.connected:
                raise ConnectionClosed
            self.remote.send_key_command(ask["name"])
        elif what == "link":
            if not self.connected:
                raise ConnectionClosed
            self.remote.send_launch_app_command(ask["url"])
            await asyncio.sleep(0.5)  # what it can't open it refuses at once, and it hangs up as well
            if not self.connected:
                raise ValueError("refused")
        elif what == "find":
            return {"found": await around()}
        elif what == "pair":
            if self.pairing:
                self.pairing.disconnect()
            self.pairing = p = self.make(ask["address"])
            await p.async_generate_cert_if_missing()
            name, mac = await p.async_get_name_and_mac()
            await asyncio.wait_for(p.async_start_pairing(), 15)
            seen = hashlib.sha256(p._pairing_message_protocol.transport.get_extra_info("ssl_object").getpeercert(True)).hexdigest()
            return {"name": name, "id": mac.upper(), "seen": seen}
        elif what == "code":
            if not self.pairing:
                raise ConnectionClosed
            await self.pairing.async_finish_pairing(ask["code"])
            self.pairing = None
        else:
            raise ValueError(what)
        return {}


async def main():
    tv, loop, busy = Tv(), asyncio.get_running_loop(), set()
    lines = asyncio.StreamReader()
    await loop.connect_read_pipe(lambda: asyncio.StreamReaderProtocol(lines), sys.stdin)

    async def answer(ask):
        try:
            out(n=ask.get("n"), ok=True, **await tv.do(ask))
        except InvalidAuth:
            out(n=ask.get("n"), ok=False, problem="the code isn't right")
        except (CannotConnect, ConnectionClosed, asyncio.TimeoutError, OSError):
            out(n=ask.get("n"), ok=False, problem="the TV doesn't answer")
        except (ValueError, KeyError):
            out(n=ask.get("n"), ok=False, problem="it refuses that")

    while line := await lines.readline():
        task = asyncio.create_task(answer(json.loads(line)))
        busy.add(task)
        task.add_done_callback(busy.discard)


asyncio.run(main())
