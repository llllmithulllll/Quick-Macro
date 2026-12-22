using QuickMacro.Models;

namespace QuickMacro.Services;

public static class WorkspaceLayout
{
    // Prefer a vacant slot. A full layout only needs one tile split.
    public static void Add(List<WorkspaceItem> items, WorkspaceItem item)
    {
        if (items.Count == 0)
        {
            (item.X, item.Y, item.Width, item.Height) = (0, 0, 100, 100);
            items.Add(item);
            return;
        }
        var occupied = new bool[100, 100];
        foreach (var tile in items)
            for (var y = tile.Y; y < tile.Y + tile.Height; y++)
                for (var x = tile.X; x < tile.X + tile.Width; x++)
                    occupied[x, y] = true;

        var heights = new int[101];
        var stack = new int[101];
        var best = Rectangle.Empty;
        for (int y = 0; y < 100; y++)
        {
            int count = 0;
            for (int x = 0; x <= 100; x++)
            {
                heights[x] = x == 100 || occupied[x, y] ? 0 : heights[x] + 1;
                while (count > 0 && heights[stack[count - 1]] > heights[x])
                {
                    int height = heights[stack[--count]];
                    int left = count == 0 ? 0 : stack[count - 1] + 1;
                    int width = x - left;
                    if (width >= 8 && height >= 8 && width * height > best.Width * best.Height)
                        best = new Rectangle(left, y + 1 - height, width, height);
                }
                stack[count++] = x;
            }
        }
        if (best.IsEmpty)
        {
            var largest = items.Where(t => t.Width >= 16 || t.Height >= 16)
                .MaxBy(t => t.Width * t.Height);
            if (largest is null)
            {
                items.Add(item);
                Arrange(items);
                return;
            }
            if (largest.Width >= largest.Height)
            {
                var width = largest.Width / 2;
                largest.Width -= width;
                best = new Rectangle(largest.X + largest.Width, largest.Y, width, largest.Height);
            }
            else
            {
                var height = largest.Height / 2;
                largest.Height -= height;
                best = new Rectangle(largest.X, largest.Y + largest.Height, largest.Width, height);
            }
        }
        (item.X, item.Y, item.Width, item.Height) = (best.X, best.Y, best.Width, best.Height);
        items.Add(item);
    }

    public static void Arrange(IReadOnlyList<WorkspaceItem> items)
    {
        if (items.Count == 0) return;
        var columns = (int)Math.Ceiling(Math.Sqrt(items.Count));
        var rows = (items.Count + columns - 1) / columns;
        for (var i = 0; i < items.Count; i++)
        {
            var row = i / columns;
            var column = i % columns;
            var across = Math.Min(columns, items.Count - row * columns);
            var tile = items[i];
            tile.X = column * 100 / across;
            tile.Y = row * 100 / rows;
            tile.Width = (column + 1) * 100 / across - tile.X;
            tile.Height = (row + 1) * 100 / rows - tile.Y;
        }
    }
}
