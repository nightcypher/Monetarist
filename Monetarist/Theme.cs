using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace Monetarist;

// The scanner's colour themes (its dark-mode tokens), so the HUD looks like part of the same tool.
public enum Palette
{
    Strawberry,
    Mint,
    Lavender,
    Ocean,
    Sunset,
    Classic,
    MoonLab,
    Game,
}

public sealed record ThemeColors(
    Vector4 Bg,
    Vector4 Panel,
    Vector4 Soft,
    Vector4 Line,
    Vector4 Ink,
    Vector4 Mute,
    Vector4 Accent,
    Vector4 Gold,
    Vector4 Buy,
    Vector4 Sell,
    Vector4 Good,
    Vector4 Bad,
    Vector4 Head);

public static class Theme
{
    public static readonly string[] Labels = { "Strawberry", "Mint", "Lavender", "Ocean", "Sunset", "Classic", "Moon Lab", "Game default" };

    // Token order: bg panel soft line ink mute accent gold buy sell good bad head.
    private static readonly Dictionary<Palette, ThemeColors> Palettes = new()
    {
        [Palette.Strawberry] = Make("#211a2c #2b2240 #251d37 #463862 #fbeefa #c3aad3 #ff93c6 #ffd06e #ff92b1 #8ec5ff #7fe6b8 #ff8ea6 #3a2752"),
        [Palette.Mint] = Make("#14211d #1b2b26 #172520 #2e4a3f #e7fbf2 #9fc7b7 #5fe0b4 #ffd06e #ff93ad #8cc4ff #7fe6b8 #ff8ea6 #1d3a32"),
        [Palette.Lavender] = Make("#1b172d #241e3c #201a36 #40366a #f1ecff #b4a9dd #b69cff #ffd06e #ff94b6 #8cc4ff #7fe6b8 #ff8ea6 #2e2552"),
        [Palette.Ocean] = Make("#111a29 #172338 #141f33 #2b4062 #e6f1ff #9db6d4 #6fb6ff #ffd06e #ff93a6 #a3adff #7fe6b8 #ff8ea6 #1b3050"),
        [Palette.Sunset] = Make("#231915 #2c201a #271c17 #4d392d #fff0e6 #d6aa98 #ff9d6e #ffd06e #ff8fa8 #8cc4ff #7fe6b8 #ff8ea6 #4a2a22"),
        [Palette.Classic] = Make("#0e131c #161d2a #121925 #26324a #e8e4d8 #8f9bb2 #e2bd68 #ffd06e #ff6b5e #6aa8ff #7fe6b8 #ff8ea6 #1b2333"),
        [Palette.MoonLab] = Make("#120e34 #1d1852 #181446 #4a3dae #eef0ff #a9b0ec #29e3ff #ffe14d #ff6fd8 #5fecff #5dff9f #ff6f8e #251f78"),
    };

    // The plugin's original colours, used when the game's own window style is kept.
    private static readonly ThemeColors Plain = new(
        Vector4.Zero, Vector4.Zero, Vector4.Zero, Vector4.Zero,
        new(1f, 1f, 1f, 1f),
        new(0.60f, 0.60f, 0.65f, 1f),
        new(1.00f, 0.84f, 0.30f, 1f),
        new(1.00f, 0.84f, 0.30f, 1f),
        new(1.00f, 0.84f, 0.30f, 1f),
        new(1f, 1f, 1f, 1f),
        new(0.45f, 0.90f, 0.45f, 1f),
        new(1.00f, 0.40f, 0.40f, 1f),
        Vector4.Zero);

    public static ThemeColors C { get; private set; } = Palettes[Palette.Strawberry];

    public static void Use(Palette palette) => C = Palettes.GetValueOrDefault(palette, Plain);

    // A Font Awesome glyph in the theme's colour, followed on the same line by whatever comes next.
    public static void Icon(FontAwesomeIcon icon, Vector4 colour)
    {
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            ImGui.TextColored(colour, icon.ToIconString());
        ImGui.SameLine();
    }

    public static Vector4 Fade(Vector4 colour, float alpha) => colour with { W = colour.W * alpha };

    // Pushes the theme around one window. Call from PreDraw and dispose the result in PostDraw.
    public static IDisposable Push(Palette palette, float opacity)
    {
        Use(palette);
        if (palette == Palette.Game)
            return new Scope(0, 0);

        var c = C;
        var colours = new (ImGuiCol, Vector4)[]
        {
            (ImGuiCol.WindowBg, Fade(c.Bg, opacity)),
            (ImGuiCol.ChildBg, Fade(c.Panel, 0.6f)),
            (ImGuiCol.PopupBg, c.Panel),
            (ImGuiCol.Border, c.Line),
            (ImGuiCol.Text, c.Ink),
            (ImGuiCol.TextDisabled, c.Mute),
            (ImGuiCol.TitleBg, Fade(c.Head, opacity)),
            (ImGuiCol.TitleBgActive, c.Head),
            (ImGuiCol.TitleBgCollapsed, Fade(c.Head, opacity)),
            (ImGuiCol.FrameBg, c.Soft),
            (ImGuiCol.FrameBgHovered, c.Head),
            (ImGuiCol.FrameBgActive, c.Line),
            (ImGuiCol.Button, c.Head),
            (ImGuiCol.ButtonHovered, c.Line),
            (ImGuiCol.ButtonActive, Fade(c.Accent, 0.7f)),
            (ImGuiCol.Header, c.Head),
            (ImGuiCol.HeaderHovered, c.Line),
            (ImGuiCol.HeaderActive, Fade(c.Accent, 0.6f)),
            (ImGuiCol.CheckMark, c.Accent),
            (ImGuiCol.SliderGrab, c.Accent),
            (ImGuiCol.SliderGrabActive, c.Gold),
            (ImGuiCol.Separator, c.Line),
            (ImGuiCol.TableHeaderBg, c.Head),
            (ImGuiCol.TableBorderStrong, c.Line),
            (ImGuiCol.TableBorderLight, Fade(c.Line, 0.6f)),
            (ImGuiCol.TableRowBg, Vector4.Zero),
            (ImGuiCol.TableRowBgAlt, Fade(c.Panel, 0.7f)),
            (ImGuiCol.ScrollbarBg, Fade(c.Bg, 0.5f)),
            (ImGuiCol.ScrollbarGrab, c.Line),
            (ImGuiCol.ResizeGrip, Fade(c.Accent, 0.25f)),
            (ImGuiCol.ResizeGripHovered, Fade(c.Accent, 0.6f)),
            (ImGuiCol.ResizeGripActive, c.Accent),
            (ImGuiCol.TextSelectedBg, Fade(c.Accent, 0.35f)),
        };
        foreach (var (slot, colour) in colours)
            ImGui.PushStyleColor(slot, colour);

        // The scanner's soft, rounded cards.
        var vars = new (ImGuiStyleVar, float)[]
        {
            (ImGuiStyleVar.WindowRounding, 14f),
            (ImGuiStyleVar.ChildRounding, 10f),
            (ImGuiStyleVar.FrameRounding, 8f),
            (ImGuiStyleVar.PopupRounding, 10f),
            (ImGuiStyleVar.GrabRounding, 8f),
            (ImGuiStyleVar.ScrollbarRounding, 8f),
            (ImGuiStyleVar.WindowBorderSize, 2f),
        };
        foreach (var (slot, value) in vars)
            ImGui.PushStyleVar(slot, value);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10));
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(8, 3));

        return new Scope(colours.Length, vars.Length + 2);
    }

    private static ThemeColors Make(string tokens)
    {
        var v = Array.ConvertAll(tokens.Split(' '), Hex);
        return new ThemeColors(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12]);
    }

    private static Vector4 Hex(string hex) => new(
        Convert.ToInt32(hex.Substring(1, 2), 16) / 255f,
        Convert.ToInt32(hex.Substring(3, 2), 16) / 255f,
        Convert.ToInt32(hex.Substring(5, 2), 16) / 255f,
        1f);

    private sealed class Scope(int colours, int vars) : IDisposable
    {
        private bool done;

        public void Dispose()
        {
            if (done)
                return;
            done = true;
            ImGui.PopStyleVar(vars);
            ImGui.PopStyleColor(colours);
        }
    }
}
