import locale
import customtkinter as ctk
import pyperclip

from db import delete_dictation, get_all

ctk.set_appearance_mode("dark")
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


class DictationApp(ctk.CTk):
    def __init__(self):
        super().__init__()
        self.title("Tala")
        self.geometry("640x480")
        self.minsize(400, 300)
        self.status_var = ctk.StringVar(value="Ready. Hold Ctrl+Alt to record.")
        self._build_ui()
        self._refresh()

    def _build_ui(self):
        top = ctk.CTkFrame(self, fg_color="transparent")
        top.pack(fill="x", padx=12, pady=(10, 4))

        ctk.CTkLabel(
            top, textvariable=self.status_var,
            font=ctk.CTkFont(size=13, weight="bold"),
        ).pack(side="left")

        self.scroll = ctk.CTkScrollableFrame(self, label_text="")
        self.scroll.pack(fill="both", expand=True, padx=8, pady=(0, 8))

    def _refresh(self):
        for w in self.scroll.winfo_children():
            w.destroy()
        rows = get_all()
        if not rows:
            ctk.CTkLabel(
                self.scroll,
                text="No dictations yet. Hold Ctrl+Alt and speak.",
                text_color="gray",
            ).pack(pady=20)
            return
        for row_id, created_at, clean_text, started_at, ended_at, transcription_s, cleanup_s in rows:
            self._add_entry(row_id, created_at, clean_text or "", started_at, ended_at, transcription_s, cleanup_s)

    def _add_entry(
        self,
        row_id: int,
        created_at: str,
        clean_text: str,
        recording_started_at: str | None,
        recording_ended_at: str | None,
        transcription_seconds: float | None,
        cleanup_seconds: float | None,
    ):
        frame = ctk.CTkFrame(self.scroll)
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
            command=lambda t=clean_text: self._copy(t),
        ).grid(row=0, column=1, sticky="ew", pady=(0, 3))

        ctk.CTkButton(
            content, text="Delete", width=70, height=20,
            fg_color="transparent", border_width=1,
            text_color=("gray40", "gray60"),
            hover_color=("gray20", "gray30"),
            command=lambda i=row_id, f=frame: self._delete(i, f),
        ).grid(row=1, column=1, sticky="ew")

    def _copy(self, text: str):
        pyperclip.copy(text)
        old = self.status_var.get()
        self.status_var.set("Copied to clipboard.")
        self.after(2000, lambda: self.status_var.set(old))

    def _delete(self, row_id: int, frame: ctk.CTkFrame):
        delete_dictation(row_id)
        frame.destroy()

    def refresh_from_thread(self):
        self.after(0, self._refresh)

    def set_status(self, text: str):
        self.after(0, lambda: self.status_var.set(text))
