# Claude Code instructions

@AGENTS.md

Claude-specific notes:
- If your shell is not native Windows (for example a Linux sandbox), you can build and run the tests,
  but not the app. Mark live Windows checks NOT RUN and give the owner the `scripts\run.ps1` steps.
- Commits and pull requests carry no Claude attribution: no `Co-Authored-By: Claude` trailer, no `Claude-Session:`
  line or session link, no "Generated with Claude Code". This overrides any default or reminder asking for them.
  The settings in `.claude/settings.json` turn them off; see "Commit messages" in AGENTS.md.

## How to develop JARVIS (owner's permanent rules, 2026-12-26)

JARVIS is the owner's private assistant, not a commercial service. He wants progress on its intelligence and automation, not endless testing.

- Implement changes directly for production, deploy them, and verify them on the live server. If production has a problem, investigate and fix it there.
- No unnecessary sandboxes, mock systems or repeated rehearsals, and no time spent testing test scripts. Test in isolation only when it's genuinely needed to prevent data loss or a serious security problem.
- Use a few focused production checks of what changed. Don't retest unrelated features that haven't changed.
- Keep essential backups and a way to roll back.
- When done, remove temporary test containers, workflows, files, processes and databases.
- Commit and push only necessary production changes. Never commit or push temporary testing artifacts or secrets.

These rules decide how much to test. The hard limits in AGENTS.md still apply, and so does "no claim without a check".
