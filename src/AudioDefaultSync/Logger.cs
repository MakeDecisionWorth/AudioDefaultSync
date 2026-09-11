using System.Text;

namespace AudioDefaultSync;

/// <summary>
/// Append-only text log with size-based rotation. Written from both the UI and
/// the COM worker thread, so every write takes the lock.
/// </summary>
internal sealed class Logger
{
    private const long MaxBytes = 1024 * 1024;

    private readonly object _gate = new();
    private readonly string _path;
    private readonly string _previousPath;

    public Logger(string path, string previousPath)
    {
        _path = path;
        _previousPath = previousPath;
        AppPaths.EnsureCreated();
    }

    public string Path => _path;

    public void Info(string message) => Write("INFO ", message);

    public void Warn(string message) => Write("WARN ", message);

    public void Error(string message) => Write("ERROR", message);

    public void Error(string message, Exception ex) =>
        Write("ERROR", $"{message}: {ex.GetType().Name}: {ex.Message} (0x{ex.HResult:X8})");

    private void Write(string level, string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}";

        lock (_gate)
        {
            try
            {
                Rotate();
                File.AppendAllText(_path, line, Encoding.UTF8);
            }
            catch (IOException)
            {
                // Logging must never take the app down.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Keeps roughly the last 2 MB: the live file plus one generation.</summary>
    private void Rotate()
    {
        var info = new FileInfo(_path);
        if (!info.Exists || info.Length < MaxBytes)
        {
            return;
        }

        if (File.Exists(_previousPath))
        {
            File.Delete(_previousPath);
        }

        File.Move(_path, _previousPath);
    }
}
