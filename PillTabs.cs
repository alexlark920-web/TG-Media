using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace TExplorer;

/// <summary>A few choices in one capsule. The highlight glides from the old choice to the new one.</summary>
internal sealed partial class PillTabs : Grid
{
    private readonly List<ToggleButton> _buttons = [];
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly TranslateTransform _place = new();
    private readonly Border _highlight;
    private Storyboard? _glide;
    private int _selected;
    private bool _showsOnlySelectedName;

    /// <param name="brush">Shared theme brushes by name.</param>
    public PillTabs(IEnumerable<(object Content, string Name)> items, int selected, Func<string, SolidColorBrush> brush, bool isTight = false)
    {
        _selected = selected;
        HorizontalAlignment = HorizontalAlignment.Left;
        Background = brush("SubtleBrush");
        CornerRadius = new CornerRadius(19);
        Padding = new Thickness(3);

        // The highlight is drawn once for the whole row, not by the buttons.
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled", "Checked", "CheckedPointerOver", "CheckedPressed", "CheckedDisabled" })
        {
            Resources[$"ToggleButtonBackground{state}"] = state == "PointerOver" ? brush("HoverBrush") : state is "" or "Disabled" ? brush("HoverOffBrush") : state == "Pressed" ? brush("PressBrush") : clear;
            Resources[$"ToggleButtonBorderBrush{state}"] = clear;
        }

        _highlight = new Border
        {
            Background = brush("AccentBrush"),
            CornerRadius = new CornerRadius(16),
            HorizontalAlignment = HorizontalAlignment.Left,
            RenderTransform = _place,
            Width = 0
        };
        Children.Add(_highlight);
        Children.Add(_row);
        foreach (var (content, name) in items)
        {
            var index = _buttons.Count;
            var button = new ToggleButton
            {
                Content = content,
                Height = 32,
                CornerRadius = new CornerRadius(16),
                Padding = isTight ? new Thickness(11, 0, 11, 0) : new Thickness(14, 0, 16, 0),
                IsChecked = index == selected
            };
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => Select(index);
            button.ContextRequested += (_, e) =>
            {
                MenuRequested?.Invoke(index, button);
                e.Handled = MenuRequested is not null;
            };
            _buttons.Add(button);
            _row.Children.Add(button);
        }
        _row.SizeChanged += (_, _) => Place(glide: false);
        Loaded += (_, _) => Place(glide: false); // The choice may have changed while the row was off the screen.
    }

    public int Selected => _selected;

    public event Action<int>? SelectionChanged;
    public event Action<int, FrameworkElement>? MenuRequested;

    /// <summary>For a narrow window: the other choices are only icons. Their names stay in the tips and for Narrator.</summary>
    public bool ShowsOnlySelectedName
    {
        get => _showsOnlySelectedName;
        set
        {
            if (_showsOnlySelectedName == value)
                return;
            _showsOnlySelectedName = value;
            ShowNames();
        }
    }

    private void ShowNames()
    {
        for (var i = 0; i < _buttons.Count; i++)
        {
            _buttons[i].Padding = _showsOnlySelectedName ? new Thickness(10, 0, 10, 0) : new Thickness(14, 0, 16, 0);
            if (_buttons[i].Content is not StackPanel { Children: [_, TextBlock name] })
                continue;
            name.Visibility = !_showsOnlySelectedName || i == _selected ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(_buttons[i], name.Visibility == Visibility.Visible ? null : name.Text);
        }
    }

    public void Select(int index)
    {
        for (var i = 0; i < _buttons.Count; i++)
            _buttons[i].IsChecked = i == index; // A click on the active button must not switch it off.
        if (index == _selected)
            return;
        _selected = index;
        if (_showsOnlySelectedName)
        {
            ShowNames();
            UpdateLayout(); // The highlight glides to where the button is going to be.
        }
        Place(glide: true);
        SelectionChanged?.Invoke(index);
    }

    private void Place(bool glide)
    {
        if (!IsLoaded)
            return;
        var button = _buttons[_selected];
        var x = button.TransformToVisual(_row).TransformPoint(new Point()).X;
        var (fromX, fromWidth) = (_place.X, _highlight.ActualWidth);
        _glide?.Stop();
        _glide = null;
        _place.X = x;
        _highlight.Width = button.ActualWidth;
        if (!glide || !Motion.IsOn || fromWidth == 0)
            return;

        // The final values are already set; the animation only plays over them and lets go at the end.
        _glide = new Storyboard { FillBehavior = FillBehavior.Stop };
        void Animate(DependencyObject target, string property, double from, double to)
        {
            var animation = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = TimeSpan.FromMilliseconds(240),
                EnableDependentAnimation = true,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            _glide!.Children.Add(animation);
        }
        Animate(_place, "X", fromX, x);
        Animate(_highlight, "Width", fromWidth, button.ActualWidth);
        _glide.Begin();
    }
}
