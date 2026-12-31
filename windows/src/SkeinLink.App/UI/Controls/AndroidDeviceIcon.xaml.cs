using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace SkeinLink.App.UI.Controls;

public sealed partial class AndroidDeviceIcon : UserControl
{
    public AndroidDeviceIcon() => InitializeComponent();

    public void SetInk(SolidColorBrush ink, ElementTheme theme)
    {
        Outline.Fill = ink;
        Screen.Fill = new SolidColorBrush(Color.FromArgb(
            theme == ElementTheme.Light ? (byte)32 : (byte)54, ink.Color.R, ink.Color.G, ink.Color.B));
    }
}
