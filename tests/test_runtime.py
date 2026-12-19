"""Exercise the real creation scripts without a container engine or a live desktop."""
import ast
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
APPS = {"qq": "QQ", "wechat": "微信", "baidu": "百度网盘", "quark": "夸克网盘", "123pan": "123云盘"}


class RuntimeTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.home = Path(temp.name)
        self.base = self.home / ".local/share/wsl-pods"
        shutil.copytree(ROOT / "linux/runtime", self.base)
        self.env = dict(os.environ, HOME=temp.name, PATH=temp.name + ":/usr/bin:/bin")
        self.down = "/mnt/c/Users/Test User/Downloads/WSL"
        (self.base / "download-root").write_text(self.down + "\n")
        tool = self.home / "podman"
        tool.write_text('#!/usr/bin/python3\nimport json,sys\nprint(json.dumps(sys.argv[1:]))\n')
        tool.chmod(0o700)

    def create(self, *apps):
        # Bash's -d and -w are builtins. Use real disposable dirs for these two
        # checks and substitute only the drive prefix in the test fixture.
        root = self.home / "mnt/c/Users/Test User/Downloads/WSL"
        for leaf in APPS.values():
            (root / leaf).mkdir(parents=True, exist_ok=True)
        path = self.base / "download-path"
        path.write_text(path.read_text().replace("== /mnt/?/", f"== {self.home}/mnt/?/"))
        (self.base / "download-root").write_text(str(root))
        result = subprocess.run(["bash", self.base / "create", *apps], env=self.env,
                                text=True, capture_output=True)
        self.assertEqual(result.returncode, 0, result.stderr)
        return [json.loads(line) for line in result.stdout.splitlines()]

    def test_mounts(self):
        calls = self.create(*APPS)
        self.assertEqual(len(calls), 5)
        for (app, leaf), args in zip(APPS.items(), calls):
            self.assertEqual(args[args.index("--name")+1], "gui-" + app)
            self.assertEqual(args[args.index("--pod")+1], "tencent" if app in ("qq","wechat") else ("baidu" if app == "baidu" else "netdisk"))
            for flag in ("--read-only", "--cap-drop=ALL", "--security-opt=no-new-privileges", "--network=pasta"):
                self.assertIn(flag, args)
            self.assertFalse(any("PulseServer" in a or "--device" in a or "--privileged" in a for a in args))
            mounts = [a for a in args if "/mnt/c/" in a]
            self.assertEqual(mounts, [f"{self.home}{self.down}/{leaf}:/home/desktop/Downloads:rw,nosuid,nodev,noexec"])

    def test_opt_in(self):
        (self.base / "enable-audio").touch()
        for app, args in zip(APPS, self.create(*APPS)):
            self.assertEqual(any("PulseServer" in arg for arg in args), app in ("qq", "wechat"))
        (self.base / "enable-camera").touch()
        for args in self.create("baidu", "quark", "123pan"):
            self.assertFalse(any("--device" in s for s in args))

    def test_rejects_unknown_app_and_invalid_path(self):
        for app, code in [("unknown",64),("qq",72)]:
            (self.base / "download-root").write_text("/mnt/c")
            p = subprocess.run(["bash", self.base/"create", app], env=self.env, capture_output=True)
            self.assertEqual(p.returncode, code)
            self.assertFalse(p.stdout)

    def test_symlink_rejected(self):
        self.create("qq")
        leaf = self.home / "mnt/c/Users/Test User/Downloads/WSL/QQ"
        leaf.rename(leaf.with_name("different"))
        leaf.symlink_to(leaf.with_name("different"), target_is_directory=True)
        result = subprocess.run(["bash", self.base/"create", "qq"], env=self.env, capture_output=True)
        self.assertEqual(result.returncode, 72)
        self.assertFalse(result.stdout)

    def test_syntax(self):
        for f in ROOT.rglob("*"):
            if not f.is_file() or any(p in f.parts for p in (".git","obj","artifacts","packages")):
                continue
            if f.suffix == ".py":
                ast.parse(f.read_text())
            if f.parent.name in ("runtime","bin","display","camera","linux") and f.suffix == "":
                with f.open("rb") as stream:
                    if stream.read(2) == b"#!":
                        subprocess.run(["bash","-n",f],check=True)

    def test_versions(self):
        version = ElementTree.parse(ROOT / "windows/Directory.Build.props").findtext(".//Version")
        self.assertIn(version, (ROOT / "README.md").read_text().splitlines()[2])
        def rows(name):
            return [json.loads(line) for line in (ROOT / "Docs" / name).read_text().splitlines() if line.strip()]
        interfaces = rows("Interfaces/INTERFACE_INDEX.jsonl")
        features = rows("Indexes/FEATURE_INDEX.jsonl")
        self.assertTrue(interfaces and features)
        valid = {item["id"] for item in interfaces}
        for item in interfaces:
            self.assertTrue((ROOT / item["location"]).exists())
        for feature in features:
            self.assertFalse(set(feature["interface_ids"]) - valid)
        self.assertEqual(rows("Maintenance/CHANGELOG.jsonl")[-1]["version"], version)
