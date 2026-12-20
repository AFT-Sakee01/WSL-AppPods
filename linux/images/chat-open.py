#!/usr/bin/python3 -I
"""Per-application file handoff. No URL forwarding or commands over the socket."""
from pathlib import Path
import os
import filecmp
import shutil
import socket
import sys
from urllib.parse import urlsplit, unquote

ROOT = Path("/home/desktop/Downloads")
APP = os.environ.get("WSL_CHAT_APP", "qq")
if APP not in ("qq", "wechat"):
    raise ValueError("Unknown application")
SOCKET = f"/home/desktop/.wsl-{APP}-reveal.sock"


def export_attachment(path):
    # Only the individual attachment requested by WeChat, never a profile or a folder.
    parts = path.relative_to("/home/desktop/xwechat_files").parts
    if len(parts) < 4 or parts[1:3] != ("msg", "file") or not path.is_file():
        raise ValueError()
    if any(c in path.name for c in '<>:"/\\|?*') or path.name.endswith((" ", ".")):
        raise ValueError()
    dest = ROOT / "微信附件"
    dest.mkdir(mode=0o700, exist_ok=True)
    if dest.resolve(strict=True) != dest:
        raise ValueError()
    for n in range(100):
        target = dest / (path.name if n == 0 else f"{path.stem} ({n}){path.suffix}")
        try:
            out = target.open("xb")
        except FileExistsError:
            if not target.is_symlink() and target.is_file() and filecmp.cmp(path, target, shallow=False):
                return target
            continue
        try:
            with out, path.open("rb") as source:
                shutil.copyfileobj(source, out, length=1024*1024)
        except OSError:
            target.unlink(missing_ok=True)
            raise
        return target
    raise FileExistsError()


def relative_path(value):
    if value.lower().startswith("file:"):
        uri = urlsplit(value)
        if uri.netloc not in ("", "localhost") or uri.query or uri.fragment:
            raise ValueError()
        value = unquote(uri.path, errors="strict")
    path = Path(value)
    if not path.is_absolute():
        path = Path.cwd() / path
    if ".." in path.parts or path.resolve(strict=True) != path:
        raise ValueError()
    if APP == "wechat" and not path.is_relative_to(ROOT):
        path = export_attachment(path)
    rel = path.relative_to(ROOT)
    if not (path.is_dir() or path.is_file()):
        raise ValueError()
    return str(rel)


def reveal(value):
    try:
        data = relative_path(value).encode("utf-8")
        if len(data) > 3000:
            return False
        with socket.socket(socket.AF_UNIX, socket.SOCK_DGRAM) as sender:
            sender.settimeout(0.5)
            return sender.sendto(data, SOCKET) == len(data)
    except (OSError, RuntimeError, ValueError):
        return False


def serve():
    import dbus
    import dbus.service
    from dbus.mainloop.glib import DBusGMainLoop
    from gi.repository import GLib
    DBusGMainLoop(set_as_default=True)
    bus = dbus.SessionBus()
    api = "org.freedesktop.FileManager1"

    class Files(dbus.service.Object):
        @dbus.service.method(api, in_signature="ass", out_signature="")
        def ShowItems(self, uris, startup):
            if not uris or not reveal(str(uris[0])):
                raise dbus.exceptions.DBusException("Outside application downloads", name="org.freedesktop.DBus.Error.InvalidArgs")

        @dbus.service.method(api, in_signature="ass", out_signature="")
        def ShowFolders(self, uris, startup):
            self.ShowItems(uris, startup)

    name = dbus.service.BusName(api, bus=bus, do_not_queue=True)
    manager = Files(name, "/org/freedesktop/FileManager1")
    GLib.MainLoop().run()


if __name__ == "__main__":
    if sys.argv[1:] == [f"--{APP}-file-manager"]:
        serve()
    else:
        args = sys.argv[1:]
        if args[:1] == ["--"]:
            args = args[1:]
        if len(args) == 1 and (args[0].startswith("/") or args[0].lower().startswith("file:") or ":" not in args[0]):
            sys.exit(0 if reveal(args[0]) else 1)
        os.execv("/usr/lib/chat-xdg-open.orig", ["xdg-open", *sys.argv[1:]])
