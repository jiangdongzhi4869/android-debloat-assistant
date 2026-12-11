# -*- coding: utf-8 -*-
"""用来测试的假 adb：模拟一台 USB 设备和一台 Wi-Fi 设备，状态保存在 FAKE_ADB_STATE 指向的 JSON 文件里。"""
import json
import os
import re
import sys

PROPS = {
    "ro.product.brand": "Xiaomi",
    "ro.product.model": "M2012K11AC",
    "ro.build.version.release": "12",
    "ro.build.version.incremental": "TKQCN1204.1",
}
USB_SERIAL = "FAKE123"
WIFI_IP = "192.168.1.8"
WIFI_SERIAL = "192.168.1.8:37121"
PAIR_CODE = "123456"


def load():
    path = os.environ["FAKE_ADB_STATE"]
    if os.path.exists(path):
        with open(path, encoding="utf-8") as fh:
            data = json.load(fh)
    else:
        data = {
            "installed": ["com.miui.analytics", "com.xiaomi.joyose", "com.android.browser", "com.xiaomi.market", "com.miui.hybrid"],
            "known": [
                "com.miui.analytics",
                "com.xiaomi.joyose",
                "com.android.browser",
                "com.xiaomi.market",
                "com.android.email",
                "com.miui.hybrid",
            ],
            "disabled": ["com.xiaomi.joyose"],
            "blocked": ["com.miui.hybrid"],
        }
    for key in ("installed", "known", "disabled", "paired", "connected", "blocked", "pushed", "removed"):
        data[key] = set(data.get(key, []))
    return data


def save(state):
    plain = {key: sorted(value) if isinstance(value, set) else value for key, value in state.items()}
    with open(os.environ["FAKE_ADB_STATE"], "w", encoding="utf-8") as fh:
        json.dump(plain, fh)


def main():
    state = load()
    argv = sys.argv[1:]
    serial = None
    if argv and argv[0] == "-s":
        serial = argv[1]
        argv = argv[2:]
    state["last_serial"] = serial
    cmd = argv[0]
    if cmd in ("devices", "pair", "connect", "disconnect", "kill-server", "start-server"):
        if serial is not None:
            print("unexpected -s for %s" % cmd)
            save(state)
            sys.exit(2)
        if cmd == "devices":
            print("List of devices attached")
            print("%s\tdevice" % USB_SERIAL)
            for item in sorted(state["connected"]):
                print("%s\tdevice" % item)
        elif cmd == "pair":
            host, code = argv[1], argv[2]
            if code == PAIR_CODE and host.rsplit(":", 1)[0] == WIFI_IP:
                state["paired"].add(WIFI_IP)
                print("Successfully paired to %s [guid=adb-123456-7890]" % host)
            else:
                print("Failed: Wrong password or connection was dropped")
                save(state)
                sys.exit(1)
        elif cmd == "connect":
            host = argv[1]
            if host.rsplit(":", 1)[0] in state["paired"]:
                state["connected"].add(host)
                print("connected to %s" % host)
            else:
                print("cannot connect to %s: 由于目标计算机积极拒绝，无法连接。 (10061)" % host)
        elif cmd == "disconnect":
            host = argv[1]
            if host in state["connected"]:
                state["connected"].discard(host)
                print("disconnected %s" % host)
            else:
                print("disconnected nothing")
        save(state)
        return
    if cmd == "pull":
        remote, local = argv[1], argv[2]
        os.makedirs(os.path.dirname(local) or ".", exist_ok=True)
        with open(local, "wb") as fh:
            fh.write(b"fake apk")
        print("1 file pulled. 0 files skipped.")
        save(state)
        return
    if cmd == "push":
        local, remote = argv[1], argv[2]
        if not os.path.exists(local) or os.path.getsize(local) == 0:
            print("error: cannot stat '%s'" % local)
            save(state)
            sys.exit(1)
        state["pushed"].add(remote)
        print("1 file pushed. 0 files skipped.")
        save(state)
        return
    if cmd != "shell":
        print("unknown command: %s" % cmd)
        save(state)
        sys.exit(1)
    if serial not in (USB_SERIAL, WIFI_SERIAL) and serial not in state["connected"]:
        print("error: device '%s' not found" % serial)
        save(state)
        sys.exit(1)
    args = argv[1:]
    if args[0] == "getprop":
        print(PROPS.get(args[1], ""))
        return
    joined = " ".join(args)
    if joined.startswith("CLASSPATH="):
        match = re.search(r"PackageUninstaller (\S+) (\d+) (\d+)", joined)
        if match:
            name, user, version = match.group(1), match.group(2), match.group(3)
            if name in state["blocked"] and name in state["installed"]:
                state["installed"].remove(name)
                state["disabled"].discard(name)
                print("DELETE_REQUESTED %s user=%s versionCode=%s flags=4" % (name, user, version))
            else:
                print("DELETE_FAILED package not installed")
        else:
            print("USAGE: PackageUninstaller <package> <userId> <versionCode>")
        save(state)
        return
    if args[0] == "rm":
        for item in args[1:]:
            if item.startswith("/data/local/tmp/"):
                state["pushed"].discard(item)
                state["removed"].add(item)
        save(state)
        return
    if args[:2] == ["dumpsys", "package"]:
        name = args[2]
        print("Packages:")
        print("  Package [%s] (136a105):" % name)
        print("    versionCode=13220001 minSdk=28 targetSdk=35")
        print("Hidden system packages:")
        print("  Package [%s] (f1190d3):" % name)
        print("    versionCode=13070353 minSdk=28 targetSdk=35")
        return
    pkg = args[-1]
    if args[:2] == ["pm", "path"]:
        if pkg in state["known"]:
            print("package:/data/app/fake/%s/base.apk" % pkg)
        return
    if args[:2] == ["pm", "list"]:
        want_known = "-u" in args
        want_disabled = "-d" in args
        pool = state["known"] if want_known else state["installed"]
        for name in sorted(pool):
            if want_disabled and name not in state["disabled"]:
                continue
            print("package:%s" % name)
        return
    out = "Failure [not installed for 0]"
    if args[:2] == ["pm", "uninstall"]:
        if pkg in state["blocked"] and pkg in state["installed"]:
            out = ("Exception occurred while executing 'uninstall':\n"
                   "java.lang.SecurityException: only root can delete system app for a particular user")
        elif pkg in state["installed"]:
            state["installed"].remove(pkg)
            state["disabled"].discard(pkg)
            out = "Success"
    elif args[0] == "cmd" and "uninstall-system-updates" in args:
        out = "Success" if pkg in state["installed"] else "Failure [not installed for 0]"
    elif args[:2] == ["pm", "disable-user"]:
        if pkg in state["installed"]:
            state["disabled"].add(pkg)
            out = "Success"
    elif args[:2] == ["pm", "enable"]:
        if pkg in state["installed"]:
            state["disabled"].discard(pkg)
            out = "Success"
    elif (args[0] == "cmd" and "install-existing" in args) or args[:2] == ["pm", "install-existing"]:
        if pkg in state["known"]:
            state["installed"].add(pkg)
            out = "Success"
    elif args[:2] in (["pm", "hide"], ["pm", "clear"], ["pm", "suspend"]):
        out = "Success" if pkg in state["installed"] else "Failure [not installed for 0]"
    else:
        out = "Error: unknown command"
    save(state)
    print(out)


if __name__ == "__main__":
    main()
