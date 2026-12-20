#!/usr/bin/python3 -I
"""Forward bounded chat reveal requests while the tray event stream is alive."""
import base64
import os
from pathlib import Path
import select
import socket
import stat
import sys
import time


def serve(folder, parent, app):
    if app not in ("qq", "wechat"):
        raise ValueError("Unknown application")
    prefix = (app + "-reveal ").encode("ascii")
    os.umask(0o077)
    lifetime = os.pidfd_open(parent)
    if folder.resolve(strict=True) != folder:
        return
    os.chdir(folder)
    name = f".wsl-{app}-reveal.sock"
    try:
        if not stat.S_ISSOCK(os.lstat(name).st_mode):
            return
        os.unlink(name)
    except FileNotFoundError:
        pass
    with socket.socket(socket.AF_UNIX, socket.SOCK_DGRAM) as listener:
        listener.bind(name)
        identity = os.lstat(name)
        try:
            after = 0
            while True:
                ready = select.select([lifetime, listener], [], [])[0]
                if lifetime in ready:
                    break
                data = listener.recv(3001)
                now = time.monotonic()
                if not data or len(data) > 3000 or now < after:
                    continue
                after = now + 0.45
                # One atomic line, shared with podman events. Never forward raw paths.
                os.write(1, prefix + base64.b64encode(data) + b"\n")
        finally:
            if os.path.samestat(identity, os.lstat(name)):
                os.unlink(name)


if __name__ == "__main__":
    app = sys.argv[2]
    serve(Path.home()/".local/share/wsl-pods/profiles"/app, int(sys.argv[1]), app)
