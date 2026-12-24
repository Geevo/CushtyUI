# `using` is a container's body

Read each `using` as a scoped body: what's in the braces is in the container.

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

- **The braces are the layout.** `Row()` opens the row, the closing brace closes it, and the page nests as the window
  does.
- **Any C# goes inside.** Loops, `if`s, locals and an early `return` all work as they do anywhere else.
- **It allocates nothing.** A container is a struct, so its body costs 0 bytes.

It's C#'s own scope statement, used for what it does: open something, work in it, close it at the brace.

## What else we tried

Measured with NativeAOT; .NET 10 and 11 gave the same numbers.

### Lambdas

```csharp
Row(() =>
{
    Text(order.Name).Grow();
    Button("Open", OpenCommand(order.Id));
});
```

Each one that uses your page's state is a new object: 48 bytes a container, 80 for a row
that uses its loop's item, on every render. An `Action` kept in a field is free, but moves the row's content away
from the row and can't see the loop's item.

A build step can take the lambdas out of the compiled code, and our prototype of one did get to 0 bytes. But then what
runs isn't quite what you wrote, and we'd rather not edit your code behind your back.

### Children as arguments

```csharp
Row(id: order.Id).Gap(8).Children(
    Text(order.Name).Grow(),
    Button("Open", OpenCommand(order.Id)));
```

This allocates nothing and suits a small row. But arguments can't hold an `if` block, a loop or a local, so real
pages needed a second way to nest, and deep ones ended in `)));`.

### A plain block

```csharp
Row(id: order.Id).Gap(8);
{
    Text(order.Name).Grow();
    Button("Open", OpenCommand(order.Id));
}
```

This allocates nothing, but those braces mean nothing to C#, so a source generator has to work out
where the row ends. In our prototype, text added after a row by a local function, a lambda or a helper in another
class landed inside the row, with no warning.

## Side by side

| | Allocates nothing | Any C# inside | C# knows where it ends |
|---|---|---|---|
| **`using`** | Yes | Yes | Yes |
| Lambdas | No | Yes | Yes |
| Children as arguments | Yes | No | Yes |
| A plain block | Yes | Yes | No |

A container needs all three, and `using` has them. Leave the `using` out and the build tells you
([CUSHTY009](reference.md#analyzers-mistakes-found-as-you-type)).
