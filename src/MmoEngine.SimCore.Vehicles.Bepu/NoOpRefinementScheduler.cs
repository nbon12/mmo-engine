using BepuPhysics.Trees;

namespace MmoEngine.SimCore.Vehicles.Bepu;

/// <summary>
/// The broad phase's refinement schedule for both of Bepu's trees (specs/016-vehicle-physics-selection/research.md R7,
/// contracts/engine-adapter.md#adapters): no refinement at all. Bepu's default schedulers keep a private frame index
/// across timesteps and size their refinements with <c>float.Log2</c>, a platform function; this one reads neither, so
/// the broad phase holds no history a reloaded world would lack, and its trees are built only by the adapter's rebuild
/// in ascending vehicle ID and refitted. It is <c>BroadPhase.RefinementScheduler</c>'s shape, a delegate, which is why it
/// is a static method and implements no interface.
/// </summary>
internal static class NoOpRefinementScheduler
{
    /// <summary>Schedules nothing: no root refinement, no subtree refinement, no priority queue.</summary>
    public static void Schedule(
        int frameIndex,
        in Tree tree,
        out int rootRefinementSize,
        out int subtreeRefinementCount,
        out int subtreeRefinementSize,
        out bool usePriorityQueue)
    {
        rootRefinementSize = 0;
        subtreeRefinementCount = 0;
        subtreeRefinementSize = 0;
        usePriorityQueue = false;
    }
}
