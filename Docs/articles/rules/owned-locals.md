<div class="article">

# Locals That the Method Owns

A local that holds a container, such as a list or a task, is the method's own if nothing else can hold the same container. Only such a local may be [returned](returning-containers.md), [moved from](moves-of-containers.md#moving-a-container), and read as a new container at [its last use](last-use.md#locals-that-hold-a-container). This page gives the test.

### At a Glance

| A local that | Stays the method's own? |
|---|---|
| Was assigned only new values: what the method created or got from a call of checked code | Yes, to start with |
| Has members called on it with new arguments, such as `list.Add(myLock.Enter())` | Yes |
| Is passed to a parameter of exactly its own type, not `[Kept]` (a local of guards only) | Yes |
| Is used through a view in one go, such as `CollectionsMarshal.AsSpan(list)[0].Dispose()` | Yes |
| Is given a stored container or value, or passed to anything else | No |
| Has a view or another name of it kept in a variable | No, except at its last use |
| Has the value of an assignment of it used, as in `bag.Add(list = Make())` | As the local used at that place, after the assignment |
| Is used after a `return` or a `yield return` of it, before it is assigned anew | No, there: the caller or the consumer holds it |
| Can be yielded again on a path from a `yield return` of it, before it is assigned anew | No |

The test names what is allowed, not what is forbidden. A catalogue of what ends ownership always misses a way: a marked collection that keeps the list (`bag.Add(list)`), a helper that hands its argument back, a `params` parameter, a stored view.

## What Any Local May Do

Every value that is assigned to the local must be new. Then only these uses keep it the method's own:

| Use | Condition |
|---|---|
| A member is called on it, even with `?.` | Its arguments bring in nothing stored, and it hands out no reference, no view and no container of containers |
| An element or an indexer of it is assigned a new value, or read by value | |
| It is enumerated by a `foreach` with a by-value variable | |
| It is tested for null, or with a pattern that reads members which are not containers | |
| It is returned, or moved with <xref:Singulink.CodeAnalysis.NonCopyable.Move*?displayProperty=nameWithType> | |

An index from the end and a range are calls of an indexer or a `Slice`, and of `Count` or `Length` where they need the length. Each is judged as the member written out, so `list[^1]` is the same use as `list[list.Count - 1]`, and `ring[1..]` as `ring.Slice(1, ring.Count - 1)`. Where the written-out form ends the local being the method's own, the range ends it too, and the message names the same member:

```cs
var list = new List<LockGuard>();
int id = list[^1].Id;                         // OK: an element read by value, as 'list[list.Count - 1].Id'
return list;                                  // OK: still the method's own
```

#### Arguments That Bring In Nothing Stored

An argument brings in nothing stored if its type carries no non-copyable type, if it is a new value of exactly the element type, or if it goes to a `[MovedFrom]` parameter:

```cs
var list = new List<LockGuard>();
list.Add(myLock.Enter());                     // OK: a new guard of exactly the element type
list.Add(NonCopyable.Move(ref _guard));       // OK: a moved value is new
return list;                                  // OK: the method's own
```

None of these qualifies, new or not: a delegate, an object that implements an interface over the element type, or an array or a span of the element type. Through any of them, code can push a stored container in.

#### Locals That Hold Containers of Containers

For a local that holds containers of containers, such as a `Bag<Task<LockGuard>>`, a `List<List<LockGuard>>` or a `Task<LockGuard>[]`, the table above is the whole list. Passing the local to another method in any way ends its ownership. Such a local can take in a stored container by more routes than can be named:

```cs
var tasks = new List<Task<LockGuard>>();
tasks.Add(myLock.EnterAsync());               // OK: a new task
tasks.Add(_pending);                          // a stored task goes in
return tasks;                                 // SCA1031
```

## What a Local of Guards May Also Do

A local that holds guards directly, such as a `List<LockGuard>` or a `LockGuard[]`, may be used in a few more ways. A stored guard cannot get into it without a warning for the copy, so these uses cannot bring one in.

#### Passing It to a Method That Only Uses It

It may be passed by value to a parameter that is declared with the local's own type and is not `[Kept]`. The method, local function or delegate must return no reference, no view and no ref struct, and must not be `[return: Borrowed]`:

```cs
var list = new List<LockGuard>();
Fill(list);                                   // OK: Fill(List<LockGuard>) only uses it
return list;                                  // OK: still the method's own
```

Passing it to any other parameter ends its ownership:

```cs
var list = new List<LockGuard>();
Inspect(list);                                // a parameter of another type
return list;                                  // SCA1031
```

| Passed to | Why it ends the local |
|---|---|
| A parameter whose type is a type parameter, marked or not, as in `bag.Add(list)` | It is [assumed to keep](keeping-containers.md) what it is given |
| A parameter whose declared type mentions a type parameter that is not marked | The code behind it is not checked: `ArrayPool<T>.Return(T[])` keeps the array |
| A parameter of another type, such as an interface | It is not the local's own type |
| An implicit `params` collection, a user-defined conversion or operator, an interpolated-string handler | These are other code |
| A call that hands out a view of the local, even through an `out` parameter | The view can outlive the call |

#### Using Parts of It in Place

An element of an array may be used in place, and a field of the object may be read, used in place or assigned a new value:

```cs
var guards = new LockGuard[2];
guards[0] = myLock.Enter();                   // OK: a new value into an element
guards[0].Dispose();                          // OK: an element used in place
return guards;                                // OK
```

Pinning it with `fixed`, the whole array or an element of it, passes it to nothing either. The pointer is not followed: see [Pointers](not-covered.md#pointers).

```cs
var guards = new LockGuard[2];
fixed (LockGuard* first = guards)             // OK: pinned in place
    first->Dispose();
return guards;                                // OK
```

#### Views Used in One Go

A view of it may be made and used in one go. A view that is put into a variable, passed on or returned ends its ownership:

```cs
CollectionsMarshal.AsSpan(list)[0].Dispose(); // OK: a view used in one go
return list;                                  // OK

var span = CollectionsMarshal.AsSpan(list);   // a view in a variable
return list;                                  // SCA1031
```

#### Awaiting

A task may be awaited.

## Value of an Assignment

The value of an assignment of the local, with `=` or `??=`, is the container that the local holds from then on. Where the code uses that value, it is a use of the local at that place, after the assignment. So each of these is judged as the two statements written out:

```cs
List<LockGuard> list;
bag.Add(list = new List<LockGuard>());        // as 'list = new List<LockGuard>(); bag.Add(list);'
return list;                                  // SCA1031: the bag keeps the list
```

The same goes for the value as the receiver of a member, as an argument, in a variable, a tuple, a collection, an object initializer, a conditional or a `??`, and for a `return` or a `yield return` of it. A use that keeps the local its own written out keeps it its own here too, such as `(list = Make()).Add(myLock.Enter())` and `while ((list = Make()).Count == 0)`. An assignment that is a statement of its own is no such use. Where the code uses the value of a deconstruction that assigns the local, as in `var pair = ((list, n) = (Make(), 1));`, the local is not the method's own: the tuple can take its container anywhere.

```cs
List<LockGuard> list;
yield return list = new List<LockGuard>();    // OK: the consumer gets the new list
var mine = NonCopyable.Move(ref list);        // SCA1033: the consumer holds the list as well
```

## Container Under Another Name

Some members on the [symbol list](symbol-list-format.md) hand back the same container in another form: a view that is no ref struct, or the container as another type, such as `task.WaitAsync(timeout)`, `completion.Task` or `guards.AsMemory()`. Using that result on the spot is fine:

```cs
var task = myLock.EnterAsync();
bool done = task.WaitAsync(timeout).IsCompleted;  // OK: used where it is made
LockGuard held = await task.WaitAsync(timeout);   // OK: used where it is made, at the last use
```

Keeping the result anywhere means that the local is no longer the method's own, whatever the local holds, because whatever holds the result holds the container too:

```cs
var task = myLock.EnterAsync();
var waiting = task.WaitAsync(timeout);        // 'task' is no longer the method's own...
LockGuard held = await task;                  // SCA1030: ...so this reads from a stored task
```

This does not apply at the last use of the local, since the local is not used afterwards. The result takes the local's place, and is as new as the local was:

```cs
var task = myLock.EnterAsync();
return task.WaitAsync(timeout);               // OK: the last use, so the result takes the local's place
```

```cs
var task = myLock.EnterAsync();
var waiting = task.WaitAsync(timeout);        // the last use of 'task'
LockGuard held = await waiting;               // OK: 'waiting' took the place of 'task'
```

## Members That the Compiler Calls

For some uses, the compiler calls a member that takes the local as a parameter, and that member is other code that the local is passed to. Such a member is an extension `GetAwaiter`, an extension property in a pattern, or the constructor of an interpolated-string handler that a call passes its argument on to. If the member keeps what it is given, the local is no longer the method's own:

```cs
// With: public static TaskAwaiter<LockGuard> GetAwaiter([Kept] this List<LockGuard> list)
var list = new List<LockGuard>();
LockGuard g = await list;                     // the extension GetAwaiter keeps 'list'
return list;                                  // SCA1031: the GetAwaiter that the await calls kept it
```

## After the Local Is Handed Out

A `finally` runs after a `return` has handed the local to the caller, so there the caller holds the container as well. In such a `finally`, the local is not the method's own until it is assigned a new container. A by-value read of an element, a `foreach`, `.Result` and an `await` read from a stored container (SCA1030), and a move takes a container that something else holds (SCA1033):

```cs
var list = new List<LockGuard> { myLock.Enter() };
try { return list; }                          // OK: the caller gets the list
finally { LockGuard g = list[^1]; }           // SCA1030: a copy of the guard that the caller gets
```

The hand-off takes place where the `return` evaluates the local, not where the statement ends. What the `return` evaluates after the local runs with the container in what it returns, so the read of the element in `return (list, list[0]);` is a copy. The order of evaluation decides: in `return (list[0], list);` the element is read before the hand-off, as any earlier use is. The same goes for a `yield return`, in a nested tuple, a conditional or a `switch` expression, and for a task in `return (task, await task);`.

```cs
var list = new List<LockGuard> { myLock.Enter() };
return (list, list[0]);                       // SCA1030: the tuple holds the list and a copy of its guard
```

The analyzer follows the paths of the method to tell which uses run after the hand-off. A use runs after it where the code can reach the use from the `return` without assigning the local anew on the way. The path of a `return` runs through every `finally` that it passes, from the innermost outwards, and then leaves the method:

- **Every `finally` that the `return` passes through counts,** in nested `try` statements, in a loop, through a `catch`, and in a lambda or a local function. So does a `finally` that the code also reaches without the `return`, and a `catch` inside that `finally`.
- **A `return` that passes the local on counts as well,** such as `return choose ? list : null;`.
- **The right operand of `??` does not run after the hand-off.** In `return list ?? Make();` it runs only where `list` is null, and a local that is null holds no container to hand out.
- **What only reads a member that is no container stays fine there,** such as `list.Count`.
- **A `catch` and the code after the `try` statement do not run after the `return`.** The clauses that the compiler adds for a `using` declaration or a `lock` around the `return` run no code that the method writes.
- **An assignment of a new container ends the hand-off** on the paths that go through it. Where the `finally` assigns the local on one branch only, a use after the branch still holds what the caller holds.

```cs
try { return list; }
finally
{
    list = new List<LockGuard> { myLock.Enter() };
    LockGuard g = list[0];                    // OK: the list that the 'finally' made
    g.Dispose();
}
```

An iterator goes on after it has yielded the local, which its consumer then holds. A use of the local that the code can reach from the `yield return` without assigning the local anew is not the method's own: it is no last use, and a move of the local gets SCA1033. That path runs on to whatever comes next, around a loop as well, and through every `finally` around the `yield return`, which runs where the consumer stops:

```cs
var list = new List<LockGuard> { myLock.Enter() };
yield return list;                            // OK: the consumer gets the list
var mine = NonCopyable.Move(ref list);        // SCA1033: the consumer holds the list as well
```

An exception on a path from a `return` or a `yield return` goes to the clauses of the `try` statements around it, the innermost first, and a `catch` runs only for an exception from inside its own `try`. An exception filter runs before the `finally` clauses between the exception and the filter. A `catch` with a filter runs where its filter gives true, and a `catch` with no filter that takes every exception, such as `catch { }` or `catch (Exception)`, ends the way of the exception.

On the path of a `yield return`, every operation that runs while the local holds what was handed out can throw, in a `try` block, a `catch` and a `finally` alike. An exception that the code of a `finally` throws leaves it for the clauses further out, with the local as it is, and skips the code after the `try` statement. So an inner `finally` that assigns the local anew leaves a `finally` or a `catch` further out with what the consumer holds, also where the consumer stops. The value of the assignment is such code: in `list = new List<LockGuard> { myLock.Enter() };` the call can throw before the local is assigned.

```cs
var list = new List<LockGuard> { myLock.Enter() };

try
{
    try { yield return list; }                // OK: the consumer gets the list
    finally { list = new List<LockGuard> { myLock.Enter() }; }
}
finally
{
    var mine = NonCopyable.Move(ref list);    // SCA1033: 'myLock.Enter()' can throw before 'list' is assigned
}
```

An assignment of a constant to the local, such as `list = null;`, cannot throw. Where it is the first thing that a `finally` runs, nothing in that `finally` runs while the local holds what was handed out, and an empty `finally` runs nothing at all:

```cs
try
{
    try { yield return list; }                // OK: the consumer gets the list
    finally { list = null; }
}
finally
{
    var mine = NonCopyable.Move(ref list);    // OK: the inner 'finally' assigns 'list' before anything can throw
}
```

On the path of a `return`, an exception that a `finally` throws abandons the `return`, so the caller never gets the container, and the path ends there. The clauses that the compiler adds for a `using`, a `lock` or a `foreach` run no code that the method writes, and an exception from them is not followed.

A move that no such path reaches takes a container that only the method holds. That keeps a common batching iterator clean:

```cs
var batch = new List<LockGuard>();

foreach (var item in items)
{
    batch.Add(item.Lock.Enter());

    if (batch.Count == size)
    {
        yield return NonCopyable.Move(ref batch);   // OK: 'batch' itself is yielded only after the loop
        batch = new List<LockGuard>();
    }
}

if (batch.Count > 0)
    yield return batch;                       // OK: nothing uses 'batch' after this
```

A value of a non-copyable type that a `finally` uses after its `return` is a copy at the `return` (SCA1016): see [Returned Variables](last-use.md#returned-variables).

#### Yielding the Local Again

A `yield return` of the local that the code can reach from a `yield return` of it, without assigning the local anew, hands the consumer the same container a second time. The local is then not the method's own, and every `yield return` of it gets SCA1031. The path runs around a loop of any kind: a `for` or a `while`, a `goto` back, a `goto case`, and a `goto` in a `catch` that an exception after the `yield return` runs.

```cs
var list = new List<LockGuard> { myLock.Enter() };
int i = 0;
top:
yield return list;                            // SCA1031: the consumer gets the list twice
if (++i < 2) goto top;
```

A local that no path yields again before it is assigned anew is handed out once each time. That covers a loop that assigns the local after each `yield return`, a `do { ... } while (false);`, whose constant condition never goes round, and two branches of which only one runs:

```cs
var list = new List<LockGuard> { myLock.Enter() };

for (int i = 0; i < count; i++)
{
    yield return list;                        // OK: every pass yields another list
    list = new List<LockGuard> { myLock.Enter() };
}
```

## Owning Is Not Being New

The extra uses of a local of guards keep it the method's own, so it may be returned or moved. They do not keep it a new container for a by-value read at its [last use](last-use.md), which allows fewer uses:

```cs
var list = new List<LockGuard>();
Fill(list);
return list[0];                               // SCA1030: the method's own, but no longer new
```

</div>
