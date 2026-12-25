"""Build an optimized offline SQLite dictionary database from skywind3000/ECDICT.

Features built into local_dict.db:
- Exact / case-insensitive lookup (word_lower)
- Normalized alphanumeric lookup (sw) for hyphen/space variants
- Pre-expanded morphological lemma map (lemma_map) from ECDICT exchange field
- CJK bigram FTS5 index (zh_fts) for <5ms Chinese-to-English reverse lookup
- Precomputed authority/frequency rank_score for clean result ordering
"""
from __future__ import annotations

import csv
import datetime
import os
import re
import sqlite3
import sys
import time

CJK_RUN_RE = re.compile(r"[\u4e00-\u9fff]+")
NON_ALNUM_RE = re.compile(r"[^a-z0-9]+")
BRACKET_TAG_RE = re.compile(r"\[[^\]]+\]")

# High-value dictionary exam/curriculum tags in ECDICT
GOOD_TAGS = {"zk", "gk", "cet4", "cet6", "ky", "toefl", "ielts", "gre"}


def normalize_sw(word: str) -> str:
    return NON_ALNUM_RE.sub("", word.lower())


def parse_int(value: str) -> int:
    value = value.strip()
    if not value:
        return 0
    try:
        return int(value)
    except ValueError:
        return 0


def unescape_text(value: str) -> str:
    if not value:
        return ""
    return value.replace("\\r\\n", "\n").replace("\\n", "\n").replace("\\r", "\n").strip()


def extract_cjk_bigrams(translation: str) -> str:
    """Convert Chinese translation lines into space-separated CJK bigrams for FTS5 phrase lookup.

    - Runs of length 1 emit the single character (enables searching '碳', '水', '雪').
    - Runs of length >= 2 emit overlapping bigrams AND boundary 1-grams only when length == 1,
      so phrase queries like '"反照 照率"' match '反照率' in <1ms without CJK tokenizer plugins.
    """
    if not translation:
        return ""

    # Prefer real dictionary lines over '[网络]' noisy lines when both exist
    lines = [ln.strip() for ln in translation.splitlines() if ln.strip()]
    non_web = [ln for ln in lines if not ln.startswith("[网络]")]
    effective_lines = non_web if non_web else lines

    tokens: list[str] = []
    for ln in effective_lines:
        cleaned = BRACKET_TAG_RE.sub(" ", ln)
        for seg in CJK_RUN_RE.findall(cleaned):
            n = len(seg)
            if n == 1:
                tokens.append(seg)
            else:
                for i in range(n - 1):
                    tokens.append(seg[i : i + 2])
    return " ".join(tokens)


def compute_rank_score(
    word: str,
    phonetic: str,
    translation: str,
    collins: int,
    oxford: int,
    tag: str,
    bnc: int,
    frq: int,
) -> int:
    score = 0
    if oxford > 0:
        score += 5000
    if collins > 0:
        score += collins * 1000
    if tag:
        tag_hits = sum(1 for t in tag.split() if t.lower() in GOOD_TAGS)
        score += min(tag_hits * 700, 3500)
    if bnc > 0:
        score += max(0, 3000 - bnc // 10)
    if frq > 0:
        score += max(0, 3000 - frq // 10)
    if phonetic:
        score += 300
    if translation:
        is_web_only = all(
            ln.strip().startswith("[网络]")
            for ln in translation.splitlines()
            if ln.strip()
        )
        if not is_web_only:
            score += 500
    if word and word[0].isalpha() and " " not in word and len(word) <= 24:
        score += 200
    return score


def build_database(csv_path: str, db_path: str) -> None:
    t0 = time.perf_counter()
    if not os.path.exists(csv_path):
        raise FileNotFoundError(f"ECDICT CSV not found: {csv_path}")

    os.makedirs(os.path.dirname(db_path), exist_ok=True)
    tmp_path = db_path + ".tmp"
    if os.path.exists(tmp_path):
        os.remove(tmp_path)

    conn = sqlite3.connect(tmp_path)
    conn.execute("PRAGMA page_size = 4096;")
    conn.execute("PRAGMA journal_mode = OFF;")
    conn.execute("PRAGMA synchronous = OFF;")
    conn.execute("PRAGMA temp_store = MEMORY;")
    conn.execute("PRAGMA cache_size = -131072;")  # 128 MB cache during build

    conn.executescript(
        """
        CREATE TABLE meta (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );

        CREATE TABLE words (
            id INTEGER PRIMARY KEY,
            word TEXT NOT NULL,
            word_lower TEXT NOT NULL,
            sw TEXT NOT NULL,
            phonetic TEXT NOT NULL,
            pos TEXT NOT NULL,
            translation TEXT NOT NULL,
            definition TEXT NOT NULL,
            collins INTEGER NOT NULL DEFAULT 0,
            oxford INTEGER NOT NULL DEFAULT 0,
            tag TEXT NOT NULL,
            bnc INTEGER NOT NULL DEFAULT 0,
            frq INTEGER NOT NULL DEFAULT 0,
            exchange TEXT NOT NULL,
            rank_score INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE lemma_map (
            form_lower TEXT NOT NULL,
            lemma_lower TEXT NOT NULL,
            relation TEXT NOT NULL,
            PRIMARY KEY (form_lower, lemma_lower)
        ) WITHOUT ROWID;

        CREATE VIRTUAL TABLE zh_fts USING fts5(
            zh_grams,
            content='',
            tokenize='unicode61'
        );
        """
    )

    word_batch: list[tuple] = []
    lemma_batch: list[tuple] = []
    fts_batch: list[tuple] = []

    word_count = 0
    fts_count = 0
    batch_size = 20000

    # Increase CSV field size limit safely
    csv.field_size_limit(min(sys.maxsize, 10_000_000))

    with open(csv_path, "r", encoding="utf-8-sig", newline="") as f:
        reader = csv.DictReader(f)
        for row in reader:
            word = (row.get("word") or "").strip()
            if not word:
                continue

            word_count += 1
            word_id = word_count
            word_lower = word.lower()
            sw = normalize_sw(word)
            phonetic = (row.get("phonetic") or "").strip()
            pos = (row.get("pos") or "").strip()
            translation = unescape_text(row.get("translation") or "")
            definition = unescape_text(row.get("definition") or "")
            collins = parse_int(row.get("collins") or "")
            oxford = parse_int(row.get("oxford") or "")
            tag = (row.get("tag") or "").strip()
            bnc = parse_int(row.get("bnc") or "")
            frq = parse_int(row.get("frq") or "")
            exchange = (row.get("exchange") or "").strip()

            rank_score = compute_rank_score(
                word, phonetic, translation, collins, oxford, tag, bnc, frq
            )

            word_batch.append(
                (
                    word_id,
                    word,
                    word_lower,
                    sw,
                    phonetic,
                    pos,
                    translation,
                    definition,
                    collins,
                    oxford,
                    tag,
                    bnc,
                    frq,
                    exchange,
                    rank_score,
                )
            )

            # Parse morphological exchange relationships
            if exchange:
                for part in exchange.split("/"):
                    if ":" not in part:
                        continue
                    k, v = part.split(":", 1)
                    k = k.strip()
                    v_lower = v.strip().lower()
                    if not v_lower or v_lower == word_lower:
                        continue
                    if k == "0":
                        # Current word is an inflected form of v_lower
                        lemma_batch.append((word_lower, v_lower, "0"))
                    elif k in ("p", "d", "i", "3", "s", "r", "t", "b", "z"):
                        # v_lower is an inflected form of current word_lower
                        lemma_batch.append((v_lower, word_lower, k))

            # Index high-value dictionary entries (~230k core words) into zh_fts for fast,
            # low-noise Chinese -> English reverse lookup while keeping all 770k words for EN -> ZH.
            if translation:
                is_web_only = all(
                    ln.strip().startswith("[网络]")
                    for ln in translation.splitlines()
                    if ln.strip()
                )
                should_index = (
                    collins > 0
                    or oxford > 0
                    or bnc > 0
                    or frq > 0
                    or bool(tag)
                    or (not is_web_only and bool(phonetic) and len(word) <= 32)
                )
                if should_index:
                    grams = extract_cjk_bigrams(translation)
                    if grams:
                        fts_batch.append((word_id, grams))
                        fts_count += 1

            if len(word_batch) >= batch_size:
                conn.executemany(
                    "INSERT INTO words VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)",
                    word_batch,
                )
                word_batch.clear()
            if len(lemma_batch) >= batch_size:
                conn.executemany(
                    "INSERT OR IGNORE INTO lemma_map VALUES (?,?,?)",
                    lemma_batch,
                )
                lemma_batch.clear()
            if len(fts_batch) >= batch_size:
                conn.executemany(
                    "INSERT INTO zh_fts(rowid, zh_grams) VALUES (?,?)",
                    fts_batch,
                )
                fts_batch.clear()

    if word_batch:
        conn.executemany(
            "INSERT INTO words VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)", word_batch
        )
    if lemma_batch:
        conn.executemany(
            "INSERT OR IGNORE INTO lemma_map VALUES (?,?,?)", lemma_batch
        )
    if fts_batch:
        conn.executemany(
            "INSERT INTO zh_fts(rowid, zh_grams) VALUES (?,?)", fts_batch
        )

    print(f"Inserted {word_count:,} words, {fts_count:,} zh_fts entries. Building indexes...")

    conn.executescript(
        """
        CREATE INDEX idx_words_lower ON words(word_lower);
        CREATE INDEX idx_words_sw ON words(sw);
        INSERT INTO zh_fts(zh_fts) VALUES('optimize');
        """
    )

    lemma_count = conn.execute("SELECT COUNT(*) FROM lemma_map").fetchone()[0]
    built_at = datetime.datetime.now(datetime.timezone.utc).isoformat()
    conn.executemany(
        "INSERT INTO meta(key, value) VALUES (?, ?)",
        [
            ("schema_version", "1"),
            ("source", "skywind3000/ECDICT (MIT)"),
            ("built_at", built_at),
            ("word_count", str(word_count)),
            ("lemma_count", str(lemma_count)),
            ("fts_count", str(fts_count)),
        ],
    )

    conn.execute("ANALYZE;")
    conn.commit()
    conn.execute("PRAGMA journal_mode = DELETE;")
    conn.execute("VACUUM;")
    conn.close()

    if os.path.exists(db_path):
        os.remove(db_path)
    os.replace(tmp_path, db_path)

    size_mb = os.path.getsize(db_path) / (1024 * 1024)
    elapsed = time.perf_counter() - t0
    print(
        f"Done in {elapsed:.1f}s -> {db_path} ({size_mb:.2f} MB) | "
        f"words={word_count:,}, lemmas={lemma_count:,}, zh_fts={fts_count:,}"
    )


if __name__ == "__main__":
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    csv_in = sys.argv[1] if len(sys.argv) > 1 else os.path.join(root, "local_assets", "raw", "ecdict.csv")
    db_out = sys.argv[2] if len(sys.argv) > 2 else os.path.join(root, "local_assets", "data", "local_dict.db")
    build_database(csv_in, db_out)
