"""Parse HTML Help Workshop .hhc / .hhk sitemap files."""
from __future__ import annotations

import re

_LOCAL_RE = re.compile(
    r'<param\s+name="Local"\s+value="([^"]+)"',
    re.IGNORECASE,
)
_NAME_RE = re.compile(
    r'<param\s+name="Name"\s+value="([^"]+)"',
    re.IGNORECASE,
)


def parse_sitemap(html: str) -> dict[str, str]:
    """Return map of local path -> display name."""
    out: dict[str, str] = {}
    for block in re.split(r"<OBJECT\b", html, flags=re.IGNORECASE):
        lm = _LOCAL_RE.search(block)
        if not lm:
            continue
        local = lm.group(1).replace("\\", "/")
        nm = _NAME_RE.search(block)
        name = nm.group(1) if nm else ""
        if local and name:
            out[local] = name
    return out