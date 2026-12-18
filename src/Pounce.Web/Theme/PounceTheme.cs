using MudBlazor;

namespace Pounce.Web.Theme;

/// <summary>
/// Pounce colours for light and dark mode. Every text and icon pairing used by the
/// app was checked against WCAG 2.2 AA; recheck contrast if you change a value.
/// The rules for using these values are in docs/brand-guidelines.md.
/// </summary>
public static class PounceTheme
{
    /// <summary>The logo's eye. In light mode use it only as a fill, never for text or icons.</summary>
    public const string EyeGold = "#FFC531";

    public static readonly MudTheme Instance = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = "#0B6477",
            PrimaryContrastText = "#FFFFFF",
            Secondary = "#4A5F69",
            SecondaryContrastText = "#FFFFFF",
            Tertiary = "#7A5C00",
            TertiaryContrastText = "#FFFFFF",
            Info = "#2F5FC4",
            InfoContrastText = "#FFFFFF",
            Success = "#2B7A2E",
            SuccessContrastText = "#FFFFFF",
            Warning = "#AD4E00",
            WarningContrastText = "#FFFFFF",
            Error = "#B81A3F",
            ErrorContrastText = "#FFFFFF",
            Background = "#F3F6F7",
            Surface = "#FFFFFF",
            AppbarBackground = "#FFFFFF",
            AppbarText = "#10242B",
            DrawerBackground = "#E8EEF0",
            DrawerText = "#10242B",
            DrawerIcon = "#48606A",
            TextPrimary = "#10242B",
            TextSecondary = "#48606A",
            ActionDefault = "#48606A",
            Divider = "#D3DDE1",
            LinesDefault = "#D3DDE1",
            LinesInputs = "#6C828C",
            TableLines = "#D3DDE1",
            // Used only by neutral toasts, which are dark in light mode.
            Dark = "#10242B",
            DarkContrastText = "#FFFFFF",
            // Strength of the tint behind Text-variant chips, alerts and hover states.
            HoverOpacity = 0.12,
        },
        PaletteDark = new PaletteDark
        {
            Primary = "#5FC3D6",
            PrimaryContrastText = "#0B1D23",
            Secondary = "#A9BCC6",
            SecondaryContrastText = "#0B1D23",
            Tertiary = "#FFC531",
            TertiaryContrastText = "#0B1D23",
            Info = "#93AEFF",
            InfoContrastText = "#0B1D23",
            Success = "#7BD17F",
            SuccessContrastText = "#0B1D23",
            Warning = "#FFA04D",
            WarningContrastText = "#0B1D23",
            Error = "#FF8A9B",
            ErrorContrastText = "#0B1D23",
            Background = "#0D1619",
            Surface = "#162328",
            AppbarBackground = "#111C20",
            AppbarText = "#E8F0F2",
            DrawerBackground = "#111C20",
            DrawerText = "#E8F0F2",
            DrawerIcon = "#A7BAC2",
            TextPrimary = "#E8F0F2",
            TextSecondary = "#A7BAC2",
            ActionDefault = "#A7BAC2",
            Divider = "#2A3A41",
            LinesDefault = "#2A3A41",
            LinesInputs = "#71878F",
            TableLines = "#2A3A41",
            // Used only by neutral toasts, which are light in dark mode.
            Dark = "#E8F0F2",
            DarkContrastText = "#162328",
            HoverOpacity = 0.12,
        },
        Typography = new Typography
        {
            Default = new DefaultTypography
            {
                FontFamily = ["Nunito", "Segoe UI", "Arial", "sans-serif"],
                FontSize = "1rem",
                LineHeight = "1.5",
                LetterSpacing = "normal",
            },
            // Page title
            H1 = new H1Typography { FontSize = "2rem", FontWeight = "800", LineHeight = "1.25", LetterSpacing = "normal" },
            // Section heading, alert heading
            H2 = new H2Typography { FontSize = "1.375rem", FontWeight = "800", LineHeight = "1.3", LetterSpacing = "normal" },
            // Card heading
            H3 = new H3Typography { FontSize = "1.25rem", FontWeight = "800", LineHeight = "1.35", LetterSpacing = "normal" },
            // Heading inside a card
            H4 = new H4Typography { FontSize = "1.125rem", FontWeight = "800", LineHeight = "1.4", LetterSpacing = "normal" },
            // Not used by the app; matches H4
            H5 = new H5Typography { FontSize = "1.125rem", FontWeight = "800", LineHeight = "1.4", LetterSpacing = "normal" },
            // MudBlazor uses this for dialog titles; matches H3
            H6 = new H6Typography { FontSize = "1.25rem", FontWeight = "800", LineHeight = "1.35", LetterSpacing = "normal" },
            // Key line in an alert. MudBlazor also uses this for text typed into fields
            Subtitle1 = new Subtitle1Typography { FontSize = "1.0625rem", FontWeight = "600", LineHeight = "1.5", LetterSpacing = "normal" },
            // Labels. MudBlazor also uses this for table headers
            Subtitle2 = new Subtitle2Typography { FontSize = ".9375rem", FontWeight = "700", LineHeight = "1.5", LetterSpacing = "normal" },
            // Default text
            Body1 = new Body1Typography { FontSize = "1rem", FontWeight = "400", LineHeight = "1.5", LetterSpacing = "normal" },
            // Supporting text. MudBlazor also uses this for table cells
            Body2 = new Body2Typography { FontSize = ".9375rem", FontWeight = "400", LineHeight = "1.5", LetterSpacing = "normal" },
            // Line height 2 makes a medium button 44px tall
            Button = new ButtonTypography { FontSize = "1rem", FontWeight = "700", LineHeight = "2", LetterSpacing = "normal", TextTransform = "none" },
            // Chart labels and timestamps; the smallest size allowed
            Caption = new CaptionTypography { FontSize = ".875rem", FontWeight = "400", LineHeight = "1.45", LetterSpacing = "normal" },
            // Not used by the app; matches Caption
            Overline = new OverlineTypography { FontSize = ".875rem", FontWeight = "400", LineHeight = "1.45", LetterSpacing = "normal" },
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "10px",
        },
    };
}
