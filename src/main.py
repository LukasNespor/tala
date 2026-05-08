import os
import threading
from datetime import datetime

import pyperclip
from pynput import keyboard

from config import DB_PATH
from db import init_db, save_dictation
from recorder import Recorder
from transcribe import cleanup, transcribe
from ui import DictationApp

recorder = Recorder()
is_recording = False
pressed_keys: set = set()
app: DictationApp | None = None

_CTRL_KEYS = {keyboard.Key.ctrl_l, keyboard.Key.ctrl_r}
_ALT_KEYS  = {keyboard.Key.alt_l, keyboard.Key.alt_r}

_current_gen = 0          # incremented on each new recording; cancels stale processing
_recording_started_at: datetime | None = None
_recording_ended_at:   datetime | None = None


def _hotkey_active() -> bool:
    return bool(pressed_keys & _CTRL_KEYS) and bool(pressed_keys & _ALT_KEYS)


def _start_recording():
    global is_recording, _current_gen, _recording_started_at
    if is_recording:
        return
    _current_gen += 1
    _recording_started_at = datetime.now()
    is_recording = True
    app.set_status("Recording...  (release Ctrl+Alt to stop)")
    recorder.start()


def _stop_and_process():
    global is_recording, _recording_ended_at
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

        save_dictation(raw, clean, started_at, ended_at, transcription_seconds, cleanup_seconds)
        pyperclip.copy(clean)

        app.set_status("Done. Text copied to clipboard.")
        app.refresh_from_thread()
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
    if is_recording and not _hotkey_active():
        _stop_and_process()


def main():
    global app

    init_db()

    app = DictationApp()

    listener = keyboard.Listener(on_press=on_press, on_release=on_release)
    listener.start()

    app.mainloop()
    listener.stop()


if __name__ == "__main__":
    main()
