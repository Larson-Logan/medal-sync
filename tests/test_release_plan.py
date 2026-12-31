"""Exercise the release and beta version planner against disposable Git repositories."""
import contextlib
import importlib.util
import io
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('release_plan', ROOT / 'scripts/release_plan.py')
release_plan = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release_plan)

PROPS = '<Project>\n  <PropertyGroup>\n    <VersionPrefix>{}</VersionPrefix>\n  </PropertyGroup>\n</Project>\n'
ENV = {**{k: v for k, v in os.environ.items() if k not in ('GITHUB_ACTIONS', 'GITHUB_STEP_SUMMARY', 'GITHUB_OUTPUT')},
       'GIT_AUTHOR_NAME': 'Test', 'GIT_AUTHOR_EMAIL': 'test@example.invalid',
       'GIT_COMMITTER_NAME': 'Test', 'GIT_COMMITTER_EMAIL': 'test@example.invalid',
       'GIT_CONFIG_GLOBAL': os.devnull, 'GIT_CONFIG_NOSYSTEM': '1'}


class Repository:
    """A disposable clone with main and dev, as the release workflow's full checkout sees them."""

    def __init__(self, test, prefix):
        temporary = tempfile.TemporaryDirectory(prefix='release-plan-')
        test.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.git('init', '-q', '-b', 'main')
        self.commit('release: shipped', prefix)

    def git(self, *args):
        return subprocess.run(['git', *args], cwd=self.root, env=ENV, check=True,
                              capture_output=True, text=True).stdout.strip()

    def commit(self, subject, prefix=None):
        if prefix is not None:
            (self.root / 'Directory.Build.props').write_text(PROPS.format(prefix), encoding='utf-8')
        self.git('add', '-A')
        self.git('commit', '-q', '--allow-empty', '-m', subject)
        return self.git('rev-parse', 'HEAD')

    def tag(self, *tags):
        for tag in tags:
            self.git('tag', tag)

    def dev(self):
        self.git('checkout', '-q', '-B', 'dev')


class StablePlanTests(unittest.TestCase):
    def planned(self, prefix='1.4.0', previous=None, tags=(), releases=()):
        repo = Repository(self, previous or prefix)
        repo.tag(*tags)
        sha = repo.commit('Promote dev', prefix)
        result = release_plan.plan(repo.root, 'stable', sha, sha, list(releases))
        self.assertEqual('true', result['release'], result)
        self.assertEqual('stable', result['channel'])
        self.assertEqual('', result['prerelease'])
        self.assertEqual(result['revision'], result['version'].split('.')[3])
        return result['version']

    def test_a_raised_version_prefix_starts_at_00_even_after_only_betas(self):
        self.assertEqual('1.4.0.00', self.planned(previous='1.3.1', tags=('v1.3.1.05', 'v1.4.0.00-beta.1')))

    def test_the_next_merge_adds_one_to_the_counter(self):
        self.assertEqual('1.4.0.01', self.planned(tags=('v1.4.0.00', 'v1.4.0.01-beta.3')))

    def test_a_first_release_is_four_parts_and_never_a_bridge(self):
        self.assertEqual('2.0.0.00', self.planned(prefix='2.0.0', previous='1.4.0'))

    def test_the_bridge_tag_counts_as_00(self):
        self.assertEqual('1.3.0.01', self.planned(prefix='1.3.0', tags=('v1.3.0',)))

    def test_counter_keeps_counting_past_99(self):
        self.assertEqual('1.4.0.100', self.planned(tags=('v1.4.0.99',)))

    def test_a_draft_release_takes_its_number_before_it_is_tagged(self):
        draft = ('v1.4.0.01', 'e' * 40, 'https://example.com/releases/draft')
        self.assertEqual('1.4.0.02', self.planned(tags=('v1.4.0.00',), releases=(draft,)))

    def test_refuses_a_raised_prefix_that_is_already_released(self):
        repo = Repository(self, '1.3.1')
        repo.tag('v1.4.0.00')
        sha = repo.commit('Promote dev', '1.4.0')
        with self.assertRaisesRegex(release_plan.PlanError, 'already released'):
            release_plan.plan(repo.root, 'stable', sha, sha, [])

    def test_skips_a_commit_that_is_no_longer_the_tip_of_main(self):
        repo = Repository(self, '1.4.0')
        sha = repo.commit('Promote dev')
        result = release_plan.plan(repo.root, 'stable', sha, 'd' * 40, [])
        self.assertEqual('false', result['release'])
        self.assertIn('moved on', result['summary'])

    def test_skips_a_commit_that_already_has_a_release(self):
        repo = Repository(self, '1.4.0')
        sha = repo.commit('Promote dev')
        result = release_plan.plan(repo.root, 'stable', sha, sha, [('v1.4.0.00', sha, 'https://example.com/r')])
        self.assertEqual('false', result['release'])
        self.assertIn('https://example.com/r', result['summary'])


class BetaPlanTests(unittest.TestCase):
    def history(self, prefix='1.3.1', tags=(), subjects=('fix: a fix',), dev_prefix=None):
        repo = Repository(self, prefix)
        repo.tag(*tags)
        repo.dev()
        sha = None
        for index, subject in enumerate(subjects):
            last = index == len(subjects) - 1
            sha = repo.commit(subject, dev_prefix if last else None)
        return repo, sha

    def planned(self, **history):
        repo, sha = self.history(**history)
        result = release_plan.plan(repo.root, 'beta', sha, sha, [], main='main')
        self.assertEqual('true', result['release'], result)
        self.assertEqual('beta', result['channel'])
        base, prerelease = result['version'].split('-', 1)
        self.assertEqual(result['revision'], base.split('.')[3])
        self.assertEqual(result['prerelease'], prerelease)
        self.assertTrue(base.startswith(result['prefix'] + '.'), result)
        return result

    def version(self, **history):
        return self.planned(**history)['version']

    def test_first_beta_leads_up_to_the_next_hotfix(self):
        self.assertEqual('1.3.1.02-beta.1', self.version(tags=('v1.3.0.05', 'v1.3.1.00', 'v1.3.1.01')))

    def test_later_betas_count_up_from_releases_and_tags(self):
        tags = ('v1.3.1.00', 'v1.3.1.01', 'v1.3.1.01-beta.7', 'v1.3.1.02-beta.1', 'v1.3.1.02-beta.3')
        self.assertEqual('1.3.1.02-beta.4', self.version(tags=tags))

    def test_after_beta_cleanup_the_next_beta_is_newer_than_removed_releases(self):
        # Cleanup keeps tags, including the highest counter of a now-superseded beta series.
        self.assertEqual('1.3.1.03-beta.1', self.version(tags=('v1.3.1.02', 'v1.3.1.02-beta.99')))

    def test_betas_never_raise_the_stable_counter(self):
        self.assertEqual('1.3.1.01-beta.3', self.version(tags=('v1.3.1.00', 'v1.3.1.01-beta.1', 'v1.3.1.01-beta.2')))

    def test_a_raised_version_prefix_starts_at_00(self):
        self.assertEqual('1.4.0.00-beta.1', self.version(tags=('v1.3.1.01', 'v1.3.1.02-beta.4'), dev_prefix='1.4.0'))

    def test_the_bridge_release_counts_as_00(self):
        self.assertEqual('1.3.0.01-beta.1', self.version(prefix='1.3.0', tags=('v1.2.0', 'v1.3.0')))

    def test_counter_keeps_counting_past_99(self):
        self.assertEqual('1.3.1.100-beta.2', self.version(tags=('v1.3.1.99', 'v1.3.1.100-beta.1')))

    def test_a_feature_on_dev_leads_up_to_the_next_minor_before_it_is_prepared(self):
        # 1.7.0.01-beta.1 to beta.8 were published while dev held features, so
        # they named a hotfix that could never be released.
        tags = ('v1.7.0.00', 'v1.7.0.01-beta.8')
        result = self.planned(prefix='1.7.0', tags=tags,
                              subjects=('fix(session): a fix', 'feat(ascent): a feature', 'fix: later fix'))
        self.assertEqual('1.8.0.00-beta.1', result['version'])
        self.assertEqual('1.8.0', result['prefix'])
        self.assertIn('need 1.8.0', result['summary'])

    def test_a_breaking_change_leads_up_to_the_next_major(self):
        self.assertEqual('2.0.0.00-beta.1', self.version(prefix='1.7.0', tags=('v1.7.0.00',),
                                                          subjects=('feat!: drop schema 4',)))

    def test_preparing_the_release_continues_the_same_beta_series(self):
        tags = ('v1.7.0.00', 'v1.8.0.00-beta.1', 'v1.8.0.00-beta.2')
        result = self.planned(prefix='1.7.0', tags=tags,
                              subjects=('feat: a feature', 'release: prepare 1.8.0'), dev_prefix='1.8.0')
        self.assertEqual('1.8.0.00-beta.3', result['version'])
        self.assertIn('VersionPrefix 1.8.0', result['summary'])

    def test_a_version_prefix_raised_further_than_needed_is_kept(self):
        self.assertEqual('2.0.0.00-beta.1', self.version(prefix='1.7.0', tags=('v1.7.0.00',),
                                                          subjects=('feat: a feature',), dev_prefix='2.0.0'))

    def test_only_titles_dev_has_and_main_does_not_count(self):
        repo = Repository(self, '1.7.0')
        repo.commit('feat: already released')
        repo.tag('v1.7.0.00')
        repo.dev()
        sha = repo.commit('fix: only a fix')
        self.assertEqual('1.7.0.01-beta.1', release_plan.plan(repo.root, 'beta', sha, sha, [], main='main')['version'])

    def test_refuses_a_malformed_version_prefix(self):
        repo, sha = self.history(dev_prefix='1.3')
        with self.assertRaisesRegex(release_plan.PlanError, 'MAJOR.MINOR.PATCH'):
            release_plan.plan(repo.root, 'beta', sha, sha, [], main='main')


class CommandLineTests(unittest.TestCase):
    def run_main(self, repo, sha, channel='beta', releases=()):
        temporary = tempfile.TemporaryDirectory(prefix='release-plan-output-')
        self.addCleanup(temporary.cleanup)
        output, summary = Path(temporary.name) / 'output', Path(temporary.name) / 'summary'
        stdout = io.StringIO()
        environment = {'GITHUB_OUTPUT': str(output), 'GITHUB_STEP_SUMMARY': str(summary)}
        with patch.dict(os.environ, environment), contextlib.redirect_stdout(stdout):
            code = release_plan.main(['--channel', channel, '--repository', 'example/project', '--sha', sha,
                                      '--main', 'main', '--root', str(repo.root)], releases=list(releases))
        values = dict(line.split('=', 1) for line in output.read_text(encoding='utf-8').splitlines()) \
            if output.exists() else {}
        return code, values, stdout.getvalue(), summary.read_text(encoding='utf-8') if summary.exists() else ''

    def test_writes_the_outputs_the_release_workflow_reads(self):
        repo = Repository(self, '1.7.0')
        repo.tag('v1.7.0.00')
        repo.dev()
        sha = repo.commit('feat: a feature')
        repo.git('update-ref', 'refs/remotes/origin/dev', sha)
        code, values, _, summary = self.run_main(repo, sha)
        self.assertEqual(0, code)
        self.assertEqual({'release': 'true', 'channel': 'beta', 'version': '1.8.0.00-beta.1', 'revision': '00',
                          'prerelease': 'beta.1', 'prefix': '1.8.0'}, values)
        self.assertIn('Publishing beta 1.8.0.00-beta.1', summary)

    def test_a_stable_run_reads_the_tip_of_main(self):
        repo = Repository(self, '1.7.0')
        repo.tag('v1.7.0.00')
        sha = repo.commit('Promote dev')
        repo.git('update-ref', 'refs/remotes/origin/main', 'HEAD~1')
        code, values, _, _ = self.run_main(repo, sha, channel='stable')
        self.assertEqual(0, code)
        self.assertEqual({'release': 'false'}, values)
        repo.git('update-ref', 'refs/remotes/origin/main', sha)
        code, values, _, _ = self.run_main(repo, sha, channel='stable')
        self.assertEqual((0, '1.7.0.01', ''), (code, values['version'], values['prerelease']))

    def test_a_refusal_fails_without_outputs(self):
        repo = Repository(self, '1.3.1')
        repo.tag('v1.4.0.00')
        sha = repo.commit('Promote dev', '1.4.0')
        repo.git('update-ref', 'refs/remotes/origin/main', sha)
        code, values, out, _ = self.run_main(repo, sha, channel='stable')
        self.assertEqual(1, code)
        self.assertEqual({}, values)
        self.assertIn('already released', out)


if __name__ == '__main__':
    unittest.main()
