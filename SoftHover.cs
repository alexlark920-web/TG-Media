using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TExplorer;

/// <summary>
/// Set by the styles in App.xaml: buttons, menu items and list items change their background gently.
/// WinUI gives buttons 83 ms and menu items nothing at all, which looks like a flicker.
/// </summary>
public static class SoftHover
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn", typeof(bool), typeof(SoftHover), new PropertyMetadata(false, (target, _) =>
        {
            if (target is Control control)
                control.Loaded += (_, _) => Soften(control);
        }));

    public static bool GetIsOn(DependencyObject target) => (bool)target.GetValue(IsOnProperty);
    public static void SetIsOn(DependencyObject target, bool value) => target.SetValue(IsOnProperty, value);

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
