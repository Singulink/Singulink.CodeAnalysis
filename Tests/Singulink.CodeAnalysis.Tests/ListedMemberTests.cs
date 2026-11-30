using PrefixClassName.MsTest;

namespace Singulink.CodeAnalysis.Tests;

/// <summary>
/// Tests of what a listed member hands out: a value that is as new as what the member was called on and with, or a new value if the entry says so.
/// </summary>
/// <remarks>
/// Docs: articles/rules/listed-members.md.
/// </remarks>
[PrefixTestClass]
public class ListedMemberTests
{
    [TestMethod]
    public Task HandedOutValue_IsAsNewAsWhatTheMemberWasCalledOn() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using System.Threading.Tasks;

        class C
        {
            async Task M(RwLock rwLock, [Singulink.CodeAnalysis.Kept] List<Guard> list)
            {
                Guard a = await rwLock.EnterAsync();
                Guard b = await rwLock.EnterAsync().ConfigureAwait(false);
                Guard c = rwLock.EnterTaskAsync().Result;
                Guard c2 = await rwLock.EnterTaskAsync();
                Guard c3 = await rwLock.EnterTaskAsync().ConfigureAwait(false);
                Guard c4 = rwLock.EnterAsync().Result;
                Guard c5 = rwLock.EnterTaskAsync().GetAwaiter().GetResult();

                Task<Guard> stored = rwLock.EnterTaskAsync();
                Guard d = {|#0:await stored|};
                Guard d2 = await stored;
                Guard e = {|#1:list[0]|};

                foreach (Guard item in rwLock.CreateGuards()) { }
                foreach (Guard item in {|#2:list|}) { }

                // A read that is not assigned to anything is a copy too.
                {|#3:list[0]|}.Dispose();
                using (rwLock.CreateGuards()[0]) { }
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'await'", "Guard"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Guard"),
        Verify.ForEachOverStoredList(2, "Guard", "item", "list"),
        Verify.ReadFromStoredContainer(3, "'List<T>.this[int]'", "Guard"));

    [TestMethod]
    public Task ContainersAndViews_FollowTheSameDefault() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using System.Runtime.InteropServices;
        using System.Threading.Tasks;

        class C
        {
            static Guard[] CreateArray() => new Guard[4];

            async Task M(RwLock rwLock, List<Guard> list)
            {
                // A view of a stored task is as stored as the task: nothing is read yet, and the read is reported.
                Task<Guard> stored = rwLock.EnterTaskAsync();
                var awaitable = stored.ConfigureAwait(false);
                Guard a = {|#0:await stored.ConfigureAwait(false)|};
                Guard b = {|#1:await awaitable|};
                Guard c = {|#2:stored.ConfigureAwait(false).GetAwaiter().GetResult()|};
                Guard d = {|#3:stored.Result|};

                // A stored value task holds the value inline, so the awaitable made from it is already a copy.
                ValueTask<Guard> storedValueTask = rwLock.EnterAsync();
                var valueAwaitable = {|#4:{|#10:storedValueTask|}.ConfigureAwait(false)|};
                Guard e = {|#5:await {|#11:storedValueTask|}|};

                // The variable is not used again, so nothing else can read what this read takes.
                Guard f = {|#12:storedValueTask|}.Result;
            }

            void Spans(RwLock rwLock, List<Guard> list)
            {
                // A span over a list is as new as the list. Its indexer returns a reference either way.
                Span<Guard> span = CollectionsMarshal.AsSpan(list);
                ReadOnlySpan<Guard> slice = span.Slice(1);
                ref Guard first = ref CollectionsMarshal.AsSpan(list)[0];
                ref Guard fromNew = ref CollectionsMarshal.AsSpan(rwLock.CreateGuards())[0];

                // An array segment's indexer returns a value. A view never owns its elements, so that is a copy whatever the view came from.
                var segment = new ArraySegment<Guard>(CreateArray());
                Guard fromSegment = {|#7:segment[0]|};
                Guard fromNewSegment = {|#8:new ArraySegment<Guard>(CreateArray())[0]|};

                foreach (Guard item in {|#9:new ArraySegment<Guard>(CreateArray())|}) { }
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'await'", "Guard"),
        Verify.ReadFromStoredContainer(1, "'await'", "Guard"),
        Verify.ReadFromStoredContainer(2, "'ConfiguredTaskAwaitable<TResult>.ConfiguredTaskAwaiter.GetResult()'", "Guard"),
        Verify.ReadFromStoredContainer(3, "'Task<TResult>.Result'", "Guard", because: "'stored' is not the method's own anywhere in the method, because on line 14 'Task<Guard>.ConfigureAwait(bool)' can keep it, hand out a view of it or take in what something else holds"),
        Verify.UsedAfterHandOff(11, "storedValueTask", "System.Threading.Tasks.ValueTask<Guard>", "'ValueTask<Guard>.ConfigureAwait(bool)' ran on its value", 10),
        Verify.UsedAfterHandOff(12, "storedValueTask", "System.Threading.Tasks.ValueTask<Guard>", "its value was awaited", 11),
        Verify.ReadFromStoredContainer(7, "'ArraySegment<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(8, "'ArraySegment<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(9, "'foreach'", "Guard"));

    [TestMethod]
    public Task ReturnedReference_NeedsNothingExtra() => Verify.AnalyzerAsync(
        $$"""
        using System;

        class C
        {
            void M(RwLock rwLock, Span<Guard> span, ReadOnlySpan<Guard> readOnlySpan)
            {
                ref Guard r = ref span[1];
                span[0] = rwLock.Enter();
                span[1].Dispose();
                Guard copy = {|#0:span[0]|};

                ref readonly Guard readOnly = ref readOnlySpan[0];
                Guard readOnlyCopy = {|#1:readOnlySpan[0]|};
                Guard last = {|#2:span[^1]|};
                ref Guard lastReference = ref span[^1];
                Span<Guard> rest = span[1..];
                int length = span.Length;
            }
        }

        {{Sources.Guard}}
        """,
        Verify.CopyByAssignment(0, "Guard"),
        Verify.CopyByAssignment(1, "Guard"),
        Verify.CopyByAssignment(2, "Guard"));

    [TestMethod]
    public Task EntryMarkedNew_HandsOutANewValueWhateverItWasCalledOn() => Verify.AnalyzerAsync(
        $$"""
        using System.Buffers;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;

        class C
        {
            Task<Guard> _pending;

            void M(RwLock rwLock, Stack<Guard> stack, Queue<Guard> queue)
            {
                stack.Push(rwLock.Enter());
                Guard top = stack.Pop();
                Guard peek = {|#0:stack.Peek()|};

                queue.Enqueue(rwLock.Enter());
                Guard next = queue.Dequeue();
                Guard nextPeek = {|#1:queue.Peek()|};

                // What a member hands out by an 'out' parameter follows the same rule.
                if (stack.TryPop(out Guard popped)) { }
                if (stack.TryPeek({|#2:out Guard peeked|})) { }
                if (queue.TryDequeue(out var dequeued)) { }
                Guard existing;
                if (queue.TryPeek({|#3:out existing|})) { }

                Guard[] rented = ArrayPool<Guard>.Shared.Rent(4);
                ArrayPool<Guard>.Shared.Return(rented, clearArray: true);
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'Stack<T>.Peek()'", "Guard"),
        Verify.ReadFromStoredContainer(1, "'Queue<T>.Peek()'", "Guard"),
        Verify.ReadFromStoredContainer(2, "'Stack<T>.TryPeek(out T)'", "Guard"),
        Verify.ReadFromStoredContainer(3, "'Queue<T>.TryPeek(out T)'", "Guard"));

    [TestMethod]
    public Task ArgumentsCount_AndOnlyThoseThatCarryTheType() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using System.Threading.Tasks;

        class C
        {
            void M(RwLock rwLock, [Singulink.CodeAnalysis.Kept] Task<Guard> storedTask, int storedNumber)
            {
                // The argument is what the constructor is called with.
                var fromStored = {|#0:new ValueTask<Guard>(storedTask)|};
                var fromNew = new ValueTask<Guard>(rwLock.EnterTaskAsync());
                var fromValue = new ValueTask<Guard>(rwLock.Enter());

                // An argument that does not carry the non-copyable type does not count.
                var list = new List<Guard>(storedNumber);
                Guard created = Create(storedNumber)[storedNumber];
            }

            static List<Guard> Create(int capacity) => new(capacity);

            // The result of a delegate that is made from a listed member would be a new value, so the member is judged where the delegate is
            // created, and the delegate can be invoked more than once.
            void Delegates(Stack<Guard> stack)
            {
                System.Func<Guard> pop = stack.Pop;
                System.Func<Guard> peek = {|#1:stack.Peek|};
            }
        }

        {{Sources.Guard}}
        """,
        Verify.CreatedFromStoredContainer(0, "System.Threading.Tasks.ValueTask<Guard>"),
        Verify.ReadFromStoredContainer(1, "'Stack<T>.Peek()'", "Guard"));

    [TestMethod]
    public Task StoredTask_AReadThatIsNotTheLastUseNeedsAMove() => Verify.AnalyzerAsync(
        $$"""
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        class C
        {
            async Task M(RwLock rwLock)
            {
                var pending = rwLock.EnterAsync();
                using var held = await NonCopyable.Move(ref pending);

                // Started now and awaited later: the await is the last use of the variable.
                var first = rwLock.EnterAsync();
                using var fromFirst = await first;

                // A value task that is used again afterwards still holds what the read took.
                var second = rwLock.EnterAsync();
                using var copy = {|#0:await {|#1:second|}|};
                bool isCompleted = {|#2:second|}.IsCompleted;

                var task = rwLock.EnterTaskAsync();
                using var fromTask = await NonCopyable.Move(ref task);
            }
        }

        {{Sources.Guard}}
        """,
        Verify.UsedAfterHandOff(2, "second", "System.Threading.Tasks.ValueTask<Guard>", "its value was awaited", 1));

    [TestMethod]
    public Task EntryMarkedNew_HandsOutAContainerAsNewAsWhatItWasCalledOn() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;

        class C
        {
            Task<Guard> _first, _second;

            static Stack<Task<Guard>> CreateStack() => new();

            async Task M(RwLock rwLock, [Singulink.CodeAnalysis.Kept] Stack<Task<Guard>> stack, [Singulink.CodeAnalysis.Kept] Stack<Task<Guard>> otherStack, [Singulink.CodeAnalysis.Kept] Queue<List<Guard>> queue)
            {
                // 'new' is about a value of a non-copyable type, which leaves no second instance behind. A container that such a member
                // hands out is a reference that whoever put it in may still hold: two fields, two stacks or a list in a variable.
                _first = rwLock.EnterTaskAsync();
                _second = _first;
                Guard a = {|#0:await Interlocked.Exchange(ref _first, null)|};
                Guard b = {|#1:Interlocked.Exchange(ref _second, null).Result|};

                var task = rwLock.EnterTaskAsync();
                stack.Push(task);
                otherStack.Push(task);
                Guard c = {|#2:await stack.Pop()|};
                Guard d = {|#3:otherStack.Pop().Result|};

                Guard e = {|#4:queue.Dequeue()[0]|};

                // Called on a new value, the member hands out a new one.
                Guard f = await CreateStack().Pop();
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'await'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(1, "'Task<TResult>.Result'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(2, "'await'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(3, "'Task<TResult>.Result'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(4, "'List<T>.this[int]'", "Guard", canBeMoved: false));

    [TestMethod]
    public Task CreatedStruct_AStoredContainerThatItHoldsAsItselfIsNoSourceOfAValue() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using System.Threading.Tasks;

        class C
        {
            Task<Guard> _task = null!;

            void M(RwLock rwLock, [Singulink.CodeAnalysis.Kept] List<Guard> list)
            {
                // The pair holds the stored list as the list that it is, like the tuple does: reading it gives a stored container.
                var pair = new KeyValuePair<Guard, List<Guard>>(rwLock.Enter(), list);
                var tuple = (rwLock.Enter(), list);

                // A value task over a stored task hands out the result of that task, which the task still holds.
                var pending = {|#0:new ValueTask<Guard>(_task)|};
            }
        }

        {{Sources.Guard}}
        """,
        Verify.CreatedFromStoredContainer(0, "System.Threading.Tasks.ValueTask<Guard>"));

    [TestMethod]
    public Task WhenAny_HandsOutOneOfTheTasksThatItIsGiven() => Verify.AnalyzerAsync(
        $$"""
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        class C
        {
            async Task M(RwLock rwLock)
            {
                var first = rwLock.EnterTaskAsync();
                var second = rwLock.EnterTaskAsync();

                // The generic overload copies no result. The task that it returns is one of the two, which the locals still hold.
                Task<Guard> winner = await Task.WhenAny(first, second);
                Guard a = {|#0:await await Task.WhenAny(first, second)|};
                Guard b = {|#1:await winner|};

                // And the locals are no longer the method's own: what the call returned holds one of them as well.
                Guard c = {|#2:await NonCopyable.Move(ref {|#3:first|})|};
                Guard d = {|#4:await NonCopyable.Move(ref {|#5:second|})|};
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'await'", "Guard"),
        Verify.ReadFromStoredContainer(1, "'await'", "Guard"),
        Verify.ReadFromStoredContainer(2, "'await'", "Guard", canBeMoved: false),
        Verify.ContainerMovedFromUnowned(3, "System.Threading.Tasks.Task<Guard>", "first", because: "on line 12 it is passed to 'Task.WhenAny<Guard>(Task<Guard>, Task<Guard>)'"),
        Verify.ReadFromStoredContainer(4, "'await'", "Guard", canBeMoved: false),
        Verify.ContainerMovedFromUnowned(5, "System.Threading.Tasks.Task<Guard>", "second", because: "on line 12 it is passed to 'Task.WhenAny<Guard>(Task<Guard>, Task<Guard>)'"));

    // A method group hands out through its 'out' parameters as it does through its return value: the callers of the delegate take what
    // comes out for new.
    [TestMethod]
    public Task MethodGroup_OfAListedMemberHandsOutThroughItsOutParameters() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using System.Collections.Concurrent;
        using Singulink.CodeAnalysis;

        delegate bool TryGet(int key, out Guard value);

        delegate bool TryTake(out Guard value);

        class C
        {
            static readonly Dictionary<int, Guard> s_byKey = new();
            static readonly Stack<Guard> s_stack = new();
            static readonly Queue<Guard> s_queue = new();

            static void Stored()
            {
                TryGet get = {|#0:s_byKey.TryGetValue|};
                TryTake peek = {|#1:s_stack.TryPeek|};
                TryTake first = {|#2:s_queue.TryPeek|};
                var inferred = {|#3:s_stack.TryPeek|};
            }

            // What takes the value out of the container hands out the only instance each time.
            static void Removing()
            {
                TryTake pop = s_stack.TryPop;
                TryTake dequeue = s_queue.TryDequeue;
            }

            // A method of the project is checked in its body.
            static bool TryCreate(out Guard value)
            {
                value = default;
                return false;
            }

            static void Own()
            {
                TryTake create = TryCreate;
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'Dictionary<TKey, TValue>.TryGetValue(TKey, out TValue)'", "Guard"),
        Verify.ReadFromStoredContainer(1, "'Stack<T>.TryPeek(out T)'", "Guard"),
        Verify.ReadFromStoredContainer(2, "'Queue<T>.TryPeek(out T)'", "Guard"),
        Verify.ReadFromStoredContainer(3, "'Stack<T>.TryPeek(out T)'", "Guard"));

    // A temporary copy that a listed member hands out is a temporary copy like the others: where it is only the receiver of a field
    // read or of a readonly member, nothing that is done to it is lost and nothing of it is kept.
    [TestMethod]
    public Task ListedMember_HandsOutATemporaryCopy_ThatIsOnlyRead() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        [NonCopyable]
        struct Lease
        {
            public Guard Inner;

            public int Id;

            private int _uses;

            public readonly bool IsHeld => Id != 0;

            public readonly int GetId() => Id;

            public int Uses => _uses++;

            public void Use() => _uses++;
        }

        sealed class C
        {
            private readonly Stack<Lease> _stack = new();
            private readonly List<Lease> _leases = new();
            private ValueTask<Guard> _pending;

            bool ReadOnlyMembers(int i) => _stack.Peek().IsHeld && _leases[i].IsHeld && _stack.Peek().GetId() == _leases[i].Id;

            int Field(int i) => _stack.Peek().Id + _leases[i].Inner.Value;

            // A member that is not readonly changes the copy and not the element.
            void Changes(int i)
            {
                _ = {|#0:_stack.Peek()|}.Uses;
                {|#1:_leases[i]|}.Use();
            }

            // An awaiter that is only asked to register a continuation is a copy that is only read. What 'GetResult' hands out of it
            // is a copy of what the stored task still holds.
            void Awaiter(Action continuation)
            {
                _pending.GetAwaiter().OnCompleted(continuation);
                Guard taken = {|#4:_pending.GetAwaiter()|}.GetResult();
                taken.Dispose();
            }

            // What is read out of the copy is a copy of what the element still holds.
            void Kept(int i)
            {
                Guard first = {|#2:_stack.Peek()|}.Inner;
                first.Dispose();

                var whole = {|#3:_leases[i]|};
                _ = whole.IsHeld;
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'Stack<T>.Peek()'", "Lease"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Lease"),
        Verify.ReadFromStoredContainer(2, "'Stack<T>.Peek()'", "Lease"),
        Verify.ReadFromStoredContainer(3, "'List<T>.this[int]'", "Lease"),
        Verify.MadeFromStoredContainer(4, "'ValueTask<TResult>.GetAwaiter()'", "System.Runtime.CompilerServices.ValueTaskAwaiter<Guard>"));

    // An index from the end is a call of the indexer, and what it hands out is judged as what the indexer hands out for an index: a
    // copy that is only read does no harm, and one that is changed or kept is reported, with the same hint about a local that is not
    // the method's own.
    [TestMethod]
    public Task ListedMember_IndexFromTheEnd_IsJudgedAsAnIndex() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        [NonCopyable]
        struct Line
        {
            public int Width;

            private int _uses;

            public int Prop => _uses++;

            public readonly int RoProp => Width;
        }

        sealed class Ring<T>
        {
            public int Count => 0;

            public T this[int index] => default!;
        }

        sealed class Strip<T>
        {
            public int Length => 0;

            public T this[int index] => default!;
        }

        sealed class C
        {
            private static List<Line>? s_kept;

            private readonly List<Line> _list = new();
            private readonly IList<Line> _il = new List<Line>();
            private readonly IReadOnlyList<Line> _ro = new List<Line>();
            private readonly List<(Line line, int width)> _tuples = new();
            private readonly Ring<Line> _ring = new();
            private readonly Strip<Line> _strip = new();

            int Read(int i) =>
                _list[i].Width + _list[^1].Width + _il[i].Width + _il[^1].Width + _ro[i].Width + _ro[^1].Width +
                _list[i].RoProp + _list[^1].RoProp + _il[^1].RoProp +
                _tuples[i].width + _tuples[^1].width + _tuples[i].line.Width + _tuples[^1].line.Width +
                _ring[i].Width + _ring[^1].Width + _ring[^1].RoProp + _strip[i].Width + _strip[^1].Width;

            // A member that is not readonly changes the copy and not the element.
            void Changes(int i)
            {
                _ = {|#0:_list[i]|}.Prop;
                _ = {|#1:_list[^1]|}.Prop;
                _ = {|#2:_ring[^1]|}.Prop;
            }

            // What is kept of the copy is a copy of what the element still holds.
            void Kept(int i)
            {
                Line first = {|#3:_ro[i]|};
                Line last = {|#4:_ro[^1]|};
                Line lastOfRing = {|#5:_ring[^1]|};
                (Line line, int width) tuple = {|#6:_tuples[^1]|};
                Line part = {|#7:_tuples[^1]|}.line;
                first.Width = last.Width + lastOfRing.Width + tuple.width + part.Width;
            }

            Line Returned() => {|#8:_il[^1]|};

            // A local that something else holds is not the method's own, for an index from the end as for an index.
            int NotOwn()
            {
                var lines = new List<Line>();
                s_kept = lines;
                Line first = {|#9:lines[0]|};
                Line last = {|#10:lines[^1]|};
                return first.Width + last.Width + lines[^1].Width;
            }
        }
        """,
        """
        M:Ring`1.#ctor
        P:Ring`1.Count
        P:Ring`1.Item(System.Int32)
        M:Strip`1.#ctor
        P:Strip`1.Length
        P:Strip`1.Item(System.Int32)
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Line"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Line"),
        Verify.ReadFromStoredContainer(2, "'Ring<T>.this[int]'", "Line"),
        Verify.ReadFromStoredContainer(3, "'IReadOnlyList<T>.this[int]'", "Line"),
        Verify.ReadFromStoredContainer(4, "'IReadOnlyList<T>.this[int]'", "Line"),
        Verify.ReadFromStoredContainer(5, "'Ring<T>.this[int]'", "Line"),
        Verify.ReadFromStoredContainer(6, "'List<T>.this[int]'", "(Line line, int width)"),
        Verify.ReadFromStoredContainer(7, "'List<T>.this[int]'", "(Line line, int width)"),
        Verify.ReadFromStoredContainer(8, "'IList<T>.this[int]'", "Line"),
        Verify.ReadFromStoredContainer(9, "'List<T>.this[int]'", "Line", NotOwnLines),
        Verify.ReadFromStoredContainer(10, "'List<T>.this[int]'", "Line", NotOwnLines));

    private const string NotOwnLines = "'lines' is not the method's own anywhere in the method, because on line 72 it is assigned to something else";

    // A range is a call of Slice, and what it hands out is judged as what Slice hands out where it is called by name: a value that is
    // only read does no harm, and one that is kept is made out of the stored value.
    [TestMethod]
    public Task ListedMember_Range_IsJudgedAsACallOfSlice() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        [NonCopyable]
        struct Line
        {
            public int Width;
        }

        struct Chunk<T>
        {
            private T[] _items;

            public readonly int Length => _items.Length;

            public readonly T[] Items => _items;

            public readonly T this[int index] => _items[index];

            public readonly Chunk<T> Slice(int start, int length) => this;

            public int Grow() => _items.Length + 1;
        }

        sealed class C
        {
            private Chunk<Line> _chunk;

            int Read() => _chunk[1..].Length + _chunk.Slice(1, 2).Length + _chunk[1..].Items.Length;

            // An element that is read out of the slice is a copy of one that the stored chunk still holds.
            void Kept()
            {
                var tail = {|#0:_chunk[1..]|};
                var named = {|#1:_chunk.Slice(1, 2)|};
                _ = {|#2:_chunk[1..]|}.Grow();
                Line first = {|#3:_chunk[1..]|}[0];
                int width = {|#4:_chunk.Slice(1, 2)|}[0].Width + {|#5:_chunk[1..]|}[0].Width;
            }
        }
        """,
        """
        P:Chunk`1.Length
        P:Chunk`1.Items
        P:Chunk`1.Item(System.Int32)
        M:Chunk`1.Slice(System.Int32,System.Int32)
        M:Chunk`1.Grow
        """,
        Verify.MadeFromStoredContainer(0, "'Chunk<T>.Slice(int, int)'", "Chunk<Line>"),
        Verify.MadeFromStoredContainer(1, "'Chunk<T>.Slice(int, int)'", "Chunk<Line>"),
        Verify.MadeFromStoredContainer(2, "'Chunk<T>.Slice(int, int)'", "Chunk<Line>"),
        Verify.MadeFromStoredContainer(3, "'Chunk<T>.Slice(int, int)'", "Chunk<Line>"),
        Verify.MadeFromStoredContainer(4, "'Chunk<T>.Slice(int, int)'", "Chunk<Line>"),
        Verify.MadeFromStoredContainer(5, "'Chunk<T>.Slice(int, int)'", "Chunk<Line>"));

    // A member of an extension block that takes its receiver by value is given the temporary copy that a listed member hands out, as it
    // is given a copy of a stored value that it is used on in place: it can dispose it or keep it, whatever it returns. The copy is
    // reported where the listed member makes it, with an index, an index from the end and a range alike. A receiver that the block
    // takes by 'in' or 'ref readonly', and a member that the list marks 'borrows', only read the copy.
    [TestMethod]
    public Task ListedMember_TemporaryCopyGivenToAnExtensionReceiverByValue_IsACopy() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        [NonCopyable]
        struct Lease : IDisposable
        {
            public int Width;

            public void Dispose() { }
        }

        sealed class Strip<T>
        {
            public int Length => 0;

            public T Slice(int start, int length) => default!;
        }

        static class Leases
        {
            extension(Lease lease)
            {
                public void Release() => lease.Dispose();

                public int Measure() => lease.Width;

                public Func<int> Measurer() => () => 0;

                public List<Guard> Waiters() => new();

                public int Size => lease.Width;

                public void Look() { }
            }

            extension(Lease? lease)
            {
                public void ReleaseIfAny() { }
            }

            extension<[NonCopyable] T>(T value)
            {
                public void Drop() { }
            }

            extension(in Lease lease)
            {
                public int InWidth() => lease.Width;

                public int InSize => lease.Width;
            }

            extension(ref readonly Lease lease)
            {
                public int RefWidth() => lease.Width;
            }
        }

        sealed class C
        {
            private readonly List<Lease> _list = new();
            private readonly List<Lease?> _maybes = new();
            private readonly Lease[] _array = new Lease[4];
            private readonly Strip<Lease> _strip = new();
            private Lease _field;
            private Lease? _maybe;

            void ByValue(int i)
            {
                {|#0:_list[i]|}.Release();
                {|#1:_list[^1]|}.Release();
                {|#2:_strip[1..]|}.Release();
                {|#3:_strip.Slice(1, 2)|}.Release();
                int width = {|#4:_list[i]|}.Measure() + {|#5:_list[^1]|}.Size + {|#6:_list[i]|}.Measurer()();
                var waiters = {|#7:_list[^1]|}.Waiters();
                {|#8:_list[i]|}.Drop();
                {|#9:_list[^1]|}.Drop();
                {|#10:_maybes[i]|}.ReleaseIfAny();
            }

            // In place the stored value is copied into the receiver.
            void InPlace(int i)
            {
                {|#11:_array[i]|}.Release();
                {|#12:_field|}.Release();
                int size = {|#13:_array[i]|}.Size;
                {|#14:_array[i]|}.Drop();
                {|#15:_maybe|}?.Release();
            }

            int OnlyRead(int i) =>
                _list[i].InWidth() + _list[^1].InWidth() + _list[i].InSize + _list[^1].InSize + _list[^1].RefWidth() + _strip[1..].InWidth() +
                _array[i].InWidth() + _array[i].InSize + _array[i].RefWidth() + (_maybe?.InWidth() ?? 0);

            void Borrowed(int i) => _list[^1].Look();
        }

        {{Sources.Guard}}
        """,
        """
        M:Strip`1.#ctor
        P:Strip`1.Length
        M:Strip`1.Slice(System.Int32,System.Int32)
        M:Leases.Look(Lease);borrows
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Lease"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Lease"),
        Verify.ReadFromStoredContainer(2, "'Strip<T>.Slice(int, int)'", "Lease"),
        Verify.ReadFromStoredContainer(3, "'Strip<T>.Slice(int, int)'", "Lease"),
        Verify.ReadFromStoredContainer(4, "'List<T>.this[int]'", "Lease"),
        Verify.ReadFromStoredContainer(5, "'List<T>.this[int]'", "Lease"),
        Verify.ReadFromStoredContainer(6, "'List<T>.this[int]'", "Lease"),
        Verify.ReadFromStoredContainer(7, "'List<T>.this[int]'", "Lease"),
        Verify.ReadFromStoredContainer(8, "'List<T>.this[int]'", "Lease"),
        Verify.ReadFromStoredContainer(9, "'List<T>.this[int]'", "Lease"),
        Verify.ReadFromStoredContainer(10, "'List<T>.this[int]'", "Lease?"),
        Verify.CopyOfStoredValue(11, "'Leases.extension(Lease).Release()' receives", "Lease"),
        Verify.CopyOfStoredValue(12, "'Leases.extension(Lease).Release()' receives", "Lease"),
        Verify.CopyOfStoredValue(13, "'Leases.extension(Lease).Size' receives", "Lease"),
        Verify.CopyOfStoredValue(14, "'Leases.extension<Lease>(Lease).Drop()' receives", "Lease"),
        Verify.CopyOfStoredValue(15, "'Leases.extension(Lease).Release()' receives", "Lease"));

    // What a listed member hands out of a stored collection, passed to an 'in' or 'ref readonly' parameter of checked code, is a
    // temporary copy that the callee only reads, as on the receiver of a readonly member. That holds for the receiver of a classic
    // extension method, an ordinary argument, a conditional over the copy, a conversion to a nullable and an operand. The copy is
    // given to a parameter that takes it by value, and a value that carries a non-copyable type and comes out of the call is a
    // second copy of what the collection still holds.
    [TestMethod]
    public Task ListedMember_TemporaryCopyForAnInParameter_IsOnlyRead() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        [NonCopyable]
        struct Lease : IDisposable
        {
            public int Width;

            public void Dispose() { }

            public static int operator +(in Lease lease, int extra) => lease.Width + extra;
        }

        static class Leases
        {
            public static int WidthOf(this in Lease lease) => lease.Width;

            public static int ReadWidthOf(this ref readonly Lease lease) => lease.Width;

            public static void Release(this Lease lease) => lease.Dispose();
        }

        sealed class C
        {
            private readonly List<Lease> _leases = new();
            private readonly Stack<Lease> _stack = new();
            private readonly Task<Lease> _pending = null!;

            static int Look(in Lease lease) => lease.Width;
            static int LookAtNullable(in Lease? lease) => 0;
            static void Take(Lease lease) => lease.Dispose();
            static Guard Make(in Lease lease) => default;

            int OnlyRead(int i, int j, bool flag) =>
                _leases[i].WidthOf() + _leases[^1].WidthOf() + _leases[^1].ReadWidthOf() + Look(_leases[i]) + Look(_leases[^1]) +
                Look(_stack.Peek()) + Look(_pending.Result) + Look(flag ? _leases[i] : _leases[j]) + LookAtNullable(_leases[i]) +
                (_leases[i] + 1) + LocalLook(_leases[^1]);

            static int LocalLook(in Lease lease) => lease.Width;

            void Copied(int i)
            {
                Take({|#0:_leases[i]|});
                {|#1:_leases[^1]|}.Release();
                var made = Make({|#2:_leases[i]|});
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Lease"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Lease"),
        Verify.ReadFromStoredContainer(2, "'List<T>.this[int]'", "Lease"));

    // A '?:', a '??' or a 'switch' expression with what a member on the symbol list hands out as a branch makes a temporary of its
    // own, which is judged in its place: as the receiver of a field, a readonly member or a member that takes its receiver by 'in',
    // it is only read, as it is where it is the argument for an 'in' parameter. A receiver that takes it by value is given the copy.
    [TestMethod]
    public Task ListedMember_TemporaryMadeOutOfWhatItHandsOut_IsJudgedInItsPlace() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        [NonCopyable]
        struct Lease : IDisposable
        {
            public int Width;

            public readonly int ReadWidth() => Width;

            public void Dispose() { }
        }

        static class Leases
        {
            public static int WidthOf(this in Lease lease) => lease.Width;

            extension(in Lease lease)
            {
                public int InWidth => lease.Width;
            }

            extension(Lease lease)
            {
                public void Release() => lease.Dispose();
            }
        }

        sealed class C
        {
            private readonly List<Lease> _leases = new();
            private readonly Lease _read;

            int OnlyRead(int i, int k, bool flag) =>
                (flag ? _leases[i] : _read).Width +
                (flag ? _leases[i] : _read).ReadWidth() +
                (flag ? _leases[i] : _read).InWidth +
                (flag ? _leases[i] : _leases[^1]).WidthOf() +
                (k switch { 0 => _leases[i], _ => _read }).Width;

            void Copied(int i, bool flag)
            {
                (flag ? {|#0:_leases[i]|} : {|#1:_leases[^1]|}).Release();
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Lease"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Lease"));

    // The right side of a compound assignment is an operand of the operator: the right operand of a static one, as in 'a = a + x',
    // and the argument of an instance one. For an 'in' parameter a variable is passed by reference, and a temporary copy is only read
    // by an operator whose body is checked. A stored value for a by-value parameter is a copy, as written out.
    [TestMethod]
    public Task ListedMember_RightSideOfACompoundAssignment_IsAnOperandOfTheOperator() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;

        sealed class Store
        {
            public Guard A;
            public Guard B;
            public readonly List<Guard> L = new();
        }

        sealed class Acc
        {
            public int N;

            public static Acc operator +(Acc a, in Guard g) { a.N += g.Value; return a; }

            public static Acc operator *(Acc a, Guard g) { a.N += g.Value; return a; }

            public void operator -=(in Guard g) { N -= g.Value; }
        }

        static class C
        {
            static int OnlyRead(bool b, Store s)
            {
                var a = new Acc();
                a += b ? s.A : s.B;
                a += s.L[0];
                a += s.A;
                a -= s.L[^1];
                a -= s.A;
                a -= b ? s.A : s.B;
                return a.N;
            }

            static int Copied(Store s)
            {
                var a = new Acc();
                a *= {|#0:s.A|};
                a = a * {|#1:s.A|};
                a *= {|#2:s.L[0]|};
                return a.N;
            }
        }

        {{Sources.Guard}}
        """,
        Verify.CopyOfStoredValue(0, "'Acc.operator *(Acc, Guard)' receives", "Guard"),
        Verify.CopyOfStoredValue(1, "'Acc.operator *(Acc, Guard)' receives", "Guard"),
        Verify.ReadFromStoredContainer(2, "'List<T>.this[int]'", "Guard"));

    // An index from the end and a range get the advice of the indexer and the Slice that they call. What a property or an unlisted
    // Slice hands out, and a field of a temporary copy, cannot be moved out of, so the message does not name NonCopyable.Move.
    [TestMethod]
    public Task ListedMember_IndexFromTheEndOrARange_GetsTheAdviceOfTheMemberWrittenOut() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        sealed class Ring<T>
        {
            public int Count => 0;

            public T this[int index] => default!;
        }

        [NonCopyable]
        struct Job
        {
            public Task<Guard> Pending;
        }

        sealed class C
        {
            private readonly List<List<Guard>> _lists = new();
            private readonly ImmutableArray<Guard> _items = ImmutableArray<Guard>.Empty;
            private readonly List<Ring<Guard>> _rings = new();
            private readonly List<Job> _jobs = new();
            private readonly Task<Guard> _task = null!;

            private List<List<Guard>> Lists => _lists;

            private ImmutableArray<Guard> Items => _items;

            private List<Ring<Guard>> Rings => _rings;

            Guard FromField() => {|#0:_lists[^1][0]|};

            Guard FromFieldWrittenOut() => {|#1:_lists[_lists.Count - 1][0]|};

            Guard FromProperty() => {|#2:Lists[^1][0]|};

            Guard FromPropertyWrittenOut() => {|#3:Lists[Lists.Count - 1][0]|};

            Guard FromRing() => {|#4:Rings[^1][0]|};

            Guard FromRingWrittenOut() => {|#5:Rings[Rings.Count - 1][0]|};

            Guard FromUnlistedSlice() => {|#6:{|#7:_items[1..]|}[0]|};

            Guard FromUnlistedSliceWrittenOut() => {|#8:{|#9:_items.Slice(1, _items.Length - 1)|}[0]|};

            Guard FromSliceOfProperty() => {|#10:{|#11:Items[1..]|}[0]|};

            Guard FromSliceOfPropertyWrittenOut() => {|#12:{|#13:Items.Slice(1, Items.Length - 1)|}[0]|};

            async Task<Guard> FieldOfTemporary() => {|#14:await _jobs[^1].Pending|};

            async Task<Guard> FieldOfTemporaryWrittenOut(int i) => {|#15:await _jobs[i].Pending|};

            async Task<Guard> Field() => {|#16:await _task|};
        }

        {{Sources.Guard}}
        """,
        """
        M:Ring`1.#ctor
        P:Ring`1.Count
        P:Ring`1.Item(System.Int32)
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(2, "'List<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(3, "'List<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(4, "'Ring<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(5, "'Ring<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(6, "'ImmutableArray<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.UnlistedMember(7, "ImmutableArray<T>.Slice(int, int)", "Guard", "T", "M:System.Collections.Immutable.ImmutableArray`1.Slice(System.Int32,System.Int32)"),
        Verify.ReadFromStoredContainer(8, "'ImmutableArray<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.UnlistedMember(9, "ImmutableArray<T>.Slice(int, int)", "Guard", "T", "M:System.Collections.Immutable.ImmutableArray`1.Slice(System.Int32,System.Int32)"),
        Verify.ReadFromStoredContainer(10, "'ImmutableArray<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.UnlistedMember(11, "ImmutableArray<T>.Slice(int, int)", "Guard", "T", "M:System.Collections.Immutable.ImmutableArray`1.Slice(System.Int32,System.Int32)"),
        Verify.ReadFromStoredContainer(12, "'ImmutableArray<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.UnlistedMember(13, "ImmutableArray<T>.Slice(int, int)", "Guard", "T", "M:System.Collections.Immutable.ImmutableArray`1.Slice(System.Int32,System.Int32)"),
        Verify.ReadFromStoredContainer(14, "'await'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(15, "'await'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(16, "'await'", "Guard"));

    // The target of a compound assignment is read and then written. Where it is an element that an indexer hands out by value, the
    // compiler runs the getter, the operator on what the getter handed out, and the setter: the operator is given a copy of what
    // the list holds, with an index and with an index from the end alike. An operator that is an instance member runs on a variable
    // in place, as on an element of an array or a field, and an assignment runs no getter.
    [TestMethod]
    public Task ListedMember_TargetOfACompoundAssignment_HandsWhatItReadsToTheOperator() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        [NonCopyable]
        struct Meter
        {
            public int Value;

            public static Meter operator +(Meter meter, int amount) => meter;

            public void operator +=(int amount) => Value += amount;
        }

        sealed class C
        {
            private readonly List<Meter> _list = new();
            private readonly Meter[] _array = new Meter[4];
            private Meter _field;

            void Compound(int i)
            {
                {|#0:_list[i]|} += 1;
                {|#1:_list[^1]|} += 1;
                {|#2:_list[_list.Count - 1]|} += 1;
            }

            Meter CompoundReturned() => {|#3:{|#4:_list[^1]|} += 1|};

            void InPlace(int i)
            {
                _array[i] += 1;
                _array[^1] += 1;
                _field += 1;
            }

            void Assigned(int i)
            {
                _list[i] = default;
                _list[^1] = default;
                _list[_list.Count - 1] = new Meter();
            }
        }
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Meter"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Meter"),
        Verify.ReadFromStoredContainer(2, "'List<T>.this[int]'", "Meter"),
        Verify.CopyByReturn(3, "Meter"),
        Verify.ReadFromStoredContainer(4, "'List<T>.this[int]'", "Meter"));

    // A use that the analyzer does not know is named by the kind of operation that it is written as: an index from the end as the
    // indexer that it calls.
    [TestMethod]
    public Task UnknownUse_OfAnIndexFromTheEndIsNamedAsTheIndexer() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using Singulink.CodeAnalysis;

        [NonCopyable]
        struct Meter
        {
            public int Value;

            public static Meter operator +(Meter meter, int amount) => meter;
        }

        static class C
        {
            static void FromTheEnd(Span<Meter> meters) => {|#0:meters[^1]|} += 1;

            static void WrittenOut(Span<Meter> meters) => {|#1:meters[meters.Length - 1]|} += 1;
        }
        """,
        Verify.UnsupportedUse(0, "Meter", "PropertyReference"),
        Verify.UnsupportedUse(1, "Meter", "PropertyReference"));

    // A reference that a field read or a readonly member hands out of a temporary copy is the reference that the stored value holds:
    // no non-copyable value is copied, and the copy does no harm. The reference is judged as if it were read in place from the stored
    // value, here from an element of an array: it is stored, so returning it, moving it out, reading an element of it by value,
    // awaiting it and enumerating it are reported as they are there.
    [TestMethod]
    public Task ListedMember_ReferenceReadOutOfATemporaryCopy_IsJudgedAsReadInPlace() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        [NonCopyable]
        record struct Glyph(ushort GlyphId);

        record struct Plain(ushort Id);

        [NonCopyable]
        record struct Cluster(int end, LinkedListNode<Glyph> glyphLast, LinkedListNode<Plain> plainLast);

        [NonCopyable]
        struct Job
        {
            private List<Guard> _guards;

            public Task<Guard> Pending;

            public readonly Task<Guard> Running => Pending;

            public readonly List<Guard> Guards => _guards;

            public readonly List<Guard> Snapshot() => new();
        }

        sealed class Shaper
        {
            private static List<Guard>? s_kept;

            private readonly LinkedList<Cluster> _breaks = new();
            private readonly LinkedList<Glyph> _glyphs = new();
            private readonly LinkedList<Plain> _plains = new();
            private readonly List<Cluster> _list = new();
            private readonly Cluster[] _array = new Cluster[4];
            private readonly List<Job> _jobs = new();
            private readonly Job[] _jobArray = new Job[4];

            void Read(LinkedListNode<Glyph> g, LinkedListNode<Cluster> node, int i)
            {
                int end = _breaks.Last?.Value.end ?? 0;
                var next = _breaks.Last?.Value.glyphLast?.Next ?? _glyphs.First!;
                var last = _breaks.Last!.Value.glyphLast;
                bool same = g == node.Value.glyphLast || g == _list[i].glyphLast || g == _list[^1].glyphLast || g == _array[i].glyphLast;
                var plain = _breaks.Last?.Value.plainLast?.Next ?? _plains.First!;
                int count = _list[i].glyphLast.List!.Count + _list[^1].glyphLast.List!.Count + _jobs[^1].Guards.Count + _jobs[i].Pending.Id;
            }

            // The method does not own what it returns.
            LinkedListNode<Glyph> NextGlyph() => {|#0:_breaks.Last?.Value.glyphLast?.Next ?? _glyphs.First!|};

            LinkedListNode<Glyph> LastGlyph() => {|#1:_breaks.Last!.Value.glyphLast|};

            LinkedListNode<Glyph> ByIndex(int i) => {|#2:_list[i].glyphLast|};

            LinkedListNode<Glyph> FromTheEnd() => {|#3:_list[^1].glyphLast|};

            LinkedListNode<Glyph> InPlace(int i) => {|#4:_array[i].glyphLast|};

            List<Guard> GuardsByIndex(int i) => {|#5:_jobs[i].Guards|};

            List<Guard> GuardsFromTheEnd() => {|#6:_jobs[^1].Guards|};

            List<Guard> GuardsInPlace(int i) => {|#7:_jobArray[i].Guards|};

            // Nor is a local that it is put in the method's own.
            List<Guard> ThroughLocal(int i)
            {
                var guards = _jobs[^1].Guards;
                return {|#8:guards|};
            }

            // What a readonly method of checked code hands out is what its body is checked to hand out, wherever it is called.
            List<Guard> Snapshots(int i) => i > 0 ? _jobs[i].Snapshot() : i < 0 ? _jobs[^1].Snapshot() : _jobArray[i].Snapshot();

            // An element that is read by value out of the reference is a copy of what the stored list holds.
            void Elements(int i)
            {
                Glyph a = {|#9:_list[i].glyphLast.Value|};
                Glyph b = {|#10:_list[^1].glyphLast.Value|};
                Glyph c = {|#11:_array[i].glyphLast.Value|};
                Guard d = {|#12:_jobs[i].Guards[0]|};
                Guard e = {|#13:_jobs[^1].Guards[0]|};
                Guard f = {|#14:_jobArray[i].Guards[0]|};
                Guard g = {|#15:_jobs[^1].Running.Result|};
                Guard h = {|#16:_jobArray[i].Running.Result|};
            }

            async Task Awaited(int i)
            {
                Guard a = {|#17:await _jobs[i].Running|};
                Guard b = {|#18:await _jobs[^1].Pending|};
                Guard c = {|#19:await _jobArray[i].Running|};
            }

            void Enumerated(int i)
            {
                foreach (var a in {|#20:_jobs[i].Guards|}) { }
                foreach (var b in {|#21:_jobs[^1].Guards|}) { }
                foreach (var c in {|#22:_jobArray[i].Guards|}) { }
            }

            // A stored container that is kept is kept as it is, and one that is moved out of a local that is not the method's own is not
            // the method's to move.
            void Kept(int i)
            {
                s_kept = _jobs[i].Guards;
                s_kept = _jobs[^1].Guards;
                s_kept = _jobArray[i].Guards;

                var fromTheEnd = _jobs[^1].Guards;
                var inPlace = _jobArray[i].Guards;
                s_kept = NonCopyable.Move(ref {|#23:fromTheEnd|});
                s_kept = NonCopyable.Move(ref {|#24:inPlace|});
            }
        }

        {{Sources.Guard}}
        """,
        Verify.UnownedContainerReturned(0, "Shaper.NextGlyph()", "System.Collections.Generic.LinkedListNode<Glyph>"),
        Verify.UnownedContainerReturned(1, "Shaper.LastGlyph()", "System.Collections.Generic.LinkedListNode<Glyph>"),
        Verify.UnownedContainerReturned(2, "Shaper.ByIndex(int)", "System.Collections.Generic.LinkedListNode<Glyph>"),
        Verify.UnownedContainerReturned(3, "Shaper.FromTheEnd()", "System.Collections.Generic.LinkedListNode<Glyph>"),
        Verify.UnownedContainerReturned(4, "Shaper.InPlace(int)", "System.Collections.Generic.LinkedListNode<Glyph>"),
        Verify.UnownedContainerReturned(5, "Shaper.GuardsByIndex(int)", "System.Collections.Generic.List<Guard>"),
        Verify.UnownedContainerReturned(6, "Shaper.GuardsFromTheEnd()", "System.Collections.Generic.List<Guard>"),
        Verify.UnownedContainerReturned(7, "Shaper.GuardsInPlace(int)", "System.Collections.Generic.List<Guard>"),
        Verify.UnownedContainerReturned(8, "Shaper.ThroughLocal(int)", "System.Collections.Generic.List<Guard>"),
        Verify.ReadFromStoredContainer(9, "'LinkedListNode<T>.Value'", "Glyph", canBeMoved: false),
        Verify.ReadFromStoredContainer(10, "'LinkedListNode<T>.Value'", "Glyph", canBeMoved: false),
        Verify.ReadFromStoredContainer(11, "'LinkedListNode<T>.Value'", "Glyph", canBeMoved: false),
        Verify.ReadFromStoredContainer(12, "'List<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(13, "'List<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(14, "'List<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(15, "'Task<TResult>.Result'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(16, "'Task<TResult>.Result'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(17, "'await'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(18, "'await'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(19, "'await'", "Guard", canBeMoved: false),
        Verify.ForEachOverStoredList(20, "Guard", "a", "list"),
        Verify.ForEachOverStoredList(21, "Guard", "b", "list"),
        Verify.ForEachOverStoredList(22, "Guard", "c", "list"),
        Verify.ContainerMovedFromUnowned(23, "System.Collections.Generic.List<Guard>", "fromTheEnd"),
        Verify.ContainerMovedFromUnowned(24, "System.Collections.Generic.List<Guard>", "inPlace"));

    // An index from the end and a range on a temporary copy call the length and the indexer or the Slice on it, each judged as where it
    // is written out: where all of them are readonly, the copy is only read, and a container that the indexer or the Slice hands out is
    // judged as read in place. Where one of them is not readonly, the copy stays reported, as it is for the written-out form.
    [TestMethod]
    public Task ListedMember_IndexFromTheEndOrARangeOfATemporaryCopy_IsJudgedAsWrittenOut() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        [NonCopyable]
        struct Lists
        {
            private List<Guard> _guards;

            public readonly int Count => 1;

            public readonly List<Guard> this[int i] => _guards;

            public readonly List<Guard> Slice(int start, int length) => new();
        }

        [NonCopyable]
        struct ChangingLists
        {
            private List<Guard> _guards;

            public int Count => 1;

            public List<Guard> this[int i] => _guards;

            public List<Guard> Slice(int start, int length) => new();
        }

        [NonCopyable]
        struct Numbers
        {
            public readonly int Count => 1;

            public readonly int this[int i] => i;
        }

        sealed class C
        {
            private readonly List<Lists> _lists = new();
            private readonly List<ChangingLists> _changing = new();
            private readonly List<Numbers> _numbers = new();

            int Counted(int i) => _lists[i][0].Count + _lists[i][^1].Count + _lists[i][1..].Count + _lists[i].Slice(1, 1).Count;

            int Numbered(int i) => _numbers[i][0] + _numbers[i][^1];

            Guard ByIndex(int i) => {|#0:_lists[i][0][0]|};

            Guard FromTheEnd(int i) => {|#1:_lists[i][^1][0]|};

            int Changing(int i) => {|#2:_changing[i]|}[0].Count + {|#3:_changing[i]|}[^1].Count + {|#4:_changing[i]|}[1..].Count;
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.ReadFromStoredContainer(2, "'List<T>.this[int]'", "ChangingLists"),
        Verify.ReadFromStoredContainer(3, "'List<T>.this[int]'", "ChangingLists"),
        Verify.ReadFromStoredContainer(4, "'List<T>.this[int]'", "ChangingLists"));

    // What comes out of a temporary copy and is not a reference that the stored value holds keeps the copy reported: a value of a type
    // that carries a non-copyable type, a value of a marked type parameter, and a container that a listed member makes out of the
    // copy, whose newness would come from the copy. So does a member that is not readonly, and a copy that is kept.
    [TestMethod]
    public Task ListedMember_WhatIsNoStoredReferenceOutOfATemporaryCopy_KeepsItReported() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        [NonCopyable]
        struct Bag
        {
            private Guard[] _guards;

            public Guard Inner;

            public readonly Guard First => default;

            public readonly (Guard guard, int id) Pair => default;

            public readonly Guard? Maybe => default;

            public readonly ImmutableArray<Guard> Items => default;

            public readonly Memory<Guard> Memory => _guards;

            public readonly Span<Guard> Span => _guards;

            public readonly List<Guard>.Enumerator GetEnumerator() => default;

            public List<Guard> Mutable => new();
        }

        sealed class C
        {
            private readonly List<Bag> _bags = new();
            private readonly List<ValueTask<Guard>> _tasks = new();
            private readonly List<Guard?> _maybes = new();

            void Carried(int i)
            {
                _ = {|#0:_bags[i]|}.First;
                _ = {|#1:_bags[^1]|}.First;
                _ = {|#2:_bags[i]|}.Pair;
                _ = {|#3:_bags[^1]|}.Maybe;
                _ = {|#4:_bags[i]|}.Items.Length;
                _ = {|#5:_bags[^1]|}.Items.Length;
                _ = {|#6:_bags[i]|}.Memory.Length;
                _ = {|#7:_bags[^1]|}.Span.Length;
                _ = {|#8:_bags[i]|}.GetEnumerator();
                _ = {|#9:_bags[^1]|}.GetEnumerator();
            }

            // A listed member hands out a container that is as new as what it was called on, which here is the copy.
            async Task Made(int i)
            {
                Task<Guard> a = {|#10:_tasks[i]|}.AsTask();
                Guard b = await {|#11:_tasks[^1]|}.AsTask();
                Guard c = {|#12:_tasks[i]|}.AsTask().Result;
                Guard d = {|#13:_tasks[^1]|}.GetAwaiter().GetResult();
                Guard e = {|#14:_maybes[i]|}.Value;
                Guard f = {|#15:_maybes[^1]|}.Value;
                bool done = _tasks[i].IsCompleted && _tasks[^1].IsCompleted && _maybes[^1].HasValue;
            }

            // A member that is not readonly changes the copy, and a pattern keeps a part of it.
            void Changed(int i)
            {
                _ = {|#16:_bags[i]|}.Mutable;
                _ = {|#17:_bags[^1]|}.Mutable;
                var kept = {|#18:_bags[^1]|};
                kept.Inner.Dispose();
                if ({|#19:_bags[^1]|} is { Inner: var inner }) { }
            }
        }

        sealed class Holder<[NonCopyable] T> where T : class
        {
            private readonly List<KeyValuePair<int, T>> _pairs = new();

            void Read(int i)
            {
                T a = {|#20:_pairs[i]|}.Value;
                T b = {|#21:_pairs[^1]|}.Value;
                int key = _pairs[i].Key + _pairs[^1].Key;
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(2, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(3, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(4, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(5, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(6, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(7, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(8, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(9, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(10, "'List<T>.this[int]'", "System.Threading.Tasks.ValueTask<Guard>"),
        Verify.ReadFromStoredContainer(11, "'List<T>.this[int]'", "System.Threading.Tasks.ValueTask<Guard>"),
        Verify.ReadFromStoredContainer(12, "'List<T>.this[int]'", "System.Threading.Tasks.ValueTask<Guard>"),
        Verify.ReadFromStoredContainer(13, "'List<T>.this[int]'", "System.Threading.Tasks.ValueTask<Guard>"),
        Verify.ReadFromStoredContainer(14, "'List<T>.this[int]'", "Guard?"),
        Verify.ReadFromStoredContainer(15, "'List<T>.this[int]'", "Guard?"),
        Verify.ReadFromStoredContainer(16, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(17, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(18, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(19, "'List<T>.this[int]'", "Bag"),
        Verify.ReadFromStoredContainer(20, "'List<T>.this[int]'", "System.Collections.Generic.KeyValuePair<int, T>"),
        Verify.ReadFromStoredContainer(21, "'List<T>.this[int]'", "System.Collections.Generic.KeyValuePair<int, T>"));

    // A member that makes a value of another type out of a stored container, as GetEnumerator makes an enumerator over a stored list,
    // hands out a new value that reads what the container still holds, and the message says so.
    [TestMethod]
    public Task MadeFromStoredContainer_NamesTheNewValueAndWhatItReads() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;

        class C
        {
            List<Guard> _list = new();

            void M()
            {
                var enumerator = {|#0:_list.GetEnumerator()|};
                enumerator.Dispose();
            }
        }

        {{Sources.Guard}}
        """,
        Verify.MadeFromStoredContainer(0, "'List<T>.GetEnumerator()'", "System.Collections.Generic.List<Guard>.Enumerator"));
}
