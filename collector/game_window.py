"""Physical screen coordinates for the foreground game's client area."""

import ctypes
from ctypes import wintypes
from pathlib import PureWindowsPath


user32 = ctypes.WinDLL("user32", use_last_error=True)
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)


def bind(dll, name, result, *args):
    function = getattr(dll, name)
    function.restype = result
    function.argtypes = args
    return function


foreground = bind(user32, "GetForegroundWindow", wintypes.HWND)
client_rect = bind(user32, "GetClientRect", wintypes.BOOL, wintypes.HWND, ctypes.POINTER(wintypes.RECT))
screen_point = bind(user32, "ClientToScreen", wintypes.BOOL, wintypes.HWND, ctypes.POINTER(wintypes.POINT))
window_process = bind(user32, "GetWindowThreadProcessId", wintypes.DWORD, wintypes.HWND, ctypes.POINTER(wintypes.DWORD))
window_text = bind(user32, "GetWindowTextW", ctypes.c_int, wintypes.HWND, wintypes.LPWSTR, ctypes.c_int)
open_process = bind(kernel32, "OpenProcess", wintypes.HANDLE, wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
process_image = bind(kernel32, "QueryFullProcessImageNameW", wintypes.BOOL, wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD))
close_handle = bind(kernel32, "CloseHandle", wintypes.BOOL, wintypes.HANDLE)
set_cursor = bind(user32, "SetCursorPos", wintypes.BOOL, ctypes.c_int, ctypes.c_int)


def enable_dpi_awareness():
    # Match MSS physical pixels even when the game is on a mixed-DPI monitor.
    if not user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4)):
        user32.SetProcessDPIAware()


# Mirrors GameProcessDetector in the C# updater: regional clients may use different executable names.
HELPER_TOKENS = (
    "launcher", "gamelauncher", "updater", "installer", "uninstall", "modmanager",
    "optimizer", "toolbox", "crashhandler", "crashreport", "anticheat", "aceguard",
    "sguard", "acetray", "guard", "repair", "patcher", "trainer", "injector",
    "overlay", "editor", "service", "helper", "browser", "wiki",
)
NON_GAME_TOKENS = (
    "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "iexplore", "webkit",
    "wechat", "weixin", "wecom", "qq", "tim", "discord", "telegram", "steam", "explorer",
    "gachadesktop", "dotnet", "powershell", "pwsh", "code", "notepad", "vlc", "mpv",
    "potplayer", "bilibili", "weibo",
)
GAME_TITLE_TOKENS = ("azurpromilia", "蓝色星原", "藍色星原", "アズールプロミリア", "아주르프로밀리아", "프로밀리아")


def compact(value):
    return "".join(ch for ch in (value or "") if ch.isalnum()).lower()


def _excluded(name):
    return any(token in name for token in HELPER_TOKENS + NON_GAME_TOKENS)


def is_game_executable(path):
    """Match game clients and executable names across all regional distributions."""
    pure = PureWindowsPath(path or "")
    name = compact(pure.stem)
    if _excluded(name):
        return False
    if "azurpromilia" in name or "promilia" in name or name.startswith("azupro"):
        return True
    for part in pure.parts[:-1]:
        directory = compact(part)
        if "azurpromilia" in directory or "promilia" in directory:
            return True
        if directory.startswith("azupro") and len(directory) > len("azupro"):
            return True
    return False


def is_game_title(title, path):
    """Fallback for unknown executable names using localized game window titles."""
    name = compact(PureWindowsPath(path or "").stem)
    if _excluded(name):
        return False
    text = compact(title)
    if not text or "抽卡数据管理工具" in text or "抽卡分析" in text:
        return False
    return any(token in text for token in GAME_TITLE_TOKENS)


def is_game_window(hwnd):
    pid = wintypes.DWORD()
    if not hwnd or not window_process(hwnd, ctypes.byref(pid)):
        return False
    process = open_process(0x1000, False, pid.value)  # PROCESS_QUERY_LIMITED_INFORMATION
    if not process:
        return False
    try:
        length = wintypes.DWORD(32768)
        path = ctypes.create_unicode_buffer(length.value)
        if not process_image(process, 0, path, ctypes.byref(length)):
            return False
        title = ctypes.create_unicode_buffer(512)
        window_text(hwnd, title, len(title))
        return is_game_executable(path.value) or is_game_title(title.value, path.value)
    finally:
        close_handle(process)


def bounds(hwnd):
    rect, origin = wintypes.RECT(), wintypes.POINT()
    if not client_rect(hwnd, ctypes.byref(rect)) or not screen_point(hwnd, ctypes.byref(origin)):
        raise RuntimeError("无法读取游戏窗口的客户区")
    width, height = rect.right, rect.bottom
    if width <= 0 or height <= 0:
        raise RuntimeError("请恢复游戏窗口后重新采集")
    return origin.x, origin.y, width, height


def to_pixels(frame, percent_x, percent_y, *, edge=False):
    left, top, width, height = frame
    inset = 0 if edge else 1
    return (left + min(width - inset, round(width * percent_x / 100)),
            top + min(height - inset, round(height * percent_y / 100)))
