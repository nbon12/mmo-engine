using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Tests.Engines;

/// <summary>
/// The vehicle streams' folder in the engine catalog (contracts/vehicles-cli.md, Engines and "Regenerations with
/// <c>--engine</c>"; plan.md, the Phase 4 checkpoint's T094, T095 decision): <see cref="EngineCatalog.StreamsRoot"/> is
/// <c>simcore/vehicles/streams</c>, and <see cref="EngineCatalog.StreamsFolder"/> gives an engine's folder under a
/// root, refusing an engine the catalog does not hold and an empty root. The committed fixture and Bepu folders are
/// only listed through <see cref="RepoPaths"/>, never written.
/// </summary>
public sealed class EngineCatalogStreamsTests
{
    /// <summary>Given a root and an engine of the catalog, Then its folder is the root, <c>simcore/vehicles/streams</c> and the engine.</summary>
    [Theory]
    [InlineData(EngineCatalog.Bepu)]
    [InlineData(EngineCatalog.Jolt)]
    [InlineData(EngineCatalog.Rapier)]
    [InlineData(EngineCatalog.Fixture)]
    public void EachEngineHasItsFolderUnderTheStreamsRoot(string engine)
    {
        Assert.Equal("simcore/vehicles/streams", EngineCatalog.StreamsRoot);
        var root = Path.Combine(Path.GetTempPath(), "streams-root");
        Assert.Equal(Path.Combine(root, "simcore", "vehicles", "streams", engine), EngineCatalog.StreamsFolder(engine, root));
    }

    /// <summary>Given the repository, Then the fixture's and Bepu's folders are the ones holding their committed streams.</summary>
    [Theory]
    [InlineData(EngineCatalog.Fixture)]
    [InlineData(EngineCatalog.Bepu)]
    public void TheCommittedStreamsAreInTheEnginesFolder(string engine)
    {
        var folder = EngineCatalog.StreamsFolder(engine, RepoPaths.Root);
        Assert.Equal(RepoPaths.Combine("simcore", "vehicles", "streams", engine), folder);
        Assert.Equal(14, Directory.GetFiles(folder, "*.mmrs").Length);
    }

    /// <summary>Given an engine the catalog does not hold, or an empty or null root, Then the folder is refused with <see cref="ArgumentException"/>.</summary>
    [Theory]
    [InlineData("Fixture", "root")]
    [InlineData("havok", "root")]
    [InlineData(EngineCatalog.Fixture, "")]
    [InlineData(EngineCatalog.Fixture, null)]
    public void AnUnknownEngineOrAnEmptyRootIsRefused(string engine, string? root) =>
        Assert.ThrowsAny<ArgumentException>(() => EngineCatalog.StreamsFolder(engine, root!));
}
