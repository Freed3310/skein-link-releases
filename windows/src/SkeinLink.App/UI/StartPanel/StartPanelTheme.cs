using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace SkeinLink.App.UI.StartPanel;

internal sealed record StartPanelThemeTokens(
    bool IsDark,
    bool IsWin10,
    Color AcrylicTint,
    float AcrylicTintOpacity,
    float AcrylicLuminosityOpacity,
    Color AcrylicFallback,
    Color SurfaceTintOverlay,
    Color FrameBorder,
    Color InnerHighlight,
    Color TextPrimary,
    Color TextSecondary,
    Color IconPrimary,
    Color Divider,
    Color ConnectedDot,
    Color DisconnectedDot,
    Color RowHoverFill,
    Color RowPressedFill,
    Color RowActiveFill,
    Color RowActiveInk,
    Color PopupBackground,
    Color PopupBorder,
    Color NoticeBackground,
    Color NoticeBorder,
    Color TooltipBackground,
    Color TooltipBorder,
    CornerRadius WindowCornerRadius,
    CornerRadius RowCornerRadius,
    CornerRadius PopupCornerRadius,
    string DisplayFontFamily)
{
    public SolidColorBrush FallbackBrush => new(AcrylicFallback);
    public SolidColorBrush SurfaceTintBrush => new(SurfaceTintOverlay);
    public SolidColorBrush FrameBorderBrush => new(FrameBorder);
    public SolidColorBrush InnerHighlightBrush => new(InnerHighlight);
    public SolidColorBrush TextPrimaryBrush => new(TextPrimary);
    public SolidColorBrush TextSecondaryBrush => new(TextSecondary);
    public SolidColorBrush IconPrimaryBrush => new(IconPrimary);
    public SolidColorBrush DividerBrush => new(Divider);
    public SolidColorBrush ConnectedDotBrush => new(ConnectedDot);
    public SolidColorBrush DisconnectedDotBrush => new(DisconnectedDot);
    public SolidColorBrush RowHoverBrush => new(RowHoverFill);
    public SolidColorBrush RowPressedBrush => new(RowPressedFill);
    public SolidColorBrush RowActiveBrush => new(RowActiveFill);
    public SolidColorBrush RowActiveInkBrush => new(RowActiveInk);
    public SolidColorBrush PopupBackgroundBrush => new(PopupBackground);
    public SolidColorBrush PopupBorderBrush => new(PopupBorder);
    public SolidColorBrush NoticeBackgroundBrush => new(NoticeBackground);
    public SolidColorBrush NoticeBorderBrush => new(NoticeBorder);
    public SolidColorBrush TooltipBackgroundBrush => new(TooltipBackground);
    public SolidColorBrush TooltipBorderBrush => new(TooltipBorder);
    public FontFamily DisplayFont => new(DisplayFontFamily);
}

internal static class StartPanelTheme
{
    public static StartPanelThemeTokens Resolve(ElementTheme actualTheme, bool isWin10)
    {
        bool isDark = actualTheme == ElementTheme.Dark;
        string displayFont = isWin10 ? "Segoe UI" : "Segoe UI Variable Display, Segoe UI";
        var windowRadius = isWin10 ? new CornerRadius(0) : new CornerRadius(8);
        var rowRadius = isWin10 ? new CornerRadius(5) : new CornerRadius(6);
        var popupRadius = isWin10 ? new CornerRadius(0) : new CornerRadius(8);

        if (!isDark && !isWin10)
        {
            return new StartPanelThemeTokens(
                IsDark: false,
                IsWin10: false,
                AcrylicTint: Color.FromArgb(255, 0xF5, 0xFA, 0xFD),
                AcrylicTintOpacity: 0.68f,
                AcrylicLuminosityOpacity: 0.88f,
                AcrylicFallback: Color.FromArgb(255, 0xEE, 0xF4, 0xF9),
                SurfaceTintOverlay: Color.FromArgb(20, 0xEC, 0xF6, 0xFC),
                FrameBorder: Color.FromArgb(28, 0x0F, 0x17, 0x2A),
                InnerHighlight: Color.FromArgb(148, 0xFF, 0xFF, 0xFF),
                TextPrimary: Color.FromArgb(255, 0x11, 0x14, 0x18),
                TextSecondary: Color.FromArgb(255, 0x5A, 0x63, 0x6C),
                IconPrimary: Color.FromArgb(255, 0x1B, 0x1F, 0x24),
                Divider: Color.FromArgb(26, 0x0F, 0x17, 0x2A),
                ConnectedDot: Color.FromArgb(255, 0x22, 0xC1, 0x55),
                DisconnectedDot: Color.FromArgb(255, 0x8A, 0x91, 0x99),
                RowHoverFill: Color.FromArgb(30, 0x0A, 0x5D, 0xA6),
                RowPressedFill: Color.FromArgb(50, 0x0A, 0x5D, 0xA6),
                RowActiveFill: Color.FromArgb(34, 0x0F, 0x6C, 0xBD),
                RowActiveInk: Color.FromArgb(255, 0x00, 0x5A, 0x9E),
                PopupBackground: Color.FromArgb(252, 0xFA, 0xFC, 0xFE),
                PopupBorder: Color.FromArgb(42, 0x0F, 0x17, 0x2A),
                NoticeBackground: Color.FromArgb(248, 0xFF, 0xF6, 0xE0),
                NoticeBorder: Color.FromArgb(92, 0xB4, 0x7A, 0x00),
                TooltipBackground: Color.FromArgb(250, 0xFB, 0xFD, 0xFF),
                TooltipBorder: Color.FromArgb(44, 0x0F, 0x17, 0x2A),
                WindowCornerRadius: windowRadius,
                RowCornerRadius: rowRadius,
                PopupCornerRadius: popupRadius,
                DisplayFontFamily: displayFont);
        }

        if (isDark && !isWin10)
        {
            return new StartPanelThemeTokens(
                IsDark: true,
                IsWin10: false,
                AcrylicTint: Color.FromArgb(255, 0x1E, 0x23, 0x27),
                AcrylicTintOpacity: 0.72f,
                AcrylicLuminosityOpacity: 0.87f,
                AcrylicFallback: Color.FromArgb(255, 0x20, 0x24, 0x28),
                SurfaceTintOverlay: Color.FromArgb(14, 0x00, 0x00, 0x00),
                FrameBorder: Color.FromArgb(32, 0xFF, 0xFF, 0xFF),
                InnerHighlight: Color.FromArgb(0, 0x00, 0x00, 0x00),
                TextPrimary: Color.FromArgb(255, 0xF5, 0xF7, 0xFA),
                TextSecondary: Color.FromArgb(255, 0xA8, 0xB0, 0xB8),
                IconPrimary: Color.FromArgb(255, 0xEE, 0xF2, 0xF6),
                Divider: Color.FromArgb(32, 0xFF, 0xFF, 0xFF),
                ConnectedDot: Color.FromArgb(255, 0x2E, 0xD5, 0x62),
                DisconnectedDot: Color.FromArgb(255, 0x8E, 0x94, 0x9C),
                RowHoverFill: Color.FromArgb(32, 0xFF, 0xFF, 0xFF),
                RowPressedFill: Color.FromArgb(50, 0xFF, 0xFF, 0xFF),
                RowActiveFill: Color.FromArgb(36, 0x5E, 0xEA, 0xD4),
                RowActiveInk: Color.FromArgb(255, 0x5E, 0xEA, 0xD4),
                PopupBackground: Color.FromArgb(252, 0x2D, 0x33, 0x39),
                PopupBorder: Color.FromArgb(56, 0xFF, 0xFF, 0xFF),
                NoticeBackground: Color.FromArgb(248, 0x3A, 0x2F, 0x16),
                NoticeBorder: Color.FromArgb(110, 0xF4, 0xC8, 0x74),
                TooltipBackground: Color.FromArgb(250, 0x2C, 0x32, 0x38),
                TooltipBorder: Color.FromArgb(56, 0xFF, 0xFF, 0xFF),
                WindowCornerRadius: windowRadius,
                RowCornerRadius: rowRadius,
                PopupCornerRadius: popupRadius,
                DisplayFontFamily: displayFont);
        }

        if (isDark && isWin10)
        {
            return new StartPanelThemeTokens(
                IsDark: true,
                IsWin10: true,
                AcrylicTint: Color.FromArgb(255, 0x1B, 0x21, 0x24),
                AcrylicTintOpacity: 0.80f,
                AcrylicLuminosityOpacity: 0.90f,
                AcrylicFallback: Color.FromArgb(255, 0x1E, 0x23, 0x26),
                SurfaceTintOverlay: Color.FromArgb(22, 0x10, 0x15, 0x18),
                FrameBorder: Color.FromArgb(88, 0xFF, 0xFF, 0xFF),
                InnerHighlight: Color.FromArgb(0, 0x00, 0x00, 0x00),
                TextPrimary: Color.FromArgb(255, 0xF4, 0xF6, 0xF8),
                TextSecondary: Color.FromArgb(255, 0xA9, 0xB1, 0xB8),
                IconPrimary: Color.FromArgb(255, 0xF0, 0xF3, 0xF6),
                Divider: Color.FromArgb(46, 0xFF, 0xFF, 0xFF),
                ConnectedDot: Color.FromArgb(255, 0x2E, 0xD5, 0x62),
                DisconnectedDot: Color.FromArgb(255, 0x8E, 0x94, 0x9C),
                RowHoverFill: Color.FromArgb(44, 0xFF, 0xFF, 0xFF),
                RowPressedFill: Color.FromArgb(64, 0xFF, 0xFF, 0xFF),
                RowActiveFill: Color.FromArgb(40, 0x5E, 0xEA, 0xD4),
                RowActiveInk: Color.FromArgb(255, 0x5E, 0xEA, 0xD4),
                PopupBackground: Color.FromArgb(252, 0x2A, 0x30, 0x35),
                PopupBorder: Color.FromArgb(92, 0xFF, 0xFF, 0xFF),
                NoticeBackground: Color.FromArgb(248, 0x3A, 0x2F, 0x16),
                NoticeBorder: Color.FromArgb(110, 0xF4, 0xC8, 0x74),
                TooltipBackground: Color.FromArgb(252, 0x2A, 0x30, 0x35),
                TooltipBorder: Color.FromArgb(88, 0xFF, 0xFF, 0xFF),
                WindowCornerRadius: windowRadius,
                RowCornerRadius: rowRadius,
                PopupCornerRadius: popupRadius,
                DisplayFontFamily: displayFont);
        }

        return new StartPanelThemeTokens(
            IsDark: false,
            IsWin10: true,
            AcrylicTint: Color.FromArgb(255, 0xF0, 0xF5, 0xF9),
            AcrylicTintOpacity: 0.76f,
            AcrylicLuminosityOpacity: 0.89f,
            AcrylicFallback: Color.FromArgb(255, 0xEC, 0xF0, 0xF4),
            SurfaceTintOverlay: Color.FromArgb(16, 0xFF, 0xFF, 0xFF),
            FrameBorder: Color.FromArgb(64, 0x0F, 0x17, 0x2A),
            InnerHighlight: Color.FromArgb(0, 0x00, 0x00, 0x00),
            TextPrimary: Color.FromArgb(255, 0x11, 0x14, 0x18),
            TextSecondary: Color.FromArgb(255, 0x57, 0x60, 0x68),
            IconPrimary: Color.FromArgb(255, 0x1A, 0x1E, 0x24),
            Divider: Color.FromArgb(36, 0x0F, 0x17, 0x2A),
            ConnectedDot: Color.FromArgb(255, 0x22, 0xC1, 0x55),
            DisconnectedDot: Color.FromArgb(255, 0x8A, 0x91, 0x99),
            RowHoverFill: Color.FromArgb(30, 0x0A, 0x5D, 0xA6),
            RowPressedFill: Color.FromArgb(50, 0x0A, 0x5D, 0xA6),
            RowActiveFill: Color.FromArgb(34, 0x0F, 0x6C, 0xBD),
            RowActiveInk: Color.FromArgb(255, 0x00, 0x5A, 0x9E),
            PopupBackground: Color.FromArgb(252, 0xFA, 0xFC, 0xFE),
            PopupBorder: Color.FromArgb(64, 0x0F, 0x17, 0x2A),
            NoticeBackground: Color.FromArgb(248, 0xFF, 0xF6, 0xE0),
            NoticeBorder: Color.FromArgb(92, 0xB4, 0x7A, 0x00),
            TooltipBackground: Color.FromArgb(252, 0xFA, 0xFC, 0xFE),
            TooltipBorder: Color.FromArgb(64, 0x0F, 0x17, 0x2A),
            WindowCornerRadius: windowRadius,
            RowCornerRadius: rowRadius,
            PopupCornerRadius: popupRadius,
            DisplayFontFamily: displayFont);
    }
}
