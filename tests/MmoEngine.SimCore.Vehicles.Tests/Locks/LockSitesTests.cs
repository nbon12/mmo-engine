using System.Text.RegularExpressions;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Locks;

namespace MmoEngine.SimCore.Vehicles.Tests.Locks;

/// <summary>
/// The managed lock test's blocking list is MMO1006's (specs/016-vehicle-physics-selection/research.md R16; tasks.md
/// T077): <see cref="BepuLockSites"/> keeps a copy of the analyzer's <c>BlockingTypes</c> and <c>BlockingMembers</c>,
/// because the selection library runs on the server and the analyzer is a compiler plug-in, so the copies must stay
/// equal or the instrumented count would miss what the analyzer refuses.
/// </summary>
public sealed partial class LockSitesTests
{
    /// <summary>
    /// Given the analyzer's committed <c>Tables.cs</c>, When its <c>BlockingTypes</c> and <c>BlockingMembers</c> lists
    /// are read from the source, Then each equals <see cref="BepuLockSites"/>' copy, name for name.
    /// </summary>
    [Fact]
    public void TheBlockingListIsTheAnalyzers()
    {
        var tables = RepoPaths.ReadAllText("src", "MmoEngine.SimCore.Analyzers", "Tables.cs");

        Assert.Equal(Listed(tables, "BlockingTypes"), BepuLockSites.BlockingTypes.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(Listed(tables, "BlockingMembers"), BepuLockSites.BlockingMembers.Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>The string literals of the analyzer's <c>&lt;name&gt; = Set(…);</c> list, in ordinal order.</summary>
    private static string[] Listed(string source, string name)
    {
        var list = new Regex($@"\b{name} = Set\((?<items>[^;]*)\);", RegexOptions.CultureInvariant).Match(source);
        Assert.True(list.Success, $"Tables.cs declares no {name} = Set(…);");
        var items = Literal().Matches(list.Groups["items"].Value).Select(m => m.Groups["value"].Value).Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(items);
        return items;
    }

    [GeneratedRegex("\"(?<value>[^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex Literal();
}
