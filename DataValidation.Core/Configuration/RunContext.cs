using System.Text.RegularExpressions;

namespace DataValidation.Core.Configuration
{
    public sealed class RunContext
    {
        public string RunId { get; }
        public string RunName { get; }
        public DateTime StartedAt { get; }   // UTC
        public string LogPath { get; }

        private RunContext(string runName, string outputFolder)
        {
            StartedAt = DateTime.UtcNow;
            RunName = runName;

            var safeName = Regex.Replace(runName, @"[^A-Za-z0-9_-]", "-");   // safe for file names
            var suffix = Guid.NewGuid().ToString("N")[..6];                // avoids collisions
            RunId = $"{StartedAt:yyyyMMdd_HHmmss}_{safeName}_{suffix}";

            Directory.CreateDirectory(outputFolder);
            LogPath = Path.GetFullPath(Path.Combine(outputFolder, $"run_{RunId}.log"));
        }

        public static RunContext Start(string runName, string outputFolder) =>
            new(runName, outputFolder);
    }
}
