#!/usr/bin/env python3
"""Extract PowerLanguage source from MultiCharts .pla files."""
from __future__ import annotations

import argparse
import base64
import json
import re
import sys
import xml.etree.ElementTree as ET


def _local(tag: str) -> str:
    return tag.split("}")[-1] if "}" in tag else tag


def _decode_node_text(text: str) -> str:
    raw = "".join(text.split())
    return base64.b64decode(raw).decode("utf-8")


def _classify(study_id: str) -> str:
    if study_id.startswith("f_"):
        return "Function"
    if study_id.startswith("i_"):
        return "Indicator"
    if study_id.startswith("sa_") or study_id.startswith("s_"):
        return "Signal"
    return "Unknown"


def _sanitize_filename(study_id: str) -> str:
    return re.sub(r"[^\w.\-]+", "_", study_id) + ".el"


def iter_studies(pla_path: str):
    tree = ET.parse(pla_path)
    for gn in tree.getroot().iter():
        if _local(gn.tag) != "GraphNode":
            continue
        study_id = None
        node_text = None
        bar_ref = None
        iog = None
        for el in gn:
            lt = _local(el.tag)
            if lt == "data":
                study_id = el.attrib.get("first")
            elif lt == "NodeText" and el.text:
                node_text = el.text
            elif lt == "StudyProperties":
                if "BarRefValue" in el.attrib:
                    bar_ref = int(el.attrib["BarRefValue"])
                if "UpdateOnEveryTick" in el.attrib:
                    iog = el.attrib["UpdateOnEveryTick"] == "1"
        if not study_id or not node_text:
            continue
        yield {
            "id": study_id,
            "kind": _classify(study_id),
            "source": _decode_node_text(node_text),
            "barRefValue": bar_ref,
            "updateOnEveryTick": iog,
        }


def extract_source(pla_path: str) -> str:
    for s in iter_studies(pla_path):
        return s["source"]
    raise SystemExit("No GraphNode studies found")


def extract_meta(pla_path: str) -> dict:
    tree = ET.parse(pla_path)
    root = tree.getroot()
    meta = {
        "signalPrefix": None,
        "barRefValue": None,
        "updateOnEveryTick": None,
        "isPasswordProtected": False,
    }
    for el in root.iter():
        tag = _local(el.tag)
        if tag == "data":
            sid = el.attrib.get("first", "")
            if sid.startswith("s_") or sid.startswith("sa_"):
                meta["signalPrefix"] = sid
        if tag == "StudyProperties":
            if "BarRefValue" in el.attrib:
                meta["barRefValue"] = int(el.attrib["BarRefValue"])
            if "UpdateOnEveryTick" in el.attrib:
                meta["updateOnEveryTick"] = el.attrib["UpdateOnEveryTick"] == "1"
        if tag == "PasswordState":
            meta["isPasswordProtected"] = el.attrib.get("IsProtectedByPassword") == "1"
    return meta


def extract_all(pla_path: str, out_dir: str) -> None:
    studies = list(iter_studies(pla_path))
    if not studies:
        raise SystemExit("No GraphNode studies found")
    import os

    os.makedirs(out_dir, exist_ok=True)
    manifest = []
    for s in sorted(studies, key=lambda x: x["id"].lower()):
        fname = _sanitize_filename(s["id"])
        path = os.path.join(out_dir, fname)
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            f.write(s["source"])
        manifest.append(
            {
                "id": s["id"],
                "kind": s["kind"],
                "file": fname,
                "barRefValue": s["barRefValue"],
                "updateOnEveryTick": s["updateOnEveryTick"],
            }
        )
    with open(os.path.join(out_dir, "manifest.json"), "w", encoding="utf-8") as f:
        json.dump({"studies": manifest}, f, indent=2)
        f.write("\n")
    print(f"Wrote {len(manifest)} studies to {out_dir}", file=sys.stderr)


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(description="Extract PL source from MultiCharts .pla")
    p.add_argument("pla", nargs="?", help="Path to .pla file")
    p.add_argument("-o", "--out", help="Write source (--all: output directory)")
    p.add_argument("--meta", help="Write metadata JSON to this path")
    p.add_argument("--all", action="store_true", help="Extract every GraphNode (+ manifest.json)")
    args = p.parse_args(argv)

    if args.all:
        if not args.pla or not args.out:
            p.error("--all requires <file.pla> and -o <directory>")
        extract_all(args.pla, args.out)
        return 0
    if not args.pla:
        p.print_help()
        return 2

    src = extract_source(args.pla)
    if args.out:
        with open(args.out, "w", encoding="utf-8", newline="\n") as f:
            f.write(src)
        print(f"Wrote {args.out}", file=sys.stderr)
    else:
        sys.stdout.write(src)

    if args.meta:
        with open(args.meta, "w", encoding="utf-8") as f:
            json.dump(extract_meta(args.pla), f, indent=2)
            f.write("\n")
        print(f"Wrote {args.meta}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())