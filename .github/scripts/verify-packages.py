#!/usr/bin/env python3
"""Verify that a release has the packages it should have, all of one version.

The directory holds exactly the packages of PACKAGES: a version on nuget.org cannot be
deleted, so a project that became packable by accident must not get there.

For every .nupkg in the given directory:
- the nuspec <version> must equal the expected version, when one is given (the tag);
- every SignWeave assembly inside must carry that same version in its
  AssemblyInformationalVersion ("<version>+<commit sha>").

This catches packages whose assemblies come from a different build than the
package itself, e.g. build output overwritten by a test that packed the project
with another version.

Usage:  verify-packages.py <directory> [expected-version]
Exit:   0 consistent, 1 mismatch found, 2 usage error or no packages.
"""
import glob
import os
import re
import sys
import zipfile

PACKAGES = {"SignWeave.Attributes", "SignWeave.Build", "SignWeave.Cli", "SignWeave.Templates"}

# A custom attribute blob (ECMA-335 II.23.3) is the prolog 0x0001, then a SerString:
# one length byte (for strings under 128 bytes) and the UTF-8 text.
INFORMATIONAL_VERSION = re.compile(rb"\x01\x00.(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?)\+[0-9a-f]{7,40}", re.DOTALL)
NUSPEC_VERSION = re.compile(r"<version>([^<]+)</version>")
NUSPEC_ID = re.compile(r"<id>([^<]+)</id>")


def main(argv):
    if len(argv) not in (2, 3):
        print("usage: verify-packages.py <directory> [expected-version]", file=sys.stderr)
        return 2
    directory = argv[1]
    expected = argv[2] if len(argv) == 3 and argv[2] else None

    packages = sorted(glob.glob(os.path.join(directory, "*.nupkg")))
    if not packages:
        print(f"error: no .nupkg files in {directory}", file=sys.stderr)
        return 2

    problems = []
    ids = set()
    for path in packages:
        name = os.path.basename(path)
        with zipfile.ZipFile(path) as package:
            nuspec = next(n for n in package.namelist() if n.endswith(".nuspec") and "/" not in n)
            text = package.read(nuspec).decode("utf-8")
            ids.update(NUSPEC_ID.findall(text))
            match = NUSPEC_VERSION.search(text)
            version = match.group(1) if match else None
            if version is None:
                problems.append(f"{name}: nuspec has no <version>")
                continue
            if expected and version != expected:
                problems.append(f"{name}: package version {version}, expected {expected}")

            assemblies = [n for n in package.namelist()
                          if os.path.basename(n).lower().startswith("signweave") and n.lower().endswith(".dll")]
            for assembly in assemblies:
                found = {m.decode() for m in INFORMATIONAL_VERSION.findall(package.read(assembly))}
                if found != {version}:
                    shown = ", ".join(sorted(found)) or "none"
                    problems.append(f"{name}!{assembly}: assembly version(s) {shown}, package version {version}")
            print(f"{name}: {version}, {len(assemblies)} SignWeave assemblies")

    problems += [f"{name}: is no package of a release" for name in sorted(ids - PACKAGES)]
    problems += [f"{name}: is missing" for name in sorted(PACKAGES - ids)]

    for problem in problems:
        print(f"MISMATCH  {problem}")
    print(f"verify-packages: {len(packages)} packages, {len(problems)} mismatches")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
