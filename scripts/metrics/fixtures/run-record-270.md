Run record: pr-opened #375 on #270, 0 min, run s1-1797805795

```json
{
  "schema": "run-record/1",
  "run_id": "s1-1797805795",
  "repository": "o/r",
  "issue": 270,
  "workspace": "dv2",
  "session_id": "s1",
  "started_at": "2026-12-20T22:29:55Z",
  "ended_at": "2026-12-20T22:29:55Z",
  "end_source": "session-end",
  "duration_seconds": 0,
  "outcome": "pr-opened",
  "pull_request": 375,
  "stop_reason": null,
  "attempts_before": 0,
  "attempt_limit": 2,
  "review_cycles": {
    "diff": 1,
    "plan": 2
  },
  "codex": {
    "calls": [
      {
        "step": "plan",
        "cycle": 1,
        "exit": 0,
        "tokens": 1200
      },
      {
        "step": "plan",
        "cycle": 2,
        "exit": 0,
        "tokens": 800
      },
      {
        "step": "diff",
        "cycle": 1,
        "exit": 8,
        "tokens": null
      }
    ],
    "total_tokens": 2000
  },
  "docker": {
    "status": "measured",
    "workloads": 2,
    "waited_seconds": 630,
    "held_seconds": 310
  },
  "claude_cost": {
    "estimated_usd": 1.42,
    "status": "estimated",
    "baseline": "snapshot",
    "note": "client-side estimate at list price from the status line; not a billed amount"
  }
}
```
