using System.ComponentModel;
using System.Diagnostics;

namespace SalesDW.Generator
{
    public static class DockerHelper
    {
        public static async Task EnsureDockerRunningAsync(TimeSpan timeout)
        {
            if (await IsDockerRunningAsync()) return;

            StartDocker();

            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
                if (await IsDockerRunningAsync()) return;
            }
            throw new InvalidOperationException(
                $"Docker did not become available within {timeout.TotalSeconds} seconds.");
        }

        private static async Task<bool> IsDockerRunningAsync()
        {
            var psi = new ProcessStartInfo("docker", "info")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            Process? p;
            try { p = Process.Start(psi); }
            catch (Win32Exception) { return false; }   // docker CLI not installed / not on PATH

            if (p is not null)
            {
                using (p!)
                {
                    // Drain output so the process can't block on a full buffer
                    var stdout = p.StandardOutput.ReadToEndAsync();
                    var stderr = p.StandardError.ReadToEndAsync();
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    try
                    {
                        await p.WaitForExitAsync(cts.Token);
                        await Task.WhenAll(stdout, stderr);
                        return p.ExitCode == 0;
                    }
                    catch (OperationCanceledException)
                    {
                        p.Kill(entireProcessTree: true);       // daemon hanging during startup
                        return false;
                    }
                }
            }

            return false;
        }

        private static void StartDocker()
        {
            try
            {
                if (OperatingSystem.IsWindows())
                    Process.Start(new ProcessStartInfo(
                        @"C:\Users\luisy\AppData\Local\Programs\DockerDesktop\Docker Desktop.exe")
                    { UseShellExecute = true });
                else if (OperatingSystem.IsMacOS())
                    Process.Start("open", "-a Docker");
                else
                    Process.Start("systemctl", "start docker");   // needs root or sudo rights on Linux
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to start Docker.", ex);
            }
        }
    }
}
