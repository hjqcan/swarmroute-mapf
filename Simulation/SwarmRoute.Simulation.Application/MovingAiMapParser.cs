namespace SwarmRoute.Simulation.Application;

/// <summary>A parsed MovingAI benchmark map: the grid size plus the cells the fleet cannot use.</summary>
/// <param name="Width">Grid width (columns).</param>
/// <param name="Height">Grid height (rows).</param>
/// <param name="Obstacles">Site ids (<c>r{row}c{col}</c>) of every cell omitted from the roadmap.</param>
public sealed record MovingAiMap(int Width, int Height, IReadOnlySet<string> Obstacles);

/// <summary>
/// (v4 SwarmRoute Lab — ScenarioBench) Parses the MovingAI grid-map text format used by the standard MAPF
/// benchmarks (https://movingai.com/benchmarks/formats.html) into the obstacle set <see cref="GridFieldFactory"/>
/// carves out of a grid:
/// <code>
/// type octile
/// height 4
/// width 5
/// map
/// ..@..
/// ..@..
/// .....
/// @@...
/// </code>
/// <c>.</c>, <c>G</c> and <c>S</c> are passable terrain; every other character (<c>@</c>, <c>O</c>, <c>T</c>,
/// <c>W</c>) is an obstacle. Benchmark maps may contain several disconnected free regions, so only the largest
/// 4-connected region is kept and the remaining free cells are reported as obstacles too. That keeps every
/// start/goal the simulation draws mutually reachable, the same guarantee the built-in <see cref="ScenarioKind"/>
/// presets give.
/// </summary>
public static class MovingAiMapParser
{
    private const string PassableTerrain = ".GS";

    /// <exception cref="ArgumentException">When the text is not a well-formed MovingAI map.</exception>
    public static MovingAiMap Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var lines = text.TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        var mapLineIndex = lines.FindIndex(line => string.Equals(line.Trim(), "map", StringComparison.OrdinalIgnoreCase));
        if (mapLineIndex < 0)
            throw new ArgumentException("MovingAI map is missing the 'map' header line.", nameof(text));

        var header = lines.Take(mapLineIndex).ToList();
        var height = ReadDimension(header, "height");
        var width = ReadDimension(header, "width");

        var rows = lines.Skip(mapLineIndex + 1).Take(height).ToList();
        if (rows.Count < height)
            throw new ArgumentException(
                $"MovingAI map declares height {height} but contains only {rows.Count} row(s).", nameof(text));

        var passable = new bool[height, width];
        for (var row = 0; row < height; row++)
        {
            if (rows[row].Length != width)
                throw new ArgumentException(
                    $"MovingAI map row {row} has {rows[row].Length} cell(s) but the declared width is {width}.",
                    nameof(text));
            for (var col = 0; col < width; col++)
                passable[row, col] = PassableTerrain.Contains(rows[row][col]);
        }

        var kept = LargestConnectedRegion(passable, height, width);
        var obstacles = new HashSet<string>(StringComparer.Ordinal);
        for (var row = 0; row < height; row++)
            for (var col = 0; col < width; col++)
                if (!kept[row, col])
                    obstacles.Add(GridFieldFactory.SiteId(row, col));

        return new MovingAiMap(width, height, obstacles);
    }

    private static int ReadDimension(IReadOnlyList<string> header, string name)
    {
        foreach (var line in header)
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2
                && string.Equals(parts[0], name, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(parts[1], out var value)
                && value >= 1)
                return value;
        }

        throw new ArgumentException($"MovingAI map is missing a valid '{name} <positive integer>' header line.", "text");
    }

    /// <summary>Marks the cells of the largest 4-connected passable region (ties keep the first one in row-major order).</summary>
    private static bool[,] LargestConnectedRegion(bool[,] passable, int height, int width)
    {
        var visited = new bool[height, width];
        var largest = new List<(int Row, int Col)>();

        for (var row = 0; row < height; row++)
        {
            for (var col = 0; col < width; col++)
            {
                if (!passable[row, col] || visited[row, col])
                    continue;

                var region = FloodFill(passable, visited, row, col, height, width);
                if (region.Count > largest.Count)
                    largest = region;
            }
        }

        var kept = new bool[height, width];
        foreach (var (row, col) in largest)
            kept[row, col] = true;
        return kept;
    }

    private static List<(int Row, int Col)> FloodFill(
        bool[,] passable, bool[,] visited, int startRow, int startCol, int height, int width)
    {
        var region = new List<(int Row, int Col)>();
        var frontier = new Queue<(int Row, int Col)>();
        visited[startRow, startCol] = true;
        frontier.Enqueue((startRow, startCol));

        while (frontier.Count > 0)
        {
            var (row, col) = frontier.Dequeue();
            region.Add((row, col));

            foreach (var (nextRow, nextCol) in new[] { (row - 1, col), (row + 1, col), (row, col - 1), (row, col + 1) })
            {
                var inside = nextRow >= 0 && nextRow < height && nextCol >= 0 && nextCol < width;
                if (!inside || !passable[nextRow, nextCol] || visited[nextRow, nextCol])
                    continue;
                visited[nextRow, nextCol] = true;
                frontier.Enqueue((nextRow, nextCol));
            }
        }

        return region;
    }
}
