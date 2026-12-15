"""Generate the Chromium-compatible profile from the installed Podman policy."""
import json
from pathlib import Path
import sys


def chromium_profile(policy):
    # Only adjust the two standalone chroot rules. Chromium needs chroot in
    # its own user namespace. The outer container must still drop ALL caps.
    rules = policy["syscalls"]
    matches = [s for s in rules if "chroot" in s.get("names", [])]
    if (len(matches) != 2 or any(s["names"] != ["chroot"] for s in matches)
            or {s["action"] for s in matches} != {"SCMP_ACT_ALLOW", "SCMP_ACT_ERRNO"}
            or policy.get("defaultAction") != "SCMP_ACT_ERRNO"):
        raise ValueError("Unexpected Podman policy. Review before adapting.")
    override = {"names": ["chroot"], "action": "SCMP_ACT_ALLOW", "args": []}
    return {**policy, "syscalls": [r for r in rules if r not in matches] + [override]}


if __name__ == "__main__":
    print(json.dumps(chromium_profile(json.loads(Path(sys.argv[1]).read_text()))))
