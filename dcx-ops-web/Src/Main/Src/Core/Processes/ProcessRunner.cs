using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Main.Core.Common;
using Main.Core.Streams;

namespace Main.Core.Processes;

public sealed class ProcessRunner(IToolResolver tools) : IProcessRunner
{
    /// <summary>
    /// How long to wait for the rest of the output once a program has ended. A background process it left behind
    /// keeps the pipe open, possibly forever, and must not keep the job running.
    /// </summary>
    private static readonly TimeSpan DrainTime = TimeSpan.FromSeconds(2);

    private static readonly string[] UsualBinDirs = ["/opt/homebrew/bin", "/usr/local/bin"];

    public Task<int> RunAsync(ProcessPipeline pipeline, IOutputWriter output, CancellationToken cancellationToken) =>
        RunAsync(pipeline, output, output, cancellationToken);

    public async Task<CapturedResult> CaptureAsync(ProcessSpec spec, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var stdOut = new MemoryOutputWriter();
        var stdErr = new MemoryOutputWriter();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(timeout);
        try
        {
            int exitCode = await RunAsync(spec, stdOut, stdErr, timer.Token);
            return new CapturedResult(exitCode, stdOut.ToString(), stdErr.ToString(), false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new CapturedResult(-1, stdOut.ToString(), stdErr.ToString(), true);
        }
    }

    public IOpenProgram Open(ProcessSpec spec) => new OpenProgram(Start(spec), spec);

    private async Task<int> RunAsync(ProcessPipeline pipeline, IOutputWriter stdOut, IOutputWriter stdErr, CancellationToken cancellationToken)
    {
        if (pipeline.Stages.Count == 0)
        {
            throw new ArgumentException("A pipeline needs at least one stage.", nameof(pipeline));
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Opened first: a missing input or an unwritable folder should fail before any program has started.
        await using Stream? input = OpenInput(pipeline);
        string? partFile = pipeline.OutputFile == null ? null : pipeline.OutputFile + ".part";
        Stream? outputFile = partFile == null ? null : OpenOutput(partFile, pipeline.GzipOutput);

        List<Process> processes = [];
        try
        {
            foreach (ProcessSpec stage in pipeline.Stages)
            {
                processes.Add(Start(stage));
            }

            // Ends early when moving data fails (disk full, broken gzip): the programs would wait forever.
            using var abort = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            List<Task> transfers = [Guard(FeedAsync(pipeline.Stages[0], input, processes[0]), abort)];
            for (int i = 0; i < processes.Count - 1; i++)
            {
                transfers.Add(Guard(PipeAsync(processes[i], processes[i + 1]), abort));
            }

            List<Task> logs = processes.Select(process => LogAsync(process.StandardError.BaseStream, stdErr)).ToList();
            Stream lastOutput = processes[^1].StandardOutput.BaseStream;
            if (outputFile == null)
            {
                logs.Add(LogAsync(lastOutput, stdOut));
            }
            else
            {
                transfers.Add(Guard(SaveAsync(lastOutput, outputFile), abort));
            }

            try
            {
                await Task.WhenAll(processes.Select(process => process.WaitForExitAsync(abort.Token)));
                await Task.WhenAll(transfers).WaitAsync(abort.Token);
            }
            catch (OperationCanceledException)
            {
                await ProcessTree.StopAsync(processes);
                await DrainAsync(logs);
                cancellationToken.ThrowIfCancellationRequested();
                await Task.WhenAll(transfers); // rethrows what went wrong
                throw;
            }

            if (!await DrainAsync(logs))
            {
                stdErr.WriteLine("[dcx-ops] The program has ended but left background processes running; their output is not followed.");
            }

            return processes.Select(process => process.ExitCode).LastOrDefault(code => code != 0);
        }
        finally
        {
            // Only reached with live programs when a later stage could not be started.
            await ProcessTree.StopAsync(processes);
            bool succeeded = processes.Count == pipeline.Stages.Count && processes.All(process => process.HasExited && process.ExitCode == 0);
            processes.ForEach(process => process.Dispose());

            if (outputFile != null)
            {
                await FinishOutputAsync(outputFile, partFile!, pipeline.OutputFile!, succeeded && !cancellationToken.IsCancellationRequested);
            }
        }
    }

    private Process Start(ProcessSpec spec)
    {
        string program = Path.IsPathFullyQualified(spec.Program) ? spec.Program : tools.Require(spec.Program);
        if (spec.WorkingDirectory != null && !Directory.Exists(spec.WorkingDirectory))
        {
            throw ApiException.BadRequest($"Folder does not exist: {spec.WorkingDirectory}");
        }

        var info = new ProcessStartInfo(program)
        {
            WorkingDirectory = spec.WorkingDirectory ?? "",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in spec.Args)
        {
            info.ArgumentList.Add(arg);
        }

        PrepareEnvironment(info.Environment, spec.Env);
        try
        {
            return Process.Start(info)!;
        }
        catch (Win32Exception e)
        {
            throw new InvalidOperationException($"Could not start {program}: {e.Message}", e);
        }
    }

    private static void PrepareEnvironment(IDictionary<string, string?> environment, IReadOnlyDictionary<string, string?> extra)
    {
        // The app's own .NET settings would leak into the projects' "dotnet run" and change their environment or port.
        foreach (string name in environment.Keys.Where(IsOwnSetting).ToList())
        {
            environment.Remove(name);
        }

        if (!OperatingSystem.IsWindows())
        {
            string[] path = (environment.TryGetValue("PATH", out string? value) ? value ?? "" : "").Split(':');
            environment["PATH"] = string.Join(':', path.Concat(UsualBinDirs.Except(path)).Where(dir => dir.Length > 0));
        }

        foreach ((string name, string? value) in extra)
        {
            if (value == null)
            {
                environment.Remove(name);
            }
            else
            {
                environment[name] = value;
            }
        }
    }

    private static bool IsOwnSetting(string name) =>
        name.StartsWith("ASPNETCORE_") || name.StartsWith("DCX_OPS_") || name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)
        || name is "DOTNET_ENVIRONMENT" or "DOTNET_LAUNCH_PROFILE" or "DOTNET_HOST_PATH";

    private static Stream? OpenInput(ProcessPipeline pipeline)
    {
        if (pipeline.InputFile == null)
        {
            return null;
        }

        Stream file = File.OpenRead(pipeline.InputFile);
        if (pipeline.InputProgress != null)
        {
            file = new ProgressStream(file, pipeline.InputProgress);
        }

        return pipeline.GunzipInput ? new GZipStream(file, CompressionMode.Decompress) : file;
    }

    private static Stream OpenOutput(string path, bool gzip)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        FileStream file = File.Create(path);
        return gzip ? new GZipStream(file, CompressionLevel.Optimal) : file;
    }

    private static async Task FinishOutputAsync(Stream output, string partFile, string finalFile, bool succeeded)
    {
        try
        {
            await output.DisposeAsync(); // flushes: may still fail on a full disk
        }
        catch
        {
            File.Delete(partFile);
            throw;
        }

        if (succeeded)
        {
            File.Move(partFile, finalFile, overwrite: true);
        }
        else
        {
            File.Delete(partFile);
        }
    }

    private static async Task Guard(Task transfer, CancellationTokenSource abort)
    {
        try
        {
            await transfer;
        }
        catch
        {
            await abort.CancelAsync();
            throw;
        }
    }

    private static async Task FeedAsync(ProcessSpec spec, Stream? input, Process process)
    {
        if (spec.StdinText != null)
        {
            await CopyAsync(new MemoryStream(Encoding.UTF8.GetBytes(spec.StdinText)), process.StandardInput.BaseStream);
        }

        if (input != null)
        {
            await CopyAsync(input, process.StandardInput.BaseStream);
        }

        CloseInput(process);
    }

    private static async Task PipeAsync(Process from, Process to)
    {
        if (!await CopyAsync(from.StandardOutput.BaseStream, to.StandardInput.BaseStream))
        {
            // The reader is gone. Closing our end tells the writer, as in a shell pipe.
            from.StandardOutput.Close();
        }

        CloseInput(to);
    }

    /// <summary>False when the receiving program stopped reading; its exit code tells whether that was a problem.</summary>
    private static async Task<bool> CopyAsync(Stream source, Stream target)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int count;
            while ((count = await source.ReadAsync(buffer)) > 0)
            {
                try
                {
                    await target.WriteAsync(buffer.AsMemory(0, count));
                    await target.FlushAsync();
                }
                catch (IOException)
                {
                    return false;
                }
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void CloseInput(Process process)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // already gone
        }
    }

    private static Task SaveAsync(Stream source, Stream file) => source.CopyToAsync(file);

    private static async Task LogAsync(Stream source, IOutputWriter output)
    {
        byte[] buffer = new byte[16 * 1024];
        try
        {
            int count;
            while ((count = await source.ReadAsync(buffer)) > 0)
            {
                output.Write(buffer.AsSpan(0, count));
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The process was disposed while something it left behind still held the pipe.
        }
    }

    private static async Task<bool> DrainAsync(IEnumerable<Task> logs)
    {
        try
        {
            await Task.WhenAll(logs).WaitAsync(DrainTime);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private sealed class OpenProgram : IOpenProgram
    {
        private static readonly TimeSpan EndTime = TimeSpan.FromSeconds(1);

        private readonly Process _process;
        private readonly MemoryOutputWriter _errors = new();
        private readonly Task _errorLog;

        public OpenProgram(Process process, ProcessSpec spec)
        {
            _process = process;
            _errorLog = LogAsync(process.StandardError.BaseStream, _errors);
            if (spec.StdinText != null)
            {
                process.StandardInput.BaseStream.Write(Encoding.UTF8.GetBytes(spec.StdinText));
                process.StandardInput.BaseStream.Flush();
            }
        }

        public Stream Input => _process.StandardInput.BaseStream;
        public Stream Output => _process.StandardOutput.BaseStream;
        public string ErrorText => _errors.ToString();

        public async Task<int?> WaitAsync(TimeSpan time)
        {
            try
            {
                await _process.WaitForExitAsync().WaitAsync(time);
                await DrainAsync([_errorLog]);
                return _process.ExitCode;
            }
            catch (TimeoutException)
            {
                return null;
            }
        }

        public async ValueTask DisposeAsync()
        {
            CloseInput(_process);
            if (await WaitAsync(EndTime) == null)
            {
                await ProcessTree.StopAsync([_process]);
            }

            _process.Dispose();
        }
    }
}
