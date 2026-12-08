# plaimport

Extract PowerLanguage source from a local MultiCharts `.pla` file (UTF-16 XML with base64 `NodeText`).

```bash
python3 tools/plaimport/plaimport.py study.pla -o study.el --meta study.meta.json
```

The C# API is [`PlaStudyFile`](../src/PL2CS.Core/PlaStudyFile.cs); CLI: `pl2cs extract-pla`.

Password-protected `.pla` files are not supported yet (`IsProtectedByPassword="1"`).