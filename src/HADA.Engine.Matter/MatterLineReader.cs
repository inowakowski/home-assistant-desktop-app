using System.Text;

namespace HADA.Engine.Matter;

/// <summary>
/// Reads lines of a limited length. The bridge listens on the network and the service may be SYSTEM: if someone took
/// the bridge over, it must not be able to make the service hold on to ever more of what it says.
/// </summary>
public sealed class MatterLineReader(TextReader reader, int maxLength = MatterLineReader.MaxLength)
{
    /// <summary>The longest message is what the bridge wants remembered, some kilobytes for each app.</summary>
    public const int MaxLength = 1024 * 1024;

    private readonly char[] _buffer = new char[4096];
    private readonly StringBuilder _line = new();
    private int _start;
    private int _end;

    /// <summary>The next line; <see langword="null"/> at the end. A last line that was not ended is none.</summary>
    /// <exception cref="IOException">The line is longer than any message.</exception>
    public async Task<string?> ReadLineAsync()
    {
        _line.Clear();
        while (true)
        {
            var length = Array.IndexOf(_buffer, '\n', _start, _end - _start) - _start;
            var isWhole = length >= 0;
            if (!isWhole)
            {
                length = _end - _start;
            }

            if (_line.Length + length > maxLength)
            {
                throw new IOException("The Matter bridge said more in one line than any message has.");
            }

            _line.Append(_buffer, _start, length);
            _start += isWhole ? length + 1 : length;
            if (isWhole)
            {
                return _line.ToString().TrimEnd('\r');
            }

            (_start, _end) = (0, await reader.ReadAsync(_buffer).ConfigureAwait(false));
            if (_end == 0)
            {
                return null;
            }
        }
    }
}
