# ADR-0016: The repository is public

- **Status:** Accepted
- **Date:** 2026-12-27
- **Author:** Ethan

## Context

The Overview kept this as an open decision: a private repository, "which keeps family names and any Windows sounds out of public view", or a public one. The repository went public in October 2026, when Build Plan 1.6 set up CI, but nothing recorded why.

The reason was 1.6's Done when, "a failing test blocks the merge". On GitHub that takes a ruleset on main, and GitHub Free gives rulesets to public repositories only.

## Decision

The repository stays public, and nothing goes in it that we wouldn't put on the internet.

- **Main keeps its ruleset.** Every change goes through a pull request, which can't merge until CI passes (GIT-1).
- **The family's names stay out, except mine.** Code, tests, docs, issues, pull requests and screenshots say Dad, Mom or Grandma, or use a made-up name.
- **The store's data, its secrets and Windows' sounds stay out,** as GIT-6 and SEC-1 already say.

## Alternatives

- **Private, on GitHub Free.** A name or a sound that slipped in would stay out of view. But with no ruleset, a red pull request could be merged by mistake. CI would also have a monthly allowance, where it's free for a public repository on GitHub's standard runners.
- **Private, on GitHub Pro.** It has rulesets too, but it's a paid plan, and Rewind costs $0 in licenses and usage.

## Consequences

- **Making it private later hides nothing that was ever pushed,** since anyone may have a copy. A secret that gets in is replaced, not only deleted.
- **No check finds a name.** `.gitignore` keeps the sound files out, but a name in a test, an issue or a screenshot is for its author and the review to catch.
- **A snag from movie night becomes a public issue,** so it says what happened, not who it happened to.
- **Anyone may use the code,** under the repository's MIT license.
