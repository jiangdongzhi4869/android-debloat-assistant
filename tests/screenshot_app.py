# -*- coding: utf-8 -*-
"""用假设备把界面填上数据后截图，用来检查排版。

测试钩子（DEBLOAT_ADB_COMMAND 等）只在 Debug 构建里编译，exe 请用 Debug 产物。

用法：
    python tests/screenshot_app.py <exe 路径> <输出图片路径> [--wifi] [--click X Y ...]

--wifi       启动后自动打开 Wi-Fi 连接窗口
--click X Y  按主窗口内容区的坐标依次点击（不用动真实的鼠标）
"""
import ctypes
import os
import subprocess
import sys
import tempfile
import time
from ctypes import wintypes

from PIL import ImageGrab

MAIN_TITLE = "安卓系统应用精简助手"
WIFI_TITLE = "无线调试（Android 11 及以上）"
user32 = ctypes.windll.user32
user32.SetProcessDpiAwareness = ctypes.windll.shcore.SetProcessDpiAwareness
user32.SetProcessDpiAwareness(2)

args = sys.argv[1:]
exe, output = args[0], args[1]
open_wifi = "--wifi" in args
clicks = []
if "--click" in args:
    rest = args[args.index("--click") + 1 :]
    clicks = [(int(rest[i]), int(rest[i + 1])) for i in range(0, len(rest) - 1, 2)]
# --imgclick X Y：坐标按上一张截图图片里的位置来写，脚本自己换算成窗口内容区坐标
img_clicks = []
if "--imgclick" in args or "--realclick" in args:
    key = "--realclick" if "--realclick" in args else "--imgclick"
    rest = args[args.index(key) + 1 :]
    rest = rest[: next((i for i, v in enumerate(rest) if v.startswith("--")), len(rest))]
    img_clicks = [(int(rest[i]), int(rest[i + 1])) for i in range(0, len(rest) - 1, 2)]
real_mouse = "--realclick" in args


def find(title):
    hwnd = user32.FindWindowW(None, title)
    return hwnd if hwnd else None


def rect(hwnd):
    box = wintypes.RECT()
    user32.GetWindowRect(hwnd, ctypes.byref(box))
    return box.left, box.top, box.right, box.bottom


def click(hwnd, x, y):
    point = (y << 16) | (x & 0xFFFF)
    # WPF 需要先收到“鼠标移到这里”，才会把后面的按下、抬起当成一次点击
    user32.PostMessageW(hwnd, 0x0200, 0, point)  # 鼠标移动
    time.sleep(0.15)
    user32.PostMessageW(hwnd, 0x0201, 1, point)  # 鼠标左键按下
    time.sleep(0.05)
    user32.PostMessageW(hwnd, 0x0202, 0, point)  # 鼠标左键抬起


def click_at_image_position(hwnd, left, top, x, y):
    """按截图图片里的位置点击（图片左上角比窗口外框左上角偏 6 像素）。"""
    point = wintypes.POINT(left - 6 + x, top - 6 + y)
    user32.ScreenToClient(hwnd, ctypes.byref(point))
    click(hwnd, point.x, point.y)


def real_click(hwnd, left, top, x, y):
    """用真实鼠标点击截图图片里的位置。WPF 不认直接投递的点击消息，只能这样做。

    点击前后会保持窗口在最前面，点完把鼠标放回原处。
    """
    import win32api
    import win32con

    saved = win32api.GetCursorPos()
    try:
        user32.SetForegroundWindow(hwnd)
        time.sleep(0.3)
        user32.SetCursorPos(left - 6 + x, top - 6 + y)
        time.sleep(0.2)
        win32api.mouse_event(win32con.MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0)
        time.sleep(0.08)
        win32api.mouse_event(win32con.MOUSEEVENTF_LEFTUP, 0, 0, 0, 0)
        time.sleep(0.5)
    finally:
        user32.SetCursorPos(saved[0], saved[1])


env = dict(os.environ)
env["FAKE_ADB_STATE"] = os.path.join(tempfile.mkdtemp(prefix="debloat_shot_"), "state.json")
here = os.path.dirname(os.path.abspath(__file__))
env["DEBLOAT_ADB_COMMAND"] = sys.executable + "|" + os.path.join(here, "fake_adb.py")
if open_wifi:
    env["DEBLOAT_OPEN_WIFI"] = "1"

process = subprocess.Popen([exe], env=env)
try:
    main = None
    for _ in range(100):
        main = find(MAIN_TITLE)
        if main:
            break
        time.sleep(0.2)
    if not main:
        raise SystemExit("没有找到主窗口")
    user32.ShowWindow(main, 5)          # SW_SHOW
    user32.SetForegroundWindow(main)    # 提到最前，避免截到别的窗口
    time.sleep(4)  # 等设备状态读完

    for x, y in clicks:
        click(main, x, y)
        time.sleep(0.6)

    for x, y in img_clicks:
        left, top = rect(main)[0:2]
        if real_mouse:
            real_click(main, left, top, x, y)
        else:
            click_at_image_position(main, left, top, x, y)
        time.sleep(0.6)

    left, top, right, bottom = rect(main)
    wifi = find(WIFI_TITLE)
    if wifi:
        wl, wt, wr, wb = rect(wifi)
        left, top, right, bottom = min(left, wl), min(top, wt), max(right, wr), max(bottom, wb)
    ImageGrab.grab(bbox=(left - 6, top - 6, right + 6, bottom + 6)).save(output)
    print("main", rect(main), "wifi", rect(wifi) if wifi else None, "->", output)
finally:
    subprocess.run(["taskkill", "/PID", str(process.pid), "/T", "/F"], capture_output=True)
