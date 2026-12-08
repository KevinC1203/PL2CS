"""Parse a single PowerLanguage help topic .htm (metadata only)."""
from __future__ import annotations

import re

_H1_RE = re.compile(r"<H1>([^<]+)</H1>", re.IGNORECASE)
_USAGE_BLOCK_RE = re.compile(
    r"<B>Usage</B>\s*<p>\s*<code>(.*?)</code>",
    re.IGNORECASE | re.DOTALL,
)
_TAG_RE = re.compile(r"<[^>]+>")
_WS_RE = re.compile(r"\s+")

_PARAM_TYPES = re.compile(
    r"\b(NumericSimple|NumericSeries|NumericRef|NumericArrayRef|NumericArray|Numeric|"
    r"TrueFalseSimple|TrueFalseSeries|TrueFalse|StringSimple|StringSeries|String|Int)\b",
    re.IGNORECASE,
)


def parse_topic_htm(html: str) -> dict:
    name = ""
    m = _H1_RE.search(html)
    if m:
        name = _clean(m.group(1))

    syntax = ""
    param_types: list[str] = []
    um = _USAGE_BLOCK_RE.search(html)
    if um:
        raw = um.group(1)
        syntax = _clean(_TAG_RE.sub("", raw))
        param_types = sorted({t for t in _PARAM_TYPES.findall(raw)}, key=str.lower)

    return {"name": name, "syntax": syntax, "param_types": param_types}


def _clean(s: str) -> str:
    s = _TAG_RE.sub("", s)
    s = _WS_RE.sub(" ", s).strip()
    return s