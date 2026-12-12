"""Choose Medal Sync release and beta versions, in one place.

The release workflow runs this for every push to main or dev, from a checkout
with full history and tags:

    python scripts/release_plan.py --channel stable --repository OWNER/REPO --sha SHA
    python scripts/release_plan.py --channel beta --repository OWNER/REPO --sha SHA

The promotion check (check-promotion.py) and release preparation
(prepare-release.py) import the same rules, so a beta, the promotion check and
the release it leads up to always agree on the version.

Releases are `MAJOR.MINOR.PATCH.NN`. `MAJOR.MINOR.PATCH` is VersionPrefix in
Directory.Build.props and `NN` a two-digit hotfix counter:

- stable (main): `.00` when the merge changes VersionPrefix, otherwise one
  more than the highest counter tagged for it. A three-part bridge tag such as
  `v1.3.0` counts as `.00`.
- beta (dev): the release that promoting dev would publish next, as
  `MAJOR.MINOR.PATCH.NN-beta.N`. Its MAJOR.MINOR.PATCH is VersionPrefix on dev
  raised as far as dev's pull request titles require (a `type!:` title raises
  MAJOR, a `feat:` title MINOR), exactly as the promotion check requires it,
  so betas carry the version they lead up to before the release is prepared.

Only the standard library is used.
"""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
# The pull request title types; see .github/workflows/pull-request-title.yml.
TYPES = 'feat|fix|perf|docs|ci|build|deps|refactor|test|chore|release|revert'
TITLE = re.compile(rf'({TYPES})(\([a-z0-9._/-]+\))?(!)?: ')
PREFIX = re.compile(r'<VersionPrefix>([^<]*)</VersionPrefix>')
SEMVER = re.compile(r'(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)')
RELEASE_NAME = re.compile(r'(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:\.([0-9]{2,}))?')
COUNTER = re.compile(r'[0-9]{2,}')
BETA_NUMBER = re.compile(r'[1-9][0-9]*')


class PlanError(Exception):
    pass


def git(root, *args):
    # Tracked text and Git commit messages use UTF-8, including the changelog's
    # em dash. The Windows locale can otherwise decode that heading as cp1252.
    result = subprocess.run(['git', *args], cwd=root, capture_output=True, text=True, encoding='utf-8')
    if result.returncode:
        raise PlanError(f'git {" ".join(args)} failed: {result.stderr.strip()}')
    return result.stdout


def parse_prefix(value, where):
    if not SEMVER.fullmatch(value):
        raise PlanError(f"VersionPrefix '{value}' {where} is not MAJOR.MINOR.PATCH.")
    return tuple(int(part) for part in value.split('.'))


def version_prefix(root, rev):
    match = PREFIX.search(git(root, 'show', f'{rev}:Directory.Build.props'))
    return parse_prefix(match.group(1) if match else '', f'at {rev}')


def text(version):
    return '.'.join(str(part) for part in version)


def released_counters(prefix, tags):
    """Hotfix counters tagged for prefix. A three-part bridge tag counts as 00. Betas never count."""
    stable = f'v{text(prefix)}'
    for tag in tags:
        if tag == stable:
            yield 0
        elif tag.startswith(stable + '.') and COUNTER.fullmatch(tag[len(stable) + 1:]):
            yield int(tag[len(stable) + 1:])


def release_key(name):
    """A release name or tag version as (MAJOR, MINOR, PATCH, NN); three parts mean .00."""
    match = RELEASE_NAME.fullmatch(name)
    if not match:
        return None
    major, minor, patch, counter = match.groups()
    return int(major), int(minor), int(patch), int(counter or 0)


def newest_released(tags):
    """The newest stable release tagged, or None. Betas never count."""
    keys = [release_key(tag[1:]) for tag in tags if tag.startswith('v')]
    return max((key for key in keys if key), default=None)


def next_release(prefix, previous, tags):
    """The stable release a merge to main publishes, and the changelog headings that name it.

    previous is VersionPrefix before the merge. A merge that changes it starts
    at .00 and is refused when that version already has a release.
    """
    used = list(released_counters(prefix, tags))
    if prefix != previous:
        if used:
            raise PlanError(
                f'VersionPrefix {text(prefix)} is already released. Raise it to a version '
                'that has no release yet.')
        counter = 0
    else:
        counter = max(used) + 1 if used else 0
    version = f'{text(prefix)}.{counter:02d}'
    # A new version's heading may leave out its .00, as 1.3.1 did.
    names = (text(prefix), version) if counter == 0 else (version,)
    return version, names


def promoted_titles(root, main, dev):
    """Typed commit subjects on dev that main does not have yet, newest first."""
    log = git(root, 'log', '--no-merges', '--format=%s', f'{main}..{dev}')
    for subject in log.splitlines():
        match = TITLE.match(subject)
        if match:
            yield match.group(1), bool(match.group(3)), subject


def version_errors(prefix, previous, titles):
    """Reasons VersionPrefix is wrong for these titles, and the lowest version that would do."""
    breaking = [subject for _, bang, subject in titles if bang]
    features = [subject for kind, bang, subject in titles if kind == 'feat' and not bang]
    if prefix < previous:
        return [f'VersionPrefix {text(prefix)} is lower than {text(previous)} on main.'], previous
    if breaking and prefix[0] <= previous[0]:
        required = (previous[0] + 1, 0, 0)
        return [f'This promotion includes breaking changes, so raise MAJOR: set VersionPrefix '
                f'to {text(required)} on dev. Breaking:' + listed(breaking)], required
    if features and prefix[:2] <= previous[:2]:
        required = (previous[0], previous[1] + 1, 0)
        return [f'This promotion includes new features, so raise MINOR: set VersionPrefix '
                f'to {text(required)} on dev. Features:' + listed(features)], required
    return [], prefix


def listed(subjects):
    return ''.join(f'\n  - {subject}' for subject in subjects)


def next_beta(prefix, tags):
    """The next beta of the release after the ones tagged for prefix: (stable base, NN, beta.N).

    The base is .00 when prefix has no release yet, otherwise one more than its
    highest counter. N is one more than the highest beta tagged for that base.
    """
    used = list(released_counters(prefix, tags))
    counter = max(used) + 1 if used else 0
    base = f'{text(prefix)}.{counter:02d}'
    marker = f'v{base}-beta.'
    numbers = [int(tag[len(marker):]) for tag in tags
               if tag.startswith(marker) and BETA_NUMBER.fullmatch(tag[len(marker):])]
    return base, f'{counter:02d}', f'beta.{max(numbers, default=0) + 1}'


def plan_stable(root, sha, tags):
    """The stable release for a merge to main at sha, whose first parent is the previous main."""
    prefix = version_prefix(root, sha)
    previous = version_prefix(root, f'{sha}^1')
    version, _ = next_release(prefix, previous, tags)
    revision = version.rsplit('.', 1)[1]
    return {'version': version, 'revision': revision, 'prerelease': '', 'prefix': text(prefix),
            'summary': f'Releasing {version} (VersionPrefix {text(prefix)}, hotfix {revision}).'}


def plan_beta(root, sha, main, tags):
    """The next beta for dev at sha: a prerelease of what promoting it to main would publish."""
    prefix = version_prefix(root, sha)
    previous = version_prefix(root, main)
    titles = list(promoted_titles(root, main, sha))
    errors, required = version_errors(prefix, previous, titles)
    base, revision, prerelease = next_beta(required, tags)
    version = f'{base}-{prerelease}'
    if errors and required > prefix:
        reason = (f"dev's pull requests need {text(required)}; VersionPrefix {text(prefix)} "
                  'is raised when the release is prepared')
    elif errors:
        reason = f'VersionPrefix {text(prefix)} on dev is lower than {text(previous)} on main'
    else:
        reason = f'VersionPrefix {text(prefix)}'
    return {'version': version, 'revision': revision, 'prerelease': prerelease, 'prefix': text(required),
            'summary': f'Publishing beta {version} of the next release, {base} ({reason}).'}


def plan(root, channel, sha, branch_tip, releases, main='origin/main'):
    """Plan a release run. releases lists (tag, target commit, URL) for every release, drafts included.

    Returns release 'false' when nothing should be built: the branch has moved
    on, so only its tip is published and an older rerun never takes a newer
    number, or this commit already has a release, so a rerun never publishes twice.
    """
    if branch_tip != sha:
        return {'release': 'false', 'summary': f'The branch has moved on to {branch_tip}, which is '
                'published instead, so nothing was built.'}
    existing = [url for _, target, url in releases if target == sha]
    if existing:
        return {'release': 'false', 'summary': 'This commit already has a release, so nothing was '
                f'built: {existing[0]}'}
    # Draft releases have no tag yet, so their names count as well as the tags.
    tags = sorted(set(git(root, 'tag', '--list', 'v*').split()) | {tag for tag, _, _ in releases})
    result = plan_stable(root, sha, tags) if channel == 'stable' else plan_beta(root, sha, main, tags)
    return {**result, 'release': 'true', 'channel': channel}


def gh_json_lines(*args):
    """Run gh api with a --jq filter that prints one JSON value per line."""
    result = subprocess.run(['gh', 'api', '--paginate', *args], capture_output=True, text=True, encoding='utf-8')
    if result.returncode:
        raise PlanError(f'gh api {args[0]} failed: {result.stderr.strip()}')
    return [json.loads(line) for line in result.stdout.splitlines() if line.strip()]


def github_releases(repository):
    """Every release of the repository, drafts included, as (tag, target commit, URL)."""
    return [tuple(item) for item in gh_json_lines(
        f'repos/{repository}/releases?per_page=100',
        '--jq', '.[] | [.tag_name, .target_commitish, .html_url] | tojson')]


def open_milestone_items(repository, title):
    """Open issues and pull requests in the milestone named title, as summary lines."""
    milestones = gh_json_lines(f'repos/{repository}/milestones?state=open&per_page=100',
                               '--jq', '.[] | [.title, .number] | tojson')
    number = next((number for name, number in milestones if name == title), None)
    if number is None:
        return []
    return [f'- #{item} {name}' for item, name in gh_json_lines(
        f'repos/{repository}/issues?milestone={number}&state=open&per_page=100',
        '--jq', '.[] | [.number, .title] | tojson')]


def write_outputs(result):
    lines = [f'{key}={result[key]}' for key in ('release', 'channel', 'version', 'revision', 'prerelease', 'prefix')
             if key in result]
    if os.environ.get('GITHUB_OUTPUT'):
        with open(os.environ['GITHUB_OUTPUT'], 'a', encoding='utf-8') as handle:
            handle.write(''.join(f'{line}\n' for line in lines))
    else:
        print('\n'.join(lines))


def summarize(message):
    print(message)
    if os.environ.get('GITHUB_STEP_SUMMARY'):
        with open(os.environ['GITHUB_STEP_SUMMARY'], 'a', encoding='utf-8') as handle:
            handle.write(message + '\n')


def main(argv=None, releases=None):
    parser = argparse.ArgumentParser(description=__doc__.split('\n', 1)[0])
    parser.add_argument('--channel', choices=('stable', 'beta'), required=True,
                        help='stable for a merge to main, beta for a merge to dev')
    parser.add_argument('--repository', required=True, help='OWNER/REPO, for the release list')
    parser.add_argument('--sha', required=True, help='the commit to release')
    parser.add_argument('--main', default='origin/main', help='current main, for beta titles (default: origin/main)')
    parser.add_argument('--root', default=str(ROOT), help=argparse.SUPPRESS)
    args = parser.parse_args(argv)
    branch = 'origin/main' if args.channel == 'stable' else 'origin/dev'
    actions = os.environ.get('GITHUB_ACTIONS') == 'true'
    try:
        tip = git(args.root, 'rev-parse', branch).strip()
        known = github_releases(args.repository) if releases is None else releases
        result = plan(args.root, args.channel, args.sha, tip, known, args.main)
    except PlanError as error:
        message = str(error)
        print(f'::error::{message.replace(chr(10), "%0A")}' if actions else f'error: {message}')
        return 1
    write_outputs(result)
    summarize(result['summary'])
    # The first release of a version closes its milestone, so list anything still open in it now.
    if releases is None and result.get('channel') == 'stable' and result.get('revision') == '00':
        try:
            remaining = open_milestone_items(args.repository, result['prefix'])
        except PlanError as error:
            remaining = [f'- (could not list the milestone: {error})']
        if remaining:
            print(f'::warning::Milestone {result["prefix"]} still has open items. Move them to the next milestone.')
            summarize(f'Open in milestone {result["prefix"]}:\n' + '\n'.join(remaining))
    return 0


if __name__ == '__main__':
    sys.exit(main())
