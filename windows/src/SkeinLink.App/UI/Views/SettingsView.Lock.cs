using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using Windows.Foundation;

namespace SkeinLink.App.UI.Views;

public sealed partial class SettingsView
{
    private MacToggleControl? _pcAutoLockToggle;
    private bool _lockDelayExpanded;
    private bool _animateLockReveal;
    private bool _animateUnlockReveal;
    private string? _unlockError;

    private void BuildPcLockSection(SkeinLinkColorSet palette, SolidColorBrush muted, SolidColorBrush divider)
    {
        var host = _host!;
        bool ru = _strings.Language == SkeinLink.Core.Settings.AppLanguage.Ru;
        string L(string russian, string english) => ru ? russian : english;

        var surfaceStyle = Application.Current.Resources["MacSurfaceButtonStyle"] as Style;
        var opts = host.ProximitySettings;

        DetailBody.Children.Add(MakeSectionHeader(L("БЛОКИРОВКА И РАЗБЛОКИРОВКА", "LOCK AND UNLOCK"), muted));

        var card = MakeCard(palette, padding: 0);
        var stack = new StackPanel();

        StackPanel DistanceSlider(bool unlock)
        {
            string[] levelNames = ru
                ? ["Очень близко", "Близко", "Далеко", "Очень далеко"]
                : ["Very close", "Close range", "Far", "Very far"];

            int currentLevel = Math.Clamp(unlock ? opts.Return : opts.Leave, 0, 3);
            var distWrap = new StackPanel { Spacing = 8, Padding = new Thickness(14, 11, 14, 11) };
            var distHeader = new Grid { ColumnSpacing = 8 };
            distHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            distHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            distHeader.Children.Add(new TextBlock
            {
                Text = unlock ? L("Дальность разблокировки", "Unlock distance") : L("Дальность блокировки", "Lock distance"),
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var distValueText = new TextBlock
            {
                Text = levelNames[currentLevel],
                FontSize = 12,
                Foreground = muted,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(distValueText, 1);
            distHeader.Children.Add(distValueText);
            distWrap.Children.Add(distHeader);

            var slider = new MacSliderControl
            {
                Minimum = 0,
                Maximum = 3,
                StepFrequency = 1,
                Value = currentLevel
            };
            slider.ApplyTheme(_theme);
            slider.ValuePreviewChanged += v =>
            {
                int lvl = Math.Clamp((int)Math.Round(v), 0, 3);
                distValueText.Text = levelNames[lvl];
            };
            slider.DragCompleted += v =>
            {
                int lvl = Math.Clamp((int)Math.Round(v), 0, 3);
                var current = host.ProximitySettings;
                host.SetProximitySettings(unlock ? current with
                {
                    Return = Math.Min(lvl, current.Leave)
                } : current with
                {
                    Leave = lvl,
                    Return = Math.Min(current.Return, lvl)
                });
                Render();
            };
            distWrap.Children.Add(slider);

            var scaleGrid = new Grid();
            for (int i = 0; i < 4; i++)
            {
                scaleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var lbl = new TextBlock
                {
                    Text = levelNames[i],
                    FontSize = 9.5,
                    Foreground = muted,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                Grid.SetColumn(lbl, i);
                scaleGrid.Children.Add(lbl);
            }
            distWrap.Children.Add(scaleGrid);
            if (unlock && opts.Leave < 3)
                distWrap.Children.Add(new TextBlock { Text = L("Не дальше зоны блокировки", "Limited to lock distance") + " · " + levelNames[opts.Leave],
                    FontSize = 11, Foreground = muted, TextWrapping = TextWrapping.Wrap });
            return distWrap;
        }

        bool saved = host.HasUnlockData;
        int kind = host.UnlockAccountType;
        var (unlockRow, unlockToggle) = MakeMacToggleRow(palette, muted,
            L("Разблокировать ПК автоматически", "Unlock PC automatically"),
            L("Когда телефон возвращается в зону Bluetooth", "When your phone returns to Bluetooth range"),
            opts.UnlockEnabled, _theme, enabled =>
            {
                _animateUnlockReveal = enabled;
                host.SetAutoUnlock(enabled);
                Render();
            });
        if (!opts.UnlockEnabled && (!saved || !host.IsPaired || kind == 0))
        {
            unlockRow.Opacity = 0.48;
            unlockToggle.SetState(false, _theme, isEnabled: false, animate: false);
        }
        stack.Children.Add(unlockRow);
        if (opts.UnlockEnabled)
        {
            stack.Children.Add(new Rectangle { Height = 1, Fill = divider });
            var distance = DistanceSlider(true);
            stack.Children.Add(distance);
            if (_animateUnlockReveal) MotionHelper.AttachPageEntrance(distance);
        }
        _animateUnlockReveal = false;
        stack.Children.Add(new Rectangle { Height = 1, Fill = divider });

        var (toggleRow, lockToggle) = MakeMacToggleRow(
            palette, muted,
            L("Блокировать ПК автоматически", "Lock PC automatically"),
            L("Когда сопряжённый Android выходит из зоны Bluetooth",
              "When the paired Android leaves Bluetooth range"),
            opts.Enabled,
            _theme,
            enabled =>
            {
                if (!enabled)
                {
                    _lockDelayExpanded = false;
                }
                else
                {
                    _animateLockReveal = true;
                }
                host.SetProximitySettings(host.ProximitySettings with { Enabled = enabled });
            });
        _pcAutoLockToggle = lockToggle;
        if (!host.IsPaired && !opts.Enabled)
        {
            toggleRow.Opacity = 0.48;
            lockToggle.SetState(false, _theme, isEnabled: false, animate: false);
        }
        stack.Children.Add(toggleRow);

        if (opts.Enabled)
        {
            var revealed = new StackPanel();
            revealed.Children.Add(new Rectangle { Height = 1, Fill = divider });

            revealed.Children.Add(DistanceSlider(false));

            revealed.Children.Add(new Rectangle { Height = 1, Fill = divider });
            var delayWrap = new StackPanel { Spacing = 8, Padding = new Thickness(14, 12, 14, 12) };
            delayWrap.Children.Add(new TextBlock
            {
                Text = L("Блокировать после ухода Android", "Lock after Android leaves"),
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush
            });

            string DelayLabel(int sec) => sec switch
            {
                15 => L("15 секунд", "15 seconds"),
                60 => L("60 секунд", "60 seconds"),
                _ => L("30 секунд", "30 seconds")
            };

            var choiceHeader = new Grid { ColumnSpacing = 8 };
            choiceHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            choiceHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            choiceHeader.Children.Add(new TextBlock
            {
                Text = DelayLabel(opts.Seconds),
                FontSize = 13,
                Foreground = palette.OnSurfaceBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var chevron = new SkeinIcon
            {
                IconName = "down",
                Width = 10,
                Height = 10,
                StrokeBrush = palette.OnSurfaceBrush,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = _lockDelayExpanded ? 180 : 0 }
            };
            Grid.SetColumn(chevron, 1);
            choiceHeader.Children.Add(chevron);

            var choiceTrigger = new Button
            {
                Style = surfaceStyle,
                Content = choiceHeader,
                CornerRadius = new CornerRadius(11),
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                MinHeight = 42,
                Padding = new Thickness(12, 8, 12, 8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            choiceTrigger.Click += (_, _) =>
            {
                _lockDelayExpanded = !_lockDelayExpanded;
                Render();
            };
            delayWrap.Children.Add(choiceTrigger);

            if (_lockDelayExpanded)
            {
                var optionsCard = new Border
                {
                    CornerRadius = new CornerRadius(11),
                    Background = palette.SurfaceFillBrush,
                    BorderBrush = palette.SurfaceStrokeBrush,
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, -2, 0, 0)
                };
                var optionsStack = new StackPanel();
                (int Sec, CornerRadius Rad)[] choices =
                [
                    (15, new CornerRadius(10, 10, 0, 0)),
                    (30, new CornerRadius(0)),
                    (60, new CornerRadius(0, 0, 10, 10))
                ];
                for (int ci = 0; ci < choices.Length; ci++)
                {
                    if (ci > 0) optionsStack.Children.Add(new Rectangle { Height = 1, Fill = divider });
                    var (secVal, rad) = choices[ci];
                    bool selected = opts.Seconds == secVal;
                    var optRow = new Grid { ColumnSpacing = 8 };
                    optRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    optRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    optRow.Children.Add(new TextBlock
                    {
                        Text = DelayLabel(secVal),
                        FontSize = 13,
                        FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                        Foreground = palette.OnSurfaceBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    if (selected)
                    {
                        var check = new SkeinIcon
                        {
                            IconName = "check",
                            Width = 13,
                            Height = 13,
                            StrokeBrush = palette.BrandInkBrush,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        Grid.SetColumn(check, 1);
                        optRow.Children.Add(check);
                    }
                    var optBtn = new Button
                    {
                        Style = surfaceStyle,
                        Content = optRow,
                        CornerRadius = rad,
                        MinHeight = 42,
                        Padding = new Thickness(12, 8, 12, 8),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch
                    };
                    optBtn.Click += (_, _) =>
                    {
                        _lockDelayExpanded = false;
                        host.SetProximitySettings(host.ProximitySettings with { Delay = secVal });
                        Render();
                    };
                    optionsStack.Children.Add(optBtn);
                }
                optionsCard.Child = optionsStack;
                delayWrap.Children.Add(optionsCard);
                MotionHelper.AttachPageEntrance(optionsCard);
            }
            revealed.Children.Add(delayWrap);

            stack.Children.Add(revealed);
            if (_animateLockReveal)
            {
                _animateLockReveal = false;
                MotionHelper.AttachPageEntrance(revealed);
            }
        }
        else
        {
            _animateLockReveal = false;
        }

        stack.Children.Add(new Rectangle { Height = 1, Fill = divider });
        var signIn = new StackPanel { Spacing = 9, Padding = new Thickness(14, 12, 14, 12) };
        Button SignInButton(string title, bool remove = false) => new()
        {
            Content = title, Style = surfaceStyle,
            Padding = new Thickness(10, 8, 10, 8),
            Background = remove ? new SolidColorBrush(Microsoft.UI.Colors.Transparent) : palette.SurfaceFillBrush,
            BorderBrush = palette.SurfaceStrokeBrush, BorderThickness = new Thickness(remove ? 0 : 1),
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = remove ? palette.DangerInkBrush : palette.OnSurfaceBrush,
            CornerRadius = new CornerRadius(11), MinHeight = remove ? 34 : 42,
            HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12
        };
        void Setup(bool empty)
        {
            int result = host.ConfigureUnlock(OwnerHwndProvider?.Invoke() ?? IntPtr.Zero, empty, ru);
            _unlockError = result is 0 or 1223 ? null :
                L("Не удалось сохранить данные входа", "Could not save sign-in data") + $" ({result})";
            Render();
        }
        if (saved)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new SkeinIcon { IconName = "check-circle-fill", Width = 16, Height = 16,
                StrokeBrush = palette.BrandInkBrush, VerticalAlignment = VerticalAlignment.Center });
            var label = new TextBlock { Text = L("Данные входа сохранены", "Sign-in data saved"),
                Foreground = palette.OnSurfaceBrush, FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            var remove = SignInButton(L("Удалить", "Remove"), true);
            Grid.SetColumn(remove, 2);
            remove.Click += (_, _) =>
            {
                try { host.ForgetUnlockData(); _unlockError = null; }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                { _unlockError = L("Не удалось удалить данные входа", "Could not remove sign-in data"); }
                Render();
            };
            row.Children.Add(remove);
            signIn.Children.Add(row);
        }
        else if (kind != 0 && host.IsPaired)
        {
            var setup = SignInButton(L("Указать пароль Windows", "Set up with Windows password"));
            setup.Click += (_, _) => Setup(false);
            signIn.Children.Add(setup);
            if (kind == 1)
            {
                var empty = SignInButton(L("У меня нет пароля", "My local account has no password"));
                empty.Click += (_, _) => Setup(true);
                signIn.Children.Add(empty);
            }
        }
        string? failure = _unlockError ?? (host.UnlockStatus switch
        {
            "failed" => L("Вход не подтверждён. Авторазблокировка выключена. Удалите данные и настройте вход заново.",
                "Sign-in was not confirmed. Auto-unlock is off. Remove the saved data and set up again."),
            "phone" => L("Телефон не подтвердил вход.", "Phone confirmation failed."),
            "expired" => L("Время запроса входа истекло.", "Sign-in request expired."),
            _ => null
        });
        signIn.Children.Add(new TextBlock
        {
            Text = failure ?? (!host.IsPaired ? L("Сначала подключите телефон.", "Pair your phone first.") :
                kind == 0 ? L("Модуль входа недоступен или учётная запись не поддерживается.",
                    "Sign-in module unavailable or account unsupported.") :
                L("ПК откроется даже с заблокированным телефоном. Любой, кто принесёт ваш телефон, сможет войти. Одного ПИН-кода или биометрии Windows Hello недостаточно.",
                    "Anyone bringing your phone back can unlock this PC, even with the phone locked. Windows Hello PIN or biometrics alone are not supported.")),
            FontSize = 11.5, Foreground = failure == null ? muted : palette.DangerInkBrush, TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(signIn);

        card.Child = stack;
        DetailBody.Children.Add(card);
    }
}
