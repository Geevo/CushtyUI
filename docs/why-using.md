# Why `using`?

```csharp
using (Column().Gap(8))
{
    foreach (Order order in _orders)
    {
        using (Row(id: order.Id).Gap(8))
        {
            Text(order.Name).Grow();
            Button("Open", OpenCommand(order.Id));
        }
    }
}
```

`Row()` opens a row, and what you write next goes inside it. Something has to close it, and `using` is C#'s own way
to say "do this when the block ends". It allocates nothing, any C# works inside it, and a `return` halfway still
closes the row.

We wanted something shorter too. This is what we tried, measured with NativeAOT on .NET 10 and 11.

## Lambdas

```csharp
Row(() =>
{
    Text(order.Name).Grow();
    Button("Open", OpenCommand(order.Id));
});
```

The nicest to read, but each one that uses your page's state is a new object: 48 bytes a container, 80 for a row
that uses its loop's item, on every render. An `Action` kept in a field is free, but moves the row's content away
from the row and can't see the loop's item.

A build step can take the lambdas out of the compiled code, and our prototype of one did get to 0 bytes. But then what
runs isn't quite what you wrote, and we'd rather not edit your code behind your back.

## Children as arguments

```csharp
Row(id: order.Id).Gap(8).Children(
    Text(order.Name).Grow(),
    Button("Open", OpenCommand(order.Id)));
```

This allocates nothing and suits a small row. But arguments can't hold an `if` block, a loop or a local, so real
pages needed a second way to nest, and deep ones ended in `)));`.

## A plain block

```csharp
Row(id: order.Id).Gap(8);
{
    Text(order.Name).Grow();
    Button("Open", OpenCommand(order.Id));
}
```

This allocates nothing and reads well. But those braces mean nothing to C#, so a source generator has to work out
where the row ends. In our prototype, text added after a row by a local function, a lambda or a helper in another
class landed inside the row, with no warning.

## Where we landed

| | Allocates nothing | Any C# inside | C# knows where it ends |
|---|---|---|---|
| **`using`** | Yes | Yes | Yes |
| Lambdas | No | Yes | Yes |
| Children as arguments | Yes | No | Yes |
| A plain block | Yes | Yes | No |

`using` is a little more to type, and the only one that does all three. Leave it out by mistake and the build warns
you ([GPUCS009](reference.md#analyzers-mistakes-found-as-you-type)).
