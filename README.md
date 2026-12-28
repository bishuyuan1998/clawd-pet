# Clawd Pet

An ultra-lightweight, native Windows WPF desktop pet for **Claude Desktop** & **Claude Code** — zero Electron, zero Node.js hooks, zero external assets, single **66 KB** executable.

> 一款极致轻量的 Windows 原生 WPF **Claude 桌面小螃蟹**——零 Electron、零 Node 钩子、零外部图片资源，编译后单个可执行文件仅 **66 KB**。

---

## Why Native WPF?

| Metric | Electron Desktop Pets | **Clawd Pet (Native WPF)** |
| :--- | :--- | :--- |
| Processes | 6 – 8 Chromium processes | **1 single process** |
| Memory footprint | 600 – 900+ MB | **~50 – 155 MB** (incl. WPF/GPU surface) |
| Binary size | 150+ MB | **66 KB** |
| Claude hook injection | 15+ Node.js hooks | **0 hooks (non-invasive read-only)** |
| Build dependencies | Node, npm, Electron, Rust | **Built-in Windows `.NET Framework 4.x`** |

---

## Features

- **1:1 Pixel-Art Clawd**: Pure flat `#D87656` 12×8 pixel sprite drawn natively in WPF with breathing, blinking, working leg bounce, celebration double-hop, and cozy idle `zZz` sleep animation.
- **60fps Spring-Physics Drag & Strong Always-On-Top**:
  - Pick Clawd up anywhere on your desktop — smooth velocity-driven pendulum tilt (±22°), kicking legs while held, elastic squash-and-bounce landing, and persistent position in `%LocalAppData%\ClawdPet\config.json`.
  - Uses non-activating `SetWindowPos(HWND_TOPMOST, SWP_NOACTIVATE)` keep-alive so Clawd and its bubbles stay visible above other topmost overlay windows without ever stealing keyboard focus.
- **Multi-Task Notification Stack (Codex-Style Activity Deck)**:
  - **Single task**: Minimal liquid-glass dark activity pill with real conversation title, spinning 8-ray coral starburst, and calm 5-second cadence shimmer.
  - **Multiple concurrent / completed tasks**: Automatically collapses into a **peeking layered card deck** with a glassy count badge on Clawd's top-right shoulder (`2`, `3`, …).
  - **Expand & scroll**: Click the shoulder badge, click the stacked deck, or scroll mouse wheel up to expand into a vertical `8px`-gap card stack (up to 4 visible cards at once, wheel-scrollable when more). Click the `⌄` badge or scroll down to collapse.
  - **True turn-completion tracking**: Mid-turn `tool_use` steps keep spinning (`Running <Tool>`) instead of prematurely flashing a green checkmark between tool calls. Completed tasks stay ready for review until you click `↗` (open & mark read), `×` (dismiss), or send a follow-up.
- **Inline Quick-Reply Composer & `Tab` Prompt Suggestion**:
  - Click Clawd (or any card's `↩` button) to open an inline `Ask Claude…` / `Follow up` pill right inside that card.
  - **Silent Zero-Mouse Delivery**: Uses Windows UI Automation (`ValuePattern` + `InvokePattern` with composer-row geometry fallback and dispatch verification) to write directly into Claude Desktop's `Prompt` box and submit in the background — zero cursor hijacking, zero clipboard touching, zero window popping.
  - **Live Prompt Suggestion + `Tab` Accept**: Syncs the active Claude tab's live prompt suggestion into the `Follow up` placeholder with a subtle `Tab` badge — press `Tab` (or click `Tab`) to accept, then `Enter` to send.
- **Coupled Lifecycle + Independent Hide**:
  - Stays visible on desktop even when Claude Desktop is minimized.
  - Auto-shows when Claude opens and auto-hides when Claude exits (`Follow Claude Lifecycle`, toggleable from tray).
  - Right-click Clawd → `Hide Clawd` to dismiss independently without closing Claude; summon back anytime from the system tray icon.
- **Optional Real-Time HTTP Status Endpoint**:
  - Pass `--status-url http://127.0.0.1:<port>/clawd-status` (or set `CLAWD_PET_STATUS_URL` / `"statusUrl"` in `%LocalAppData%\ClawdPet\config.json`) for sub-second SSE streaming status (including optional `sessions[]` multi-task array). Falls back automatically to local `~/.claude/projects` monitoring.

---

## Build & Run (Zero SDK Required)

Windows 10 / 11 already includes the `.NET Framework 4.x` C# compiler (`csc.exe`). No Visual Studio, .NET SDK, or Node.js required:

```bat
git clone https://github.com/bishuyuan1998/clawd-pet.git
cd clawd-pet
build.bat
```

Run `dist\ClawdPet.exe` — Clawd appears in the bottom-right corner above the taskbar whenever Claude Desktop is running (or uncheck **Follow Claude Lifecycle** in the system tray to keep Clawd visible permanently).

---

## Controls

| Action | Behavior |
| :--- | :--- |
| **Click Clawd** | Toggle the inline `Ask Claude…` / `Follow up` reply pill |
| **Click Shoulder Badge (`2`/`⌄`) or Scroll Wheel** | Expand / scroll / collapse the multi-task notification stack |
| **Hover Card (`↩` / `↗` / `×`)** | Inline follow-up on that task / jump to that Claude tab (marks done task read) / dismiss |
| **Drag Clawd** | Move anywhere on desktop with pendulum tilt & drop bounce (position auto-saved) |
| **Right-click Clawd** | `Open Claude` / `Reset position` / `Hide Clawd` |
| **Tab / Enter / Esc in Bubble** | Accept prompt suggestion / send silently to Claude / collapse bubble |

---

## Optional HTTP Status JSON Schema

If you supply `--status-url`, your endpoint should return HTTP `200` JSON (single-session fields plus optional `sessions` array):

```json
{
  "state": "thinking",
  "title": "Conversation title",
  "tool": "",
  "snippet": "",
  "suggestion": "",
  "elapsed_s": 4.2,
  "idle_s": 0.0,
  "req_id": 1,
  "sessions": [
    {
      "skey": "session-a",
      "active": true,
      "state": "tool",
      "title": "Refactor auth module",
      "tool": "Bash",
      "snippet": "",
      "suggestion": "",
      "elapsed_s": 14.0,
      "idle_s": 0.0,
      "req_id": 12
    }
  ]
}
```

Supported `state` values: `idle`, `thinking`, `tool`, `writing`, `done`, `error`.

---

## License

[MIT](LICENSE)
