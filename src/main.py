import os
import threading
from datetime import datetime

import pyperclip
from pynput import keyboard

from config import DB_PATH
from db import init_db, save_dictation
from platform_utils import (
    hotkey_physically_held,
    get_foreground_window,
    get_own_window_handle,
    paste_to_window,
)
from recorder import Recorder
from transcribe import cleanup, transcribe
from ui import DictationApp


recorder = Recorder()
is_recording = False
pressed_keys: set = set()
app: DictationApp | None = None
_stop_lock = threading.Lock()
_tala_handle: int = 0
_target_window: int = 0

_CTRL_KEYS = {keyboard.Key.ctrl_l, keyboard.Key.ctrl_r}
_ALT_KEYS  = {keyboard.Key.alt_l, keyboard.Key.alt_r}

_current_gen = 0
_recording_started_at: datetime | None = None
_recording_ended_at:   datetime | None = None


def _hotkey_active() -> bool:
    return bool(pressed_keys & _CTRL_KEYS) and bool(pressed_keys & _ALT_KEYS)


def _poll_hotkey():
    if not is_recording:
        return
    if not hotkey_physically_held():
        _stop_and_process()
    else:
        app.after(30, _poll_hotkey)


def _start_recording():
    global is_recording, _current_gen, _recording_started_at, _target_window
    if is_recording:
        return
    _current_gen += 1
    _recording_started_at = datetime.now()
    is_recording = True
    handle = get_foreground_window()
    _target_window = handle if handle and handle != _tala_handle else 0
    app.set_status("Recording...  (release Ctrl+Alt to stop)")
    recorder.start()
    app.after(30, _poll_hotkey)


def _stop_and_process():
    global is_recording, _recording_ended_at
    with _stop_lock:
        if not is_recording:
            return
        is_recording = False
    _recording_ended_at = datetime.now()
    app.set_status("Processing...")
    audio_path = recorder.stop()
    if not audio_path:
        app.set_status("No audio captured. Ready.")
        return
    threading.Thread(
        target=_process_audio,
        args=(audio_path, _current_gen, _recording_started_at, _recording_ended_at),
        daemon=True,
    ).start()


def _process_audio(
    audio_path: str,
    gen: int,
    started_at: datetime,
    ended_at: datetime,
):
    try:
        app.set_status("Transcribing...")
        t0 = datetime.now()
        raw = transcribe(audio_path)
        transcription_seconds = (datetime.now() - t0).total_seconds()

        if gen != _current_gen:
            return

        if not raw.strip():
            app.set_status("Nothing detected. Ready.")
            return

        app.set_status("Cleaning up...")
        t1 = datetime.now()
        clean = cleanup(raw)
        cleanup_seconds = (datetime.now() - t1).total_seconds()

        if gen != _current_gen:
            return

        row_id, created_at = save_dictation(
            raw, clean, started_at, ended_at,
            transcription_seconds, cleanup_seconds,
        )
        pyperclip.copy(clean)
        if _target_window:
            paste_to_window(_target_window)

        app.set_status("Done. Text copied to clipboard.")
        app.add_entry_from_thread(
            row_id, created_at, clean,
            started_at.isoformat() if started_at else None,
            ended_at.isoformat() if ended_at else None,
            transcription_seconds,
            cleanup_seconds,
        )
    except Exception as exc:
        if gen == _current_gen:
            app.set_status(f"Error: {exc}")
    finally:
        try:
            os.remove(audio_path)
        except OSError:
            pass


def on_press(key):
    pressed_keys.add(key)
    if _hotkey_active():
        _start_recording()


def on_release(key):
    pressed_keys.discard(key)
    if is_recording and key in (_CTRL_KEYS | _ALT_KEYS):
        _stop_and_process()


def _prewarm_audio():
    try:
        recorder.start()
        recorder.stop()
    except Exception:
        pass


def main():
    global app, _tala_handle

    init_db()

    app = DictationApp()
    _tala_handle = get_own_window_handle(app)

    threading.Thread(target=_prewarm_audio, daemon=True).start()

    listener = keyboard.Listener(on_press=on_press, on_release=on_release)
    listener.start()

    app.mainloop()
    listener.stop()


if __name__ == "__main__":
    main()
