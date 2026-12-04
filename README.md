# Hot Chocolate 16 — `@stream` never defers

Minimal reproduction for a regression between Hot Chocolate **15.1.22** and **16.x**.

A resolver returning `IAsyncEnumerable<T>`, queried with `@stream`, is enumerated in full
and returned as a **single complete payload**. No `pending`, no `incremental`, no
`completed`; `hasNext` never appears.

`@defer` works correctly on the same running server, so incremental delivery itself is
healthy — the fault appears confined to `@stream`.

| | Result |
|---|---|
| `@defer` | ✅ defers correctly, both v0.1 and v0.2 wire formats |
| `@stream` | ❌ single payload, never defers |

---

## Versions

| | net8.0 | net10.0 |
|---|---|---|
| 15.1.22 | — | ✅ `@stream` works |
| 16.7.7 | ❌ | ❌ |
| 16.8.x | — | ❌ |

This repo is pinned to `16.7.7` / `net10.0`. Changing either reproduces the same way.

---

## Run

```
dotnet run
```

Listens on `http://localhost:5095` over plain HTTP, so there is no dev-certificate step.

The entire configuration is:

```csharp
builder.Services
    .AddGraphQLServer()
    .ModifyOptions(o =>
    {
        o.EnableDefer = true;
        o.EnableStream = true;
    })
    .AddQueryType<Query>();
```

No projections, filtering, sorting, authorization, cost options, error filters,
diagnostic listeners or request interceptors. No source generator — `AddQueryType<T>()`,
not `[QueryType]` + `AddTypes()`.

Both requests below use:

```
POST http://localhost:5095/graphql
Content-Type: application/json
Accept: multipart/mixed
```

---

## 1. `@stream` — broken

```graphql
query { streamProbe @stream(initialCount: 1) { key } }
```

```
curl -N -i -X POST http://localhost:5095/graphql \
  -H "Content-Type: application/json" \
  -H "Accept: multipart/mixed" \
  -d '{"query":"query { streamProbe @stream(initialCount: 1) { key } }"}'
```

`streamProbe` yields 20 items, 250 ms apart.

**Expected:** an initial payload with `pending` and `hasNext: true`, then `incremental`
entries as items are produced, then `completed`.

**Actual** — one part, all 20 items, no `pending`, no `hasNext`, no `completed`:

```
---
Content-Type: application/json; charset=utf-8

{"data":{"streamProbe":[{"key":0},{"key":1}, ... ,{"key":19}]}}
-----
```

Response headers are correct:

```
Content-Type: multipart/mixed; boundary="-"
Transfer-Encoding: chunked
Vary: Accept
```

Elapsed time is ~5.2 s, matching 20 × 250 ms — the iterator is enumerated in full, then
serialized as a single list.

---

## 2. `@defer` — works (control)

A different query on a different field, but the same running server, the same schema
options, the same transport and the same `Accept` header.

```graphql
query { product { name ... @defer { description } } }
```

```
curl -N -i -X POST http://localhost:5095/graphql \
  -H "Content-Type: application/json" \
  -H "Accept: multipart/mixed" \
  -d '{"query":"query { product { name ... @defer { description } } }"}'
```

`description` takes 2 s to resolve.

**Actual** — two payloads, correct v0.2 shape, arriving 2 s apart:

```
---
Content-Type: application/json; charset=utf-8

{"data":{"product":{"name":"Abc"}},"pending":[{"id":"2","path":["product"]}],"hasNext":true}
---
Content-Type: application/json; charset=utf-8

{"incremental":[{"id":"2","data":{"description":"Abc desc"}}],"completed":[{"id":"2"}],"hasNext":false}
-----
```

With `Accept: multipart/mixed; incrementalSpec=v0.1`, the same query correctly returns the
v0.1 shape:

```
{"data":{"product":{"name":"Abc"}},"hasNext":true}
{"incremental":[{"data":{"description":"Abc desc"},"path":["product"]}],"hasNext":false}
```

---

## Ruled out

- **Options not applied.** Setting `EnableStream = false` correctly produces
  *"The specified directive `stream` is not supported by the current schema."* With `true`
  the directive validates and the query succeeds — it just never defers.
- **Wire format.** Reproduces with a plain `Accept: multipart/mixed` and with
  `incrementalSpec=v0.1`. Both formats carry `hasNext`, so its absence is not a
  formatting artifact.
- **Transport.** Reproduces on `multipart/mixed` (one part) and `text/event-stream`
  (one `event: next`). `application/jsonl` returns **406 Not Acceptable**, consistent with
  the server having no stream to send.
- **Schema configuration.** The configuration above is the whole of it.
- **Source generator.** Reproduces with `AddQueryType<Query>()`; no
  `HotChocolate.Types.Analyzers`, no `[QueryType]`, no `AddTypes()`.
- **Runtime.** Reproduces on net8.0 and net10.0; 15.1.22 works on net10.0.
- **Incremental delivery generally.** `@defer` works in the same process.

---

## Possibly related

[#10166](https://github.com/ChilliCream/graphql-platform/issues/10166) — `@defer` on a
`UsePaging` field hangs the incremental stream when a global field middleware is
registered with `UseField` (v16 regression). Different trigger and different symptom
(that one emits `pending`/`hasNext`, then stalls), but the same subsystem and also a
15 → 16 regression.

---

## Notes for Windows / PowerShell

`curl` in PowerShell is an alias for `Invoke-WebRequest` — use `curl.exe`. PowerShell also
rewrites backslash-escaped quotes before `curl.exe` sees them, so put the body in a file
and pass `-d "@body.json"`. Write that file without a BOM (`Set-Content -Encoding ascii`),
or the server rejects it with `Invalid JSON document` (HC0012).
