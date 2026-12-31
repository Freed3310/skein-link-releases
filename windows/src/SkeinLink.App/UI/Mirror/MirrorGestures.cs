using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SkeinLink.Core.Mirror;
using SkeinLink.Core.Protocol;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;

namespace SkeinLink.App.UI.Mirror;

public sealed partial class MirrorWindow
{
    private Point _origin;
    private uint? _pointer;
    private bool _held, _moved;
    private long _pressTime, _scroll;
    private string? _probe;
    private readonly System.Text.StringBuilder _typed = new();
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(45) };

    private void FlushText()
    {
        _typing.Stop();
        if (_typed.Length == 0) return;
        string text = _typed.ToString();
        _typed.Clear();
        if (CanControl) Send("text",text);
    }
    private ContentDialog? _unlockDialog;
    private bool CanControl => _control && _live && !_shutdown && !_dialog && Overlay.Visibility != Visibility.Visible;
    private (int X,int Y) Map(Point pt) => MirrorHeader.Map(pt.X / Viewport.ActualWidth, pt.Y / Viewport.ActualHeight, _angle);
    private void Send(string action, string text = "")
    {
        if (!_live || !_control) return;
        if (action != "text") FlushText();
        var id = Guid.NewGuid().ToString();
        if (action == "probe") _probe = id;
        _ = _host.SendMirrorAsync(new Message.RemoteControl(id,action,Text:text));
    }
    private void Control_Click(object sender, RoutedEventArgs e)
    {
        _control = !_control;
        _host.SetMirrorControlActive(_control);
        _error = null;
        if (_control) Send("probe");
        else CancelPointer();
        Refresh();
        if (_control) Fade(Navigation);
    }
    internal void Result(Message.RemoteControlResult result)
    {
        if (!_live || !_control || result.Accepted) return;
        if (result.RequestId == _probe || result.Error is "accessibility_disabled" or "mirror_inactive")
        {
            _control = false;
            _host.SetMirrorControlActive(false);
        }
        if (!_control || result.Error == "phone_already_unlocked") _unlockDialog?.Hide();
        _error = result.Error switch
        {
            "phone_already_unlocked" => T("Android is already unlocked","Android уже разблокирован"),
            "accessibility_disabled" => T("Enable Skein Link accessibility on Android","Включите специальные возможности Skein Link на Android"),
            "unlock_input_unavailable" => T("Android PIN input is unavailable. Unlock it on Android.", "Не удалось ввести пароль на этом Android. Разблокируйте Android вручную."),
            "unlock_input_invalid" => T("Check your Android PIN or password", "Проверьте PIN или пароль Android"),
            "no_input_focus" => T("Select a text field on Android","Выберите поле ввода на Android"),
            _ => T("Android rejected the action","Android отклонил действие")
        };
        Refresh();
    }
    private void Nav_Click(object sender,RoutedEventArgs e) => Send((string)((Button)sender).Tag);
    private async void Unlock_Click(object sender,RoutedEventArgs e)
    {
        if (_dialog || !_live) return;
        if (!_control) Control_Click(sender,e);
        _error = null;
        var secret = new PasswordBox { PlaceholderText = T("Android PIN or password","PIN или пароль Android"),
            PasswordRevealMode = PasswordRevealMode.Hidden };
        var content = new StackPanel { Spacing = 14, Width = 320 };
        content.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12,
            Text = T("Android hides the unlock screen. Enter your PIN or password here. For a pattern, unlock on Android.",
                "Android скрывает экран разблокировки. Введите PIN или пароль здесь. Графический ключ введите на Android.") });
        content.Children.Add(secret);
        content.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11,
            Text = T("Used only for this attempt. Skein Link doesn't save your password.",
                "Только для этой попытки. Skein Link не сохраняет пароль.") });
        _dialog = true;
        try
        {
            _unlockDialog = new ContentDialog { XamlRoot=RootGrid.XamlRoot, RequestedTheme=Theme, Content=content,
                DefaultButton=ContentDialogButton.Primary, IsPrimaryButtonEnabled=false,
                Title=T("Unlock Android","Разблокировать Android"), PrimaryButtonText=T("Send to Android","Отправить на Android"),CloseButtonText=T("Cancel","Отмена") };
            var dialog = _unlockDialog;
            dialog.Opened += (_, _) => secret.Focus(FocusState.Programmatic);
            secret.PasswordChanged += (_, _) => dialog.IsPrimaryButtonEnabled = secret.Password.Length is > 0 and <= 128;
            Send("show_unlock");
            SkeinLink.App.Theme.SkeinLinkPalette.ApplyDialog(_unlockDialog, Theme);
            if (await _unlockDialog.ShowAsync() == ContentDialogResult.Primary && secret.Password.Length is > 0 and <= 128)
                Send("secure_text",secret.Password);
        }
        finally { secret.Password = ""; _unlockDialog = null; _dialog = false; }
    }

    private async void Press(object sender,PointerRoutedEventArgs e)
    {
        if (!CanControl || _pointer != null || !e.GetCurrentPoint(Viewport).Properties.IsLeftButtonPressed || !Viewport.CapturePointer(e.Pointer)) return;
        FlushText();
        _origin = e.GetCurrentPoint(Viewport).Position;
        _pointer = e.Pointer.PointerId;
        _held = _moved = false;
        long started = _pressTime = Environment.TickCount64;
        e.Handled = true;
        await Task.Delay(450);
        if (CanControl && _pointer != null && !_moved && _pressTime == started)
        {
            _held = true;
            Gesture(_origin,600);
        }
    }
    private void Move(object sender,PointerRoutedEventArgs e)
    {
        if (_pointer != e.Pointer.PointerId) return;
        var p = e.GetCurrentPoint(Viewport).Position;
        _moved |= Math.Pow(p.X-_origin.X,2) + Math.Pow(p.Y-_origin.Y,2) >= 36;
    }
    private void Gesture(Point end,int duration)
    {
        var a = Map(_origin);
        var b = Map(end);
        _ = _host.SendMirrorAsync(new Message.RemoteControl(Guid.NewGuid().ToString(), _moved ? "swipe" : "tap",
            a.X,a.Y,b.X,b.Y,Math.Clamp(duration,1,5000)));
    }
    private void Release(object sender,PointerRoutedEventArgs e)
    {
        if (_pointer != e.Pointer.PointerId) return;
        Move(sender,e);
        if (!_held && CanControl) Gesture(e.GetCurrentPoint(Viewport).Position,(int)(Environment.TickCount64-_pressTime));
        CancelPointer();
        e.Handled = true;
    }
    private void Lost(object sender,PointerRoutedEventArgs e) => _pointer = null;
    private void CancelPointer()
    {
        _pointer = null;
        Viewport.ReleasePointerCaptures();
    }
    private void Wheel(object sender,PointerRoutedEventArgs e)
    {
        if (!CanControl || Environment.TickCount64-_scroll < 80) return;
        _scroll = Environment.TickCount64;
        var p = e.GetCurrentPoint(Viewport);
        double offset = Math.Clamp(p.Properties.MouseWheelDelta / 600d,-.4,.4)*Viewport.ActualHeight;
        _origin = new Point(p.Position.X, Viewport.ActualHeight/2-offset);
        _moved = true;
        Gesture(new Point(_origin.X,Viewport.ActualHeight/2+offset),160);
        e.Handled = true;
    }
    private static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
    private void OnKey(object sender,KeyRoutedEventArgs e)
    {
        if (!CanControl) return;
        string? command = Down(VirtualKey.Control) ? e.Key switch
        {
            VirtualKey.A => "select_all",VirtualKey.C => "copy",VirtualKey.X => "cut",VirtualKey.V => "paste",_ => null
        } : e.Key switch
        {
            VirtualKey.Enter => Down(VirtualKey.Shift) ? "text" : "enter", VirtualKey.Back => "delete_backward",
            VirtualKey.Delete => "delete_forward",_ => null
        };
        if (command != null) { Send(command,command == "text" ? "\n" : ""); e.Handled = true; }
        else if (e.Key == VirtualKey.Space) { _typed.Append(' '); _typing.Start(); e.Handled = true; }
    }
    private void OnCharacter(UIElement sender,CharacterReceivedRoutedEventArgs e)
    {
        if (CanControl && e.Character > ' ' && !Down(VirtualKey.Control) && !char.IsControl(e.Character))
        {
            _typed.Append(e.Character);
            _typing.Stop();
            _typing.Start();
            e.Handled = true;
        }
    }
    private void Over(object sender,DragEventArgs e)
    {
        if (!_live || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        DropOutline.Visibility = Visibility.Visible;
    }
    private void Leave(object sender,DragEventArgs e) => DropOutline.Visibility = Visibility.Collapsed;
    private async void Drop(object sender,DragEventArgs e)
    {
        Leave(sender,e);
        if (!_live || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var defer = e.GetDeferral();
        var peer = _host.PairedAndroidFingerprintHex;
        try
        {
            var files = await e.DataView.GetStorageItemsAsync();
            if (_live && peer == _host.PairedAndroidFingerprintHex) _host.SendFiles(files.OfType<StorageFile>().Select(f => f.Path).ToArray());
        }
        catch (Exception) { Failed(T("Could not read the file","Не удалось прочитать файл")); }
        finally { defer.Complete(); }
    }
}
