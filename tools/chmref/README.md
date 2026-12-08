# chmref — PowerLanguage CHM reference indexer

Reads a **local** MultiCharts `PowerLanguage.chm` (not part of this repository) and writes a
machine-readable index of topic names, categories, and **Usage** syntax lines only — no manual prose.

## Requirements

- Python 3.10+
- `7z` (`p7zip-full` on Debian/Ubuntu) for extraction

## Usage

```bash
# Build full index JSON under an output directory
python3 tools/chmref/chmref.py extract /path/to/PowerLanguage.chm --out /tmp/pl-index

# Write committed snapshot + index into the repo
python3 tools/chmref/chmref.py extract /path/to/PowerLanguage.chm --out /tmp/pl-index --commit-snapshot

# Compare index against PL2CS Lexer + LibraryManifest
python3 tools/chmref/chmref.py compare /tmp/pl-index/powerlanguage-chm-index.json
```

Environment variable `CHM_PATH` can be used in place of the positional CHM path for extract.

CI tests use [`schemas/powerlanguage-chm-snapshot.json`](../../schemas/powerlanguage-chm-snapshot.json)
only; they do not require a CHM file.