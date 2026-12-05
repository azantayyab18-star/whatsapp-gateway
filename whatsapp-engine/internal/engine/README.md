# internal/engine

Two interchangeable session managers behind the same method surface (see
`api.manager`). `cmd/server/main.go` picks one with `ENGINE_MODE`.

- `RealManager` (`real_manager.go`): production, whatsmeow-backed. It holds one
  persisted session per UUID instance. `session.go` defines the `session`
  interface (the slice of `*whatsmeow.Client` it uses) and the SQLite-backed
  `sessionStore`. `media.go` covers JID parsing, the SSRF-safe media fetcher
  and media-kind selection. `real_manager_test.go` drives `RealManager`
  through a fake session, with no network or phone.
- `Manager` (`manager.go`): an in-memory simulation for deterministic
  wire-contract tests (`ENGINE_MODE=simulated`). Only it implements the
  `simulator` interface that enables the `/simulate-*` routes.

## Events

Both managers expose a single engine-wide FIFO queue (`DequeueEvents`),
served as `GET /internal/events`. `RealManager` fills it from whatsmeow
message events (bounded at 10,000; the oldest is dropped when full).

`DequeueEvents` removes what it returns: it is in memory only, not
replayable. That is deliberate, because the engine is not the durable half of
the system. The .NET side persists each event (idempotently, by message id)
as soon as it receives it.