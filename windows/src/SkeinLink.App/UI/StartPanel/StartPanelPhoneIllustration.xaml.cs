using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SkeinLink.App.UI.StartPanel;

public sealed partial class StartPanelPhoneIllustration : UserControl
{
    public StartPanelPhoneIllustration()
    {
        InitializeComponent();
    }

    public void UpdateVisualState(bool isConnected, bool isDark)
    {
        OfflineScrim.Visibility = isConnected ? Visibility.Collapsed : Visibility.Visible;
        PhoneShadow.Opacity = isDark ? 0.35 : 0.72;
    }
}
