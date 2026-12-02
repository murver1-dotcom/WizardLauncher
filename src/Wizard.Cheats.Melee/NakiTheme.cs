// layer: game | responsibility: NAKI panel tokens from DESIGN.md
using System.Numerics;
using Robust.Client.Graphics;
using Robust.Shared.Maths;

namespace Wizard.Cheats.Melee;

/// <summary>DESIGN.md tokens for the in-game NAKI panel. Geist is not shipped in the client, so type uses Noto at the token sizes.</summary>
internal static class NakiTheme
{
    public static readonly Color Bg = Color.FromHex("#0B0B0D");
    public static readonly Color CardBg = Color.FromHex("#111114");
    public static readonly Color Ink = Color.FromHex("#F2F2F2");
    public static readonly Color Muted = Color.FromHex("#8A8A90");
    public static readonly Color Faint = Color.FromHex("#55555C");
    public static readonly Color Line = Color.FromHex("#FFFFFF14");
    public static readonly Color LineStrong = Color.FromHex("#FFFFFF29");
    public static readonly Color StatusOn = Color.FromHex("#7BE0A3");
    public static readonly Color StatusWarn = Color.FromHex("#E0C37B");
    public static readonly Color StatusBad = Color.FromHex("#E08A8A");
    public static readonly Color Outline = new(0f, 0f, 0f, 0.85f);

    public static StyleBoxFlat PanelStyle() => new()
    {
        BackgroundColor = Bg,
        BorderColor = LineStrong,
        BorderThickness = new Thickness(1),
        ContentMarginLeftOverride = 24,
        ContentMarginRightOverride = 24,
        ContentMarginTopOverride = 24,
        ContentMarginBottomOverride = 16,
    };

    public static StyleBoxFlat CardStyle() => new()
    {
        BackgroundColor = CardBg,
        BorderColor = Line,
        BorderThickness = new Thickness(1),
        ContentMarginLeftOverride = 16,
        ContentMarginRightOverride = 16,
        ContentMarginTopOverride = 16,
        ContentMarginBottomOverride = 16,
    };

    public static StyleBoxFlat QuoteStyle() => new()
    {
        BackgroundColor = CardBg,
        BorderColor = Line,
        BorderThickness = new Thickness(1),
        ContentMarginLeftOverride = 16,
        ContentMarginRightOverride = 16,
        ContentMarginTopOverride = 12,
        ContentMarginBottomOverride = 12,
    };

    public static StyleBoxFlat BindButtonStyle() => new()
    {
        BackgroundColor = CardBg,
        BorderColor = LineStrong,
        BorderThickness = new Thickness(1),
        ContentMarginLeftOverride = 16,
        ContentMarginRightOverride = 16,
        ContentMarginTopOverride = 12,
        ContentMarginBottomOverride = 12,
    };

    public static StyleBoxFlat TabIdleStyle() => new()
    {
        BackgroundColor = Color.Transparent,
        ContentMarginLeftOverride = 12,
        ContentMarginRightOverride = 12,
        ContentMarginTopOverride = 8,
        ContentMarginBottomOverride = 8,
    };

    public static StyleBoxFlat TabActiveStyle() => new()
    {
        BackgroundColor = CardBg,
        BorderColor = LineStrong,
        BorderThickness = new Thickness(1),
        ContentMarginLeftOverride = 12,
        ContentMarginRightOverride = 12,
        ContentMarginTopOverride = 8,
        ContentMarginBottomOverride = 8,
    };

    public static StyleBoxFlat PlayerButtonStyle(bool on) => new()
    {
        BackgroundColor = on ? StatusOn : CardBg,
        BorderColor = on ? StatusOn : Line,
        BorderThickness = new Thickness(1),
        ContentMarginLeftOverride = 8,
        ContentMarginRightOverride = 8,
        ContentMarginTopOverride = 4,
        ContentMarginBottomOverride = 4,
    };

    public static float EstimateWidth(string text, int fontSize) =>
        text.Length * fontSize * 0.56f;

    public static string Truncate(string text, int fontSize, float maxWidthPx)
    {
        if (EstimateWidth(text, fontSize) <= maxWidthPx)
            return text;
        const string ellipsis = "…";
        var budget = maxWidthPx - EstimateWidth(ellipsis, fontSize);
        if (budget <= 0f)
            return ellipsis;
        var n = Math.Max(1, (int)(budget / (fontSize * 0.56f)));
        if (n >= text.Length)
            return text;
        return text[..n] + ellipsis;
    }

    public static float DrawOutlinedLabel(
        DrawingHandleScreen handle,
        Vector2 centerTop,
        string text,
        int fontSize,
        Font font,
        Color textColor)
    {
        var w = EstimateWidth(text, fontSize);
        var h = fontSize + 4f;
        var pos = centerTop + new Vector2(-w * 0.5f, 0f);
        DrawOutlinedAt(handle, pos, text, font, textColor);
        return h;
    }

    public static float DrawOutlinedLabelLeft(
        DrawingHandleScreen handle,
        Vector2 topLeft,
        string text,
        int fontSize,
        Font font,
        Color textColor)
    {
        DrawOutlinedAt(handle, topLeft, text, font, textColor);
        return fontSize + 4f;
    }

    private static void DrawOutlinedAt(
        DrawingHandleScreen handle,
        Vector2 pos,
        string text,
        Font font,
        Color textColor)
    {
        ReadOnlySpan<Vector2> offs =
        [
            new(-1, 0), new(1, 0), new(0, -1), new(0, 1),
            new(-1, -1), new(1, -1), new(-1, 1), new(1, 1),
        ];
        foreach (var o in offs)
            handle.DrawString(font, pos + o, text, Outline);

        handle.DrawString(font, pos, text, textColor);
    }
}
