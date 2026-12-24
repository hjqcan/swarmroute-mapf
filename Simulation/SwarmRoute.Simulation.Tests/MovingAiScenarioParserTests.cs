using SwarmRoute.Simulation.Application;
using Xunit;

namespace SwarmRoute.Simulation.Tests;

/// <summary>
/// Unit tests for the MovingAI benchmark scenario importer: each task line becomes a start/goal pair of grid site
/// ids (x = column, y = row), in file order, and malformed files are rejected with a clear error.
/// </summary>
public sealed class MovingAiScenarioParserTests
{
    [Fact]
    public void Tasks_map_x_to_the_column_and_y_to_the_row_in_file_order()
    {
        var tasks = MovingAiScenarioParser.Parse(
            "version 1\r\n" +
            "7\trandom-32-32-20.map\t32\t32\t5\t16\t31\t24\t31.31370850\r\n" +
            "2\trandom-32-32-20.map\t32\t32\t21\t29\t24\t22\t10.24264069\r\n");

        Assert.Equal(
            new[] { new MovingAiScenarioTask("r16c5", "r24c31"), new MovingAiScenarioTask("r29c21", "r22c24") },
            tasks);
    }

    [Theory]
    [InlineData("0\tm.map\t4\t4\t0\t0\t1\t1\t2\n", "'version' header")]
    [InlineData("version 1\n0\tm.map\t4\t4\t0\t0\t1\n", "task 1 is malformed")]
    [InlineData("version 1\n0\tm.map\t4\t4\t0\t0\t1\t1\t2\n0\tm.map\t4\t4\tx\t0\t1\t1\t2\n", "task 2 is malformed")]
    [InlineData("version 1\n0\tm.map\t4\t4\t-1\t0\t1\t1\t2\n", "task 1 is malformed")]
    public void Malformed_scenarios_are_rejected_with_a_clear_error(string text, string expectedMessagePart)
    {
        var ex = Assert.Throws<ArgumentException>(() => MovingAiScenarioParser.Parse(text));
        Assert.Contains(expectedMessagePart, ex.Message);
    }
}
