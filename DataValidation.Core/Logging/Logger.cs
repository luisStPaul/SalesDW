using DataValidation.Core.Configuration;
using DataValidation.Core.Data;
using Microsoft.Data.SqlClient;
using static DataValidation.Core.Data.SqlModels;

namespace DataValidation.Core.Logging
{
    public static class Logger
    {
        private static readonly ValidationSettings validationSettings = SettingsLoader.Load();
        private static readonly RunContext run = RunContext.Start(validationSettings.Run.RunName, validationSettings.Reporting.OutputFolder);
        private static string? _runId;

        /// <summary>The current run's ID. Available after Init().</summary>
        public static string RunId =>
            _runId ?? throw new InvalidOperationException("Logger.Init(runId) must be called first.");

        public static bool IsInitialized => _runId is not null;

        public static async Task InitAsync(string runId)
        {
            var settings = SettingsLoader.Load();
            var connectionFactory = new SqlConnection(settings.Connections.Results);

            if (string.IsNullOrWhiteSpace(runId))
                throw new ArgumentException("runId cannot be empty.", nameof(runId));

            if (_runId is not null && _runId != runId)
                throw new InvalidOperationException(
                    $"Logger is already initialized for run '{_runId}'; cannot switch to '{runId}'.");

            _runId = runId;

            await DbExecutor.ExecuteAsync(
                    () => new SqlConnection(settings.Connections.Results),
                    //connectionFactory,
                    new SqlStep("Register run",
                    "INSERT INTO dbo.ValidationRun (RunId, RunName, RandomMode, Seed, LogFile) " +
                    "VALUES (@id, @name, @mode, @seed, @log);",
                    new Dictionary<string, object?>
                    {
                        ["@id"] = runId,
                        ["@name"] = settings.Run.RunName,
                        ["@mode"] = settings.Run.RandomMode.ToString(),
                        ["@seed"] = settings.Run.RandomMode == RandomMode.Deterministic ? settings.Run.Seed : null,
                        ["@log"] = Path.GetFullPath(run.LogPath)
                    }));
        }

        public static async Task CloseRunAsync(RunStatus finalStatus)
        {
            await DbExecutor.ExecuteAsync(
                () => new SqlConnection(validationSettings.Connections.Results),
                new SqlStep("Close run",
                "UPDATE dbo.ValidationRun SET FinishedAt = SYSUTCDATETIME(), Status = @status WHERE RunId = @id;",
                new Dictionary<string, object?>
                {
                    ["@id"] = _runId,
                    ["@status"] = finalStatus.ToString().ToUpperInvariant()   // "COMPLETED", "PASSED", ...
                }));
        }
    }
}
