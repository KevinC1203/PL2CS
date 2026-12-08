#!/usr/bin/env python3
"""Extract PowerLanguage source from a MultiCharts .pla file."""
from __future__ import annotations

import argparse
import base64
import json
import sys
import xml.etree.ElementTree as ET


def extract_source(pla_path: str) -> str:
    tree = ET.parse(pla_path)
    root = tree.getroot()
    node = None
    for el in root.iter():
        if el.tag.endswith("NodeText") or el.tag == "NodeText":
            node = el
            break
    if node is None or not (node.text or "").strip():
        raise SystemExit("No NodeText element with content")
    raw = "".join(node.text.split())
    return base64.b64decode(raw).decode("utf-8")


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
        tag = el.tag.split("}")[-1] if "}" in el.tag else el.tag
        if tag == "data" and el.attrib.get("first", "").startswith("s_"):
            meta["signalPrefix"] = el.attrib["first"]
        if tag == "StudyProperties":
            if "BarRefValue" in el.attrib:
                meta["barRefValue"] = int(el.attrib["BarRefValue"])
            if "UpdateOnEveryTick" in el.attrib:
                meta["updateOnEveryTick"] = el.attrib["UpdateOnEveryTick"] == "1"
        if tag == "PasswordState":
            meta["isPasswordProtected"] = el.attrib.get("IsProtectedByPassword") == "1"
    return meta


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(description="Extract PL source from MultiCharts .pla")
    p.add_argument("pla", help="Path to .pla file")
    p.add_argument("-o", "--out", help="Write PowerLanguage source to this path")
    p.add_argument("--meta", help="Write metadata JSON to this path")
    args = p.parse_args(argv)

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