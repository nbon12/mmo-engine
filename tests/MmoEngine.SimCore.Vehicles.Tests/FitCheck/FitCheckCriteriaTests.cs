using System.Globalization;
using System.Text;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.FitCheck;
using MmoEngine.SimCore.Vehicles.Selection.License;
using FitCheckRunner = MmoEngine.SimCore.Vehicles.Selection.FitCheck.FitCheck;

namespace MmoEngine.SimCore.Vehicles.Tests.FitCheck;

/// <summary>
/// The fit check's criteria and their order (FR-030; contracts/selection-report.md#fit-check; research.md R12; tasks.md
/// T116): the six criteria run in the order c, b, d, f, a, e; a criterion that could not be evaluated without linking a
/// component (c) rejected is a fail with <c>notEvaluated</c> and its reason; criterion (b) reads Rapier's manifest-only
/// crate; criterion (f) counts the non-blank lines of Rapier's adapter. Criterion (d) has its own class,
/// <see cref="RapierIsolationTests"/>.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call (tasks.md T119), in <c>MmoEngine.SimCore.Vehicles.Selection.FitCheck</c>:
/// <c>FitCheck.Order</c>, the criteria's letters in evaluation order; <c>FitCheck.Evaluate(string repositoryRoot,
/// FitCheckInput input)</c>, returning a <c>FitCheckResult</c> whose <c>Criteria</c> holds one
/// <c>CriterionResult(string Criterion, bool Passed, bool NotEvaluated, string Evidence)</c> per criterion in evaluation
/// order; <c>FitCheckInput(LicenseResult ServerLicense, LicenseResult BrowserLicense, CriterionEvidence?
/// PublishedInterfaces, CriterionEvidence? Builds)</c>, the evidence the slice-2 collectors and builds write: criterion
/// (c)'s license results for both targets (contracts/license-scan.md#output), and criteria (a)'s and (e)'s
/// <c>CriterionEvidence(bool Passed, string Evidence)</c>, null when not collected; <c>ManifestCriterion.Evaluate(string
/// nativeDirectory)</c> (criterion <c>"b"</c>); <c>IsolationCriterion.Evaluate(string repositoryRoot)</c> (<c>"d"</c>);
/// and <c>LineCountCriterion.Count(string adapterDirectory)</c> and <c>LineCountCriterion.Evaluate(string
/// adapterDirectory)</c> (<c>"f"</c>).
/// </para>
/// <para>
/// Criterion (c) passes when neither target's license result is Blocked, and its evidence names each blocked component
/// with its version, expression and target. Criteria (b), (d) and (f) are evaluated from the files under the root they
/// are given, so a test can hand them a temporary copy; (a) and (e) take the input's evidence when (c) passes, and when
/// (c) fails they are each a fail with <c>notEvaluated</c> true and their own reason, which names criterion (c) as
/// <c>(c)</c>, whatever the input says. Criterion (f) counts, under the adapter directory, every C# (<c>.cs</c>), Rust
/// (<c>.rs</c>), script (<c>.sh</c>) and glue (<c>.mjs</c>, <c>.js</c>) file outside <c>bin</c>, <c>obj</c>,
/// <c>target</c> and <c>node_modules</c>, a line being non-blank when it holds a character other than white space, with
/// LF or CRLF endings and a last line without one; manifests, lock files, project files and documents are not code and
/// are not counted. It passes at 1,500 lines or fewer.
/// </para>
/// </remarks>
public sealed class FitCheckCriteriaTests
{
    /// <summary>The bound of criterion (f) (FR-030).</summary>
    private const int LineBound = 1500;

    /// <summary>The pinned requirement in Rapier's manifest (research.md R12), which T118 writes once.</summary>
    private const string PinnedRequirement = "\"=0.36.1\"";

    /// <summary>The determinism feature in Rapier's manifest, which T118 writes once, in <c>rapier3d</c>'s features.</summary>
    private const string DeterminismFeature = "\"enhanced-determinism\"";

    /// <summary>
    /// A part of criterion (b)'s passing evidence that no failure names, so a failing row's evidence is told from the pass
    /// sentence even where a failure names the same crate, feature or file.
    /// </summary>
    private const string PassingManifestEvidence = "with a checksum for each of its";

    /// <summary>
    /// The end of criterion (f)'s evidence when no Rust file of the adapter holds a non-blank line (research.md R12: "the
    /// evidence says the shim is not written").
    /// </summary>
    private const string ShimNotWritten = "; the shim is not written";

    /// <summary>The order of contracts/selection-report.md#fit-check.</summary>
    private static readonly string[] ExpectedOrder = ["c", "b", "d", "f", "a", "e"];

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>A license result with no blocked component.</summary>
    private static readonly LicenseResult Allowed = new(LicenseVerdict.Pass, [], [], 61);

    /// <summary>A license result blocking <c>foldhash 0.2.0</c>, <c>Zlib</c> (research.md R12).</summary>
    private static readonly LicenseResult FoldhashBlocked = new(
        LicenseVerdict.Blocked,
        [new BlockedComponent("foldhash", "0.2.0", "Zlib", LicenseFailure.LicenseNotAllowed)],
        [],
        61);

    private static readonly CriterionEvidence PublishedInterfacesPass = new(true, "the shim builds against the crates.io API with no patch and exports every IVehicleEngine operation");

    private static readonly CriterionEvidence BuildsPass = new(true, "both builds within 15 minutes, flat-accel-30hz ran to completion on both");

    private static readonly CriterionEvidence PublishedInterfacesFail = new(false, "veh_step is not exported: the crates.io API has no history-free step");

    private static readonly CriterionEvidence BuildsFail = new(false, "the browser build took 17 minutes, over the 15-minute bound");

    /// <summary>
    /// Rows <c>(name, the criteria expected to fail, in order)</c>: the committed repository with criterion (c), (a) and
    /// (e) evidence that passes, and a copy in which every criterion but (c) fails.
    /// </summary>
    public static TheoryData<string, string> OrderCases => new()
    {
        { "committed-all-pass", string.Empty },
        { "copy-all-but-c-fail", "b,d,f,a,e" },
    };

    /// <summary>
    /// Rows <c>(name, server blocked, browser blocked, the (a) and (e) evidence given: passing, failing or none)</c>:
    /// criterion (c) fails on both targets or one, with (a) and (e) evidence that passes, fails, or is absent.
    /// </summary>
    public static TheoryData<string, bool, bool, string> FailedLicenseCases => new()
    {
        { "both-targets", true, true, "passing" },
        { "server-only", true, false, "failing" },
        { "browser-only", false, true, "passing" },
        { "both-targets-no-a-or-e-evidence", true, true, "none" },
    };

    /// <summary>
    /// Rows <c>(name, criterion (a)'s evidence, criterion (e)'s evidence)</c>, each <c>none</c> (not collected),
    /// <c>empty</c>, <c>blank</c> (white space only, its verdict a pass), <c>passing</c> or <c>failing</c>, with (c) passing.
    /// </summary>
    public static TheoryData<string, string, string> UncollectedEvidenceCases => new()
    {
        { "both-not-collected", "none", "none" },
        { "both-blank", "blank", "blank" },
        { "a-not-collected-e-passing", "none", "passing" },
        { "a-failing-e-empty", "failing", "empty" },
    };

    /// <summary>
    /// Rows <c>(mutation, whether criterion (b) passes, a text its evidence must hold)</c> over Rapier's committed
    /// <c>native/</c> folder and temporary copies of it, each failing mutation one break of contracts/selection-report.md's
    /// rule for (b), in one of the spellings TOML, Cargo or the shell allow, its text that break's own message, and each
    /// passing one a spelling of a manifest or script that keeps the rule, its text the pass sentence's count of cargo
    /// commands or, with no build script, <see cref="ManifestCriterion.NoBuildCommand"/>.
    /// </summary>
    public static TheoryData<string, bool, string> ManifestCases => new()
    {
        { "committed", true, ManifestCriterion.NoBuildCommand },
        { "unchanged-copy", true, ManifestCriterion.NoBuildCommand },
        { "version-caret", false, "rapier3d is required as \"0.36.1\", not an exact =MAJOR.MINOR.PATCH version" },
        { "version-tilde", false, "rapier3d is required as \"~0.36.1\", not an exact =MAJOR.MINOR.PATCH version" },
        { "version-range", false, "rapier3d is required as \">=0.36.1\", not an exact =MAJOR.MINOR.PATCH version" },
        { "version-partial", false, "rapier3d is required as \"=0.36\", not an exact =MAJOR.MINOR.PATCH version" },
        { "enhanced-determinism-off", false, "rapier3d does not enable enhanced-determinism" },
        { "simd8-on", false, "rapier3d enables simd8: SIMD must be off (simd8 off)" },
        { "simd-literal-on", false, "rapier3d enables simd-stable: SIMD must be off (simd8 off)" },
        { "simd-escaped-on", false, "rapier3d enables simd8: SIMD must be off (simd8 off)" },
        { "simd-via-features-table", false, "Cargo.toml's feature default enables rapier3d/simd-stable: SIMD must be off (simd8 off)" },
        { "simd-via-target-dependency", false, "Cargo.toml requires rapier3d in [target.cfg(target_arch = \"wasm32\").dependencies]: only [dependencies] may require it" },
        { "literal-quote-before-patch", false, "Cargo.toml has a [patch.crates-io] section: no [patch] or [replace] may replace a crate" },
        { "multi-line-string", false, ": a multi-line string, which criterion (b) does not read" },
        { "escape-toml-lacks", false, ": a string it cannot read (unterminated, or an escape TOML does not have)" },
        { "version-literal", true, ManifestCriterion.NoBuildCommand },
        { "literal-strings-throughout", true, ManifestCriterion.NoBuildCommand },
        { "features-table-without-simd", true, ManifestCriterion.NoBuildCommand },
        { "spaced-dependencies-header", true, ManifestCriterion.NoBuildCommand },
        { "dotted-dependency-keys", true, ManifestCriterion.NoBuildCommand },
        { "patch-section", false, "Cargo.toml has a [patch.crates-io] section: no [patch] or [replace] may replace a crate" },
        { "spaced-patch-header", false, "has a [patch.crates-io] section" },
        { "quoted-patch-header", false, "has a [patch.crates-io] section" },
        { "escaped-patch-header", false, "has a [patch.crates-io] section" },
        { "root-dotted-patch", false, "sets patch.crates-io.parry3d at its root" },
        { "replace-section", false, "has a [replace] section" },
        { "unreadable-header", false, "is not a table header" },
        { "config-patch", false, ".cargo/config.toml has a [patch.crates-io] section" },
        { "config-source-replaced", false, ".cargo/config.toml sets source.crates-io.replace-with" },
        { "config-paths", false, ".cargo/config sets paths" },
        { "lock-checksum-missing", false, "Cargo.lock has no checksum for rapier3d 0.36.1" },
        { "lock-path-crate", false, "Cargo.lock has no checksum for parry3d 0.31.1, a path crate with no source" },
        { "lock-missing", false, "Cargo.lock is missing: the crate graph is not locked" },
        { "build-command-unlocked", false, "build.sh:4: cargo build runs without --locked" },
        { "build-command-after-cd", false, "build.sh:3: cargo build runs without --locked" },
        { "build-command-in-subshell", false, "build.sh:3: cargo build runs without --locked" },
        { "build-command-global-option-first", false, "build.sh:3: cargo build runs without --locked" },
        { "build-command-quoted-env", false, "build.sh:3: cargo build runs without --locked" },
        { "build-command-timed", false, "build.sh:3: cargo build runs without --locked" },
        { "build-command-env", false, "build.sh:3: cargo build runs without --locked" },
        { "build-command-variable", false, "build.sh:3: cargo build runs without --locked" },
        { "build-command-locked-in-comment", false, "build.sh:3: cargo build runs without --locked" },
        { "build-command-second-unlocked", false, "build.sh:3: cargo build runs without --locked" },
        { "build-command-alias", false, "build.sh:3: cargo b runs without --locked" },
        { "build-command-no-subcommand", false, "build.sh:3: cargo with no subcommand runs without --locked" },
        { "build-command-config-patch", false, "build.sh:3: cargo build passes --config patch.crates-io.parry3d.path=\"../parry\"" },
        { "build-commands-locked", true, "3 cargo commands," },
        { "build-command-continued-locked", true, "1 cargo command," },
        { "build-command-global-locked", true, "1 cargo command," },
        { "build-command-version-only", true, "1 cargo command," },
    };

    /// <summary>
    /// Rows <c>(layout, non-blank lines in the counted files, whether criterion (f) passes)</c>: the bound and one over
    /// it, in files of every counted kind alone, beside build outputs, packages and configuration that are not counted,
    /// and in C#, script and glue files beside Rust files that hold only blank lines (the shim not written).
    /// </summary>
    public static TheoryData<string, int, bool> LineCountCases => new()
    {
        { "across-kinds", LineBound, true },
        { "across-kinds", LineBound + 1, false },
        { "beside-outputs-and-config", LineBound, true },
        { "beside-outputs-and-config", LineBound + 1, false },
        { "rust-files-blank", LineBound, true },
        { "rust-files-blank", LineBound + 1, false },
    };

    /// <summary>
    /// FR-030 and research.md R12 ("It evaluates the criteria in the order (c), (b), (d), (f), (a), (e)").
    /// <c>committed-all-pass</c>: Given the committed repository, license results that block nothing on either target,
    /// and (a) and (e) evidence that passes, When the fit check is evaluated, Then <c>FitCheck.Order</c> and the result's
    /// criteria are c, b, d, f, a, e, each once and evaluated with evidence, and every one passes: (b), (d) and (f) on
    /// the committed manifest, shared files and adapter, (a) and (e) with exactly the input's evidence, and (f)'s evidence
    /// ending <c>; the shim is not written</c>, since the committed crate's only Rust file is empty (research.md R12).
    /// <c>copy-all-but-c-fail</c>: Given a copy whose manifest's version is not exact, whose <c>IVehicleEngine</c>
    /// file names <c>RapierEngineFactory</c>, whose adapter holds 1,501 more non-blank Rust lines, and (a) and (e)
    /// evidence that fails, with (c) passing, Then the criteria are still c, b, d, f, a, e, each evaluated, and the failed
    /// ones are exactly b, d, f, a, e in that order, (a) and (e) with the input's evidence, and (f)'s evidence, counting
    /// Rust lines, without that note.
    /// </summary>
    [Theory]
    [MemberData(nameof(OrderCases))]
    public void CriteriaRunInTheOrderCBDFAE(string row, string expectedFailures)
    {
        Assert.Equal(ExpectedOrder, FitCheckRunner.Order);

        FitCheckResult result;
        CriterionEvidence publishedInterfaces;
        CriterionEvidence builds;
        if (row == "committed-all-pass")
        {
            publishedInterfaces = PublishedInterfacesPass;
            builds = BuildsPass;
            result = FitCheckRunner.Evaluate(RepoPaths.Root, new FitCheckInput(Allowed, Allowed, publishedInterfaces, builds));
        }
        else
        {
            publishedInterfaces = PublishedInterfacesFail;
            builds = BuildsFail;
            using var copy = RapierRepositoryCopy.Create("fit-check-order");
            ReplaceOnce(Path.Combine(NativeIn(copy.Path), "Cargo.toml"), PinnedRequirement, "\"0.36.1\"");
            var engineInterface = RapierRepositoryCopy.Combine(copy.Path, "src/MmoEngine.SimCore/Vehicles/Engine/IVehicleEngine.cs");
            File.AppendAllText(engineInterface, "\n// see RapierEngineFactory\n", Utf8);
            WriteCode(Path.Combine(NativeIn(copy.Path), "src", "padding.rs"), "// padding", LineBound + 1, "\n", finalNewline: true);
            result = FitCheckRunner.Evaluate(copy.Path, new FitCheckInput(Allowed, Allowed, publishedInterfaces, builds));
        }

        Assert.Equal(ExpectedOrder, result.Criteria.Select(c => c.Criterion));
        foreach (var criterion in result.Criteria)
        {
            Assert.False(criterion.NotEvaluated, $"{row}: criterion ({criterion.Criterion}) was not evaluated, though (c) passed");
            Assert.False(string.IsNullOrWhiteSpace(criterion.Evidence), $"{row}: criterion ({criterion.Criterion}) has no evidence");
        }

        Assert.Equal(
            expectedFailures.Split(',', StringSplitOptions.RemoveEmptyEntries),
            result.Criteria.Where(c => !c.Passed).Select(c => c.Criterion));
        Assert.Equal(publishedInterfaces.Evidence, Criterion(result, "a").Evidence);
        Assert.Equal(builds.Evidence, Criterion(result, "e").Evidence);
        var lineCount = Criterion(result, "f").Evidence;
        Assert.True(
            lineCount.EndsWith(ShimNotWritten, StringComparison.Ordinal) == (row == "committed-all-pass"),
            $"{row}: criterion (f)'s evidence \"{lineCount}\" {(row == "committed-all-pass" ? "does not end" : "ends")} with \"{ShimNotWritten}\"");
    }

    /// <summary>
    /// FR-030 and research.md R12 ("A criterion that cannot be evaluated without linking a component that (c) rejected is
    /// recorded as fail with <c>notEvaluated: true</c> and a reason, never as a pass"). Given the committed repository and
    /// a license result blocking <c>foldhash 0.2.0</c> (<c>Zlib</c>) on the row's targets, with (a) and (e) evidence that
    /// passes, fails or is absent, When the fit check is evaluated, Then the criteria are c, b, d, f, a, e; (c) fails,
    /// evaluated, its evidence naming foldhash, 0.2.0, Zlib and each blocked target; (b), (d) and (f) are evaluated; and
    /// (a) and (e) each fail with <c>notEvaluated</c> true and a reason of their own, naming <c>(c)</c> and not the
    /// input's evidence, even when the input says they pass.
    /// </summary>
    [Theory]
    [MemberData(nameof(FailedLicenseCases))]
    public void ACriterionAfterAFailedCIsNotEvaluatedWithItsReason(string row, bool serverBlocked, bool browserBlocked, string evidence)
    {
        (CriterionEvidence? publishedInterfaces, CriterionEvidence? builds) = evidence switch
        {
            "passing" => (PublishedInterfacesPass, BuildsPass),
            "failing" => (PublishedInterfacesFail, BuildsFail),
            "none" => ((CriterionEvidence?)null, (CriterionEvidence?)null),
            _ => throw new ArgumentOutOfRangeException(nameof(evidence), evidence, "Unknown evidence."),
        };
        var input = new FitCheckInput(
            serverBlocked ? FoldhashBlocked : Allowed,
            browserBlocked ? FoldhashBlocked : Allowed,
            publishedInterfaces,
            builds);

        var result = FitCheckRunner.Evaluate(RepoPaths.Root, input);

        Assert.Equal(ExpectedOrder, result.Criteria.Select(c => c.Criterion));
        var license = Criterion(result, "c");
        Assert.False(license.Passed, $"{row}: criterion (c) passed with foldhash blocked");
        Assert.False(license.NotEvaluated, $"{row}: criterion (c) is the license scan and is always evaluated");
        foreach (var named in new[] { "foldhash", "0.2.0", "Zlib" })
        {
            Assert.True(license.Evidence.Contains(named, StringComparison.Ordinal), $"{row}: criterion (c)'s evidence does not name {named}: \"{license.Evidence}\"");
        }

        foreach (var (target, blocked) in new[] { ("server", serverBlocked), ("browser", browserBlocked) })
        {
            Assert.True(
                !blocked || license.Evidence.Contains(target, StringComparison.Ordinal),
                $"{row}: criterion (c)'s evidence does not name the blocked {target} target: \"{license.Evidence}\"");
        }

        foreach (var letter in new[] { "b", "d", "f" })
        {
            Assert.False(Criterion(result, letter).NotEvaluated, $"{row}: criterion ({letter}) is static and is evaluated whatever (c) says");
        }

        foreach (var (letter, given) in new[] { ("a", publishedInterfaces), ("e", builds) })
        {
            var criterion = Criterion(result, letter);
            Assert.False(criterion.Passed, $"{row}: criterion ({letter}) passed although (c) failed");
            Assert.True(criterion.NotEvaluated, $"{row}: criterion ({letter}) is not marked notEvaluated although (c) failed");
            Assert.False(string.IsNullOrWhiteSpace(criterion.Evidence), $"{row}: criterion ({letter}) has no reason");
            Assert.True(criterion.Evidence.Contains("(c)", StringComparison.Ordinal), $"{row}: criterion ({letter})'s reason does not name (c): \"{criterion.Evidence}\"");
            Assert.True(
                given is null || !criterion.Evidence.Contains(given.Evidence, StringComparison.Ordinal),
                $"{row}: criterion ({letter}) took the input's evidence \"{given?.Evidence}\" though it was not evaluated");
        }
    }

    /// <summary>
    /// contracts/selection-report.md#fit-check: "A criterion is not evaluated ... when its evidence was not collected ((a)
    /// or (e) with (c) passing and no evidence in the input) ...; a criterion not evaluated is always a fail, never a
    /// pass". Given the committed repository, license results that block nothing on either target, and the row's (a) and
    /// (e) evidence, When the fit check is evaluated, Then the criteria are c, b, d, f, a, e with (c), (b), (d) and (f)
    /// passing, evaluated; a criterion whose evidence was not collected, is empty or is only white space (even with a
    /// passing verdict) fails with <c>notEvaluated</c> true and a reason saying no evidence was collected, which does not
    /// name <c>(c)</c>, since (c) passed; and a criterion with evidence takes the input's verdict and evidence, evaluated.
    /// </summary>
    [Theory]
    [MemberData(nameof(UncollectedEvidenceCases))]
    public void ACriterionWithNoCollectedEvidenceIsNotEvaluated(string row, string publishedInterfacesKind, string buildsKind)
    {
        var publishedInterfaces = Evidence(publishedInterfacesKind, PublishedInterfacesPass, PublishedInterfacesFail);
        var builds = Evidence(buildsKind, BuildsPass, BuildsFail);

        var result = FitCheckRunner.Evaluate(RepoPaths.Root, new FitCheckInput(Allowed, Allowed, publishedInterfaces, builds));

        Assert.Equal(ExpectedOrder, result.Criteria.Select(c => c.Criterion));
        foreach (var letter in new[] { "c", "b", "d", "f" })
        {
            var criterion = Criterion(result, letter);
            Assert.True(criterion.Passed && !criterion.NotEvaluated, $"{row}: criterion ({letter}) did not pass evaluated on the committed repository: \"{criterion.Evidence}\"");
        }

        foreach (var (letter, kind, given) in new[] { ("a", publishedInterfacesKind, publishedInterfaces), ("e", buildsKind, builds) })
        {
            var criterion = Criterion(result, letter);
            if (kind is "none" or "empty" or "blank")
            {
                Assert.False(criterion.Passed, $"{row}: criterion ({letter}) passed with {kind} evidence");
                Assert.True(criterion.NotEvaluated, $"{row}: criterion ({letter}) with {kind} evidence is not marked notEvaluated");
                Assert.True(criterion.Evidence.Contains("no evidence", StringComparison.Ordinal), $"{row}: criterion ({letter})'s reason does not say no evidence was collected: \"{criterion.Evidence}\"");
                Assert.False(criterion.Evidence.Contains("(c)", StringComparison.Ordinal), $"{row}: criterion ({letter})'s reason names (c), which passed: \"{criterion.Evidence}\"");
            }
            else
            {
                Assert.False(criterion.NotEvaluated, $"{row}: criterion ({letter}) with {kind} evidence was not evaluated");
                Assert.Equal(given!.Passed, criterion.Passed);
                Assert.Equal(given.Evidence, criterion.Evidence);
            }
        }
    }

    /// <summary>
    /// contracts/selection-report.md#fit-check, criterion (b): "the manifest: an exact <c>=</c> version,
    /// <c>enhanced-determinism</c> on, <c>simd8</c> off, no <c>[patch]</c> or <c>[replace]</c>, a <c>Cargo.lock</c> with a
    /// checksum per crate, and every build command with <c>--locked</c>". Given Rapier's committed <c>native/</c> folder,
    /// read-only, or a temporary copy of it changed by the row's mutation, When criterion (b) is evaluated, Then the
    /// committed folder and an unchanged copy pass, and so does a copy with <c>[ dependencies ]</c> spaced,
    /// <c>rapier3d</c>'s entry as dotted keys with a multi-line feature list, its version a literal string
    /// (<c>'=0.36.1'</c>), its whole entry in literal strings beside a table whose literal strings hold quotes, <c>#</c>,
    /// brackets and braces, a <c>[features]</c> table turning on a feature of <c>rapier3d</c> that is not SIMD, or whose
    /// build script passes
    /// <c>--locked</c> to every cargo command (three commands; or one command continued over lines, one with
    /// <c>--locked</c> before its subcommand, or one beside <c>cargo --version</c> and <c>cargo version</c>, which print
    /// and are not counted: the evidence counts the commands). Each of these fails, the evidence naming it: a requirement
    /// that is not an exact <c>=</c> version of all three parts (caret, tilde, range, partial), the determinism feature
    /// replaced, <c>simd8</c> added, also a SIMD feature as a literal string (<c>'simd-stable'</c>) or with a TOML escape
    /// (<c>"simd8"</c>), turned on through the manifest's own <c>[features]</c> table, or in a second
    /// <c>rapier3d</c> entry under a <c>[target.….dependencies]</c> table; a <c>[patch.crates-io]</c> section, also spaced,
    /// quoted, with an escaped key, set as a dotted key at the manifest's root, or after a literal string holding a
    /// <c>"</c>, a bracket and a brace; a multi-line string, or a string with an escape TOML does not have, which it
    /// cannot read; a <c>[replace]</c> section; a header it cannot read; a crate's
    /// <c>.cargo/config.toml</c> with a <c>[patch]</c> section or a source's <c>replace-with</c>, or its
    /// <c>.cargo/config</c> with <c>paths</c>; <c>rapier3d</c>'s lock entry without its checksum, or <c>parry3d</c>'s
    /// without its source and checksum (a path crate); no lock file; and a build script's cargo command without
    /// <c>--locked</c>, written plainly, after <c>cd … &amp;&amp;</c>, in a subshell, after a global option, after a quoted
    /// environment assignment, <c>time</c> or <c>env</c>, as <c>"$CARGO"</c>, with <c>--locked</c> only in a comment, as
    /// the second command of a line, as an alias, or with no subcommand; or one that is locked but passes a
    /// <c>--config</c> that patches a crate. Every result is criterion <c>"b"</c>, evaluated; a failing row's evidence
    /// holds the message of the rule it breaks and none of the pass sentence, and a passing row's is the pass sentence,
    /// ending, with no build script (the committed manifest-only crate), in <see cref="ManifestCriterion.NoBuildCommand"/>.
    /// </summary>
    [Theory]
    [MemberData(nameof(ManifestCases))]
    public void CriterionBChecksTheManifest(string mutation, bool passes, string evidenceNames)
    {
        CriterionResult result;
        if (mutation == "committed")
        {
            result = ManifestCriterion.Evaluate(RepoPaths.Combine(RapierRepositoryCopy.NativeDirectory.Split('/')));
        }
        else
        {
            using var copy = TempDirectories.Create("fit-check-manifest");
            RapierRepositoryCopy.CopyTree(RepoPaths.Root, RapierRepositoryCopy.NativeDirectory, copy.Path);
            var native = NativeIn(copy.Path);
            var manifest = Path.Combine(native, "Cargo.toml");
            var lockFile = Path.Combine(native, "Cargo.lock");
            var buildScript = Path.Combine(native, "build.sh");
            switch (mutation)
            {
                case "unchanged-copy":
                    break;
                case "version-caret":
                    ReplaceOnce(manifest, PinnedRequirement, "\"0.36.1\"");
                    break;
                case "version-tilde":
                    ReplaceOnce(manifest, PinnedRequirement, "\"~0.36.1\"");
                    break;
                case "version-range":
                    ReplaceOnce(manifest, PinnedRequirement, "\">=0.36.1\"");
                    break;
                case "version-partial":
                    ReplaceOnce(manifest, PinnedRequirement, "\"=0.36\"");
                    break;
                case "enhanced-determinism-off":
                    ReplaceOnce(manifest, DeterminismFeature, "\"serde-serialize\"");
                    break;
                case "simd8-on":
                    ReplaceOnce(manifest, DeterminismFeature, DeterminismFeature + ", \"simd8\"");
                    break;
                case "simd-literal-on":
                    ReplaceOnce(manifest, DeterminismFeature, DeterminismFeature + ", 'simd-stable'");
                    break;
                case "simd-escaped-on":
                    ReplaceOnce(manifest, DeterminismFeature, DeterminismFeature + ", \"\\u0073imd8\"");
                    break;
                case "simd-via-features-table":
                    File.AppendAllText(manifest, "\n[features]\ndefault = [\"rapier3d/simd-stable\"]\n", Utf8);
                    break;
                case "simd-via-target-dependency":
                    File.AppendAllText(
                        manifest,
                        "\n[target.'cfg(target_arch = \"wasm32\")'.dependencies]\nrapier3d = { version = \"=0.36.1\", features = [\"enhanced-determinism\", \"simd-stable\"] }\n",
                        Utf8);
                    break;
                case "literal-quote-before-patch":
                    File.AppendAllText(manifest, "\n[package.metadata.notes]\nquote = ['\"[{', 'x']\n\n[patch.crates-io]\nparry3d = { path = '../parry' }\n", Utf8);
                    break;
                case "multi-line-string":
                    File.AppendAllText(manifest, "\n[package.metadata.notes]\ntext = '''\n[dependencies]\n'''\n", Utf8);
                    break;
                case "escape-toml-lacks":
                    ReplaceOnce(manifest, DeterminismFeature, DeterminismFeature + ", \"\\q\"");
                    break;
                case "version-literal":
                    ReplaceOnce(manifest, PinnedRequirement, "'=0.36.1'");
                    break;
                case "literal-strings-throughout":
                    ReplaceLine(
                        manifest,
                        "rapier3d = ",
                        "rapier3d = { version = '=0.36.1', 'default-features' = false, features = ['dim3', 'f32', \"std\", 'enhanced-determinism'] } # a '#', \"quotes\" and [brackets]\n\n[package.metadata.notes]\nmarks = ['\"', '#', '[', \"'\", '{']");
                    break;
                case "features-table-without-simd":
                    File.AppendAllText(manifest, "\n[features]\ndefault = [\"rapier3d/serde-serialize\"]\n", Utf8);
                    break;
                case "spaced-dependencies-header":
                    ReplaceOnce(manifest, "[dependencies]", "[ dependencies ]");
                    break;
                case "dotted-dependency-keys":
                    ReplaceLine(
                        manifest,
                        "rapier3d = ",
                        "rapier3d.version = \"=0.36.1\"\nrapier3d.default-features = false\nrapier3d . \"features\" = [\n    \"dim3\",\n    \"f32\",\n    \"std\",\n    \"enhanced-determinism\", # determinism\n]");
                    break;
                case "patch-section":
                    File.AppendAllText(manifest, "\n[patch.crates-io]\nparry3d = { path = \"../parry\" }\n", Utf8);
                    break;
                case "spaced-patch-header":
                    File.AppendAllText(manifest, "\n[ patch . crates-io ]\nparry3d = { path = \"../parry\" }\n", Utf8);
                    break;
                case "quoted-patch-header":
                    File.AppendAllText(manifest, "\n[\"patch\".'crates-io']\nparry3d = { path = \"../parry\" }\n", Utf8);
                    break;
                case "escaped-patch-header":
                    File.AppendAllText(manifest, "\n[\"\\u0070atch\".crates-io]\nparry3d = { path = \"../parry\" }\n", Utf8);
                    break;
                case "root-dotted-patch":
                    File.WriteAllText(manifest, "patch.crates-io.parry3d = { path = \"../parry\" }\n" + File.ReadAllText(manifest, Utf8), Utf8);
                    break;
                case "replace-section":
                    File.AppendAllText(manifest, "\n[replace]\n\"parry3d:0.31.1\" = { path = \"../parry\" }\n", Utf8);
                    break;
                case "unreadable-header":
                    File.AppendAllText(manifest, "\n[patch.crates-io\nparry3d = { path = \"../parry\" }\n", Utf8);
                    break;
                case "config-patch":
                    WriteConfig(native, ".cargo/config.toml", "[patch.crates-io]\nparry3d = { path = \"../parry\" }\n");
                    break;
                case "config-source-replaced":
                    WriteConfig(native, ".cargo/config.toml", "[source.crates-io]\nreplace-with = \"vendored\"\n\n[source.vendored]\ndirectory = \"vendor\"\n");
                    break;
                case "config-paths":
                    WriteConfig(native, ".cargo/config", "paths = [\"../parry\"]\n");
                    break;
                case "lock-path-crate":
                    MakePathCrate(lockFile, "parry3d");
                    break;
                case "lock-checksum-missing":
                    RemoveChecksum(lockFile, "rapier3d");
                    break;
                case "lock-missing":
                    File.Delete(lockFile);
                    break;
                case "build-command-unlocked":
                    File.WriteAllText(
                        buildScript,
                        "#!/usr/bin/env bash\nset -euo pipefail\ncargo fetch --locked\ncargo build --release --target x86_64-unknown-linux-gnu\n",
                        Utf8);
                    break;
                case "build-commands-locked":
                    File.WriteAllText(
                        buildScript,
                        "#!/usr/bin/env bash\nset -euo pipefail\ncargo fetch --locked\ncargo build --release --locked --target x86_64-unknown-linux-gnu\ncargo build --release --locked --target wasm32-unknown-unknown\n",
                        Utf8);
                    break;
                case "build-command-after-cd":
                    WriteScript(buildScript, "cd \"$(dirname \"$0\")\" && cargo build --release");
                    break;
                case "build-command-in-subshell":
                    WriteScript(buildScript, "( cd . && cargo build --release )");
                    break;
                case "build-command-global-option-first":
                    WriteScript(buildScript, "cargo --verbose --color never build --release");
                    break;
                case "build-command-quoted-env":
                    WriteScript(buildScript, "RUSTFLAGS=\"-C opt-level=3\" cargo build --release");
                    break;
                case "build-command-timed":
                    WriteScript(buildScript, "time cargo build --release");
                    break;
                case "build-command-env":
                    WriteScript(buildScript, "env CARGO_TERM_COLOR=never ~/.cargo/bin/cargo build --release");
                    break;
                case "build-command-variable":
                    WriteScript(buildScript, "\"$CARGO\" build --release");
                    break;
                case "build-command-locked-in-comment":
                    WriteScript(buildScript, "cargo build --release # --locked");
                    break;
                case "build-command-second-unlocked":
                    WriteScript(buildScript, "cargo fetch --locked && cargo build --release");
                    break;
                case "build-command-alias":
                    WriteScript(buildScript, "cargo b --release");
                    break;
                case "build-command-no-subcommand":
                    WriteScript(buildScript, "cargo -v");
                    break;
                case "build-command-config-patch":
                    WriteScript(buildScript, "cargo build --locked --config 'patch.crates-io.parry3d.path=\"../parry\"'");
                    break;
                case "build-command-continued-locked":
                    WriteScript(buildScript, "cargo build \\\n  --release \\\n  --locked");
                    break;
                case "build-command-global-locked":
                    WriteScript(buildScript, "cargo +1.97.0 --locked build --release 2>&1");
                    break;
                case "build-command-version-only":
                    WriteScript(buildScript, "cargo --version\ncargo version\ncargo fetch --locked");
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(mutation), mutation, "Unknown mutation.");
            }

            result = ManifestCriterion.Evaluate(native);
        }

        Assert.Equal("b", result.Criterion);
        Assert.False(result.NotEvaluated, $"{mutation}: criterion (b) reads the manifest and is always evaluated");
        Assert.False(string.IsNullOrWhiteSpace(result.Evidence), $"{mutation}: criterion (b) has no evidence");
        Assert.True(result.Passed == passes, $"{mutation}: criterion (b) {(result.Passed ? "passed" : "failed")}, expected to {(passes ? "pass" : "fail")}: \"{result.Evidence}\"");
        Assert.True(result.Evidence.Contains(evidenceNames, StringComparison.Ordinal), $"{mutation}: criterion (b)'s evidence does not name {evidenceNames}: \"{result.Evidence}\"");
        Assert.True(
            result.Evidence.Contains(PassingManifestEvidence, StringComparison.Ordinal) == passes,
            $"{mutation}: criterion (b)'s evidence {(passes ? "is not" : "holds")} the pass sentence: \"{result.Evidence}\"");
    }

    /// <summary>
    /// contracts/selection-report.md#fit-check, criterion (f): "the non-blank lines of
    /// <c>src/MmoEngine.SimCore.Vehicles.Rapier/**</c> (C#, Rust, scripts, glue), at most 1,500". Given a temporary
    /// adapter folder whose C#, Rust, script and glue files hold the row's number of non-blank lines between blank and
    /// white-space-only ones (one file with CRLF endings, one without a final line feed), alone or beside build outputs,
    /// packages, manifests, a lock file, a project file and a document of 2,000 non-blank lines each, or with its Rust
    /// files holding only blank and white-space-only lines and the row's lines in its C#, script and glue files, When the
    /// lines are counted and criterion (f) is evaluated, Then the count is exactly the row's, and the criterion,
    /// <c>"f"</c>, evaluated, passes at 1,500 and fails at 1,501, its evidence naming the count, and ending
    /// <c>; the shim is not written</c> exactly when no Rust file holds a non-blank line (research.md R12: "the evidence
    /// says the shim is not written").
    /// </summary>
    [Theory]
    [MemberData(nameof(LineCountCases))]
    public void CriterionFCountsNonBlankLines(string layout, int nonBlankLines, bool passes)
    {
        using var adapter = TempDirectories.Create("fit-check-lines");
        var counted = new (string Path, string Prefix, string NewLine, bool FinalNewline)[]
        {
            ("RapierEngine.cs", "    _ = body;", "\n", true),
            ("RapierSettings.cs", "// settings", "\r\n", true),
            ("native/src/lib.rs", "pub fn f() {}", "\n", false),
            ("native/build.rs", "fn main() {}", "\n", true),
            ("native/build.sh", "cargo build --locked", "\n", true),
            ("native/glue/rapier-glue.mjs", "export const x = 1;", "\n", true),
        };
        var rustBlank = layout == "rust-files-blank";
        var written = rustBlank ? counted.Where(file => !file.Path.EndsWith(".rs", StringComparison.Ordinal)).ToArray() : counted;
        var remaining = nonBlankLines;
        for (var i = 0; i < written.Length; i++)
        {
            var lines = i == written.Length - 1 ? remaining : nonBlankLines / written.Length;
            remaining -= lines;
            WriteCode(adapter.Combine(written[i].Path.Split('/')), written[i].Prefix, lines, written[i].NewLine, written[i].FinalNewline);
        }

        switch (layout)
        {
            case "across-kinds":
                break;
            case "rust-files-blank":
                Directory.CreateDirectory(adapter.Combine("native", "src"));
                File.WriteAllText(adapter.Combine("native", "src", "lib.rs"), string.Empty, Utf8);
                File.WriteAllText(adapter.Combine("native", "build.rs"), "\n \t \r\n\n", Utf8);
                break;
            case "beside-outputs-and-config":
                foreach (var notCounted in new[]
                {
                    "bin/Release/net10.0/Generated.cs",
                    "obj/Release/net10.0/MmoEngine.SimCore.Vehicles.Rapier.AssemblyInfo.cs",
                    "native/target/release/build/out.rs",
                    "native/glue/node_modules/dependency/index.mjs",
                    "native/Cargo.toml",
                    "native/Cargo.lock",
                    "native/rust-toolchain.toml",
                    "MmoEngine.SimCore.Vehicles.Rapier.csproj",
                    "README.md",
                })
                {
                    WriteCode(adapter.Combine(notCounted.Split('/')), "not = \"counted\"", 2000, "\n", finalNewline: true);
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(layout), layout, "Unknown layout.");
        }

        var count = LineCountCriterion.Count(adapter.Path);
        var result = LineCountCriterion.Evaluate(adapter.Path);

        Assert.Equal(nonBlankLines, count);
        Assert.Equal("f", result.Criterion);
        Assert.False(result.NotEvaluated, $"{layout}: criterion (f) counts files and is always evaluated");
        Assert.True(result.Passed == passes, $"{layout}: criterion (f) {(result.Passed ? "passed" : "failed")} at {nonBlankLines} lines, expected to {(passes ? "pass" : "fail")}: \"{result.Evidence}\"");
        var plain = nonBlankLines.ToString(CultureInfo.InvariantCulture);
        var grouped = nonBlankLines.ToString("N0", CultureInfo.InvariantCulture);
        Assert.True(
            result.Evidence.Contains(plain, StringComparison.Ordinal) || result.Evidence.Contains(grouped, StringComparison.Ordinal),
            $"{layout}: criterion (f)'s evidence does not name the count {plain}: \"{result.Evidence}\"");
        Assert.True(
            result.Evidence.EndsWith(ShimNotWritten, StringComparison.Ordinal) == rustBlank,
            $"{layout}: criterion (f)'s evidence \"{result.Evidence}\" {(rustBlank ? "does not end" : "ends")} with \"{ShimNotWritten}\", though {(rustBlank ? "no" : "a")} Rust file holds a non-blank line");
    }

    /// <summary>A row's evidence of <paramref name="kind"/>: none, empty, white space only (with a passing verdict), or the passing or failing one.</summary>
    private static CriterionEvidence? Evidence(string kind, CriterionEvidence passing, CriterionEvidence failing) => kind switch
    {
        "none" => null,
        "empty" => new CriterionEvidence(true, string.Empty),
        "blank" => new CriterionEvidence(true, " \t "),
        "passing" => passing,
        "failing" => failing,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown evidence."),
    };

    /// <summary>The result's one criterion <paramref name="letter"/>.</summary>
    private static CriterionResult Criterion(FitCheckResult result, string letter)
    {
        var matching = result.Criteria.Where(c => c.Criterion == letter).ToArray();
        Assert.True(matching.Length == 1, $"the result holds {matching.Length} criteria ({letter}), not 1");
        return matching[0];
    }

    /// <summary>Rapier's <c>native/</c> folder under a copy's root.</summary>
    private static string NativeIn(string root) => RapierRepositoryCopy.Combine(root, RapierRepositoryCopy.NativeDirectory);

    /// <summary>Replaces the one occurrence of <paramref name="oldText"/> in the file at <paramref name="path"/>.</summary>
    private static void ReplaceOnce(string path, string oldText, string newText)
    {
        var text = File.ReadAllText(path, Utf8);
        var at = text.IndexOf(oldText, StringComparison.Ordinal);
        Assert.True(
            at >= 0 && text.IndexOf(oldText, at + oldText.Length, StringComparison.Ordinal) < 0,
            $"{path} must hold {oldText} exactly once for the mutation");
        File.WriteAllText(path, string.Concat(text.AsSpan(0, at), newText, text.AsSpan(at + oldText.Length)), Utf8);
    }

    /// <summary>Removes the <c>checksum</c> line of the one <c>[[package]]</c> entry of <paramref name="crate"/> in a Cargo lock file.</summary>
    private static void RemoveChecksum(string lockFile, string crate)
    {
        var entries = File.ReadAllText(lockFile, Utf8).Split("[[package]]");
        var named = $"name = \"{crate}\"";
        var matching = Enumerable.Range(0, entries.Length)
            .Where(i => entries[i].Split('\n').Any(line => line.TrimEnd('\r') == named))
            .ToArray();
        Assert.True(matching.Length == 1, $"{lockFile} holds {matching.Length} entries for {crate}, not 1");
        var lines = entries[matching[0]].Split('\n');
        var checksums = lines.Count(line => line.StartsWith("checksum = ", StringComparison.Ordinal));
        Assert.True(checksums == 1, $"{lockFile}'s entry for {crate} holds {checksums} checksum lines, not 1");
        entries[matching[0]] = string.Join('\n', lines.Where(line => !line.StartsWith("checksum = ", StringComparison.Ordinal)));
        File.WriteAllText(lockFile, string.Join("[[package]]", entries), Utf8);
    }

    /// <summary>Replaces the one line of the file at <paramref name="path"/> that starts with <paramref name="start"/>.</summary>
    private static void ReplaceLine(string path, string start, string replacement)
    {
        var lines = File.ReadAllText(path, Utf8).Split('\n');
        var matching = Enumerable.Range(0, lines.Length).Where(i => lines[i].StartsWith(start, StringComparison.Ordinal)).ToArray();
        Assert.True(matching.Length == 1, $"{path} holds {matching.Length} lines starting \"{start}\", not 1");
        lines[matching[0]] = replacement;
        File.WriteAllText(path, string.Join('\n', lines), Utf8);
    }

    /// <summary>Writes a build script: the shebang, <c>set -euo pipefail</c>, then <paramref name="commands"/> from line 3.</summary>
    private static void WriteScript(string path, string commands) =>
        File.WriteAllText(path, "#!/usr/bin/env bash\nset -euo pipefail\n" + commands + "\n", Utf8);

    /// <summary>Writes the crate's Cargo config file <paramref name="relative"/> (under <paramref name="native"/>).</summary>
    private static void WriteConfig(string native, string relative, string text)
    {
        var path = Path.Combine([native, .. relative.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, Utf8);
    }

    /// <summary>
    /// Makes <paramref name="crate"/>'s one lock entry a path crate's, as a path <c>[patch]</c> leaves it: its
    /// <c>source</c> and <c>checksum</c> lines removed.
    /// </summary>
    private static void MakePathCrate(string lockFile, string crate)
    {
        var entries = File.ReadAllText(lockFile, Utf8).Split("[[package]]");
        var named = $"name = \"{crate}\"";
        var matching = Enumerable.Range(0, entries.Length)
            .Where(i => entries[i].Split('\n').Any(line => line.TrimEnd('\r') == named))
            .ToArray();
        Assert.True(matching.Length == 1, $"{lockFile} holds {matching.Length} entries for {crate}, not 1");
        var lines = entries[matching[0]].Split('\n');
        Assert.Equal(2, lines.Count(line => line.StartsWith("source = ", StringComparison.Ordinal) || line.StartsWith("checksum = ", StringComparison.Ordinal)));
        entries[matching[0]] = string.Join('\n', lines.Where(line => !line.StartsWith("source = ", StringComparison.Ordinal) && !line.StartsWith("checksum = ", StringComparison.Ordinal)));
        File.WriteAllText(lockFile, string.Join("[[package]]", entries), Utf8);
    }

    /// <summary>
    /// Writes <paramref name="nonBlank"/> numbered non-blank lines starting with <paramref name="prefix"/>, with an empty
    /// line after every third and a white-space-only line after every fifth, separated by <paramref name="newLine"/>.
    /// </summary>
    private static void WriteCode(string path, string prefix, int nonBlank, string newLine, bool finalNewline)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var text = new StringBuilder();
        for (var i = 1; i <= nonBlank; i++)
        {
            text.Append(prefix).Append(" // ").Append(i.ToString(CultureInfo.InvariantCulture));
            if (i < nonBlank || finalNewline)
            {
                text.Append(newLine);
            }

            if (i < nonBlank && i % 3 == 0)
            {
                text.Append(newLine);
            }

            if (i < nonBlank && i % 5 == 0)
            {
                text.Append(" \t  ").Append(newLine);
            }
        }

        File.WriteAllText(path, text.ToString(), Utf8);
    }
}
