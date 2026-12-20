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

    def test_baidu_variants(self):
        arm, web, native = self.create("baidu","baidu-web","baidu-native")
        for args, profile, tag in ((arm,"baidu-arm64","baidu-single"),(web,"baidu-web","baidu-web"),(native,"baidu","baidu-hover")):
            self.assertEqual(args[args.index("--pod")+1], "baidu")
            self.assertIn("localhost/wslgui:"+tag,args)
            self.assertIn(f"{self.base}/profiles/{profile}:/home/desktop:rw,nosuid,nodev",args)
            self.assertIn(f"{self.home}{self.down}/百度网盘:/home/desktop/Downloads:rw,nosuid,nodev,noexec",args)
            self.assertIn("--read-only",args)
            self.assertFalse(any("--device" in a or "PulseServer" in a for a in args))

    def test_baidu_limits_and_native_entry(self):
        setup = (ROOT / "linux/setup").read_text()
        self.assertIn("--memory 2g --memory-swap 2g", setup)
        self.assertNotIn("4g", setup)
        self.assertIn("baidu-single", setup)
        entry = (ROOT / "linux/runtime/entry-baidu-arm64").read_text()
        self.assertIn("xwayland-satellite :7 ", entry)
        self.assertNotIn("openbox", entry)
        self.assertNotIn("-geometry", entry)
        build = (ROOT / "linux/build-images").read_text()
        self.assertIn("BRIDGE=sat-baidu -t localhost/wslgui:baidu-arm-native", build)
        self.assertIn("Containerfile.baidu-dialog -t localhost/wslgui:baidu-single", build)
        self.assertEqual(entry.count("/usr/local/bin/baidu-close &"), 1)
        self.assertIn("/usr/local/bin/baidu-close &", entry.split("reopen-first ]; then", 1)[1].split("\nfi", 1)[0])
        self.assertIn("exec /opt/baidunetdisk/baidunetdisk ", entry)
        self.assertIn("--in-process-gpu", entry)
        self.assertIn("--disable-dev-shm-usage", entry)
        self.assertNotIn("box64", entry.lower())
        self.assertNotIn("--no-sandbox", entry)

    def test_baidu_and_browser_dialog_decorations(self):
        compile_script = (ROOT / "display/compile").read_text()
        variant = compile_script[compile_script.index('if [ "$1" = frame ]; then'):compile_script.index("CARGO_PROFILE_DEV_DEBUG")]
        # Apply the same source transformation as the image build, offline.
        source = self.home / "src/server/mod.rs"
        source.parent.mkdir(parents=True)
        fixture = """        let needs_satellite_decorations =
            wl_decoration.is_none() && window.attrs.decorations.is_none_or(|d| d.is_serverside());
        if let Some(parent) = window.attrs.transient_for {
            toplevel.set_parent(Some(&parent_toplevel.toplevel));
        }
        drop(window);
"""
        for app in ("baidu", "frame"):
            with self.subTest(variant=app):
                source.write_text(fixture)
                subprocess.run(["sh", "-ec", variant, "compile", app], cwd=self.home,
                               check=True, capture_output=True)
                patched = source.read_text()
                self.assertIn("window.attrs.transient_for.is_none() &&", patched)
                self.assertIn("!self.world.query::<&SurfaceRole>()", patched)
                self.assertIn("t.decoration.satellite.is_some()", patched)
                self.assertIn("wl_decoration.is_none()", patched)
                self.assertEqual("window.attrs.decorations" in patched, app == "baidu")
                self.assertNotIn("toplevel.set_parent(", patched)
                self.assertIn("drop(window);", patched)

    def test_chat_integration(self):
        build = (ROOT / "linux/build-images").read_text()
        self.assertIn('BRIDGE=sat-chat', build)
        self.assertIn('python3-xlib', (ROOT / "linux/images/Containerfile.chat-files").read_text())
        patch = (ROOT / "display/chat.patch").read_text()
        for marker in ("WM_CHANGE_STATE", "_NET_WM_STATE_MAXIMIZED_HORZ",
                       "let needs_satellite_decorations = false;", "update_surface_viewport",
                       "_APPPODS_LOCAL_PASTE"):
            self.assertIn(marker, patch)
        for app in ("qq", "wechat", "baidu-arm64"):
            entry = (ROOT / ("linux/runtime/entry-" + app)).read_text()
            self.assertLess(entry.index("xdpyinfo"), entry.index("source /usr/local/bin/pod-pinyin"))
        self.assertIn("--disable-dev-shm-usage", (ROOT / "linux/runtime/entry-qq").read_text())
        result = subprocess.run(["bash", ROOT / "linux/bin/wsl-pod-import", "other"], env=self.env)
        self.assertEqual(result.returncode, 64)

    def test_chat_move_uses_wayland_seat(self):
        # Moving just the RDP client window leaves input at its old position.
        tray = (ROOT / "windows/Tray/ChatInput.cs").read_text()
        self.assertNotIn("SetWindowPos(", tray)
        self.assertNotIn("MoveWindow(", tray)
        self.assertNotIn('op="restore"', tray)
        patch = (ROOT / "display/chat.patch").read_text()
        self.assertIn("t.toplevel._move(seat, serial);", patch)
        self.assertIn("ChatPointer { x: surface_x, y: surface_y", patch)
        self.assertIn("pos.x = surface_x;", patch)
        self.assertIn("pos.y = surface_y;", patch)
        self.assertIn("win.attrs.transient_for.is_none()", patch)

    def test_pinyin_profile_and_reopen(self):
        script = ROOT / "linux/images/pod-pinyin"
        command = """
            fcitx5() { echo called >> "$HOME/starts"; }
            dbus-send() { echo "boolean true"; }
            source "$1" qq first
            wait
            test "$GTK_IM_MODULE:$QT_IM_MODULE:$XMODIFIERS" = "fcitx:fcitx:@im=fcitx"
            grep -q DefaultIM=pinyin "$HOME/.config/fcitx5/profile"
            echo preserved > "$HOME/.config/fcitx5/profile"
            source "$1" qq reopen
            wait
            grep -q preserved "$HOME/.config/fcitx5/profile"
        """
        subprocess.run(["bash", "-ec", command, "test", script], env=self.env, check=True)
        self.assertEqual((self.home / "starts").read_text(), "called\n")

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
            if f.parent.name in ("runtime","bin","display","camera","linux","images") and f.suffix == "":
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
