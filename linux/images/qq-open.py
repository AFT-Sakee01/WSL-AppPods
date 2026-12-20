#!/usr/bin/python3 -I
"""QQ-only file handoff. No URL forwarding or commands over the socket."""
from pathlib import Path
import os
import socket
import sys
from urllib.parse import urlsplit, unquote

ROOT = Path("/home/desktop/Downloads")
SOCKET = "/home/desktop/.wsl-qq-reveal.sock"


def relative_path(value):
    if value.lower().startswith("file:"):
        uri = urlsplit(value)
        if uri.netloc not in ("", "localhost") or uri.query or uri.fragment:
            raise ValueError()
        value = unquote(uri.path, errors="strict")
    path = Path(value)
    if not path.is_absolute():
        path = Path.cwd() / path
    rel = path.relative_to(ROOT)
    if ".." in rel.parts or path.resolve(strict=True) != path:
        raise ValueError()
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
                raise dbus.exceptions.DBusException("Outside QQ downloads", name="org.freedesktop.DBus.Error.InvalidArgs")

        @dbus.service.method(api, in_signature="ass", out_signature="")
        def ShowFolders(self, uris, startup):
            self.ShowItems(uris, startup)

    name = dbus.service.BusName(api, bus=bus, do_not_queue=True)
    manager = Files(name, "/org/freedesktop/FileManager1")
    GLib.MainLoop().run()


if __name__ == "__main__":
    if sys.argv[1:] == ["--qq-file-manager"]:
        serve()
    else:
        args = sys.argv[1:]
        if args[:1] == ["--"]:
            args = args[1:]
        if len(args) == 1 and (args[0].startswith("/") or args[0].lower().startswith("file:") or ":" not in args[0]):
            sys.exit(0 if reveal(args[0]) else 1)
        os.execv("/usr/lib/qq-xdg-open.orig", ["xdg-open", *sys.argv[1:]])
