// Self-check, run by CI and by hand: node --test .github/scripts/*.test.js
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const run = require('./codeowner-review.js');
const {
  assign, patternToRegex, parseCodeowners, ownersOf, changedPaths, requirements, effectiveReviews, eligibleOwners,
  combine, selectReviewers,
} = run;

// ---------------------------------------------------------------------------------------------------------------------
// Matching

// testdata/patterns.json of https://github.com/hmarr/codeowners (MIT licence, copyright (c) 2020 Harry Marr):
// [pattern, paths it matches, paths it does not match].
const PATTERNS = [
  ['foo', 'foo foo/bar bar/foo bar/foo/baz', 'foo.txt bar/foo.txt bar/baz'],
  ['/foo', 'foo foo/bar foo/bar/baz', 'fool.txt bar/foo bar/baz bar/foo/baz'],
  ['foo/', 'foo/bar foo/bar/baz bar/foo/baz bar/foo/baz/qux', 'foo bar/foo bar/baz'],
  ['/foo/', 'foo/bar foo/bar/baz', 'foo bar/foo bar/baz bar/foo/baz bar/foo/baz/qux'],
  ['foo/bar', 'foo/bar foo/bar/baz', 'foo/bart baz/foo/bar baz/foo/bar/qux'],
  ['/foo/bar', 'foo/bar foo/bar/baz', 'foo/bart baz/foo/bar baz/foo/bar/qux'],
  ['foo/bar/', 'foo/bar/baz', 'foo/bar foo/bart baz/foo/bar baz/foo/bar/qux'],
  ['/foo/bar/', 'foo/bar/baz foo/bar/baz/qux', 'foo/bar foo/bart baz/foo/bar baz/foo/bar/qux'],
  ['*', 'foo foo/bar bar/foo bar/foo/baz bar/baz xfoo', ''],
  ['f*', 'foo foo/bar foo/bar/baz bar/foo bar/foo/baz', 'bar/baz xfoo'],
  ['/*', 'foo bar', 'foo/bar foo/bar/baz'],
  ['/f*', 'foo foo/bar foo/bar/baz', 'bar/foo bar/foo/baz bar/baz xfoo'],
  ['f*/', 'foo/bar bar/foo/baz', 'foo bar/foo bar/baz xfoo'],
  ['/*/', 'foo/bar bar/foo bar/foo/baz', 'foo'],
  ['/f*/', 'foo/bar', 'foo bar/foo bar/foo/baz bar/baz xfoo'],
  ['f\\*o', 'f*o', 'foo'],
  ['foo/*', 'foo/bar', 'foo foo/bar/baz bar/foo bar/foo/baz bar/baz xfoo'],
  ['foo/*.txt', 'foo/bar.txt', 'foo foo/bar/baz.txt qux/foo/bar.txt qux/foo/bar/baz.txt'],
  ['foo/*/baz', 'foo/bar/baz foo/bar/baz/qux', 'foo foo/bar foo/baz'],
  ['f?o', 'foo', 'fo fooo'],
  ['f\\?o', 'f?o', 'foo'],
  ['**/foo/bar', 'foo/bar qux/foo/bar qux/foo/bar/baz', 'foo/baz/bar qux/foo/baz/bar'],
  ['**/*bar*', 'bar foo/bar foo/rebar foo/barrio foo/qux/bar', ''],
  ['foo/bar/**', 'foo/bar/baz foo/bar/baz/qux', 'foo/bar qux/foo/bar qux/foo/bar/baz'],
  ['foo/**/bar', 'foo/bar foo/bar/baz foo/qux/bar/baz foo/qux/quux/bar/baz foo/bar/baz/qux',
    'qux/foo/bar qux/foo/bar/baz'],
  ['foo/**/', 'foo/bar foo/bar/ foo/bar/baz', 'foo'],
  ['foo/**/bar/b*', 'foo/bar/baz foo/qux/bar/baz', 'foo/bar foo/bar/qux foo/qux/bar foo/qux/bar/qux'],
  ['/apps/[param]/file.ts', 'apps/[param]/file.ts', 'apps/other/file.ts apps/[other]/file.ts apps/param/file.ts'],
  ['services/foo:bar/**/*', 'services/foo:bar/baz.json', 'services/foo-bar/baz.json'],
  ['vllm/v1/worker/^cpu', 'vllm/v1/worker/^cpu', 'vllm/v1/worker/cpu'],
];

test('patterns match like the reference matcher', () => {
  for (const [pattern, yes, no] of PATTERNS) {
    const regex = patternToRegex(pattern);
    for (const file of yes.split(' ').filter(Boolean)) assert.ok(regex.test(file), `${pattern} should match ${file}`);
    for (const file of no.split(' ').filter(Boolean)) assert.ok(!regex.test(file), `${pattern} must not match ${file}`);
  }
});

test('the semantics of the example file in GitHub\'s documentation', () => {
  const { rules, errors } = parseCodeowners([
    '# comment',
    '*       @global1 @global2',
    '*.js    @js-owner #This is an inline comment.',
    '*.go    docs@example.com',
    '*.txt   @octo-org/octocats',
    '/build/logs/ @doctocat',
    'docs/*  docs@example.com',
    'apps/ @octocat',
    '/docs/ @doctocat',
    '/scripts/ @doctocat @octocat',
    '**/logs @logs',
    '/apps/ @apps',
    '/apps/github',
  ].join('\r\n'));
  assert.deepEqual(errors, []);
  const of = (file) => ownersOf(rules, file).join(' ');
  assert.equal(of('README.md'), '@global1 @global2');
  assert.equal(of('src/a.js'), '@js-owner');
  assert.equal(of('build/logs/a/b.txt'), '@logs'); // the later "**/logs" wins
  assert.equal(of('docs/a/b.md'), '@doctocat');
  assert.equal(of('scripts/run.sh'), '@doctocat @octocat');
  assert.equal(of('deeply/nested/logs/x'), '@logs');
  assert.equal(of('apps/x'), '@apps');
  assert.equal(of('apps/github/x'), ''); // a line without owners takes ownership away
  assert.equal(of('Docs/a.md'), '@global1 @global2'); // paths are case sensitive
});

test('"docs/*" owns direct children only, "apps/" any folder of that name', () => {
  const { rules } = parseCodeowners('docs/* @a\napps/ @b');
  assert.deepEqual(ownersOf(rules, 'docs/getting-started.md'), ['@a']);
  assert.deepEqual(ownersOf(rules, 'docs/build-app/troubleshooting.md'), []);
  assert.deepEqual(ownersOf(rules, 'x/apps/y/z'), ['@b']);
});

test('escaped spaces, a byte order mark and odd file names', () => {
  const { rules, errors } = parseCodeowners('﻿my\\ docs/ @a\n* @b');
  assert.deepEqual(errors, []);
  assert.deepEqual(ownersOf(rules.slice(0, 1), 'my docs/x'), ['@a']);
  assert.deepEqual(ownersOf(rules, 'line\nbreak'), ['@b']);
});

test('unusable lines are reported', () => {
  for (const line of ['!secret @a', '\\#file @a', 'a/***/b @a', '* zimavi', '* @a, @b', '* @', 'a\\ @a b']) {
    const { errors, rules } = parseCodeowners(`* @ok\n${line}`);
    assert.deepEqual([errors.map((e) => e.line), rules.length], [[2], 1], line);
  }
});

test('ownership groups: one per owner set, an empty one for unowned paths or no paths', () => {
  const { rules } = parseCodeowners('a/ @x @Y\nb/ @y @x\nc/ @z');
  assert.deepEqual(requirements(rules, ['a/1', 'b/1', 'c/1', 'd']), [['@x', '@y'], ['@z'], []]);
  assert.deepEqual(requirements(rules, []), [[]]);
});

test('a rename touches both paths; an entry without them is not accepted', () => {
  assert.deepEqual(changedPaths([
    { status: 'renamed', filename: 'new', previous_filename: 'old' }, { status: 'removed', filename: 'gone' },
    { status: 'added', filename: 'fresh' },
  ]), ['new', 'old', 'gone', 'fresh']);
  assert.throws(() => changedPaths([{ status: 'renamed', filename: 'new' }]));
  assert.throws(() => changedPaths([{ status: 'added' }]));
});

test('teams, e-mail addresses and the author cannot approve', () => {
  const writers = new Set(['a', 'me']);
  assert.deepEqual(eligibleOwners(['@a', '@b', '@me', '@org/a', 'a@example.com'], 'Me', writers), ['a']);
});

// ---------------------------------------------------------------------------------------------------------------------
// Reviews

let serial = 0;
const review = (login, state, type = 'User') => ({
  id: ++serial, state, user: { login, type }, submitted_at: `2026-01-01T00:00:${String(serial % 60).padStart(2, '0')}Z`,
  commit_id: 'an-old-commit',
});
const approve = (login) => review(login, 'APPROVED');
const request = (login) => review(login, 'CHANGES_REQUESTED');
const comment = (login) => review(login, 'COMMENTED');
const dismissed = (login) => review(login, 'DISMISSED');

test('each reviewer\'s own last deciding review counts', () => {
  const of = (...reviews) => [...effectiveReviews(reviews, 'author').values()].map((r) => `${r.login} ${r.state}`);
  serial = 0;
  assert.deepEqual(of(approve('a'), comment('a')), ['a APPROVED']);
  assert.deepEqual(of(approve('a'), request('a')), ['a CHANGES_REQUESTED']);
  assert.deepEqual(of(request('a'), approve('a')), ['a APPROVED']);
  assert.deepEqual(of(request('a'), approve('b')), ['a CHANGES_REQUESTED', 'b APPROVED']);
  assert.deepEqual(of(approve('a'), dismissed('a')), []); // an earlier one does not come back
  assert.deepEqual(of(review('a', 'PENDING'), approve('author'), review('bot', 'APPROVED', 'Bot')), []);
  const [first, second] = [request('a'), approve('a')];
  assert.deepEqual(of(second, first), ['a APPROVED']); // by time, not by the order listed
});

// ---------------------------------------------------------------------------------------------------------------------
// A whole run against an in-memory GitHub

const CODEOWNERS = [
  '* @boss',
  '/audio/ @ann @ben',
  '/ui/ @cat',
  '/shared/ @ann @cat',
  '/.github/ @boss',
].join('\n');

const file = (filename, status = 'modified', previous) => ({ filename, status, previous_filename: previous });

function pullOf(number, over = {}) {
  return {
    number, draft: false, user: { login: 'dev', type: 'User' }, head: { sha: `sha${number}` }, base: { ref: 'master' },
    requested_reviewers: [], files: [file('audio/engine.cs')], reviews: [], events: [], ...over,
  };
}

function world({ pulls = [pullOf(1)], codeowners = CODEOWNERS, permissions = {} } = {}) {
  const state = {
    pulls, codeowners, permissions: { ann: 'write', ben: 'write', cat: 'write', dev: 'read', ...permissions },
    statuses: {}, posted: 0, requests: [], errors: [], failed: null, fail: {}, refs: [],
  };
  const find = (number) => state.pulls.find((p) => p.number === number);
  const guard = (name) => {
    if (state.fail[name]) throw Object.assign(new Error(`${name} failed`), { status: state.fail[name] });
  };
  const routes = {
    list: ({ base }) => state.pulls.filter((p) => !base || p.base.ref === base),
    listFiles: ({ pull_number: n }) => find(n).files,
    listReviews: ({ pull_number: n }) => find(n).reviews,
    listEvents: ({ issue_number: n }) => find(n).events,
    listStatuses: ({ ref }) => state.statuses[ref] ?? [],
  };
  const github = {
    paginate: async (route, params) => {
      guard(route);
      return routes[route](params);
    },
    rest: {
      pulls: {
        list: 'list', listFiles: 'listFiles', listReviews: 'listReviews',
        get: async ({ pull_number: n }) => {
          guard('get');
          const p = find(n);
          return { data: { ...p, changed_files: p.changedFiles ?? p.files.length, ...p.later } };
        },
        requestReviewers: async ({ pull_number: n, reviewers }) => {
          guard('requestReviewers');
          state.requests.push([n, ...reviewers]);
          find(n).requested_reviewers.push(...reviewers.map((login) => ({ login })));
          find(n).events.push(...reviewers.map((login) => ({ event: 'review_requested', requested_reviewer: { login } })));
        },
      },
      issues: { listEvents: 'listEvents' },
      git: { getRef: async ({ ref }) => ({ data: { object: { sha: `tip of ${ref}` } } }) },
      repos: {
        get: async () => ({ data: { default_branch: 'master' } }),
        getContent: async ({ path: wanted, ref }) => {
          guard('getContent');
          state.refs.push(ref);
          const files = typeof state.codeowners === 'string'
            ? { '.github/CODEOWNERS': state.codeowners } : state.codeowners ?? {};
          if (!(wanted in files)) throw Object.assign(new Error('Not Found'), { status: 404 });
          return { data: { type: 'file', encoding: 'base64', content: Buffer.from(files[wanted]).toString('base64') } };
        },
        getCollaboratorPermissionLevel: async ({ username }) => {
          guard('permission');
          return { data: { permission: state.permissions[username.toLowerCase()] ?? 'read' } };
        },
        listCommitStatusesForRef: 'listStatuses',
        createCommitStatus: async ({ sha, ...status }) => {
          guard('createCommitStatus');
          state.posted++;
          (state.statuses[sha] ??= []).unshift({ ...status, creator: { login: 'github-actions[bot]' } });
        },
      },
    },
  };
  const core = {
    info() {}, error: (m) => state.errors.push(m), setFailed: (m) => { state.failed = m; },
  };
  const context = { repo: { owner: 'boss', repo: 'r' }, payload: {} };
  const go = (payload = {}) => run({ github, core, context: { ...context, payload } });
  const request_ = () => assign({ github, core, context });
  const of = (number = 1) => state.statuses[`sha${number}`]?.[0];
  return { state, go, assign: request_, of };
}

/** The status of one pull request after a run. */
async function judge(pull, options) {
  const w = world({ pulls: [pullOf(1, pull)], ...options });
  await w.go();
  return w.of();
}
const state = async (pull, options) => (await judge(pull, options)).state;

test('the repository owner\'s pull requests pass, whatever their reviews or CODEOWNERS', async () => {
  const w = world({
    pulls: [pullOf(1, { user: { login: 'Boss' }, reviews: [request('ann')] })], codeowners: '!broken',
  });
  await w.go();
  assert.deepEqual([w.of().state, w.of().context], ['success', 'Maintainer review']);
  assert.match(w.of().description, /repository owner/);
});

test('the repository owner may approve anything', async () => {
  for (const options of [{}, { codeowners: null }, { codeowners: '!broken' }, { codeowners: '/ui/ @cat' }]) {
    assert.equal(await state({ reviews: [approve('boss')] }, options), 'success');
  }
});

test('without CODEOWNERS or an owner for a file, only the repository owner will do', async () => {
  const none = await judge({ reviews: [approve('ann')] }, { codeowners: null });
  assert.equal(none.state, 'pending');
  assert.match(none.description, /no CODEOWNERS/);
  const unowned = await judge(
    { files: [file('audio/a'), file('readme')], reviews: [approve('ann')] }, { codeowners: '/audio/ @ann' });
  assert.equal(unowned.state, 'pending');
  assert.match(unowned.description, /unowned files/);
  assert.equal(await state({ files: [], reviews: [approve('ann')] }), 'pending');
});

test('CODEOWNERS is looked for in .github, the root and docs, in that order', async () => {
  const pull = { reviews: [approve('ann')] };
  assert.equal(await state(pull, { codeowners: { CODEOWNERS: '* @ann', 'docs/CODEOWNERS': '* @cat' } }), 'success');
  assert.equal(await state(pull, { codeowners: { 'docs/CODEOWNERS': '* @ann' } }), 'success');
  assert.equal(await state(pull, { codeowners: { '.github/CODEOWNERS': '* @cat', CODEOWNERS: '* @ann' } }), 'pending');
});

test('an invalid CODEOWNERS is an error, not a skipped line', async () => {
  const status = await judge({ reviews: [approve('ann')] }, { codeowners: '* @ann\n!audio/ @cat' });
  assert.equal(status.state, 'error');
  assert.match(status.description, /line 2/);
});

test('one approval per group; any of a group\'s owners; one reviewer may cover several', async () => {
  const files = [file('audio/a'), file('ui/b')];
  assert.equal(await state({ reviews: [approve('ben')] }), 'success');
  assert.equal(await state({ reviews: [approve('ANN')] }), 'success');
  const half = await judge({ files, reviews: [approve('ben')] });
  assert.equal(half.state, 'pending');
  assert.equal(half.description, 'approval required from @cat');
  assert.equal(await state({ files, reviews: [approve('ben'), approve('cat')] }), 'success');
  const shared = [file('audio/a'), file('shared/b')];
  assert.equal(await state({ files: shared, reviews: [approve('ann')] }), 'success');
});

test('last matching line wins', async () => {
  const codeowners = '/audio/ @ann\n/audio/dsp/ @cat';
  const files = [file('audio/dsp/eq.cs')];
  assert.equal(await state({ files, reviews: [approve('ann')] }, { codeowners }), 'pending');
  assert.equal(await state({ files, reviews: [approve('cat')] }, { codeowners }), 'success');
});

test('approvals that do not count', async () => {
  assert.equal(await state({ reviews: [approve('cat')] }), 'pending'); // owns something else
  assert.equal(await state({ reviews: [approve('passer-by')] }), 'pending');
  assert.equal(await state({ user: { login: 'ann' }, reviews: [approve('ann')] }), 'pending'); // own
  assert.equal(await state({ reviews: [approve('ann')] }, { permissions: { ann: 'read' } }), 'pending'); // revoked
  assert.equal(await state({ reviews: [approve('ann')] }, { permissions: { ann: 'none' } }), 'pending');
  assert.equal(await state({ reviews: [approve('ann'), dismissed('ann')] }), 'pending');
});

test('approvals survive later commits and comments', async () => {
  const w = world({ pulls: [pullOf(1, { reviews: [approve('ann')] })] });
  await w.go();
  Object.assign(w.state.pulls[0], { head: { sha: 'sha2' } });
  w.state.pulls[0].reviews.push(comment('ann'));
  await w.go();
  assert.equal(w.of(2).state, 'success');
});

test('a newly touched group needs its own approval', async () => {
  const w = world({ pulls: [pullOf(1, { reviews: [approve('ann')] })] });
  await w.go();
  assert.equal(w.of().state, 'success');
  w.state.pulls[0].head = { sha: 'sha2' };
  w.state.pulls[0].files.push(file('ui/window.cs', 'added'));
  await w.go();
  assert.equal(w.of(2).state, 'pending');
});

test('change requests block while they stand', async () => {
  assert.equal(await state({ reviews: [approve('ann'), request('ann')] }), 'failure');
  assert.equal(await state({ reviews: [request('ann'), approve('ann')] }), 'success');
  assert.equal(await state({ reviews: [request('ann'), comment('ann'), approve('ben')] }), 'failure');
  assert.equal(await state({ reviews: [approve('boss'), request('cat')] }), 'failure'); // any writer, over the owner
  assert.equal(await state({ reviews: [request('cat'), dismissed('cat'), approve('ann')] }), 'success');
  assert.equal(await state({ reviews: [request('passer-by'), approve('ann')] }), 'success'); // no write access
});

test('renamed and deleted files need the owners of where they were', async () => {
  const reviews = [approve('ann')];
  assert.equal(await state({ reviews, files: [file('audio/x', 'renamed', 'ui/x')] }), 'pending');
  assert.equal(await state({ reviews, files: [file('ui/x', 'renamed', 'audio/x')] }), 'pending');
  assert.equal(await state({ reviews, files: [file('ui/x', 'removed')] }), 'pending');
  assert.equal(await state({ reviews, files: [file('audio/x', 'removed')] }), 'success');
});

test('a pull request cannot name its own approvers: CODEOWNERS comes from the base branch', async () => {
  const w = world({
    pulls: [pullOf(1, { files: [file('.github/CODEOWNERS')], reviews: [approve('ann')] })],
  });
  await w.go();
  assert.equal(w.of().state, 'pending');
  assert.deepEqual([...new Set(w.state.refs)], ['tip of heads/master']);
});

test('only pull requests into the default branch are judged', async () => {
  const w = world({ pulls: [pullOf(1, { base: { ref: 'stacked' } })] });
  await w.go();
  assert.equal(w.state.posted, 0);
});

test('a stacked pull request is judged by where its stack ends up', async () => {
  const stacked = (number, target) => pullOf(number, { base: { ref: 'lower' }, stack: { base: { ref: target } } });
  const w = world({ pulls: [stacked(1, 'master'), stacked(2, 'release')] });
  await w.go();
  assert.equal(w.of(1).state, 'pending');
  assert.equal(w.of(2), undefined);
  assert.deepEqual([...new Set(w.state.refs)], ['tip of heads/master']); // not of the branch below
  await w.assign();
  assert.deepEqual(w.state.requests.map(([number]) => number), [1]);
});

test('pull requests sharing a commit share the worst result', async () => {
  const shared = { head: { sha: 'same' } };
  const w = world({
    pulls: [pullOf(1, { ...shared, user: { login: 'boss' } }), pullOf(2, shared)],
  });
  await w.go();
  assert.equal(w.state.posted, 1);
  assert.equal(w.state.statuses.same[0].state, 'pending');
  assert.match(w.state.statuses.same[0].description, /^#2: /);
  assert.equal(combine([{ number: 1, state: 'failure', description: 'f' }, { number: 2, state: 'error', description: 'e' }])
    .state, 'error');
  assert.equal(combine([{ number: 1, state: 'pending', description: 'x'.repeat(200) }]).description.length, 140);
});

test('nothing is posted twice, and another account\'s status does not stand in for ours', async () => {
  const w = world();
  await w.go();
  await w.go();
  assert.equal(w.state.posted, 1);
  w.state.statuses.sha1.unshift({ context: 'Maintainer review', state: 'success', creator: { login: 'someone' } });
  await w.go();
  assert.equal(w.state.posted, 1); // ours is unchanged
  w.state.statuses.sha1 = w.state.statuses.sha1.slice(0, 1);
  await w.go();
  assert.equal(w.state.posted, 2);
});

test('an unreadable review, file list, permission or CODEOWNERS replaces an earlier success with error', async () => {
  for (const broken of ['listReviews', 'listFiles', 'permission', 'getContent', 'get']) {
    const w = world({ pulls: [pullOf(1, { reviews: [approve('ann')] }), pullOf(2, { user: { login: 'boss' } })] });
    await w.go();
    assert.equal(w.of().state, 'success');
    w.state.fail[broken] = 500;
    await w.go();
    assert.equal(w.of().state, 'error', broken);
    assert.equal(w.of(2).state, 'success', 'the others are still judged');
    assert.ok(w.state.failed);
  }
});

test('an incomplete file list or a head that moved is never a success', async () => {
  const reviews = [approve('ann')];
  const incomplete = await judge({ reviews, changedFiles: 3001 });
  assert.equal(incomplete.state, 'error');
  assert.match(incomplete.description, /incomplete/);
  assert.equal(await state({ reviews, later: { head: { sha: 'pushed' } } }), 'error');
  assert.equal(await state({ reviews, later: { base: { ref: 'other' } } }), 'error');
});

test('when the pull requests cannot be listed, the commit of the event is marked', async () => {
  for (const payload of [{ pull_request: { head: { sha: 'sha1' } } }, { workflow_run: { head_sha: 'sha1' } }]) {
    const w = world();
    w.state.fail.list = 500;
    await assert.rejects(w.go(payload));
    assert.equal(w.of().state, 'error');
  }
});

test('a failing comparison still posts, and a refused post fails the run', async () => {
  const w = world();
  w.state.fail.listStatuses = 500;
  await w.go();
  assert.equal(w.state.posted, 1);
  w.state.fail.createCommitStatus = 422;
  await w.go();
  assert.ok(w.state.failed);
});

// ---------------------------------------------------------------------------------------------------------------------
// Assignment

test('reviewer selection: fewest reviewers, then least busy, then by name', () => {
  const pick = (groups, load = {}, touched = []) =>
    selectReviewers(groups, { load: new Map(Object.entries(load)), touched: new Set(touched) });
  assert.deepEqual(pick([['ann', 'ben'], ['ann', 'cat']]), ['ann']);
  assert.deepEqual(pick([['ann', 'ben']], { ann: 2, ben: 1 }), ['ben']);
  assert.deepEqual(pick([['ben', 'ann']]), ['ann']);
  assert.deepEqual(pick([['ann', 'ben'], ['cat']]), ['ann', 'cat']);
  assert.deepEqual(pick([['ann', 'ben'], ['cat']], {}, ['ben']), ['cat']);
  assert.deepEqual(pick([[]]), []);
});

test('assignment asks once, and not again after a removal', async () => {
  const w = world({ pulls: [pullOf(1, { files: [file('audio/a'), file('ui/b')] })] });
  await w.assign();
  assert.deepEqual(w.state.requests, [[1, 'ann', 'cat']]);
  await w.assign();
  w.state.pulls[0].requested_reviewers = []; // removed by a person
  w.state.pulls[0].events.push({ event: 'review_request_removed', requested_reviewer: { login: 'ann' } });
  await w.assign();
  assert.equal(w.state.requests.length, 1);
  assert.equal(w.state.failed, null);
});

test('assignment leaves covered groups and unwanted pull requests alone', async () => {
  const quiet = [
    { requested_reviewers: [{ login: 'Ben' }] }, // asked by hand, or by GitHub
    { reviews: [approve('ann')] },
    { reviews: [comment('ben')] },
    { reviews: [request('cat')] },
    { user: { login: 'boss' } },
    { draft: true },
    { base: { ref: 'stacked' } },
  ];
  for (const over of quiet) {
    const w = world({ pulls: [pullOf(1, over)] });
    await w.assign();
    assert.deepEqual(w.state.requests, [], JSON.stringify(over));
  }
});

test('assignment prefers the less busy owner, skips the author, and falls back to the repository owner', async () => {
  const busy = world({ pulls: [pullOf(1), pullOf(2, { requested_reviewers: [{ login: 'ann' }] })] });
  await busy.assign();
  assert.deepEqual(busy.state.requests, [[1, 'ben']]);
  const own = world({ pulls: [pullOf(1, { user: { login: 'ann' } })] });
  await own.assign();
  assert.deepEqual(own.state.requests, [[1, 'ben']]);
  const unowned = world({ codeowners: null });
  await unowned.assign();
  assert.deepEqual(unowned.state.requests, [[1, 'boss']]);
});

test('a refused request fails the assignment only; the status does not depend on it', async () => {
  const w = world();
  w.state.fail.requestReviewers = 422;
  await w.assign();
  assert.ok(w.state.failed);
  assert.equal(w.state.posted, 0);
});

// ---------------------------------------------------------------------------------------------------------------------
// This repository

test('this repository\'s CODEOWNERS is valid and keeps the automation with its owner', () => {
  const { rules, errors } = parseCodeowners(fs.readFileSync(path.join(__dirname, '..', 'CODEOWNERS'), 'utf8'));
  assert.deepEqual(errors, []);
  for (const file_ of ['README.md', '.github/CODEOWNERS', '.github/workflows/maintainer-review.yml',
    '.github/scripts/codeowner-review.js']) {
    assert.deepEqual(ownersOf(rules, file_), ['@zimavi'], file_);
  }
  assert.equal(rules.at(-1).pattern, '/.github/');
});
