using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Singulink.CodeAnalysis.Analyzers;

/// <content>
/// The paths from the places where a function hands a local out, a 'return' of it and a 'yield return' of it, to the references to
/// the local that run after them while the local still holds what was handed out.
/// </content>
public sealed partial class DoNotCopyValueAnalyzer
{
    private sealed partial class MemberFlow
    {
        // For each local, the references to it that run after a hand-off of it, each with a hand-off that reaches it, and every
        // reference that the graph has. Null where the graph does not decide.
        private readonly Dictionary<ISymbol, HandOffReach?> _handOffReaches = new(SymbolEqualityComparer.Default);

        /// <summary>
        /// Gets a hand-off of a local after which a reference to the local runs while the local still holds what the hand-off handed
        /// out, or null if there is none. A hand-off takes place where the reference that it hands out is evaluated, so a path runs
        /// from there through what the 'return' or the 'yield return' evaluates after it. From a 'return' the path goes on through the
        /// 'finally' clauses that the 'return' passes through, from the innermost outwards, to the caller. From a 'yield return' it
        /// goes on to whatever runs next, loops and the clauses that an exception reaches included, and through the 'finally' clauses
        /// around it, which run where the consumer stops. A path ends where the local is assigned as a whole.
        /// </summary>
        /// <remarks>
        /// An exception goes to the clauses of the 'try' statements around it, the innermost first: see <see cref="AddExceptionTargets"/>.
        /// Every operation that runs on a path can throw, except an assignment of a constant to the local, and on the path of a 'yield
        /// return' an exception that a 'finally' throws leaves it for the clauses further out. On the path of a 'return' such an
        /// exception abandons the 'return'. Nothing is handed out before the 'return' or the 'yield return' completes, so an exception
        /// on the way to it is not followed.
        /// </remarks>
        /// <param name="reference">The reference, as the walker has it.</param>
        /// <param name="local">The local.</param>
        /// <param name="yields">The 'yield return' operations that hand the local out, as the walker has them.</param>
        /// <param name="returns">The 'return' operations that hand the local out, as the walker has them.</param>
        /// <param name="handedOut">The references to the local that those operations hand out, as the walker has them.</param>
        /// <param name="isDecided">False where the graph does not decide: the function of the local has no graph, or the reference or
        /// one of the hand-offs has no place in it.</param>
        public IOperation? FindHandOffBefore(
            IOperation reference,
            ILocalSymbol local,
            List<IOperation>? yields,
            List<IReturnOperation>? returns,
            List<IOperation>? handedOut,
            out bool isDecided)
        {
            if (!_handOffReaches.TryGetValue(local, out var reach))
            {
                reach = GetGraph(reference, local.ContainingSymbol) is { } graph ? FindHandOffReach(graph, local, yields, returns, handedOut) : null;
                _handOffReaches[local] = reach;
            }

            var key = GetKey(reference);
            isDecided = reach is not null && reach.References.Contains(key);

            return isDecided && reach!.Reached.TryGetValue(key, out var handOff) ? handOff : null;
        }

        /// <summary>
        /// Gets a value indicating whether a function can leave a local in a [MovedFrom] parameter again after it has left it there,
        /// before the local is assigned anew: a path from one such assignment reaches a reference to the local that one of them
        /// hands over, the same one around a loop of any kind or another one. A path runs on from the reference that is handed over,
        /// or from the assignment of the local whose value is handed over, as from a 'yield return' that the consumer goes on from.
        /// </summary>
        /// <param name="reference">A reference to the local, as the walker has it.</param>
        /// <param name="local">The local.</param>
        /// <param name="givings">The assignments that leave the local in a [MovedFrom] parameter, as the walker has them.</param>
        /// <param name="given">The references to the local, or the assignments of it, whose value those assignments hand over.</param>
        /// <param name="isDecided">False where the graph does not decide.</param>
        public bool IsGivenAgain(IOperation reference, ILocalSymbol local, List<IOperation> givings, List<IOperation> given, out bool isDecided)
        {
            isDecided = false;

            if (GetGraph(reference, local.ContainingSymbol) is not { } graph)
                return false;

            var references = new HashSet<(TextSpan Span, int Kind)>();
            var events = FindEvents(graph, local, references);
            var reached = new Dictionary<(TextSpan Span, int Kind), IOperation>();
            var chains = new Chains();
            var starts = new List<PathState>();

            foreach (var giving in givings)
            {
                starts.Clear();

                if (!AddStartsAtHandedOut(graph, local, giving, given, starts, isPending: false))
                    return false;

                Walk(graph, starts, events, giving, null, reached, chains);
            }

            foreach (var value in given)
            {
                if (value is not ILocalReferenceOperation)
                    continue;

                var key = GetKey(value);

                if (!references.Contains(key))
                    return false;

                if (reached.ContainsKey(key))
                {
                    isDecided = true;
                    return true;
                }
            }

            isDecided = true;
            return false;
        }

        private static HandOffReach? FindHandOffReach(
            FunctionGraph graph, ILocalSymbol local, List<IOperation>? yields, List<IReturnOperation>? returns, List<IOperation>? handedOut)
        {
            var reach = new HandOffReach();
            var events = FindEvents(graph, local, reach.References);
            var chains = new Chains();
            var starts = new List<PathState>();

            foreach (var yield in yields ?? [])
            {
                if (FindYield(graph, yield) is not { } at)
                    return null;

                starts.Clear();

                // Without a place for every value that is handed out, the paths start at the 'yield return' as well.
                if (!AddStartsAtHandedOut(graph, local, yield, handedOut, starts))
                    starts.Add(new(at.Block, at.Index, null, IsPending: true));

                Walk(graph, starts, events, yield, at, reach.Reached, chains);
            }

            foreach (var returned in returns ?? [])
            {
                starts.Clear();

                // Without a place for every value that is handed out, the paths start at the ends of the blocks that return as well.
                if (!AddStartsAtHandedOut(graph, local, returned, handedOut, starts))
                {
                    foreach (var block in graph.Graph.Blocks)
                    {
                        if (block.BranchValue is { } value &&
                            block.FallThroughSuccessor is { Semantics: ControlFlowBranchSemantics.Return } &&
                            returned.Syntax.Span.Contains(value.Syntax.Span))
                        {
                            starts.Add(new(block.Ordinal, graph.GetOperations(block.Ordinal).Length, null, IsPending: true));
                        }
                    }

                    if (starts.Count is 0)
                        return null;
                }

                // An exception that a 'finally' throws on the path of a 'return' abandons the 'return': the caller never gets the container.
                Walk(graph, starts, events, returned, null, reach.Reached, chains, leavesFinally: false);
            }

            return reach;
        }

        // Adds a start of a path at each value that a hand-off hands out, after it: a path that waits for the hand-off to complete,
        // unless it is said not to. A value is a reference to the local, or an assignment of the local whose value is used, which
        // hands out the container that the local holds after the assignment. False if the graph has a place for no value or misses one.
        private static bool AddStartsAtHandedOut(
            FunctionGraph graph, ILocalSymbol local, IOperation handOff, List<IOperation>? handedOut, List<PathState> starts, bool isPending = true)
        {
            bool isAnyFound = false;
            bool isEveryFound = true;

            foreach (var value in handedOut ?? [])
            {
                if (!handOff.Syntax.Span.Contains(value.Syntax.Span))
                    continue;

                var key = GetKey(value);
                bool isFound = false;

                foreach (var inGraph in graph.GetReferences(local))
                {
                    if (inGraph is not ILocalReferenceOperation)
                        continue;

                    var at = value is ILocalReferenceOperation ? inGraph : FindAssignment(graph, inGraph);

                    if (at is not null && GetKey(at) == key && graph.TryGetPosition(at, out var position))
                    {
                        starts.Add(FindBlockWhereNotNull(graph, at, position.Block) is int notNull
                            ? new(notNull, 0, null, isPending)
                            : new(position.Block, position.Index + 1, null, isPending));

                        isFound = true;
                    }
                }

                isAnyFound |= isFound;
                isEveryFound &= isFound;
            }

            return isAnyFound && isEveryFound;
        }

        // The block that runs where a handed-out reference is not null, where the code tests the reference for null right after it
        // evaluates it, as 'list ?? other' does. Where it is null the local holds no container and nothing is handed out, so no path
        // starts there: the right operand of '??' is not after the hand-off.
        private static int? FindBlockWhereNotNull(FunctionGraph graph, IOperation reference, int block)
        {
            var basicBlock = graph.Graph.Blocks[block];

            if (reference.Parent is not IFlowCaptureOperation capture ||
                basicBlock.ConditionKind is ControlFlowConditionKind.None ||
                basicBlock.BranchValue is not IIsNullOperation { Operand: IFlowCaptureReferenceOperation tested } ||
                !tested.Id.Equals(capture.Id))
            {
                return null;
            }

            var whereNotNull = basicBlock.ConditionKind is ControlFlowConditionKind.WhenTrue ? basicBlock.FallThroughSuccessor : basicBlock.ConditionalSuccessor;

            return whereNotNull is { Semantics: ControlFlowBranchSemantics.Regular, FinallyRegions.IsEmpty: true, Destination: { } destination }
                ? destination.Ordinal
                : null;
        }

        // Follows the paths from the places where a hand-off goes on, and notes each reference that they reach. A path that waits for
        // the hand-off to complete runs on to the 'yield return' at the given place, or to the branch that returns.
        private static void Walk(
            FunctionGraph graph,
            List<PathState> starts,
            List<LocalEvent>?[] events,
            IOperation handOff,
            FlowPosition? yieldAt,
            Dictionary<(TextSpan Span, int Kind), IOperation> reached,
            Chains chains,
            bool leavesFinally = true)
        {
            var pending = new Stack<PathState>(starts);
            var visited = new HashSet<PathState>();
            ControlFlowRegion[]? around = null;

            while (pending.Count > 0)
            {
                var state = pending.Pop();

                if (!visited.Add(state))
                    continue;

                var (block, from, frames, isPending) = state;
                int to = isPending && yieldAt is { } yielding && yielding.Block == block && from <= yielding.Index ? yielding.Index : int.MaxValue;
                bool isAssigned = false;

                if (events[block] is { } inBlock)
                {
                    foreach (var happening in inBlock)
                    {
                        if (happening.Index < from)
                            continue;

                        if (happening.Index >= to)
                            break;

                        if (happening.Reference is not { } reference)
                        {
                            isAssigned = true;
                            break;
                        }

                        var key = GetKey(reference);

                        if (!reached.ContainsKey(key))
                            reached[key] = handOff;
                    }
                }

                // An exception can leave the block at any operation that runs, before what the block assigns as well, in a 'finally'
                // too. A filter that runs in the first pass of an exception passes nothing on.
                if (!isPending && frames is not { Kind: FrameKind.Filter } && CanThrowBeforeAssigned(graph, block, from, events[block]))
                    AddExceptionTargets(graph, graph.Graph.Blocks[block].EnclosingRegion, frames, pending, chains, leavesFinally);

                if (isAssigned)
                    continue;

                // The 'yield return' hands the local out. The iterator goes on after it, or the consumer stops there, which runs the
                // 'finally' clauses around it and ends the iterator.
                if (to != int.MaxValue)
                {
                    pending.Push(new(block, to + 1, frames, IsPending: false));
                    around ??= FindFinallyClausesAround(graph, block);

                    if (around.Length > 0)
                        pending.Push(new(around[0].FirstBlockOrdinal, 0, new(FrameKind.Branch, around, 0, null, frames), IsPending: false));

                    continue;
                }

                var basicBlock = graph.Graph.Blocks[block];

                // The end of a 'finally' goes on where the branch that ran it goes, or where an exception that ran it goes next. A filter
                // passes an exception on as an exception in it does: see AddExceptionTargets.
                if (basicBlock.FallThroughSuccessor is { Destination: null, Semantics: ControlFlowBranchSemantics.StructuredExceptionHandling })
                {
                    var ending = FindClauseThatEnds(basicBlock);

                    if (frames is { } top && ReferenceEquals(ending, top.Region))
                    {
                        if (top.Kind is FrameKind.Exception)
                            AddExceptionTargets(graph, FunctionGraph.GetRegionAround(top.Region), top.Outer, pending, chains, leavesFinally);
                        else if (top.Kind is FrameKind.Branch && top.Index + 1 < top.Chain.Length)
                            pending.Push(new(top.Chain[top.Index + 1].FirstBlockOrdinal, 0, top with { Index = top.Index + 1 }, IsPending: false));
                        else if (top.Kind is FrameKind.Branch && top.Destination is int destination)
                            pending.Push(new(destination, 0, top.Outer, IsPending: false));
                    }
                    else if (ending is { Kind: ControlFlowRegionKind.Filter })
                    {
                        // A filter that the exception reaches runs its handler where it gives true. Where it gives false, the exception
                        // goes on as from any operation of the filter.
                        if (basicBlock.ConditionalSuccessor is { Destination: { } handler })
                            pending.Push(new(handler.Ordinal, 0, frames, IsPending: false));
                    }
                    else if (ending is { Kind: ControlFlowRegionKind.Finally } && !IsInClause(frames, ending))
                    {
                        // A path that starts in a 'finally', as one from what the 'finally' leaves in a [MovedFrom] parameter does, goes
                        // on wherever the 'finally' can go.
                        AddWhereFinallyGoes(graph, ending, frames, pending, chains, leavesFinally);
                    }

                    continue;
                }

                // A condition that is a constant takes one branch only, as the end of 'do { ... } while (false);' does.
                if (basicBlock.ConditionKind is not ControlFlowConditionKind.None && basicBlock.BranchValue?.ConstantValue is { HasValue: true, Value: bool constant })
                {
                    bool isConditionalTaken = constant == (basicBlock.ConditionKind is ControlFlowConditionKind.WhenTrue);
                    Follow(isConditionalTaken ? basicBlock.ConditionalSuccessor : basicBlock.FallThroughSuccessor);
                }
                else
                {
                    Follow(basicBlock.FallThroughSuccessor);
                    Follow(basicBlock.ConditionalSuccessor);
                }

                void Follow(ControlFlowBranch? branch)
                {
                    if (branch is not { Semantics: ControlFlowBranchSemantics.Regular or ControlFlowBranchSemantics.Return })
                        return;

                    // A filter that runs in the first pass of an exception goes nowhere from its end: its handler runs after the
                    // 'finally' clauses that the exception passes on its way there.
                    if (frames is { Kind: FrameKind.Filter } filter && (branch.Destination is not { } inFilter || !Contains(filter.Region, inFilter.Ordinal)))
                        return;

                    // The 'return' completes where it branches.
                    bool isStillPending = isPending && branch.Semantics is not ControlFlowBranchSemantics.Return;

                    if (!branch.FinallyRegions.IsEmpty)
                    {
                        var chain = chains.Of(branch);
                        pending.Push(new(chain[0].FirstBlockOrdinal, 0, new(FrameKind.Branch, chain, 0, branch.Destination?.Ordinal, frames), isStillPending));
                    }
                    else if (branch.Destination is { } destination)
                    {
                        pending.Push(new(destination.Ordinal, 0, frames, isStillPending));
                    }
                }
            }
        }

        /// <summary>
        /// Adds the places that an exception goes to from a region: the clauses of the innermost 'try' statement around it. A 'catch'
        /// or a filter can let the exception go on to the statements further out, and a 'finally' that the exception runs goes on from
        /// its end.
        /// </summary>
        /// <remarks>
        /// A filter runs in a first pass, before the 'finally' clauses between the exception and the filter: it is reached at once, and
        /// its handler only after those clauses. A 'catch' with no filter that takes every exception ends the search. An exception that
        /// the code of a 'finally' throws leaves it for the clauses further out, which the path reaches without the rest of the
        /// 'finally' and without where the 'finally' was going. A 'finally' that the compiler adds, for a 'using', a 'lock' or a
        /// 'foreach', runs no code that the method writes, and an exception from it is not followed.
        /// </remarks>
        /// <param name="graph">The graph.</param>
        /// <param name="region">The region that the exception comes from.</param>
        /// <param name="frames">The clauses that the path is in, the innermost first.</param>
        /// <param name="pending">The places that paths go on from.</param>
        /// <param name="chains">The chains of clauses that paths run.</param>
        /// <param name="leavesFinally">False where an exception that leaves a 'finally' ends the path, as on the path of a 'return',
        /// which the exception abandons.</param>
        private static void AddExceptionTargets(
            FunctionGraph graph, ControlFlowRegion? region, ClauseFrame? frames, Stack<PathState> pending, Chains chains, bool leavesFinally)
        {
            bool isPastFinally = false;
            bool isCaught = false;

            for (var current = region; current is not null; current = FunctionGraph.GetRegionAround(current))
            {
                if (current.Kind is ControlFlowRegionKind.Finally)
                {
                    if (!leavesFinally || IsWrittenByCompiler(graph, current))
                        return;

                    frames = Leave(frames, current);
                    continue;
                }

                // A filter that gives false or that throws lets the exception go on to the clauses that follow its own.
                if (current.Kind is ControlFlowRegionKind.Filter &&
                    FunctionGraph.GetRegionAround(current) is { Kind: ControlFlowRegionKind.FilterAndHandler } ownClause &&
                    FunctionGraph.GetRegionAround(ownClause) is { } filtered)
                {
                    bool follows = false;

                    foreach (var clause in filtered.NestedRegions)
                    {
                        if (follows)
                            AddClause(clause);

                        follows |= ReferenceEquals(clause, ownClause);
                    }

                    if (isCaught)
                        return;

                    continue;
                }

                if (current.Kind is not ControlFlowRegionKind.Try || FunctionGraph.GetRegionAround(current) is not { } statement)
                    continue;

                foreach (var clause in statement.NestedRegions)
                    AddClause(clause);

                if (isCaught)
                    return;
            }

            void AddClause(ControlFlowRegion clause)
            {
                if (isCaught)
                    return;

                switch (clause.Kind)
                {
                    case ControlFlowRegionKind.Catch:
                        if (!isPastFinally)
                            pending.Push(new(clause.FirstBlockOrdinal, 0, frames, IsPending: false));

                        isCaught = TakesEveryException(clause);
                        break;

                    case ControlFlowRegionKind.FilterAndHandler:
                        var filter = clause.NestedRegions.FirstOrDefault(static nested => nested.Kind is ControlFlowRegionKind.Filter) ?? clause;
                        var frame = isPastFinally ? new ClauseFrame(FrameKind.Filter, chains.Of(filter), 0, null, frames) : frames;
                        pending.Push(new(clause.FirstBlockOrdinal, 0, frame, IsPending: false));
                        break;

                    case ControlFlowRegionKind.Finally when !isPastFinally:
                        pending.Push(new(clause.FirstBlockOrdinal, 0, new(FrameKind.Exception, chains.Of(clause), 0, null, frames), IsPending: false));
                        isPastFinally = true;
                        break;
                }
            }
        }

        private static bool Contains(ControlFlowRegion region, int block) => block >= region.FirstBlockOrdinal && block <= region.LastBlockOrdinal;

        // Whether a path is in a clause, as one of the clauses that it runs on its way somewhere.
        private static bool IsInClause(ClauseFrame? frames, ControlFlowRegion clause)
        {
            for (var frame = frames; frame is not null; frame = frame.Outer)
            {
                if (ReferenceEquals(frame.Region, clause))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Adds the places that the end of a 'finally' goes on to where the path does not say why the 'finally' runs: where each branch
        /// that runs it goes, through the clauses that the branch runs after it, and where an exception that runs it goes next.
        /// </summary>
        private static void AddWhereFinallyGoes(
            FunctionGraph graph, ControlFlowRegion clause, ClauseFrame? frames, Stack<PathState> pending, Chains chains, bool leavesFinally)
        {
            foreach (var block in graph.Graph.Blocks)
            {
                Add(block.FallThroughSuccessor);
                Add(block.ConditionalSuccessor);
            }

            AddExceptionTargets(graph, FunctionGraph.GetRegionAround(clause), frames, pending, chains, leavesFinally);

            void Add(ControlFlowBranch? branch)
            {
                if (branch is null || branch.FinallyRegions.IsEmpty)
                    return;

                var chain = chains.Of(branch);
                int index = Array.IndexOf(chain, clause);

                if (index < 0)
                    return;

                if (index + 1 < chain.Length)
                    pending.Push(new(chain[index + 1].FirstBlockOrdinal, 0, new(FrameKind.Branch, chain, index + 1, branch.Destination?.Ordinal, frames), IsPending: false));
                else if (branch.Destination is { } destination)
                    pending.Push(new(destination.Ordinal, 0, frames, IsPending: false));
            }
        }

        // Whether a 'catch' takes every exception: 'catch { }' and 'catch (Exception)'. The compiler wraps what is no exception.
        private static bool TakesEveryException(ControlFlowRegion clause) =>
            clause.ExceptionType is { SpecialType: SpecialType.System_Object } or
                { Name: "Exception", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };

        // The clauses that a path is in after an exception has left a 'finally': those around it. An exception that leaves a
        // 'finally' leaves every clause inside it as well.
        private static ClauseFrame? Leave(ClauseFrame? frames, ControlFlowRegion clause)
        {
            for (var frame = frames; frame is not null; frame = frame.Outer)
            {
                if (ReferenceEquals(frame.Region, clause))
                    return frame.Outer;
            }

            return frames;
        }

        // Whether the compiler wrote every operation of a clause, as it does for the 'finally' of a 'using', a 'lock' or a 'foreach'.
        private static bool IsWrittenByCompiler(FunctionGraph graph, ControlFlowRegion clause)
        {
            for (int block = clause.FirstBlockOrdinal; block <= clause.LastBlockOrdinal; block++)
            {
                foreach (var operation in graph.GetOperations(block))
                {
                    if (!operation.IsImplicit)
                        return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Gets a value indicating whether an exception can leave a block that a path runs from an index in its order of evaluation,
        /// before the path ends at an assignment of the local. Every operation that runs can throw, except for an assignment of a
        /// constant to the local, such as 'list = null;', which is a fact and not a guess. A block that runs nothing and does not throw
        /// cannot either.
        /// </summary>
        private static bool CanThrowBeforeAssigned(FunctionGraph graph, int block, int from, List<LocalEvent>? inBlock)
        {
            var operations = graph.GetOperations(block);

            if (from >= operations.Length)
                return graph.Throws(block);

            // The first assignment of the local on the path. The reference that is its target is part of it.
            LocalEvent? first = null;

            foreach (var happening in inBlock ?? [])
            {
                if (happening.Index >= from && happening.Reference is null)
                {
                    first = happening;
                    break;
                }
            }

            // Only the operations of the assignment run before it, and its value is a constant.
            return first is not { Index: var at } ||
                operations[at] is not ISimpleAssignmentOperation { IsRef: false, Target: ILocalReferenceOperation, Value.ConstantValue.HasValue: true } assignment ||
                at - from + 1 != CountInOrder(assignment);
        }

        // The operations that the order of evaluation of a block has for an operation: the operation and everything in it.
        private static int CountInOrder(IOperation operation)
        {
            int count = 1;

            foreach (var child in operation.ChildOperations)
                count += child is IFlowAnonymousFunctionOperation ? 1 : CountInOrder(child);

            return count;
        }

        // Gets the clause whose end a block is: the innermost 'finally', filter or 'catch' around it.
        private static ControlFlowRegion? FindClauseThatEnds(BasicBlock block)
        {
            for (var region = block.EnclosingRegion; region is not null; region = FunctionGraph.GetRegionAround(region))
            {
                if (region.Kind is ControlFlowRegionKind.Finally or ControlFlowRegionKind.Filter or ControlFlowRegionKind.Catch)
                    return region;
            }

            return null;
        }

        // The 'finally' clauses of the 'try' statements whose 'try' block a block is in, the innermost first.
        private static ControlFlowRegion[] FindFinallyClausesAround(FunctionGraph graph, int block)
        {
            var found = new List<ControlFlowRegion>();

            for (var region = graph.Graph.Blocks[block].EnclosingRegion; region is not null; region = FunctionGraph.GetRegionAround(region))
            {
                if (region.Kind is ControlFlowRegionKind.Try && FunctionGraph.GetRegionAround(region) is { Kind: ControlFlowRegionKind.TryAndFinally } statement)
                {
                    foreach (var clause in statement.NestedRegions)
                    {
                        if (clause.Kind is ControlFlowRegionKind.Finally)
                            found.Add(clause);
                    }
                }
            }

            return [.. found];
        }

        private static FlowPosition? FindYield(FunctionGraph graph, IOperation yield)
        {
            var key = GetKey(yield);

            for (int block = 0; block < graph.BlockCount; block++)
            {
                var operations = graph.GetOperations(block);

                for (int index = 0; index < operations.Length; index++)
                {
                    if (operations[index] is IReturnOperation { Kind: OperationKind.YieldReturn } inGraph && GetKey(inGraph) == key)
                        return new(block, index);
                }
            }

            return null;
        }

        // What happens to a local, block by block in the order of evaluation: a reference to it, and an assignment of it as a whole.
        private static List<LocalEvent>?[] FindEvents(FunctionGraph graph, ILocalSymbol local, HashSet<(TextSpan Span, int Kind)> references)
        {
            var events = new List<LocalEvent>?[graph.BlockCount];

            foreach (var operation in graph.GetReferences(local))
            {
                // A pattern assigns the variable that it declares.
                if (operation is not ILocalReferenceOperation)
                {
                    Add(operation, null);
                    continue;
                }

                references.Add(GetKey(operation));
                Add(operation, operation);

                if (FindAssignment(graph, operation) is { } assignment)
                    Add(assignment, null);
            }

            foreach (var inBlock in events)
                inBlock?.Sort(static (x, y) => x.Index.CompareTo(y.Index));

            return events;

            void Add(IOperation at, IOperation? reference)
            {
                if (graph.TryGetPosition(at, out var position))
                    (events[position.Block] ??= []).Add(new(position.Index, reference));
            }
        }

        /// <summary>
        /// Gets the operation that assigns a local as a whole through a reference to it: a plain assignment, a deconstruction, an
        /// 'out' argument, and a [MovedFrom] argument, which leaves only what the caller can own. Null for any other reference.
        /// </summary>
        private static IOperation? FindAssignment(FunctionGraph graph, IOperation reference)
        {
            // A target that the graph captures before the value runs is assigned where the capture is.
            if (reference.Parent is IFlowCaptureOperation capture)
            {
                if (!graph.IsCapturedOnce(capture.Id))
                    return null;

                foreach (var captured in graph.GetCaptureReferences(capture.Id))
                {
                    if (FindAssignmentAsTarget(captured) is { } assignment)
                        return assignment;
                }

                return null;
            }

            return FindAssignmentAsTarget(reference);

            static IOperation? FindAssignmentAsTarget(IOperation target)
            {
                switch (target.Parent)
                {
                    case ISimpleAssignmentOperation { IsRef: false } assignment when ReferenceEquals(assignment.Target, target):
                        return assignment;

                    case IArgumentOperation { Parameter: { } parameter } argument
                        when parameter.RefKind is RefKind.Out || (parameter.RefKind is RefKind.Ref && NonCopyableTypes.IsMovedFrom(parameter.OriginalDefinition)):
                        return argument.Parent;

                    case IDeclarationExpressionOperation or ITupleOperation:
                        while (target.Parent is ITupleOperation or IDeclarationExpressionOperation)
                            target = target.Parent;

                        return target.Parent switch {
                            IDeconstructionAssignmentOperation deconstruction when ReferenceEquals(deconstruction.Target, target) => deconstruction,
                            IArgumentOperation { Parameter.RefKind: RefKind.Out } argument => argument.Parent,
                            _ => null,
                        };

                    default:
                        return null;
                }
            }
        }

        /// <summary>
        /// The references to a local that run after a hand-off of it, and every reference to it that the graph has.
        /// </summary>
        private sealed class HandOffReach
        {
            public Dictionary<(TextSpan Span, int Kind), IOperation> Reached { get; } = [];

            public HashSet<(TextSpan Span, int Kind)> References { get; } = [];
        }

        /// <summary>
        /// A reference to a local at an index in the order of evaluation of a block, or an assignment of the local as a whole there if
        /// the reference is null.
        /// </summary>
        private readonly record struct LocalEvent(int Index, IOperation? Reference);

        /// <summary>
        /// A place on a path: a block, the index in its order of evaluation from which the path runs through it, the clauses that the
        /// path is in, the innermost first, and whether the path waits for the hand-off to complete.
        /// </summary>
        private readonly record struct PathState(int Block, int From, ClauseFrame? Frames, bool IsPending);

        /// <summary>
        /// Why a path runs a clause.
        /// </summary>
        private enum FrameKind
        {
            /// <summary>
            /// A 'finally' that a branch passes through, one of a chain of them.
            /// </summary>
            Branch,

            /// <summary>
            /// A 'finally' that an exception passes through, after which the exception goes on.
            /// </summary>
            Exception,

            /// <summary>
            /// A filter that the first pass of an exception runs, from which the path goes nowhere.
            /// </summary>
            Filter,
        }

        /// <summary>
        /// A clause that a path runs on its way somewhere: one of a chain of clauses, and for a chain that a branch passes through,
        /// where the branch goes after the last of them, the exit if null.
        /// </summary>
        private sealed record ClauseFrame(FrameKind Kind, ControlFlowRegion[] Chain, int Index, int? Destination, ClauseFrame? Outer)
        {
            public ControlFlowRegion Region => Chain[Index];
        }

        /// <summary>
        /// The chains of clauses that paths run, one array for each branch and for each clause, so that two paths through them compare
        /// as equal.
        /// </summary>
        private sealed class Chains
        {
            private readonly Dictionary<ControlFlowBranch, ControlFlowRegion[]> _ofBranches = [];
            private readonly Dictionary<ControlFlowRegion, ControlFlowRegion[]> _ofClauses = [];

            // The 'finally' clauses that a branch runs.
            public ControlFlowRegion[] Of(ControlFlowBranch branch)
            {
                if (!_ofBranches.TryGetValue(branch, out var chain))
                    _ofBranches[branch] = chain = [.. branch.FinallyRegions];

                return chain;
            }

            // A chain of one clause.
            public ControlFlowRegion[] Of(ControlFlowRegion clause)
            {
                if (!_ofClauses.TryGetValue(clause, out var chain))
                    _ofClauses[clause] = chain = [clause];

                return chain;
            }
        }
    }
}
