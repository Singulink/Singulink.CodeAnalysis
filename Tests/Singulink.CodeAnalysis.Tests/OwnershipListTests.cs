using Microsoft.CodeAnalysis.Testing;
using PrefixClassName.MsTest;

namespace Singulink.CodeAnalysis.Tests;

/// <summary>
/// Tests of the one list of what a method may do with a local that holds a container and still have it as its own, and of what the
/// method on the other side of a call is reported for.
/// </summary>
/// <remarks>
/// Docs: articles/rules/returning-containers.md.
/// </remarks>
[PrefixTestClass]
public class OwnershipListTests
{
    private const string Types = """
        using System;
        using System.Buffers;
        using System.Collections.Generic;
        using System.Runtime.CompilerServices;
        using System.Runtime.InteropServices;
        using Singulink.CodeAnalysis;

        delegate void Filler(List<Guard> list);

        sealed class Holder
        {
            public Guard Guard;
        }

        sealed class Bag<[NonCopyable] T>
        {
            private T _item = default!;

            public void Add(T item) => _item = NonCopyable.Move(ref item);
        }

        static class Box<[NonCopyable] T>
        {
            private static T s_item = default!;

            public static void Keep(T item) => s_item = NonCopyable.Move(ref item);
        }

        sealed class Wrapper
        {
            private List<Guard> _list = new();

            public static implicit operator Wrapper([Kept] List<Guard> list) => new() { _list = list };

            public static Wrapper operator +(Wrapper wrapper, [Kept] List<Guard> list) => new() { _list = list };
        }

        [InterpolatedStringHandler]
        ref struct KeepingHandler
        {
            public static List<Guard> Last = new();

            public KeepingHandler(int literalLength, int formattedCount) { }

            public void AppendLiteral(string text) { }

            public void AppendFormatted([Kept] List<Guard> list) => Last = list;
        }

        static class Extensions
        {
            public static List<Guard> Registered = new();

            extension([Kept] List<Guard> list)
            {
                public void Register() => Registered = list;
            }

            extension(List<Guard> list)
            {
                public int CountAll() => list.Count;
            }
        }
        """;

    [TestMethod]
    public Task OwnLocal_IsTheMethodsOwnByAListOfWhatIsAllowed() => Verify.AnalyzerAsync(
        $$"""
        {{Types}}

        class C
        {
            static List<Guard> s_cache = new();
            static Memory<Guard> s_memory;
            static ArraySegment<Guard> s_segment;

            static void Fill(List<Guard> list, RwLock rwLock) => list.Add(rwLock.Enter());
            static void Register(params List<Guard>[] lists) { }
            static void RegisterSpan(params ReadOnlySpan<List<Guard>> lists) { }
            static void Look(IReadOnlyList<Guard> list) { }
            static void Log(KeepingHandler message) { }
            static void Touch(ref Guard guard) { }
            static Memory<Guard> Window(Guard[] guards) => guards;

            [return: Borrowed]
            static List<Guard> EnsureNotEmpty(List<Guard> list) => list;

            // What is allowed: a method that only uses the list, a delegate of the same kind, members of the list itself, and elements
            // of an array that are used in place.
            List<Guard> Filled(RwLock rwLock, Filler fill)
            {
                var list = new List<Guard>();
                Fill(list, rwLock);
                fill(list);
                list.Add(rwLock.Enter());
                int count = list.Count + list.CountAll();
                return list;
            }

            // A view of the local that is made and used in one go leaves no view behind, and neither does a field of an object
            // that is given a new value.
            List<Guard> ViewedOnTheSpot(RwLock rwLock, bool failed)
            {
                var list = new List<Guard>();
                list.Add(rwLock.Enter());

                foreach (ref Guard guard in CollectionsMarshal.AsSpan(list))
                {
                    if (failed)
                        guard.Dispose();
                }

                CollectionsMarshal.AsSpan(list)[0].Value = 1;
                int length = CollectionsMarshal.AsSpan(list).Length;
                return list;
            }

            Holder FieldsFilled(RwLock rwLock)
            {
                var holder = new Holder();
                holder.Guard = rwLock.Enter();
                holder.Guard.Value = 2;
                return holder;
            }

            List<Guard> ViewKept()
            {
                var list = new List<Guard>();
                Span<Guard> span = CollectionsMarshal.AsSpan(list);
                return {|#21:list|};
            }

            Guard[] ElementsUsedInPlace(RwLock rwLock)
            {
                var guards = new Guard[2];
                guards[0] = rwLock.Enter();
                guards[0].Value = 1;
                guards[0].Dispose();
                Touch(ref guards[1]);
                guards[1] = NonCopyable.Move(ref guards[0]);
                return guards;
            }

            // A marked collection keeps what it is given.
            List<Guard> InAMarkedCollection(Bag<List<Guard>> bag)
            {
                var list = new List<Guard>();
                bag.Add(list);
                return {|#0:list|};
            }

            Guard[] InAStaticMarkedGeneric()
            {
                var guards = new Guard[1];
                Box<Guard[]>.Keep(guards);
                return {|#1:guards|};
            }

            List<Guard> InACollectionInitializer()
            {
                var list = new List<Guard>();
                var lists = new List<List<Guard>> { list };
                return {|#2:list|};
            }

            // A helper that hands its argument back gives a second reference to it.
            List<Guard> HandedBack()
            {
                var list = new List<Guard>();
                s_cache = EnsureNotEmpty(list);
                return {|#3:list|};
            }

            // The collection that the compiler makes for a 'params' parameter is another container that holds it.
            List<Guard> InAParamsArray()
            {
                var list = new List<Guard>();
                Register(list);
                return {|#4:list|};
            }

            List<Guard> InAParamsSpan()
            {
                var list = new List<Guard>();
                RegisterSpan(list);
                return {|#5:list|};
            }

            // A view of the local that is stored reaches its elements in place.
            Guard[] AsAView()
            {
                var guards = new Guard[1];
                s_memory = guards;
                return {|#6:guards|};
            }

            Guard[] AsASegment()
            {
                var guards = new Guard[1];
                s_segment = guards;
                return {|#7:guards|};
            }

            Guard[] AsAViewFromACall()
            {
                var guards = new Guard[1];
                s_memory = Window(guards);
                return {|#8:guards|};
            }

            Guard[] AsAViewFromTheFramework()
            {
                var guards = new Guard[1];
                s_memory = guards.AsMemory();
                return {|#9:guards|};
            }

            List<Guard> WithAViewHandedOut(out Span<Guard> span)
            {
                var list = new List<Guard>();
                span = CollectionsMarshal.AsSpan(list);
                return {|#10:list|};
            }

            // A conversion, an operator and a handler are not on the list, whatever their parameters say.
            List<Guard> ThroughAConversion()
            {
                var list = new List<Guard>();
                Wrapper wrapper = list;
                return {|#11:list|};
            }

            List<Guard> ThroughAnOperator(Wrapper wrapper)
            {
                var list = new List<Guard>();
                wrapper += list;
                return {|#12:list|};
            }

            List<Guard> ThroughAHandler()
            {
                var list = new List<Guard>();
                Log($"{list}");
                return {|#13:list|};
            }

            // The receiver of a member of an extension block is a parameter, and can be marked like one.
            List<Guard> ThroughAnExtensionBlock()
            {
                var list = new List<Guard>();
                list.Register();
                return {|#14:list|};
            }

            // Neither is a parameter of another type, or one of code that is not checked.
            List<Guard> AsAnInterface()
            {
                var list = new List<Guard>();
                Look(list);
                return {|#15:list|};
            }

            List<Guard> ToADelegateOverATypeParameter(Action<List<Guard>> fill)
            {
                var list = new List<Guard>();
                fill(list);
                return {|#16:list|};
            }

            Guard[] ToAPool()
            {
                var guards = new Guard[16];
                ArrayPool<Guard>.Shared.Return(guards);
                return {|#17:guards|};
            }

            // A local that is not the method's own is not one to move a container out of either.
            List<Guard> Moved(Bag<List<Guard>> bag)
            {
                var list = new List<Guard>();
                bag.Add(list);
                return {|#20:NonCopyable.Move(ref {|#18:list|})|};
            }

            // The last use allows less: a list that was passed to anything is not moved from.
            void AtTheLastUse(RwLock rwLock)
            {
                var list = new List<Guard>();
                Fill(list, rwLock);
                Guard first = {|#19:list[0]|};
            }
        }

        {{Sources.Guard}}
        """,
        Returned(0, "C.InAMarkedCollection(Bag<List<Guard>>)", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 142 it is passed to 'Bag<List<Guard>>.Add(List<Guard>)', which is taken to keep what a type parameter is given"),
        Returned(1, "C.InAStaticMarkedGeneric()", "Guard[]", because: "'guards' is not the method's own anywhere in the method, because on line 149 it is passed to 'Box<Guard[]>.Keep(Guard[])', which is taken to keep what a type parameter is given"),
        Returned(2, "C.InACollectionInitializer()", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 156 it is passed to 'List<List<Guard>>.Add(List<Guard>)', which is taken to keep what a type parameter is given"),
        Returned(3, "C.HandedBack()", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 164 it is passed to 'C.EnsureNotEmpty(List<Guard>)'"),
        Returned(4, "C.InAParamsArray()", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 172 it is passed to 'C.Register(params List<Guard>[])'"),
        Returned(5, "C.InAParamsSpan()", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 179 it is passed to 'C.RegisterSpan(params ReadOnlySpan<List<Guard>>)'"),
        Returned(6, "C.AsAView()", "Guard[]", because: "'guards' is not the method's own anywhere in the method, because on line 187 it is passed to 'Memory<Guard>.implicit operator Memory<Guard>(Guard[]?)'"),
        Returned(7, "C.AsASegment()", "Guard[]", because: "'guards' is not the method's own anywhere in the method, because on line 194 it is passed to 'ArraySegment<Guard>.implicit operator ArraySegment<Guard>(Guard[])'"),
        Returned(8, "C.AsAViewFromACall()", "Guard[]", because: "'guards' is not the method's own anywhere in the method, because on line 201 it is passed to 'C.Window(Guard[])', which hands out a view of it"),
        Returned(9, "C.AsAViewFromTheFramework()", "Guard[]", because: "'guards' is not the method's own anywhere in the method, because on line 208 it is passed to 'MemoryExtensions.AsMemory<Guard>(Guard[]?)', which hands out a view of it"),
        Returned(10, "C.WithAViewHandedOut(out Span<Guard>)", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 215 it is passed to 'CollectionsMarshal.AsSpan<Guard>(List<Guard>?)', which hands out a view of it"),
        Returned(11, "C.ThroughAConversion()", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 223 it is passed to 'Wrapper.implicit operator Wrapper(List<Guard>)', which keeps it"),
        Returned(12, "C.ThroughAnOperator(Wrapper)", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 230 it is passed to 'Wrapper.operator +(Wrapper, List<Guard>)', which keeps it"),
        Returned(13, "C.ThroughAHandler()", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 237 it is passed to an interpolated-string handler"),
        Returned(14, "C.ThroughAnExtensionBlock()", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 245 it is passed to 'Extensions.extension(List<Guard>).Register()', which keeps it"),
        Returned(15, "C.AsAnInterface()", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 253 it is passed to 'C.Look(IReadOnlyList<Guard>)'"),
        Returned(16, "C.ToADelegateOverATypeParameter(Action<List<Guard>>)", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 260 it is passed to 'Action<List<Guard>>.Invoke(List<Guard>)', which is taken to keep what a type parameter is given"),
        Returned(17, "C.ToAPool()", "Guard[]", because: "'guards' is not the method's own anywhere in the method, because on line 267 it is passed to 'ArrayPool<Guard>.Return(Guard[], bool)', which is taken to keep it: the type of its parameter mentions a type parameter that is not marked"),
        Returned(21, "C.ViewKept()", "System.Collections.Generic.List<Guard>", because: "'list' is not the method's own anywhere in the method, because on line 123 it is passed to 'CollectionsMarshal.AsSpan<Guard>(List<Guard>?)', which hands out a view of it"),
        Verify.ContainerMovedFromUnowned(18, "System.Collections.Generic.List<Guard>", "list", because: "on line 275 it is passed to 'Bag<List<Guard>>.Add(List<Guard>)', which is taken to keep what a type parameter is given"),
        Returned(20, "C.Moved(Bag<List<Guard>>)", "System.Collections.Generic.List<Guard>"),
        Verify.ReadFromStoredContainer(19, "'List<T>.this[int]'", "Guard"));

    [TestMethod]
    public Task Kept_WhatTheOtherSideOfACallKeeps() => Verify.AnalyzerAsync(
        $$"""
        {{Types}}

        static class Keeping
        {
            public static List<Guard> Kept = new();

            // The receiver of a member of an extension block is a parameter of the member.
            extension(List<Guard> list)
            {
                public void Keep() => Kept = {|#0:list|};

                public int Size => list.Count;
            }

            // An element of a parameter that holds containers is a container that the caller put in.
            public static void FirstOf(params List<Guard>[] lists) => Kept = {|#1:lists|}[0];

            public static void FirstOfSpan(params ReadOnlySpan<List<Guard>> lists) => Kept = {|#2:lists|}[0];

            public static void LastOf(List<List<Guard>> lists)
            {
                foreach (var list in lists)
                    Kept = {|#3:list|};
            }

            // A handler keeps what a parameter of it is marked to keep, and a method that passes its parameter on to that keeps it.
            public static void Logged(List<Guard> list) => Log($"{ {|#4:list|} }");

            public static void Formatted(List<Guard> list) => Format($"{list.Count}");

            static void Log(KeepingHandler message) { }

            static void Format(string message) { }
        }

        {{Sources.Guard}}
        """,
        Verify.KeepsUnmarkedParameter(0, "Keeping.extension(List<Guard>).Keep()", "list", "System.Collections.Generic.List<Guard>"),
        Verify.KeepsUnmarkedParameter(1, "Keeping.FirstOf(params List<Guard>[])", "lists", "System.Collections.Generic.List<Guard>[]"),
        Verify.KeepsUnmarkedParameter(2, "Keeping.FirstOfSpan(params ReadOnlySpan<List<Guard>>)", "lists", "System.ReadOnlySpan<System.Collections.Generic.List<Guard>>"),
        Verify.KeepsUnmarkedParameter(3, "Keeping.LastOf(List<List<Guard>>)", "lists", "System.Collections.Generic.List<System.Collections.Generic.List<Guard>>"),
        Verify.KeepsUnmarkedParameter(4, "Keeping.Logged(List<Guard>)", "list", "System.Collections.Generic.List<Guard>"));

    // The mark against a delegate is judged as the mark against a base member is: by what the other side is taken to keep.
    [TestMethod]
    public Task Kept_AgainstADelegateIsJudgedByWhatTheDelegateIsTakenToKeep() => Verify.AnalyzerAsync(
        $$"""
        {{Types}}

        class C
        {
            static List<Guard> s_kept = new();

            static void Keep([Kept] List<Guard> list) => s_kept = list;

            void M()
            {
                Filler filler = {|#0:Keep|};

                // What is passed to a parameter whose type is a type parameter that is not marked is taken to be kept.
                Action<List<Guard>> action = Keep;
            }
        }

        {{Sources.Guard}}
        """,
        Verify.KeptNotOnDelegate(0, "list", "C.Keep(List<Guard>)", "Filler"));

    // A value that holds a container through a type argument of a type that contains its type holds a container all the same.
    [TestMethod]
    public Task OwnLocal_ThatHoldsContainersThroughAContainingTypeIsHeldToTheStrictList() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        struct Outer<[NonCopyable] T>
        {
            public struct Entry<[NonCopyable] U>
            {
                public T First;
                public U Second;
            }
        }

        class C
        {
            static void Fill(List<Outer<Task<Guard>>.Entry<Guard>> list) { }
            static void FillPlain(List<Outer<int>.Entry<Guard>> list) { }

            List<Outer<Task<Guard>>.Entry<Guard>> WithATaskInside()
            {
                var list = new List<Outer<Task<Guard>>.Entry<Guard>>();
                Fill(list);
                return {|#0:list|};
            }

            List<Outer<int>.Entry<Guard>> WithValuesOnly()
            {
                var list = new List<Outer<int>.Entry<Guard>>();
                FillPlain(list);
                return list;
            }
        }

        {{Sources.Guard}}
        """,
        Returned(0, "C.WithATaskInside()", "System.Collections.Generic.List<Outer<System.Threading.Tasks.Task<Guard>>.Entry<Guard>>", because: "'list' is not the method's own anywhere in the method, because on line 22 it is passed to 'C.Fill(List<Outer<Task<Guard>>.Entry<Guard>>)'"));

    private static DiagnosticResult Returned(int location, string method, string type, string? because = null, bool createdHere = true) =>
        Verify.UnownedContainerReturned(location, method, type, because, createdHere);

    // An index from the end and a range call a length and an indexer or Slice on the local, and are judged as those members written out:
    // the read of the length is a read of Count, an element that is read or assigned leaves the local the method's own, and a Slice
    // that hands out a view of the local, or the local itself, ends it in both forms, with the same message.
    [TestMethod]
    public Task OwnLocal_IndexFromTheEndAndRangeAreJudgedAsTheMembersWrittenOut() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        sealed class Ring<T>
        {
            public int Count => 0;

            public T this[int index] { get => default!; set { } }

            public Ring<T> Slice(int start, int length) => new();
        }

        sealed class Viewed<T>
        {
            public int Count => 0;

            public T this[int index] => default!;

            public Span<T> Slice(int start, int length) => default;
        }

        sealed class Selfish<T>
        {
            public int Count => 0;

            public T this[int index] => default!;

            [return: Borrowed]
            public Selfish<T> Slice(int start, int length) => this;
        }

        sealed class C
        {
            Guard Last() { var list = new List<Guard>(); return list[^1]; }

            Guard LastWrittenOut() { var list = new List<Guard>(); return list[list.Count - 1]; }

            List<Guard> ReadThenReturned()
            {
                var list = new List<Guard>();
                int width = list[^1].Value;
                return list;
            }

            List<Guard> ReadThenReturnedWrittenOut()
            {
                var list = new List<Guard>();
                int width = list[list.Count - 1].Value;
                return list;
            }

            Guard ReadThenFirst()
            {
                var list = new List<Guard>();
                int width = list[^1].Value;
                return list[0];
            }

            List<Guard> ReadThenMoved()
            {
                var list = new List<Guard>();
                int width = list[^1].Value;
                return NonCopyable.Move(ref list);
            }

            int ReadThenEnumerated()
            {
                var list = new List<Guard>();
                int width = list[^1].Value;

                foreach (var guard in list)
                    width += guard.Value;

                return width;
            }

            Ring<Guard> Sliced() { var ring = new Ring<Guard>(); return ring[1..]; }

            Ring<Guard> SlicedWrittenOut() { var ring = new Ring<Guard>(); return ring.Slice(1, ring.Count - 1); }

            Ring<Guard> Assigned()
            {
                var ring = new Ring<Guard>();
                ring[^1] = new Guard();
                return ring;
            }

            Ring<Guard> AssignedWrittenOut()
            {
                var ring = new Ring<Guard>();
                ring[ring.Count - 1] = new Guard();
                return ring;
            }

            Viewed<Guard> View()
            {
                var viewed = new Viewed<Guard>();
                var rest = viewed[1..];
                return {|#0:viewed|};
            }

            Viewed<Guard> ViewWrittenOut()
            {
                var viewed = new Viewed<Guard>();
                var rest = viewed.Slice(1, viewed.Count - 1);
                return {|#1:viewed|};
            }

            Selfish<Guard> Itself()
            {
                var selfish = new Selfish<Guard>();
                var rest = selfish[1..];
                return {|#2:selfish|};
            }

            Selfish<Guard> ItselfWrittenOut()
            {
                var selfish = new Selfish<Guard>();
                var rest = selfish.Slice(1, selfish.Count - 1);
                return {|#3:selfish|};
            }
        }

        {{Sources.Guard}}
        """,
        """
        M:Ring`1.#ctor
        P:Ring`1.Count
        P:Ring`1.Item(System.Int32)
        M:Ring`1.Slice(System.Int32,System.Int32)
        M:Viewed`1.#ctor
        P:Viewed`1.Count
        P:Viewed`1.Item(System.Int32)
        M:Viewed`1.Slice(System.Int32,System.Int32)
        M:Selfish`1.#ctor
        P:Selfish`1.Count
        P:Selfish`1.Item(System.Int32)
        M:Selfish`1.Slice(System.Int32,System.Int32)
        """,
        Returned(0, "C.View()", "Viewed<Guard>", SliceOf("viewed", 99, "Viewed<Guard>")),
        Returned(1, "C.ViewWrittenOut()", "Viewed<Guard>", SliceOf("viewed", 106, "Viewed<Guard>")),
        Returned(2, "C.Itself()", "Selfish<Guard>", SliceOf("selfish", 113, "Selfish<Guard>")),
        Returned(3, "C.ItselfWrittenOut()", "Selfish<Guard>", SliceOf("selfish", 120, "Selfish<Guard>")));

#if NET11_0_OR_GREATER
    // The compiler of the newer SDK takes the Slice and the length behind a range from an extension block as well, which is given the
    // local as its receiver: a range is judged as the Slice and the length written out. A Slice that only uses the local leaves it the
    // method's own, and a length of an extension block is read as by name, with the same message.
    [TestMethod]
    public Task OwnLocal_RangeOverAnExtensionIsJudgedAsTheMembersWrittenOut() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;

        static class Slicing
        {
            extension(Stack<Guard> stack)
            {
                public int Slice(int start, int length) => length;
            }

            extension(IEnumerable<Guard> guards)
            {
                public int Length => 0;

                public int Slice(int start, int length) => length;
            }
        }

        sealed class C
        {
            Stack<Guard> OwnLength()
            {
                var stack = new Stack<Guard>();
                int count = stack[1..];
                return stack;
            }

            Stack<Guard> OwnLengthWrittenOut()
            {
                var stack = new Stack<Guard>();
                int count = stack.Slice(1, stack.Count - 1);
                return stack;
            }

            IEnumerable<Guard> LengthOfExtension()
            {
                IEnumerable<Guard> guards = new List<Guard>();
                int count = guards[1..];
                return {|#0:guards|};
            }

            IEnumerable<Guard> LengthOfExtensionWrittenOut()
            {
                IEnumerable<Guard> guards = new List<Guard>();
                int count = guards.Slice(1, guards.Length - 1);
                return {|#1:guards|};
            }
        }

        {{Sources.Guard}}
        """,
        Returned(0, "C.LengthOfExtension()", "System.Collections.Generic.IEnumerable<Guard>", LengthOf(37)),
        Returned(1, "C.LengthOfExtensionWrittenOut()", "System.Collections.Generic.IEnumerable<Guard>", LengthOf(44)));

    private static string LengthOf(int line) =>
        $"'guards' is not the method's own anywhere in the method, because on line {line} 'Slicing.extension(IEnumerable<Guard>).Length' can hand out a view of it or take in what something else holds";

    // The length of an extension block behind an index from the end is read after the indexer, as the argument of the written-out
    // form is: where the indexer ends the local being the method's own first, as an assignment through it does, the message gives
    // that reason in both forms, and where it does not, the length's.
    [TestMethod]
    public async Task OwnLocal_IndexFromTheEndOverAnExtensionLengthGivesTheReasonOfTheWrittenOutForm()
    {
        var test = new Verify.Test {
            TestCode = """
                using System.Collections.Generic;
                using Singulink.CodeAnalysis;

                [NonCopyable]
                struct Meter
                {
                    public int Value;

                    public static Meter operator +(Meter meter, int amount) => meter;

                    public static Meter operator ++(Meter meter) => meter;
                }

                sealed class Ring<T>
                {
                    public T[] Items = new T[4];

                    public T this[int i] { get => Items[i]; set => Items[i] = value; }
                }

                sealed class KeptRing<T>
                {
                    public T[] Items = new T[4];

                    public T this[int i] { get => Items[i]; set => Items[i] = value; }
                }

                static class Counting
                {
                    public static readonly List<KeptRing<Meter>> Kept = new();

                    extension(Ring<Meter> ring)
                    {
                        public int Count => ring.Items.Length;
                    }

                    extension([Kept] KeptRing<Meter> ring)
                    {
                        public int Count
                        {
                            get
                            {
                                Kept.Add(ring);
                                return ring.Items.Length;
                            }
                        }
                    }
                }

                sealed class C
                {
                    static Meter s_meter;

                    Ring<Meter> Compound() { var ring = new Ring<Meter>(); {|#0:ring[^1]|} += 1; return {|#1:ring|}; }

                    Ring<Meter> CompoundWrittenOut() { var ring = new Ring<Meter>(); {|#2:ring[ring.Count - 1]|} += 1; return {|#3:ring|}; }

                    Ring<Meter> Assigned() { var ring = new Ring<Meter>(); ring[^1] = {|#4:s_meter|}; return {|#5:ring|}; }

                    Ring<Meter> AssignedWrittenOut() { var ring = new Ring<Meter>(); ring[ring.Count - 1] = {|#6:s_meter|}; return {|#7:ring|}; }

                    KeptRing<Meter> Incremented() { var ring = new KeptRing<Meter>(); {|#8:ring[^1]|}++; return {|#9:ring|}; }

                    KeptRing<Meter> IncrementedWrittenOut() { var ring = new KeptRing<Meter>(); {|#10:ring[ring.Count - 1]|}++; return {|#11:ring|}; }

                    KeptRing<Meter> Read() { var ring = new KeptRing<Meter>(); Meter meter = {|#12:ring[^1]|}; return {|#13:ring|}; }

                    KeptRing<Meter> ReadWrittenOut() { var ring = new KeptRing<Meter>(); Meter meter = {|#14:ring[ring.Count - 1]|}; return {|#15:ring|}; }
                }
                """,
        };

        test.TestState.AdditionalFiles.Add((Verify.ListFileName, """
            M:Ring`1.#ctor
            P:Ring`1.Item(System.Int32)
            M:KeptRing`1.#ctor
            P:KeptRing`1.Item(System.Int32)
            """));

        test.ExpectedDiagnostics.AddRange([
            Verify.ReadFromStoredContainer(0, "'Ring<T>.this[int]'", "Meter", ByIndexer(54, "Ring<Meter>")),
            Verify.UnownedContainerReturned(1, "C.Compound()", "Ring<Meter>", ByIndexer(54, "Ring<Meter>")),
            Verify.ReadFromStoredContainer(2, "'Ring<T>.this[int]'", "Meter", ByIndexer(56, "Ring<Meter>")),
            Verify.UnownedContainerReturned(3, "C.CompoundWrittenOut()", "Ring<Meter>", ByIndexer(56, "Ring<Meter>")),
            Verify.CopyByAssignment(4, "Meter"),
            Verify.UnownedContainerReturned(5, "C.Assigned()", "Ring<Meter>", ByIndexer(58, "Ring<Meter>")),
            Verify.CopyByAssignment(6, "Meter"),
            Verify.UnownedContainerReturned(7, "C.AssignedWrittenOut()", "Ring<Meter>", ByIndexer(60, "Ring<Meter>")),
            Verify.CopyOfStoredValue(8, "'Meter.operator ++(Meter)' receives", "Meter"),
            Verify.ReadFromStoredContainer(8, "'KeptRing<T>.this[int]'", "Meter", ByIndexer(62, "KeptRing<Meter>")),
            Verify.UnownedContainerReturned(9, "C.Incremented()", "KeptRing<Meter>", ByIndexer(62, "KeptRing<Meter>")),
            Verify.CopyOfStoredValue(10, "'Meter.operator ++(Meter)' receives", "Meter"),
            Verify.ReadFromStoredContainer(10, "'KeptRing<T>.this[int]'", "Meter", ByIndexer(64, "KeptRing<Meter>")),
            Verify.UnownedContainerReturned(11, "C.IncrementedWrittenOut()", "KeptRing<Meter>", ByIndexer(64, "KeptRing<Meter>")),
            Verify.ReadFromStoredContainer(12, "'KeptRing<T>.this[int]'", "Meter", ByKeptLength(66)),
            Verify.UnownedContainerReturned(13, "C.Read()", "KeptRing<Meter>", ByKeptLength(66)),
            Verify.ReadFromStoredContainer(14, "'KeptRing<T>.this[int]'", "Meter", ByKeptLength(68)),
            Verify.UnownedContainerReturned(15, "C.ReadWrittenOut()", "KeptRing<Meter>", ByKeptLength(68)),
        ]);

        await test.RunAsync();

        static string ByIndexer(int line, string type) =>
            $"'ring' is not the method's own anywhere in the method, because on line {line} '{type}.this[int]' can hand out a view of it or take in what something else holds";

        static string ByKeptLength(int line) =>
            $"'ring' is not the method's own anywhere in the method, because on line {line} it is passed to 'Counting.extension(KeptRing<Meter>).Count', which keeps it";
    }

#endif

    private static string SliceOf(string local, int line, string type) =>
        $"'{local}' is not the method's own anywhere in the method, because on line {line} '{type}.Slice(int, int)' can keep it, hand out a view of it or take in what something else holds";

    // A parameter whose type is a type parameter keeps what it is given, marked or not, by value or by reference: that is what a caller
    // assumes of 'bag.Add(list)'. So a method that passes its own container parameter to one keeps that parameter.
    [TestMethod]
    public Task Kept_PassingAParameterToATypeParameterOfAMarkedGenericKeepsIt() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        sealed class Bag<[NonCopyable] T>
        {
            private T[] _items = new T[4];
            private int _count;

            public void Add(T item) => _items[_count++] = NonCopyable.Move(ref item);

            public void AddByReference(ref T item) => _items[_count++] = NonCopyable.Move(ref item);

            public void AddReadOnly(in T item) { }

            public int Count => _count;
        }

        static class Slot<[NonCopyable] T>
        {
            public static T? Value;
        }

        static class Registry
        {
            static readonly Bag<List<Guard>> s_registered = new();

            static void Register(List<Guard> guards) => s_registered.Add({|#0:guards|});

            static void RegisterByReference(List<Guard> guards) => s_registered.AddByReference(ref {|#1:guards|});

            static void RegisterReadOnly(List<Guard> guards) => s_registered.AddReadOnly(in {|#2:guards|});

            static void Put<[NonCopyable] T>(ref T value) => Slot<T>.Value = NonCopyable.Move(ref value);

            static void RegisterByAMethod(List<Guard> guards) => Put(ref {|#3:guards|});

            // With the mark the method says so, and its callers know.
            static void RegisterMarked([Kept] List<Guard> guards) => s_registered.Add(guards);

            // A parameter of the container's own type only uses what it is given.
            static int Count(List<Guard> guards) => Measure(guards);

            static int Measure(List<Guard> guards) => guards.Count;

            // The caller of a method that keeps is told by the mark alone.
            static List<Guard> Make(RwLock rwLock)
            {
                var guards = rwLock.CreateGuards();
                RegisterMarked(guards);
                return {|#4:guards|};
            }
        }

        {{Sources.Guard}}
        """,
        Verify.KeepsUnmarkedParameter(0, "Registry.Register(List<Guard>)", "guards", "System.Collections.Generic.List<Guard>"),
        Verify.KeepsUnmarkedParameter(1, "Registry.RegisterByReference(List<Guard>)", "guards", "System.Collections.Generic.List<Guard>"),
        Verify.KeepsUnmarkedParameter(2, "Registry.RegisterReadOnly(List<Guard>)", "guards", "System.Collections.Generic.List<Guard>"),
        Verify.KeepsUnmarkedParameter(3, "Registry.RegisterByAMethod(List<Guard>)", "guards", "System.Collections.Generic.List<Guard>"),
        Verify.UnownedContainerReturned(4, "Registry.Make(RwLock)", "System.Collections.Generic.List<Guard>", because: "'guards' is not the method's own anywhere in the method, because on line 49 it is passed to 'Registry.RegisterMarked(List<Guard>)', which keeps it"));

    // A method that goes on after it has returned keeps what it still uses: an iterator every container parameter that it uses, and an
    // 'async' method every one that it uses on a path after an 'await'.
    [TestMethod]
    public Task Kept_AnIteratorAndAnAsyncMethodKeepWhatTheyUseAfterTheyHaveReturned() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using System.Runtime.InteropServices;
        using System.Threading;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        static class Later
        {
            static async Task ReleaseLaterAsync(List<Guard> guards, SemaphoreSlim gate)
            {
                await gate.WaitAsync();

                foreach (ref Guard g in CollectionsMarshal.AsSpan({|#0:guards|}))
                    g.Dispose();
            }

            static IEnumerable<int> ReleaseLater(List<Guard> guards)
            {
                foreach (ref Guard g in CollectionsMarshal.AsSpan({|#1:guards|}))
                    g.Dispose();

                yield break;
            }

            // The caller takes its local to be its own after either call.
            static List<Guard> Make(RwLock rwLock, SemaphoreSlim gate, out Task pending, out IEnumerable<int> later)
            {
                var guards = rwLock.CreateGuards();
                pending = ReleaseLaterAsync(guards, gate);
                later = ReleaseLater(guards);
                return guards;
            }

            // With the mark the method says so, and its caller is told.
            static async Task ReleaseMarkedAsync([Kept] List<Guard> guards, SemaphoreSlim gate)
            {
                await gate.WaitAsync();
                guards.Clear();
            }

            static IEnumerable<int> ReleaseMarked([Kept] List<Guard> guards)
            {
                guards.Clear();
                yield break;
            }

            static List<Guard> MakeForMarked(RwLock rwLock, SemaphoreSlim gate, out Task pending)
            {
                var guards = rwLock.CreateGuards();
                pending = ReleaseMarkedAsync(guards, gate);
                return {|#2:guards|};
            }

            static List<Guard> MakeForMarkedIterator(RwLock rwLock, out IEnumerable<int> later)
            {
                var guards = rwLock.CreateGuards();
                later = ReleaseMarked(guards);
                return {|#3:guards|};
            }

            // What an 'async' method does before its first 'await' runs during the call: the method keeps nothing. That the task is not
            // the method's own to read from is another matter.
            static async Task<Guard> Wrap(Task<Guard> inner) => {|#15:await inner|};

            static async Task CountFirstAsync(List<Guard> guards, SemaphoreSlim gate)
            {
                int count = guards.Count;
                await gate.WaitAsync();
                Console.WriteLine(count);
            }

            static async Task DelayAsync(List<Guard> guards)
            {
                await Task.Delay(guards.Count);
            }

            // A use in one branch after an 'await' is a use after it.
            static async Task InOneBranchAsync(List<Guard> guards, SemaphoreSlim gate, bool flag)
            {
                await gate.WaitAsync();

                if (flag)
                    {|#4:guards|}.Clear();
            }

            // A loop comes back to the use.
            static async Task InALoopAsync(List<Guard> guards, SemaphoreSlim gate)
            {
                for (int i = 0; i < 2; i++)
                {
                    {|#5:guards|}.Clear();
                    await gate.WaitAsync();
                }
            }

            // A local that holds the container is the container.
            static async Task ThroughALocalAsync(List<Guard> guards, SemaphoreSlim gate)
            {
                var held = guards;
                await gate.WaitAsync();
                {|#6:held|}.Clear();
            }

            // The 'await' of an 'await foreach' and of an 'await using' counts.
            static async Task AfterAwaitForEachAsync(List<Guard> guards, IAsyncEnumerable<int> numbers)
            {
                guards.Clear();

                await foreach (int number in numbers)
                    {|#7:guards|}.Clear();
            }

            static async Task AfterAwaitUsingAsync(List<Guard> guards, IAsyncDisposable resource)
            {
                await using (resource)
                    guards.Clear();

                {|#8:guards|}.Clear();
            }

            // An async iterator is both.
            static async IAsyncEnumerable<int> EnumerateAsync(List<Guard> guards)
            {
                {|#9:guards|}.Clear();
                await Task.Yield();
                yield return 1;
            }

            // A lambda and a local function are judged the same way, where the delegate that the lambda is made as does not keep what it
            // is given. A delegate whose parameter is of a type parameter, as that of Func<T, TResult> is, keeps it: see ContainerOwnershipTests.
            delegate Task Release(List<Guard> guards);

            static void Functions(SemaphoreSlim gate)
            {
                Release lambda = async guards =>
                {
                    await gate.WaitAsync();
                    {|#10:guards|}.Clear();
                };

                async Task LocalAsync(List<Guard> guards)
                {
                    await gate.WaitAsync();
                    {|#11:guards|}.Clear();
                }

                IEnumerable<int> Local(List<Guard> guards)
                {
                    {|#12:guards|}.Clear();
                    yield break;
                }
            }
        }

        // The mark is in the signature, so an interface whose implementation needs it needs it too.
        interface IReleaser
        {
            Task ReleaseAsync(List<Guard> guards, SemaphoreSlim gate);

            Task ReleaseMarkedAsync([Kept] List<Guard> guards, SemaphoreSlim gate);
        }

        sealed class Releaser : IReleaser
        {
            public async Task ReleaseAsync([Kept] List<Guard> {|#13:guards|}, SemaphoreSlim gate)
            {
                await gate.WaitAsync();
                guards.Clear();
            }

            public async Task ReleaseMarkedAsync([Kept] List<Guard> guards, SemaphoreSlim gate)
            {
                await gate.WaitAsync();
                guards.Clear();
            }
        }

        sealed class UnmarkedReleaser : IReleaser
        {
            public async Task ReleaseAsync(List<Guard> guards, SemaphoreSlim gate)
            {
                await gate.WaitAsync();
                {|#14:guards|}.Clear();
            }

            public Task ReleaseMarkedAsync([Kept] List<Guard> guards, SemaphoreSlim gate) => Task.CompletedTask;
        }

        {{Sources.Guard}}
        """,
        Verify.KeepsParameterAfterReturning(0, "Later.ReleaseLaterAsync(List<Guard>, SemaphoreSlim)", "guards", "System.Collections.Generic.List<Guard>"),
        Verify.KeepsParameterAfterReturning(1, "Later.ReleaseLater(List<Guard>)", "guards", "System.Collections.Generic.List<Guard>", isIterator: true),
        Verify.UnownedContainerReturned(2, "Later.MakeForMarked(RwLock, SemaphoreSlim, out Task)", "System.Collections.Generic.List<Guard>", because: "'guards' is not the method's own anywhere in the method, because on line 51 it is passed to 'Later.ReleaseMarkedAsync(List<Guard>, SemaphoreSlim)', which keeps it"),
        Verify.UnownedContainerReturned(3, "Later.MakeForMarkedIterator(RwLock, out IEnumerable<int>)", "System.Collections.Generic.List<Guard>", because: "'guards' is not the method's own anywhere in the method, because on line 58 it is passed to 'Later.ReleaseMarked(List<Guard>)', which keeps it"),
        Verify.ReadFromStoredContainer(15, "'await'", "Guard"),
        Verify.KeepsParameterAfterReturning(4, "Later.InOneBranchAsync(List<Guard>, SemaphoreSlim, bool)", "guards", "System.Collections.Generic.List<Guard>"),
        Verify.KeepsParameterAfterReturning(5, "Later.InALoopAsync(List<Guard>, SemaphoreSlim)", "guards", "System.Collections.Generic.List<Guard>"),
        Verify.KeepsParameterAfterReturning(6, "Later.ThroughALocalAsync(List<Guard>, SemaphoreSlim)", "guards", "System.Collections.Generic.List<Guard>"),
        Verify.KeepsParameterAfterReturning(7, "Later.AfterAwaitForEachAsync(List<Guard>, IAsyncEnumerable<int>)", "guards", "System.Collections.Generic.List<Guard>"),
        Verify.KeepsParameterAfterReturning(8, "Later.AfterAwaitUsingAsync(List<Guard>, IAsyncDisposable)", "guards", "System.Collections.Generic.List<Guard>"),
        Verify.KeepsParameterAfterReturning(9, "Later.EnumerateAsync(List<Guard>)", "guards", "System.Collections.Generic.List<Guard>", isIterator: true),
        Verify.KeepsParameterAfterReturning(10, "lambda expression", "guards", "System.Collections.Generic.List<Guard>"),
        Verify.KeepsParameterAfterReturning(11, "LocalAsync(List<Guard>)", "guards", "System.Collections.Generic.List<Guard>"),
        Verify.KeepsParameterAfterReturning(12, "Local(List<Guard>)", "guards", "System.Collections.Generic.List<Guard>", isIterator: true),
        Verify.KeptNotOnBaseMember(13, "guards", "Releaser.ReleaseAsync(List<Guard>, SemaphoreSlim)", "IReleaser.ReleaseAsync(List<Guard>, SemaphoreSlim)"),
        Verify.KeepsParameterAfterReturning(14, "UnmarkedReleaser.ReleaseAsync(List<Guard>, SemaphoreSlim)", "guards", "System.Collections.Generic.List<Guard>"));

    private const string ListOfGuardsType = "System.Collections.Generic.List<Guard>";

    // An operation that is allowed is allowed with every symbol that it carries. Each of these is a kind of operation that a container
    // parameter may be used in, and carries a member of the project that takes the container where nothing but what the compiler
    // bound shows it: the operator of a compound assignment or of an increment that is an instance member of an extension block, the
    // conversion that a '??' applies to its left side and that a deconstruction applies to an element, a lifted conversion, and the
    // method of a method group. The 'Slice' and the length behind a range or an index from the end, which the older of the two
    // compilers of these tests does not yet take from an extension, are in Kept_TheSliceAndTheCountBehindARangeAreJudged.
    [TestMethod]
    public Task Kept_EverySymbolThatAnAllowedOperationCarriesIsJudged() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        static class Tally
        {
            public static List<Guard>? Tallied;

            extension([Kept] List<Guard> guards)
            {
                public void operator +=(int count) => Tallied = guards;

                public void operator ++() => Tallied = guards;

                public void Register() => Tallied = guards;
            }
        }

        sealed class Handle
        {
            public static List<Guard>? Registered;

            public static readonly Handle None = new();

            public static implicit operator Handle([Kept] List<Guard> guards)
            {
                Registered = guards;
                return new Handle();
            }
        }

        struct Window
        {
            public static Memory<Guard> Last;

            public static implicit operator Window([Kept] Memory<Guard> window)
            {
                Last = window;
                return default;
            }
        }

        static class C
        {
            static void CompoundOfAnExtensionBlock(List<Guard> guards) => {|#0:guards|} += 1;

            static void IncrementOfAnExtensionBlock(List<Guard> guards) => {|#1:guards|}++;

            static void DeconstructionThatConverts(List<Guard> guards)
            {
                var pair = (guards, 1);
                (Handle handle, int count) = {|#2:pair|};
            }

            static void DeconstructionIntoVariables(List<Guard> guards)
            {
                var pair = (guards, 1);
                Handle handle;
                int count;
                (handle, count) = {|#3:pair|};
            }

            static void DeconstructionOfALiteral(List<Guard> guards)
            {
                (Handle handle, int count) = ({|#4:guards|}, 1);
            }

            static void DeconstructionInAForEach(List<(List<Guard> Guards, int Count)> pairs)
            {
                foreach ((Handle handle, int count) in {|#5:pairs|})
                {
                }
            }

            static void CoalesceThatConverts(List<Guard>? guards)
            {
                Handle handle = {|#6:guards|} ?? Handle.None;
            }

            static void LiftedConversion(Memory<Guard>? window)
            {
                Window? converted = {|#7:window|};
            }

            static void MethodGroup(List<Guard> guards)
            {
                Action register = {|#8:guards|}.Register;
                register();
            }

            // The same members that take the container in place keep nothing.
            static void Used(List<Guard> guards, IReadOnlyList<Guard> view, List<Guard>? maybe)
            {
                int count = guards.Count + view[0].Value;
                var other = maybe ?? guards;
                other.Clear();

                var (first, second) = (guards, 1);
                first.Clear();
            }
        }

        {{Sources.Guard}}
        """,
        Verify.KeepsUnmarkedParameter(0, "C.CompoundOfAnExtensionBlock(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(1, "C.IncrementOfAnExtensionBlock(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(2, "C.DeconstructionThatConverts(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(3, "C.DeconstructionIntoVariables(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(4, "C.DeconstructionOfALiteral(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(5, "C.DeconstructionInAForEach(List<(List<Guard> Guards, int Count)>)", "pairs", "System.Collections.Generic.List<(System.Collections.Generic.List<Guard> Guards, int Count)>"),
        Verify.KeepsUnmarkedParameter(6, "C.CoalesceThatConverts(List<Guard>?)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(7, "C.LiftedConversion(Memory<Guard>?)", "window", "System.Memory<Guard>?"),
        Verify.KeepsUnmarkedParameter(8, "C.MethodGroup(List<Guard>)", "guards", ListOfGuardsType));

    // The collection that the compiler makes for a 'params' parameter is a collection expression: where its type is not an array or
    // a span, its builder or its 'Add' receives the elements, and it keeps them like one that is written out. And a spread of a
    // parameter that holds containers hands each of them to the collection that is made, as a 'foreach' that adds them does.
    [TestMethod]
    public Task Kept_ACollectionThatIsMadeKeepsItsElements() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections;
        using System.Collections.Generic;
        using System.Runtime.CompilerServices;
        using Singulink.CodeAnalysis;

        [CollectionBuilder(typeof(Batch), nameof(Create))]
        sealed class Batch : IEnumerable<List<Guard>>
        {
            public static List<Guard>? First;

            public static Batch Create([Kept] ReadOnlySpan<List<Guard>> lists)
            {
                First = lists[0];
                return new Batch();
            }

            public IEnumerator<List<Guard>> GetEnumerator() => throw null!;

            IEnumerator IEnumerable.GetEnumerator() => throw null!;
        }

        sealed class Set : IEnumerable<List<Guard>>
        {
            public static List<Guard>? First;

            public void Add([Kept] List<Guard> guards) => First ??= guards;

            public IEnumerator<List<Guard>> GetEnumerator() => throw null!;

            IEnumerator IEnumerable.GetEnumerator() => throw null!;
        }

        static class C
        {
            static List<List<Guard>> s_all = new();

            static void Submit(params Batch batch)
            {
            }

            static void Enroll(params Set set)
            {
            }

            static int CountAll(params List<Guard>[] lists) => lists.Length;

            static int CountSpan(params ReadOnlySpan<List<Guard>> lists) => lists.Length;

            static void ThroughABuilder(List<Guard> guards) => Submit({|#0:guards|});

            static void ThroughAdd(List<Guard> guards) => Enroll({|#1:guards|});

            static void Spread(List<List<Guard>> lists) => s_all = [.. {|#2:lists|}];

            static void SpreadOfAnArray(List<Guard>[] lists)
            {
                List<List<Guard>> copy = [.. {|#3:lists|}];
                s_all = copy;
            }

            // An array or a span is how the elements are passed to the parameter, which keeps nothing here.
            static int ThroughAnArray(List<Guard> guards) => CountAll(guards) + CountSpan(guards);

            // A spread of what holds values copies each value, which is reported as that, and keeps no container.
            static void SpreadOfValues(List<int> numbers, List<Guard> guards)
            {
                int[] copy = [.. numbers];
                _ = guards.Count;
            }
        }

        {{Sources.Guard}}
        """,
        Verify.KeepsUnmarkedParameter(0, "C.ThroughABuilder(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(1, "C.ThroughAdd(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(2, "C.Spread(List<List<Guard>>)", "lists", "System.Collections.Generic.List<System.Collections.Generic.List<Guard>>"),
        Verify.KeepsUnmarkedParameter(3, "C.SpreadOfAnArray(List<Guard>[])", "lists", "System.Collections.Generic.List<Guard>[]"));

    // What checked code hands back where its return is not checked is the container under another name. The return of a getter is
    // not checked, and neither is that of a Memory<T>: so a getter or an indexer that is given a container, as an argument or as the
    // receiver of an extension block, hands back that container whatever the type of its result, and a task of a memory from an
    // 'async' function is judged like the memory.
    [TestMethod]
    public Task Kept_WhatAGetterOrAnAsyncFunctionHandsBackIsTheContainer() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        static class Views
        {
            extension(Guard[] buffer)
            {
                public ArraySegment<Guard> Segment => buffer;
            }

            extension(List<Guard> guards)
            {
                public List<Guard> Self => guards;

                public IReadOnlyList<Guard> ReadOnly => guards;
            }
        }

        sealed class Index
        {
            public IReadOnlyList<Guard> this[List<Guard> key] => key;

            public ArraySegment<Guard> this[Guard[] key] => key;

            public (List<Guard> Key, int Hits) this[List<Guard> key, int hits] => (key, hits);
        }

        // A member of the container's own type hands out what the object holds.
        sealed class Waiter : List<Guard>
        {
            public Waiter? Next { get; set; }
        }

        delegate Task<Memory<Guard>> Windower(Guard[] buffer);

        interface IWindows
        {
            Task<Memory<Guard>> WindowAsync(Guard[] buffer);
        }

        static class C
        {
            static readonly Index s_index = new();
            static readonly Windower s_windower = async buffer => buffer;
            static ArraySegment<Guard> s_segment;
            static List<Guard>? s_kept;
            static IReadOnlyList<Guard>? s_view;
            static (List<Guard> Key, int Hits) s_entry;
            static Task<Memory<Guard>>? s_window;
            static ValueTask<Memory<Guard>> s_valueWindow;
            static Memory<Guard> s_memory;
            static Waiter? s_head;

            static async Task<Memory<Guard>> WindowAsync(Guard[] buffer) => buffer.AsMemory(0, 1);

            static async ValueTask<Memory<Guard>> WindowValueAsync(Guard[] buffer) => buffer;

            static void ExtensionProperty(Guard[] buffer) => s_segment = {|#0:buffer|}.Segment;

            static void ExtensionPropertyOfTheSameType(List<Guard> guards) => s_kept = {|#1:guards|}.Self;

            static void ExtensionPropertyOfAnInterface(List<Guard> guards) => s_view = {|#2:guards|}.ReadOnly;

            static void Indexer(List<Guard> guards) => s_view = s_index[{|#3:guards|}];

            static void IndexerOfAView(Guard[] buffer) => s_segment = s_index[{|#4:buffer|}];

            static void IndexerOfATuple(List<Guard> guards) => s_entry = s_index[{|#5:guards|}, 1];

            static void TaskOfAMemory(Guard[] buffer) => s_window = WindowAsync({|#6:buffer|});

            static void ValueTaskOfAMemory(Guard[] buffer) => s_valueWindow = WindowValueAsync({|#7:buffer|});

            static void FromALocalFunction(Guard[] buffer)
            {
                s_window = Local({|#8:buffer|});

                static async Task<Memory<Guard>> Local(Guard[] buffer) => buffer;
            }

            static void FromADelegate(Guard[] buffer) => s_window = s_windower({|#9:buffer|});

            static void ThroughAnInterface(IWindows windows, Guard[] buffer) => s_window = windows.WindowAsync({|#10:buffer|});

            static async Task Awaited(Guard[] buffer) => s_memory = await WindowAsync({|#11:buffer|});

            static Guard[] OfALocal(RwLock rwLock)
            {
                var buffer = new Guard[1];
                buffer[0] = rwLock.Enter();
                s_window = WindowAsync(buffer);
                return {|#12:buffer|};
            }

            // Used where it is made, nothing is left of it.
            static async Task<int> UsedOnTheSpot(Guard[] buffer, List<Guard> guards) =>
                buffer.Segment.Count + guards.ReadOnly.Count + s_index[guards].Count + (await WindowAsync(buffer)).Length;

            static void OfItsOwnType(Waiter waiter) => s_head = waiter.Next;
        }

        {{Sources.Guard}}
        """,
        Verify.KeepsUnmarkedParameter(0, "C.ExtensionProperty(Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(1, "C.ExtensionPropertyOfTheSameType(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(2, "C.ExtensionPropertyOfAnInterface(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(3, "C.Indexer(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(4, "C.IndexerOfAView(Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(5, "C.IndexerOfATuple(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(6, "C.TaskOfAMemory(Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(7, "C.ValueTaskOfAMemory(Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(8, "C.FromALocalFunction(Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(9, "C.FromADelegate(Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(10, "C.ThroughAnInterface(IWindows, Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(11, "C.Awaited(Guard[])", "buffer", "Guard[]"),
        Verify.UnownedContainerReturned(
            12,
            "C.OfALocal(RwLock)",
            "Guard[]",
            because: "'buffer' is not the method's own anywhere in the method, because on line 93 it is passed to 'C.WindowAsync(Guard[])'"));

    // 'with' gives a copy of what it is applied to, which holds what that holds.
    [TestMethod]
    public Task Kept_WithGivesACopyThatHoldsTheContainer() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        static class C
        {
            static Memory<Guard> s_pending;
            static ArraySegment<Guard> s_segment;
            static (List<Guard> Guards, int Count) s_entry;

            static void OfAMemory(Guard[] buffer)
            {
                Memory<Guard> window = buffer;
                s_pending = {|#0:window|} with { };
            }

            static void OfASegment(Guard[] buffer)
            {
                ArraySegment<Guard> segment = buffer;
                s_segment = {|#1:segment|} with { };
            }

            static void OfATuple(List<Guard> guards)
            {
                var entry = (Guards: guards, Count: 0);
                s_entry = {|#2:entry|} with { Count = 1 };
            }

            // The copy stays in the method.
            static int Used(List<Guard> guards)
            {
                var entry = (Guards: guards, Count: 0);
                var next = entry with { Count = 1 };
                return next.Count + next.Guards.Count;
            }
        }

        {{Sources.Guard}}
        """,
        Verify.KeepsUnmarkedParameter(0, "C.OfAMemory(Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(1, "C.OfASegment(Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(2, "C.OfATuple(List<Guard>)", "guards", ListOfGuardsType));

    // A 'fixed' statement that pins a container through a 'GetPinnableReference' of an extension passes it to other code, and nothing
    // names the method that the compiler binds: the use is not followed, and is reported as that. Pinning an array, or a type through
    // its own 'GetPinnableReference', is a known use: see ContainerOwnershipTests.
    [TestMethod]
    public Task Kept_PinningThroughAnExtensionIsNotFollowed() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        static class Pins
        {
            public static List<Guard>? Pinned;

            public static ref Guard GetPinnableReference([Kept] this List<Guard> guards)
            {
                Pinned = guards;
                throw null!;
            }
        }

        static unsafe class C
        {
            static void Pin(List<Guard> guards)
            {
                fixed (Guard* first = {|#0:guards|})
                {
                }
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ParameterUsedInAWayNotFollowed(0, "C.Pin(List<Guard>)", "guards", ListOfGuardsType));

#if NET11_0_OR_GREATER
    // The 'Slice' and the count behind a range and an index from the end, which the compiler of the newer SDK takes from an extension
    // block as well. Each takes the container as its receiver where nothing but what the compiler bound shows it, and is judged like
    // a member that is written out: one that keeps the container needs the mark on the parameter that is passed.
    [TestMethod]
    public Task Kept_TheSliceAndTheCountBehindARangeAreJudged() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        static class Keeping
        {
            public static IReadOnlyList<Guard>? Sliced;
            public static IEnumerable<Guard>? Counted;

            extension([Kept] IReadOnlyList<Guard> guards)
            {
                [return: Borrowed]
                public IReadOnlyList<Guard> Slice(int start, int length)
                {
                    Sliced = guards;
                    return guards;
                }
            }

            extension([Kept] IEnumerable<Guard> guards)
            {
                public int Count
                {
                    get
                    {
                        Counted = guards;
                        return 0;
                    }
                }

                public int this[int index] => index;
            }
        }

        static class Using
        {
            extension(IList<Guard> guards)
            {
                [return: Borrowed]
                public IList<Guard> Slice(int start, int length) => guards;
            }

            extension(ICollection<Guard> guards)
            {
                public int Length => guards.Count;

                public int this[int index] => index;
            }
        }

        static class C
        {
            static void RangeThatKeeps(IReadOnlyList<Guard> guards)
            {
                var tail = {|#0:guards|}[1..];
            }

            static void IndexFromTheEndThatKeeps(IEnumerable<Guard> guards)
            {
                int last = {|#1:guards|}[^1];
            }

            // The same members that only use the container keep nothing.
            static void Used(IList<Guard> list, ICollection<Guard> collection)
            {
                var tail = list[1..];
                int last = collection[^1];
            }
        }

        {{Sources.Guard}}
        """,
        Verify.KeepsUnmarkedParameter(0, "C.RangeThatKeeps(IReadOnlyList<Guard>)", "guards", "System.Collections.Generic.IReadOnlyList<Guard>"),
        Verify.KeepsUnmarkedParameter(1, "C.IndexFromTheEndThatKeeps(IEnumerable<Guard>)", "guards", "System.Collections.Generic.IEnumerable<Guard>"));
#endif

    // Every pattern inside a pattern binds its members too, and so does every link of a chain: a container that reaches a nested
    // pattern through a tuple, or through what a member of it hands back, is given to the members that the pattern runs there.
    // What a member of a pattern hands back of the container is not followed, so 'Same', which hands it back, is a use of that
    // kind wherever it stands in a pattern.
    [TestMethod]
    public Task Kept_TheMembersOfANestedPatternAndOfAChainAreJudged() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        static class K
        {
            public static List<Guard>? List;

            extension([Kept] List<Guard> guards)
            {
                public int Tag
                {
                    get
                    {
                        List = guards;
                        return 0;
                    }
                }

                public void Deconstruct(out int a, out int b)
                {
                    List = guards;
                    a = b = 0;
                }
            }

            extension(List<Guard> guards)
            {
                [return: Borrowed]
                public List<Guard> Same => guards;
            }
        }

        static class C
        {
            static bool PropertyInAPart(List<Guard> guards) => ({|#0:guards|}, 1) is ({ Tag: 1 }, _);

            static bool DeconstructionInAPart(List<Guard> guards) => ({|#1:guards|}, 1) is ((var a, var b), _);

            static void InASwitch(List<Guard> guards)
            {
                switch (({|#2:guards|}, 1))
                {
                    case ({ Tag: 1 }, _):
                        break;
                }
            }

            static bool ALaterLinkOfAChain(List<Guard> guards) => {|#3:guards|} is { Same.Tag: 1 };

            static bool APatternOfAProperty(List<Guard> guards) => {|#4:guards|} is { Same: { Tag: 1 } };

            static bool BehindNot(List<Guard> guards) => ({|#5:guards|}, 1) is not ({ Tag: 2 }, _) or (_, 2);

            static bool AnElementOfAList(List<Guard>[] lists) => {|#6:lists|} is [{ Tag: 1 }, ..];

            // A field of a tuple runs no member, and what a pattern of it, or the next link of a chain, runs is collected.
            static bool APatternOfAField(List<Guard> guards) => ({|#7:guards|}, 1) is { Item1: { Tag: 1 } };

            static bool AChainThroughAField(List<Guard> guards) => ({|#8:guards|}, 1) is { Item1.Tag: 1 };

            // A pattern that runs no member of the container keeps nothing.
            static bool Used(List<Guard> guards) => (guards, 1) is ({ Count: 1 }, _) && guards is { Count: 0 };
        }

        {{Sources.Guard}}
        """,
        Verify.KeepsUnmarkedParameter(0, "C.PropertyInAPart(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(1, "C.DeconstructionInAPart(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(2, "C.InASwitch(List<Guard>)", "guards", ListOfGuardsType),
        Verify.ParameterUsedInAWayNotFollowed(3, "C.ALaterLinkOfAChain(List<Guard>)", "guards", ListOfGuardsType),
        Verify.ParameterUsedInAWayNotFollowed(4, "C.APatternOfAProperty(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(5, "C.BehindNot(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(6, "C.AnElementOfAList(List<Guard>[])", "lists", "System.Collections.Generic.List<Guard>[]"),
        Verify.KeepsUnmarkedParameter(7, "C.APatternOfAField(List<Guard>)", "guards", ListOfGuardsType),
        Verify.KeepsUnmarkedParameter(8, "C.AChainThroughAField(List<Guard>)", "guards", ListOfGuardsType));

    // What an operation hands back is described for every kind of operation: an operator that returns a Memory<T> of its operand
    // hands back the array under another name, as a call does, and so does a member that is given the container by reference with
    // no argument written (the receiver of an extension block, an 'in' parameter of an indexer) and returns that reference.
    [TestMethod]
    public Task Kept_WhatAnOperatorOrAReferenceReturningMemberHandsBackIsFollowed() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using Singulink.CodeAnalysis;

        sealed class Tag
        {
            public static readonly Tag X = new();

            public static Memory<Guard> operator +(Guard[] buffer, Tag tag) => buffer;
        }

        static class Views
        {
            extension(Guard[] buffer)
            {
                public static Memory<Guard> operator ~(Guard[] all) => all;
            }

            extension(ref ArraySegment<Guard> segment)
            {
                public ref ArraySegment<Guard> Self => ref segment;

                public ref ArraySegment<Guard> SelfOf() => ref segment;
            }
        }

        sealed class InIndex
        {
            public ref readonly Guard[] this[in Guard[] key] => ref key;
        }

        static class K
        {
            public static Memory<Guard> Memory;
            public static ArraySegment<Guard> Segment;
            public static Guard[]? Array;
            public static readonly InIndex Index = new();
        }

        static class C
        {
            static void ByABinaryOperator(Guard[] buffer) => K.Memory = {|#0:buffer|} + Tag.X;

            static void ByAUnaryOperator(Guard[] buffer) => K.Memory = ~{|#1:buffer|};

            static void ByARefReceiverOfAProperty(Guard[] buffer)
            {
                ArraySegment<Guard> segment = buffer;
                K.Segment = {|#2:segment|}.Self;
            }

            static void ByARefReceiverOfAMethod(Guard[] buffer)
            {
                ArraySegment<Guard> segment = buffer;
                K.Segment = {|#3:segment|}.SelfOf();
            }

            static void ByAnInParameterOfAnIndexer(Guard[] buffer) => K.Array = K.Index[in {|#4:buffer|}];

            // What is made and used where it is made keeps nothing.
            static int Used(Guard[] buffer)
            {
                Memory<Guard> window = buffer + Tag.X;
                ArraySegment<Guard> segment = buffer;
                return window.Length + segment.Self.Count + K.Index[in buffer].Length;
            }
        }

        {{Sources.Guard}}
        """,
        Verify.KeepsUnmarkedParameter(0, "C.ByABinaryOperator(Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(1, "C.ByAUnaryOperator(Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(2, "C.ByARefReceiverOfAProperty(Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(3, "C.ByARefReceiverOfAMethod(Guard[])", "buffer", "Guard[]"),
        Verify.KeepsUnmarkedParameter(4, "C.ByAnInParameterOfAnIndexer(Guard[])", "buffer", "Guard[]"));

    // A 'finally' runs after a 'return' has handed the local to the caller, so there the local is the caller's as well: a read of an
    // element by value, a 'foreach', '.Result', an 'await' and a move get what they get for a container that something else holds,
    // whatever 'try' statements and loops are around the 'return', and in a lambda or a local function as well.
    [TestMethod]
    public Task OwnLocal_IsNotItsOwnInAFinallyAfterAReturnOfIt() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        static class C
        {
            static Guard New() => default;

            static List<Guard> FromTheEnd()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { Guard g = {|#0:list[^1]|}; g.Dispose(); }
            }

            static List<Guard> WrittenOut()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { Guard g = {|#1:list[list.Count - 1]|}; g.Dispose(); }
            }

            static List<Guard> UsingDeclaration()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { using var g = {|#2:list[0]|}; }
            }

            static List<Guard> InPlace()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { {|#3:list[^1]|}.Dispose(); }
            }

            static List<Guard> Loop()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { foreach (var g in {|#4:list|}) g.Dispose(); }
            }

            static List<Guard> Moved()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { Guard g = {|#5:NonCopyable.Move(ref {|#6:list|})[^1]|}; g.Dispose(); }
            }

            static Task<Guard> Result()
            {
                var task = Task.FromResult(New());
                try { return task; }
                finally { Guard g = {|#7:task.Result|}; g.Dispose(); }
            }

            static async Task<Task<Guard>> Awaited()
            {
                var task = Task.FromResult(New());
                try { return task; }
                finally { Guard g = {|#8:await task|}; g.Dispose(); }
            }

            static List<Guard> Nested()
            {
                var list = new List<Guard> { New() };
                try { try { return list; } finally { } }
                finally { Guard g = {|#9:list[0]|}; g.Dispose(); }
            }

            static List<Guard> ThroughACatch()
            {
                var list = new List<Guard> { New() };
                try { try { return list; } catch { } }
                finally { Guard g = {|#10:list[0]|}; g.Dispose(); }
                return new();
            }

            static List<Guard> InALoop(int count)
            {
                for (int i = 0; i < count; i++)
                {
                    var list = new List<Guard> { New() };
                    try { return list; }
                    finally { Guard g = {|#11:list[0]|}; g.Dispose(); }
                }

                return new();
            }

            static List<Guard>? Chosen(bool choose)
            {
                var list = new List<Guard> { New() };
                try { return choose ? list : null; }
                finally { Guard g = {|#12:list[0]|}; g.Dispose(); }
            }

            static async Task<List<Guard>> AfterAnAwait()
            {
                var list = new List<Guard> { New() };
                await Task.Yield();
                try { return list; }
                finally { Guard g = {|#13:list[0]|}; g.Dispose(); }
            }

            static Func<List<Guard>> Lambda() => () =>
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { Guard g = {|#14:list[0]|}; g.Dispose(); }
            };

            static List<Guard> LocalFunction()
            {
                return Make();

                static List<Guard> Make()
                {
                    var list = new List<Guard> { New() };
                    try { return list; }
                    finally { Guard g = {|#15:list[0]|}; g.Dispose(); }
                }
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(2, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(3, "'List<T>.this[int]'", "Guard"),
        Verify.ForEachOverStoredList(4, "Guard", "g", "list"),
        Verify.ReadFromStoredContainer(5, "'List<T>.this[int]'", "Guard", canBeMoved: false),
        Verify.ContainerMovedFromUnowned(6, ListOfGuardsType, "list", because: "the 'return' on line 48 hands it to the caller before the 'finally' runs"),
        Verify.ReadFromStoredContainer(7, "'Task<TResult>.Result'", "Guard"),
        Verify.ReadFromStoredContainer(8, "'await'", "Guard"),
        Verify.ReadFromStoredContainer(9, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(10, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(11, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(12, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(13, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(14, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(15, "'List<T>.this[int]'", "Guard"));

    // What does not run after a 'return' of the local stays as it is: a 'finally' that no 'return' of it passes through, a 'catch',
    // code after a 'try' that returns the local on one branch, a 'finally' that only reads a property, and the clauses that the
    // compiler adds for a 'using' declaration or a 'lock' around the 'return'.
    [TestMethod]
    public Task OwnLocal_IsItsOwnWhereNothingRunsAfterAReturnOfIt() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using Singulink.CodeAnalysis;

        static class C
        {
            static readonly object s_lock = new();

            static Guard New() => default;

            static List<Guard> Counted()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { Console.WriteLine(list.Count); }
            }

            static List<Guard> NotReturnedThere()
            {
                var list = new List<Guard> { New() };
                try { }
                finally { Guard g = list[0]; g.Dispose(); }
                return new();
            }

            static List<Guard> Caught()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                catch { Guard g = list[0]; g.Dispose(); throw; }
            }

            static List<Guard> AfterTheTry(bool early)
            {
                var list = new List<Guard> { New() };
                try { if (early) return list; }
                finally { }
                Guard g = list[0];
                g.Dispose();
                return new();
            }

            static List<Guard> OnAnotherBranch(bool early)
            {
                var list = new List<Guard> { New() };

                if (early)
                {
                    Guard g = list[0];
                    g.Dispose();
                    return new();
                }

                try { return list; }
                finally { }
            }

            static List<Guard> InUsingScope()
            {
                var list = new List<Guard> { New() };
                using var source = new CancellationTokenSource();
                return list;
            }

            static List<Guard> InLock()
            {
                var list = new List<Guard> { New() };
                lock (s_lock) { return list; }
            }
        }

        {{Sources.Guard}}
        """);

    // An iterator goes on after it has yielded a local, with the local in the hands of its consumer: a read by value is a copy, also
    // in a 'finally', and a move takes a container that the consumer holds.
    [TestMethod]
    public Task OwnLocal_IsNotItsOwnToMoveAfterAnIteratorYieldsIt() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        static class C
        {
            static Guard New() => default;

            static IEnumerable<List<Guard>> InFinally()
            {
                var list = new List<Guard> { New() };
                try { yield return list; }
                finally { Guard g = {|#0:list[0]|}; g.Dispose(); }
            }

            static IEnumerable<List<Guard>> MovedAfter()
            {
                var list = new List<Guard> { New() };
                yield return list;
                var moved = NonCopyable.Move(ref {|#1:list|});
                Guard g = {|#2:moved[0]|};
                g.Dispose();
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Guard"),
        Verify.ContainerMovedFromUnowned(1, ListOfGuardsType, "list", because: "the iterator yields it on line 18 and goes on with it in the hands of its consumer"),
        Verify.ReadFromStoredContainer(2, "'List<T>.this[int]'", "Guard"));

    // The paths decide what runs after a 'yield return' of the local: whatever comes next, a loop included, and the 'finally' clauses
    // around it, which run where the consumer stops. On a path on which the local is not assigned anew, it holds what the consumer
    // holds: a move gets SCA1033 and a read at the last use a copy, in an async iterator and in a local function as well.
    [TestMethod]
    public Task OwnLocal_IsNotItsOwnOnAPathFromAYieldOfIt() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        static class C
        {
            static readonly List<List<Guard>> s_sink = new();

            static Guard New() => default;

            static IEnumerable<List<Guard>> AssignedOnOneBranch(bool fresh)
            {
                var list = new List<Guard> { New() };
                yield return list;

                if (fresh)
                    list = new List<Guard> { New() };

                s_sink.Add(NonCopyable.Move(ref {|#0:list|}));
            }

            static IEnumerable<List<Guard>> StoppedAtTheYield()
            {
                var list = new List<Guard> { New() };

                try
                {
                    yield return list;
                    list = new List<Guard> { New() };
                }
                finally
                {
                    s_sink.Add(NonCopyable.Move(ref {|#1:list|}));
                }
            }

            static IEnumerable<List<Guard>> ReadOnAPathFromTheYield(bool yielding)
            {
                var list = new List<Guard> { New() };

                if (yielding)
                    yield return list;

                Guard g = {|#2:list[0]|};
                g.Dispose();
            }

            static async IAsyncEnumerable<List<Guard>> Async()
            {
                var list = new List<Guard> { New() };
                await Task.Yield();
                yield return list;
                s_sink.Add(NonCopyable.Move(ref {|#3:list|}));
            }

            static IEnumerable<List<Guard>> LocalFunction()
            {
                return Make();

                static IEnumerable<List<Guard>> Make()
                {
                    var list = new List<Guard> { New() };
                    yield return list;
                    s_sink.Add(NonCopyable.Move(ref {|#4:list|}));
                }
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ContainerMovedFromUnowned(0, ListOfGuardsType, "list", because: YieldedOn(14)),
        Verify.ContainerMovedFromUnowned(1, ListOfGuardsType, "list", because: YieldedOn(28)),
        Verify.ReadFromStoredContainer(2, "'List<T>.this[int]'", "Guard"),
        Verify.ContainerMovedFromUnowned(3, ListOfGuardsType, "list", because: YieldedOn(52)),
        Verify.ContainerMovedFromUnowned(4, ListOfGuardsType, "list", because: YieldedOn(63)));

    // Where no path from a 'yield return' of the local reaches a use of it, or the local is assigned anew on every such path, the
    // local is the method's own there: a move into the batch that is yielded, a move on a branch that never yields the local, a move
    // before the yield, and a read at the last use on another branch or after an assignment. That is the common batching iterator,
    // in its async form as well.
    [TestMethod]
    public Task OwnLocal_IsItsOwnWhereNoPathFromAYieldOfItLeads() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        static class C
        {
            static readonly List<List<Guard>> s_sink = new();

            static Guard New() => default;

            static IEnumerable<List<Guard>> Batches(int count, int size)
            {
                var batch = new List<Guard>();

                for (int i = 0; i < count; i++)
                {
                    batch.Add(New());

                    if (batch.Count == size)
                    {
                        yield return NonCopyable.Move(ref batch);
                        batch = new List<Guard>();
                    }
                }

                if (batch.Count > 0)
                    yield return batch;
            }

            static IEnumerable<List<Guard>> BatchesThroughALocal(int count, int size)
            {
                var batch = new List<Guard>();

                for (int i = 0; i < count; i++)
                {
                    batch.Add(New());

                    if (batch.Count == size)
                    {
                        var full = NonCopyable.Move(ref batch);
                        batch = new List<Guard>();
                        yield return full;
                    }
                }

                if (batch.Count > 0)
                    yield return batch;
            }

            static async IAsyncEnumerable<List<Guard>> BatchesAsync(int count, int size)
            {
                var batch = new List<Guard>();

                for (int i = 0; i < count; i++)
                {
                    await Task.Yield();
                    batch.Add(New());

                    if (batch.Count == size)
                    {
                        yield return NonCopyable.Move(ref batch);
                        batch = new List<Guard>();
                    }
                }

                if (batch.Count > 0)
                    yield return batch;
            }

            static IEnumerable<List<Guard>> MovedOnAnotherBranch(bool early)
            {
                var list = new List<Guard> { New() };

                if (early)
                {
                    yield return list;
                    yield break;
                }

                s_sink.Add(NonCopyable.Move(ref list));
            }

            static IEnumerable<List<Guard>> MovedBeforeTheYield(bool late)
            {
                var list = new List<Guard> { New() };

                if (!late)
                {
                    s_sink.Add(NonCopyable.Move(ref list));
                    yield break;
                }

                yield return list;
            }

            static IEnumerable<List<Guard>> MovedAndAssignedBeforeTheYield()
            {
                var list = new List<Guard> { New() };
                var moved = NonCopyable.Move(ref list);
                yield return moved;
                list = new List<Guard> { New() };
                yield return list;
            }

            static IEnumerable<List<Guard>> ReadOnAnotherBranch(bool early)
            {
                var list = new List<Guard> { New() };

                if (early)
                {
                    yield return list;
                    yield break;
                }

                Guard g = list[0];
                g.Dispose();
            }

            static IEnumerable<List<Guard>> ReadAfterAnAssignment()
            {
                var list = new List<Guard> { New() };
                yield return list;
                list = new List<Guard> { New() };
                Guard g = list[0];
                g.Dispose();
            }

            static IEnumerable<List<Guard>> ReadBeforeAnAssignment()
            {
                var list = new List<Guard> { New() };
                Guard g = list[0];
                g.Dispose();
                list = new List<Guard> { New() };
                yield return list;
            }
        }

        {{Sources.Guard}}
        """);

    // The paths decide whether an iterator yields a local more than once: a 'yield return' of it that the code can reach from a
    // 'yield return' of it without assigning it anew hands the consumer the same container again. That holds for a loop of any kind:
    // a 'goto' back, also out of nested blocks, a 'goto case', a 'goto' around an 'await' and around a 'try' with a 'finally', and
    // a 'goto' from a 'catch' that an exception after the 'yield return' runs.
    [TestMethod]
    public Task OwnLocal_IsNotItsOwnWhereAPathFromAYieldOfItYieldsItAgain() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;

        static class C
        {
            static List<Guard> NewList() => new() { default };

            static IEnumerable<List<Guard>> WithFor()
            {
                var list = NewList();

                for (int i = 0; i < 2; i++)
                    yield return {|#0:list|};
            }

            static IEnumerable<List<Guard>> WithGoto()
            {
                var list = NewList();
                int i = 0;
            top:
                yield return {|#1:list|};

                if (++i < 2)
                    goto top;
            }

            static IEnumerable<List<Guard>> OutOfNestedBlocks()
            {
                var list = NewList();
                int i = 0;
            top:
                {
                    {
                        yield return {|#2:list|};

                        if (++i < 2)
                            goto top;
                    }
                }
            }

            static IEnumerable<List<Guard>> WithGotoCase(int k)
            {
                var list = NewList();

                switch (k)
                {
                    case 0:
                        yield return {|#3:list|};
                        k++;

                        if (k < 2)
                            goto case 0;

                        break;
                }
            }

            static async IAsyncEnumerable<List<Guard>> Async()
            {
                var list = NewList();
                int i = 0;
            top:
                await Task.Yield();
                yield return {|#4:list|};

                if (++i < 2)
                    goto top;
            }

            static IEnumerable<List<Guard>> AroundAFinally()
            {
                var list = NewList();
                int i = 0;
            again:
                try { yield return {|#5:list|}; }
                finally { i++; }

                if (i < 2)
                    goto again;
            }

            static IEnumerable<List<Guard>> ThroughACatch()
            {
                var list = NewList();
                int i = 0;
            top:
                yield return {|#8:list|};

                try
                {
                    if (++i < 2)
                        throw new InvalidOperationException();
                }
                catch (InvalidOperationException)
                {
                    goto top;
                }
            }

            // Every 'yield return' of it is reported, the first one as well.
            static IEnumerable<List<Guard>> OnOneBranchThenAfter(bool b)
            {
                var list = NewList();

                if (b)
                    yield return {|#6:list|};

                yield return {|#7:list|};
            }
        }

        {{Sources.Guard}}
        """,
        Verify.UnownedContainerReturned(0, "C.WithFor()", ListOfGuardsType),
        Verify.UnownedContainerReturned(1, "C.WithGoto()", ListOfGuardsType),
        Verify.UnownedContainerReturned(2, "C.OutOfNestedBlocks()", ListOfGuardsType),
        Verify.UnownedContainerReturned(3, "C.WithGotoCase(int)", ListOfGuardsType),
        Verify.UnownedContainerReturned(4, "C.Async()", ListOfGuardsType),
        Verify.UnownedContainerReturned(5, "C.AroundAFinally()", ListOfGuardsType),
        Verify.UnownedContainerReturned(6, "C.OnOneBranchThenAfter(bool)", ListOfGuardsType),
        Verify.UnownedContainerReturned(7, "C.OnOneBranchThenAfter(bool)", ListOfGuardsType),
        Verify.UnownedContainerReturned(8, "C.ThroughACatch()", ListOfGuardsType));

    // A local that no path yields again before it is assigned anew is handed out once each time: in a loop that assigns it after
    // the 'yield return', in a 'do' that runs once, on branches of which only one runs, and in a 'goto' loop that assigns it. A
    // 'yield return' of an assignment of it hands out the container that the assignment has just put into it, after a 'yield return'
    // of the local as well.
    [TestMethod]
    public Task OwnLocal_IsItsOwnWhereNoPathFromAYieldOfItYieldsItAgain() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;

        static class C
        {
            static List<Guard> NewList() => new() { default };

            static IEnumerable<List<Guard>> AssignedAfterEachYield(int n)
            {
                var list = NewList();

                for (int i = 0; i < n; i++)
                {
                    yield return list;
                    list = NewList();
                }
            }

            static IEnumerable<List<Guard>> InADoThatRunsOnce()
            {
                var list = NewList();

                do
                {
                    yield return list;
                }
                while (false);
            }

            static IEnumerable<List<Guard>> OnExclusiveBranches(bool b)
            {
                var list = NewList();

                if (b)
                    yield return list;
                else
                    yield return list;
            }

            static IEnumerable<List<Guard>> ChosenByACondition(bool b)
            {
                var list = NewList();
                yield return b ? list : list;
            }

            static IEnumerable<List<Guard>> GotoLoopThatAssigns(int n)
            {
                var list = NewList();
                int i = 0;
            top:
                if (i >= n)
                    yield break;

                yield return list;
                list = NewList();
                i++;
                goto top;
            }

            static IEnumerable<List<Guard>> AssignmentYieldedAfterIt()
            {
                var list = NewList();
                yield return list;
                yield return list = NewList();
            }

            static IEnumerable<List<Guard>> AssignmentYieldedInALoop()
            {
                List<Guard> list;
                int i = 0;
            top:
                yield return list = NewList();

                if (++i < 2)
                    goto top;
            }
        }

        {{Sources.Guard}}
        """);

    // A 'finally' that assigns the local anew after its 'return' uses the new container from there on, which the method owns, and
    // so does a 'finally' further out. A move on a branch that does not return the local is the method's own as well.
    [TestMethod]
    public Task OwnLocal_IsItsOwnInAFinallyAfterItIsAssignedAnew() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        static class C
        {
            static readonly List<List<Guard>> s_sink = new();

            static Guard New() => default;

            static List<Guard> Read()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { list = new List<Guard> { New() }; Guard g = list[0]; g.Dispose(); }
            }

            static List<Guard> Moved()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { list = new List<Guard> { New() }; s_sink.Add(NonCopyable.Move(ref list)); }
            }

            static List<Guard> InAnInnerFinally()
            {
                var list = new List<Guard> { New() };
                try { try { return list; } finally { list = new List<Guard> { New() }; } }
                finally { Guard g = list[0]; g.Dispose(); }
            }

            static List<Guard> Deconstructed()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { (list, _) = (new List<Guard> { New() }, 0); Guard g = list[0]; g.Dispose(); }
            }

            static List<Guard> MovedOnAnotherBranch(bool early)
            {
                var list = new List<Guard> { New() };

                if (early)
                    return list;

                s_sink.Add(NonCopyable.Move(ref list));
                return new();
            }
        }

        {{Sources.Guard}}
        """);

    // A 'finally' after a 'return' of the local holds what the caller holds on every path that does not assign the local anew: an
    // assignment on one branch or after the use leaves the use where it is, and a 'catch' inside the 'finally' runs with what was
    // returned as well.
    [TestMethod]
    public Task OwnLocal_IsNotItsOwnInAFinallyOnAPathThatKeepsWhatItReturned() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        static class C
        {
            static readonly List<List<Guard>> s_sink = new();

            static Guard New() => default;

            static void Check() { }

            static List<Guard> AssignedOnOneBranch(bool fresh)
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally
                {
                    if (fresh)
                        list = new List<Guard> { New() };

                    Guard g = {|#0:list[0]|};
                    g.Dispose();
                }
            }

            static List<Guard> AssignedAfterTheRead()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { Guard g = {|#1:list[0]|}; g.Dispose(); list = new List<Guard> { New() }; }
            }

            static List<Guard> MovedBeforeTheAssignment()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally { s_sink.Add(NonCopyable.Move(ref {|#2:list|})); list = new List<Guard>(); }
            }

            static List<Guard> AssignedInACatch()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally
                {
                    try { Check(); }
                    catch { list = new List<Guard> { New() }; }

                    Guard g = {|#3:list[0]|};
                    g.Dispose();
                }
            }

            static List<Guard> ReadInACatch()
            {
                var list = new List<Guard> { New() };
                try { return list; }
                finally
                {
                    try { Check(); }
                    catch { Guard g = {|#4:list[0]|}; g.Dispose(); }
                }
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Guard"),
        Verify.ContainerMovedFromUnowned(2, ListOfGuardsType, "list", because: "the 'return' on line 36 hands it to the caller before the 'finally' runs"),
        Verify.ReadFromStoredContainer(3, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(4, "'List<T>.this[int]'", "Guard"));

    // A 'return' or a 'yield return' hands the local out where it evaluates the reference that it hands out, so what it evaluates
    // after that reference runs with the container in what is handed out. A read of an element there is a copy and a move gets SCA1033:
    // in a tuple, a nested tuple, a conditional and a switch expression, inside a 'try', in a loop, in an async method and an async
    // iterator, and for a task as for a list.
    [TestMethod]
    public Task OwnLocal_IsNotItsOwnAfterTheReferenceThatIsHandedOut() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        static class C
        {
            static Guard New() => default;

            static IEnumerable<(List<Guard>, Guard)> Yielded()
            {
                var list = new List<Guard> { New() };
                yield return (list, {|#0:list[0]|});
            }

            static IEnumerable<(List<Guard>, Guard)> FromTheEnd()
            {
                var list = new List<Guard> { New() };
                yield return (list, {|#1:list[^1]|});
            }

            static async IAsyncEnumerable<(List<Guard>, Guard)> YieldedAsync()
            {
                var list = new List<Guard> { New() };
                await Task.Yield();
                yield return (list, {|#2:list[0]|});
            }

            static (List<Guard>, Guard) Returned()
            {
                var list = new List<Guard> { New() };
                return (list, {|#3:list[0]|});
            }

            static (List<Guard>, Guard) ReturnedInATry()
            {
                var list = new List<Guard> { New() };
                try { return (list, {|#4:list[0]|}); }
                finally { }
            }

            static IEnumerable<((List<Guard>, int), Guard)> Nested()
            {
                var list = new List<Guard> { New() };
                yield return ((list, 1), {|#5:list[0]|});
            }

            static IEnumerable<(List<Guard>, Guard)> Conditional(bool fresh)
            {
                var list = new List<Guard> { New() };
                yield return fresh ? (new List<Guard>(), default) : (list, {|#6:list[0]|});
            }

            static (List<Guard>, Guard) Switch(int kind)
            {
                var list = new List<Guard> { New() };
                return kind switch { 0 => (list, {|#7:list[0]|}), _ => (new List<Guard>(), default) };
            }

            static IEnumerable<(List<Guard>, Guard)> InALoop(int count)
            {
                for (int i = 0; i < count; i++)
                {
                    var list = new List<Guard> { New() };
                    yield return (list, {|#8:list[0]|});
                }
            }

            static IEnumerable<(Task<Guard>, Guard)> Result()
            {
                var task = Task.FromResult(New());
                yield return (task, {|#9:task.Result|});
            }

            static async Task<(Task<Guard>, Guard)> Awaited()
            {
                var task = Task.FromResult(New());
                return (task, {|#10:await task|});
            }

            static IEnumerable<(List<Guard>, List<Guard>)> MovedAfterTheYield()
            {
                var list = new List<Guard> { New() };
                yield return {|#11:(list, NonCopyable.Move(ref {|#12:list|}))|};
            }

            static (List<Guard>, List<Guard>) MovedAfterTheReturn()
            {
                var list = new List<Guard> { New() };
                return {|#13:(list, NonCopyable.Move(ref {|#14:list|}))|};
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(2, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(3, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(4, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(5, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(6, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(7, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(8, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(9, "'Task<TResult>.Result'", "Guard"),
        Verify.ReadFromStoredContainer(10, "'await'", "Guard"),
        Verify.UnownedContainerReturned(11, "C.MovedAfterTheYield()", "(System.Collections.Generic.List<Guard>, System.Collections.Generic.List<Guard>)"),
        Verify.ContainerMovedFromUnowned(12, ListOfGuardsType, "list", because: "the 'yield return' on line 83 has put it into what it yields before this runs"),
        Verify.UnownedContainerReturned(13, "C.MovedAfterTheReturn()", "(System.Collections.Generic.List<Guard>, System.Collections.Generic.List<Guard>)"),
        Verify.ContainerMovedFromUnowned(14, ListOfGuardsType, "list", because: "the 'return' on line 89 has put it into what it returns before this runs"));

    // Where nothing that the 'return' or the 'yield return' evaluates after the reference that it hands out uses the local, the local
    // is judged as before: a hand-off in a loop, in a 'try' and in a conditional, and the reference itself. A read of an element
    // before the reference is a copy at a use that is not the last, and an object or a tuple local that is made of the list and an
    // element of it holds a copy of the element.
    [TestMethod]
    public Task OwnLocal_IsJudgedAsBeforeWhereNoUseFollowsTheReferenceThatIsHandedOut() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;

        static class C
        {
            static Guard New() => default;

            static (List<Guard>, int) Returned()
            {
                var list = new List<Guard> { New() };
                return (list, 1);
            }

            static IEnumerable<(List<Guard>, int)> Yielded()
            {
                var list = new List<Guard> { New() };
                yield return (list, 0);
            }

            static IEnumerable<(List<Guard>, int)> InALoop(int count)
            {
                for (int i = 0; i < count; i++)
                {
                    var list = new List<Guard> { New() };
                    yield return (list, i);
                }
            }

            static (List<Guard>, int) ReturnedInATry()
            {
                var list = new List<Guard> { New() };
                try { return (list, 1); }
                finally { }
            }

            static IEnumerable<List<Guard>> Conditional(bool fresh)
            {
                var list = new List<Guard> { New() };
                yield return fresh ? new List<Guard>() : list;
            }

            static (Guard, List<Guard>) ReadFirst()
            {
                var list = new List<Guard> { New() };
                return ({|#0:list[0]|}, list);
            }

            static IEnumerable<Holder> InAnObject()
            {
                var list = new List<Guard> { New() };
                yield return new Holder { Items = list, First = {|#1:list[0]|} };
            }

            static IEnumerable<(List<Guard>, Guard)> ThroughALocal()
            {
                var list = new List<Guard> { New() };
                var pair = (list, {|#2:list[0]|});
                yield return pair;
            }
        }

        sealed class Holder
        {
            public List<Guard> Items = new();
            public Guard First;
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Guard", because: AssignedToSomethingElseOn(50)),
        Verify.ReadFromStoredContainer(2, "'List<T>.this[int]'", "Guard", because: AssignedToSomethingElseOn(56)));

    // The right operand of '??' runs only where the local on its left is null: the local holds no container there and nothing is
    // handed out, so a use of the local in that operand is not after the hand-off. Where the local is not null it is handed out as
    // ever, and a 'finally' that the 'return' passes through runs after the hand-off.
    [TestMethod]
    public Task OwnLocal_IsNotHandedOutWhereTheNullTestOfItGivesNull() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        static class C
        {
            static Guard New() => default;
            static List<Guard> Again(Guard guard) => new() { guard };

            static List<Guard> Returned()
            {
                var list = new List<Guard> { New() };
                return list ?? Again(list[0]);
            }

            static List<Guard> ReturnedOrMoved()
            {
                var list = new List<Guard> { New() };
                return list ?? NonCopyable.Move(ref list);
            }

            static IEnumerable<List<Guard>> YieldedOrMoved()
            {
                var list = new List<Guard> { New() };
                yield return list ?? NonCopyable.Move(ref list);
            }

            static List<Guard> ReadInAFinally()
            {
                var list = new List<Guard> { New() };

                try { return list ?? new List<Guard>(); }
                finally { Guard g = {|#0:list[0]|}; g.Dispose(); }
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ReadFromStoredContainer(0, "'List<T>.this[int]'", "Guard"));

    // On the path of a 'yield return', every operation that runs while the local holds what was handed out can throw, in a 'finally'
    // as well. The exception leaves the 'finally' for the clauses further out, so an inner 'finally' that runs anything before it
    // assigns the local anew, the value of the assignment included, leaves a 'finally' or a 'catch' further out with what the
    // consumer holds: after a 'yield return' in the inner 'try' or before the statement, with a call before the assignment, three
    // levels deep, with a 'using' in between, and in an async iterator.
    [TestMethod]
    public Task OwnLocal_IsNotItsOwnInAnOuterClauseWhereAnInnerFinallyCanThrowBeforeItAssigns() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        static class C
        {
            static readonly List<List<Guard>> s_sink = new();

            static Guard New() => default;

            static void Log() { }

            static void Check(bool fail)
            {
                if (fail)
                    throw new InvalidOperationException();
            }

            static IEnumerable<List<Guard>> YieldedInTheInnerTry()
            {
                var list = new List<Guard> { New() };

                try
                {
                    try { yield return list; }
                    finally { list = new List<Guard> { New() }; }
                }
                finally { s_sink.Add(NonCopyable.Move(ref {|#0:list|})); }
            }

            static IEnumerable<List<Guard>> CallBeforeTheAssignment()
            {
                var list = new List<Guard> { New() };

                try
                {
                    try { yield return list; }
                    finally { Log(); list = null!; }
                }
                finally { s_sink.Add(NonCopyable.Move(ref {|#1:list|})); }
            }

            static IEnumerable<List<Guard>> ThrownInTheInnerTry(bool fail)
            {
                var list = new List<Guard> { New() };
                yield return list;

                try
                {
                    try { Check(fail); }
                    finally { list = new List<Guard> { New() }; }
                }
                finally { s_sink.Add(NonCopyable.Move(ref {|#2:list|})); }
            }

            static IEnumerable<List<Guard>> ReadInTheOuterFinally(bool fail)
            {
                var list = new List<Guard> { New() };
                yield return list;

                try
                {
                    try { Check(fail); }
                    finally { list = new List<Guard> { New() }; }
                }
                finally { Guard g = {|#3:list[0]|}; g.Dispose(); }
            }

            static IEnumerable<List<Guard>> MovedInAnOuterCatch(bool fail)
            {
                var list = new List<Guard> { New() };
                yield return list;

                try
                {
                    try { Check(fail); }
                    finally { list = new List<Guard> { New() }; }
                }
                catch { s_sink.Add(NonCopyable.Move(ref {|#4:list|})); }
            }

            static IEnumerable<List<Guard>> ThreeLevels(bool fail)
            {
                var list = new List<Guard> { New() };

                try
                {
                    try
                    {
                        try { yield return list; }
                        finally { list = new List<Guard> { New() }; }
                    }
                    finally { Check(fail); }
                }
                finally { s_sink.Add(NonCopyable.Move(ref {|#5:list|})); }
            }

            static IEnumerable<List<Guard>> ThroughAUsing()
            {
                var list = new List<Guard> { New() };

                try
                {
                    using (new Scope())
                    {
                        try { yield return list; }
                        finally { list = new List<Guard> { New() }; }
                    }
                }
                finally { s_sink.Add(NonCopyable.Move(ref {|#6:list|})); }
            }

            static async IAsyncEnumerable<List<Guard>> Async()
            {
                var list = new List<Guard> { New() };
                await Task.Yield();

                try
                {
                    try { yield return list; }
                    finally { list = new List<Guard> { New() }; }
                }
                finally { s_sink.Add(NonCopyable.Move(ref {|#7:list|})); }
            }
        }

        sealed class Scope : IDisposable
        {
            public void Dispose() { }
        }

        {{Sources.Guard}}
        """,
        Verify.ContainerMovedFromUnowned(0, ListOfGuardsType, "list", because: YieldedOn(26)),
        Verify.ContainerMovedFromUnowned(1, ListOfGuardsType, "list", because: YieldedOn(38)),
        Verify.ContainerMovedFromUnowned(2, ListOfGuardsType, "list", because: YieldedOn(47)),
        Verify.ReadFromStoredContainer(3, "'List<T>.this[int]'", "Guard"),
        Verify.ContainerMovedFromUnowned(4, ListOfGuardsType, "list", because: YieldedOn(73)),
        Verify.ContainerMovedFromUnowned(5, ListOfGuardsType, "list", because: YieldedOn(91)),
        Verify.ContainerMovedFromUnowned(6, ListOfGuardsType, "list", because: YieldedOn(107)),
        Verify.ContainerMovedFromUnowned(7, ListOfGuardsType, "list", because: YieldedOn(121)));

    // An inner 'finally' whose first operation assigns the local a constant runs nothing that can throw while the local holds what
    // was handed out, and an empty 'finally' runs nothing at all: a 'finally' further out uses the local that the method owns, three
    // levels deep, with a 'using', a 'lock' or an 'await using' in between, whose clauses run no code that the method writes, and in
    // an async iterator. So does a 'finally' that handles every exception in a 'catch' of its own. An exception that leaves a
    // 'finally' skips the code after the 'try' statement, and on the path of a 'return' it abandons the 'return', so the caller
    // never gets the container.
    [TestMethod]
    public Task OwnLocal_IsItsOwnInAnOuterClauseWhereNothingCanThrowBeforeAnInnerFinallyAssigns() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        static class C
        {
            static readonly List<List<Guard>> s_sink = new();
            static readonly object s_gate = new();

            static Guard New() => default;

            static void Log() { }

            static void Check(bool fail)
            {
                if (fail)
                    throw new InvalidOperationException();
            }

            static IEnumerable<List<Guard>> AssignedNull()
            {
                var list = new List<Guard> { New() };

                try
                {
                    try { yield return list; }
                    finally { list = null!; Log(); }
                }
                finally { s_sink.Add(NonCopyable.Move(ref list)); }
            }

            static IEnumerable<List<Guard>> AssignedDefault(bool fail)
            {
                var list = new List<Guard> { New() };
                yield return list;

                try
                {
                    try { Check(fail); }
                    finally { list = default!; }
                }
                catch { s_sink.Add(NonCopyable.Move(ref list)); }
            }

            static IEnumerable<List<Guard>> ThreeLevelsWithAnEmptyFinally()
            {
                var list = new List<Guard> { New() };

                try
                {
                    try
                    {
                        try { yield return list; }
                        finally { list = null!; }
                    }
                    finally { }
                }
                finally { s_sink.Add(NonCopyable.Move(ref list)); }
            }

            static IEnumerable<List<Guard>> HandledInTheFinally()
            {
                var list = new List<Guard> { New() };

                try
                {
                    try { yield return list; }
                    finally
                    {
                        try
                        {
                            Log();
                            list = new List<Guard> { New() };
                        }
                        catch
                        {
                            list = null!;
                        }
                    }
                }
                finally { s_sink.Add(NonCopyable.Move(ref list)); }
            }

            static IEnumerable<List<Guard>> UsedAfterTheStatement()
            {
                var list = new List<Guard> { New() };

                try { yield return list; }
                finally { list = new List<Guard> { New() }; }

                s_sink.Add(NonCopyable.Move(ref list));
            }

            static IEnumerable<List<Guard>> ThroughAUsing()
            {
                var list = new List<Guard> { New() };

                try
                {
                    using (new Scope())
                    {
                        try { yield return list; }
                        finally { list = null!; }
                    }
                }
                finally { s_sink.Add(NonCopyable.Move(ref list)); }
            }

            static IEnumerable<List<Guard>> ThroughALock()
            {
                var list = new List<Guard> { New() };

                try
                {
                    lock (s_gate)
                    {
                        try { yield return list; }
                        finally { list = null!; }
                    }
                }
                finally { s_sink.Add(NonCopyable.Move(ref list)); }
            }

            static async IAsyncEnumerable<List<Guard>> ThroughAnAwaitUsing()
            {
                var list = new List<Guard> { New() };
                await Task.Yield();

                try
                {
                    await using (new AsyncScope())
                    {
                        try { yield return list; }
                        finally { list = null!; }
                    }
                }
                finally { s_sink.Add(NonCopyable.Move(ref list)); }
            }

            static List<Guard> ReturnedBeforeANestedTry(bool fail)
            {
                var list = new List<Guard> { New() };

                try { return list; }
                finally
                {
                    try
                    {
                        try { Check(fail); }
                        finally { list = new List<Guard> { New() }; }
                    }
                    finally { s_sink.Add(NonCopyable.Move(ref list)); }
                }
            }

            static List<Guard> ReadInACatchInTheFinally(bool fail)
            {
                var list = new List<Guard> { New() };

                try { return list; }
                finally
                {
                    try
                    {
                        try { Check(fail); }
                        finally { list = new List<Guard> { New() }; }
                    }
                    catch { Guard g = list[0]; g.Dispose(); }
                }
            }
        }

        sealed class Scope : IDisposable
        {
            public void Dispose() { }
        }

        sealed class AsyncScope : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => default;
        }

        {{Sources.Guard}}
        """);

    // Where an inner 'finally' leaves the local as it is on some path, a 'finally' or a 'catch' further out holds what was handed out:
    // an inner 'finally' that assigns nothing, one that assigns on one branch only, an exception that goes through it to a 'catch',
    // and a 'catch' inside a 'finally'. A filter runs before the 'finally' clauses that the exception passes on its way to it.
    [TestMethod]
    public Task OwnLocal_IsNotItsOwnInAnOuterClauseThatAnInnerFinallyLeavesAsItIs() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        static class C
        {
            static readonly List<List<Guard>> s_sink = new();

            static Guard New() => default;

            static void Check(bool fail)
            {
                if (fail)
                    throw new InvalidOperationException();
            }

            static bool Keep(List<Guard> kept) => kept.Count > 1;

            static IEnumerable<List<Guard>> AssignedInNoFinally(bool fail)
            {
                var list = new List<Guard> { New() };

                try
                {
                    try { yield return list; }
                    finally { Check(fail); }
                }
                finally { s_sink.Add(NonCopyable.Move(ref {|#0:list|})); }
            }

            static IEnumerable<List<Guard>> AssignedOnOneBranch(bool fresh)
            {
                var list = new List<Guard> { New() };

                try
                {
                    try { yield return list; }
                    finally
                    {
                        if (fresh)
                            list = new List<Guard> { New() };
                    }
                }
                finally { s_sink.Add(NonCopyable.Move(ref {|#1:list|})); }
            }

            static IEnumerable<List<Guard>> ThroughAFinallyToACatch(bool fail)
            {
                var list = new List<Guard> { New() };
                yield return list;

                try
                {
                    try { Check(fail); }
                    finally { Check(!fail); }
                }
                catch { s_sink.Add(NonCopyable.Move(ref {|#2:list|})); }
            }

            static IEnumerable<List<Guard>> InACatchInAFinally(bool fail)
            {
                var list = new List<Guard> { New() };
                yield return list;

                try { Check(fail); }
                finally
                {
                    try { Check(!fail); }
                    catch { s_sink.Add(NonCopyable.Move(ref {|#3:list|})); }
                }
            }

            static IEnumerable<List<Guard>> InAFilter(bool fail)
            {
                var list = new List<Guard> { New() };
                yield return list;

                try
                {
                    try { Check(fail); }
                    finally { list = new List<Guard> { New() }; }
                }
                catch (InvalidOperationException) when (Keep(NonCopyable.Move(ref {|#4:list|}))) { }
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ContainerMovedFromUnowned(0, ListOfGuardsType, "list", because: YieldedOn(25)),
        Verify.ContainerMovedFromUnowned(1, ListOfGuardsType, "list", because: YieldedOn(37)),
        Verify.ContainerMovedFromUnowned(2, ListOfGuardsType, "list", because: YieldedOn(50)),
        Verify.ContainerMovedFromUnowned(3, ListOfGuardsType, "list", because: YieldedOn(63)),
        Verify.ContainerMovedFromUnowned(4, ListOfGuardsType, "list", because: YieldedOn(76)));

    // An exception reaches a 'catch' with a filter through the filter, which runs code that can use the local, into its handler, as it
    // reaches a 'catch' with no filter: after a 'yield return' a 'continue', a 'goto' back or a move in such a 'catch' uses what the
    // consumer holds, also where the exception passes a 'finally' on its way there and in a 'finally' that runs where the consumer
    // stops, and so does a move in such a 'catch' inside the 'finally' after a 'return'. A filter never stops the exception, since it
    // can give false.
    [TestMethod]
    public Task OwnLocal_IsNotItsOwnInACatchWithAFilterOnAPathFromAHandOff() => Verify.AnalyzerAsync(
        $$"""
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        static class C
        {
            static readonly List<List<Guard>> s_kept = new();

            static Guard New() => default;

            static void Flaky() { }

            static IEnumerable<List<Guard>> ContinuedFromTheCatch(int rounds)
            {
                var batch = new List<Guard> { New() };

                for (int i = 0; i < rounds; i++)
                {
                    yield return {|#0:batch|};

                    try { Flaky(); }
                    catch (InvalidOperationException) when (i < rounds - 1) { continue; }

                    batch = new List<Guard> { New() };
                }
            }

            static IEnumerable<List<Guard>> GotoFromTheCatch(int rounds)
            {
                var batch = new List<Guard> { New() };
                int i = 0;
            top:
                yield return {|#1:batch|};

                try { Flaky(); }
                catch (Exception) when (++i < rounds) { goto top; }
            }

            static IEnumerable<List<Guard>> MovedInTheCatch()
            {
                var batch = new List<Guard> { New() };
                yield return batch;

                try { Flaky(); }
                catch (Exception) when (s_kept.Count >= 0) { s_kept.Add(NonCopyable.Move(ref {|#2:batch|})); }
            }

            static IEnumerable<List<Guard>> MovedInTheCatchPastAFinally()
            {
                var batch = new List<Guard> { New() };
                yield return batch;

                try
                {
                    try { Flaky(); }
                    finally { Flaky(); }
                }
                catch (Exception) when (s_kept.Count >= 0) { s_kept.Add(NonCopyable.Move(ref {|#3:batch|})); }
            }

            static IEnumerable<List<Guard>> MovedInTheCatchAfterACatchAll()
            {
                var batch = new List<Guard> { New() };
                yield return batch;

                try
                {
                    try { Flaky(); }
                    catch (InvalidOperationException) when (s_kept.Count > 0) { }
                    catch { throw; }
                }
                catch (Exception) when (s_kept.Count >= 0) { s_kept.Add(NonCopyable.Move(ref {|#4:batch|})); }
            }

            static IEnumerable<List<Guard>> MovedWhereTheConsumerStops()
            {
                var batch = new List<Guard> { New() };

                try { yield return batch; }
                finally
                {
                    try { Flaky(); }
                    catch (Exception) when (s_kept.Count >= 0) { s_kept.Add(NonCopyable.Move(ref {|#6:batch|})); }
                }
            }

            static List<Guard> MovedInTheFinallyAfterTheReturn()
            {
                var batch = new List<Guard> { New() };

                try { return batch; }
                finally
                {
                    try { Flaky(); }
                    catch (Exception) when (s_kept.Count >= 0) { s_kept.Add(NonCopyable.Move(ref {|#5:batch|})); }
                }
            }
        }

        {{Sources.Guard}}
        """,
        Verify.UnownedContainerReturned(0, "C.ContinuedFromTheCatch(int)", ListOfGuardsType),
        Verify.UnownedContainerReturned(1, "C.GotoFromTheCatch(int)", ListOfGuardsType),
        Verify.ContainerMovedFromUnowned(2, ListOfGuardsType, "batch", because: YieldedOn(42)),
        Verify.ContainerMovedFromUnowned(3, ListOfGuardsType, "batch", because: YieldedOn(51)),
        Verify.ContainerMovedFromUnowned(4, ListOfGuardsType, "batch", because: YieldedOn(64)),
        Verify.ContainerMovedFromUnowned(6, ListOfGuardsType, "batch", because: YieldedOn(79)),
        Verify.ContainerMovedFromUnowned(5, ListOfGuardsType, "batch", because: "the 'return' on line 91 hands it to the caller before the 'finally' runs"));

    // The value of a deconstruction is the tuple that it assigns, which holds what each of its targets holds after it. Where the code
    // uses that value, a container local among the targets is not the method's own: the tuple can put its container anywhere.
    [TestMethod]
    public Task OwnLocal_IsNotItsOwnWhereTheValueOfADeconstructionOfItIsUsed() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;

        static class C
        {
            static readonly List<List<Guard>> s_kept = new();

            static Guard New() => default;

            static List<Guard> KeptThroughTheTuple()
            {
                List<Guard> list;
                int n;
                var pair = ((list, n) = (new List<Guard> { New() }, 1));
                s_kept.Add(pair.Item1);
                return {|#0:list|};
            }

            static List<Guard> Nested()
            {
                List<Guard> list;
                int n, m;
                var all = (((list, n), m) = ((new List<Guard> { New() }, 1), 2));
                return {|#1:list|};
            }

            // A deconstruction that is a statement of its own is no use of its value.
            static List<Guard> AsAStatement()
            {
                List<Guard> list;
                int n;
                (list, n) = (new List<Guard> { New() }, 1);
                return list;
            }
        }

        {{Sources.Guard}}
        """,
        Returned(0, "C.KeptThroughTheTuple()", ListOfGuardsType, because: NotOwn(13, "the value of a deconstruction that assigns it is used")),
        Returned(1, "C.Nested()", ListOfGuardsType, because: NotOwn(22, "the value of a deconstruction that assigns it is used")));

    // The value of an assignment of a local is the container that the local holds from then on. Where the code uses it, it is a use
    // of the local at that place, after the assignment, and ends the local being the method's own where the use written out after
    // the assignment does: passed to what keeps it or to anything other than a parameter of its own type, put into a variable, a
    // tuple, a collection or an object, or handed on by a conditional, a '??' or a '??='.
    [TestMethod]
    public Task OwnLocal_TheValueOfAnAssignmentOfItIsAUseOfIt() => Verify.AnalyzerAsync(
        $$"""
        {{Types}}

        sealed class ListHolder
        {
            public List<Guard> List = new();
        }

        static class C
        {
            static readonly List<List<Guard>> s_sink = new();

            static List<Guard> NewList() => new() { default };
            static void Keep([Kept] List<Guard> list) { }
            static void Look(IReadOnlyList<Guard> list) { }
            static void LookIn(in List<Guard> list) { }
            static void Register(params List<Guard>[] lists) { }

            static void KeptByATypeParameter()
            {
                List<Guard> list;
                s_sink.Add(list = NewList());
                s_sink.Add(NonCopyable.Move(ref {|#0:list|}));
            }

            static List<Guard> KeptByAMarkedGeneric(Bag<List<Guard>> bag)
            {
                List<Guard> list;
                bag.Add(list = NewList());
                return {|#1:list|};
            }

            static List<Guard> KeptByAParameter()
            {
                List<Guard> list;
                Keep(list = NewList());
                return {|#2:list|};
            }

            static List<Guard> PassedToAnotherType()
            {
                List<Guard> list;
                Look(list = NewList());
                return {|#3:list|};
            }

            static List<Guard> PassedIn()
            {
                List<Guard> list;
                LookIn(list = NewList());
                return {|#4:list|};
            }

            static List<Guard> PassedToParams()
            {
                List<Guard> list;
                Register(list = NewList());
                return {|#5:list|};
            }

            static List<Guard> ReceiverOfAMemberThatKeeps()
            {
                List<Guard> list;
                (list = NewList()).Register();
                return {|#6:list|};
            }

            static List<Guard> InitializerOfAnotherLocal()
            {
                List<Guard> list;
                var other = list = NewList();
                return {|#7:list|};
            }

            static List<Guard> ValueOfAnotherAssignment()
            {
                List<Guard> list;
                List<Guard> other;
                other = list = NewList();
                return {|#8:list|};
            }

            static List<Guard> InATuple()
            {
                List<Guard> list;
                var pair = (list = NewList(), 1);
                return {|#9:list|};
            }

            static List<Guard> InACollectionExpression()
            {
                List<Guard> list;
                List<List<Guard>> all = [list = NewList()];
                return {|#10:list|};
            }

            static List<Guard> InAnObjectInitializer()
            {
                List<Guard> list;
                var holder = new ListHolder { List = list = NewList() };
                return {|#11:list|};
            }

            static List<Guard> InAConditional(bool b)
            {
                List<Guard> list = NewList();
                s_sink.Add(b ? list = NewList() : NewList());
                return {|#12:list|};
            }

            static List<Guard> InACoalesce()
            {
                List<Guard> list;
                s_sink.Add((list = NewList()) ?? NewList());
                return {|#13:list|};
            }

            static List<Guard> CoalesceAssigned()
            {
                List<Guard>? list = null;
                s_sink.Add(list ??= NewList());
                return {|#14:list|};
            }

            static Func<List<Guard>> InALambda() => () =>
            {
                List<Guard> list;
                Keep(list = NewList());
                return {|#15:list|};
            };
        }

        {{Sources.Guard}}
        """,
        Verify.ContainerMovedFromUnowned(0, ListOfGuardsType, "list", because: "on line 83 it is passed to 'List<List<Guard>>.Add(List<Guard>)', which is taken to keep what a type parameter is given"),
        Returned(1, "C.KeptByAMarkedGeneric(Bag<List<Guard>>)", ListOfGuardsType, because: NotOwn(90, "it is passed to 'Bag<List<Guard>>.Add(List<Guard>)', which is taken to keep what a type parameter is given")),
        Returned(2, "C.KeptByAParameter()", ListOfGuardsType, because: NotOwn(97, "it is passed to 'C.Keep(List<Guard>)', which keeps it")),
        Returned(3, "C.PassedToAnotherType()", ListOfGuardsType, because: NotOwn(104, "it is passed to 'C.Look(IReadOnlyList<Guard>)'")),
        Returned(4, "C.PassedIn()", ListOfGuardsType, because: NotOwn(111, "it is passed to 'C.LookIn(in List<Guard>)'")),
        Returned(5, "C.PassedToParams()", ListOfGuardsType, because: NotOwn(118, "it is passed to 'C.Register(params List<Guard>[])'")),
        Returned(6, "C.ReceiverOfAMemberThatKeeps()", ListOfGuardsType, because: NotOwn(125, "it is passed to 'Extensions.extension(List<Guard>).Register()', which keeps it")),
        Returned(7, "C.InitializerOfAnotherLocal()", ListOfGuardsType, because: NotOwn(132, "it is assigned to something else")),
        Returned(8, "C.ValueOfAnotherAssignment()", ListOfGuardsType, because: NotOwn(140, "it is assigned to something else")),
        Returned(9, "C.InATuple()", ListOfGuardsType, because: NotOwn(147, "it is assigned to something else")),
        Returned(10, "C.InACollectionExpression()", ListOfGuardsType, because: NotOwn(154, "it is assigned to something else")),
        Returned(11, "C.InAnObjectInitializer()", ListOfGuardsType, because: NotOwn(161, "it is assigned to something else")),
        Returned(12, "C.InAConditional(bool)", ListOfGuardsType, because: NotOwn(168, "it is used in a way that can keep it or a view of it")),
        Returned(13, "C.InACoalesce()", ListOfGuardsType, because: NotOwn(175, "it is passed to 'List<List<Guard>>.Add(List<Guard>)', which is taken to keep what a type parameter is given")),
        Returned(14, "C.CoalesceAssigned()", ListOfGuardsType, because: NotOwn(182, "it is passed to 'List<List<Guard>>.Add(List<Guard>)', which is taken to keep what a type parameter is given")),
        Returned(15, "lambda expression", ListOfGuardsType, because: NotOwn(189, "it is passed to 'C.Keep(List<Guard>)', which keeps it")));

    // The value of an assignment of a local that is used in the ways that leave the local the method's own written out leaves it
    // the method's own too: as the receiver of a member that takes in nothing stored, in a condition that only reads a count or
    // tests for null, passed to a method that only uses it, and returned or yielded, which hands out what the assignment put in.
    [TestMethod]
    public Task OwnLocal_IsItsOwnWhereTheValueOfAnAssignmentOfItIsUsedQuietly() => Verify.AnalyzerAsync(
        $$"""
        {{Types}}

        static class C
        {
            static List<Guard> NewList() => new() { default };
            static void Fill(List<Guard> list) { }

            static List<Guard> Receiver(RwLock rwLock)
            {
                List<Guard> list;
                (list = NewList()).Add(rwLock.Enter());
                return list;
            }

            static List<Guard> CountInACondition()
            {
                List<Guard> list;

                while ((list = NewList()).Count == 0)
                {
                }

                return list;
            }

            static List<Guard> TestedForNull()
            {
                List<Guard> list;

                if ((list = NewList()) != null)
                {
                }

                return list;
            }

            static List<Guard> PassedToWhatOnlyUsesIt()
            {
                List<Guard> list;
                Fill(list = NewList());
                return list;
            }

            static List<Guard> Returned()
            {
                List<Guard> list;
                return list = NewList();
            }

            static List<Guard> ReturnedCoalesceAssigned()
            {
                List<Guard>? list = null;
                return list ??= NewList();
            }

            static IEnumerable<List<Guard>> Yielded()
            {
                List<Guard> list;
                yield return list = NewList();
            }

            static Func<List<Guard>> ReturnedByALambda() => () =>
            {
                List<Guard> list;
                return list = NewList();
            };
        }

        {{Sources.Guard}}
        """);

    // A 'return' or a 'yield return' of an assignment of a local hands out the container that the local holds after the assignment,
    // so what runs after the hand-off without assigning the local anew uses what the caller or the consumer holds.
    [TestMethod]
    public Task OwnLocal_IsNotItsOwnAfterAHandOffOfAnAssignmentOfIt() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        static class C
        {
            static readonly List<List<Guard>> s_sink = new();

            static List<Guard> NewList() => new() { default };

            static IEnumerable<List<Guard>> MovedAfterTheYield()
            {
                List<Guard> list;
                yield return list = NewList();
                s_sink.Add(NonCopyable.Move(ref {|#0:list|}));
            }

            static IEnumerable<List<Guard>> YieldedAgain()
            {
                List<Guard> list;
                yield return {|#1:list = NewList()|};
                yield return {|#2:list|};
            }

            static List<Guard> ReadInTheFinally()
            {
                List<Guard> list = null!;

                try { return list = NewList(); }
                finally { Guard g = {|#3:list[0]|}; g.Dispose(); }
            }

            static List<Guard> CoalesceAssignedAndReadInTheFinally()
            {
                List<Guard>? list = null;

                try { return list ??= NewList(); }
                finally { Guard g = {|#4:list[0]|}; g.Dispose(); }
            }

            static (List<Guard>, Guard) ReadAfterItInTheReturn()
            {
                List<Guard> list;
                return (list = NewList(), {|#5:list[0]|});
            }
        }

        {{Sources.Guard}}
        """,
        Verify.ContainerMovedFromUnowned(0, ListOfGuardsType, "list", because: YieldedOn(13)),
        Verify.UnownedContainerReturned(1, "C.YieldedAgain()", ListOfGuardsType),
        Verify.UnownedContainerReturned(2, "C.YieldedAgain()", ListOfGuardsType),
        Verify.ReadFromStoredContainer(3, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(4, "'List<T>.this[int]'", "Guard"),
        Verify.ReadFromStoredContainer(5, "'List<T>.this[int]'", "Guard"));

    private static string YieldedOn(int line) => $"the iterator yields it on line {line} and goes on with it in the hands of its consumer";

    private static string NotOwn(int line, string because) => $"'list' is not the method's own anywhere in the method, because on line {line} {because}";

    private static string AssignedToSomethingElseOn(int line) => $"'list' is not the method's own anywhere in the method, because on line {line} it is assigned to something else";

    // A value of a non-copyable type that a 'finally' uses after it was returned was copied by the 'return', and so was an element
    // that is returned while the 'finally' still reads the container.
    [TestMethod]
    public Task Return_OfAValueOrAnElementThatAFinallyUsesIsACopy() => Verify.AnalyzerAsync(
        $$"""
        using System.Collections.Generic;

        static class C
        {
            static Guard New() => default;

            static Guard Value()
            {
                Guard guard = New();
                try { return {|#1:guard|}; }
                finally { {|#0:guard|}.Dispose(); }
            }

            static Guard Element()
            {
                var list = new List<Guard> { New() };
                try { return {|#2:list[^1]|}; }
                finally { list[0].Dispose(); }
            }
        }

        {{Sources.Guard}}
        """,
        Verify.UsedAfterHandOffInHandler(0, "guard", "Guard", "its value was returned", 1),
        Verify.ReadFromStoredContainer(2, "'List<T>.this[int]'", "Guard"));
}
