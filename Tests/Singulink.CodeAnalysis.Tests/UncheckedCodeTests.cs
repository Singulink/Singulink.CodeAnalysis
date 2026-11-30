using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Testing;
using PrefixClassName.MsTest;

namespace Singulink.CodeAnalysis.Tests;

/// <summary>
/// Tests of code of an assembly that was not built with the analyzer: the marker that tells the two apart, the marks that such an
/// assembly cannot grant, a member that gets at a non-copyable value other than by value (SCA1024), and a container that such a member
/// hands out.
/// </summary>
/// <remarks>
/// Docs: articles/rules/unchecked-code.md.
/// </remarks>
[PrefixTestClass]
public class UncheckedCodeTests
{
    // A library of a third party, with a non-copyable struct of its own.
    private const string Library = """
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        namespace ThirdParty
        {
            [NonCopyable]
            public struct Lease
            {
                public int Id;

                public void Release() { }

                public void Merge(ref Lease other) { }
            }

            public static class Leases
            {
                public static void Inspect(ref Lease lease) { }

                public static void Look(in Lease lease) { }

                public static void Take(Lease lease) { }

                public static void Fill(List<Lease> leases) { }

                public static void Scan(Span<Lease> leases) { }

                public static unsafe void Point(Lease* lease) { }

                public static void Make(out Lease lease) => lease = default;

                public static List<Lease> Create() => new();

                public static bool TryTake(out List<Lease> leases)
                {
                    leases = new();
                    return true;
                }

                public static void Extend(this List<Lease> leases) { }

                public static void Adopt([MovedFrom] ref List<Lease> leases) => leases = null!;

                public static T Move<[NonCopyable] T>([MovedFrom] ref T value)
                {
                    T moved = value;
                    value = default!;
                    return moved;
                }
            }

            public static class Ensure
            {
                public static void RefersToSomething([NotNullRef] ref int value) { }
            }

            public delegate void LeaseHandler(ref Lease lease);

            public sealed class Pool
            {
                public static Pool operator +(Pool pool, List<Lease> leases) => pool;

                public static explicit operator Pool(Lease[] leases) => new();
            }

            public class LeaseList : List<Lease> { }

            public interface ILeases : IReadOnlyList<Lease> { }

            public sealed class LeaseSet : ILeases
            {
                private readonly Lease[] _leases = new Lease[1];

                public Lease this[int index] => _leases[index];

                public int Count => _leases.Length;

                public IEnumerator<Lease> GetEnumerator() => ((IEnumerable<Lease>)_leases).GetEnumerator();

                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }

            public static class LeaseLists
            {
                public static LeaseList Make() => new();
            }
        }
        """;

    // The uses of the library. The places are marked for every finding that the rules for unchecked code can give.
    private const string Uses = """
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;
        using ThirdParty;

        unsafe class C
        {
            private Lease _lease;
            private Lease _other;
            private List<Lease> _leases = new();

            void Inbound(LeaseHandler handler, Lease* pointer)
            {
                {|#0:Leases.Inspect(ref _lease)|};
                {|#1:Leases.Look(in _lease)|};
                Leases.Take(NonCopyable.Move(ref _lease));
                Leases.Make(out var made);
                made.Release();

                var leases = new List<Lease>();
                {|#2:Leases.Fill(leases)|};
                {|#3:leases.Extend()|};
                {|#4:Leases.Scan(new Span<Lease>(new Lease[1]))|};

                {|#5:Leases.Point(pointer)|};

                {|#6:handler(ref _lease)|};

                // The members of the non-copyable type itself are trusted.
                _lease.Merge(ref _other);
                _lease.Release();
            }

            void Operators(Pool pool, List<Lease> leases, Lease[] array)
            {
                pool = {|#14:pool + leases|};
                pool = {|#15:(Pool)array|};
            }

            List<Lease> Filled()
            {
                var leases = new List<Lease>();
                {|#7:Leases.Fill(leases)|};
                return {|#8:leases|};
            }

            void Outbound()
            {
                Lease first = {|#9:Leases.Create()[0]|};
                Lease element = {|#10:LeaseLists.Make()[0]|};

                Leases.TryTake(out var taken);
                Lease out1 = {|#13:taken[0]|};
            }

            Lease Generic() => {|#11:Leases.Move(ref _lease)|};

            void Adopted() => {|#16:Leases.Adopt(ref {|#17:_leases|})|};

            Lease ThroughInterface()
            {
                ILeases leases = new LeaseSet();
                return {|#18:leases[0]|};
            }
        }

        static class Mover
        {
            static void Hand([MovedFrom] ref Lease from, ref Lease to, ref int count)
            {
                Ensure.RefersToSomething(ref count);
                to = from;
                {|#12:count|}++;
                from = default;
            }
        }
        """;

    // What a message says of a type of unchecked code that is a container through what it derives from or implements.
    private static string NeverNew(string type) =>
        $"'{type}' is of an assembly that was not built with the analyzer and is a container only through what it derives from or implements, " +
        "so nothing checks what its own code puts in it, and an object of it is never a new container";

    private static Task<MetadataReference> LibraryAsync(bool analyzed) =>
        Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, Library, analyzed);

    private static async Task<Verify.Test> CreateTestAsync(bool analyzed, string? listFile = null)
    {
        var test = new Verify.Test { TestCode = Uses };
        test.TestState.AdditionalReferences.Add(await LibraryAsync(analyzed));

        if (listFile is not null)
            test.TestState.AdditionalFiles.Add((Verify.ListFileName, listFile));

        return test;
    }

    // Built with the analyzer, the library is checked code: its marks hold, and nothing of the rules for unchecked code applies. A
    // class of it that derives from a listed container is never new for the members that it inherits, as before.
    [TestMethod]
    public async Task LibraryBuiltWithTheAnalyzer_IsCheckedCode()
    {
        var test = await CreateTestAsync(analyzed: true);
        test.ExpectedDiagnostics.Add(Verify.ReadFromStoredContainer(10, "'List<T>.this[int]'", "ThirdParty.Lease", canBeMoved: false));

        // A [MovedFrom] parameter of checked code moves the container, which the method must own.
        test.ExpectedDiagnostics.Add(Verify.ContainerMovedFromUnowned(17, "System.Collections.Generic.List<ThirdParty.Lease>", "_leases"));

        // A container that comes out through an 'out' argument is stored, from any assembly.
        test.ExpectedDiagnostics.Add(Verify.ReadFromStoredContainer(13, "'List<T>.this[int]'", "ThirdParty.Lease", "'taken' is not the method's own anywhere in the method, because on line 52 it is given what something else hands out"));
        await test.RunAsync();
    }

    // Built without it, every member that gets at a non-copyable value other than by value is reported, a container that one of its
    // members hands out or holds is stored, and the marks that grant something count as absent.
    [TestMethod]
    public async Task LibraryBuiltWithoutTheAnalyzer_IsUncheckedCode()
    {
        var test = await CreateTestAsync(analyzed: false);
        test.ExpectedDiagnostics.AddRange([
            Verify.UncheckedMember(0, "Leases.Inspect(ref Lease)", "lease", "ThirdParty.Lease", "M:ThirdParty.Leases.Inspect(ThirdParty.Lease@)"),
            Verify.UncheckedMember(1, "Leases.Look(in Lease)", "lease", "ThirdParty.Lease", "M:ThirdParty.Leases.Look(ThirdParty.Lease@)"),
            Verify.UncheckedMember(2, "Leases.Fill(List<Lease>)", "leases", "System.Collections.Generic.List<ThirdParty.Lease>", "M:ThirdParty.Leases.Fill(System.Collections.Generic.List{ThirdParty.Lease})"),
            Verify.UncheckedMember(3, "Leases.Extend(List<Lease>)", "leases", "System.Collections.Generic.List<ThirdParty.Lease>", "M:ThirdParty.Leases.Extend(System.Collections.Generic.List{ThirdParty.Lease})"),
            Verify.UncheckedMember(4, "Leases.Scan(Span<Lease>)", "leases", "System.Span<ThirdParty.Lease>", "M:ThirdParty.Leases.Scan(System.Span{ThirdParty.Lease})"),
            Verify.UncheckedMember(5, "Leases.Point(Lease*)", "lease", "ThirdParty.Lease*", "M:ThirdParty.Leases.Point(ThirdParty.Lease*)"),
            Verify.UncheckedMember(6, "LeaseHandler.Invoke(ref Lease)", "lease", "ThirdParty.Lease", "M:ThirdParty.LeaseHandler.Invoke(ThirdParty.Lease@)"),
            Verify.UncheckedMember(14, "Pool.operator +(Pool, List<Lease>)", "leases", "System.Collections.Generic.List<ThirdParty.Lease>", "M:ThirdParty.Pool.op_Addition(ThirdParty.Pool,System.Collections.Generic.List{ThirdParty.Lease})"),
            Verify.UncheckedMember(15, "Pool.explicit operator Pool(Lease[])", "leases", "ThirdParty.Lease[]", "M:ThirdParty.Pool.op_Explicit(ThirdParty.Lease[])~ThirdParty.Pool"),
            Verify.UncheckedMember(7, "Leases.Fill(List<Lease>)", "leases", "System.Collections.Generic.List<ThirdParty.Lease>", "M:ThirdParty.Leases.Fill(System.Collections.Generic.List{ThirdParty.Lease})"),
            Verify.UnownedContainerReturned(
                8,
                "C.Filled()",
                "System.Collections.Generic.List<ThirdParty.Lease>",
                "'leases' is not the method's own anywhere in the method, because on line 43 it is passed to 'Leases.Fill(List<Lease>)', " +
                "which is taken to keep it: the member is of an assembly that was not built with the analyzer, and the list does not mark it 'borrows'"),
            Verify.ReadFromStoredContainer(
                9,
                "'List<T>.this[int]'",
                "ThirdParty.Lease",
                because: "'Leases.Create()' is a member of an assembly that was not built with the analyzer, so the container that it hands " +
                    "out counts as held by something else; if it hands out a container that nothing else holds, add " +
                    "'M:ThirdParty.Leases.Create;new' to a NonCopyableSymbols.txt file",
                canBeMoved: false),
            Verify.ReadFromStoredContainer(10, "'List<T>.this[int]'", "ThirdParty.Lease", because: NeverNew("ThirdParty.LeaseList"), canBeMoved: false),
            Verify.UnlistedMemberOfUncheckedCode(11, "Leases.Move<T>(ref T)", "ThirdParty.Lease", "T", "M:ThirdParty.Leases.Move``1(``0@)"),
            Verify.UncheckedMember(16, "Leases.Adopt(ref List<Lease>)", "leases", "System.Collections.Generic.List<ThirdParty.Lease>", "M:ThirdParty.Leases.Adopt(System.Collections.Generic.List{ThirdParty.Lease}@)"),
            Verify.ReadFromStoredContainer(18, "'IReadOnlyList<T>.this[int]'", "ThirdParty.Lease", NeverNew("ThirdParty.ILeases")),
            Verify.MovedFromParameterNotAssignedAtOnceThroughReference(12, "from", "count"),
            Verify.ReadFromStoredContainer(13, "'List<T>.this[int]'", "ThirdParty.Lease", "'taken' is not the method's own anywhere in the method, because on line 52 it is given what something else hands out"),
        ]);

        await test.RunAsync();
    }

    // A list entry says of a member of such an assembly what the analyzer cannot see: 'borrows' that it only uses what it gets, 'new'
    // that a container that it hands out is held by nothing else.
    [TestMethod]
    public async Task LibraryBuiltWithoutTheAnalyzer_ListEntriesSayWhatItDoes()
    {
        var test = await CreateTestAsync(analyzed: false, listFile: """
            M:ThirdParty.Leases.Inspect(ThirdParty.Lease@);borrows
            M:ThirdParty.Leases.Look(ThirdParty.Lease@);borrows
            M:ThirdParty.Leases.Fill(System.Collections.Generic.List{ThirdParty.Lease});borrows
            M:ThirdParty.Leases.Extend(System.Collections.Generic.List{ThirdParty.Lease});borrows
            M:ThirdParty.Leases.Scan(System.Span{ThirdParty.Lease});borrows
            M:ThirdParty.Leases.Point(ThirdParty.Lease*);borrows
            M:ThirdParty.LeaseHandler.Invoke(ThirdParty.Lease@);borrows
            M:ThirdParty.Pool.op_Addition(ThirdParty.Pool,System.Collections.Generic.List{ThirdParty.Lease});borrows
            M:ThirdParty.Pool.op_Explicit(ThirdParty.Lease[])~ThirdParty.Pool;borrows
            M:ThirdParty.Leases.Create;new
            M:ThirdParty.Leases.Move``1(``0@);new
            M:ThirdParty.Leases.Adopt(System.Collections.Generic.List{ThirdParty.Lease}@);borrows
            """);

        // A class of the library that derives from a container stays one whose own code nobody checks, and the marks stay absent.
        test.ExpectedDiagnostics.AddRange([
            Verify.ReadFromStoredContainer(10, "'List<T>.this[int]'", "ThirdParty.Lease", because: NeverNew("ThirdParty.LeaseList"), canBeMoved: false),
            Verify.MovedFromParameterNotAssignedAtOnceThroughReference(12, "from", "count"),
            Verify.ReadFromStoredContainer(13, "'List<T>.this[int]'", "ThirdParty.Lease", "'taken' is not the method's own anywhere in the method, because on line 52 it is given what something else hands out"),
            Verify.ReadFromStoredContainer(18, "'IReadOnlyList<T>.this[int]'", "ThirdParty.Lease", NeverNew("ThirdParty.ILeases")),
        ]);

        await test.RunAsync();
    }

    // A setter, an init accessor and an indexer setter get their value as a parameter. A member of a non-copyable type is trusted with a
    // value of that type only, and a pointer at a pointer gets at what the innermost one points at.
    [TestMethod]
    public async Task LibraryBuiltWithoutTheAnalyzer_SettersOtherValuesOfANonCopyableTypeAndPointersAtPointersAreJudged()
    {
        var test = new Verify.Test {
            TestCode = """
                using System.Collections.Generic;
                using Vendor;

                unsafe class C
                {
                    private Guard _guard;
                    private Lease _lease;
                    private Lease _other;

                    void Setters(Holder holder)
                    {
                        {|#0:holder.SetOnly|} = new List<Guard>();
                        _ = new Holder { {|#1:InitOnly|} = new List<Guard>() };
                        {|#2:holder[0]|} = new List<Guard>();
                        {|#3:holder.Guards|} = new List<Guard>();
                        _ = holder.Guards.Count;
                    }

                    void Trust()
                    {
                        {|#4:Lease.Grab(ref _guard)|};
                        {|#5:_lease.Attach(new List<Guard>())|};
                        _lease.Join(ref _other);
                        _lease.Release();
                    }

                    void Pointers(Guard** guards) => {|#6:Raw.Fill(guards)|};
                }
                """,
        };

        test.TestState.AdditionalReferences.Add(await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, VendorLibrary, analyzed: false));
        const string GuardList = "System.Collections.Generic.List<Vendor.Guard>";

        test.ExpectedDiagnostics.AddRange([
            Verify.UncheckedMember(0, "Holder.SetOnly", "value", GuardList, "P:Vendor.Holder.SetOnly"),
            Verify.UncheckedMember(1, "Holder.InitOnly", "value", GuardList, "P:Vendor.Holder.InitOnly"),
            Verify.UncheckedMember(2, "Holder.this[int]", "value", GuardList, "P:Vendor.Holder.Item(System.Int32)"),
            Verify.UncheckedMember(3, "Holder.Guards", "value", GuardList, "P:Vendor.Holder.Guards"),
            Verify.UncheckedMember(4, "Lease.Grab(ref Guard)", "guard", "Vendor.Guard", "M:Vendor.Lease.Grab(Vendor.Guard@)"),
            Verify.UncheckedMember(5, "Lease.Attach(List<Guard>)", "guards", GuardList, "M:Vendor.Lease.Attach(System.Collections.Generic.List{Vendor.Guard})"),
            Verify.UncheckedMember(6, "Raw.Fill(Guard**)", "guards", "Vendor.Guard**", "M:Vendor.Raw.Fill(Vendor.Guard**)"),
        ]);

        await test.RunAsync();
    }

    // A library of a third party whose non-copyable struct holds containers and hands them out.
    private const string JobLibrary = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using Singulink.CodeAnalysis;

        namespace Jobs
        {
            [NonCopyable]
            public struct Ticket : IDisposable
            {
                public int Id;

                public void Dispose() { }
            }

            [NonCopyable]
            public struct Job
            {
                public Ticket Inner;
                private List<Ticket> _tickets;
                private Task<Ticket> _pending;

                public static Job Create() => default;

                public readonly List<Ticket> Tickets => _tickets;

                public readonly List<Ticket> GetTickets() => _tickets;

                public readonly List<Ticket> Snapshot() => _tickets.ToList();

                public readonly IEnumerable<Ticket> Drain() => _tickets;

                public readonly List<Ticket> Look() => _tickets;

                public readonly Task<Ticket> GetPending() => _pending;

                public readonly Job Clone() => this;

                public readonly Ticket TakeInner() => Inner;
            }

            public struct Order
            {
                public Ticket Inner;
                private List<Ticket> _tickets;

                public readonly List<Ticket> GetTickets() => _tickets;
            }

            [NonCopyable]
            public struct Batch<T>
            {
                private List<T> _items;

                public readonly List<T> Items() => _items;
            }
        }
        """;

    // A container that a member of the non-copyable type itself hands out is stored as well, unless a list entry marks the member
    // 'new', or 'drains' for a sequence: the member is trusted with the value that it is called on, but what it hands out can be
    // what that value holds. The same goes for a struct that a 'noncopyable' line makes non-copyable. The value is a temporary copy
    // that is only read where it is a list element, so the list that comes out of it is judged as read in place. A member that
    // returns a non-copyable value by value, the type itself included, hands out a new value.
    [TestMethod]
    public async Task LibraryBuiltWithoutTheAnalyzer_AContainerThatAMemberOfTheNonCopyableTypeHandsOutIsStored()
    {
        var test = new Verify.Test {
            TestCode = """
                using System.Collections.Generic;
                using System.Threading.Tasks;
                using Jobs;

                sealed class C
                {
                    private readonly List<Job> _list = new();
                    private readonly Job[] _array = new Job[4];
                    private readonly List<Order> _orders = new();
                    private readonly Order[] _orderArray = new Order[4];

                    void Elements(int i)
                    {
                        Ticket byIndex = {|#0:_list[i].GetTickets()[0]|};
                        Ticket fromTheEnd = {|#1:_list[^1].GetTickets()[0]|};
                        Ticket inPlace = {|#2:_array[i].GetTickets()[0]|};
                        Ticket ofProperty = {|#3:_list[i].Tickets[0]|};
                        Ticket ofOrder = {|#4:_orders[i].GetTickets()[0]|};
                        Ticket ofOrderInPlace = {|#5:_orderArray[i].GetTickets()[0]|};
                        Ticket borrowed = {|#6:_array[i].Look()[0]|};
                    }

                    List<Ticket> ReturnedByIndex(int i) => {|#7:_list[i].GetTickets()|};

                    List<Ticket> ReturnedFromTheEnd() => {|#8:_list[^1].GetTickets()|};

                    List<Ticket> ReturnedInPlace(int i) => {|#9:_array[i].GetTickets()|};

                    async Task<Ticket> Awaited(int i) => {|#10:await _list[i].GetPending()|};

                    async Task<Ticket> AwaitedInPlace(int i) => {|#11:await _array[i].GetPending()|};

                    void Enumerated(int i)
                    {
                        foreach (var ticket in {|#12:_list[i].GetTickets()|}) { }
                        foreach (var ticket in {|#13:_array[i].GetTickets()|}) { }
                    }

                    // A 'new' entry and a 'drains' entry vouch for what the member hands out, and a value by value is new.
                    List<Ticket> Vouched(int i)
                    {
                        Ticket first = _list[i].Snapshot()[0];
                        Ticket second = _array[i].Snapshot()[0];

                        foreach (var ticket in _list[^1].Drain()) { }
                        foreach (var ticket in _array[i].Drain()) { }

                        Job created = Job.Create();
                        Job cloned = _array[i].Clone();
                        Ticket inner = _array[i].TakeInner();
                        return _array[i].Snapshot();
                    }
                }
                """,
        };

        test.TestState.AdditionalReferences.Add(await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, JobLibrary, analyzed: false, "Jobs"));
        test.TestState.AdditionalFiles.Add((Verify.ListFileName, """
            M:Jobs.Job.Snapshot;new
            M:Jobs.Job.Drain;drains
            M:Jobs.Job.Look;borrows
            T:Jobs.Order;noncopyable
            """));

        const string Tickets = "System.Collections.Generic.List<Jobs.Ticket>";

        test.ExpectedDiagnostics.AddRange([
            Element(0, "Job.GetTickets()"),
            Element(1, "Job.GetTickets()"),
            Element(2, "Job.GetTickets()"),
            Element(3, "Job.Tickets", "P:Jobs.Job.Tickets"),
            Element(4, "Order.GetTickets()", "M:Jobs.Order.GetTickets"),
            Element(5, "Order.GetTickets()", "M:Jobs.Order.GetTickets"),
            Verify.ReadFromStoredContainer(6, "'List<T>.this[int]'", "Jobs.Ticket", HandedOutByListedMember("Job.Look()", "M:Jobs.Job.Look"), canBeMoved: false),
            Verify.UnownedContainerReturned(7, "C.ReturnedByIndex(int)", Tickets, HandedOut("Job.GetTickets()", "M:Jobs.Job.GetTickets"), createdHere: false),
            Verify.UnownedContainerReturned(8, "C.ReturnedFromTheEnd()", Tickets, HandedOut("Job.GetTickets()", "M:Jobs.Job.GetTickets"), createdHere: false),
            Verify.UnownedContainerReturned(9, "C.ReturnedInPlace(int)", Tickets, HandedOut("Job.GetTickets()", "M:Jobs.Job.GetTickets"), createdHere: false),
            Verify.ReadFromStoredContainer(10, "'await'", "Jobs.Ticket", HandedOut("Job.GetPending()", "M:Jobs.Job.GetPending"), canBeMoved: false),
            Verify.ReadFromStoredContainer(11, "'await'", "Jobs.Ticket", HandedOut("Job.GetPending()", "M:Jobs.Job.GetPending"), canBeMoved: false),
            Verify.ForEachOverStoredList(12, "Jobs.Ticket", "ticket", "list", HandedOut("Job.GetTickets()", "M:Jobs.Job.GetTickets")),
            Verify.ForEachOverStoredList(13, "Jobs.Ticket", "ticket", "list", HandedOut("Job.GetTickets()", "M:Jobs.Job.GetTickets")),
        ]);

        await test.RunAsync();

        static DiagnosticResult Element(int location, string member, string id = "M:Jobs.Job.GetTickets") =>
            Verify.ReadFromStoredContainer(location, "'List<T>.this[int]'", "Jobs.Ticket", HandedOut(member, id), canBeMoved: false);
    }

    // What counts as new about the result of a member of unchecked code is no reason to judge the container that it hands out of a
    // temporary copy as read in place: without a list entry nothing vouches for it, so the copy stays reported, as for a member of a
    // generic struct that the list does not have.
    [TestMethod]
    public async Task LibraryBuiltWithoutTheAnalyzer_AnUnlistedMemberGivesNoReasonToJudgeWhatItHandsOutOfACopyAsNew()
    {
        var test = new Verify.Test {
            TestCode = """
                using System.Collections.Generic;
                using Jobs;

                sealed class C
                {
                    private readonly List<Batch<Ticket>> _list = new();
                    private readonly Batch<Ticket>[] _array = new Batch<Ticket>[4];

                    List<Ticket> ByIndex(int i) => {|#0:{|#1:_list[i]|}.Items()|};

                    List<Ticket> InPlace(int i) => {|#2:_array[i].Items()|};
                }
                """,
        };

        test.TestState.AdditionalReferences.Add(await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, JobLibrary, analyzed: false, "Jobs"));

        test.ExpectedDiagnostics.AddRange([
            Verify.ReadFromStoredContainer(1, "'List<T>.this[int]'", "Jobs.Batch<Jobs.Ticket>"),
            Verify.UnlistedMember(0, "Batch<T>.Items()", "Jobs.Ticket", "T", "M:Jobs.Batch`1.Items"),
            Verify.UnlistedMember(2, "Batch<T>.Items()", "Jobs.Ticket", "T", "M:Jobs.Batch`1.Items"),
        ]);

        await test.RunAsync();
    }

    // What a message says of a container that a member of unchecked code hands out.
    private static string HandedOut(string member, string id) =>
        $"'{member}' is a member of an assembly that was not built with the analyzer, so the container that it hands out counts as held by " +
        $"something else; if it hands out a container that nothing else holds, add '{id};new' to a NonCopyableSymbols.txt file";

    // The same for a member that a line of a symbol list file names without 'new': a second line would have no effect beside it.
    private static string HandedOutByListedMember(string member, string id) =>
        $"'{member}' is a member of an assembly that was not built with the analyzer, so the container that it hands out counts as held by " +
        $"something else; if it hands out a container that nothing else holds, change its line in the symbol list file to '{id};new', since " +
        "a second line for it has no effect";

    // The same for a member of checked code that has no body.
    private static string HandedOutWithoutBody(string member, string id) =>
        $"'{member}' has no body that the analyzer checks, so the container that it hands out counts as held by something else; if it " +
        $"hands out a container that nothing else holds, add '{id};new' to a NonCopyableSymbols.txt file";

    private const string OwnerLibrary = """
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        namespace Owners
        {
            [NonCopyable]
            public struct Ticket : IDisposable
            {
                public int Id;

                public void Dispose() { }
            }

            public sealed class Owner
            {
                private static readonly List<Ticket> s_shared = new();
                private readonly List<Ticket> _tickets = new();

                public List<Ticket> GetTickets() => _tickets;

                public IEnumerable<Ticket> Drain() => _tickets;

                public Func<List<Ticket>> GetFactory() => () => _tickets;

                public static List<Ticket> Shared() => s_shared;

                public static List<Ticket> Create() => new();
            }

            public static class OwnerExtensions
            {
                extension(Owner owner)
                {
                    public List<Ticket> Of() => owner.GetTickets();
                }
            }

            [NonCopyable]
            public struct Pack
            {
                private List<Ticket> _tickets;

                public readonly List<Ticket> Plain() => _tickets;

                public static List<Ticket> operator +(Pack pack, int count) => pack._tickets;

                public static List<Ticket> operator -(Pack pack, int count) => pack._tickets;

                public static explicit operator List<Ticket>(Pack pack) => pack._tickets;
            }
        }
        """;

    // A delegate that is made from a member of unchecked code hands out what that member does when it is called by name: a container
    // that something else holds, unless a list entry says 'new', or 'drains' for a sequence. That holds for a bound and an open method
    // group, a static member and a member of an extension block, wherever the compiler makes the delegate. A lambda that only calls
    // the member is checked code, which returns what the member hands out. A delegate that unchecked code made itself is a value
    // like any other that it hands out.
    [TestMethod]
    public async Task LibraryBuiltWithoutTheAnalyzer_ADelegateMadeFromAMemberHandsOutWhatTheMemberDoes()
    {
        var test = new Verify.Test {
            TestCode = """
                using System;
                using System.Collections.Generic;
                using Owners;
                using Singulink.CodeAnalysis;

                [NonCopyable]
                struct Job
                {
                    private readonly Func<List<Ticket>> _tickets;

                    public Job(Owner owner) => _tickets = {|#0:owner.GetTickets|};

                    public readonly List<Ticket> Tickets() => _tickets();
                }

                sealed class C
                {
                    static readonly Func<List<Ticket>> s_field = {|#1:Owner.Shared|};
                    static readonly Func<List<Ticket>>[] s_array = [{|#2:Owner.Shared|}];
                    static readonly List<Func<List<Ticket>>> s_list = new() { {|#3:Owner.Shared|} };

                    static void Take(Func<List<Ticket>> make) { }

                    static Func<List<Ticket>> Returned() => {|#4:Owner.Shared|};

                    static void Passed() => Take({|#5:Owner.Shared|});

                    static Ticket Local(Owner owner)
                    {
                        Func<List<Ticket>> make = {|#6:owner.GetTickets|};
                        return make()[0];
                    }

                    static Ticket Created() => new Func<List<Ticket>>({|#7:Owner.Shared|})()[0];

                    static Func<Owner, List<Ticket>> Open() => {|#8:OwnerExtensions.Of|};

                    static List<Ticket> Forwarding(Owner owner)
                    {
                        Func<List<Ticket>> make = () => {|#9:owner.GetTickets()|};
                        return make();
                    }

                    // What the list vouches for, and a delegate that the library made.
                    static Func<List<Ticket>> Vouched() => Owner.Create;

                    static Func<IEnumerable<Ticket>> Drained(Owner owner) => owner.Drain;

                    static Func<List<Ticket>> MadeByTheLibrary(Owner owner) => owner.GetFactory();
                }
                """,
        };

        test.TestState.AdditionalReferences.Add(await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, OwnerLibrary, analyzed: false, "Owners"));
        test.TestState.AdditionalFiles.Add((Verify.ListFileName, """
            M:Owners.Owner.Create;new
            M:Owners.Owner.Drain;drains
            """));

        const string Tickets = "System.Collections.Generic.List<Owners.Ticket>";

        test.ExpectedDiagnostics.AddRange([
            Verify.DelegateHandsOutStoredContainer(0, "Owner.GetTickets()", Tickets),
            Verify.DelegateHandsOutStoredContainer(1, "Owner.Shared()", Tickets),
            Verify.DelegateHandsOutStoredContainer(2, "Owner.Shared()", Tickets),
            Verify.DelegateHandsOutStoredContainer(3, "Owner.Shared()", Tickets),
            Verify.DelegateHandsOutStoredContainer(4, "Owner.Shared()", Tickets),
            Verify.DelegateHandsOutStoredContainer(5, "Owner.Shared()", Tickets),
            Verify.DelegateHandsOutStoredContainer(6, "Owner.GetTickets()", Tickets),
            Verify.DelegateHandsOutStoredContainer(7, "Owner.Shared()", Tickets),
            Verify.DelegateHandsOutStoredContainer(8, "OwnerExtensions.Of(Owner)", Tickets),
            Verify.UnownedContainerReturned(9, "lambda expression", Tickets, HandedOut("Owner.GetTickets()", "M:Owners.Owner.GetTickets"), createdHere: false),
        ]);

        await test.RunAsync();
    }

    // An operator and a conversion of unchecked code are members like any other: what they hand out is stored, and the message says
    // which entry vouches for them. A member that a line already names without 'new' is told to get the marker on that line, since a
    // second line for it would have no effect.
    [TestMethod]
    public async Task LibraryBuiltWithoutTheAnalyzer_TheHintNamesTheEntryOfAnOperatorAndTheLineThatIsThere()
    {
        var test = new Verify.Test {
            TestCode = """
                using System.Collections.Generic;
                using Owners;

                sealed class C
                {
                    static Ticket Added(Pack pack) => {|#0:(pack + 1)[0]|};

                    static Ticket Converted(Pack pack) => {|#1:((List<Ticket>)pack)[0]|};

                    static Ticket Listed(Pack pack) => {|#2:pack.Plain()[0]|};

                    static Ticket Vouched(Pack pack) => (pack - 1)[0];
                }
                """,
        };

        test.TestState.AdditionalReferences.Add(await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, OwnerLibrary, analyzed: false, "Owners"));
        test.TestState.AdditionalFiles.Add((Verify.ListFileName, """
            M:Owners.Pack.Plain
            M:Owners.Pack.op_Subtraction(Owners.Pack,System.Int32);new
            """));

        test.ExpectedDiagnostics.AddRange([
            Element(0, HandedOut("Pack.operator +(Pack, int)", "M:Owners.Pack.op_Addition(Owners.Pack,System.Int32)")),
            Element(1, HandedOut("Pack.explicit operator List<Ticket>(Pack)", "M:Owners.Pack.op_Explicit(Owners.Pack)~System.Collections.Generic.List{Owners.Ticket}")),
            Element(2, HandedOutByListedMember("Pack.Plain()", "M:Owners.Pack.Plain"), canBeMoved: false),
        ]);

        await test.RunAsync();

        static DiagnosticResult Element(int location, string because, bool canBeMoved = true) =>
            Verify.ReadFromStoredContainer(location, "'List<T>.this[int]'", "Owners.Ticket", because, canBeMoved);
    }

    // A method of checked code that has no body has nothing that the analyzer checks: what it hands out is code outside the
    // compilation, as for a member of unchecked code. A container that it hands out is stored unless a list entry says 'new', where
    // it is called by name, out of a member that returns it, and through a delegate. A partial method whose implementing part is
    // there has that part's body.
    [TestMethod]
    public async Task MethodWithoutABody_HandsOutAStoredContainer()
    {
        var test = new Verify.Test {
            TestCode = """
                using System;
                using System.Collections.Generic;
                using System.Runtime.CompilerServices;
                using System.Runtime.InteropServices;
                using Owners;
                using Singulink.CodeAnalysis;

                static partial class Access
                {
                    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Plain")]
                    public static extern List<Ticket> CallPlain(ref Pack pack);

                    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Plain")]
                    public static extern List<Ticket> CallVouched(ref Pack pack);

                    [DllImport("native")]
                    public static extern List<Ticket> Native();

                    [MethodImpl(MethodImplOptions.InternalCall)]
                    public static extern List<Ticket> Internal();

                    public static partial List<Ticket> Implemented();

                    public static partial List<Ticket> Implemented() => new();
                }

                [NonCopyable]
                struct Accessing
                {
                    public Pack Pack;

                    public readonly List<Ticket> Via() => {|#0:Access.CallPlain(ref Unsafe.AsRef(in Pack))|};
                }

                sealed class C
                {
                    static Ticket Direct(Pack pack) => {|#1:Access.CallPlain(ref pack)[0]|};

                    static Ticket OutOfACopy(List<Accessing> list) => list[0].Via()[0];

                    static Ticket Native() => {|#2:Access.Native()[0]|};

                    static Ticket Internal() => {|#3:Access.Internal()[0]|};

                    static List<Ticket> Returned() => {|#4:Access.Native()|};

                    static Func<List<Ticket>> Made() => {|#5:Access.Native|};

                    static Ticket Vouched(Pack pack) => Access.CallVouched(ref pack)[0];

                    static Ticket Implemented() => Access.Implemented()[0];
                }
                """,
        };

        test.TestState.AdditionalReferences.Add(await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, OwnerLibrary, analyzed: false, "Owners"));
        test.TestState.AdditionalFiles.Add((Verify.ListFileName, """
            M:Access.CallVouched(Owners.Pack@);new
            """));

        const string Tickets = "System.Collections.Generic.List<Owners.Ticket>";

        test.ExpectedDiagnostics.AddRange([
            Verify.UnownedContainerReturned(0, "Accessing.Via()", Tickets, HandedOutWithoutBody("Access.CallPlain(ref Pack)", "M:Access.CallPlain(Owners.Pack@)"), createdHere: false),
            Element(1, HandedOutWithoutBody("Access.CallPlain(ref Pack)", "M:Access.CallPlain(Owners.Pack@)")),
            Element(2, HandedOutWithoutBody("Access.Native()", "M:Access.Native")),
            Element(3, HandedOutWithoutBody("Access.Internal()", "M:Access.Internal")),
            Verify.UnownedContainerReturned(4, "C.Returned()", Tickets, HandedOutWithoutBody("Access.Native()", "M:Access.Native"), createdHere: false),
            Verify.DelegateHandsOutStoredContainer(5, "Access.Native()", Tickets),
        ]);

        await test.RunAsync();

        static DiagnosticResult Element(int location, string because) =>
            Verify.ReadFromStoredContainer(location, "'List<T>.this[int]'", "Owners.Ticket", because, canBeMoved: false);
    }

    // A method without a body in a referenced assembly that was built with the analyzer is judged as in source: one with
    // [UnsafeAccessor], [MethodImpl(MethodImplOptions.InternalCall)] or [DllImport] hands out a stored container, where it is called
    // by name, out of a member that returns it, and through a delegate. A list entry marked 'new' vouches for it, a method with a body
    // is checked, and the 'Invoke' of a delegate type of the assembly hands out what the delegate does.
    [TestMethod]
    public async Task MethodWithoutABody_OfAReferencedAnalyzedAssemblyHandsOutAStoredContainer()
    {
        var test = new Verify.Test {
            TestCode = """
                using System;
                using System.Collections.Generic;
                using Accessors;

                sealed class C
                {
                    static Ticket Accessed() => {|#0:Access.CallTickets(null)[0]|};

                    static Ticket Internal() => {|#1:Access.Internal()[0]|};

                    static Ticket Native() => {|#2:Access.Native()[0]|};

                    static List<Ticket> Returned() => {|#3:Access.CallTickets(null)|};

                    static List<Ticket> ReturnedInternal() => {|#4:Access.Internal()|};

                    static Func<Holder, List<Ticket>> Made() => {|#5:Access.CallTickets|};

                    static Func<List<Ticket>> MadeInternal() => {|#6:Access.Internal|};

                    static Ticket Vouched() => Access.CallVouched(null)[0];

                    static Ticket Created() => Access.Create()[0];

                    static Ticket Invoked(Making making) => making()[0];
                }
                """,
        };

        test.TestState.AdditionalReferences.Add(await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, """
            using System;
            using System.Collections.Generic;
            using System.Runtime.CompilerServices;
            using System.Runtime.InteropServices;
            using Singulink.CodeAnalysis;

            namespace Accessors
            {
                [NonCopyable]
                public struct Ticket : IDisposable
                {
                    public int Id;

                    public void Dispose() { }
                }

                public sealed class Holder
                {
                    private static readonly List<Ticket> s_tickets = new();

                    private static List<Ticket> Tickets() => s_tickets;
                }

                public delegate List<Ticket> Making();

                public static class Access
                {
                    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "Tickets")]
                    public static extern List<Ticket> CallTickets(Holder holder);

                    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "Tickets")]
                    public static extern List<Ticket> CallVouched(Holder holder);

                    [MethodImpl(MethodImplOptions.InternalCall)]
                    public static extern List<Ticket> Internal();

                    [DllImport("native")]
                    public static extern List<Ticket> Native();

                    public static List<Ticket> Create() => new();
                }
            }
            """, analyzed: true, "Accessors"));

        test.TestState.AdditionalFiles.Add((Verify.ListFileName, """
            M:Accessors.Access.CallVouched(Accessors.Holder);new
            """));

        const string Tickets = "System.Collections.Generic.List<Accessors.Ticket>";

        test.ExpectedDiagnostics.AddRange([
            Element(0, HandedOutWithoutBody("Access.CallTickets(Holder)", "M:Accessors.Access.CallTickets(Accessors.Holder)")),
            Element(1, HandedOutWithoutBody("Access.Internal()", "M:Accessors.Access.Internal")),
            Element(2, HandedOutWithoutBody("Access.Native()", "M:Accessors.Access.Native")),
            Verify.UnownedContainerReturned(3, "C.Returned()", Tickets, HandedOutWithoutBody("Access.CallTickets(Holder)", "M:Accessors.Access.CallTickets(Accessors.Holder)"), createdHere: false),
            Verify.UnownedContainerReturned(4, "C.ReturnedInternal()", Tickets, HandedOutWithoutBody("Access.Internal()", "M:Accessors.Access.Internal"), createdHere: false),
            Verify.DelegateHandsOutStoredContainer(5, "Access.CallTickets(Holder)", Tickets),
            Verify.DelegateHandsOutStoredContainer(6, "Access.Internal()", Tickets),
        ]);

        await test.RunAsync();

        static DiagnosticResult Element(int location, string because) =>
            Verify.ReadFromStoredContainer(location, "'List<T>.this[int]'", "Accessors.Ticket", because, canBeMoved: false);
    }

    // A delegate that is made from a member of unchecked code only to be removed from an event or from another delegate is never
    // called, so no container comes out of it.
    [TestMethod]
    public async Task LibraryBuiltWithoutTheAnalyzer_ADelegateThatIsRemovedHandsOutNothing()
    {
        var test = new Verify.Test {
            TestCode = """
                using System;
                using System.Collections.Generic;
                using Owners;

                sealed class C
                {
                    Func<List<Ticket>>? _makers;

                    event Func<List<Ticket>>? Made;

                    void Added(Owner owner) => Made += {|#0:owner.GetTickets|};

                    void Removed(Owner owner)
                    {
                        Made -= owner.GetTickets;
                        Made -= Owner.Shared;
                        _makers -= owner.GetTickets;
                        _makers = _makers - Owner.Shared;
                    }
                }
                """,
        };

        test.TestState.AdditionalReferences.Add(await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, OwnerLibrary, analyzed: false, "Owners"));
        test.ExpectedDiagnostics.Add(Verify.DelegateHandsOutStoredContainer(0, "Owner.GetTickets()", "System.Collections.Generic.List<Owners.Ticket>"));

        await test.RunAsync();
    }

    // A member that the compiler calls for an operation, with nothing written for it, is judged as the member written out: what it gets
    // and what it hands out.
    [TestMethod]
    public async Task LibraryBuiltWithoutTheAnalyzer_MembersThatTheCompilerCallsAreJudgedAsWrittenOut()
    {
        var test = new Verify.Test {
            TestCode = """
                using System;
                using System.Collections.Generic;
                using System.Threading.Tasks;
                using Vendor;

                class C
                {
                    void ForEach(List<List<Guard>> lists)
                    {
                        foreach (Pool pool in {|#0:{|#1:lists|}|}) { }
                    }

                    Pool[] Spread()
                    {
                        var lists = new List<List<Guard>>();
                        return [.. {|#2:lists|}];
                    }

                    void Compound(List<Guard> guards, Pool pool) => {|#4:guards += pool|};

                    void Deconstruction(Pair pair)
                    {
                        (Pool pool, int count) = {|#5:pair|};
                    }

                    void Event(Box box, Action<List<Guard>> handler)
                    {
                        {|#6:box.Handed|} += handler;
                        {|#7:box.Handed|} -= handler;
                    }

                    Guard Current()
                    {
                        foreach (var guards in new Lists())
                            return {|#8:guards[0]|};

                        return default;
                    }

                    Guard Enumerator()
                    {
                        foreach (var guard in {|#9:new Guards()|})
                            return guard;

                        return default;
                    }

                    Guard Source()
                    {
                        foreach (var guard in {|#11:new GuardSource()|})
                            return guard;

                        return default;
                    }

                    Guard OwnEnumerator()
                    {
                        foreach (var guard in {|#12:new EnumeratorSource()|})
                            return guard;

                        return default;
                    }

                    async Task<int> Await()
                    {
                        Guard guard = {|#10:(await new Awaitable())[0]|};
                        return guard.Id;
                    }
                }
                """,
        };

        test.TestState.AdditionalReferences.Add(await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, VendorLibrary, analyzed: false));
        const string GuardList = "System.Collections.Generic.List<Vendor.Guard>";
        const string ToPool = "M:Vendor.Pool.op_Implicit(System.Collections.Generic.List{Vendor.Guard})~Vendor.Pool";

        test.ExpectedDiagnostics.AddRange([
            Verify.OpaqueConversion(1, GuardList, "Vendor.Pool"),
            Verify.UncheckedMember(0, "Pool.implicit operator Pool(List<Guard>)", "guards", GuardList, ToPool),
            Verify.UncheckedMember(2, "Pool.implicit operator Pool(List<Guard>)", "guards", GuardList, ToPool),
            Verify.UncheckedMember(4, "Pool.implicit operator Pool(List<Guard>)", "guards", GuardList, ToPool),
            Verify.UncheckedMember(5, "Pool.implicit operator Pool(List<Guard>)", "guards", GuardList, ToPool),
            Verify.UncheckedMember(6, "Box.Handed", "value", "System.Action<" + GuardList + ">", "E:Vendor.Box.Handed"),
            Verify.UncheckedMember(7, "Box.Handed", "value", "System.Action<" + GuardList + ">", "E:Vendor.Box.Handed"),
            Verify.ReadFromStoredContainer(8, "'List<T>.this[int]'", "Vendor.Guard", "'guards' is not the method's own anywhere in the method, because on line 34 it is given what something else holds"),
            Verify.ReadFromStoredContainer(9, "'foreach'", "Vendor.Guard", NeverNew("Vendor.Guards")),
            Verify.ReadFromStoredContainer(
                10,
                "'List<T>.this[int]'",
                "Vendor.Guard",
                "'Awaiter.GetResult()' is a member of an assembly that was not built with the analyzer, so the container that it hands out " +
                    "counts as held by something else; if it hands out a container that nothing else holds, add 'M:Vendor.Awaiter.GetResult;new' " +
                    "to a NonCopyableSymbols.txt file"),
            Verify.ReadFromStoredContainer(
                11,
                "'foreach'",
                "Vendor.Guard",
                "'GuardSource.GetEnumerator()' is a member of an assembly that was not built with the analyzer, so the container that it hands " +
                    "out counts as held by something else; if it hands out a container that nothing else holds, add " +
                    "'M:Vendor.GuardSource.GetEnumerator;new' to a NonCopyableSymbols.txt file"),
            Verify.ReadFromStoredContainer(12, "'foreach'", "Vendor.Guard", NeverNew("Vendor.IGuardEnumerator")),
        ]);

        await test.RunAsync();
    }

    // A mark that does not count in an assembly that was not built with the analyzer is named as such, not as missing.
    [TestMethod]
    public async Task LibraryBuiltWithoutTheAnalyzer_MessagesSayThatItsMarksDoNotCount()
    {
        var test = new Verify.Test {
            TestCode = """
                using Singulink.CodeAnalysis;
                using Vendor;

                sealed class MyMover : Mover
                {
                    public override void Move([MovedFrom] ref Guard {|#0:from|}, out Guard to)
                    {
                        to = from;
                        from = default;
                    }
                }

                static class Handlers
                {
                    static MoverHandler Make() => {|#1:([MovedFrom] ref Guard from, out Guard to) =>
                    {
                        to = from;
                        from = default;
                    }|};
                }
                """,
        };

        test.TestState.AdditionalReferences.Add(await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, VendorLibrary, analyzed: false));

        test.ExpectedDiagnostics.AddRange([
            Verify.MovedFromAddedOverUncheckedMark(0, "from", "MyMover.Move(ref Guard, out Guard)", "'Mover.Move(ref Guard, out Guard)', which the member overrides or implements,"),
            Verify.MovedFromAddedOverUncheckedMark(1, "from", "lambda expression", "delegate 'MoverHandler', which it is converted to,"),
        ]);

        await test.RunAsync();
    }

    private const string VendorLibrary = """
        using System;
        using System.Collections.Generic;
        using Singulink.CodeAnalysis;

        namespace Vendor
        {
            [NonCopyable]
            public struct Guard
            {
                public int Id;
            }

            [NonCopyable]
            public struct Lease
            {
                public static void Grab(ref Guard guard) { }

                public void Attach(List<Guard> guards) { }

                public void Join(ref Lease other) { }

                public void Release() { }
            }

            public class Holder
            {
                public List<Guard> SetOnly { set { } }

                public List<Guard> InitOnly { init { } }

                public List<Guard> Guards { get; set; } = new();

                public List<Guard> this[int index] { set { } }
            }

            public static class Raw
            {
                public static unsafe void Fill(Guard** guards) { }
            }

            public sealed class Pool
            {
                public static implicit operator Pool(List<Guard> guards) => new();

                public static implicit operator List<Guard>(Pool pool) => new();

                public static Pool operator +(Pool pool, Pool other) => pool;
            }

            public sealed class Pair
            {
                public void Deconstruct(out List<Guard> guards, out int count) => (guards, count) = (new(), 0);
            }

            public sealed class Box
            {
                public event Action<List<Guard>>? Handed;
            }

            public sealed class ListsEnumerator
            {
                public bool MoveNext() => false;

                public List<Guard> Current => new();
            }

            public sealed class Lists
            {
                public ListsEnumerator GetEnumerator() => new();
            }

            public sealed class Guards : IEnumerable<Guard>
            {
                public IEnumerator<Guard> GetEnumerator() => new List<Guard>().GetEnumerator();

                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }

            public sealed class GuardSource
            {
                public IEnumerator<Guard> GetEnumerator() => new List<Guard>().GetEnumerator();
            }

            public interface IGuardEnumerator : IEnumerator<Guard> { }

            public sealed class EnumeratorSource
            {
                public IGuardEnumerator GetEnumerator() => null!;
            }

            public abstract class Mover
            {
                public abstract void Move([MovedFrom] ref Guard from, out Guard to);
            }

            public delegate void MoverHandler([MovedFrom] ref Guard from, out Guard to);

            public sealed class Awaitable
            {
                public Awaiter GetAwaiter() => new();
            }

            public sealed class Awaiter : System.Runtime.CompilerServices.INotifyCompletion
            {
                public bool IsCompleted => true;

                public void OnCompleted(Action continuation) { }

                public List<Guard> GetResult() => new();
            }
        }
        """;

    // The attributes assembly of the package carries the marker, so the marks of NonCopyable.Move and of the two checks are trusted. Its
    // value is the version of the package, which is that of the analyzers.
    [TestMethod]
    public void AttributesAssembly_CarriesTheMarkerOfABuildWithTheAnalyzer()
    {
        var assembly = typeof(NonCopyableAttribute).Assembly;
        var marker = assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>()
            .SingleOrDefault(attribute => attribute.Key == "Singulink.CodeAnalysis.Analyzed");

        Assert.IsNotNull(marker, "Singulink.CodeAnalysis.dll has no marker of a build with the analyzer.");
        Assert.AreEqual(GetPackageVersion(assembly), marker.Value);
    }

    // The targets file of the analyzers package records the package's own version in the marker: the copy in the package has it as a
    // literal, under build and under buildTransitive, and not the placeholder of the file in the repository.
    [TestMethod]
    public void AnalyzersPackage_RecordsItsVersionInTheMarker()
    {
        var analyzers = typeof(Singulink.CodeAnalysis.Analyzers.DoNotCopyValueAnalyzer).Assembly;
        string version = GetPackageVersion(analyzers);
#if DEBUG
        const string Configuration = "Debug";
#else
        const string Configuration = "Release";
#endif
        string package = Path.Combine(FindRepository(), "Source", "Singulink.CodeAnalysis.Analyzers", "bin", Configuration, $"Singulink.CodeAnalysis.Analyzers.{version}.nupkg");
        Assert.IsTrue(File.Exists(package), $"No package {package}: the analyzers project packs on build.");

        using var archive = System.IO.Compression.ZipFile.OpenRead(package);

        foreach (string folder in new[] { "build", "buildTransitive" })
        {
            var entry = archive.GetEntry($"{folder}/Singulink.CodeAnalysis.Analyzers.targets");
            Assert.IsNotNull(entry, $"The package has no {folder}/Singulink.CodeAnalysis.Analyzers.targets.");

            using var reader = new StreamReader(entry.Open());
            string targets = reader.ReadToEnd();

            StringAssert.Contains(targets, "<_Parameter1>Singulink.CodeAnalysis.Analyzed</_Parameter1>");
            StringAssert.Contains(targets, $"<_Parameter2>{version}</_Parameter2>");
            Assert.IsFalse(targets.Contains("0.0.0-unpacked", StringComparison.Ordinal), $"{folder}: the placeholder was packed.");
        }

        static string FindRepository()
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Singulink.CodeAnalysis.slnx")))
                    return directory.FullName;
            }

            throw new DirectoryNotFoundException("No repository above the test assembly.");
        }
    }

    // The version of the package that an assembly was built for, from its informational version without the source revision.
    private static string GetPackageVersion(System.Reflection.Assembly assembly)
    {
        string informational = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), inherit: false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>()
            .Single()
            .InformationalVersion;

        int plus = informational.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? informational : informational[..plus];
    }

    // The version that an assembly records in its marker: the version where the value is one, and none for the "1" that the marker had
    // before it recorded one, for any other value, and for an assembly with no marker. Nothing else reads it.
    [TestMethod]
    [DataRow("0.7.0", "0.7.0")]
    [DataRow("0.7.1-local.2", "0.7.1-local.2")]
    [DataRow("1.0.0+abc123", "1.0.0")]
    [DataRow("1", null)]
    [DataRow("0.7", null)]
    [DataRow("1.2.3.4", null)]
    [DataRow("0.7.0-", null)]
    [DataRow("a.b.c", null)]
    [DataRow("built with the analyzers", null)]
    [DataRow(null, null)]
    public async Task Marker_RecordsTheVersionOfTheAnalyzers(string? value, string? expected)
    {
        string source = value is null
            ? "namespace Recorded { public class C { } }"
            : $$"""[assembly: System.Reflection.AssemblyMetadata("Singulink.CodeAnalysis.Analyzed", "{{value}}")] namespace Recorded { public class C { } }""";

        var reference = await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, source, analyzed: false, "Recorded");
        var references = (await Verify.Test.NetReferenceAssemblies.ResolveAsync(LanguageNames.CSharp, CancellationToken.None)).Add(reference);
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("User", references: references);
        var assembly = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(reference)!;

        var helper = typeof(Singulink.CodeAnalysis.Analyzers.DoNotCopyValueAnalyzer).Assembly
            .GetType("Singulink.CodeAnalysis.Analyzers.AnalyzedAssemblies", throwOnError: true)!
            .GetMethod("GetRecordedVersion")!;

        object? recorded = helper.Invoke(null, [assembly]);
        Assert.AreEqual(expected, recorded?.ToString());
    }

    // The marker is read by its key, whatever its value, and only from System.Reflection.AssemblyMetadataAttribute: the version that it
    // records, the "1" that it had before, and any other string.
    [TestMethod]
    [DataRow("""[assembly: System.Reflection.AssemblyMetadata("Singulink.CodeAnalysis.Analyzed", "0.7.0")]""", true)]
    [DataRow("""[assembly: System.Reflection.AssemblyMetadata("Singulink.CodeAnalysis.Analyzed", "0.7.1-local.2")]""", true)]
    [DataRow("""[assembly: System.Reflection.AssemblyMetadata("Singulink.CodeAnalysis.Analyzed", "1")]""", true)]
    [DataRow("""[assembly: System.Reflection.AssemblyMetadata("Singulink.CodeAnalysis.Analyzed", "any string at all")]""", true)]
    [DataRow("""[assembly: System.Reflection.AssemblyMetadata("Singulink.CodeAnalysis.Analyzed", "2")]""", true)]
    [DataRow("""[assembly: System.Reflection.AssemblyMetadata("Singulink.CodeAnalysis.Analysed", "1")]""", false)]
    [DataRow("""[assembly: Other.AssemblyMetadata("Singulink.CodeAnalysis.Analyzed", "1")]""", false)]
    public async Task Marker_IsReadByItsKey(string marker, bool analyzed)
    {
        var test = new Verify.Test {
            TestCode = """
                using ThirdParty;

                class C
                {
                    private Lease _lease;

                    void M() => {|#0:Leases.Inspect(ref _lease)|};
                }
                """,
        };

        // The marker goes after the usings of the library; an attribute of the name in another namespace is declared at its end.
        string source = Library.Replace("namespace ThirdParty", marker + "\n\nnamespace ThirdParty", StringComparison.Ordinal) +
            "\nnamespace Other { class AssemblyMetadataAttribute(string key, string value) : System.Attribute { public string Key => key + value; } }";

        test.TestState.AdditionalReferences.Add(await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, source, analyzed: false));

        if (!analyzed)
            test.ExpectedDiagnostics.Add(Verify.UncheckedMember(0, "Leases.Inspect(ref Lease)", "lease", "ThirdParty.Lease", "M:ThirdParty.Leases.Inspect(ThirdParty.Lease@)"));

        await test.RunAsync();
    }

    // A temporary copy that is passed to an 'in' parameter of unchecked code is judged as the stored value passed by reference would
    // be: the call gets SCA1024 until a 'borrows' entry vouches for the member, and that answers for the copy too. A value that carries
    // a non-copyable type and comes out of the call keeps the copy reported, as for checked code, and so does one that comes out
    // through an 'out' argument of such a member, which no checked body stands behind. A member of the non-copyable type
    // itself is trusted with the value without an entry, but nothing says that it only reads it, so the copy stays reported there.
    [TestMethod]
    public async Task TemporaryCopyForAnInParameter_IsAnsweredForByTheReportOfTheCallOrByBorrows()
    {
        var test = new Verify.Test {
            TestCode = """
                using System.Collections.Generic;
                using Vendor;

                class C
                {
                    private Ticket _a;
                    private Ticket _b;
                    private readonly List<Ticket> _tickets = new();

                    int M(bool flag, int i)
                    {
                        int id = {|#0:Tickets.Look(flag ? _a : _b)|};
                        id += {|#1:Tickets.Look(_tickets[i])|};
                        id += {|#2:Tickets.Look(in _a)|};

                        id += Tickets.Peek(flag ? _a : _b) + Tickets.Peek(_tickets[i]) + Tickets.Peek(in _a);
                        var made = Tickets.Make({|#3:_tickets[i]|});
                        var also = Tickets.Make({|#8:flag ? {|#9:_a|} : {|#10:_b|}|});
                        id += Tickets.Split({|#11:flag ? {|#12:_a|} : {|#13:_b|}|}, out var part) + Tickets.Split({|#14:_tickets[i]|}, out var other);

                        id += Ticket.Compare({|#4:flag ? {|#5:_a|} : {|#6:_b|}|});
                        id += Ticket.Compare({|#7:_tickets[i]|});
                        return id + Ticket.Compare(in _a);
                    }
                }
                """,
        };

        test.TestState.AdditionalReferences.Add(await Verify.CompileLibraryAsync(Verify.Test.NetReferenceAssemblies, """
            using Singulink.CodeAnalysis;

            namespace Vendor
            {
                [NonCopyable]
                public struct Ticket
                {
                    public int Id;

                    public static int Compare(in Ticket ticket) => ticket.Id;
                }

                public static class Tickets
                {
                    public static int Look(in Ticket ticket) => ticket.Id;

                    public static int Peek(in Ticket ticket) => ticket.Id;

                    public static Ticket Make(in Ticket ticket) => default;

                    public static int Split(in Ticket ticket, out Ticket part)
                    {
                        part = default;
                        return 0;
                    }
                }
            }
            """, analyzed: false, "Vendor"));

        test.TestState.AdditionalFiles.Add((Verify.ListFileName, """
            M:Vendor.Tickets.Peek(Vendor.Ticket@);borrows
            M:Vendor.Tickets.Make(Vendor.Ticket@);borrows
            M:Vendor.Tickets.Split(Vendor.Ticket@,Vendor.Ticket@);borrows
            """));

        test.ExpectedDiagnostics.AddRange([
            Verify.UncheckedMember(0, "Tickets.Look(in Ticket)", "ticket", "Vendor.Ticket", "M:Vendor.Tickets.Look(Vendor.Ticket@)"),
            Verify.UncheckedMember(1, "Tickets.Look(in Ticket)", "ticket", "Vendor.Ticket", "M:Vendor.Tickets.Look(Vendor.Ticket@)"),
            Verify.UncheckedMember(2, "Tickets.Look(in Ticket)", "ticket", "Vendor.Ticket", "M:Vendor.Tickets.Look(Vendor.Ticket@)"),
            Verify.ReadFromStoredContainer(3, "'List<T>.this[int]'", "Vendor.Ticket"),
            Verify.CopyOfStoredValue(8, "'Tickets.Make(in Ticket)' receives", "Vendor.Ticket"),
            Verify.UnsupportedUse(9, "Vendor.Ticket", "FieldReference"),
            Verify.UnsupportedUse(10, "Vendor.Ticket", "FieldReference"),
            Verify.CopyOfStoredValue(11, "'Tickets.Split(in Ticket, out Ticket)' receives", "Vendor.Ticket"),
            Verify.UnsupportedUse(12, "Vendor.Ticket", "FieldReference"),
            Verify.UnsupportedUse(13, "Vendor.Ticket", "FieldReference"),
            Verify.ReadFromStoredContainer(14, "'List<T>.this[int]'", "Vendor.Ticket"),
            Verify.CopyOfStoredValue(4, "'Ticket.Compare(in Ticket)' receives", "Vendor.Ticket"),
            Verify.UnsupportedUse(5, "Vendor.Ticket", "FieldReference"),
            Verify.UnsupportedUse(6, "Vendor.Ticket", "FieldReference"),
            Verify.ReadFromStoredContainer(7, "'List<T>.this[int]'", "Vendor.Ticket"),
        ]);

        await test.RunAsync();
    }
}
