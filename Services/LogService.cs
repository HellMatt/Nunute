using System.Text;

namespace Nunute.Services;

public class LogService
{
    private readonly object _lock = new();
    private readonly StringBuilder _buffer = new();

    public event Action<string>? LineAdded;

    public void Info(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        lock (_lock)
        {
            _buffer.AppendLine(line);
        }
        LineAdded?.Invoke(line);
    }

    public string GetAllText()
    {
        lock (_lock)
        {
            return _buffer.ToString();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _buffer.Clear();
        }
    }
}
