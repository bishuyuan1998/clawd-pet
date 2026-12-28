# Clawd Pet

An ultra-lightweight, native Windows WPF desktop pet for **Claude Desktop** & **Claude Code** — zero Electron, zero Node.js hooks, zero external assets, single **46 KB** executable.

> 一款极致轻量的 Windows 原生 WPF **Claude 桌面小螃蟹**——零 Electron、零 Node 钩子、零外部图片资源，编译后单个可执行文件仅 **46 KB**。

---

## Why Native WPF?

| Metric | Electron Desktop Pets | **Clawd Pet (Native WPF)** |
| :--- | :--- | :--- |
| Processes | 6 – 8 Chromium processes | **1 single process** |
| Memory footprint | 600 – 900+ MB | **~50 – 155 MB** (incl. WPF/GPU surface) |
| Binary size | 150+ MB | **46 KB** |
| Claude hook injection | 15+ Node.js hooks | **0 hooks (non-invasive read-only)** |
| Build dependencies | Node, npm, Electron, Rust | **Built-in Windows `.NET Framework 4.x`** |

---

## Features

- **1:1 Pixel-Art Clawd**: Pure flat `#D87656` 12×8 pixel sprite drawn natively in WPF with breathing, blinking, working leg bounce, celebration double-hop, and cozy idle `zZz` sleep animation.
- **60fps Spring-Physics Drag**: Pick Clawd up anywhere on your desktop — smooth velocity-driven pendulum tilt (±22°), kicking legs while held, elastic squash-and-bounce landing, and persistent position in `%LocalAppData%\ClawdPet\config.json`.
- **Zero-Config Live Session Bubble**:
  - Automatically reads Claude Desktop / Claude Code's local session logs (`~/.claude/projects/<project>/<session-id>.jsonl` and `custom-title.json`) with read-only `FileShare.ReadWrite` (never locks Claude).
  - Stays completely invisible while idle — only appears when a task starts or when clicked.
  - Displays the **real conversation title**, a smoothly spinning 8-ray coral starburst, and a calm 5-second cadence shimmer (`Thinking` / `Running <Tool>` / live reply preview).
  - Hovering over the bubble reveals minimal circular `↩` (Follow up) and `↗` (Open Claude) buttons.
- **Inline Quick-Reply Composer & `Tab` Prompt Suggestion**:
  - Click Clawd (or the activity card) to open a sleek inline `Ask Claude…` / `Follow up` pill.
  - **Silent Zero-Mouse Delivery**: Uses standard Windows UI Automation (`ValuePattern` + `InvokePattern`) to write directly into Claude Desktop's `Prompt` box and click `Send` in the background — zero cursor hijacking, zero clipboard touching, zero window popping.
  - **Live Prompt Suggestion + `Tab` Accept**: Syncs the active Claude tab's title and live prompt suggestion right into the `Follow up` placeholder with a subtle `Tab` badge — press `Tab` (or click `Tab`) to accept into the input box, then `Enter` to send.
  - **Clean Latest-Line Summary**: Displays the final meaningful line of Claude's latest reply (stripping Markdown noise) rather than a truncated middle excerpt.
- **Coupled Lifecycle + Independent Hide**:
  - Stays visible on desktop even when Claude Desktop is minimized.
  - Auto-shows when Claude opens and auto-hides when Claude exits (`Follow Claude Lifecycle`, toggleable from tray).
  - Right-click Clawd → `Hide Clawd` to dismiss independently without closing Claude; summon back anytime from the system tray icon.
- **Optional Real-Time HTTP Status Endpoint**:
  - For users running a local Anthropic-compatible proxy/gateway, pass `--status-url http://127.0.0.1:<port>/clawd-status` (or set `CLAWD_PET_STATUS_URL` / `"statusUrl"` in `%LocalAppData%\ClawdPet\config.json`) for sub-second SSE streaming status. Falls back automatically to local `~/.claude/projects` monitoring.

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
| **Drag Clawd** | Move anywhere on desktop with pendulum tilt & drop bounce (position auto-saved) |
| **Right-click Clawd** | `Open Claude` / `Reset position` / `Hide Clawd` |
| **System Tray Icon** | `Show / Hide Clawd`, `Follow Claude Lifecycle`, `Start with Windows`, `Quit` |
| **Tab / Enter / Esc in Bubble** | Accept prompt suggestion / send silently to Claude / collapse bubble |

---

## Optional HTTP Status JSON Schema

If you supply `--status-url`, your endpoint should return HTTP `200` JSON:

```json
{
  "state": "thinking",
  "title": "Conversation title",
  "tool": "",
  "snippet": "",
  "suggestion": "",
  "elapsed_s": 4.2,
  "idle_s": 0.0,
  "req_id": 1
}
```

Supported `state` values: `idle`, `thinking`, `tool`, `writing`, `done`, `error`.

---

## License

[MIT](LICENSE)
