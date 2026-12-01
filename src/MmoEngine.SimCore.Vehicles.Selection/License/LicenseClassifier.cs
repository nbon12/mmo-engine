namespace MmoEngine.SimCore.Vehicles.Selection.License;

/// <summary>
/// The license scan's pure classifier (FR-031; specs/016-vehicle-physics-selection/contracts/license-scan.md#classifier;
/// research R18): each component the boundary covers is listed under <c>boundary</c> and never blocks; every other
/// component's declared expression is checked by <see cref="SpdxExpression.Check"/>, and one that fails is blocked with
/// its failure (<c>LicenseNotAllowed</c>, <c>NoLicense</c> or <c>UnparseableExpression</c>), naming the component, its
/// version and its raw expression.
/// </summary>
public static class LicenseClassifier
{
    /// <summary>
    /// Classifies <paramref name="inventory"/> against <paramref name="boundary"/>. A boundary component's expression is
    /// its own declared one, else its boundary package's; its evidence is the package's. Identical entries are listed
    /// once; the blocked components are sorted by (component, version, expression, none first, reason) and the boundary components
    /// by (component, expression, evidence), each ordinally.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static LicenseResult Classify(Inventory inventory, Boundary boundary)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(boundary);
        var blocked = new HashSet<BlockedComponent>();
        var within = new HashSet<BoundaryComponent>();
        foreach (var component in inventory.Components)
        {
            if (boundary.PackageOf(component) is { } package)
            {
                var expression = string.IsNullOrWhiteSpace(component.Expression) ? package.Expression : component.Expression;
                within.Add(new BoundaryComponent(component.Name, expression, package.Evidence));
                continue;
            }

            if (SpdxExpression.Check(component.Expression) is { } failure)
            {
                blocked.Add(new BlockedComponent(component.Name, component.Version, component.Expression, failure));
            }
        }

        return new LicenseResult(
            blocked.Count == 0 ? LicenseVerdict.Pass : LicenseVerdict.Blocked,
            blocked
                .OrderBy(b => b.Component, StringComparer.Ordinal)
                .ThenBy(b => b.Version, StringComparer.Ordinal)
                .ThenBy(b => b.Expression is null ? 0 : 1)
                .ThenBy(b => b.Expression ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(b => b.Reason),
            within
                .OrderBy(b => b.Component, StringComparer.Ordinal)
                .ThenBy(b => b.Expression, StringComparer.Ordinal)
                .ThenBy(b => b.Evidence, StringComparer.Ordinal),
            inventory.Components.Count);
    }
}
