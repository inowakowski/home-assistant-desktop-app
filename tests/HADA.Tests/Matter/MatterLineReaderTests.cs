using HADA.Engine.Matter;

namespace HADA.Tests.Matter;

public sealed class MatterLineReaderTests
{
    [Theory]
    [InlineData("", new string[0])]
    [InlineData("a\nbb\n", new[] { "a", "bb" })]
    [InlineData("a\r\n\nb\n", new[] { "a", "", "b" })]
    [InlineData("whole\nnot ended", new[] { "whole" })]
    public async Task Lines_are_read_one_after_another(string text, string[] expected) =>
        Assert.Equal(expected, await ReadAllAsync(new MatterLineReader(new StringReader(text))));

    [Fact]
    public async Task A_line_may_be_longer_than_what_is_read_at_once()
    {
        var lines = new[] { new string('a', 10_000), "b", new string('c', 4096), new string('d', 4095) };

        Assert.Equal(lines, await ReadAllAsync(new MatterLineReader(new StringReader(string.Join('\n', lines) + "\n"))));
    }

    [Fact]
    public async Task A_line_without_end_is_given_up_on()
    {
        var reader = new MatterLineReader(new EndlessReader(), maxLength: 100_000);

        await Assert.ThrowsAsync<IOException>(reader.ReadLineAsync);
    }

    private static async Task<List<string>> ReadAllAsync(MatterLineReader reader)
    {
        var lines = new List<string>();
        while (await reader.ReadLineAsync() is { } line)
        {
            lines.Add(line);
        }

        return lines;
    }

    private sealed class EndlessReader : TextReader
    {
        public override int Read(char[] buffer, int index, int count)
        {
            Array.Fill(buffer, 'x', index, count);
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            buffer.Span.Fill('x');
            return ValueTask.FromResult(buffer.Length);
        }
    }
}
