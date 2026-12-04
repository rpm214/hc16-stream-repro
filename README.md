# `@stream` never defers in v16, while `@defer` works — regression from 15.1.22

## Summary

On Hot Chocolate 16, a resolver returning `IAsyncEnumerable<T>` queried with `@stream`
is fully enumerated and returned as a single complete payload. No `pending`, no
`incremental`, no `completed` — `hasNext` never appears.

`@defer` on the **same server, same options, same transport, same process** works
correctly and produces proper incremental payloads.

The same `@stream` query works on 15.1.22.

## Environment

- Hot Chocolate `16.7.7` and `16.8.x` — both reproduce
- .NET `8.0` and `10.0` — both reproduce
- Last known good: `15.1.22` (on .NET 10)

## Reproduction

Complete project — `dotnet new web`, one package reference, 50 lines.

`StreamRepro.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="HotChocolate.AspNetCore" Version="16.7.7" />
  </ItemGroup>
</Project>
```

`Program.cs`:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5095");

builder.Services
    .AddGraphQLServer()
    .ModifyOptions(o =>
    {
        o.EnableDefer = true;
        o.EnableStream = true;
    })
    .AddQueryType<Query>();

var app = builder.Build();
app.MapGraphQL();
app.Run();

public class Query
{
    public async IAsyncEnumerable<Item> StreamProbe()
    {
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(250);
            yield return new Item { Key = i };
        }
    }

    public Product GetProduct() => new();
}

public sealed class Item
{
    public int Key { get; set; }
}

public sealed class Product
{
    public string Name => "Abc";

    public async Task<string> GetDescriptionAsync()
    {
        await Task.Delay(2000);
        return "Abc desc";
    }
}
```

Request, in both cases:

```
POST http://localhost:5095/graphql
Content-Type: application/json
Accept: multipart/mixed
```

## `@stream` — broken

```graphql
query { streamProbe @stream(initialCount: 1) { key } }
```

**Expected:** an initial payload with `pending` and `hasNext: true`, then `incremental`
entries, then `completed`.

**Actual** — one part, all 20 items, no `pending`, no `hasNext`, no `completed`:

```
---
Content-Type: application/json; charset=utf-8

{"data":{"streamProbe":[{"key":0},{"key":1}, ... ,{"key":19}]}}
-----
```

Response headers are otherwise correct:

```
Content-Type: multipart/mixed; boundary="-"
Transfer-Encoding: chunked
Vary: Accept
```

Elapsed time is ~5.2 s, matching 20 × 250 ms — so the iterator is enumerated in full,
then serialized as a single list.

## `@defer` — works, same server, same process, same headers

A different query, on a different field — but the same running server, the same schema
options, the same transport and the same `Accept` header as the `@stream` request above.

```graphql
query { product { name ... @defer { description } } }
```

With the same plain `Accept: multipart/mixed`, this returns the expected v0.2 shape:

```
---
Content-Type: application/json; charset=utf-8

{"data":{"product":{"name":"Abc"}},"pending":[{"id":"2","path":["product"]}],"hasNext":true}
---
Content-Type: application/json; charset=utf-8

{"incremental":[{"id":"2","data":{"description":"Abc desc"}}],"completed":[{"id":"2"}],"hasNext":false}
-----
```

And with `Accept: multipart/mixed; incrementalSpec=v0.1`, the v0.1 shape:

```
{"data":{"product":{"name":"Abc"}},"hasNext":true}
{"incremental":[{"data":{"description":"Abc desc"},"path":["product"]}],"hasNext":false}
```

So incremental delivery, both wire formats, and format negotiation all work correctly in
this build. The fault appears confined to `@stream`'s execution path.

## Version matrix

| | net8.0 | net10.0 |
|---|---|---|
| HC 15.1.22 | — | ✅ `@stream` works |
| HC 16.7.7 | ❌ | ❌ |
| HC 16.8.x | — | ❌ |

## Ruled out

- **Options not applied.** Setting `EnableStream = false` correctly produces
  *"The specified directive `stream` is not supported by the current schema."*
  With `true` the directive validates and the query succeeds — it just never defers.
- **Wire format.** Reproduces with a plain `Accept: multipart/mixed` and with
  `Accept: multipart/mixed; incrementalSpec=v0.1`. Both formats carry `hasNext`,
  so its absence is not a formatting artifact.
- **Transport.** Reproduces on `multipart/mixed` (one part) and `text/event-stream`
  (one `event: next`). `application/jsonl` returns **406 Not Acceptable**, consistent
  with the server having no stream to send.
- **Schema configuration.** The repro above is the whole configuration — no projections,
  filtering, sorting, authorization, cost options, error filters, diagnostic listeners,
  or request interceptors.
- **Source generator.** Reproduces with `AddQueryType<Query>()`; no
  `HotChocolate.Types.Analyzers`, no `[QueryType]`, no `AddTypes()`.
- **Runtime.** Reproduces on net8.0 and net10.0; 15.1.22 works on net10.0.
- **Incremental delivery generally.** `@defer` works in the same process.

## Possibly related

- #10166 — `@defer` on a `UsePaging` field hangs the incremental stream when a global
  field middleware is registered with `UseField` (v16 regression). Different trigger and
  different symptom (that one produces `pending`/`hasNext`, then stalls), but the same
  subsystem and also a 15 → 16 regression.
