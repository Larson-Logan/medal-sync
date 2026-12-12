"""Check that promoting dev to main releases the right version with a changelog.

Validation runs this on every pull request into main, which only dev opens:

    python scripts/check-promotion.py --main HEAD^1 --dev HEAD^2

Preview a promotion from a clone with current branches and release tags:

    git fetch origin main dev --tags
    python scripts/check-promotion.py --main origin/main --dev origin/dev

It fails when the promotion:

- includes a breaking change (a `type!:` title) without raising MAJOR, or a
  feature (a `feat:` title) without raising MINOR, compared with
  VersionPrefix on main;
- lowers VersionPrefix, or raises it to a version that is already released;
- still has entries under `## Unreleased` in CHANGELOG.md, or the changelog's
  newest release heading is not the release that this promotion publishes or
  has a date that does not exist, or an older section below it was prepared
  for a release that never shipped.

The version is chosen by scripts/release_plan.py, the same rules the release
workflow uses: `.00` when the promotion changes VersionPrefix, otherwise one
more than the highest hotfix counter tagged for it. Only the standard library
is used.
"""
import argparse
import datetime
import os
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(Path(__file__).resolve().parent))
# The version rules are shared with the release workflow and prepare-release.py.
from release_plan import (  # noqa: E402
    PREFIX, SEMVER, PlanError as PromotionError, git, newest_released, next_release, promoted_titles,
    release_key, released_counters, text, version_errors, version_prefix)

RELEASE_HEADING = re.compile(r'(\S+) — ([0-9]{4}-[0-9]{2}-[0-9]{2})')

__all__ = ['PREFIX', 'SEMVER', 'PromotionError', 'RELEASE_HEADING', 'changelog_errors', 'check', 'git',
           'is_date', 'newest_released', 'next_release', 'promoted_titles', 'release_key',
           'released_counters', 'text', 'version_errors', 'version_prefix']


def is_date(value):
    """Whether value is a real calendar date written as YYYY-MM-DD."""
    if not re.fullmatch(r'[0-9]{4}-[0-9]{2}-[0-9]{2}', value):
        return False
    try:
        datetime.date.fromisoformat(value)
    except ValueError:
        return False
    return True


def changelog_errors(changelog, version, names, released=None):
    lines = changelog.splitlines()
    headings = [(index, line[3:].strip()) for index, line in enumerate(lines) if line.startswith('## ')]
    expected = f'## {names[0]} — YYYY-MM-DD'
    for position, (index, name) in enumerate(headings):
        if name == 'Unreleased':
            end = headings[position + 1][0] if position + 1 < len(headings) else len(lines)
            if any(line.strip() for line in lines[index + 1:end]):
                return [f'CHANGELOG.md still has entries under ## Unreleased. Rename that heading '
                        f'on dev to "{expected}" and start a new empty ## Unreleased above it.']
            continue
        match = RELEASE_HEADING.fullmatch(name)
        if not match or match.group(1) not in names:
            return [f'The newest release heading in CHANGELOG.md is "## {name}", but this '
                    f'promotion publishes {version}. Add "{expected}" on dev above it with '
                    'what this release changes.']
        if not is_date(match.group(2)):
            return [f'The release heading "## {name}" in CHANGELOG.md has a date that does not '
                    'exist. Write the release date as YYYY-MM-DD on dev.']
        # A section prepared for a release that never shipped would be left
        # behind under a version nobody can install.
        older = headings[position + 1][1] if position + 1 < len(headings) else ''
        stale = RELEASE_HEADING.fullmatch(older)
        key = stale and release_key(stale.group(1))
        if key and released is not None and key > released:
            return [f'CHANGELOG.md still has "## {older}", which was never released, below '
                    f'"## {name}". Move its entries under "## {name}" on dev; '
                    'python scripts/prepare-release.py does this.']
        return []
    return [f'CHANGELOG.md has no release heading. Add "{expected}" on dev.']


def check(root, main, dev):
    """Return the version this promotion publishes and any reasons it cannot."""
    prefix = version_prefix(root, dev)
    previous = version_prefix(root, main)
    tags = git(root, 'tag', '--list', 'v*').split()
    titles = list(promoted_titles(root, main, dev))
    # With a wrong VersionPrefix, name the changelog heading of the version it needs.
    errors, prefix = version_errors(prefix, previous, titles)
    try:
        version, names = next_release(prefix, previous, tags)
    except PromotionError as error:
        return None, errors + [str(error)]
    errors += changelog_errors(git(root, 'show', f'{dev}:CHANGELOG.md'), version, names, newest_released(tags))
    return (None if errors else version), errors


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.split('\n', 1)[0])
    parser.add_argument('--main', default='HEAD^1', help='current main commit (default: HEAD^1)')
    parser.add_argument('--dev', default='HEAD^2', help='dev commit being promoted (default: HEAD^2)')
    parser.add_argument('--root', default=str(ROOT), help=argparse.SUPPRESS)
    args = parser.parse_args(argv)
    try:
        version, errors = check(args.root, args.main, args.dev)
    except PromotionError as error:
        version, errors = None, [str(error)]
    actions = os.environ.get('GITHUB_ACTIONS') == 'true'
    for error in errors:
        # An annotation is one line; %0A is its escaped line break.
        print(f'::error::{error.replace(chr(10), "%0A")}' if actions else f'error: {error}')
    if errors:
        summary = 'This promotion is not ready to release:\n\n' + ''.join(f'- {e}\n' for e in errors)
    else:
        summary = f'This promotion publishes Medal Sync {version}.\n'
        print(summary, end='')
    if os.environ.get('GITHUB_STEP_SUMMARY'):
        with open(os.environ['GITHUB_STEP_SUMMARY'], 'a', encoding='utf-8') as handle:
            handle.write(summary)
    return 1 if errors else 0


if __name__ == '__main__':
    sys.exit(main())
