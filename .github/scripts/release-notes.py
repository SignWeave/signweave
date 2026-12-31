#!/usr/bin/env python3
"""Write the notes of a GitHub release from the version's section of CHANGELOG.md.

GitHub refuses notes over 125,000 characters. A section that fits is taken as it is. Of a
longer one, the notes have every entry with less text: first without the nested points, and
if that is still too long, with the first sentence only. They then begin with a link to the
whole section at the tag. Notes that are too long all the same are an error.

Links into the repository are written with the address of the tag, because a relative link
leads nowhere on the page of a release.

Usage:  release-notes.py <output-file> [version]
        Without a version, the one in Directory.Build.props (a dry run).
Exit:   0 written, 1 no section for the version, or no way to fit, 2 usage error.
"""
import os
import re
import sys

REPOSITORY = "https://github.com/SignWeave/signweave"
LIMIT = 125_000    # characters, says GitHub's error; counted in bytes here, which is never less

LINK = re.compile(r"\]\((?!https?:|#|mailto:)([^)\s]+)\)")
SENTENCE_END = re.compile(r"(?<!\be\.g)(?<!\bi\.e)[.!?](?=\s+[^a-z\s])")


def section(changelog, version):
    """The text below the heading of a version, up to the next one; None without the heading."""
    lines = changelog.splitlines()
    heading = f"## [{version}]"
    start = next((i for i, line in enumerate(lines) if line.startswith(heading)), None)
    if start is None:
        return None
    end = next((i for i in range(start + 1, len(lines)) if lines[i].startswith("## [")), len(lines))
    return "\n".join(lines[start + 1:end]).strip()


def without_details(text):
    """Headings, paragraphs and the first paragraph of every entry, without what is indented below it."""
    kept = [line for line in text.splitlines() if not line.startswith((" ", "\t"))]
    text = re.sub(r"\n{3,}", "\n\n", "\n".join(kept)).strip()
    # Entries that stood apart only because of their details are one list again.
    return re.sub(r"(?m)^(- .*)\n\n(?=- )", r"\1\n", text)


def first_sentence(line):
    """A sentence ends outside of code, parentheses and links, before a word that is not in lower case."""
    ends = {match.start() for match in SENTENCE_END.finditer(line)}
    depth, in_code = 0, False
    for i, character in enumerate(line):
        if character == "`":
            in_code = not in_code
        elif in_code:
            continue
        elif character in "([":
            depth += 1
        elif character in ")]":
            depth = max(0, depth - 1)
        elif i in ends and depth == 0:
            return line[:i + 1]
    return line


def headlines(text):
    return "\n".join(first_sentence(line) if line.startswith("- ") else line
                     for line in without_details(text).splitlines())


def notes(changelog, version, limit=LIMIT):
    text = section(changelog, version)
    if not text:
        raise ValueError(f"CHANGELOG.md has no section for {version}, or an empty one.")

    at_tag = f"{REPOSITORY}/blob/v{version}"
    hint = (f"This is a shortened list. The [CHANGELOG at v{version}]({at_tag}/CHANGELOG.md) has every entry in full, "
            "with what to adapt.\n\n")
    shortest = 0
    for candidate in (text, hint + without_details(text), hint + headlines(text)):
        written = LINK.sub(lambda link: f"]({at_tag}/{link.group(1)})", candidate) + "\n"
        shortest = len(written.encode())
        if shortest <= limit:
            return written
    raise ValueError(f"The notes for {version} have {shortest} bytes even with one sentence per entry; "
                     f"GitHub accepts {limit}.")


def version_of(props):
    prefix = re.search(r"<VersionPrefix>([^<]+)</VersionPrefix>", props).group(1)
    suffix = re.search(r"<VersionSuffix>([^<]+)</VersionSuffix>", props)
    return f"{prefix}-{suffix.group(1)}" if suffix else prefix


def read(*path):
    root = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..")
    with open(os.path.join(root, *path), encoding="utf-8") as file:
        return file.read()


def main(argv):
    if len(argv) not in (2, 3):
        print("usage: release-notes.py <output-file> [version]", file=sys.stderr)
        return 2
    version = argv[2] if len(argv) == 3 and argv[2] else version_of(read("Directory.Build.props"))
    try:
        written = notes(read("CHANGELOG.md"), version)
    except ValueError as error:
        print(f"::error::{error}")
        return 1
    with open(argv[1], "w", encoding="utf-8", newline="\n") as file:
        file.write(written)
    print(f"Release notes for {version}: {len(written.encode())} bytes")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
