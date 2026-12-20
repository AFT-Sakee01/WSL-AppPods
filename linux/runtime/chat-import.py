#!/usr/bin/python3 -I
"""Handle a single explicit Windows file paste, drop or geometry restore."""
import json
import os
from pathlib import Path
import select
import sys
import time

from Xlib import display, X, XK, Xatom, protocol
from Xlib.ext import xtest

ROOT = Path("/home/desktop/Downloads")


def uris(names):
    if not isinstance(names, list) or not 1 <= len(names) <= 100:
        raise ValueError()
    result = []
    for name in names:
        relative = Path(name)
        item = ROOT / relative
        if (relative.is_absolute() or ".." in relative.parts or item.resolve(strict=True) != item
                or not item.is_file()):
            raise ValueError()
        result.append(item.as_uri())
    return ("\r\n".join(result) + "\r\n").encode("ascii")


def run(req):
    d = display.Display()
    root = d.screen().root
    atom = d.intern_atom
    op = req["op"]
    app = os.environ["WSL_CHAT_APP"]
    target = d.get_input_focus().focus
    if not hasattr(target, "get_wm_class"):
        return False
    while target != root and not target.get_wm_class():
        target = target.query_tree().parent
    if target == root or not any(n.lower() in (app, "weixin" if app == "wechat" else "qq")
                                 for n in (target.get_wm_class() or ())):
        return False
    geo = target.get_geometry()
    if target.get_attributes().map_state != X.IsViewable:
        return False
    if op == "restore":
        state = target.get_full_property(atom("_NET_WM_STATE"), X.AnyPropertyType)
        if state and atom("_NET_WM_STATE_MAXIMIZED_HORZ") in state.value:
            return False
        width, height = (int(geo.width * req["x"]), int(geo.height * req["y"]))
        if not (480 <= width <= geo.width and 320 <= height <= geo.height):
            return False
        target.configure(width=width, height=height)
        d.sync()
        return True
    if op not in ("paste", "drop"):
        return False
    data = uris(req["files"])
    uri = atom("text/uri-list")
    targets = atom("TARGETS")
    source = root.create_window(0, 0, 1, 1, 0, X.CopyFromParent)
    selection = atom("XdndSelection" if op == "drop" else "CLIPBOARD")
    source.set_selection_owner(selection, X.CurrentTime)
    if d.get_selection_owner(selection) != source:
        return False

    def send(kind, *args):
        target.send_event(protocol.event.ClientMessage(
            window=target, client_type=atom(kind), data=(32, [source.id, *args])))
        d.flush()

    if op == "drop":
        if not target.get_full_property(atom("XdndAware"), X.AnyPropertyType):
            return False
        x, y = req["x"], req["y"]
        if not (0 <= x < 1 and 0 <= y < 1):
            return False
        pos = root.translate_coords(target, int(geo.width*x), int(geo.height*y))
        xy = ((pos.x & 65535) << 16) | (pos.y & 65535)
        send("XdndEnter", 5 << 24, uri, 0, 0)
        send("XdndPosition", 0, xy, X.CurrentTime, atom("XdndActionCopy"))
    else:
        if not d.has_extension("XTEST"):
            return False
        ctrl = d.keysym_to_keycode(XK.XK_Control_L)
        key = d.keysym_to_keycode(XK.XK_v)
        for kind, code in [(X.KeyPress, ctrl), (X.KeyPress, key),
                           (X.KeyRelease, key), (X.KeyRelease, ctrl)]:
            xtest.fake_input(d, kind, code)
        d.flush()

    deadline = time.monotonic() + 4
    delivered = dropped = False
    while time.monotonic() < deadline:
        if not d.pending_events() and not select.select([d], [], [], .08)[0]:
            continue
        ev = d.next_event()
        if ev.type == X.SelectionRequest and ev.selection == selection:
            prop = ev.property or ev.target
            if ev.target == targets:
                ev.requestor.change_property(prop, Xatom.ATOM, 32,
                                             [targets, uri, atom("_APPPODS_LOCAL_PASTE")])
            elif ev.target == uri:
                ev.requestor.change_property(prop, uri, 8, data)
                delivered = True
                if op == "paste":
                    deadline = min(deadline, time.monotonic() + .65)
            else:
                prop = X.NONE
            ev.requestor.send_event(protocol.event.SelectionNotify(
                time=ev.time, requestor=ev.requestor, selection=ev.selection,
                target=ev.target, property=prop))
            d.flush()
        elif ev.type == X.SelectionClear:
            break
        elif ev.type == X.ClientMessage and op == "drop":
            args = ev.data[1]
            if args[0] != target.id:
                continue
            if ev.client_type == atom("XdndStatus") and not dropped:
                if not args[1] & 1:
                    send("XdndLeave", 0, 0, 0, 0)
                    return False
                send("XdndDrop", 0, X.CurrentTime, 0, 0)
                dropped = True
            elif ev.client_type == atom("XdndFinished"):
                return bool(args[1] & 1 and delivered)
    return delivered and (op == "paste" or dropped)


if __name__ == "__main__":
    sys.exit(0 if run(json.loads(sys.stdin.buffer.read(128*1024))) else 1)
