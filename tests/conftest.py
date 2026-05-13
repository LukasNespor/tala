import pytest

import db


@pytest.fixture
def fresh_db(tmp_path, monkeypatch):
    """Each test gets its own empty SQLite file. The DB module reads its path
    from a module-level constant, so we monkeypatch that for the duration of
    the test and call init_db() so the schema is ready to use.
    """
    db_path = tmp_path / "test.db"
    monkeypatch.setattr(db, "DB_PATH", str(db_path))
    db.init_db()
    return db_path
