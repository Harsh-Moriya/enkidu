namespace Enkidu.Cli.Live;

/// <summary>How many colors the terminal shows.</summary>
internal enum ColorDepth
{
    None,
    Basic16,
    Ansi256,
    TrueColor,
}

/// <summary>A color in the three-color form, with the plain 16-color number to use where nothing finer is shown.</summary>
/// <param name="Basic">An SGR foreground number, 30 to 37 or 90 to 97.</param>
internal readonly record struct Shade(byte Red, byte Green, byte Blue, int Basic);

/// <summary>What text looks like. Colors are foreground only, so that the terminal's own background and theme show through.</summary>
internal readonly record struct Look(Shade? Color = null, bool Bold = false, bool Faint = false, bool Italic = false, bool Underline = false, bool Reverse = false, bool Strike = false);

/// <summary>
/// The colors and marks of the chat. One accent green carries the identity; body text keeps the terminal's own
/// foreground and secondary text is faint, so that both stay legible on a dark or a light background.
/// </summary>
internal sealed class Palette(ColorDepth depth, bool unicode, bool light = false)
{
    private static readonly Shade AccentShade = new(0x2E, 0x9E, 0x5B, 32);

    private static readonly Shade AddedShade = new(0x3F, 0xB9, 0x50, 32);

    private static readonly Shade RemovedShade = new(0xE5, 0x53, 0x4B, 31);

    private static readonly Shade NoticeShade = new(0xD2, 0x99, 0x22, 33);

    private static readonly Shade CodeShade = new(0x4E, 0xA8, 0xC8, 36);

    /// <summary>Whether the terminal shows colors at all.</summary>
    public bool Colored => depth != ColorDepth.None;

    /// <summary>Whether to draw with Unicode marks (box lines, braille, the cuneiform sign) or plain ASCII.</summary>
    public bool Unicode => unicode;

    // On a light background the same hues are darker, so that they keep their contrast.
    private readonly Shade _accent = light ? new(0x1F, 0x7A, 0x44, 32) : AccentShade;

    private readonly Shade _added = light ? new(0x1A, 0x7F, 0x37, 32) : AddedShade;

    private readonly Shade _removed = light ? new(0xCF, 0x22, 0x2E, 31) : RemovedShade;

    private readonly Shade _notice = light ? new(0x9A, 0x67, 0x00, 33) : NoticeShade;

    private readonly Shade _code = light ? new(0x09, 0x69, 0xDA, 34) : CodeShade;

    public Look Accent => new(_accent);

    public Look AccentBold => new(_accent, Bold: true);

    public Look Faint { get; } = new(Faint: true);

    public Look Bold { get; } = new(Bold: true);

    public Look Italic { get; } = new(Italic: true);

    public Look Notice => new(_notice);

    public Look Failure => new(_removed);

    public Look Added => new(_added);

    public Look Removed => new(_removed);

    public Look Code => new(_code);

    public Look Link => new(_code, Underline: true);

    /// <summary>The plain text the chat leaves in a pipe or a file, where nothing is colored.</summary>
    public static Palette Plain { get; } = new(ColorDepth.None, unicode: false);

    /// <summary>The palette for this process's terminal, from its environment.</summary>
    public static Palette FromEnvironment() => new(
        DepthFromEnvironment(),
        UnicodeFromEnvironment(),
        IsLight(Environment.GetEnvironmentVariable("ENKIDU_THEME"), Environment.GetEnvironmentVariable("COLORFGBG")));

    /// <summary>
    /// Whether the background is light: as <c>ENKIDU_THEME</c> says, else as <c>COLORFGBG</c> does (the last number is
    /// the background, 7 and 15 being the light ones), which only some terminals set. Dark is assumed otherwise.
    /// </summary>
    public static bool IsLight(string? theme, string? colorFgBg)
    {
        if (theme is not null && theme.Trim().ToLowerInvariant() is "light" or "dark")
        {
            return theme.Trim().Equals("light", StringComparison.OrdinalIgnoreCase);
        }

        return int.TryParse(colorFgBg?.Split(';')[^1], out var background) && background is 7 or 15;
    }

    // The line drawn across the screen, the bar before the user's words and the other marks.
    public string Rule => unicode ? "─" : "-";

    public string Bar => unicode ? "▌" : "|";

    public string Prompt => unicode ? "›" : ">";

    public string Done => unicode ? "✓" : "+";

    public string Failed => unicode ? "✗" : "x";

    public string Dot => unicode ? "·" : "-";

    public string Quote => unicode ? "▎" : "|";

    public string Column => unicode ? "│" : "|";

    public string Cross => unicode ? "┼" : "+";

    public string Bullet => unicode ? "•" : "-";

    // The corners and sides of the frame around the banner.
    public string TopLeft => unicode ? "╭" : "+";

    public string TopRight => unicode ? "╮" : "+";

    public string BottomLeft => unicode ? "╰" : "+";

    public string BottomRight => unicode ? "╯" : "+";

    public string TeeLeft => unicode ? "├" : "+";

    public string TeeRight => unicode ? "┤" : "+";

    /// <summary>One dot of the big letters.</summary>
    public string Pixel => unicode ? "█" : "#";

    public string[] Spinner => unicode ? ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"] : ["|", "/", "-", "\\"];

    /// <summary>The Sumerian sign DINGIR, for the banner; a plain diamond where the terminal may lack a font for it.</summary>
    public string Logo => unicode && Environment.GetEnvironmentVariable("ENKIDU_PLAIN_LOGO") is not { Length: > 0 } ? "\U0001202D" : unicode ? "◆" : "*";

    /// <summary>The text in the look, ending by going back to the terminal's own.</summary>
    public string Apply(Look look, string text) =>
        depth == ColorDepth.None || text.Length == 0 || look == default ? text : Start(look) + text + "\u001b[0m";

    /// <summary>The sequence that starts the look; the text after it follows it until a reset.</summary>
    public string Start(Look look)
    {
        if (depth == ColorDepth.None || look == default)
        {
            return "";
        }

        var codes = new List<string>();
        if (look.Bold)
        {
            codes.Add("1");
        }

        if (look.Faint)
        {
            codes.Add("2");
        }

        if (look.Italic)
        {
            codes.Add("3");
        }

        if (look.Underline)
        {
            codes.Add("4");
        }

        if (look.Reverse)
        {
            codes.Add("7");
        }

        if (look.Strike)
        {
            codes.Add("9");
        }

        if (look.Color is { } shade)
        {
            codes.Add(depth switch
            {
                ColorDepth.TrueColor => $"38;2;{shade.Red};{shade.Green};{shade.Blue}",
                ColorDepth.Ansi256 => $"38;5;{Nearest256(shade)}",
                _ => shade.Basic.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
        }

        return $"\u001b[{string.Join(';', codes)}m";
    }

    // The closest of the 6 x 6 x 6 color cube, which every 256-color terminal has.
    private static int Nearest256(Shade shade)
    {
        static int Level(byte part) => part < 48 ? 0 : part < 115 ? 1 : (part - 35) / 40;
        return 16 + (36 * Level(shade.Red)) + (6 * Level(shade.Green)) + Level(shade.Blue);
    }

    private static ColorDepth DepthFromEnvironment()
    {
        if (Environment.GetEnvironmentVariable("NO_COLOR") is { Length: > 0 })
        {
            return ColorDepth.None;
        }

        var term = Environment.GetEnvironmentVariable("TERM") ?? "";
        if (term == "dumb")
        {
            return ColorDepth.None;
        }

        var colorTerm = Environment.GetEnvironmentVariable("COLORTERM") ?? "";
        if (colorTerm.Contains("truecolor", StringComparison.OrdinalIgnoreCase) || colorTerm.Contains("24bit", StringComparison.OrdinalIgnoreCase)
            || Environment.GetEnvironmentVariable("WT_SESSION") is { Length: > 0 })
        {
            return ColorDepth.TrueColor;
        }

        if (term.Contains("256color", StringComparison.Ordinal))
        {
            return ColorDepth.Ansi256;
        }

        // A Windows console that reaches this point is a modern one, which takes the full range.
        return OperatingSystem.IsWindows() ? ColorDepth.TrueColor : ColorDepth.Basic16;
    }

    private static bool UnicodeFromEnvironment() =>
        Environment.GetEnvironmentVariable("ENKIDU_ASCII") is not { Length: > 0 }
        && Environment.GetEnvironmentVariable("TERM") is not ("linux" or "dumb");
}
