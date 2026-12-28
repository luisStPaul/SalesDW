// NuGet packages:
//   Microsoft.Extensions.Configuration.Json
//   Microsoft.Extensions.Configuration.Binder
//   Microsoft.Extensions.Configuration.EnvironmentVariables
//   Microsoft.Data.SqlClient
//
// In the .csproj, make sure the JSON file is copied next to the binaries:
//   <ItemGroup>
//     <None Update="validationsettings*.json" CopyToOutputDirectory="PreserveNewest" />
//   </ItemGroup>

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DataValidation.Core.Configuration
{

    // =====================================================================
    // LOADER - call once at initialization
    // =====================================================================
    public static class SettingsLoader
    {
        /// <summary>
        /// Load order (later sources override earlier ones):
        ///   1. validationsettings.json
        ///   2. validationsettings.{environment}.json   (optional, e.g. "ci")
        ///   3. environment variables, e.g. Validation__Run__Seed=999
        /// Unknown keys (typos) and invalid values fail fast with a clear message.
        /// </summary>

        public const string RootSection = "Validation";

        /// <summary>Builds the raw configuration: JSON + optional environment file + environment variables.</summary>
        public static IConfigurationRoot BuildConfiguration(string? environment = null)
        {
            environment ??= Environment.GetEnvironmentVariable("VALIDATION_ENVIRONMENT");

            var builder = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("validationsettings.json", optional: false, reloadOnChange: false);

            if (!string.IsNullOrWhiteSpace(environment))
                builder.AddJsonFile($"validationsettings.{environment}.json", optional: true);

            return builder.AddEnvironmentVariables().Build();
        }

        /// <summary>Binds the whole "Validation" section and validates it.</summary>
        public static ValidationSettings Bind(IConfiguration config)
        {
            var settings = config.GetSection(RootSection)
                                 .Get<ValidationSettings>(o => o.ErrorOnUnknownConfiguration = true)
                           ?? throw new InvalidOperationException(
                                  $"Section '{RootSection}' is missing from validationsettings.json.");

            var temp = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });

            var errors = settings.Validate();
            if (errors.Count > 0)
                throw new InvalidOperationException(
                    "Invalid validation settings:" + Environment.NewLine +
                    string.Join(Environment.NewLine, errors.Select(e => " - " + e)));

            return settings;
        }

        public static ValidationSettings Load(string? environment = null) =>
            Bind(BuildConfiguration(environment));

    }

    // =====================================================================
    // SETTINGS CLASSES (property names match the JSON keys)
    // =====================================================================
    public enum RandomMode { Deterministic, Random }

    public sealed class ValidationSettings
    {
        public RunSettings Run { get; set; } = new();

        public ConnectionSettings Connections { get; set; } = new();

        public BaselineSettings Baseline { get; set; } = new();

        public TimestampSettings Timestamps { get; set; } = new();

        public ComparisonSettings Comparison { get; set; } = new();

        public IncrementalLoadSettings IncrementalLoad { get; set; } = new();

        public ReportingSettings Reporting { get; set; } = new();

        public DefectSpecifications DefectSpecifications { get; set; } = new();

        public WarehouseOptions WarehouseOptions { get; set; } = new();

        public List<string> Validate()
        {
            var errors = new List<string>();

            var defectCount = DefectSpecifications.DefectSpecs.Count;

            // Verify that the Results database is never the same as the Source or Target:
            var resultsDb = new SqlConnectionStringBuilder(Connections.Results).InitialCatalog;
            foreach (var (name, cs) in new[] { ("Source", Connections.Source), ("Target", Connections.Target) })
            {
                var db = new SqlConnectionStringBuilder(cs).InitialCatalog;
                if (string.Equals(db, resultsDb, StringComparison.OrdinalIgnoreCase))
                    errors.Add($"Connections.Results must not be the same database as Connections.{name} ('{db}').");
            }

            // --- Run / safety ---
            if (Run.AllowedDatabases.Count == 0)
                errors.Add("Run.AllowedDatabases must list at least one database.");

            CheckConnection("Connections.Source", Connections.Source, errors);
            CheckConnection("Connections.Target", Connections.Target, errors);

            // --- Timestamps ---
            if (Timestamps.BusinessHoursStart >= Timestamps.BusinessHoursEnd)
                errors.Add("Timestamps.BusinessHoursStart must be earlier than BusinessHoursEnd.");
            if (Timestamps.Precision is < 0 or > 7)
                errors.Add("Timestamps.Precision must be between 0 and 7.");
            if (Timestamps.CreatedAt.WebOrderPercent is < 0 or > 100)
                errors.Add("Timestamps.CreatedAt.WebOrderPercent must be between 0 and 100.");
            Timestamps.CreatedAt.WebDelaySeconds.Validate("Timestamps.CreatedAt.WebDelaySeconds", errors);
            Timestamps.CreatedAt.ImportDelayHours.Validate("Timestamps.CreatedAt.ImportDelayHours", errors);
            Timestamps.ModifiedAt.AfterShippedHours.Validate("Timestamps.ModifiedAt.AfterShippedHours", errors);

            // --- Comparison ---
            if (Comparison.NumericTolerance < 0)
                errors.Add("Comparison.NumericTolerance cannot be negative.");
            if (Comparison.TimestampToleranceMs < 0)
                errors.Add("Comparison.TimestampToleranceMs cannot be negative.");

            // --- Incremental load ---
            if (IncrementalLoad.Enabled)
            {
                IncrementalLoad.RowsModifiedAfterWatermark.Validate("IncrementalLoad.RowsModifiedAfterWatermark", errors);
                IncrementalLoad.RowsAtExactWatermark.Validate("IncrementalLoad.RowsAtExactWatermark", errors);
            }

            return errors;
        }

        // Safety: refuse to run against a database that isn't explicitly allowed
        private void CheckConnection(string path, string connectionString, List<string> errors)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                errors.Add($"{path} is empty.");
                return;
            }
            try
            {
                var db = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
                if (!Run.AllowedDatabases.Contains(db, StringComparer.OrdinalIgnoreCase))
                    errors.Add($"{path} points to database '{db}', which is not in Run.AllowedDatabases.");
            }
            catch (Exception ex)
            {
                errors.Add($"{path} is not a valid connection string: {ex.Message}");
            }
        }
    }

    public sealed class RunSettings
    {
        private int? _effectiveSeed;

        public string RunName { get; set; } = "default";

        public RandomMode RandomMode { get; set; } = RandomMode.Deterministic;

        public int Seed { get; set; } = 12345;

        public bool DryRun { get; set; }

        public int Iterations { get; set; } = 1;

        public List<string> AllowedDatabases { get; set; } = new();

        // The seed this run actually uses. Resolved on first access, then fixed for the run.
        public int EffectiveSeed => _effectiveSeed ??= RandomMode switch
        {
            RandomMode.Deterministic => Seed,
            RandomMode.Random => Random.Shared.Next(),
            _ => throw new InvalidOperationException($"Unknown RandomMode: {RandomMode}")
        };
    }

    public sealed class ConnectionSettings
    {
        public string Master { get; set; } = "";

        public string Source { get; set; } = "";

        public string Target { get; set; } = "";

        public string Results { get; set; } = "";

        public string PostgreSqlConn { get; set; } = "";

        public int CommandTimeoutSeconds { get; set; } = 120;
    }

    public sealed class BaselineSettings
    {
        public string TableSuffix { get; set; } = "_Baseline";
        public bool RecreateOnStart { get; set; } = true;
        public List<string> Tables { get; set; } = new();
    }

    public sealed class TimestampSettings
    {
        public bool AddTimeOfDayToOrderDate { get; set; } = true;
        public TimeSpan BusinessHoursStart { get; set; } = new(8, 0, 0);
        public TimeSpan BusinessHoursEnd { get; set; } = new(20, 0, 0);
        public int Precision { get; set; } = 3;
        public bool AuditColumnsInUtc { get; set; } = true;
        public int LocalUtcOffsetHours { get; set; } = -6;
        public CreatedAtSettings CreatedAt { get; set; } = new();
        public ModifiedAtSettings ModifiedAt { get; set; } = new();
    }

    public sealed class WarehouseOptions
    {
        private static readonly Regex ValidIdentifier = new(@"^[A-Za-z_][A-Za-z0-9_]*$");

        private const string DataBaseName = "Northwind";

        public string SourceSchema { get; set; } = "src";

        public string TargetSchema { get; set; } = "tgt";

        public string FactTable { get; set; } = "FactOrderLine";

        public string SourceTable => DataBaseName + "." + SourceSchema + "." + FactTable;   // Northwind.src.FactOrderLine

        public string TargetTable => DataBaseName + "." + TargetSchema + "." + FactTable;   // Northwind.tgt.FactOrderLine

        public string QualifiedSourceTable => Qualify(SourceTable);   // [Northwind].[src].[FactOrderLine]

        public string QualifiedTargetTable => Qualify(TargetTable);    // [Northwind].[tgt].[FactOrderLine]

        public static string Qualify(string qualifiedName)
        {
            var parts = qualifiedName.Split('.')
                                     .Select(p => p.Trim().Trim('[', ']'))
                                     .ToArray();

            if (parts.Length is < 1 or > 3 || parts.Any(p => !ValidIdentifier.IsMatch(p)))
                throw new ArgumentException($"Invalid identifier: {qualifiedName}");

            return string.Join(".", parts.Select(p => $"[{p}]"));
        }


        public static string GetSchema(string qualifiedName)
        {
            var parts = qualifiedName.Split('.');
            if (parts.Length < 2)
                throw new ArgumentException($"Not a schema-qualified name: {qualifiedName}");

            return parts[^2].Trim('[', ']');   // [src].[FactOrderLine] -> "src"
        }
    }

    public sealed class CreatedAtSettings
    {
        public double WebOrderPercent { get; set; } = 85;
        public IntRange WebDelaySeconds { get; set; } = new() { Min = 1, Max = 300 };
        public IntRange ImportDelayHours { get; set; } = new() { Min = 2, Max = 72 };
    }

    public sealed class ModifiedAtSettings
    {
        public bool UnshippedEqualsCreatedAt { get; set; } = true;
        public IntRange AfterShippedHours { get; set; } = new() { Min = 0, Max = 48 };
    }

    /// <summary>"How many rows": exactly one of Count or Percent.</summary>
    public class AmountSpec
    {
        public bool Enabled { get; set; }
        public int? Count { get; set; }
        public double? Percent { get; set; }

        /// <summary>Number of rows to affect, given the table's row count.</summary>
        public int Resolve(int totalRows)
        {
            if (!Enabled) return 0;
            var rows = Count ?? (int)Math.Ceiling(totalRows * (Percent ?? 0) / 100.0);
            return Math.Clamp(rows, 0, totalRows);
        }

        public void Validate(string path, List<string> errors)
        {
            if (!Enabled) return;
            if (Count.HasValue == Percent.HasValue)
                errors.Add($"{path}: set exactly one of Count or Percent.");
            if (Count is < 0)
                errors.Add($"{path}.Count cannot be negative.");
            if (Percent is < 0 or > 100)
                errors.Add($"{path}.Percent must be between 0 and 100.");
        }
    }

    public sealed class DefectSpecification
    {
        public string Type { get; set; } = "MissingRows";

        public string? Column { get; set; }               // affected column (if applicable)

        public int Count { get; set; } = 0;            // exact rows (wins over Percent)
    }

    public sealed class DefectSpecifications
    {
        public bool Enabled { get; set; }

        public List<DefectSpecification> DefectSpecs { get; set; } = new();

        /// <summary>
        /// Clones a baseline list of DefectSpecifications (preserving Type and Column)
        /// and assigns a new random Count within [minValue, maxValue] to each entry.
        /// </summary>
        public static List<DefectSpecification> GenerateRandomFromTemplate(
            IEnumerable<DefectSpecification> templateSpecs,
            Random rng,
            int minValue,
            int maxValue)
        {
            if (templateSpecs is null)
                throw new ArgumentNullException(nameof(templateSpecs));
            if (minValue > maxValue)
                throw new ArgumentException("minValue cannot be greater than maxValue.");

            return templateSpecs
                .Select(spec => new DefectSpecification
                {
                    Type = spec.Type,
                    Column = spec.Column,
                    Count = rng.Next(minValue, maxValue + 1)
                })
                .ToList();
        }

        /// <summary>
        /// Sums the Counts of two DefectSpecification lists matching on both Type and Column.
        /// </summary>
        public static List<DefectSpecification> MergeDefectCounts(
            IEnumerable<DefectSpecification>? first,
            IEnumerable<DefectSpecification>? second)
        {
            var combined = (first ?? Enumerable.Empty<DefectSpecification>())
                .Concat(second ?? Enumerable.Empty<DefectSpecification>());

            return combined
                .GroupBy(d => (
                    Type: d.Type.Trim().ToUpperInvariant(),
                    Column: d.Column?.Trim()
                ))
                .Select(group => new DefectSpecification
                {
                    Type = group.First().Type,
                    Column = group.First().Column,
                    Count = group.Sum(d => d.Count)
                })
                .ToList();
        }

    }

    public enum DefectType
    {
        MissingRows,
        DuplicateRows,
        ExtraRows,
        NumericDrift,
        Rounding,
        Truncation,
        StringFormat,
        DateShift, ColumnSwap,
        UnexpectedNull,
        DefaultSubstitution,
        OrphanedChild,
        WrongLookup,
        RuleViolation
    }

    public sealed class IntRange
    {
        public int Min { get; set; }
        public int Max { get; set; }

        public void Validate(string path, List<string> errors)
        {
            if (Min > Max) errors.Add($"{path}: Min ({Min}) is greater than Max ({Max}).");
        }
    }

    public sealed class ComparisonSettings
    {
        public bool CaseSensitive { get; set; } = true;
        public bool TrimStrings { get; set; }
        public decimal NumericTolerance { get; set; }
        public int TimestampToleranceMs { get; set; }
        public bool TreatNullAndEmptyAsEqual { get; set; }
        public int MaxMismatchesToReport { get; set; } = 100;
    }

    public sealed class IncrementalLoadSettings
    {
        public bool Enabled { get; set; }
        public string WatermarkColumn { get; set; } = "ModifiedAt";
        public AmountSpec RowsModifiedAfterWatermark { get; set; } = new();
        public AmountSpec RowsAtExactWatermark { get; set; } = new();
    }

    public sealed class ReportingSettings
    {
        public string LogTable { get; set; } = "dbo.ValidationLog";
        public string OutputFolder { get; set; } = "TestResults";
        public bool FailOnAnyFailure { get; set; } = true;
    }
}

////// =====================================================================
////// RANDOMNESS - one switch for C# and SQL
////// =====================================================================
////public sealed class RandomSource
////{
////    private readonly RunSettings _run;
////    public RandomSource(RunSettings run) => _run = run;

////    /// <summary>C#-side random generator (seeded when Deterministic).</summary>
////    public Random CreateRandom() =>
////        _run.RandomMode == RandomMode.Deterministic ? new Random(_run.Seed) : new Random();

////    /// <summary>
////    /// SQL expression returning a non-negative BIGINT "random" number per row.
////    ///   Deterministic: same value for the same key + salt + seed on every run.
////    ///   Random:        NEWID-based, different every run.
////    /// keyExpression comes from your code (e.g. "b.OrderID"), never from user input.
////    /// salt distinguishes uses, so CreatedAt and ModifiedAt don't get the same number.
////    /// </summary>
////    public string SqlRandom(string keyExpression, string salt) =>
////        _run.RandomMode == RandomMode.Deterministic
////            ? $"ABS(CAST(CHECKSUM({_run.Seed}, N'{salt.Replace("'", "''")}', {keyExpression}) AS BIGINT))"
////            : "ABS(CAST(CHECKSUM(NEWID()) AS BIGINT))";
////}

// =====================================================================
// USAGE EXAMPLE (NUnit): load once for the whole test run
// =====================================================================
// [SetUpFixture]
// public class GlobalSetup
// {
//     public static ValidationSettings Settings { get; private set; } = null!;
//     public static RandomSource Random { get; private set; } = null!;
//
//     [OneTimeSetUp]
//     public void LoadSettings()
//     {
//         Settings = SettingsLoader.Load();          // throws with a list of every config error
//         Random   = new RandomSource(Settings.Run);
//         TestContext.Progress.WriteLine(
//             $"Run '{Settings.Run.RunName}', mode {Settings.Run.RandomMode}, seed {Settings.Run.Seed}");
//     }
// }
//
// Then, in BackfillCreatedAt:
//   var rnd = GlobalSetup.Random.SqlRandom("b.CustomerID", "CreatedAt");
//   ... DATEADD(SECOND, -(1 + {rnd} % @maxSeconds), ...)
