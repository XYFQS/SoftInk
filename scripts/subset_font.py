"""Subset NotoSerifCJKsc-Medium.otf for SoftInk so bundled UI/editorial headings
stay compact (~2-3 MB instead of 24 MB) with zero visual loss on Simplified Chinese UI.

Retains:
- Full ASCII, Latin-1 Supplement, General Punctuation, Arrows, CJK Symbols & Fullwidth Forms
- All 6,763 GB2312 Simplified Chinese characters (Level 1 + Level 2)
- Every character appearing anywhere in SoftInk source (.xaml/.cs) and data/glossaries/*.csv
- Original font family / style name tables so WPF resolves '#Noto Serif CJK SC' identically
"""
from __future__ import annotations

import glob
import os
import sys
from fontTools.subset import Options, Subsetter, load_font, save_font


def collect_target_unicodes(repo_root: str) -> set[int]:
    cps: set[int] = set()

    # Basic Latin, Latin-1, General Punctuation, Arrows, Box/Math basics, CJK Punctuation, Fullwidth
    ranges = [
        (0x0020, 0x007E),  # ASCII
        (0x00A0, 0x00FF),  # Latin-1 Supplement (·, ×, °, etc.)
        (0x2000, 0x206F),  # General Punctuation (—, –, …, “”, ‘’)
        (0x2190, 0x21FF),  # Arrows (→, ←, ⇄)
        (0x25A0, 0x27BF),  # Geometric shapes & Dingbats (✓, ✗, ★)
        (0x3000, 0x303F),  # CJK Symbols & Punctuation (。、「」《》)
        (0xFF00, 0xFFEF),  # Fullwidth ASCII & Punctuation (（），：；！？)
    ]
    for lo, hi in ranges:
        cps.update(range(lo, hi + 1))

    # All 6,763 GB2312 Simplified Chinese characters (deterministic via Python stdlib!)
    for lead in range(0xB0, 0xF8):
        for trail in range(0xA1, 0xFF):
            try:
                ch = bytes([lead, trail]).decode("gb2312")
                if len(ch) == 1:
                    cps.add(ord(ch))
            except UnicodeDecodeError:
                pass

    # Scan all SoftInk UI files and glossary CSVs so 100% of app & glossary chars are guaranteed present
    patterns = [
        os.path.join(repo_root, "src", "SoftInk", "**", "*.xaml"),
        os.path.join(repo_root, "src", "SoftInk", "**", "*.cs"),
        os.path.join(repo_root, "data", "glossaries", "*.csv"),
    ]
    for pat in patterns:
        for path in glob.glob(pat, recursive=True):
            try:
                with open(path, "r", encoding="utf-8-sig", errors="ignore") as f:
                    for ch in f.read():
                        if ord(ch) >= 0x20:
                            cps.add(ord(ch))
            except OSError:
                pass

    return cps


def subset_font(input_otf: str, output_otf: str, repo_root: str) -> None:
    if not os.path.exists(input_otf):
        raise FileNotFoundError(f"Source font not found: {input_otf}")

    unicodes = collect_target_unicodes(repo_root)
    os.makedirs(os.path.dirname(output_otf), exist_ok=True)

    options = Options()
    options.name_IDs = ["*"]            # Preserve exact WPF FamilyName / FaceName tables
    options.name_legacy = True
    options.name_languages = ["*"]
    options.layout_features = ["kern", "liga", "palt", "halt"]
    options.hinting = True
    options.desubroutinize = False
    options.glyph_names = False

    font = load_font(input_otf, options)
    subsetter = Subsetter(options=options)
    subsetter.populate(unicodes=unicodes)
    subsetter.subset(font)

    tmp_out = output_otf + ".tmp"
    save_font(font, tmp_out, options)
    font.close()

    if os.path.exists(output_otf):
        os.remove(output_otf)
    os.replace(tmp_out, output_otf)

    in_mb = os.path.getsize(input_otf) / (1024 * 1024)
    out_mb = os.path.getsize(output_otf) / (1024 * 1024)
    print(f"Subset complete: {in_mb:.2f} MB -> {out_mb:.2f} MB ({len(unicodes):,} target codepoints)")


if __name__ == "__main__":
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    src_font = sys.argv[1] if len(sys.argv) > 1 else os.path.join(root, "local_assets", "raw", "NotoSerifCJKsc-Medium.otf")
    dst_font = sys.argv[2] if len(sys.argv) > 2 else os.path.join(root, "src", "SoftInk", "Assets", "Fonts", "NotoSerifSC-Medium.otf")
    subset_font(src_font, dst_font, root)
