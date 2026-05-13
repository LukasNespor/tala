import json
import locale
import os
import sys
import tkinter as tk
import tkinter.font as tkfont

import customtkinter as ctk
import pyperclip

from config import SETTINGS_PATH
from db import delete_dictation, get_all, get_recent, get_stats
from platform_utils import configure_overlay_window, get_overlay_bg, get_work_area, is_mouse_button_held


def _load_settings() -> dict:
    try:
        with open(SETTINGS_PATH, "r", encoding="utf-8") as f:
            return json.load(f)
    except (FileNotFoundError, json.JSONDecodeError):
        return {}


def _save_settings(data: dict):
    try:
        with open(SETTINGS_PATH, "w", encoding="utf-8") as f:
            json.dump(data, f, indent=2)
    except OSError:
        pass

ctk.set_default_color_theme("blue")

locale.setlocale(locale.LC_TIME, "")


def _fmt_stats(
    recording_started_at: str | None,
    recording_ended_at: str | None,
    transcription_seconds: float | None,
    cleanup_seconds: float | None,
    word_count: int = 0,
) -> str:
    from datetime import datetime
    parts = []
    if recording_started_at and recording_ended_at:
        rec_s = (datetime.fromisoformat(recording_ended_at) - datetime.fromisoformat(recording_started_at)).total_seconds()
        parts.append(f"rec {rec_s:.1f}s")
    if transcription_seconds is not None:
        parts.append(f"transcription {transcription_seconds:.1f}s")
    if cleanup_seconds is not None:
        parts.append(f"cleanup {cleanup_seconds:.1f}s")
    if word_count:
        parts.append(f"{word_count} words")
    return "  ·  ".join(parts)


def _fmt_duration(seconds: float) -> str:
    total = int(seconds)
    if total < 60:
        return f"{total}s"
    m, s = divmod(total, 60)
    if m < 60:
        return f"{m}m {s}s"
    h, m = divmod(m, 60)
    return f"{h}h {m}m"


def _make_tray_image():
    from PIL import Image, ImageDraw
    size = 64
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle([0, 0, size - 1, size - 1], radius=12, fill=(45, 45, 45, 255))
    pad, thick = 14, 9
    mid = (size - thick) // 2
    d.rectangle([pad, pad, size - pad, pad + thick], fill=(220, 220, 220))
    d.rectangle([mid, pad, mid + thick, size - pad], fill=(220, 220, 220))
    return img


class StatusOverlay:
    _BG           = "#1c1c1c"
    _IDLE_ALPHA   = 0.2
    _ACTIVE_ALPHA = 0.92
    _PAD_X = 14
    _PAD_Y = 8
    _DOT_R = 5
    _MARGIN = 12

    def __init__(self, master: ctk.CTk):
        self._after_id = None
        self._drag_ox = 0
        self._drag_oy = 0

        saved = _load_settings().get("pill_position")
        if saved and isinstance(saved, list) and len(saved) == 2:
            self._pinned_x, self._pinned_y = int(saved[0]), int(saved[1])
        else:
            self._pinned_x = None
            self._pinned_y = None

        _bg = get_overlay_bg()
        self._win = tk.Toplevel(master)
        self._win.overrideredirect(True)
        self._win.wm_attributes("-topmost", True)
        configure_overlay_window(self._win)
        self._win.configure(bg=_bg)
        self._win.wm_attributes("-alpha", self._IDLE_ALPHA)

        self._canvas = tk.Canvas(self._win, bg=_bg,
                                 highlightthickness=0, cursor="fleur")
        self._canvas.pack()
        self._canvas.bind("<Button-1>", self._drag_start)
        self._canvas.bind("<B1-Motion>", self._drag_move)

        self._font = tkfont.Font(size=12)
        self._get_work_area()
        self._render("", "#888888")

    def _get_work_area(self):
        left, _top, right, bottom = get_work_area()
        self._wx0 = left
        self._wy1 = bottom
        self._ww  = right - left

    def _drag_start(self, event):
        self._drag_ox = event.x_root - self._win.winfo_x()
        self._drag_oy = event.y_root - self._win.winfo_y()

    def _drag_move(self, event):
        self._pinned_x = event.x_root - self._drag_ox
        self._pinned_y = event.y_root - self._drag_oy
        self._win.geometry(f"+{self._pinned_x}+{self._pinned_y}")
        settings = _load_settings()
        settings["pill_position"] = [self._pinned_x, self._pinned_y]
        _save_settings(settings)

    def _draw_pill(self, w: int, h: int, color: str):
        c = self._canvas
        c.create_rectangle(h // 2, 0, w - h // 2, h, fill=color, outline="")
        c.create_arc(0,     0, h, h, start=90,  extent=180, fill=color, outline="")
        c.create_arc(w - h, 0, w, h, start=270, extent=180, fill=color, outline="")

    def _render(self, label: str, dot_color: str):
        c = self._canvas
        c.delete("all")

        lh = self._font.metrics("linespace")
        lw = self._font.measure(label) if label else 0
        dot_d = self._DOT_R * 2
        gap = 8 if label else 0

        w = self._PAD_X + dot_d + gap + lw + self._PAD_X
        h = max(dot_d, lh) + self._PAD_Y * 2
        h += h % 2
        c.configure(width=w, height=h)

        self._draw_pill(w, h, self._BG)

        cy = h // 2
        dx = self._PAD_X + self._DOT_R
        c.create_oval(dx - self._DOT_R, cy - self._DOT_R,
                      dx + self._DOT_R, cy + self._DOT_R,
                      fill=dot_color, outline="")

        if label:
            c.create_text(self._PAD_X + dot_d + gap, cy,
                          text=label, anchor="w", font=self._font, fill="white")

        if self._pinned_x is not None:
            x, y = self._pinned_x, self._pinned_y
        else:
            x = self._wx0 + (self._ww - w) // 2
            y = self._wy1 - h - self._MARGIN
        self._win.geometry(f"{w}x{h}+{x}+{y}")

    def set_state(self, text: str):
        if self._after_id is not None:
            self._win.after_cancel(self._after_id)
            self._after_id = None

        t = text.lower()
        if "recording" in t:
            color, alpha, label = "#E74C3C", self._ACTIVE_ALPHA, "Recording"
        elif "transcribing" in t:
            color, alpha, label = "#F39C12", self._ACTIVE_ALPHA, "Transcribing"
        elif "processing" in t or "cleaning" in t:
            color, alpha, label = "#F39C12", self._ACTIVE_ALPHA, "Processing"
        elif "done" in t:
            color, alpha, label = "#2ECC71", self._ACTIVE_ALPHA, "Done"
            self._after_id = self._win.after(2000, lambda: self.set_state("idle"))
        elif "error" in t:
            color, alpha, label = "#E74C3C", self._ACTIVE_ALPHA, "Error"
        else:
            color, alpha, label = "#888888", self._IDLE_ALPHA, ""

        self._win.wm_attributes("-alpha", alpha)
        self._render(label, color)


class DictationApp(ctk.CTk):
    def __init__(self):
        super().__init__()
        self.withdraw()
        self.title("Tala")
        self.minsize(400, 300)

        settings = _load_settings()
        ctk.set_appearance_mode(settings.get("theme", "dark"))

        self._geo_dirty = False
        self._geo_after_id = None
        self._geo_ready = False

        saved_geo = settings.get("window_geometry")
        if saved_geo and isinstance(saved_geo, str):
            self.after(100, lambda: self._restore_geometry(saved_geo))
        else:
            self.geometry("640x480")

        self.after(700, self._mark_geo_ready)
        self.bind("<Configure>", self._on_configure)

        self._build_ui()
        self._refresh()
        self._overlay = StatusOverlay(self)
        self._setup_tray()

    def _restore_geometry(self, geo: str):
        try:
            self.wm_geometry(geo)
        except Exception:
            self.geometry("640x480")

    def _mark_geo_ready(self):
        self._geo_ready = True

    def _on_configure(self, event):
        if not self._geo_ready or event.widget is not self:
            return
        self._geo_dirty = True
        if self._geo_after_id is None:
            self._geo_after_id = self.after(50, self._poll_for_save)

    def _poll_for_save(self):
        self._geo_after_id = None
        if is_mouse_button_held():
            self._geo_after_id = self.after(50, self._poll_for_save)
            return
        if self._geo_dirty:
            self._geo_dirty = False
            self._save_geometry()

    def _save_geometry(self):
        geo = self.wm_geometry()
        settings = _load_settings()
        settings["window_geometry"] = geo
        _save_settings(settings)

    def _build_ui(self):
        self._tabs = ctk.CTkTabview(self)
        self._tabs.pack(fill="both", expand=True, padx=8, pady=8)
        self._tabs.add("Home")
        self._tabs.add("History")
        self._tabs.add("Settings")

        self._build_home_tab()
        self._build_history_tab()
        self._build_settings_tab()

    def _build_home_tab(self):
        tab = self._tabs.tab("Home")

        cards = ctk.CTkFrame(tab)
        cards.pack(padx=20, pady=(24, 12))
        cards.columnconfigure((0, 1), weight=1, uniform="stat")

        for title, col in [("Words dictated", 0), ("Words per minute", 1)]:
            ctk.CTkLabel(
                cards, text=title,
                text_color="gray", font=ctk.CTkFont(size=12),
            ).grid(row=0, column=col, padx=30, pady=(16, 4))

        self._stat_words = ctk.CTkLabel(cards, text="0", font=ctk.CTkFont(size=32, weight="bold"))
        self._stat_words.grid(row=1, column=0, padx=30, pady=(0, 16))

        self._stat_wpm = ctk.CTkLabel(cards, text="0", font=ctk.CTkFont(size=32, weight="bold"))
        self._stat_wpm.grid(row=1, column=1, padx=30, pady=(0, 16))

        self._home_recent = ctk.CTkScrollableFrame(tab, label_text="")
        self._home_recent.pack(fill="both", expand=True, padx=8, pady=(0, 8))

    def _build_history_tab(self):
        tab = self._tabs.tab("History")
        self.scroll = ctk.CTkScrollableFrame(tab, label_text="")
        self.scroll.pack(fill="both", expand=True)
        self._empty_label: ctk.CTkLabel | None = None
        self._entry_frames: list[ctk.CTkFrame] = []

    def _build_settings_tab(self):
        tab = self._tabs.tab("Settings")

        ctk.CTkLabel(
            tab, text="Settings",
            font=ctk.CTkFont(size=18, weight="bold"),
        ).pack(pady=(24, 16))

        appearance_card = ctk.CTkFrame(tab)
        appearance_card.pack(padx=20, pady=(0, 10), fill="x")

        ctk.CTkLabel(
            appearance_card, text="Theme",
            font=ctk.CTkFont(size=13),
        ).pack(anchor="w", padx=16, pady=(14, 6))

        saved_theme = _load_settings().get("theme", "dark")
        self._theme_btn = ctk.CTkSegmentedButton(
            appearance_card,
            values=["Light", "Dark"],
            command=self._on_theme_change,
        )
        self._theme_btn.set(saved_theme.capitalize())
        self._theme_btn.pack(anchor="w", padx=16, pady=(0, 14))

        shortcut_card = ctk.CTkFrame(tab)
        shortcut_card.pack(padx=20, pady=(0, 10), fill="x")

        ctk.CTkLabel(
            shortcut_card, text="Keyboard shortcut",
            font=ctk.CTkFont(size=13),
        ).pack(anchor="w", padx=16, pady=(14, 4))

        ctk.CTkLabel(
            shortcut_card,
            text="Hold  Ctrl + Alt  and speak. Release to stop and transcribe.",
            text_color="gray",
        ).pack(anchor="w", padx=16, pady=(0, 14))

        reset_card = ctk.CTkFrame(tab)
        reset_card.pack(padx=20, pady=(0, 10), fill="x")

        ctk.CTkLabel(
            reset_card,
            text="Reset configuration to defaults. Removes saved window position, size, and pill position.",
            text_color="gray", wraplength=400,
        ).pack(anchor="w", padx=16, pady=(14, 8))

        ctk.CTkButton(
            reset_card, text="Reset Settings",
            fg_color="transparent", border_width=1,
            text_color=("gray40", "gray60"),
            hover_color=("gray20", "gray30"),
            command=self._reset_settings,
        ).pack(anchor="w", padx=16, pady=(0, 14))

    def _on_theme_change(self, value: str):
        mode = value.lower()
        ctk.set_appearance_mode(mode)
        settings = _load_settings()
        settings["theme"] = mode
        _save_settings(settings)

    def _reset_settings(self):
        try:
            os.remove(SETTINGS_PATH)
        except FileNotFoundError:
            pass
        self._theme_btn.set("Dark")
        self._on_theme_change("Dark")

    def _refresh_home(self):
        stats = get_stats()
        self._stat_words.configure(text=f"{stats['words']:,}")
        wpm = round(stats["words"] / (stats["seconds"] / 60)) if stats["seconds"] > 0 else 0
        self._stat_wpm.configure(text=f"{wpm:,}")

        for w in self._home_recent.winfo_children():
            w.destroy()
        rows = get_recent(5)
        if not rows:
            ctk.CTkLabel(
                self._home_recent,
                text="No dictations yet. Hold Ctrl+Alt and speak.",
                text_color="gray",
            ).pack(pady=10)
        else:
            for row_id, created_at, clean_text, started_at, ended_at, ts, cs in rows:
                self._add_entry(
                    row_id, created_at, clean_text or "",
                    started_at, ended_at, ts, cs,
                    container=self._home_recent,
                )

    def _refresh(self):
        for w in self.scroll.winfo_children():
            w.destroy()
        self._empty_label = None
        self._entry_frames.clear()
        rows = get_all()
        if not rows:
            self._empty_label = ctk.CTkLabel(
                self.scroll,
                text="No dictations yet. Hold Ctrl+Alt and speak.",
                text_color="gray",
            )
            self._empty_label.pack(pady=20)
        else:
            for row_id, created_at, clean_text, started_at, ended_at, transcription_s, cleanup_s in rows:
                self._add_entry(row_id, created_at, clean_text or "", started_at, ended_at, transcription_s, cleanup_s)
        self._refresh_home()

    def _add_entry(
        self,
        row_id: int,
        created_at: str,
        clean_text: str,
        recording_started_at: str | None,
        recording_ended_at: str | None,
        transcription_seconds: float | None,
        cleanup_seconds: float | None,
        prepend: bool = False,
        container=None,
    ):
        target = self.scroll if container is None else container
        frame = ctk.CTkFrame(target)
        if container is None:
            if prepend and self._entry_frames:
                frame.pack(fill="x", pady=2, padx=2, before=self._entry_frames[0])
                self._entry_frames.insert(0, frame)
            else:
                frame.pack(fill="x", pady=2, padx=2)
                self._entry_frames.append(frame)
        else:
            frame.pack(fill="x", pady=2, padx=2)

        from datetime import datetime
        date_str = datetime.fromisoformat(created_at).strftime("%x %X")
        word_count = len(clean_text.split()) if clean_text.strip() else 0
        stats = _fmt_stats(recording_started_at, recording_ended_at, transcription_seconds, cleanup_seconds, word_count)
        header = f"{date_str}   {stats}" if stats else date_str
        ctk.CTkLabel(
            frame, text=header,
            font=ctk.CTkFont(size=10), text_color="gray",
        ).pack(anchor="w", padx=8, pady=(6, 2))

        content = ctk.CTkFrame(frame, fg_color="transparent")
        content.pack(fill="x", padx=8, pady=(0, 6))
        content.columnconfigure(0, weight=1)

        box = ctk.CTkTextbox(content, height=44, wrap="word")
        box.grid(row=0, column=0, rowspan=2, sticky="nsew", padx=(0, 6))
        box.insert("1.0", clean_text)
        box.configure(state="disabled")

        ctk.CTkButton(
            content, text="Copy", width=70, height=20,
            command=lambda t=clean_text: pyperclip.copy(t),
        ).grid(row=0, column=1, sticky="ew", pady=(0, 3))

        ctk.CTkButton(
            content, text="Delete", width=70, height=20,
            fg_color="transparent", border_width=1,
            text_color=("gray40", "gray60"),
            hover_color=("gray20", "gray30"),
            command=lambda i=row_id, f=frame, c=container: self._delete(i, f, c),
        ).grid(row=1, column=1, sticky="ew")

    def _delete(self, row_id: int, frame: ctk.CTkFrame, container=None):
        delete_dictation(row_id)
        if container is None:
            if frame in self._entry_frames:
                self._entry_frames.remove(frame)
            frame.destroy()
            if not self._entry_frames and self._empty_label is None:
                self._empty_label = ctk.CTkLabel(
                    self.scroll,
                    text="No dictations yet. Hold Ctrl+Alt and speak.",
                    text_color="gray",
                )
                self._empty_label.pack(pady=20)
            self._refresh_home()
        else:
            self._refresh()

    def add_entry_from_thread(
        self,
        row_id: int,
        created_at: str,
        clean_text: str,
        recording_started_at: str | None,
        recording_ended_at: str | None,
        transcription_seconds: float | None,
        cleanup_seconds: float | None,
    ):
        def _prepend():
            if self._empty_label is not None:
                self._empty_label.destroy()
                self._empty_label = None
            self._add_entry(
                row_id, created_at, clean_text,
                recording_started_at, recording_ended_at,
                transcription_seconds, cleanup_seconds,
                prepend=True,
            )
            self._refresh_home()
        self.after(0, _prepend)

    def _setup_tray(self):
        try:
            import pystray
        except ImportError:
            return

        self.bind("<<TrayShow>>", lambda e: self._restore_from_tray())
        self.bind("<<TrayQuit>>", lambda e: self._quit())
        self.protocol("WM_DELETE_WINDOW", self.withdraw)

        menu = pystray.Menu(
            pystray.MenuItem("Show Tala", lambda icon, item: self.event_generate("<<TrayShow>>", when="tail"), default=True),
            pystray.MenuItem("Quit", lambda icon, item: self.event_generate("<<TrayQuit>>", when="tail")),
        )
        self._tray = pystray.Icon("Tala", _make_tray_image(), "Tala", menu)
        self._tray.run_detached()
        self._watch_minimize()

    def _watch_minimize(self):
        try:
            if self._is_minimized():
                self.withdraw()
            self.after(150, self._watch_minimize)
        except Exception:
            pass

    def _is_minimized(self) -> bool:
        if sys.platform == "win32":
            import ctypes
            # winfo_id() is an inner canvas HWND; walk up to the real top-level window
            root_hwnd = ctypes.windll.user32.GetAncestor(self.winfo_id(), 2)  # GA_ROOT
            return bool(ctypes.windll.user32.IsIconic(root_hwnd))
        return self.wm_state() == "iconic"

    def _restore_from_tray(self):
        self.deiconify()
        self.lift()
        self.focus_force()

    def _quit(self):
        try:
            self._tray.stop()
        except Exception:
            pass
        self.destroy()

    def set_status(self, text: str):
        self.after(0, lambda: self._overlay.set_state(text))
