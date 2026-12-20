"""Exercise QQ path handling without reading any real downloads or starting Explorer."""
import base64
import importlib.util
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest


ROOT = Path(__file__).resolve().parents[1]


def load(name, path):
    spec = importlib.util.spec_from_file_location(name, ROOT / path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class QQFilesTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.home = Path(temp.name)
        self.open = load("qq_open", "linux/images/chat-open.py")
        self.root = self.home / "Downloads"
        self.root.mkdir()
        self.open.ROOT = self.root
        self.open.SOCKET = str(self.home / ".wsl-qq-reveal.sock")

    def test_uri(self):
        path = self.root / "测试 子目录" / "A #1, (2).txt"
        path.parent.mkdir()
        path.touch()
        for value in (str(path), path.as_uri()):
            self.assertEqual(self.open.relative_path(value), "测试 子目录/A #1, (2).txt")
        self.assertEqual(self.open.relative_path(self.root.as_uri()), ".")

    def test_outside(self):
        (self.root / "link").symlink_to(self.home)
        for value in (str(self.home), str(self.root / ".."), str(self.root / "link"),
                      self.root.as_uri() + "/%2e%2e", str(self.root / "missing"),
                      "file://host" + str(self.root)):
            with self.assertRaises((OSError, ValueError)):
                self.open.relative_path(value)

    def test_tray_messages(self):
        code = ("import runpy,sys,pathlib; runpy.run_path(sys.argv[1])['serve']"
                "(pathlib.Path(sys.argv[2]), int(sys.argv[3]), 'qq')")
        proc = subprocess.Popen([sys.executable, "-I", "-c", code, ROOT / "linux/runtime/chat-files.py",
                                 self.home, str(os.getpid())], stdout=subprocess.PIPE)
        try:
            for _ in range(100):
                if Path(self.open.SOCKET).is_socket():
                    break
                time.sleep(.01)
            path = self.root / "x\nstart gui-qq"
            path.touch()
            self.assertTrue(self.open.reveal(str(path)))
            import select
            self.assertTrue(select.select([proc.stdout], [], [], 2)[0])
            self.assertEqual(proc.stdout.readline(), b"qq-reveal " + base64.b64encode(path.name.encode()) + b"\n")
        finally:
            proc.terminate()
            proc.wait(timeout=3)
            proc.stdout.close()
