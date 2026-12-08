#!/usr/bin/env python3
"""CLI for CHM extract and PL2CS coverage compare."""
from __future__ import annotations

import argparse
import os
import sys

from compare import compare_index, repo_root
from extract import extract_chm, write_snapshot


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(description="PowerLanguage CHM reference tools for PL2CS")
    sub = p.add_subparsers(dest="command", required=True)

    ex = sub.add_parser("extract", help="Extract CHM and write powerlanguage-chm-index.json")
    ex.add_argument("chm", nargs="?", default=os.environ.get("CHM_PATH"), help="Path to PowerLanguage.chm")
    ex.add_argument("--out", required=True, help="Output directory for index JSON")
    ex.add_argument(
        "--commit-snapshot",
        action="store_true",
        help="Also write schemas/powerlanguage-chm-index.json and powerlanguage-chm-snapshot.json",
    )

    cp = sub.add_parser("compare", help="Compare index JSON against PL2CS lexer and manifest")
    cp.add_argument("index", nargs="?", help="Path to powerlanguage-chm-index.json")
    cp.add_argument("--report", help="Write coverage-report.txt to this path")

    args = p.parse_args(argv)

    if args.command == "extract":
        if not args.chm:
            print("error: provide CHM path or set CHM_PATH", file=sys.stderr)
            return 2
        index = extract_chm(args.chm, args.out)
        if args.commit_snapshot:
            root = repo_root()
            snap_dir = os.path.join(root, "schemas")
            os.makedirs(snap_dir, exist_ok=True)
            write_snapshot(index, snap_dir)
            import json
            import shutil

            full_path = os.path.join(snap_dir, "powerlanguage-chm-index.json")
            with open(full_path, "w", encoding="utf-8") as f:
                json.dump(index, f, indent=2, ensure_ascii=False)
                f.write("\n")
            print(f"Wrote {full_path}")
        print(f"Topics: {len(index['topics'])}, keywords: {index['stats']['keywords']}, "
              f"functions: {index['stats']['functions']}")
        return 0

    if args.command == "compare":
        index_path = args.index or os.path.join(repo_root(), "schemas", "powerlanguage-chm-index.json")
        report = compare_index(index_path)
        if args.report:
            with open(args.report, "w", encoding="utf-8") as f:
                f.write(report)
            print(f"Wrote {args.report}")
        else:
            print(report)
        return 0

    return 1


if __name__ == "__main__":
    raise SystemExit(main())