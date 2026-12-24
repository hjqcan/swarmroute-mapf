using SwarmRoute.Simulation.Application;
using Xunit;

namespace SwarmRoute.Simulation.Tests;

/// <summary>
/// Unit tests for the MovingAI benchmark map importer: the header gives the grid size, non-passable terrain becomes
/// obstacles, only the largest connected free region is kept, and malformed files are rejected with a clear error.
/// </summary>
public sealed class MovingAiMapParserTests
{
    private const string SmallMap = "type octile\nheight 4\nwidth 5\nmap\n..@..\n..@..\n.....\n@T...\n";

    [Fact]
    public void Header_gives_the_size_and_blocked_terrain_becomes_obstacles()
    {
        var map = MovingAiMapParser.Parse(SmallMap);

        Assert.Equal(5, map.Width);
        Assert.Equal(4, map.Height);
        Assert.Equal(
            new[] { "r0c2", "r1c2", "r3c0", "r3c1" },
            map.Obstacles.OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void Windows_line_endings_and_header_order_are_accepted()
    {
        var map = MovingAiMapParser.Parse("type octile\r\nwidth 3\r\nheight 2\r\nmap\r\n.@.\r\n...\r\n");

        Assert.Equal(3, map.Width);
        Assert.Equal(2, map.Height);
        Assert.Equal(new[] { "r0c1" }, map.Obstacles);
    }

    [Fact]
    public void Only_the_largest_connected_free_region_is_kept()
    {
        // A wall at column 1 splits a 1-column pocket (2 cells) from the 2-column main region (4 cells).
        var map = MovingAiMapParser.Parse("type octile\nheight 2\nwidth 4\nmap\n.@..\n.@..\n");

        Assert.Contains("r0c0", map.Obstacles);
        Assert.Contains("r1c0", map.Obstacles);

        var field = new GridFieldFactory().BuildGrid(map.Width, map.Height, obstacles: map.Obstacles);
        Assert.Equal(new[] { "r0c2", "r0c3", "r1c2", "r1c3" }, field.Sites.Select(s => s.Id));
        Assert.All(field.Sites.Skip(1), s => Assert.NotNull(field.Graph.ShortestPath(field.Sites[0].Id, s.Id)));
    }

    [Theory]
    [InlineData("height 2\nwidth 2\n..\n..\n", "'map' header")]
    [InlineData("type octile\nwidth 2\nmap\n..\n..\n", "'height")]
    [InlineData("type octile\nheight 2\nwidth 0\nmap\n..\n..\n", "'width")]
    [InlineData("type octile\nheight 3\nwidth 2\nmap\n..\n..\n", "only 2 row(s)")]
    [InlineData("type octile\nheight 2\nwidth 2\nmap\n..\n...\n", "row 1 has 3 cell(s)")]
    public void Malformed_maps_are_rejected_with_a_clear_error(string text, string expectedMessagePart)
    {
        var ex = Assert.Throws<ArgumentException>(() => MovingAiMapParser.Parse(text));
        Assert.Contains(expectedMessagePart, ex.Message, StringComparison.Ordinal);
    }
}
