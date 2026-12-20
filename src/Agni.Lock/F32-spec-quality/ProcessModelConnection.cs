using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Agni.Lock;

public sealed class ProcessModelConnection : IModelConnection
{
    public static readonly TimeSpan DefaultTimeLimit = TimeSpan.FromSeconds(120);

    private const int MaxBufferedOutputChars = 65536;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _fileName;

    private readonly IReadOnlyList<string> _arguments;

    private readonly TimeSpan _timeLimit;

    public ProcessModelConnection(string name, string programPath, TimeSpan? timeLimit = null)
        : this(name, programPath, [], timeLimit)
    {
    }

    public ProcessModelConnection(
        string name,
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan? timeLimit = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(arguments);

        string trimmedName = name.Trim();
        if (trimmedName.Length == 0)
        {
            throw new ArgumentException("The connection name cannot be empty.", nameof(name));
        }

        TimeSpan effectiveLimit = timeLimit ?? DefaultTimeLimit;
        if (effectiveLimit <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeLimit), "The time limit must be greater than zero.");
        }

        Name = trimmedName;
        _fileName = fileName.Trim();
        _arguments = [.. arguments];
        _timeLimit = effectiveLimit;
    }

    public string Name { get; }

    public TimeSpan TimeLimit => _timeLimit;

    public async Task<string> AskAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (_fileName.Length == 0)
        {
            throw new ModelConnectionException($"Model connection '{Name}' has no program configured.");
        }

        byte[] payload = ModelRequestJson.SerializeUtf8(request);

        var startInfo = new ProcessStartInfo(_fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };
        foreach (string argument in _arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new ModelConnectionException($"Model connection '{Name}' could not start the program.");
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            throw new ModelConnectionException($"Model connection '{Name}' could not start the program.");
        }

        using var timeoutSource = new CancellationTokenSource(_timeLimit);
        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
        CancellationToken callToken = linkedSource.Token;

        Task writeTask = WriteRequestAsync(process, payload, callToken);
        Task<string> outputTask = ReadBoundedOutputAsync(process.StandardOutput, callToken);
        Task errorTask = DrainAsync(process.StandardError, callToken);

        try
        {
            await Task.WhenAll(writeTask, outputTask, errorTask, process.WaitForExitAsync(callToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            StopProcess(process);
            ObserveTasks(writeTask, outputTask, errorTask);
            cancellationToken.ThrowIfCancellationRequested();
            throw new ModelConnectionException(FormatTimeoutMessage(Name, _timeLimit));
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or Win32Exception)
        {
            StopProcess(process);
            ObserveTasks(writeTask, outputTask, errorTask);
            throw new ModelConnectionException($"Model connection '{Name}' failed while communicating with the program.");
        }

        if (process.ExitCode != 0)
        {
            throw new ModelConnectionException(
                string.Create(CultureInfo.InvariantCulture, $"Model connection '{Name}' failed with exit code {process.ExitCode}."));
        }

        string rawOutput = await outputTask.ConfigureAwait(false);
        return rawOutput.ReplaceLineEndings("\n").TrimEnd('\n');
    }

    private static string FormatTimeoutMessage(string name, TimeSpan limit)
    {
        if (limit.TotalSeconds >= 1 && limit.TotalMilliseconds % 1000 == 0)
        {
            int seconds = (int)limit.TotalSeconds;
            return string.Create(CultureInfo.InvariantCulture, $"Model connection '{name}' went over its time limit of {seconds} seconds.");
        }

        int milliseconds = Math.Max(1, (int)Math.Round(limit.TotalMilliseconds));
        return string.Create(CultureInfo.InvariantCulture, $"Model connection '{name}' went over its time limit of {milliseconds} ms.");
    }

    private static async Task WriteRequestAsync(Process process, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await process.StandardInput.BaseStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
        }
        finally
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException)
            {
            }
        }
    }

    private static async Task<string> ReadBoundedOutputAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        char[] buffer = new char[1024];
        while (true)
        {
            int count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                return builder.ToString();
            }

            int remaining = MaxBufferedOutputChars - builder.Length;
            if (remaining > 0)
            {
                builder.Append(buffer, 0, Math.Min(count, remaining));
            }
        }
    }

    private static async Task DrainAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        char[] buffer = new char[1024];
        while (await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) > 0)
        {
        }
    }

    private static void StopProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
    }

    private static void ObserveTasks(params Task[] tasks)
    {
        foreach (Task task in tasks)
        {
            if (task.IsCompleted)
            {
                _ = task.Exception;
            }
            else
            {
                _ = task.ContinueWith(
                    static completed => _ = completed.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }
}

public static class ModelConnections
{
    public const string ModelAVariable = "AGNI_MODEL_A";

    public const string ModelBVariable = "AGNI_MODEL_B";

    public static IModelConnection? FromEnvironmentVariable(
        string variableName,
        Func<string, string?>? getEnvironmentVariable = null,
        TimeSpan? timeLimit = null)
    {
        ArgumentNullException.ThrowIfNull(variableName);
        Func<string, string?> reader = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        string? rawValue = reader(variableName);
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return null;
        }

        string programPath = rawValue.Trim();
        string connectionName = ConnectionNameFor(variableName, programPath);
        return new ProcessModelConnection(connectionName, programPath, timeLimit);
    }

    public static IModelConnection? FirstFromEnvironment(
        Func<string, string?>? getEnvironmentVariable = null,
        TimeSpan? timeLimit = null) =>
        FromEnvironmentVariable(ModelAVariable, getEnvironmentVariable, timeLimit)
        ?? FromEnvironmentVariable(ModelBVariable, getEnvironmentVariable, timeLimit);

    public static IReadOnlyList<IModelConnection> FromEnvironment(
        Func<string, string?>? getEnvironmentVariable = null,
        TimeSpan? timeLimit = null)
    {
        var connections = new List<IModelConnection>(2);
        if (FromEnvironmentVariable(ModelAVariable, getEnvironmentVariable, timeLimit) is { } first)
        {
            connections.Add(first);
        }

        if (FromEnvironmentVariable(ModelBVariable, getEnvironmentVariable, timeLimit) is { } second)
        {
            connections.Add(second);
        }

        return connections;
    }

    private static string ConnectionNameFor(string variableName, string programPath)
    {
        string trimmed = programPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string withoutExtension = Path.GetFileNameWithoutExtension(trimmed);
        if (!string.IsNullOrWhiteSpace(withoutExtension))
        {
            return withoutExtension;
        }

        string fileName = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(fileName) ? variableName : fileName;
    }
}
