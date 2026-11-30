<div class="article">

# Read-only References and Temporary Copies

The compiler does not let a member change a value behind a read-only reference. It runs a member that is not `readonly` on a copy instead, and what the member changes is lost: a `Dispose` through `in` releases a copy and leaves the caller's guard held. This page gives the rules for read-only references and for the other copies that the compiler makes by itself.

### At a Glance

| Copy | Where you get the warning | ID |
|---|---|---|
| A member that is not `readonly`, used through a read-only reference | At the receiver | SCA1006 |
| A temporary copy that the compiler makes for `?.`, a pattern or a concatenation | Where a member that is not `readonly` runs on it, or a part of it is kept | SCA1003 or SCA1001 |
| What a member on the symbol list hands out of a stored collection | Where a member that is not `readonly` runs on it, a by-value receiver of an extension block or an operator gets it, it is kept, or a value that carries a non-copyable type comes out of it | SCA1030 |
| An argument for an `in` or `ref readonly` parameter that is not a variable | At the argument, if the value is stored and the callee is not known to only read it, or a value that carries a non-copyable type comes out of the call | SCA1003 or SCA1030 |
| A `?:`, a `switch` expression, a `??` or a conversion by value over a stored value | Where a member runs on the result | SCA1006 |
| A pattern that matches a copy | Where a member that is not `readonly` runs in it | SCA1003 |

## Read-only References

```cs
void Close(in LockGuard guard) => guard.Dispose();   // SCA1006: disposes a copy

// through the 'in' parameter:
bool isHeld = guard.IsHeld;                          // OK if the getter is readonly
```

A reference is read-only when it is:

- an `in` or `ref readonly` parameter, a `ref readonly` local or return, or a `ref readonly` field;
- a `readonly` field, except in a constructor or an `init` accessor of its own type, where it is a variable;
- `this` in a `readonly` member or a member of a `readonly struct`, and a parameter of a primary constructor that such a member uses;
- a field of any of these, at any depth.

#### Members That the Compiler Calls

The members that the compiler calls count too: `GetEnumerator` for a `foreach`, `GetAwaiter` for `await`, and the length, the indexer and `Slice` for an index or a range (`buffer[^1]`, `buffer[1..^1]`). The analyzer judges a `foreach` as it would judge a call of `GetEnumerator` written out at the same place, so the two agree for every kind of read-only reference.

For a value of a marked type parameter, every member gets a warning, since the compiler cannot know which of them are `readonly`. That includes the `GetEnumerator` that a `foreach` calls through an interface that the type parameter is constrained to.

Make the member `readonly`, or reach the value through a reference that is not read-only.

## Temporary Copies

In a few places, the compiler also copies a stored value before it looks into it:

- the value of a nullable, for `?.` and for a pattern;
- a value in a box, for a pattern;
- a value in a string concatenation.

Such a **temporary copy** gets a warning only when a member that is not `readonly` runs on it, or when a pattern keeps a part of it in a variable. A copy that is only read through fields and `readonly` members does no harm:

```cs
bool? isHeld = maybe?.IsHeld;                // OK if 'IsHeld' is readonly; SCA1003 if it is not
if (maybe is { Count: > 0 }) { }             // OK: reads a field
if (box is LockGuard { IsHeld: true }) { }   // OK if 'IsHeld' is readonly; SCA1001 if it is not
string text = "held by " + guard;            // OK if 'ToString' is readonly or not overridden
(flag ? first : second).Dispose();           // SCA1006: a conditional by value is a copy of one of them
(kind switch { 0 => _read, _ => _write }).Dispose();   // SCA1006: so is a 'switch' expression
(_maybe ?? throw new InvalidOperationException()).Dispose();   // SCA1006: and a '??'
((LockGuard)_maybe).Dispose();               // SCA1006: the cast unwraps a copy out of the nullable
if (_buffer is [var first, ..]) { }          // OK if the length and the indexer are readonly; SCA1003 if they are not
```

#### What a Member on the Symbol List Hands Out

What a member on the [symbol list](symbol-list-format.md) hands out of a stored collection is a temporary copy like the others. An index from the end (`_leases[^1]`) and a range call the same members as an index and `Slice` written out, and get the same judgment. Reading a field of the copy or running a `readonly` member on it is fine. Keeping it, running a member that is not `readonly` on it, or taking a non-copyable value out of it gets a warning:

```cs
int id = _leases[i].Id;                              // OK: reads a field of the copy
int last = _leases[^1].Id;                           // OK: so does an index from the end
if (stack.Peek().IsHeld) { }                         // OK if 'IsHeld' is readonly: the copy that 'Peek' hands out is only read
_leases[i].Dispose();                                // SCA1030: disposes the copy that the indexer hands out
LockGuard g = _pending.GetAwaiter().GetResult();     // SCA1030: the stored task still holds the result
```

**A member of an extension block that takes its receiver by value is given the copy.** It can dispose the copy or keep it, whatever it returns. A receiver that the block takes by `in` or `ref readonly` only reads the copy, and so do a member that the symbol list marks `borrows` and an `in` or `ref readonly` parameter of checked code, the receiver of a classic extension method included (see [Arguments for In Parameters](#arguments-for-in-parameters)). Used in place on a stored value, as in `_array[i].Release()`, the member gets a copy of the stored value itself (SCA1003).

Here `Release` is a member of `extension(Lease lease)`, `Width` of `extension(in Lease lease)`, and `Look` a method that takes `in Lease`:

```cs
_leases[i].Release();                                // SCA1030: the copy goes to the receiver of 'Release'
_leases[^1].Release();                               // SCA1030: so does the copy that an index from the end hands out
int width = _leases[^1].Width;                       // OK: an 'in' receiver only reads the copy
int looked = Look(_leases[^1]);                      // OK: so does an 'in' parameter
```

**A temporary that is made out of the copy is judged in its place.** A `?:`, a `??` or a `switch` expression with the copy as a branch, and a conversion that gives a value, make a temporary of their own. Where only fields and members that only read run on it, the copy does no harm, as for an argument:

```cs
int either = (flag ? _leases[i] : _read).Width;      // OK: the 'in' receiver only reads the temporary of the '?:'
(flag ? _leases[i] : _leases[j]).Release();          // SCA1030: the by-value receiver of 'Release' gets the copy
```

**The target of a compound assignment is read as well.** For `_meters[i] += 1` on a list, the compiler runs the getter, gives what it hands out to a static `operator +`, and gives the result to the setter (SCA1030). An operator that is an instance member, such as `void operator +=(int)`, is used only on a variable, and runs on it in place: `_array[i] += 1` copies nothing. An assignment such as `_meters[^1] = new Meter()` runs no getter.

**A reference that comes out of the copy is no copy.** A field or a `readonly` member that hands out an object, an array or another reference hands out the reference that the stored value holds. The analyzer judges it as if it were read in place from the stored value: it is a stored container, never the method's own. Returning it, reading an element of it by value, awaiting it and enumerating it get the same warnings as for any stored container.

Here `Waiters` is a `readonly` property of the lease that returns a `List<LockGuard>`:

```cs
List<LockGuard> waiters = _leases[i].Waiters;        // OK: the list that the stored lease holds
LockGuard first = _leases[i].Waiters[0];             // SCA1030: a copy out of that stored list
List<LockGuard> Waiters() => _leases[^1].Waiters;    // SCA1031: the method does not own the list
```

**An index from the end and a range on the copy are judged as the members that they call.** The length and the indexer or the `Slice` must be `readonly`, as where they are written out, and a reference that the indexer or the `Slice` hands out is no copy either. Here the `readonly` indexer of a `Shelf` returns a `List<LockGuard>` that the shelf holds:

```cs
int count = _shelves[i][0].Count + _shelves[i][^1].Count + _shelves[i][1..].Count;   // OK: references that the stored shelf holds
LockGuard last = _shelves[i][^1][0];                 // SCA1030: a copy out of that stored list
```

**What a member hands out is judged as for the member called in place.** A method of checked code hands out what its body is checked to hand out. A member of [unchecked code](unchecked-code.md) hands out a stored container, unless a symbol list entry marks it `new`, also where it is a member of the non-copyable type itself. So does a method of checked code that has no body, such as an `extern` method: see [Methods Without a Body](unchecked-code.md#methods-without-a-body).

**A value that carries a non-copyable type keeps the copy reported.** A struct, a tuple, a nullable, a span or an enumerator that comes out of the copy holds what the stored value still holds, so it is a second copy. A container that a member on the symbol list makes out of the copy gets the warning as well, such as the task that `AsTask` makes out of a value task read from a stored list. A value of a [marked type parameter](marked-type-parameters.md) counts as a non-copyable value here, also where the type parameter is constrained to a class.

#### Conditionals, Switch Expressions and Conversions

Used by value over a stored value, a `switch` expression or a `??` gives a temporary copy, just as a `?:` does. A member called on the result runs on that copy, and so do a deconstruction, a `foreach`, an `await` and a getter that is not `readonly`. They get a warning like a member through a read-only reference (SCA1006).

**A conversion that gives a value gives a temporary** in the same way. `(LockGuard)_maybe` unwraps a copy out of the nullable, and a tuple conversion makes a new tuple, even one that only renames the elements, as `((LockGuard g, int n))_entry` does. Move the stored value out first:

```cs
if (NonCopyable.Move(ref _maybe) is { } held)        // OK: the field is emptied first
    held.Dispose();
```

## Arguments for In Parameters

**An argument for an `in` or `ref readonly` parameter that is not a variable is a temporary copy.** The compiler copies it into a temporary and passes a reference to that, so the callee holds a second instance for the length of the call. A variable is passed by reference and is no copy: a local, a parameter, a field, an element, or what a reference refers to.

These arguments are not variables:

- a conditional, as in `Look(flag ? _a : _b)`;
- a `??`, as in `Look(_maybe ?? _a)`, and a `switch` expression;
- a conversion, as in `Look((LockGuard)_maybe)`, and a stored `LockGuard` for an `in LockGuard?` parameter, which is converted first;
- the result of an assignment;
- what a member on the symbol list hands out, as in `Look(_guards[i])`;
- the value of `?.`, as in `_maybe?.Width()` for a `Width(this in LockGuard guard)`.

**A callee that only reads through the reference does no harm with the copy,** as a `readonly` member does none with its receiver. A callee only reads where its body is checked, for a parameter of a concrete type or of a [marked type parameter](marked-type-parameters.md), or where a symbol list entry marks it `borrows`. In a checked body, a copy of the parameter or a member that is not `readonly` on it gets a warning there. A body that makes the reference writable, as `Unsafe.AsRef` does, steps outside the rules: see [What Is Not Covered](not-covered.md#unsafe-classes).

**The rule covers every way in which the copy reaches such a parameter:** an argument of a method, a local function, a delegate, a constructor or an indexer, the receiver of a classic extension method (`this in`, `this ref readonly`), an operand of an operator or a conversion, the right side of a compound assignment, and the `Add` of a collection initializer. A parameter that takes the value by value is given the copy, and so is a `params` collection. A new value is fine wherever it goes.

```cs
Look(_guard);                                // OK: a reference to the field
Look(flag ? _read : _write);                 // OK: 'Look' only reads the temporary copy
Look(_guards[i]);                            // OK: so does what the list hands out
Look(flag ? rwLock.Enter() : default);       // OK: a new value
Take(flag ? _read : _write);                 // SCA1003: 'Take' takes the copy by value
LockGuard made = Make(flag ? _read : _write);   // SCA1003: a non-copyable value comes out of the call
```

#### Where the Copy Stays Reported

| Callee or call | Why | ID |
|---|---|---|
| A value that carries a non-copyable type comes out of the call: a struct, a nullable, a tuple, a span, a ref struct, a `ref` or `ref readonly` return, an enumerator | It could hold what the copy holds, as for a `readonly` member. A container that is a reference comes out as a stored container, and is no copy | SCA1003 or SCA1030 |
| A method of checked code that has no body, such as an `extern` method (see [Methods Without a Body](unchecked-code.md#methods-without-a-body)), and a function pointer | Nothing checks what the callee does with the reference | SCA1003 |
| A parameter of a type parameter that is not marked | The rules of generic code decide: only a `borrows` entry says that the member only reads | SCA1003 |
| A copy of a value of a type parameter | The compiler cannot tell which members of the type parameter are `readonly` | SCA1003 |
| A member of [unchecked code](unchecked-code.md) | The call gets SCA1024 until a `borrows` entry vouches for the member, and the report answers for the copy as well | SCA1024 |
| A member of unchecked code that is trusted with its own non-copyable type | It needs no entry for the value, so nothing says that it only reads it | SCA1003 |
| A callee whose body is not checked, with an `out` or `ref` argument that carries a non-copyable type | What comes out through the argument is judged by what went in, and the copy would count as new there | SCA1003 or SCA1030 |

An interface member, an abstract member and the `Invoke` of a delegate are judged by the member that the call binds to, as everywhere else: see [Unchecked Code Behind a Checked Type](unchecked-code.md#unchecked-code-behind-a-checked-type).

## Where a Pattern Matches in Place

A pattern runs members that the code never calls by name: a getter, a `Deconstruct`, the length and the indexer of a list pattern. A member that is not `readonly` gets a warning where it runs on a copy of a stored value (SCA1003).

| Matched value | In place, or a copy? |
|---|---|
| A local or a by-value parameter, matched by an `is` pattern or a `switch` expression with no `when` | In place |
| A field, an element, what a reference refers to | A copy |
| A parameter of a primary constructor that a member uses | A copy: it is a field wherever it is read (see below) |
| A local matched by a `switch` statement | A copy |
| A local matched by a `switch` expression in which any arm has a `when` that is not a constant | A copy, for every arm |
| Every part that a pattern looks into: a field, a tuple element, a list element, what a `ref` property refers to | A copy, even where the whole value is a local or an object of a class |

A parameter of a primary constructor that a member uses is a field even in an initializer of the type and in the arguments of the base constructor. The constructor stores the field before either runs.

#### Switch Statements

In a build that is not optimised, the compiler copies the value of every `switch` statement. The analyzer does not depend on the configuration: a warning that came and went with it would be worse than a strict one. A `switch` expression with a `when` gets the same warning.

Use an `is` pattern or a `switch` expression with no `when`, or move the value into the `switch`. The message says which of the two it is, a `switch` statement or a `switch` expression with a `when`, and names the rewrite.

#### Parts of a Value

The compiler reads a part into a temporary before it matches the pattern inside it. A part of a new value is new, and what a property returns by value is a temporary of its own. A `ref` field of a ref struct, and what a `Slice` method or a range indexer returns by reference, refer to stored values even where the ref struct or the sliced value is new.

```cs
if (lease is (var read, var write)) { }                    // OK: a local is matched in place
if (session is { Lease: (var read, var write) }) { }       // SCA1003: 'Deconstruct' runs on a copy of the field
if (leases is [(var first, var second)]) { }               // SCA1003: and on a copy of the element
switch (lease) { case (var read, var write): break; }      // SCA1003: a 'switch' statement matches a copy of a local
int n = lease switch { (var r, var w) when ok => 1, _ => 0 };   // SCA1003: so does a 'switch' expression with a 'when'
if (lease is (var again, var more)) { }                    // OK: in place
if (session is { Lease.IsHeld: true }) { }                 // OK: a readonly member does no harm on a copy
```

## Nested Initializers

A nested initializer works in place. `new Holder { Guard = { Count = 1 } }` sets members of the field of the new object where the field is, and copies nothing.

</div>
