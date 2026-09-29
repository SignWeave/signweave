#!/usr/bin/env python3
"""Scan release artifacts for denylisted strings before they are published.

The denylist is maintainer-held and never committed. It is read from the
PRIVACY_DENYLIST environment variable: one entry per line, blank lines and lines
starting with '#' ignored. An entry is a case-insensitive literal, or a Python
regular expression when prefixed with 'regex:'. Literals are matched as UTF-8 and
as UTF-16LE, so strings inside .NET assemblies and PDBs are found as well.

Only file names and entry numbers are printed, never the matched text, so the
denylist does not leak into CI logs.

Third-party assemblies (.dll/.pdb/.exe whose file name does not start with
"SignWeave") are skipped: they are copied unchanged from their own packages and
scanning them only produces random-byte matches.

Usage:  privacy-scan.py <path>...   (files, directories or .nupkg archives)
Exit:   0 clean, 1 matches found, 2 usage error or missing denylist.
"""
import os
import re
import sys
import zipfile

OWN_PREFIX = "signweave"
BINARY_EXTENSIONS = (".dll", ".pdb", ".exe")


def load_denylist():
    raw = os.environ.get("PRIVACY_DENYLIST", "")
    entries = []
    for line in raw.splitlines():
        line = line.strip()
        if line and not line.startswith("#"):
            entries.append(line)
    return entries


def compile_matchers(entries):
    matchers = []
    for number, entry in enumerate(entries, start=1):
        if entry.startswith("regex:"):
            pattern = re.compile(entry[len("regex:"):], re.IGNORECASE)
            matchers.append((number, lambda data, p=pattern: _regex_hit(p, data)))
        else:
            variants = [re.compile(re.escape(entry.encode(enc)), re.IGNORECASE)
                        for enc in ("utf-8", "utf-16-le")]
            matchers.append((number, lambda data, vs=variants: any(v.search(data) for v in vs)))
    return matchers


def _regex_hit(pattern, data):
    # latin-1 maps bytes 1:1 to characters (ASCII/UTF-8 text); UTF-16LE is tried
    # at both byte alignments.
    texts = (data.decode("latin-1"),
             data.decode("utf-16-le", errors="ignore"),
             data[1:].decode("utf-16-le", errors="ignore"))
    return any(pattern.search(t) for t in texts)


def is_third_party_binary(name):
    base = os.path.basename(name).lower()
    return base.endswith(BINARY_EXTENSIONS) and not base.startswith(OWN_PREFIX)


def iter_blobs(path):
    """Yield (label, bytes) for every file under path, expanding .nupkg/.zip archives."""
    if os.path.isdir(path):
        for root, _, files in os.walk(path):
            for name in sorted(files):
                yield from iter_blobs(os.path.join(root, name))
        return
    if path.lower().endswith((".nupkg", ".zip")):
        with zipfile.ZipFile(path) as archive:
            for member in archive.namelist():
                if not member.endswith("/"):
                    yield f"{path}!{member}", archive.read(member)
        return
    with open(path, "rb") as handle:
        yield path, handle.read()


def main(argv):
    if len(argv) < 2:
        print(__doc__.strip().splitlines()[0], file=sys.stderr)
        print("usage: privacy-scan.py <path>...", file=sys.stderr)
        return 2

    entries = load_denylist()
    if not entries:
        print("error: PRIVACY_DENYLIST is empty or not set; refusing to report a clean scan.", file=sys.stderr)
        return 2
    matchers = compile_matchers(entries)

    scanned = skipped = 0
    hits = []
    for path in argv[1:]:
        if not os.path.exists(path):
            print(f"error: path not found: {path}", file=sys.stderr)
            return 2
        for label, data in iter_blobs(path):
            if is_third_party_binary(label):
                skipped += 1
                continue
            scanned += 1
            hits.extend((label, number) for number, matches in matchers if matches(data))

    if scanned == 0:
        print("error: no files were scanned.", file=sys.stderr)
        return 2

    for label, number in hits:
        print(f"HIT  {label}: denylist entry #{number}")
    print(f"privacy scan: {scanned} files scanned, {skipped} third-party binaries skipped, "
          f"{len(entries)} denylist entries, {len(hits)} hits")
    return 1 if hits else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
