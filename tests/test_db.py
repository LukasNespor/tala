from datetime import datetime

import db


def test_init_db_is_idempotent_and_preserves_existing_rows(fresh_db):
    db.save_dictation(raw_text="r", clean_text="kept across init")
    db.init_db()  # happens on every app start
    db.init_db()
    rows = db.get_recent()
    assert len(rows) == 1
    assert rows[0][2] == "kept across init"


def test_empty_db_get_stats_returns_zero_defaults(fresh_db):
    # init_db does not seed a stats row; get_stats must handle that gracefully.
    assert db.get_stats() == {"count": 0, "words": 0, "seconds": 0.0}


def test_save_then_get_recent_round_trips_row(fresh_db):
    started = datetime(2026, 5, 13, 10, 0, 0)
    ended   = datetime(2026, 5, 13, 10, 0, 7)
    row_id, created_at = db.save_dictation(
        raw_text="um hello world",
        clean_text="hello world",
        recording_started_at=started,
        recording_ended_at=ended,
        transcription_seconds=2.5,
        cleanup_seconds=1.1,
    )

    rows = db.get_recent()
    assert len(rows) == 1
    rid, ts, clean_text, rec_start, rec_end, tx_s, cl_s = rows[0]
    assert rid == row_id
    assert ts == created_at
    assert clean_text == "hello world"
    assert rec_start == started.isoformat()
    assert rec_end == ended.isoformat()
    assert tx_s == 2.5
    assert cl_s == 1.1


def test_get_recent_respects_limit_and_returns_newest_first(fresh_db):
    ids = [db.save_dictation(raw_text=f"r{i}", clean_text=f"text {i}")[0] for i in range(5)]
    rows = db.get_recent(limit=3)
    assert [r[0] for r in rows] == list(reversed(ids[-3:]))


def test_save_without_timestamps_stores_nulls_and_zero_seconds(fresh_db):
    db.save_dictation(raw_text="r", clean_text="hello there")
    _id, _ts, _clean, rec_start, rec_end, tx_s, cl_s = db.get_recent()[0]
    assert (rec_start, rec_end, tx_s, cl_s) == (None, None, None, None)
    assert db.get_stats()["seconds"] == 0.0


def test_save_with_blank_clean_text_counts_zero_words(fresh_db):
    db.save_dictation(raw_text="ums and ahs", clean_text="")
    db.save_dictation(raw_text="silence",     clean_text="   ")
    assert db.get_stats()["words"] == 0


def test_stats_accumulate_across_multiple_saves(fresh_db):
    db.save_dictation(
        raw_text="x", clean_text="one two three",
        recording_started_at=datetime(2026, 1, 1, 0, 0, 0),
        recording_ended_at  =datetime(2026, 1, 1, 0, 0, 5),
    )
    db.save_dictation(
        raw_text="y", clean_text="four five",
        recording_started_at=datetime(2026, 1, 1, 0, 1, 0),
        recording_ended_at  =datetime(2026, 1, 1, 0, 1, 10),
    )
    stats = db.get_stats()
    assert stats == {"count": 2, "words": 5, "seconds": 15.0}
