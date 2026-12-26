# Why we landed on `using`

```csharp
using (Row(id: order.Id).Gap(8))
{
    Text(order.Name).Grow();
    Button("Open", OpenCommand(order.Id));
}
```

`using` round a row looks odd the first time. It did to us too, and before the first release we set out to get rid of
it. We built the alternatives and measured them, and each one cost something we cared about more than a keyword.

## The two things we wouldn't give up

**A page is plain code.** Most desktop frameworks build their controls once and keep them, so changing a text takes a
binding, an `if` becomes a visibility setting and a loop becomes a list with a template. We didn't want any of that.
`Render()` describes the whole window from your state and runs again after a change, so an `if` is an `if`, a list is
a `foreach`, and the window can't drift from your data.

**A steady frame allocates nothing.** `Render()` can run on every frame, 240 times a second on a fast screen. Whatever
it allocates, the garbage collector has to stop and clean up, and that can cost you a frame. "Hardly anything" is hard
to test and easy to lose, so the rule is 0 bytes, and our tests fail on the first one.

Either one alone is easy. Together they need something C# doesn't have: a way to hand a block of code to a method for
free. In some languages the compiler can paste the block straight into the call. In C# it becomes an object.

## How we tried to replace it

**We tried lambdas first**, because `Row(() => { ... })` is what most people expect. A lambda that uses the page's
state is a new object on every render: 48 bytes, or 80 when it uses a loop's item. A page of 100 containers would
allocate roughly 5 to 8 KB on every render. With NativeAOT, .NET 11 gives the same numbers as .NET 10.

**Then children as arguments**, `Row().Children(Text(...), Button(...))`. It allocates nothing and reads well for a
small row. But an argument can't hold a loop, an `if` block or a local, so each needed a stand-in, and we were back to
not writing plain code.

**Then no keyword at all:** `Row();` with an ordinary block under it. It's the best looking of them all. But C# sees
no link between the row and the block, so a source generator has to work out where the row ends. In our prototype,
text added after the row by a helper method landed inside it, with no warning. A layout that's silently wrong is worse
than an extra word.

**Last, we went back to lambdas and compiled them away.** A build step of ours turned each one into a direct call, and
a test page went from 1,376 bytes a render to 0. This was the closest we came. We dropped it because the program that
ran was no longer quite the one you'd written. We'd rather you saw a `using` than wondered what our build had done to
your code.

## Why we stopped looking

| | Costs you |
|---|---|
| Lambdas | memory on every render |
| Children as arguments | loops, `if`s and locals inside a row |
| A plain block | knowing which row a child is in |
| Lambdas, compiled away | knowing what code runs |
| **`using`** | **a word on each container** |

A word was the cheapest thing on the list. It's also the one with nothing to explain: `using` already means open
something, work in it, close it at the brace. `Row()` opens the row, the compiler closes it, even on an early
`return`, and a container is a struct, so there's nothing to clean up.

We worried most about `using` inside `using` inside `using`, so we counted. The Gallery, our largest sample, has 811
containers: 78% sit one or two deep in their method, and none is deeper than four.

So read `using` as a scoped body: what's in the braces is in the container. Leave it out and the build tells you
([CUSHTY009](reference.md#analyzers-mistakes-found-as-you-type)). If C# ever lets a method take a block for free,
we'll look again.
