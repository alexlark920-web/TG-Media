using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace TExplorer;

/// <summary>Anything the list can show: a file, a chat or a folder.</summary>
internal interface IFileListEntry
{
    (long, long, int) Key { get; }
    string Name { get; }
    string Kind { get; }
}

/// <summary>How one view mode looks: item size and the content of an item.</summary>
internal sealed record FileListAppearance(
    double MinItemWidth,
    double ItemHeight,
    double Gap,
    VerticalAlignment CheckBoxPosition,
    Func<IFileListEntry, UIElement> BuildContent,
    double HeaderHeight = 0);

/// <summary>
/// The file list of every view mode: virtualized items, mouse and keyboard selection, rubber band.
/// Keyboard focus stays on the list itself, the current item is only drawn, so it survives scrolling.
/// </summary>
internal sealed class FileListView : ContentControl
{
    private const double DragThreshold = 5;

    private readonly Func<string, Brush> _brush;
    private readonly FileSelection<(long ChatId, long MessageId, int FileId)> _selection = new();
    private readonly FileGridLayout _layout = new();
    private readonly ItemsRepeater _repeater;
    private readonly Grid _surface;
    private readonly ScrollViewer _scroller;
    private readonly Rectangle _band;
    private readonly DispatcherTimer _autoScroll = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly Dictionary<int, FileListItem> _realized = [];
    private readonly Canvas _headers = new() { IsHitTestVisible = false };

    private IReadOnlyList<IFileListEntry> _items = [];
    private IReadOnlyList<FileSection> _sections = [];
    private FileListAppearance? _appearance;
    private bool _showCurrent;
    private int _hoverIndex = -1;
    private int _collapseOnTap = -1;
    private Point? _bandStart;
    private bool _bandActive;
    private Point _bandPointer;
    private IReadOnlySet<(long, long, int)> _bandBase = new HashSet<(long, long, int)>();
    private long _shownAt;
    private string _typed = string.Empty;
    private DateTime _typedAt;

    public FileListView(Func<string, Brush> brush)
    {
        _brush = brush;
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetName(this, Tr("Файлы"));

        _repeater = new ItemsRepeater { Layout = _layout, VerticalAlignment = VerticalAlignment.Top };
        _repeater.ItemTemplate = new ItemFactory(this);
        _repeater.ElementPrepared += (_, e) => Realize((FileListItem)e.Element, e.Index);
        _repeater.ElementIndexChanged += (_, e) =>
        {
            if (_realized.GetValueOrDefault(e.OldIndex) == e.Element)
                _realized.Remove(e.OldIndex);
            Realize((FileListItem)e.Element, e.NewIndex);
        };
        _repeater.ElementClearing += (_, e) =>
        {
            var item = (FileListItem)e.Element;
            if (_realized.GetValueOrDefault(item.Index) == item)
                _realized.Remove(item.Index);
        };

        _band = new Rectangle { Visibility = Visibility.Collapsed, StrokeThickness = 1, RadiusX = 2, RadiusY = 2 };
        var bandLayer = new Canvas { IsHitTestVisible = false };
        bandLayer.Children.Add(_band);

        _surface = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        _surface.Children.Add(_headers);
        _surface.Children.Add(_repeater);
        _repeater.SizeChanged += (_, _) => PlaceHeaders();
        _surface.Children.Add(bandLayer);
        _surface.PointerPressed += OnPressed;
        _surface.PointerMoved += OnMoved;
        _surface.PointerReleased += OnReleased;
        _surface.PointerExited += (_, _) => SetHover(-1);
        _surface.PointerCaptureLost += (_, _) => EndGesture();
        _surface.PointerCanceled += (_, _) => EndGesture();
        _surface.Tapped += OnTapped;
        _surface.DoubleTapped += OnDoubleTapped;

        _scroller = new ScrollViewer { Content = _surface, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _scroller.SizeChanged += (_, e) => _surface.MinHeight = e.NewSize.Height;
        _scroller.ViewChanged += (_, _) =>
        {
            if (_scroller.ScrollableHeight > 0 && _scroller.VerticalOffset >= _scroller.ScrollableHeight - 220)
                NearBottom?.Invoke();
        };
        Content = _scroller;

        _autoScroll.Tick += (_, _) => AutoScroll();
        ContextRequested += OnContextRequested;
        CharacterReceived += OnCharacterReceived;
        GotFocus += (_, _) => UpdateVisuals();
        LostFocus += (_, _) => UpdateVisuals();
        Unloaded += (_, _) => _autoScroll.Stop();
        // A page that has just opened is ready for the keyboard.
        Loaded += (_, _) => _shownAt = Environment.TickCount64;
        Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            Focus(FocusState.Programmatic);
            ScrollToCurrent();
        });
    }

    public event Action? SelectionChanged;
    public event Action? NearBottom;
    public event Action<int>? OpenRequested;
    public event Action<int>? PreviewRequested;
    public event Action<int, FrameworkElement, Point>? MenuRequested;

    /// <summary>True while something above the list, such as the viewer, owns the keyboard.</summary>
    public Func<bool> IsKeyboardSuspended { get; set; } = () => false;

    /// <summary>For places to go to, such as chats: one click opens, and there is nothing to mark.</summary>
    public bool OpensOnClick { get; init; }

    public IReadOnlyList<IFileListEntry> Items => _items;
    public int SelectedCount => _selection.Count;
    public IEnumerable<IFileListEntry> SelectedItems => _selection.SelectedIndexes.Select(i => _items[i]);

    private FileGridGeometry Geometry => _layout.GeometryFor(_items.Count, _repeater.ActualWidth);

    public void SetAppearance(FileListAppearance appearance)
    {
        _appearance = appearance;
        _layout.Configure(appearance, _sections);
        _repeater.ItemsSource = null;
        _realized.Clear();
        _repeater.ItemsSource = _items;
        UpdateLayout();
        PlaceHeaders();
        ScrollToCurrent();
    }

    public void SetItems(IReadOnlyList<IFileListEntry> items, IReadOnlyList<FileSection>? sections = null)
    {
        CancelGesture();
        _items = items;
        _sections = sections ?? [];
        if (_appearance is not null)
            _layout.Configure(_appearance, _sections);
        _selection.SetItems(items.Select(i => i.Key).ToList());
        _realized.Clear();
        _repeater.ItemsSource = items;
        PlaceHeaders();
        OnSelectionChanged();
    }

    /// <summary>Builds the visible items again, for a state that is not part of the items themselves.</summary>
    public void RefreshItems()
    {
        foreach (var (index, item) in _realized)
        {
            if (index < _items.Count && _appearance is not null)
                item.Bind(_items[index], _appearance);
        }
    }

    private void PlaceHeaders()
    {
        if (_appearance is not { HeaderHeight: > 0 } appearance || _repeater.ActualWidth <= 0)
        {
            _headers.Children.Clear();
            return;
        }
        while (_headers.Children.Count > _sections.Count)
            _headers.Children.RemoveAt(_headers.Children.Count - 1);
        while (_headers.Children.Count < _sections.Count)
            _headers.Children.Add(new TextBlock { FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });

        foreach (var (top, i) in Geometry.HeaderTops.Select((top, i) => (top, i)))
        {
            var header = (TextBlock)_headers.Children[i];
            header.Text = _sections[i].Title;
            Canvas.SetLeft(header, 4);
            Canvas.SetTop(header, top + appearance.HeaderHeight - 30);
        }
    }

    /// <summary>Selects an item before the list is on screen; it is scrolled into view once it is.</summary>
    public void SelectOnLoad(int index)
    {
        _showCurrent = true;
        _selection.Click(index);
        OnSelectionChanged();
    }

    /// <summary>The first visible item and how far it is scrolled past the edge. Null when nothing is scrolled.</summary>
    public ((long, long, int) Key, double Past)? TopItem
    {
        get
        {
            if (_scroller.VerticalOffset <= 0 || _items.Count == 0)
                return null;
            var geometry = Geometry;
            var first = Math.Clamp(geometry.ItemsIn(_scroller.VerticalOffset, _scroller.VerticalOffset + _scroller.ViewportHeight).First, 0, _items.Count - 1);
            return (_items[first].Key, _scroller.VerticalOffset - geometry.PositionOf(first).Y);
        }
    }

    public (long, long, int)? CurrentKey => _selection.SelectedIndexes.Contains(_selection.CurrentIndex) ? _items[_selection.CurrentIndex].Key : null;

    /// <summary>Back to a remembered view. Items are found by key: new ones may have come above them.</summary>
    public void RestoreView(((long, long, int) Key, double Past)? top, (long, long, int)? selected)
    {
        int Find((long, long, int) key)
        {
            for (var i = 0; i < _items.Count; i++)
                if (_items[i].Key == key)
                    return i;
            return -1;
        }

        if (selected is { } key && Find(key) is >= 0 and var index)
        {
            _selection.Click(index);
            OnSelectionChanged();
        }
        if (top is not { } place)
            return;
        // The height of the list is known only after it has been laid out.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_scroller.VerticalOffset > 0 || Find(place.Key) is not (>= 0 and var first))
                return; // Already scrolled by the user, or the item is gone.
            UpdateLayout();
            _scroller.ChangeView(null, Math.Max(0, Geometry.PositionOf(first).Y + place.Past), null, disableAnimation: true);
        });
    }

    public void SelectAll()
    {
        _selection.SelectAll();
        OnSelectionChanged();
    }

    public void SelectOnly(IEnumerable<(long, long, int)> keys)
    {
        _selection.SelectOnly(keys);
        OnSelectionChanged();
    }

    public void ClearSelection()
    {
        _selection.Clear();
        OnSelectionChanged();
    }

    /// <summary>Called when a drag of an item begins: the press was not a click and not a rubber band.</summary>
    public void CancelGesture()
    {
        _collapseOnTap = -1;
        EndGesture();
    }

    internal void ToggleFromCheckBox(int index)
    {
        _selection.Toggle(index);
        Focus(FocusState.Pointer);
        OnSelectionChanged();
    }

    internal bool IsItemSelected(int index) => _selection.IsSelected(index);

    internal void SelectFromAutomation(int index, bool? add)
    {
        if (add is null)
            _selection.Click(index);
        else if (_selection.IsSelected(index) != add)
            _selection.Toggle(index);
        OnSelectionChanged();
    }

    internal void OpenFromAutomation(int index) => OpenRequested?.Invoke(index);

    internal IEnumerable<FileListItem> RealizedSelection =>
        _realized.Values.Where(v => _selection.IsSelected(v.Index)).OrderBy(v => v.Index);

    protected override AutomationPeer OnCreateAutomationPeer() => new ListPeer(this);

    // ---- Keyboard

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || IsKeyboardSuspended() || IsDown(VirtualKey.Menu))
            return;

        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        FileListMove? move = e.Key switch
        {
            VirtualKey.Left => FileListMove.Left,
            VirtualKey.Right => FileListMove.Right,
            VirtualKey.Up => FileListMove.Up,
            VirtualKey.Down => FileListMove.Down,
            VirtualKey.PageUp => FileListMove.PageUp,
            VirtualKey.PageDown => FileListMove.PageDown,
            VirtualKey.Home => FileListMove.Home,
            VirtualKey.End => FileListMove.End,
            _ => null
        };

        if (move is { } m)
        {
            MoveTo(Geometry.Move(_selection.CurrentIndex, m, _scroller.ViewportHeight), ctrl, shift);
            e.Handled = true;
            return;
        }

        var current = _selection.CurrentIndex;
        switch (e.Key)
        {
            case VirtualKey.A when ctrl:
                SelectAll();
                e.Handled = true;
                break;
            case VirtualKey.Escape when _selection.Count > 0:
                ClearSelection();
                e.Handled = true;
                break;
            case VirtualKey.Space when current >= 0:
                if (ctrl)
                {
                    _selection.Toggle(current);
                    OnSelectionChanged();
                }
                else if (!e.KeyStatus.WasKeyDown)
                {
                    PreviewRequested?.Invoke(current);
                }
                e.Handled = true;
                break;
            case VirtualKey.Enter when current >= 0 && !e.KeyStatus.WasKeyDown:
                OpenRequested?.Invoke(current);
                e.Handled = true;
                break;
        }
    }

    // Typing the beginning of a name jumps to it; repeating one letter walks through the matches.
    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (IsKeyboardSuspended() || char.IsControl(e.Character) || _items.Count == 0 || IsDown(VirtualKey.Control))
            return;

        var now = DateTime.UtcNow;
        if (now - _typedAt > TimeSpan.FromSeconds(1))
            _typed = string.Empty;
        _typedAt = now;
        if (e.Character == ' ' && _typed.Length == 0)
            return;

        _typed += e.Character;
        var sameLetter = _typed.All(c => char.ToUpperInvariant(c) == char.ToUpperInvariant(_typed[0]));
        var prefix = sameLetter ? _typed[..1] : _typed;
        var start = Math.Max(0, _selection.CurrentIndex) + (sameLetter && _selection.CurrentIndex >= 0 ? 1 : 0);
        for (var i = 0; i < _items.Count; i++)
        {
            var index = (start + i) % _items.Count;
            if (_items[index].Name.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
            {
                MoveTo(index, ctrl: false, shift: false);
                break;
            }
        }
        e.Handled = true;
    }

    private void MoveTo(int index, bool ctrl, bool shift)
    {
        if (index < 0)
            return;
        _showCurrent = true;
        _selection.MoveTo(index, ctrl, shift);
        ScrollToCurrent();
        OnSelectionChanged();
        if (_realized.GetValueOrDefault(index) is { } item)
            FrameworkElementAutomationPeer.CreatePeerForElement(item)?.RaiseAutomationEvent(AutomationEvents.AutomationFocusChanged);
    }

    private void ScrollToCurrent()
    {
        var index = _selection.CurrentIndex;
        if (index < 0 || _scroller.ViewportHeight <= 0)
            return;
        var geometry = Geometry;
        var top = geometry.PositionOf(index).Y;
        var bottom = top + geometry.ItemHeight;
        if (top < _scroller.VerticalOffset)
            _scroller.ChangeView(null, top, null, disableAnimation: true);
        else if (bottom > _scroller.VerticalOffset + _scroller.ViewportHeight)
            _scroller.ChangeView(null, bottom - _scroller.ViewportHeight, null, disableAnimation: true);
    }

    // ---- Mouse

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
            return; // A finger scrolls; its tap selects in OnTapped.

        // An unhandled press or release lets the surrounding ScrollViewer take the keyboard focus away.
        e.Handled = true;
        Focus(FocusState.Pointer);
        _showCurrent = false;
        _collapseOnTap = -1;
        var point = e.GetCurrentPoint(_surface);
        var position = point.Position;
        var index = Geometry.IndexAt(position.X, position.Y);

        if (point.Properties.IsRightButtonPressed)
        {
            if (index < 0)
                _selection.Clear();
            else if (!_selection.IsSelected(index))
                _selection.Click(index);
            OnSelectionChanged();
            return;
        }

        if (!point.Properties.IsLeftButtonPressed)
            return;

        // From the click itself: the key state of the thread can lag right after the window is activated.
        var ctrl = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        if (index < 0)
        {
            if (!ctrl && !shift)
                _selection.Clear();
        }
        else if (!ctrl && !shift && _selection.Count > 1 && _selection.IsSelected(index))
        {
            // Pressing inside a group may start dragging it, so reduce it to one item only on a click.
            _collapseOnTap = index;
        }
        else
        {
            _selection.Click(index, ctrl, shift);
        }

        if (!OpensOnClick && !StartsItemDrag(e.OriginalSource as DependencyObject))
        {
            _bandStart = position;
            _bandBase = ctrl ? _selection.Snapshot() : new HashSet<(long, long, int)>();
        }
        OnSelectionChanged();
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        var position = e.GetCurrentPoint(_surface).Position;
        SetHover(_bandActive ? -1 : Geometry.IndexAt(position.X, position.Y));
        if (_bandStart is not { } start)
            return;

        if (!_bandActive)
        {
            if (Math.Abs(position.X - start.X) < DragThreshold && Math.Abs(position.Y - start.Y) < DragThreshold)
                return;
            if (!_surface.CapturePointer(e.Pointer))
                return;
            _bandActive = true;
            _collapseOnTap = -1;
            _band.Fill = _brush("AccentSubtleBrush");
            _band.Stroke = _brush("AccentBrush");
            _band.Visibility = Visibility.Visible;
            _autoScroll.Start();
        }

        _bandPointer = e.GetCurrentPoint(_scroller).Position;
        UpdateBand(position);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = e.Pointer.PointerDeviceType != PointerDeviceType.Touch;
        EndGesture();
        _surface.ReleasePointerCaptures();
    }

    private void SetHover(int index)
    {
        if (_hoverIndex == index)
            return;
        var previous = _hoverIndex;
        _hoverIndex = index;
        foreach (var i in new[] { previous, index })
        {
            if (_realized.GetValueOrDefault(i) is { } item)
                UpdateVisual(item);
        }
    }

    private void UpdateBand(Point position)
    {
        if (_bandStart is not { } start)
            return;
        var x = Math.Clamp(position.X, 0, _surface.ActualWidth);
        var y = Math.Clamp(position.Y, 0, _surface.ActualHeight);
        Canvas.SetLeft(_band, Math.Min(start.X, x));
        Canvas.SetTop(_band, Math.Min(start.Y, y));
        _band.Width = Math.Abs(x - start.X);
        _band.Height = Math.Abs(y - start.Y);
        _selection.SelectByBand(_bandBase, Geometry.IndexesIn(start.X, start.Y, x, y));
        OnSelectionChanged();
    }

    private void AutoScroll()
    {
        if (!_bandActive)
            return;
        var overflow = _bandPointer.Y < 0 ? _bandPointer.Y : Math.Max(0, _bandPointer.Y - _scroller.ViewportHeight);
        if (overflow == 0)
            return;
        var offset = Math.Clamp(_scroller.VerticalOffset + Math.Clamp(overflow, -40, 40), 0, _scroller.ScrollableHeight);
        _scroller.ChangeView(null, offset, null, disableAnimation: true);
        UpdateBand(new Point(_bandPointer.X, _bandPointer.Y + offset));
    }

    private void EndGesture()
    {
        _autoScroll.Stop();
        _bandStart = null;
        _bandActive = false;
        _band.Visibility = Visibility.Collapsed;
    }

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        if (OpensOnClick)
        {
            var tapped = e.GetPosition(_surface);
            // The second half of a habitual double click must not open something on the page that has just appeared.
            if (Geometry.IndexAt(tapped.X, tapped.Y) is >= 0 and var place && Environment.TickCount64 - _shownAt > 500)
                OpenRequested?.Invoke(place);
            return;
        }
        if (e.PointerDeviceType != PointerDeviceType.Touch)
        {
            // Not on PointerReleased: draggable elements keep that event to themselves.
            if (_collapseOnTap >= 0 && _collapseOnTap < _items.Count)
            {
                _selection.Click(_collapseOnTap);
                OnSelectionChanged();
            }
            _collapseOnTap = -1;
            return;
        }
        var position = e.GetPosition(_surface);
        var index = Geometry.IndexAt(position.X, position.Y);
        if (index < 0)
            _selection.Clear();
        else
            _selection.Click(index);
        Focus(FocusState.Pointer);
        OnSelectionChanged();
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (OpensOnClick || IsDown(VirtualKey.Control) || IsDown(VirtualKey.Shift))
            return;
        var position = e.GetPosition(_surface);
        var index = Geometry.IndexAt(position.X, position.Y);
        if (index < 0)
            return;
        e.Handled = true;
        OpenRequested?.Invoke(index);
    }

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (IsKeyboardSuspended())
            return;

        int index;
        if (e.TryGetPosition(_surface, out var position))
        {
            index = Geometry.IndexAt(position.X, position.Y);
        }
        else
        {
            // Menu key or Shift+F10: next to the current item.
            index = _selection.CurrentIndex;
            if (index < 0)
                return;
            if (!_selection.IsSelected(index))
            {
                _selection.Click(index);
                OnSelectionChanged();
            }
            ScrollToCurrent();
            var (x, y) = Geometry.PositionOf(index);
            position = new Point(x + 48, y + Geometry.ItemHeight / 2);
        }

        if (index < 0)
            return;
        e.Handled = true;
        MenuRequested?.Invoke(index, _surface, position);
    }

    // Only the icon and name (or a whole tile) are draggable; a press elsewhere in a row draws the rubber band.
    private bool StartsItemDrag(DependencyObject? source)
    {
        for (; source is not null && !ReferenceEquals(source, _surface); source = VisualTreeHelper.GetParent(source))
        {
            if (source is UIElement { CanDrag: true })
                return true;
        }
        return false;
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    // ---- Items

    private void Realize(FileListItem item, int index)
    {
        item.Index = index;
        _realized[index] = item;
        UpdateVisual(item);
    }

    private void OnSelectionChanged()
    {
        UpdateVisuals();
        SelectionChanged?.Invoke();
    }

    private void UpdateVisuals()
    {
        foreach (var item in _realized.Values)
            UpdateVisual(item);
    }

    private void UpdateVisual(FileListItem item) => item.Update(
        _selection.IsSelected(item.Index),
        _showCurrent && item.Index == _selection.CurrentIndex && FocusState != FocusState.Unfocused,
        item.Index == _hoverIndex);

    // The repeater keeps recycled elements as children, so they have to be reused or they pile up.
    private sealed class ItemFactory(FileListView owner) : IElementFactory
    {
        private readonly Stack<FileListItem> _free = new();

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var item = _free.Count > 0 ? _free.Pop() : new FileListItem(owner, owner._brush);
            item.Bind((IFileListEntry)args.Data, owner._appearance!);
            return item;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            var item = (FileListItem)args.Element;
            item.Unbind();
            _free.Push(item);
        }
    }

    private sealed class ListPeer(FileListView owner) : FrameworkElementAutomationPeer(owner), ISelectionProvider
    {
        public bool CanSelectMultiple => true;
        public bool IsSelectionRequired => false;

        public IRawElementProviderSimple[] GetSelection() => owner.RealizedSelection
            .Select(i => ProviderFromPeer(CreatePeerForElement(i)))
            .ToArray();

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;
        protected override string GetClassNameCore() => nameof(FileListView);
        protected override object GetPatternCore(PatternInterface pattern) =>
            pattern == PatternInterface.Selection ? this : base.GetPatternCore(pattern);
    }
}

/// <summary>One file in the list: background, check box and the content built by the view mode.</summary>
internal sealed class FileListItem : ContentControl
{
    private readonly FileListView _owner;
    private readonly Func<string, Brush> _brush;
    private readonly Border _slot = new();
    private readonly Border _frame;
    private readonly CheckBox _check;
    private IFileListEntry? _item;
    private bool _hover;
    private bool _selected;
    private bool _current;

    public FileListItem(FileListView owner, Func<string, Brush> brush)
    {
        _owner = owner;
        _brush = brush;
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        _check = new CheckBox
        {
            MinWidth = 20,
            Width = 20,
            MinHeight = 20,
            Height = 20,
            Padding = new Thickness(0),
            Margin = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Left,
            IsTabStop = false,
            AllowFocusOnInteraction = false,
            Opacity = 0
        };
        AutomationProperties.SetName(_check, Tr("Выбрать"));
        _check.Click += (_, _) => _owner.ToggleFromCheckBox(Index);
        _check.DoubleTapped += (_, e) => e.Handled = true;

        var grid = new Grid();
        grid.Children.Add(_slot);
        grid.Children.Add(_check);
        _frame = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = grid };
        Content = _frame;

    }

    public int Index { get; set; } = -1;

    public void Bind(IFileListEntry item, FileListAppearance appearance)
    {
        _item = item;
        _check.Visibility = _owner.OpensOnClick ? Visibility.Collapsed : Visibility.Visible;
        _check.OpacityTransition = null;
        _frame.BackgroundTransition = null; // A reused row must not fade from the state of another file.
        _check.VerticalAlignment = appearance.CheckBoxPosition;
        _slot.Child = appearance.BuildContent(item);
        AutomationProperties.SetName(this, item.Name);
    }

    public void Unbind()
    {
        _item = null;
        _slot.Child = null;
        Index = -1;
    }

    public void Update(bool selected, bool current, bool hover)
    {
        if (_hover != hover)
        {
            _frame.BackgroundTransition ??= Motion.Hover();
            _check.OpacityTransition ??= Motion.HoverOpacity();
        }
        _hover = hover;
        _selected = selected;
        _current = current;
        Draw();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ItemPeer(this);

    private void Draw()
    {
        _frame.Background = _selected
            ? _brush(_hover ? "AccentStrongBgBrush" : "AccentSubtleBrush")
            : _brush(_hover ? "HoverBrush" : "HoverOffBrush");
        _frame.BorderBrush = _current ? _brush("AccentBrush") : Transparent;
        _check.IsChecked = _selected;
        _check.Opacity = _selected || _hover ? 1 : 0;
    }

    private static SolidColorBrush Transparent => new(Microsoft.UI.Colors.Transparent);

    private sealed class ItemPeer(FileListItem item) : FrameworkElementAutomationPeer(item), ISelectionItemProvider, IInvokeProvider
    {
        public bool IsSelected => item._owner.IsItemSelected(item.Index);
        public IRawElementProviderSimple SelectionContainer => ProviderFromPeer(CreatePeerForElement(item._owner));

        public void Select() => item._owner.SelectFromAutomation(item.Index, null);
        public void AddToSelection() => item._owner.SelectFromAutomation(item.Index, true);
        public void RemoveFromSelection() => item._owner.SelectFromAutomation(item.Index, false);
        public void Invoke() => item._owner.OpenFromAutomation(item.Index);

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
        protected override string GetClassNameCore() => nameof(FileListItem);
        protected override string GetItemTypeCore() => item._item?.Kind ?? string.Empty;
        protected override int GetPositionInSetCore() => item.Index + 1;
        protected override int GetSizeOfSetCore() => item._owner.Items.Count;
        protected override object GetPatternCore(PatternInterface pattern) =>
            pattern is PatternInterface.SelectionItem or PatternInterface.Invoke ? this : base.GetPatternCore(pattern);
    }
}

/// <summary>Places items by <see cref="FileGridGeometry"/> and realizes only the visible rows.</summary>
internal sealed partial class FileGridLayout : VirtualizingLayout
{
    private readonly List<UIElement> _realized = [];
    private double _minItemWidth;
    private double _itemHeight = 40;
    private double _gap;
    private double _headerHeight;
    private IReadOnlyList<int> _sections = [];
    private FileGridGeometry? _geometry;

    public void Configure(FileListAppearance appearance, IReadOnlyList<FileSection> sections)
    {
        _headerHeight = appearance.HeaderHeight;
        _sections = _headerHeight > 0 ? sections.Select(s => s.Start).ToList() : [];
        _geometry = null;
        _minItemWidth = appearance.MinItemWidth;
        _itemHeight = appearance.ItemHeight;
        _gap = appearance.Gap;
        InvalidateMeasure();
    }

    public FileGridGeometry GeometryFor(int count, double width)
    {
        if (_geometry?.Count != count || _geometry.Width != width)
            _geometry = new FileGridGeometry(count, width, _minItemWidth, _itemHeight, _gap, _sections, _headerHeight);
        return _geometry;
    }

    protected override Size MeasureOverride(VirtualizingLayoutContext context, Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width;
        var geometry = GeometryFor(context.ItemCount, width);
        _realized.Clear();
        foreach (var index in Visible(context, geometry))
        {
            var element = context.GetOrCreateElementAt(index);
            element.Measure(new Size(geometry.ItemWidth, geometry.ItemHeight));
            _realized.Add(element);
        }
        return new Size(width, geometry.Height);
    }

    protected override Size ArrangeOverride(VirtualizingLayoutContext context, Size finalSize)
    {
        var geometry = GeometryFor(context.ItemCount, finalSize.Width);
        foreach (var index in Visible(context, geometry))
        {
            var (x, y) = geometry.PositionOf(index);
            context.GetOrCreateElementAt(index).Arrange(new Rect(x, y, geometry.ItemWidth, geometry.ItemHeight));
        }
        return finalSize;
    }

    // The repeater leaves this to the layout: elements that are not returned here keep showing the old items.
    protected override void OnItemsChangedCore(VirtualizingLayoutContext context, object source, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
    {
        foreach (var element in _realized)
            context.RecycleElement(element);
        _realized.Clear();
        InvalidateMeasure();
    }

    private static IEnumerable<int> Visible(VirtualizingLayoutContext context, FileGridGeometry geometry)
    {
        var view = context.RealizationRect;
        if (view.Height <= 0)
            yield break;
        var (first, last) = geometry.ItemsIn(view.Top, view.Bottom);
        for (var i = first; i <= last; i++)
            yield return i;
    }
}
