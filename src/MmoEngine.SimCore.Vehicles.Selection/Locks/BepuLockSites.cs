using System.Collections.Frozen;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace MmoEngine.SimCore.Vehicles.Selection.Locks;

/// <summary>
/// One call site to an acquiring or blocking member of MMO1006's blocking list (US1 scenario 12, FR-034; research
/// R16): <see cref="Member"/> is the called member as <c>&lt;declaring type's full name&gt;.&lt;member name&gt;</c>
/// (<c>System.Threading.Monitor.Enter</c>; a property by its name, <c>System.Threading.Tasks.Task`1.Result</c>), and
/// <see cref="Method"/> the calling method as <c>&lt;namespace&gt;.&lt;type&gt;.&lt;method name&gt;</c>, nested types
/// joined with <c>+</c> (<c>BepuPhysics.IslandAwakener.AwakenSets</c>). Both are the names
/// <c>simcore vehicles lockcount</c> prints in its site lines, <c>&lt;member&gt; in &lt;method&gt;: &lt;count&gt;</c>.
/// </summary>
public sealed record LockSite(string Member, string Method);

/// <summary>
/// The static scan of the managed lock test (specs/016-vehicle-physics-selection/research.md R16; tasks.md T060,
/// T077): every call site in an assembly to a member on MMO1006's blocking list that acquires a lock or blocks. MMO1006
/// covers the core, the adapters and the fixture engine at build time; for Bepu's own assemblies, "the methods the
/// step reaches" are the methods the step executes, so <see cref="LockSiteInstrumenter"/> counts these sites while the
/// step runs, and the list itself is evidence.
/// </summary>
/// <remarks>
/// <para>
/// The blocking list is the analyzer's (<c>src/MmoEngine.SimCore.Analyzers/Tables.cs</c>, <c>BlockingTypes</c> and
/// <c>BlockingMembers</c>; contracts/analyzer-rules.md#locks-and-blocking-mmo1006), copied here because this library
/// runs on the server and the analyzer is a compiler plug-in; <c>LockSitesTests</c> keeps the copies equal. A call is a
/// site when its member is one of <c>BlockingMembers</c> (thread sleeps, joins, spins and yields, task waits and
/// results, awaiters' <c>GetResult</c>), or when its declaring type is one of <c>BlockingTypes</c> and the member
/// acquires or waits (<see cref="AcquiringMembers"/>: a <c>lock</c>'s <c>Monitor.Enter</c>, <c>SpinLock.Enter</c>,
/// <c>SpinWait.SpinOnce</c>, waits on handles, events, semaphores and countdowns, the reader-writer locks' entries,
/// the blocking collection's adds and takes, the parallel loops), or when its declaring type is PLINQ's
/// (<c>ParallelEnumerable</c>, <c>ParallelQuery</c>), every member of which runs on worker threads the caller waits for.
/// A member that only releases, signals, constructs or reads state (<c>Monitor.Exit</c>, <c>SpinLock.Exit</c>,
/// <c>ManualResetEventSlim.Set</c>, a constructor, <c>SpinLock.IsHeld</c>) takes no lock and is no site, so one
/// <c>lock</c> statement is one site and one counted lock call per entry. The declaring type is matched by its name as
/// the call site references it; a class of the assembly's own derived from a blocking type would be matched by its
/// base's members only where the call names the base, which neither Bepu assembly has.
/// </para>
/// <para>
/// Sites are listed in metadata order: types in the order <see cref="ModuleDefinition.GetTypes"/> gives (each type,
/// then its nested types), methods in declaration order, instructions in IL order. That order is the counter's slot
/// order (<see cref="LockSiteInstrumenter"/>).
/// </para>
/// </remarks>
public static class BepuLockSites
{
    /// <summary>MMO1006's lock, wait handle, spin primitive, blocking collection, parallel loop and PLINQ types (the analyzer's <c>BlockingTypes</c>).</summary>
    public static FrozenSet<string> BlockingTypes { get; } = FrozenSet.ToFrozenSet(
    [
        "System.Threading.Monitor",
        "System.Threading.Lock",
        "System.Threading.Mutex",
        "System.Threading.Semaphore",
        "System.Threading.SemaphoreSlim",
        "System.Threading.ReaderWriterLock",
        "System.Threading.ReaderWriterLockSlim",
        "System.Threading.SpinLock",
        "System.Threading.SpinWait",
        "System.Threading.ManualResetEvent",
        "System.Threading.ManualResetEventSlim",
        "System.Threading.AutoResetEvent",
        "System.Threading.EventWaitHandle",
        "System.Threading.WaitHandle",
        "System.Threading.CountdownEvent",
        "System.Threading.Barrier",
        "System.Collections.Concurrent.BlockingCollection`1",
        "System.Threading.Tasks.Parallel",
        "System.Linq.ParallelEnumerable",
        "System.Linq.ParallelQuery",
    ], StringComparer.Ordinal);

    /// <summary>MMO1006's single blocking members (the analyzer's <c>BlockingMembers</c>), nested types joined with <c>+</c>.</summary>
    public static FrozenSet<string> BlockingMembers { get; } = FrozenSet.ToFrozenSet(
    [
        "System.Threading.Thread.Sleep",
        "System.Threading.Thread.Join",
        "System.Threading.Thread.SpinWait",
        "System.Threading.Thread.Yield",
        "System.Threading.Tasks.Task.Wait",
        "System.Threading.Tasks.Task.WaitAll",
        "System.Threading.Tasks.Task.WaitAny",
        "System.Threading.Tasks.Task.RunSynchronously",
        "System.Threading.Tasks.Task`1.Result",
        "System.Threading.Tasks.ValueTask`1.Result",
        "System.Runtime.CompilerServices.TaskAwaiter.GetResult",
        "System.Runtime.CompilerServices.TaskAwaiter`1.GetResult",
        "System.Runtime.CompilerServices.ValueTaskAwaiter.GetResult",
        "System.Runtime.CompilerServices.ValueTaskAwaiter`1.GetResult",
        "System.Runtime.CompilerServices.ConfiguredTaskAwaitable+ConfiguredTaskAwaiter.GetResult",
        "System.Runtime.CompilerServices.ConfiguredTaskAwaitable`1+ConfiguredTaskAwaiter.GetResult",
        "System.Runtime.CompilerServices.ConfiguredValueTaskAwaitable+ConfiguredValueTaskAwaiter.GetResult",
        "System.Runtime.CompilerServices.ConfiguredValueTaskAwaitable`1+ConfiguredValueTaskAwaiter.GetResult",
    ], StringComparer.Ordinal);

    /// <summary>
    /// The members of a <see cref="BlockingTypes"/> type that acquire a lock or wait, by name: a site when the call's
    /// declaring type is one of those types (every member of the two PLINQ types is a site).
    /// </summary>
    public static FrozenSet<string> AcquiringMembers { get; } = FrozenSet.ToFrozenSet(
    [
        "Enter",
        "TryEnter",
        "ReliableEnter",
        "EnterScope",
        "Wait",
        "WaitAsync",
        "WaitOne",
        "WaitOneAsync",
        "WaitAll",
        "WaitAny",
        "SignalAndWait",
        "AcquireReaderLock",
        "AcquireWriterLock",
        "UpgradeToWriterLock",
        "RestoreLock",
        "EnterReadLock",
        "EnterWriteLock",
        "EnterUpgradeableReadLock",
        "TryEnterReadLock",
        "TryEnterWriteLock",
        "TryEnterUpgradeableReadLock",
        "SpinOnce",
        "SpinUntil",
        "Add",
        "TryAdd",
        "AddToAny",
        "TryAddToAny",
        "Take",
        "TryTake",
        "TakeFromAny",
        "TryTakeFromAny",
        "GetConsumingEnumerable",
        "For",
        "ForEach",
        "ForAsync",
        "ForEachAsync",
        "Invoke",
    ], StringComparer.Ordinal);

    private static readonly FrozenSet<string> ParallelQueryTypes = FrozenSet.ToFrozenSet(
        ["System.Linq.ParallelEnumerable", "System.Linq.ParallelQuery", "System.Linq.ParallelQuery`1", "System.Linq.OrderedParallelQuery`1"],
        StringComparer.Ordinal);

    /// <summary>
    /// Every call site in the assembly at <paramref name="assemblyPath"/> to an acquiring or blocking member of
    /// MMO1006's blocking list, in metadata order.
    /// </summary>
    /// <exception cref="ArgumentException">The path is null or empty.</exception>
    /// <exception cref="IOException">The assembly cannot be read.</exception>
    /// <exception cref="BadImageFormatException">The file is not a managed assembly.</exception>
    public static IReadOnlyList<LockSite> Scan(string assemblyPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(assemblyPath);
        using var module = ModuleDefinition.ReadModule(assemblyPath, new ReaderParameters { ReadSymbols = false, InMemory = true });
        return [.. Sites(module).Select(site => site.Site)];
    }

    /// <summary>
    /// The sites of <paramref name="module"/> in metadata order, each with its method and its call instruction, the
    /// order <see cref="Scan"/> lists and <see cref="LockSiteInstrumenter"/> counts.
    /// </summary>
    internal static IEnumerable<(LockSite Site, MethodDefinition Method, Instruction Call)> Sites(ModuleDefinition module)
    {
        foreach (var type in module.GetTypes())
        {
            foreach (var method in type.Methods)
            {
                if (!method.HasBody)
                {
                    continue;
                }

                foreach (var instruction in method.Body.Instructions)
                {
                    if (instruction.OpCode.FlowControl == FlowControl.Call
                        && instruction.Operand is MethodReference called
                        && SiteMember(called) is { } member)
                    {
                        yield return (new LockSite(member, MethodName(method)), method, instruction);
                    }
                }
            }
        }
    }

    /// <summary>The member a call names, as <see cref="LockSite.Member"/> writes it, when the call is a site; else null.</summary>
    private static string? SiteMember(MethodReference called)
    {
        var type = TypeName(called.DeclaringType);
        var name = MemberName(called.Name);
        var member = type + "." + name;
        if (BlockingMembers.Contains(member)
            || ParallelQueryTypes.Contains(type)
            || (BlockingTypes.Contains(type) && AcquiringMembers.Contains(name)))
        {
            return member;
        }

        return null;
    }

    /// <summary>A method's name, or a property accessor's property name (<c>get_Result</c> is <c>Result</c>).</summary>
    private static string MemberName(string name) =>
        name.StartsWith("get_", StringComparison.Ordinal) || name.StartsWith("set_", StringComparison.Ordinal) ? name[4..] : name;

    /// <summary>
    /// A type's full name without generic arguments, its nested types joined with <c>+</c>:
    /// <c>System.Threading.Tasks.Task`1</c>, <c>System.Runtime.CompilerServices.ConfiguredTaskAwaitable+ConfiguredTaskAwaiter</c>.
    /// </summary>
    private static string TypeName(TypeReference type)
    {
        var element = type.GetElementType();
        return element.DeclaringType is { } outer ? TypeName(outer) + "+" + element.Name : Qualified(element.Namespace, element.Name);
    }

    /// <summary>A method as <c>&lt;namespace&gt;.&lt;type&gt;.&lt;method name&gt;</c>, nested types joined with <c>+</c>.</summary>
    private static string MethodName(MethodDefinition method) => TypeName(method.DeclaringType) + "." + method.Name;

    private static string Qualified(string ns, string name) => ns.Length == 0 ? name : ns + "." + name;
}
