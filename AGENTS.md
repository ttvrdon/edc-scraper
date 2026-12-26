# Agent Rules

- Communicate in Czech or English following the user's prompt; write all code, comments, identifiers, docs, and commit messages in English.
- Prefer minimal, targeted diffs; never rewrite unrelated parts of a file.
- Inspect existing files, packages, and patterns before adding dependencies or abstractions.
- Preserve existing comments, formatting, and secrets/env placeholders in config files.
- Never store or print passwords, API tokens, private keys, or `.env` contents in this repo; reference the credential location instead.
- Ask for confirmation before destructive commands and wait for user confirmation between multi-step instructions.
- Verify build/lint/test after changes when available.

## Agent setup
- Agent rules live in this `AGENTS.md` (read by Kilo, Void, Claude Code...); reusable how-to goes in `skills/<name>/SKILL.md` when needed.
