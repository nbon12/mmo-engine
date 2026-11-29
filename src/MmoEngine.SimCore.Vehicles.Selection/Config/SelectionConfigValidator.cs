using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using FluentValidation;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Server;

namespace MmoEngine.SimCore.Vehicles.Selection.Config;

/// <summary>
/// The selection configuration's rules (FR-036, specs/016-vehicle-physics-selection/contracts/selection-config.md#rules):
/// <see cref="Check"/> binds a file's text to a <see cref="SelectionConfig"/> and validates it, refusing an
/// invalid file with one <c>&lt;path&gt;: &lt;message&gt;</c> error per invalid field, in the contract's table
/// order whatever the file's order.
/// </summary>
/// <remarks>
/// <para>
/// Binding: every member is required (<c>&lt;path&gt;: is required</c>, naming a missing group once rather
/// than its leaves) and an unknown member is refused (<c>&lt;path&gt;: is not a known field</c>), as 015's
/// configuration words them; a leaf that is not a number is <c>must be a number</c>, a number outside the
/// decimal range <c>must be a number within the decimal range</c>, a group that is not an object
/// <c>must be a JSON object</c>, and a member given twice <c>appears more than once</c>. Comments and trailing
/// commas are skipped, as in 015's configuration. Numbers are read with
/// <see cref="Utf8JsonReader.GetDecimal"/> (research R25). When binding finds an error, no rule runs.
/// </para>
/// <para>
/// Rules, one message per kind (the contract names the rules; these words are 015's vocabulary): <c>1</c> is
/// <c>must be 1</c>; <c>a to b</c> and <c>at least a, at most b</c> are <c>must be between a and b</c>;
/// <c>greater than 0, at most b</c> is <c>must be greater than 0 and at most b</c>; <c>an integer, a to b</c>
/// is <c>must be an integer between a and b</c>; <c>0 to &lt;field&gt;</c> is
/// <c>must be between 0 and &lt;field&gt; (&lt;its value&gt;)</c>; and <c>greater than 0, below &lt;field&gt;</c>
/// is <c>must be greater than 0 and below &lt;field&gt; (&lt;its value&gt;)</c>. Values are written by
/// <see cref="SelectionConfig.Format"/>. A rule whose bound names another field runs only when that field
/// passes its own rule, so one invalid field gives one line.
/// </para>
/// </remarks>
public sealed class SelectionConfigValidator : AbstractValidator<SelectionConfig>
{
    /// <summary>The largest selection configuration file <see cref="Load"/> reads, 1 MiB.</summary>
    public const int MaxFileLength = 1024 * 1024;

    /// <summary>The path a problem with the whole file is reported at.</summary>
    private const string RootPath = "config";

    private static readonly SelectionConfigValidator Instance = new();

    /// <summary>The rules of the contract's table, in its order.</summary>
    public SelectionConfigValidator()
    {
        Rule(c => c.FormatVersion, "formatVersion", v => v == 1m, "must be 1");
        Between(c => c.Acceleration.DurationSeconds, "acceleration.durationSeconds", 1m, 120m);
        AboveZeroAtMost(c => c.Acceleration.MinFractionOfTopSpeed, "acceleration.minFractionOfTopSpeed", 1m);
        Between(c => c.Acceleration.MaxOvershootFraction, "acceleration.maxOvershootFraction", 0m, 1m);
        AboveZeroAtMost(c => c.Acceleration.MaxTiltDeg, "acceleration.maxTiltDeg", 90m);
        RuleFor(c => c.Acceleration.WheelContactAfterSeconds)
            .Must((c, v) => v >= 0m && v <= c.Acceleration.DurationSeconds)
            .WithMessage(c => $"must be between 0 and acceleration.durationSeconds ({SelectionConfig.Format(c.Acceleration.DurationSeconds)})")
            .When(c => IsBetween(c.Acceleration.DurationSeconds, 1m, 120m))
            .OverridePropertyName("acceleration.wheelContactAfterSeconds");
        AboveZeroAtMost(c => c.Braking.RestSpeed, "braking.restSpeed", 5m);
        Between(c => c.Braking.MaxDistanceFraction, "braking.maxDistanceFraction", 1m, 10m);
        AboveZeroAtMost(c => c.Turning.TargetSpeed, "turning.targetSpeed", 50m);
        RuleFor(c => c.Turning.SpeedBand)
            .Must((c, v) => v > 0m && v < c.Turning.TargetSpeed)
            .WithMessage(c => $"must be greater than 0 and below turning.targetSpeed ({SelectionConfig.Format(c.Turning.TargetSpeed)})")
            .When(c => IsAboveZeroAtMost(c.Turning.TargetSpeed, 50m))
            .OverridePropertyName("turning.speedBand");
        Between(c => c.Turning.MaxSeconds, "turning.maxSeconds", 1m, 120m);
        AboveZeroAtMost(c => c.Turning.MaxRadiusError, "turning.maxRadiusError", 1m);
        AboveZeroAtMost(c => c.Landing.SettleSeconds, "landing.settleSeconds", 30m);
        IntegerBetween(c => c.Landing.LipAirborneWithinSteps, "landing.lipAirborneWithinSteps", 0m, 60m);
        IntegerBetween(c => c.Collision.WithinSteps, "collision.withinSteps", 1m, 60m);
        Between(c => c.Collision.MaxClosingSpeedFraction, "collision.maxClosingSpeedFraction", 0m, 1m);
        AboveZeroAtMost(c => c.Divergence.WindowSeconds, "divergence.windowSeconds", 10m);
        AboveZeroAtMost(c => c.Divergence.MaxPositionErrorMetres, "divergence.maxPositionErrorMetres", 10m);
        AboveZeroAtMost(c => c.Divergence.MaxOrientationErrorDeg, "divergence.maxOrientationErrorDeg", 180m);
        Between(c => c.Decision.TieBand, "decision.tieBand", 0m, 1m);
    }

    /// <summary>
    /// Binds and validates the text of a selection configuration file: the configuration when there is no
    /// error, else no configuration and every error.
    /// </summary>
    public static SelectionConfigLoad Check(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var values = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var errors = new List<ConfigError>();
        try
        {
            Bind(Encoding.UTF8.GetBytes(json), values, errors);
        }
        catch (JsonException ex)
        {
            return Fail($"is not valid JSON ({ex.Message})");
        }

        if (errors.Count > 0)
        {
            return new SelectionConfigLoad(null, errors);
        }

        var config = SelectionConfig.FromLeaves(values);
        var result = Instance.Validate(config);
        if (result.IsValid)
        {
            return new SelectionConfigLoad(config, []);
        }

        return new SelectionConfigLoad(null, [.. result.Errors.Select(e => new ConfigError(e.PropertyName, e.ErrorMessage))]);
    }

    /// <summary>
    /// Reads and checks the file at <paramref name="path"/>. A missing file, one longer than
    /// <see cref="MaxFileLength"/> or one that cannot be read is one error at <c>config</c>.
    /// </summary>
    public static SelectionConfigLoad Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!File.Exists(path))
        {
            return Fail($"file '{path}' does not exist");
        }

        byte[]? bytes;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            bytes = BoundedRead.ReadAtMost(stream, MaxFileLength);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail($"file '{path}' cannot be read ({ex.Message})");
        }

        if (bytes is null)
        {
            return Fail(string.Create(CultureInfo.InvariantCulture, $"the file holds more than {MaxFileLength} bytes; the limit is {MaxFileLength}"));
        }

        using var reader = new StreamReader(new MemoryStream(bytes, writable: false), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Check(reader.ReadToEnd());
    }

    private static SelectionConfigLoad Fail(string message) => new(null, [new ConfigError(RootPath, message)]);

    /// <summary>
    /// Reads the members into <paramref name="values"/> by path, adding a binding error for each unknown,
    /// repeated or mistyped member in file order, then one for each missing member in the contract's order.
    /// </summary>
    /// <exception cref="JsonException">The text is not valid JSON.</exception>
    private static void Bind(ReadOnlySpan<byte> utf8, Dictionary<string, decimal> values, List<ConfigError> errors)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            errors.Add(new ConfigError(RootPath, "must be a JSON object"));
            return;
        }

        var groups = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString()!;
            reader.Read();
            if (!seen.Add(name))
            {
                errors.Add(new ConfigError(name, "appears more than once"));
                reader.Skip();
                continue;
            }

            if (name == SelectionConfig.FormatVersionPath)
            {
                ReadNumber(ref reader, name, values, errors);
                continue;
            }

            var members = MembersOf(name);
            if (members is null)
            {
                errors.Add(new ConfigError(name, "is not a known field"));
                reader.Skip();
                continue;
            }

            groups.Add(name);
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                errors.Add(new ConfigError(name, "must be a JSON object"));
                reader.Skip();
                continue;
            }

            var inner = new HashSet<string>(StringComparer.Ordinal);
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var member = reader.GetString()!;
                var path = $"{name}.{member}";
                reader.Read();
                if (!inner.Add(member))
                {
                    errors.Add(new ConfigError(path, "appears more than once"));
                    reader.Skip();
                }
                else if (members.Contains(member, StringComparer.Ordinal))
                {
                    ReadNumber(ref reader, path, values, errors);
                }
                else
                {
                    errors.Add(new ConfigError(path, "is not a known field"));
                    reader.Skip();
                }
            }
        }

        // Anything after the root object that is not whitespace or a comment throws here.
        while (reader.Read())
        {
        }

        if (!values.ContainsKey(SelectionConfig.FormatVersionPath) && !seen.Contains(SelectionConfig.FormatVersionPath))
        {
            errors.Add(new ConfigError(SelectionConfig.FormatVersionPath, "is required"));
        }

        foreach (var (group, members) in SelectionConfig.Groups)
        {
            if (!groups.Contains(group))
            {
                errors.Add(new ConfigError(group, "is required"));
                continue;
            }

            foreach (var member in members)
            {
                var path = $"{group}.{member}";
                if (!values.ContainsKey(path) && !errors.Any(e => e.Path == path || e.Path == group))
                {
                    errors.Add(new ConfigError(path, "is required"));
                }
            }
        }
    }

    /// <summary>The members of the group <paramref name="name"/>, or null when it is not a group.</summary>
    private static IReadOnlyList<string>? MembersOf(string name)
    {
        foreach (var (group, members) in SelectionConfig.Groups)
        {
            if (group == name)
            {
                return members;
            }
        }

        return null;
    }

    /// <summary>Reads the number the reader is on into <paramref name="values"/> at <paramref name="path"/>.</summary>
    private static void ReadNumber(ref Utf8JsonReader reader, string path, Dictionary<string, decimal> values, List<ConfigError> errors)
    {
        if (reader.TokenType != JsonTokenType.Number)
        {
            errors.Add(new ConfigError(path, "must be a number"));
            reader.Skip();
            return;
        }

        if (!reader.TryGetDecimal(out var value))
        {
            errors.Add(new ConfigError(path, "must be a number within the decimal range"));
            return;
        }

        values[path] = value;
    }

    private static bool IsBetween(decimal value, decimal low, decimal high) => value >= low && value <= high;

    private static bool IsAboveZeroAtMost(decimal value, decimal high) => value > 0m && value <= high;

    private void Rule(Expression<Func<SelectionConfig, decimal>> field, string path, Func<decimal, bool> accepts, string message) =>
        RuleFor(field).Must(accepts).WithMessage(message).OverridePropertyName(path);

    private void Between(Expression<Func<SelectionConfig, decimal>> field, string path, decimal low, decimal high) =>
        Rule(field, path, v => IsBetween(v, low, high), $"must be between {SelectionConfig.Format(low)} and {SelectionConfig.Format(high)}");

    private void AboveZeroAtMost(Expression<Func<SelectionConfig, decimal>> field, string path, decimal high) =>
        Rule(field, path, v => IsAboveZeroAtMost(v, high), $"must be greater than 0 and at most {SelectionConfig.Format(high)}");

    private void IntegerBetween(Expression<Func<SelectionConfig, decimal>> field, string path, decimal low, decimal high) =>
        Rule(
            field,
            path,
            v => v == decimal.Truncate(v) && IsBetween(v, low, high),
            $"must be an integer between {SelectionConfig.Format(low)} and {SelectionConfig.Format(high)}");
}
