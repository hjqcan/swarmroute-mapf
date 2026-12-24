namespace SwarmRoute.Simulation.Application;

/// <summary>One task of a MovingAI benchmark scenario: an agent's start cell and goal cell, as grid site ids.</summary>
public sealed record MovingAiScenarioTask(string Start, string Goal);

/// <summary>
/// (v4 ScenarioBench) Parser for the MovingAI MAPF benchmark <c>.scen</c> text format: a <c>version</c> line followed
/// by one tab-separated task per line —
/// <c>bucket, map name, map width, map height, start x, start y, goal x, goal y, optimal length</c>.
/// <c>x</c> is the column and <c>y</c> is the row, both zero-based from the top-left corner, so a task maps onto the
/// site ids of the grid built from the matching <c>.map</c> file (see <see cref="MovingAiMapParser"/>).
/// The standard benchmark runs the first <c>k</c> tasks of a file for a fleet of <c>k</c> agents.
/// </summary>
public static class MovingAiScenarioParser
{
    private const int StartXColumn = 4;
    private const int ColumnCount = 9;

    /// <summary>Parses the text of a <c>.scen</c> file into its tasks, in file order.</summary>
    /// <exception cref="ArgumentException">The text is not a well-formed MovingAI scenario.</exception>
    public static IReadOnlyList<MovingAiScenarioTask> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var lines = text.Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToList();
        if (lines.Count == 0 || !lines[0].TrimStart().StartsWith("version", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("MovingAI scenario is missing the 'version' header line.", nameof(text));

        var tasks = new List<MovingAiScenarioTask>(lines.Count - 1);
        for (var index = 1; index < lines.Count; index++)
        {
            var columns = lines[index].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var coordinates = new int[4];
            var valid = columns.Length == ColumnCount;
            for (var i = 0; valid && i < coordinates.Length; i++)
                valid = int.TryParse(columns[StartXColumn + i], out coordinates[i]) && coordinates[i] >= 0;
            if (!valid)
                throw new ArgumentException(
                    $"MovingAI scenario task {index} is malformed; expected {ColumnCount} columns " +
                    "(bucket, map, width, height, start x, start y, goal x, goal y, optimal length).",
                    nameof(text));

            tasks.Add(new MovingAiScenarioTask(
                GridFieldFactory.SiteId(row: coordinates[1], col: coordinates[0]),
                GridFieldFactory.SiteId(row: coordinates[3], col: coordinates[2])));
        }

        return tasks;
    }
}
