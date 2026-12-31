using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace TExplorer;

/// <summary>
/// Set by the styles in App.xaml: buttons, menu items and list items change their background gently, and buttons give way when pressed.
/// WinUI gives buttons 83 ms and menu items nothing at all, which looks like a flicker.
/// </summary>
public static class SoftHover
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn", typeof(bool), typeof(SoftHover), new PropertyMetadata(false, (target, _) =>
        {
            if (target is Control control)
                control.Loaded += (_, _) => Soften(control);
            if (target is ButtonBase button)
                AnswerPress(button);
        }));

    public static bool GetIsOn(DependencyObject target) => (bool)target.GetValue(IsOnProperty);
    public static void SetIsOn(DependencyObject target, bool value) => target.SetValue(IsOnProperty, value);

    // The mouse, the finger and the space bar all come through IsPressed.
    private static void AnswerPress(ButtonBase button)
    {
        long downAt = 0;
        button.RegisterPropertyChangedCallback(ButtonBase.IsPressedProperty, (_, _) =>
        {
            if (VisualTreeHelper.GetChildrenCount(button) == 0 || VisualTreeHelper.GetChild(button, 0) is not FrameworkElement body)
                return;
            if (button.IsPressed)
                downAt = Environment.TickCount64;
            Motion.Press(body, button.IsPressed, wasQuick: Environment.TickCount64 - downAt < 100);
        });
    }

    private static void Soften(Control control)
    {
        if (VisualTreeHelper.GetChildrenCount(control) == 0)
            return;
        switch (VisualTreeHelper.GetChild(control, 0))
        {
            case ContentPresenter presenter:
                presenter.BackgroundTransition = Motion.Hover();
                break;
            case Panel panel:
                panel.BackgroundTransition = Motion.Hover();
                if (control is ComboBox && panel.FindName("Background") is Border box)
                    box.BackgroundTransition = Motion.Hover();
                break;
            case Border border:
                border.BackgroundTransition = Motion.Hover();
                break;
        }
    }
}
