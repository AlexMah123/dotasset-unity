# DotAsset for Unity

Headless and in-editor asset operations for scripts and AI agents: export, create, edit, migrate and audit Unity assets through one command line, `Scripts~/dotasset.py`.

Open `Window > DotAsset` for the queue state and run logs, and its **Copy dotasset.py** button to put the wrapper at the project root.

With nobody at the machine, `dotasset.py --launch` opens the project in the editor, `--open-scene <path>` opens scenes in it, and `--quit` closes it again (only an editor this caller started).

With `com.unity.pipeline` 0.9 or later installed, the Unity CLI reaches the same runs: `unity command dotasset run --name <RunName> --args "..."`.

The wrapper needs Python 3.8+. For an agent: copy `Documentation~/SKILL.md` to `.claude/skills/dotasset/`, or run `dotasset.py --mcp` as an MCP server.

Documentation: `Documentation~/AI-Guide.md` in this package. To start a game with it, from an empty folder to a first build: `Documentation~/Game-Start.md`.
