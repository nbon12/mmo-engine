using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace MmoEngine.SimCore.Vehicles.Selection.Locks;

/// <summary>
/// An instrumented copy of an assembly (<see cref="LockSiteInstrumenter.Instrument"/>): its <see cref="Path"/>, its
/// <see cref="Sites"/> (<see cref="BepuLockSites.Scan"/>'s list for the assembly) and <see cref="FirstSlot"/>, the
/// counter slot of its first site: site i counts in <see cref="LockSiteCounter"/>'s slot <see cref="FirstSlot"/> + i.
/// </summary>
public sealed record InstrumentedAssembly(string Path, IReadOnlyList<LockSite> Sites, int FirstSlot);

/// <summary>
/// Writes instrumented copies of assemblies for the managed lock test (specs/016-vehicle-physics-selection/research.md
/// R16; tasks.md T060, T077): before each site <see cref="BepuLockSites"/> finds, a call to
/// <see cref="LockSiteCounter.Hit"/> with the site's slot, so <c>simcore vehicles lockcount</c> counts the sites the
/// step executes, on the stepping thread, over its counted window. The copy is evidence only: it never steps a stream
/// that is compared, and the original is never changed.
/// </summary>
/// <remarks>
/// The counter call is <c>ldc.i4 &lt;slot&gt;; call LockSiteCounter.Hit(int32)</c>, inserted in front of the call
/// and of any prefix it carries (<c>constrained.</c>, <c>tail.</c>, <c>readonly.</c>): the first instruction of that
/// sequence takes the counter's place in the method, so every branch, switch and exception-handler boundary that named
/// the call names the counter, and a jump to the site counts it. Short branches are widened first and shortened again
/// after, so a longer method body still encodes. The copy references this library by its own identity, so it must be
/// loaded where this library is (the default load context of the process that instruments it); its other references
/// and its name, version and public key are the original's.
/// </remarks>
public static class LockSiteInstrumenter
{
    /// <summary>
    /// Writes an instrumented copy of the assembly at <paramref name="assemblyPath"/> to
    /// <paramref name="outputDirectory"/> under the same file name, its sites counted from slot
    /// <paramref name="firstSlot"/>.
    /// </summary>
    /// <exception cref="ArgumentException">A path is null or empty, or the output would overwrite the original.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="firstSlot"/> is negative.</exception>
    /// <exception cref="IOException">The assembly cannot be read or the copy written.</exception>
    /// <exception cref="BadImageFormatException">The file is not a managed assembly.</exception>
    public static InstrumentedAssembly Instrument(string assemblyPath, string outputDirectory, int firstSlot = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(assemblyPath);
        ArgumentException.ThrowIfNullOrEmpty(outputDirectory);
        ArgumentOutOfRangeException.ThrowIfNegative(firstSlot);
        var output = System.IO.Path.Combine(System.IO.Path.GetFullPath(outputDirectory), System.IO.Path.GetFileName(assemblyPath));
        if (string.Equals(output, System.IO.Path.GetFullPath(assemblyPath), StringComparison.Ordinal))
        {
            throw new ArgumentException($"{assemblyPath}: the instrumented copy would overwrite the original; write it to another directory.", nameof(outputDirectory));
        }

        using var module = ModuleDefinition.ReadModule(assemblyPath, new ReaderParameters { ReadSymbols = false, InMemory = true });
        var sites = BepuLockSites.Sites(module).ToArray();
        if (sites.Length > 0)
        {
            var hit = CounterReference(module);
            foreach (var group in sites.Select((site, index) => (site.Method, site.Call, Slot: firstSlot + index)).GroupBy(site => site.Method))
            {
                var body = group.Key.Body;
                body.SimplifyMacros();
                var il = body.GetILProcessor();
                foreach (var (_, call, slot) in group)
                {
                    InsertCounter(il, call, slot, hit);
                }

                body.OptimizeMacros();
            }
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(output)!);
        module.Write(output);
        return new InstrumentedAssembly(output, [.. sites.Select(site => site.Site)], firstSlot);
    }

    /// <summary>
    /// Inserts the counter for <paramref name="slot"/> in front of <paramref name="call"/> and its prefixes, keeping
    /// the sequence's first instruction object in place so that everything that named it names the counter.
    /// </summary>
    private static void InsertCounter(ILProcessor il, Instruction call, int slot, MethodReference hit)
    {
        var head = call;
        while (head.Previous is { OpCode.OpCodeType: OpCodeType.Prefix } prefix)
        {
            head = prefix;
        }

        var moved = Instruction.Create(OpCodes.Nop);
        moved.OpCode = head.OpCode;
        moved.Operand = head.Operand;
        head.OpCode = OpCodes.Ldc_I4;
        head.Operand = slot;
        var counter = il.Create(OpCodes.Call, hit);
        il.InsertAfter(head, counter);
        il.InsertAfter(counter, moved);
    }

    /// <summary>A reference, from <paramref name="module"/>, to <see cref="LockSiteCounter.Hit"/> in this library.</summary>
    private static MethodReference CounterReference(ModuleDefinition module)
    {
        var library = typeof(LockSiteCounter).Assembly.GetName();
        var reference = module.AssemblyReferences.FirstOrDefault(a => string.Equals(a.Name, library.Name, StringComparison.Ordinal));
        if (reference is null)
        {
            reference = new AssemblyNameReference(library.Name, library.Version) { PublicKeyToken = library.GetPublicKeyToken() ?? [] };
            module.AssemblyReferences.Add(reference);
        }

        var counter = new TypeReference(typeof(LockSiteCounter).Namespace, nameof(LockSiteCounter), module, reference);
        var hit = new MethodReference(nameof(LockSiteCounter.Hit), module.TypeSystem.Void, counter) { HasThis = false };
        hit.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
        return hit;
    }
}

/// <summary>
/// The counter instrumented copies call before each lock site (<see cref="LockSiteInstrumenter"/>). It counts on the
/// thread that called <see cref="Start"/>, from zero, until that thread calls <see cref="Stop"/>; a site that runs on
/// another thread, or outside the window, is not counted, as the native counter counts only the stepping thread
/// between its marks (research R16). It allocates only in <see cref="Start"/>.
/// </summary>
public static class LockSiteCounter
{
    [ThreadStatic]
    private static long[]? t_counts;

    /// <summary>Starts counting <paramref name="siteCount"/> slots on the calling thread, each from zero.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="siteCount"/> is negative.</exception>
    public static void Start(int siteCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(siteCount);
        t_counts = new long[siteCount];
    }

    /// <summary>Stops counting on the calling thread and returns each slot's count (empty when it was not counting).</summary>
    public static long[] Stop()
    {
        var counts = t_counts ?? [];
        t_counts = null;
        return counts;
    }

    /// <summary>Counts one execution of the site in <paramref name="site"/>'s slot when the calling thread is counting.</summary>
    public static void Hit(int site)
    {
        var counts = t_counts;
        if (counts is not null && (uint)site < (uint)counts.Length)
        {
            counts[site]++;
        }
    }
}
