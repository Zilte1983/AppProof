using System.Diagnostics;
using System.Text;

namespace AppProof.Services;

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<string>? onOutputLine = null,
        bool killOnCancel = true,
        CancellationToken cancellationToken = default);
}

public sealed class ProcessRunner : IProcessRunner
{
    public async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<string>? onOutputLine = null,
        bool killOnCancel = true,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };

        var stdoutBuilder = new StringBuilder();
        var stderrBuilder = new StringBuilder();
        var stdoutLock = new object();
        var stderrLock = new object();

        var stdoutTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderrTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                stdoutTcs.TrySetResult(true);
                return;
            }

            lock (stdoutLock)
            {
                stdoutBuilder.AppendLine(e.Data);
            }

            var cleaned = WinGetOutputParser.CleanSingleLine(e.Data);
            if (!string.IsNullOrWhiteSpace(cleaned))
            {
                onOutputLine?.Invoke(cleaned);
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                stderrTcs.TrySetResult(true);
                return;
            }

            lock (stderrLock)
            {
                stderrBuilder.AppendLine(e.Data);
            }

            var cleaned = WinGetOutputParser.CleanSingleLine(e.Data);
            if (!string.IsNullOrWhiteSpace(cleaned))
            {
                onOutputLine?.Invoke($"[stderr] {cleaned}");
            }
        };

        process.Start();
        try
        {
            // Close stdin immediately so child tools (e.g. WinGet on Windows 10) can never hang waiting for interactive input.
            process.StandardInput.Close();
        }
        catch
        {
            // Ignore if the process exited immediately before stdin could be closed.
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var registration = cancellationToken.Register(() =>
        {
            if (!killOnCancel)
            {
                return;
            }

            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore race conditions when process already exited.
            }
        });

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (killOnCancel)
        {
            throw;
        }

        await Task.WhenAll(stdoutTcs.Task, stderrTcs.Task).ConfigureAwait(false);

        string stdout;
        string stderr;
        lock (stdoutLock) stdout = stdoutBuilder.ToString();
        lock (stderrLock) stderr = stderrBuilder.ToString();

        return new ProcessResult(process.ExitCode, stdout, stderr);
    }
}
