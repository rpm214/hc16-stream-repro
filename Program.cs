var builder = WebApplication.CreateBuilder(args);

// Fixed port so the curl/Postman commands in README.md work as written.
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
    // --- @stream probe -------------------------------------------------
    // Plain async iterator. No database, no DI, no middleware.
    // 20 items at 250ms apart => a working stream takes ~5 seconds
    // and delivers 20 separate payloads.
    public async IAsyncEnumerable<Item> StreamProbe()
    {
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(250);
            yield return new Item { Key = i };
        }
    }

    // --- @defer probe --------------------------------------------------
    // Same shape as the example in the HC 16 migration guide.
    // A working @defer sends { name } immediately, then { description }
    // ~2 seconds later as a second payload.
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