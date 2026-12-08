"""Compare CHM index against PL2CS lexer keywords and library manifest."""
from __future__ import annotations

import json
import re
from pathlib import Path

from extract import _known_gaps, _read_library_manifest_names, _read_pl2cs_lexer_keywords, repo_root

STRATEGY_CATEGORIES = frozenset({
    "Strategy_Orders",
    "Declaration",
    "Comparison_and_Loops",
    "Execution_Control",
    "Miscellaneous_keywords",
})

DIRECTIVE_NAMES = {
    "setstoploss", "setprofittarget", "setexitonclose",
    "setstopposition", "setstopcontract",
    "setbreakeven", "setbreakeven_pt",
    "setdollartrailing", "setpercenttrailing", "setpercenttrailing_pt",
    "setdollartrailing_pt",
}

GAP_NAMES = {g["name"].lower() for g in _known_gaps()}


def compare_index(index_path: str) -> str:
    with open(index_path, encoding="utf-8") as f:
        index = json.load(f)

    lexer = _read_pl2cs_lexer_keywords()
    manifest = _read_library_manifest_names()
    builtins = _read_builtin_sigs()
    builtin_and_manifest = {m.lower() for m in manifest} | builtins

    chm_functions = {
        t["name"]
        for t in index["topics"]
        if t["kind"] == "function"
    }
    chm_keywords = {
        t["name"]
        for t in index["topics"]
        if t["kind"] in ("keyword", "type_word") and t["category"] in STRATEGY_CATEGORIES
    }
    chm_attrs = {
        t["name"] for t in index["topics"] if t["kind"] == "attribute"
    }

    lines: list[str] = []
    lines.append("PL2CS CHM coverage report")
    lines.append("=" * 40)
    lines.append(f"Index topics: {len(index['topics'])}")
    lines.append(f"PL2CS lexer keywords: {len(lexer)}")
    lines.append(f"Library manifest functions: {len(manifest)}")
    lines.append("")

    # 1. CHM functions missing from manifest (case-insensitive)
    manifest_lower = {m.lower(): m for m in manifest}
    func_missing: list[str] = []
    for fn in sorted(chm_functions, key=str.lower):
        low = fn.lower()
        if low not in builtin_and_manifest:
            func_missing.append(fn)
    lines.append(f"1. CHM function topics not in LibraryManifest ({len(func_missing)})")
    for fn in func_missing[:80]:
        lines.append(f"   - {fn}")
    if len(func_missing) > 80:
        lines.append(f"   ... and {len(func_missing) - 80} more")
    lines.append("")

    # 2. Manifest not in CHM (informational)
    chm_fn_lower = {f.lower() for f in chm_functions}
    manifest_not_chm = sorted(
        (m for m in manifest if m.lower() not in chm_fn_lower),
        key=str.lower,
    )
    lines.append(f"2. LibraryManifest names without CHM function topic ({len(manifest_not_chm)})")
    for fn in manifest_not_chm[:40]:
        lines.append(f"   - {fn}")
    if len(manifest_not_chm) > 40:
        lines.append(f"   ... and {len(manifest_not_chm) - 40} more")
    lines.append("")

    # 3. Strategy keywords not in lexer (excluding known gaps/directives/type words)
    type_words = {
        t["name"].lower()
        for t in index["topics"]
        if t["kind"] == "type_word"
    }
    kw_missing: list[str] = []
    for kw in sorted(chm_keywords, key=str.lower):
        low = kw.lower()
        if low in lexer or low in DIRECTIVE_NAMES or low in GAP_NAMES or low in type_words:
            continue
        # Price series words are identifiers in PL2CS
        if low in {"open", "high", "low", "close", "volume", "date", "time"}:
            continue
        kw_missing.append(kw)

    lines.append(f"3. CHM strategy keywords not in Lexer ({len(kw_missing)})")
    for kw in kw_missing[:60]:
        lines.append(f"   - {kw}")
    if len(kw_missing) > 60:
        lines.append(f"   ... and {len(kw_missing) - 60} more")
    lines.append("")

    lines.append(f"4. CHM attribute topics (parsed as [...] skip in parser): {len(chm_attrs)}")
    lines.append("")

    # Builtins hand-ported vs CHM
    in_builtins = sorted(manifest_lower[k] for k in builtins if k in manifest_lower)
    lines.append(f"5. Hand-ported builtin names (Builtins.Sigs): {len(builtins)}")
    lines.append("")

    return "\n".join(lines)


def _read_builtin_sigs() -> set[str]:
    path = Path(repo_root()) / "src" / "PL2CS.Core" / "Builtins.cs"
    text = path.read_text(encoding="utf-8")
    return {m.lower() for m in re.findall(r'BuiltinSig\("([^"]+)"', text)}