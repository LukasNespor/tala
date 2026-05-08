import sqlite3
from datetime import datetime
from config import DB_PATH


def init_db():
    conn = sqlite3.connect(DB_PATH)
    conn.execute("""
        CREATE TABLE IF NOT EXISTS dictations (
            id                    INTEGER PRIMARY KEY AUTOINCREMENT,
            created_at            TEXT NOT NULL,
            raw_text              TEXT,
            clean_text            TEXT,
            recording_started_at  TEXT,
            recording_ended_at    TEXT,
            transcription_seconds REAL,
            cleanup_seconds       REAL
        )
    """)
    existing = {row[1] for row in conn.execute("PRAGMA table_info(dictations)")}
    for col, typedef in [
        ("recording_started_at",  "TEXT"),
        ("recording_ended_at",    "TEXT"),
        ("transcription_seconds", "REAL"),
        ("cleanup_seconds",       "REAL"),
    ]:
        if col not in existing:
            conn.execute(f"ALTER TABLE dictations ADD COLUMN {col} {typedef}")
    conn.commit()
    conn.close()


def save_dictation(
    raw_text: str,
    clean_text: str,
    recording_started_at: datetime | None = None,
    recording_ended_at: datetime | None = None,
    transcription_seconds: float | None = None,
    cleanup_seconds: float | None = None,
):
    conn = sqlite3.connect(DB_PATH)
    conn.execute(
        """INSERT INTO dictations
               (created_at, raw_text, clean_text,
                recording_started_at, recording_ended_at,
                transcription_seconds, cleanup_seconds)
           VALUES (?, ?, ?, ?, ?, ?, ?)""",
        (
            datetime.now().isoformat(),
            raw_text,
            clean_text,
            recording_started_at.isoformat() if recording_started_at else None,
            recording_ended_at.isoformat() if recording_ended_at else None,
            transcription_seconds,
            cleanup_seconds,
        ),
    )
    conn.commit()
    conn.close()


def get_all() -> list[tuple]:
    conn = sqlite3.connect(DB_PATH)
    rows = conn.execute(
        """SELECT id, created_at, clean_text,
                  recording_started_at, recording_ended_at,
                  transcription_seconds, cleanup_seconds
           FROM dictations ORDER BY created_at DESC"""
    ).fetchall()
    conn.close()
    return rows


def delete_dictation(row_id: int):
    conn = sqlite3.connect(DB_PATH)
    conn.execute("DELETE FROM dictations WHERE id = ?", (row_id,))
    conn.commit()
    conn.close()
