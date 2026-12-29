# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

"""Helpers shared by the repository checks."""

import argparse
import subprocess
from pathlib import Path

SCRIPTS_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPTS_DIR.parent.parent

# Directories that never contain files owned by the repository.
SKIPPED_DIRS = {".git", "bin", "obj", "node_modules"}


def add_root_option(parser: argparse.ArgumentParser) -> None:
    """Adds `--root`, for a repository that uses the scripts of a clone of the engine."""
    parser.add_argument(
        "--root",
        type=_folder,
        default=REPO_ROOT,
        help="repository to check instead of the one that holds the scripts",
    )


def _folder(value: str) -> Path:
    path = Path(value).resolve()
    if not path.is_dir():
        raise argparse.ArgumentTypeError(f"the folder '{path}' does not exist")
    return path


def list_files(root: Path = REPO_ROOT) -> list[Path]:
    """Returns the files of the repository, as absolute paths.

    Uses Git when the root is a Git working tree, so that ignored files are
    skipped. Falls back to a directory walk otherwise, and when Git lists
    nothing, as in a folder that a repository above it ignores: a check never
    passes for lack of files.
    """
    try:
        out = subprocess.run(
            ["git", "ls-files", "-z", "--cached", "--others", "--exclude-standard"],
            cwd=root,
            check=True,
            capture_output=True,
        ).stdout.decode("utf-8")
        names = [n for n in out.split("\0") if n]
    except (OSError, subprocess.CalledProcessError):
        names = []
    if names:
        return sorted(root / n for n in names if (root / n).is_file())
    return sorted(
        p
        for p in root.rglob("*")
        if p.is_file() and not SKIPPED_DIRS.intersection(p.relative_to(root).parts)
    )


def relative(path: Path, root: Path = REPO_ROOT) -> str:
    """Returns a repository-relative path with forward slashes."""
    return path.relative_to(root).as_posix()
