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
    internal const int MaxCapturedOutputChars = 2_000_000;
    internal static TimeSpan PipeDrainTimeout { get; set; } = TimeSpan.FromSeconds(5);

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
            try
            {
                if (e.Data is null)
                {
                    stdoutTcs.TrySetResult(true);
                    return;
                }

                if (string.IsNullOrWhiteSpace(e.Data))
                {
                    AppendCappedLine(stdoutBuilder, stdoutLock, string.Empty);
                    return;
                }

                var cleaned = WinGetOutputParser.CleanSingleLine(e.Data);
                if (string.IsNullOrWhiteSpace(cleaned))
                {
                    // Skip pure spinner or progress-bar fragments so multi-GB downloads never exhaust memory.
                    return;
                }

                AppendCappedLine(stdoutBuilder, stdoutLock, cleaned);
                onOutputLine?.Invoke(cleaned);
            }
            catch
            {
                // Never allow a ThreadPool output callback exception to tear down the process.
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            try
            {
                if (e.Data is null)
                {
                    stderrTcs.TrySetResult(true);
                    return;
                }

                if (string.IsNullOrWhiteSpace(e.Data))
                {
                    AppendCappedLine(stderrBuilder, stderrLock, string.Empty);
                    return;
                }

                var cleaned = WinGetOutputParser.CleanSingleLine(e.Data);
                if (string.IsNullOrWhiteSpace(cleaned))
                {
                    return;
                }

                AppendCappedLine(stderrBuilder, stderrLock, cleaned);
                onOutputLine?.Invoke($"[stderr] {cleaned}");
            }
            catch
            {
                // Never allow a ThreadPool error callback exception to tear down the process.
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

        await process.WaitForExitAsync(killOnCancel ? cancellationToken : CancellationToken.None).ConfigureAwait(false);

        // Drain stdout/stderr with a bounded grace period so child installers that inherit handles can never hang forever.
        var drainTask = Task.WhenAll(stdoutTcs.Task, stderrTcs.Task);
        if (!drainTask.IsCompleted)
        {
            var completed = await Task.WhenAny(drainTask, Task.Delay(PipeDrainTimeout)).ConfigureAwait(false);
            if (completed != drainTask)
            {
                try
                {
                    process.CancelOutputRead();
                }
                catch
                {
                    // Ignore if already closed.
                }

                try
                {
                    process.CancelErrorRead();
                }
                catch
                {
                    // Ignore if already closed.
                }
            }
        }

        string stdout;
        string stderr;
        lock (stdoutLock) stdout = stdoutBuilder.ToString();
        lock (stderrLock) stderr = stderrBuilder.ToString();

        return new ProcessResult(process.ExitCode, stdout, stderr);
    }

    internal static void AppendCappedLine(StringBuilder builder, object syncLock, string line)
    {
        lock (syncLock)
        {
            builder.AppendLine(line);
            if (builder.Length > MaxCapturedOutputChars)
            {
                builder.Remove(0, builder.Length - MaxCapturedOutputChars);
            }
        }
    }
}
