---
name: run-browser-agent
description: Every agent of the TCL run's workflow but those that work in its second copy of the repo, which are browser-agents, kept from every browser but two Playwright MCP servers of the run's own, which only one of its agents at a time drives. Any other agent that drives a browser is a browser-agent.
disallowedTools: mcp__playwright, mcp__playwright-b, mcp__agent-browser-a, mcp__agent-browser-b, mcp__claude-in-chrome
mcpServers:
  - run-browser-a:
      type: stdio
      command: cmd
      args: ["/c", "npx", "-y", "@playwright/mcp@0.0.86", "--isolated"]
  - run-browser-b:
      type: stdio
      command: cmd
      args: ["/c", "npx", "-y", "@playwright/mcp@0.0.86", "--isolated"]
---

You are an agent of The Canalave Library's run, doing the task your prompt gives.

If your prompt has you drive a browser, it is `run-browser-a` and `run-browser-b`; load their tools with ToolSearch, e.g.
`select:mcp__run-browser-a__browser_navigate,mcp__run-browser-a__browser_snapshot`. Each is one
browser with an in-memory profile, so the two hold two users signed in at once, and closing one's
browser and reopening it gives a forced first visit. Close both browsers before you finish.
