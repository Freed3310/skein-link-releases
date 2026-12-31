using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace SkeinLink.App.UI.StartPanel;

internal sealed class StartPanelAcrylicBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _configuration;
    private StartPanelThemeTokens _tokens;

    public StartPanelAcrylicBackdrop(StartPanelThemeTokens initialTokens)
    {
        _tokens = initialTokens;
    }

    public void UpdateTokens(StartPanelThemeTokens tokens)
    {
        _tokens = tokens;
        ApplyToController();
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        if (!DesktopAcrylicController.IsSupported()) return;

        _configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
        _controller = new DesktopAcrylicController();
        ApplyToController();
        _controller.AddSystemBackdropTarget(connectedTarget);
        _controller.SetSystemBackdropConfiguration(_configuration);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        if (_controller is not null)
        {
            _controller.RemoveSystemBackdropTarget(disconnectedTarget);
            _controller.Dispose();
            _controller = null;
        }
        _configuration = null;
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        if (_configuration is null || _controller is null) return;
        var updated = GetDefaultSystemBackdropConfiguration(target, xamlRoot);
        _configuration.IsHighContrast = updated.IsHighContrast;
        _configuration.HighContrastBackgroundColor = updated.HighContrastBackgroundColor;
        ApplyToController();
    }

    private void ApplyToController()
    {
        if (_controller is null || _configuration is null) return;
        _configuration.IsInputActive = true;
        _configuration.Theme = _tokens.IsDark
            ? SystemBackdropTheme.Dark
            : SystemBackdropTheme.Light;

        _controller.Kind = DesktopAcrylicKind.Default;
        _controller.TintColor = _tokens.AcrylicTint;
        _controller.TintOpacity = _tokens.AcrylicTintOpacity;
        _controller.LuminosityOpacity = _tokens.AcrylicLuminosityOpacity;
        _controller.FallbackColor = _tokens.AcrylicFallback;
    }
}
