using DataValidation.Core.Configuration;
using DataValidation.Core.Logging;
using Serilog;

namespace SalesDW.Generator
{
    public class SerilogLogging
    {
        public static async Task<string> InitializeLoggingAsync()
        {
            var settings = SettingsLoader.Load();
            var runId = $"{DateTime.Now:yyyyMMdd_HHmmss}_{settings.Run.RunName}";
            var logPath = Path.Combine(settings.Reporting.OutputFolder, $"run_{runId}.log");

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Debug()
                .Enrich.WithProperty("RunId", runId)
                .WriteTo.Console(outputTemplate:
                    "{Timestamp:HH:mm:ss} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
                .WriteTo.File(logPath, outputTemplate:
                    "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
                .CreateLogger();

            await Logger.InitAsync(runId);

            Log.Information("Run {RunId} started | mode {Mode} | seed {Seed}",
                runId, settings.Run.RandomMode, settings.Run.Seed);

            return runId;
        }
    }
}