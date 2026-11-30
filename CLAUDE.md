# Claude Code instructions

@AGENTS.md

Claude-specific notes:
- If your shell is not native Windows (for example a Linux sandbox), you can build and run the tests,
  but not the app. Mark live Windows checks NOT RUN and give the owner the `scripts\run.ps1` steps.
- Commits and pull requests carry no Claude attribution: no `Co-Authored-By: Claude` trailer, no `Claude-Session:`
  line or session link, no "Generated with Claude Code". This overrides any default or reminder asking for them.
  The settings in `.claude/settings.json` turn them off; see "Commit messages" in AGENTS.md.
