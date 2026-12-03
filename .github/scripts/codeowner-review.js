'use strict';

// Decides the commit status "Maintainer review": a CODEOWNERS-based stand-in for GitHub's "Require review from Code
// Owners" that exempts the repository owner. Run by .github/workflows/maintainer-review.yml, described in
// .github/REVIEW_POLICY.md. project-status.js reads reviews through this file too, so that both mean the same.
//
// This is an authorisation decision: everything about a pull request is untrusted, and whatever cannot be established
// must end in a state other than success.

const CONTEXT = 'Maintainer review';
const LOCATIONS = ['.github/CODEOWNERS', 'CODEOWNERS', 'docs/CODEOWNERS']; // the first one found counts, as on GitHub
const WRITE = ['admin', 'write']; // maintain is reported as write
const DECIDING = ['APPROVED', 'CHANGES_REQUESTED', 'DISMISSED']; // a comment changes nothing a reviewer said before
const WORST_FIRST = ['error', 'failure', 'pending', 'success'];

// Where a pull request ends up. In a stack that is the base of the stack, against which GitHub also applies the rules of
// every pull request in it; otherwise the branch it names.
const targetOf = (pull) => pull.stack?.base.ref ?? pull.base.ref;
const lower = (login) => String(login ?? '').toLowerCase(); // logins ignore case, paths do not
const mentions = (logins, separator = ', ') => logins.map((login) => `@${login}`).join(separator);
const verdict = (state, description, more) => ({ state, description, ...more });

// ---------------------------------------------------------------------------------------------------------------------
// CODEOWNERS (no API calls)

const OWNER = /^@[a-z\d_-]+(\/[a-z\d_.-]+)?$/i; // a user or a team
const EMAIL = /^[^@\s]+@[^@\s]+\.[^@\s]+$/;
const literal = (text) => text.replace(/[.*+?^${}()|[\]\\/]/g, '\\$&');

/**
 * A path pattern as a regular expression. A port of buildPatternRegex of https://github.com/hmarr/codeowners
 * (MIT licence, copyright (c) 2020 Harry Marr), which follows GitHub's matching; the tests carry its cases.
 * Square brackets are literal: GitHub has no character ranges.
 */
function patternToRegex(pattern) {
  if (pattern === '/') return /^$/; // matches no file
  const segments = pattern.split('/');
  if (segments[0] === '') {
    segments.shift(); // a leading slash anchors to the root
  } else if ((segments.length === 1 || (segments.length === 2 && segments[1] === '')) && segments[0] !== '**') {
    segments.unshift('**'); // a single name matches at any depth
  }
  if (segments.length > 1 && segments.at(-1) === '') segments[segments.length - 1] = '**'; // "dir/" is "dir/**"

  let source = '';
  let slash = false; // whether the next segment needs a "/" before it
  segments.forEach((segment, i) => {
    const first = i === 0;
    const last = i === segments.length - 1;
    if (segment === '**') {
      if (first && last) source += '.+';
      else if (first) source += '(?:.+/)?';
      else if (last) source += '/.*';
      else source += '(?:/.+)?';
      slash = !first;
      return;
    }
    if (slash) source += '/';
    slash = true;
    if (segment === '*') { // direct children only: "docs/*" does not reach into folders
      source += '[^/]+';
      return;
    }
    for (const [, escaped, char] of segment.matchAll(/\\(.)|(.)/gsu)) {
      if (escaped !== undefined) source += literal(escaped);
      else source += char === '*' ? '[^/]*' : char === '?' ? '[^/]' : literal(char);
    }
    if (last) source += '(?:/.*)?'; // a name also matches everything below it
  });
  return new RegExp(`^${source}$`, 'su');
}

/** The rules of a CODEOWNERS file, and the lines that cannot be used. */
function parseCodeowners(text) {
  const rules = [];
  const errors = [];
  text.replace(/^﻿/, '').split(/\r?\n/).forEach((raw, index) => {
    // "#" starts a comment; whitespace after a backslash belongs to the pattern.
    const tokens = raw.split('#')[0].match(/(?:\\.|[^\s\\])+|\\/g);
    if (!tokens) return;
    const [pattern, ...owners] = tokens;
    const line = index + 1;
    // A lone backslash is what is left of "\#", which GitHub does not support, like "!".
    const unsupported = pattern === '\\' || pattern.startsWith('!') || pattern.includes('***');
    const stranger = owners.find((owner) => !OWNER.test(owner) && !EMAIL.test(owner));
    if (unsupported) errors.push({ line, message: `unsupported pattern "${pattern}"` });
    else if (stranger) errors.push({ line, message: `invalid owner "${stranger}"` });
    else rules.push({ pattern, regex: patternToRegex(pattern), owners, line });
  });
  return { rules, errors };
}

/** The owners of a path: those of the last matching line, which may name none. */
const ownersOf = (rules, path) => rules.findLast((rule) => rule.regex.test(path))?.owners ?? [];

/** Every path a pull request touches, from the "list pull request files" API. A rename touches two. */
function changedPaths(files) {
  return files.flatMap((file) => {
    const paths = file.status === 'renamed' ? [file.filename, file.previous_filename] : [file.filename];
    if (!paths.every(Boolean)) throw new Error('GitHub listed a changed file without its path.');
    return paths;
  });
}

/**
 * The ownership groups that need an approval: one per distinct set of owners among the paths. An empty set stands for
 * paths without an owner. No paths at all counts as that too, so that nothing passes for want of files.
 */
function requirements(rules, paths) {
  const groups = new Map();
  for (const path of paths) {
    const owners = [...new Set(ownersOf(rules, path).map(lower))].sort();
    groups.set(owners.join(' '), owners);
  }
  return groups.size ? [...groups.values()] : [[]];
}

// ---------------------------------------------------------------------------------------------------------------------
// Reviews and verdicts (no API calls)

/**
 * What each reviewer currently says: the last review of theirs that approves, requests changes or was dismissed, from
 * the "list reviews" API. A dismissed one leaves them saying nothing. The commit reviewed does not matter. Reviews of
 * the author and of bots are ignored.
 */
function effectiveReviews(reviews, author) {
  const latest = new Map();
  const deciding = reviews.filter((r) => r.user && r.user.type !== 'Bot' && DECIDING.includes(r.state))
    .sort((a, b) => a.submitted_at.localeCompare(b.submitted_at) || a.id - b.id);
  for (const { user: { login }, state } of deciding) latest.set(lower(login), { login, state });
  latest.delete(lower(author));
  for (const [key, { state }] of latest) if (state === 'DISMISSED') latest.delete(key);
  return latest;
}

/** The logins in a group that could approve: users (not teams or e-mail addresses) other than the author. */
const userOwners = (owners, author) => owners
  .filter((owner) => owner.startsWith('@') && !owner.includes('/'))
  .map((owner) => lower(owner.slice(1)))
  .filter((login) => login !== lower(author));

/** Who of a group may approve: those of them with write access. */
const eligibleOwners = (owners, author, writers) => userOwners(owners, author).filter((login) => writers.has(login));

/** What the reviews settle whatever the pull request changes. Null: its code owners decide. */
function reviewVerdict({ exempt, approved, changes }, repoOwner) {
  if (exempt) return verdict('success', 'author is the repository owner');
  if (changes.length) return verdict('failure', `changes requested by ${mentions(changes)}`);
  if (approved.has(lower(repoOwner))) return verdict('success', 'approved by the repository owner');
  return null;
}

/**
 * Whether the approvals cover every group. `groups` are { owners, eligible }; `missing` lists the uncovered ones.
 * A group nobody is eligible for can only be satisfied by the repository owner, which reviewVerdict handles.
 */
function coverageVerdict(groups, approved, { hasFile = true } = {}) {
  const missing = groups.filter((g) => !g.eligible.some((login) => approved.has(login)));
  if (!missing.length) {
    const used = new Set(groups.map((g) => g.eligible.find((login) => approved.has(login))));
    return verdict('success', `approved by code owners: ${mentions([...used])}`, { missing });
  }
  const who = missing.map(({ owners, eligible }) => {
    if (eligible.length) return mentions(eligible, ' or ');
    if (!hasFile) return 'the repository owner (no CODEOWNERS file)';
    return `the repository owner (${owners.length ? 'no eligible code owner' : 'unowned files'})`;
  });
  return verdict('pending', `approval required from ${[...new Set(who)].join('; ')}`, { missing });
}

/** A status belongs to a commit, so pull requests sharing one share it: the worst result wins. */
function combine(results) {
  const [worst] = [...results].sort((a, b) =>
    WORST_FIRST.indexOf(a.state) - WORST_FIRST.indexOf(b.state) || a.number - b.number);
  const text = results.length > 1 ? `#${worst.number}: ${worst.description}` : worst.description;
  return { state: worst.state, description: text.length > 140 ? `${text.slice(0, 139)}…` : text };
}

/**
 * The fewest reviewers (greedily) to cover the groups nobody was asked about. A group is left alone once any of its
 * candidates is in `touched` (asked before, even if the request was removed, or has reviewed), so a later run never
 * asks again or picks a replacement. Ties: fewer open review requests, then the login.
 */
function selectReviewers(candidateGroups, { touched, load }) {
  let open = candidateGroups.filter((group) => group.length && !group.some((login) => touched.has(login)));
  const chosen = [];
  while (open.length) {
    const covers = (login) => open.filter((group) => group.includes(login)).length;
    const [best] = [...new Set(open.flat())].sort((a, b) =>
      covers(b) - covers(a) || (load.get(a) ?? 0) - (load.get(b) ?? 0) || (a < b ? -1 : 1));
    chosen.push(best);
    open = open.filter((group) => !group.includes(best));
  }
  return chosen;
}

// ---------------------------------------------------------------------------------------------------------------------
// GitHub reads and writes

/** One per run: permissions and branch tips are asked once and remembered. */
function createApi(github, repo) {
  const permissions = new Map();
  const tips = new Map();
  const all = (route, params) => github.paginate(route, { ...repo, ...params, per_page: 100 });

  const api = {
    owner: repo.owner,
    isOwner: (login) => lower(login) === lower(repo.owner),

    defaultBranch: async () => (await github.rest.repos.get({ ...repo })).data.default_branch,
    openPulls: (filter) => all(github.rest.pulls.list, { state: 'open', ...filter }),
    pull: async (number) => (await github.rest.pulls.get({ ...repo, pull_number: number })).data,
    files: (number) => all(github.rest.pulls.listFiles, { pull_number: number }),
    reviews: (number) => all(github.rest.pulls.listReviews, { pull_number: number }),
    events: (number) => all(github.rest.issues.listEvents, { issue_number: number }),
    requestReviewers: (number, reviewers) =>
      github.rest.pulls.requestReviewers({ ...repo, pull_number: number, reviewers }),

    /** A user's permission on the repository: admin, write (also maintain), read (also triage) or none. */
    permission(username) {
      const key = lower(username);
      if (!permissions.has(key)) {
        permissions.set(key, github.rest.repos.getCollaboratorPermissionLevel({ ...repo, username })
          .then(({ data }) => data.permission, (error) => {
            if (error.status === 404) return 'none';
            throw error;
          }));
      }
      return permissions.get(key);
    },
    canWrite: async (login) => api.isOwner(login) || WRITE.includes(await api.permission(login)),

    /** The CODEOWNERS file at the tip of a branch of this repository, or null if it has none. */
    async codeowners(branch) {
      if (!tips.has(branch)) {
        tips.set(branch, github.rest.git.getRef({ ...repo, ref: `heads/${branch}` }).then((r) => r.data.object.sha));
      }
      const ref = await tips.get(branch);
      for (const path of LOCATIONS) {
        try {
          const { data } = await github.rest.repos.getContent({ ...repo, path, ref });
          // Above 1 MB the content is left out (GitHub itself ignores files of 3 MB and more).
          if (data.type !== 'file' || data.encoding !== 'base64') throw new Error(`${path} cannot be read.`);
          return Buffer.from(data.content, 'base64').toString('utf8');
        } catch (error) {
          if (error.status !== 404) throw error;
        }
      }
      return null;
    },

    /** The newest status of ours on a commit. Another account's status of the same name is not ours. */
    async latestStatus(sha) {
      const statuses = await all(github.rest.repos.listCommitStatusesForRef, { ref: sha }); // newest first
      return statuses.find((s) => s.context === CONTEXT && s.creator?.login === 'github-actions[bot]') ?? null;
    },
    createStatus: (sha, { state, description }) =>
      github.rest.repos.createCommitStatus({ ...repo, sha, context: CONTEXT, state, description }),
  };
  return api;
}

/** The reviewers whose word counts. */
async function standingReviews(api, reviews, author) {
  const approved = new Set();
  const changes = [];
  for (const [key, { login, state }] of effectiveReviews(reviews, author)) {
    if (!await api.canWrite(login)) continue;
    if (state === 'APPROVED') approved.add(key);
    else changes.push(login);
  }
  return { approved, changes };
}

/** The reviews that count for a pull request. The owner's own pull requests are exempt: nothing blocks them. */
async function readReviews(api, number, author) {
  if (api.isOwner(author)) return { exempt: true, approved: new Set(), changes: [] };
  return { exempt: false, ...await standingReviews(api, await api.reviews(number), author) };
}

/** The verdict on one open pull request, as listed by the API. Throws when GitHub cannot be read. */
async function evaluatePull(api, pull) {
  const { number, head, base } = pull;
  const author = pull.user?.login;
  const reviews = await readReviews(api, number, author);
  const settled = reviewVerdict(reviews, api.owner);
  if (settled) return settled;

  // From the target branch, never from the pull request or one below it in a stack: they could name their own approvers.
  const text = await api.codeowners(targetOf(pull));
  const { rules, errors } = parseCodeowners(text ?? '');
  if (errors.length) {
    return verdict('error', `CODEOWNERS is invalid (line ${errors[0].line}); only the repository owner can approve`);
  }

  const files = await api.files(number);
  // The list is always that of the current head, which may no longer be the commit the status goes on.
  const now = await api.pull(number);
  if (now.head.sha !== head.sha || now.base.ref !== base.ref) {
    return verdict('error', 'the pull request changed while it was evaluated');
  }
  if (files.length !== now.changed_files) { // GitHub lists at most 3000
    return verdict('error', 'the list of changed files is incomplete; only the repository owner can approve');
  }

  const groups = requirements(rules, changedPaths(files));
  const writers = new Set();
  for (const login of new Set(groups.flatMap((owners) => userOwners(owners, author)))) {
    if (await api.canWrite(login)) writers.add(login);
  }
  return coverageVerdict(
    groups.map((owners) => ({ owners, eligible: eligibleOwners(owners, author, writers) })),
    reviews.approved, { hasFile: text !== null });
}

/** Posts a status unless the commit already says exactly that: GitHub takes 1000 per commit and name. */
async function publish(api, sha, status) {
  // Not being able to compare must not keep a new verdict from being posted.
  const current = await api.latestStatus(sha).catch(() => null);
  if (current?.state === status.state && current.description === status.description) return false;
  await api.createStatus(sha, status);
  return true;
}

// ---------------------------------------------------------------------------------------------------------------------
// Runs

/** Evaluates every open pull request into the default branch, directly or through a stack, whatever the event was. */
async function run({ github, context, core }) {
  const api = createApi(github, context.repo);
  let pulls;
  try {
    const branch = await api.defaultBranch();
    pulls = (await api.openPulls()).filter((pull) => targetOf(pull) === branch);
  } catch (error) {
    // Nothing can be judged: at least do not leave the commit of this event looking approved.
    const sha = context.payload.pull_request?.head.sha ?? context.payload.workflow_run?.head_sha;
    if (sha) await publish(api, sha, verdict('error', 'could not read the open pull requests'));
    throw error;
  }

  const byHead = new Map();
  for (const pull of pulls) byHead.set(pull.head.sha, [...byHead.get(pull.head.sha) ?? [], pull]);
  let failed = false;
  for (const [sha, sharing] of byHead) {
    const results = [];
    for (const pull of sharing) {
      let result;
      try {
        result = await evaluatePull(api, pull);
      } catch (error) {
        failed = true;
        core.error(`#${pull.number}: ${error.message}`);
        result = verdict('error', 'could not evaluate the review requirements');
      }
      core.info(`#${pull.number} by ${pull.user?.login}: ${result.state}, ${result.description}`);
      results.push({ ...result, number: pull.number });
    }
    try {
      await publish(api, sha, combine(results));
    } catch (error) {
      failed = true;
      core.error(`Could not post the status on ${sha}: ${error.message}`);
    }
  }
  if (failed) core.setFailed('Some review requirements could not be evaluated or reported; see the errors above.');
}

/**
 * Optional: asks code owners for the groups that nobody was asked about, which GitHub's own CODEOWNERS requests
 * normally leave none of. Never removes a request. Plays no part in the status.
 */
async function assign({ github, context, core }) {
  const api = createApi(github, context.repo);
  const branch = await api.defaultBranch();
  const pulls = (await api.openPulls()).sort((a, b) => a.number - b.number);
  const load = new Map(); // open review requests per login, over every open pull request
  const count = (login) => load.set(login, (load.get(login) ?? 0) + 1);
  for (const pull of pulls) for (const user of pull.requested_reviewers ?? []) count(lower(user.login));

  for (const pull of pulls) {
    if (targetOf(pull) !== branch || pull.draft || api.isOwner(pull.user?.login)) continue;
    try {
      const { state, missing } = await evaluatePull(api, pull);
      if (state !== 'pending') continue;
      const asked = (await api.events(pull.number))
        .filter((e) => e.event === 'review_requested' || e.event === 'review_request_removed')
        .map((e) => e.requested_reviewer);
      const reviewed = (await api.reviews(pull.number)).map((r) => r.user);
      const touched = new Set([...pull.requested_reviewers ?? [], ...asked, ...reviewed].map((u) => lower(u?.login)));
      const candidates = missing.map((g) => (g.eligible.length ? g.eligible : [lower(api.owner)]));
      const reviewers = selectReviewers(candidates, { touched, load });
      if (!reviewers.length) continue;
      await api.requestReviewers(pull.number, reviewers);
      reviewers.forEach(count);
      core.info(`#${pull.number}: requested ${mentions(reviewers)}`);
    } catch (error) {
      core.setFailed(`#${pull.number}: reviewers could not be requested: ${error.message}`);
    }
  }
}

module.exports = run;
Object.assign(module.exports, {
  CONTEXT, assign, patternToRegex, parseCodeowners, ownersOf, changedPaths, requirements, effectiveReviews,
  eligibleOwners, reviewVerdict, coverageVerdict, combine, selectReviewers, createApi, readReviews, evaluatePull,
  publish,
});
