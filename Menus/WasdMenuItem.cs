using CounterStrikeSharp.API.Core;

namespace UmbrellaRanked.Menus;

/// <summary>
/// A colored piece of a menu line. Text is HTML escaped when the line is drawn. Highlight
/// marks the piece that turns into the selection color when its line is selected.
/// </summary>
public sealed record MenuTextSegment(string Text, string Color, bool Bold = false, bool Highlight = false);

public sealed class WasdMenuItem
{
    public WasdMenuItem(
        string text,
        Action<CCSPlayerController>? onSelected = null,
        bool isSelectable = true,
        IReadOnlyList<MenuTextSegment>? segments = null)
    {
        Text = text;
        OnSelected = onSelected;
        IsSelectable = isSelectable && onSelected != null;
        Segments = segments;
    }

    public string Text { get; }

    public Action<CCSPlayerController>? OnSelected { get; }

    public bool IsSelectable { get; }

    // When set, the line is drawn from these pieces instead of Text.
    public IReadOnlyList<MenuTextSegment>? Segments { get; }
}
