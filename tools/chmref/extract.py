"""Extract PowerLanguage.chm and parse topics into a JSON index."""
from __future__ import annotations

import hashlib
import json
import os
import re
import shutil
import subprocess
import tempfile
from pathlib import Path

from parse_hhc import parse_sitemap
from parse_htm import parse_topic_htm

# Folder names under files/03_words/
KIND_BY_CATEGORY: dict[str, str] = {
    "Skip_Words": "skip",
    "Declaration": "type_word",
    "Comparison_and_Loops": "keyword",
    "Strategy_Orders": "keyword",
    "Execution_Control": "keyword",
    "Miscellaneous_keywords": "keyword",
    "Strategy_Events": "keyword",
    "Strategy_Position": "keyword",
    "Portfolio_Strategy_Position": "keyword",
    "Portfolio_Strategy_Performance": "keyword",
    "Portfolio_Money_Management": "keyword",
    "Attributes": "attribute",
}

DRAWING_SUFFIXES = ("_Drawing",)
DRAWING_PREFIXES = ("Arrow_", "Trendline_", "Rectangle_", "Text_", "TPO_", "DOM")

TYPE_WORDS = {
    "numeric", "numericsimple", "numericseries", "numericref", "numericarray", "numericarrayref",
    "truefalse", "truefalsesimple", "truefalseseries", "truefalsearray", "truefalsearrayref",
    "truefalseref",
    "string", "stringsimple", "stringseries", "stringref", "stringarray", "stringarrayref",
    "input", "inputs", "variable", "variables", "vars", "var", "arrays", "array",
    "intrabarpersist", "int",
}


def repo_root() -> str:
    return str(Path(__file__).resolve().parents[2])


def classify_kind(category: str, name: str) -> str:
    if category in KIND_BY_CATEGORY:
        base = KIND_BY_CATEGORY[category]
        if category == "Declaration" and name.lower() in TYPE_WORDS:
            return "type_word"
        if category == "Declaration":
            return "keyword"
        return base
    if category.endswith(DRAWING_SUFFIXES) or any(category.startswith(p) for p in DRAWING_PREFIXES):
        return "drawing"
    if category in ("Colors", "Currency_Codes", "ExpertCommentary", "Multimedia", "DLL_Calling"):
        return "skip"
    return "function"


def extract_chm(chm_path: str, out_dir: str) -> dict:
    chm_path = os.path.abspath(chm_path)
    if not os.path.isfile(chm_path):
        raise FileNotFoundError(chm_path)

    os.makedirs(out_dir, exist_ok=True)
    tmp = tempfile.mkdtemp(prefix="chmref-")
    try:
        _run_7z(chm_path, tmp)
        index = _build_index(tmp)
        out_path = os.path.join(out_dir, "powerlanguage-chm-index.json")
        with open(out_path, "w", encoding="utf-8") as f:
            json.dump(index, f, indent=2, ensure_ascii=False)
            f.write("\n")
        return index
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def _run_7z(chm_path: str, out_dir: str) -> None:
    seven = shutil.which("7z") or shutil.which("7za")
    if not seven:
        raise RuntimeError("7z not found; install p7zip-full")
    r = subprocess.run([seven, "x", "-y", f"-o{out_dir}", chm_path], capture_output=True, text=True)
    if r.returncode != 0:
        raise RuntimeError(f"7z failed: {r.stderr or r.stdout}")


def _build_index(root: str) -> dict:
    root_path = Path(root)
    hhc = root_path / "PowerLanguage.hhc"
    hhk = root_path / "PowerLanguage.hhk"
    topics_from_toc = {}
    if hhc.is_file():
        topics_from_toc = parse_sitemap(hhc.read_text(encoding="utf-8", errors="ignore"))
    if hhk.is_file():
        topics_from_hhk = parse_sitemap(hhk.read_text(encoding="utf-8", errors="ignore"))
        topics_from_toc.update(topics_from_hhk)

    words_root = root_path / "files" / "03_words"
    topics: list[dict] = []
    seen_paths: set[str] = set()

    for htm in sorted(words_root.rglob("*.htm")):
        rel = htm.relative_to(root_path).as_posix()
        if rel in seen_paths:
            continue
        seen_paths.add(rel)
        category = htm.parent.name
        parsed = parse_topic_htm(htm.read_text(encoding="utf-8", errors="ignore"))
        name = parsed["name"] or htm.stem
        kind = classify_kind(category, name)
        toc_name = topics_from_toc.get(rel)
        if toc_name and not parsed["name"]:
            name = toc_name

        entry = {
            "name": name,
            "kind": kind,
            "category": category,
            "syntax": parsed["syntax"],
            "paramTypes": parsed["param_types"],
            "chmPath": rel,
        }
        topics.append(entry)

    stats = _stats(topics)
    return {
        "schemaVersion": 1,
        "source": "PowerLanguage.chm",
        "topics": topics,
        "stats": stats,
    }


def _stats(topics: list[dict]) -> dict:
    counts: dict[str, int] = {}
    for t in topics:
        counts[t["kind"]] = counts.get(t["kind"], 0) + 1
    kw = [t["name"] for t in topics if t["kind"] in ("keyword", "type_word", "attribute")]
    fn = [t["name"] for t in topics if t["kind"] == "function"]
    blob = "\n".join(sorted({n.lower() for n in kw + fn}))
    return {
        "topics": len(topics),
        "keywords": counts.get("keyword", 0) + counts.get("type_word", 0) + counts.get("attribute", 0),
        "functions": counts.get("function", 0),
        "drawing": counts.get("drawing", 0),
        "skip": counts.get("skip", 0),
        "nameSetSha256": hashlib.sha256(blob.encode()).hexdigest(),
    }


def write_snapshot(index: dict, schemas_dir: str) -> None:
    """Write a small snapshot for CI (counts + keyword/function name lists)."""
    lexer_keywords = _read_pl2cs_lexer_keywords()
    strategy_cats = {
        "Strategy_Orders", "Declaration", "Comparison_and_Loops",
    }
    chm_strategy_keywords = sorted({
        t["name"]
        for t in index["topics"]
        if t["category"] in strategy_cats and t["kind"] in ("keyword", "type_word")
    }, key=str.lower)

    chm_functions = sorted({
        t["name"] for t in index["topics"] if t["kind"] == "function"
    }, key=str.lower)

    manifest = _read_library_manifest_names()

    snap = {
        "schemaVersion": 1,
        "stats": index["stats"],
        "pl2csLexerKeywordCount": len(lexer_keywords),
        "chmStrategyKeywordCount": len(chm_strategy_keywords),
        "chmFunctionCount": len(chm_functions),
        "libraryManifestCount": len(manifest),
        "chmStrategyKeywords": chm_strategy_keywords,
        "knownGaps": _known_gaps(),
    }
    path = os.path.join(schemas_dir, "powerlanguage-chm-snapshot.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(snap, f, indent=2, ensure_ascii=False)
        f.write("\n")


def _known_gaps() -> list[dict]:
    """CHM strategy/loop keywords not modeled as lexer tokens (handled as idents or unimplemented)."""
    return [
        {"name": "While", "note": "not in PL2CS parser yet"},
        {"name": "Break", "note": "not in PL2CS parser yet"},
        {"name": "switch", "note": "not in PL2CS parser yet"},
        {"name": "case", "note": "not in PL2CS parser yet"},
        {"name": "SetProfitTarget", "note": "identifier directive in CSharpGenerator.EmitDirective"},
        {"name": "SetStopLoss", "note": "identifier directive in CSharpGenerator.EmitDirective"},
        {"name": "SetExitOnClose", "note": "identifier directive in CSharpGenerator.EmitDirective"},
        {"name": "SetProfitTarget_pt", "note": "MultiCharts overload; use SetProfitTarget in PL2CS"},
        {"name": "SetStopLoss_pt", "note": "MultiCharts overload; use SetStopLoss in PL2CS"},
        {"name": "SetTrailingStop_pt", "note": "not implemented in PL2CS v1"},
        {"name": "SetStopShare", "note": "SetStopMode shares vs contracts in PL2CS"},
        {"name": "#Return", "note": "user-function return keyword in library .txt, not strategy lexer"},
        {"name": "ReCalculate", "note": "engine intrinsic, not strategy syntax"},
        {"name": "RecalcPersist", "note": "engine intrinsic"},
        {"name": "VerifyLicense", "note": "host environment"},
        {"name": "CommandLine", "note": "host environment"},
        {"name": "SetFPCompareAccuracy", "note": "floating-point mode; PL2CS uses IEEE double"},
    ]


def _read_pl2cs_lexer_keywords() -> set[str]:
    lexer_path = Path(repo_root()) / "src" / "PL2CS.Core" / "Lexer.cs"
    text = lexer_path.read_text(encoding="utf-8")
    return set(re.findall(r'\["([^"]+)"\]\s*=\s*TokKind\.', text))


def _read_library_manifest_names() -> set[str]:
    path = Path(repo_root()) / "src" / "PL2CS.Core" / "LibraryManifest.g.cs"
    text = path.read_text(encoding="utf-8")
    return set(re.findall(r'new\("([^"]+)"', text))