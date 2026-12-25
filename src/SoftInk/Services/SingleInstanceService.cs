using System.IO;
using System.IO.Pipes;
using System.Text;

namespace SoftInk.Services;

/// <summary>
/// Ensures a single SoftInk instance per user session and forwards secondary launch attempts
/// over a local named pipe to immediately surface and focus the existing window.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = "SoftInk_SingleInstance_Mutex_9F42A";
    private const string PipeName = "SoftInk_Wakeup_Pipe_v1";

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    public bool IsPrimaryInstance { get; }
    public event Action? WakeupRequested;

    public SingleInstanceService()
    {
        _mutex = new Mutex(true, MutexName, out var createdNew);
        IsPrimaryInstance = createdNew;
    }

    /// <summary>
    /// Called by a secondary process to wake the already-running SoftInk window.
    /// </summary>
    public static void SignalRunningInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(800);
            var bytes = Encoding.UTF8.GetBytes("WAKE");
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
        }
        catch
        {
            // Ignore if primary instance is shutting down
        }
    }

    public void StartListening()
    {
        if (!IsPrimaryInstance) return;

        _ = Task.Run(async () =>
        {
            var token = _cts.Token;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(token);

                    var buf = new byte[32];
                    var read = await server.ReadAsync(buf.AsMemory(0, buf.Length), token);
                    var msg = Encoding.UTF8.GetString(buf, 0, read).Trim();
                    if (msg.Equals("WAKE", StringComparison.OrdinalIgnoreCase))
                    {
                        WakeupRequested?.Invoke();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(250, token);
                }
            }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();

        if (IsPrimaryInstance)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _mutex.Dispose();
    }
}
