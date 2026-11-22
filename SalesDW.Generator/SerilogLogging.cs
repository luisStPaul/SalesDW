using DataValidation.Core.Configuration;
using DataValidation.Core.Logging;
using Serilog;
using Serilog.Filters;

namespace SalesDW.Generator
{
    public class SerilogLogging
    {
        public static async Task<string> InitializeLoggingAsync()
        {
            const string DefectTag = "DefectSpec";

            var settings = SettingsLoader.Load();
            var runId = $"{DateTime.Now:yyyyMMdd_HHmmss}_{settings.Run.RunName}";
            var logPath = Path.Combine(settings.Reporting.OutputFolder, $"run_{runId}.log");
            var defectSpecificationsPath = Path.Combine(settings.Reporting.OutputFolder, $"DefectSpecifications_{runId}.json");

            ////Log.Logger = new LoggerConfiguration()
            ////    .MinimumLevel.Debug()
            ////    .Enrich.WithProperty("RunId", runId)
            ////    .WriteTo.Console(outputTemplate:
            ////        "{Timestamp:HH:mm:ss} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            ////    .WriteTo.File(logPath, outputTemplate:
            ////        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            ////    .WriteTo.File(defectSpecificationsPath, outputTemplate:
            ////        "{Message:lj}{NewLine}{Exception}")
            ////    .CreateLogger();

            Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.WithProperty("RunId", runId)

            // Regular output: everything EXCEPT defect specs
            .WriteTo.Logger(lc => lc
                .Filter.ByExcluding(Matching.WithProperty(DefectTag))
                .WriteTo.Console(outputTemplate:
                    "{Timestamp:HH:mm:ss} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
                .WriteTo.File(logPath, outputTemplate:
                    "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}"))

            // Defect file: ONLY defect specs
            .WriteTo.Logger(lc => lc
                .Filter.ByIncludingOnly(Matching.WithProperty(DefectTag))
                .WriteTo.File(defectSpecificationsPath, outputTemplate:
                    "{Message:lj}{NewLine}{Exception}"))

            .CreateLogger();

            await Logger.InitAsync(runId);

            Log.Information("Run {RunId} started | mode {Mode} | seed {Seed}",
                runId, settings.Run.RandomMode, settings.Run.Seed);

            return runId;
        }
    }
}