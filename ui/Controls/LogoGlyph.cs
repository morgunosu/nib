using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Nib.Controls;

/// <summary>The nib logo, drawn from the same 16x16 bitmap as tools/mklogo.py, in whole blocks.</summary>
public sealed class LogoGlyph : Control
{
    private static readonly string[] Px =
    [
        "................",
        "...###########..",
        "..#############.",
        "..#############.",
        "..#############.",
        "..#####...#####.",
        "..#####...#####.",
        "...#####.#####..",
        "...#####.#####..",
        "....####.####...",
        ".....###.###....",
        ".....###.###....",
        "......##.##.....",
        ".......#.#......",
        "........#.......",
        "................",
    ];

    public double Block { get; init; } = 2;
    public IBrush Ink { get; init; } = Ui.Acc;

    protected override Size MeasureOverride(Size availableSize) => new(16 * Block, 16 * Block);

    public override void Render(DrawingContext ctx)
    {
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
                if (Px[y][x] == '#')
                    ctx.FillRectangle(Ink, new Rect(x * Block, y * Block, Block, Block));
    }
}
