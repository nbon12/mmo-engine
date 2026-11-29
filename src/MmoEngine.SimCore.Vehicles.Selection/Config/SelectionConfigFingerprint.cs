using System.Globalization;
using System.IO.Hashing;
using System.Text;

namespace MmoEngine.SimCore.Vehicles.Selection.Config;

/// <summary>
/// The selection configuration's fingerprint (specs/016-vehicle-physics-selection/contracts/selection-config.md#fingerprint),
/// which the decision record stores (FR-028): XxHash64 (seed 0) of the configuration's canonical JSON (members
/// in the contract's order, each value written by <see cref="SelectionConfig.Format"/> in the invariant
/// culture with no trailing zeros, no whitespace between tokens, then one LF), printed as 16 lowercase hex
/// digits. It depends on the values only: the file's whitespace, member order and trailing zeros do not
/// change it, and any value's change does.
/// </summary>
public static class SelectionConfigFingerprint
{
    /// <summary>The fingerprint of <paramref name="config"/>, 16 lowercase hex digits.</summary>
    public static string Compute(SelectionConfig config) =>
        XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(CanonicalJson(config))).ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>
    /// The canonical JSON of <paramref name="config"/>, with its final LF, for example
    /// <c>{"formatVersion":1,"acceleration":{"durationSeconds":10,...},...,"decision":{"tieBand":0.1}}</c>.
    /// </summary>
    public static string CanonicalJson(SelectionConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var leaves = config.Leaves().ToDictionary(leaf => leaf.Path, leaf => leaf.Value, StringComparer.Ordinal);
        var text = new StringBuilder();
        text.Append("{\"").Append(SelectionConfig.FormatVersionPath).Append("\":").Append(SelectionConfig.Format(leaves[SelectionConfig.FormatVersionPath]));
        foreach (var (group, members) in SelectionConfig.Groups)
        {
            text.Append(",\"").Append(group).Append("\":{");
            for (var i = 0; i < members.Length; i++)
            {
                if (i > 0)
                {
                    text.Append(',');
                }

                text.Append('"').Append(members[i]).Append("\":").Append(SelectionConfig.Format(leaves[$"{group}.{members[i]}"]));
            }

            text.Append('}');
        }

        return text.Append("}\n").ToString();
    }
}
