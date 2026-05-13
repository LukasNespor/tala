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
    conn.execute("""
        CREATE TABLE IF NOT EXISTS stats (
            id               INTEGER PRIMARY KEY CHECK (id = 1),
            total_recordings INTEGER NOT NULL DEFAULT 0,
            total_words      INTEGER NOT NULL DEFAULT 0,
            total_seconds    REAL    NOT NULL DEFAULT 0.0
        )
    """)
    conn.commit()
    conn.close()


def save_dictation(
    raw_text: str,
    clean_text: str,
    recording_started_at: datetime | None = None,
    recording_ended_at: datetime | None = None,
    transcription_seconds: float | None = None,
    cleanup_seconds: float | None = None,
) -> tuple[int, str]:
    created_at = datetime.now().isoformat()
    words = len(clean_text.split()) if clean_text and clean_text.strip() else 0
    seconds = (
        (recording_ended_at - recording_started_at).total_seconds()
        if recording_started_at and recording_ended_at
        else 0.0
    )
    conn = sqlite3.connect(DB_PATH)
    cur = conn.execute(
        """INSERT INTO dictations
               (created_at, raw_text, clean_text,
                recording_started_at, recording_ended_at,
                transcription_seconds, cleanup_seconds)
           VALUES (?, ?, ?, ?, ?, ?, ?)""",
        (
            created_at,
            raw_text,
            clean_text,
            recording_started_at.isoformat() if recording_started_at else None,
            recording_ended_at.isoformat() if recording_ended_at else None,
            transcription_seconds,
            cleanup_seconds,
        ),
    )
    row_id = cur.lastrowid
    conn.execute("""
        INSERT INTO stats (id, total_recordings, total_words, total_seconds)
        VALUES (1, ?, ?, ?)
        ON CONFLICT(id) DO UPDATE SET
            total_recordings = total_recordings + excluded.total_recordings,
            total_words      = total_words      + excluded.total_words,
            total_seconds    = total_seconds    + excluded.total_seconds
    """, (1, words, seconds))
    conn.commit()
    conn.close()
    return row_id, created_at


def get_recent(limit: int = 5) -> list[tuple]:
    conn = sqlite3.connect(DB_PATH)
    rows = conn.execute(
        """SELECT id, created_at, clean_text,
                  recording_started_at, recording_ended_at,
                  transcription_seconds, cleanup_seconds
           FROM dictations ORDER BY created_at DESC LIMIT ?""",
        (limit,),
    ).fetchall()
    conn.close()
    return rows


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


def get_stats() -> dict:
    conn = sqlite3.connect(DB_PATH)
    row = conn.execute(
        "SELECT total_recordings, total_words, total_seconds FROM stats WHERE id = 1"
    ).fetchone()
    conn.close()
    if not row:
        return {"count": 0, "words": 0, "seconds": 0.0}
    count, words, seconds = row
    return {"count": count or 0, "words": int(words or 0), "seconds": float(seconds or 0.0)}
