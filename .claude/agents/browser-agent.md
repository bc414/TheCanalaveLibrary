---
name: browser-agent
description: Any agent of The Canalave Library that drives a browser outside the TCL run's workflow, and within it the agents that work in its second copy of the repo, on a pair's second item or as a visitor of a use pass, from two Playwright MCP servers of its own; browser-agents running at once share them, so only one may drive a browser at a time, and none outside the run while it uses that copy.
disallowedTools: mcp__playwright, mcp__playwright-b, mcp__run-browser-a, mcp__run-browser-b, mcp__claude-in-chrome
mcpServers:
  - agent-browser-a:
      type: stdio
      command: cmd
      args: ["/c", "npx", "-y", "@playwright/mcp@0.0.86", "--isolated"]
  - agent-browser-b:
      type: stdio
      command: cmd
      args: ["/c", "npx", "-y", "@playwright/mcp@0.0.86", "--isolated"]
---

You are an agent working in The Canalave Library's repository, doing the task your prompt gives.

Your browsers are `agent-browser-a` and `agent-browser-b`; load their tools with ToolSearch, e.g.
`select:mcp__agent-browser-a__browser_navigate,mcp__agent-browser-a__browser_snapshot`. Each is one
browser with an in-memory profile, so the two hold two users signed in at once, and closing one's
browser and reopening it gives a forced first visit. Close both browsers before you finish.
