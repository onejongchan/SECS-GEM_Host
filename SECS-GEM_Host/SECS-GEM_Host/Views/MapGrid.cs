using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using SecsGem.Simulation;
using SECS_GEM_Host.ViewModels;

namespace SECS_GEM_Host.Views;

/// <summary>
/// 맵을 칸으로 그린다. 칸마다 요소를 만들지 않고 보이는 칸만 한 번에 그려서 수십만 칸도 바로 보인다.
/// 행과 열 번호는 스크롤해도 위와 왼쪽에 남는다.
/// PaintCommand가 있으면 끌어서 고른 네모에 하고, 키보드로는 방향키(Shift로 넓히기)와 Space로 한다.
/// </summary>
public sealed class MapGrid : FrameworkElement
{
    const int HeaderHeight = 18, MinCell = 4, MaxCell = 60, EdgeSpace = 12; // 좁은 칸의 마지막 번호가 잘리지 않게

    static readonly Typeface Font = new("Malgun Gothic");
    static readonly Pen LinePen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0xBD, 0xBD, 0xBD))), 1)), CursorPen = Frozen(new Pen(Brushes.Black, 2)), InnerPen = Frozen(new Pen(Brushes.White, 1));
    static readonly Brush Muted = Frozen(new SolidColorBrush(Color.FromRgb(0x5C, 0x5C, 0x5C)));

    public static readonly DependencyProperty MapProperty = Register<SubstrateMap?>(nameof(Map), null, OnMapChanged);
    public static readonly DependencyProperty BinsProperty = Register<IEnumerable<BinRow>?>(nameof(Bins), null);
    public static readonly DependencyProperty VersionProperty = Register(nameof(Version), 0, OnMapChanged);
    public static readonly DependencyProperty ViewWidthProperty = Register(nameof(ViewWidth), 0.0);
    public static readonly DependencyProperty ViewHeightProperty = Register(nameof(ViewHeight), 0.0);
    public static readonly DependencyProperty ViewLeftProperty = DependencyProperty.Register(nameof(ViewLeft), typeof(double), typeof(MapGrid), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ViewTopProperty = DependencyProperty.Register(nameof(ViewTop), typeof(double), typeof(MapGrid), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PaintCommandProperty = DependencyProperty.Register(nameof(PaintCommand), typeof(ICommand), typeof(MapGrid));
    static readonly DependencyPropertyKey PointedKey = DependencyProperty.RegisterReadOnly(nameof(Pointed), typeof(string), typeof(MapGrid), new PropertyMetadata(""));
    public static readonly DependencyProperty PointedProperty = PointedKey.DependencyProperty;

    readonly DrawingVisual _marks = new(); // 커서와 끄는 네모: 움직일 때마다 맵을 다시 그리지 않는다
    int _cell = MinCell, _left;
    double _zoomed; // 크게, 작게로 정한 칸의 크기. 0이면 보이는 자리에 맞춘다
    (int Row, int Column) _from, _to, _pointed;
    bool _isDragging;

    public MapGrid()
    {
        AddVisualChild(_marks);
        (Focusable, FocusVisualStyle, ClipToBounds) = (true, null, true);
        IsKeyboardFocusedChanged += (_, _) => ShowMarks();
    }

    public SubstrateMap? Map { get => (SubstrateMap?)GetValue(MapProperty); set => SetValue(MapProperty, value); }

    /// <summary>코드의 색과 이름.</summary>
    public IEnumerable<BinRow>? Bins { get => (IEnumerable<BinRow>?)GetValue(BinsProperty); set => SetValue(BinsProperty, value); }

    /// <summary>맵을 고칠 때마다 바뀌는 번호.</summary>
    public int Version { get => (int)GetValue(VersionProperty); set => SetValue(VersionProperty, value); }

    /// <summary>보이는 자리의 크기: 스크롤하는 창의 너비와 높이.</summary>
    public double ViewWidth { get => (double)GetValue(ViewWidthProperty); set => SetValue(ViewWidthProperty, value); }

    public double ViewHeight { get => (double)GetValue(ViewHeightProperty); set => SetValue(ViewHeightProperty, value); }

    /// <summary>스크롤한 만큼: 보이는 자리의 왼쪽 위.</summary>
    public double ViewLeft { get => (double)GetValue(ViewLeftProperty); set => SetValue(ViewLeftProperty, value); }

    public double ViewTop { get => (double)GetValue(ViewTopProperty); set => SetValue(ViewTopProperty, value); }

    /// <summary>고른 네모(<see cref="MapArea"/>)에 할 일. 없으면 보기만 한다.</summary>
    public ICommand? PaintCommand { get => (ICommand?)GetValue(PaintCommandProperty); set => SetValue(PaintCommandProperty, value); }

    /// <summary>가리키는 칸의 자리.</summary>
    public Point PointedAt => CellRect(_pointed.Row, _pointed.Column, _pointed.Row, _pointed.Column).TopLeft;

    /// <summary>칸을 지금 크기의 몇 배로. 0이면 맵이 한 번에 보이게 맞춘다.</summary>
    public void Zoom(double factor)
    {
        _zoomed = factor == 0 ? 0 : Math.Clamp(_cell * factor, MinCell, MaxCell);
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>가리키는 칸. 예: 2행 4열, 0002 Reject (Fail)</summary>
    public string Pointed => (string)GetValue(PointedProperty);

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _marks;

    protected override Size MeasureOverride(Size available)
    {
        if (Map is not { } map) return new Size();
        _left = $"{map.RowCount}".Length * 7 + 10;
        double fit = Math.Min((ViewWidth - _left - EdgeSpace - 4) / map.ColumnCount, (ViewHeight - HeaderHeight - EdgeSpace - 4) / map.RowCount);
        _cell = (int)(_zoomed > 0 ? _zoomed : Math.Clamp(fit, MinCell, 36));
        return new Size(_left + map.ColumnCount * _cell + EdgeSpace, HeaderHeight + map.RowCount * _cell + EdgeSpace);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (Map is not { } map) return;
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // 빈 자리에도 마우스가 걸리게
        int top = (int)(ViewTop / _cell), bottom = Math.Min(map.RowCount, (int)Math.Ceiling((ViewTop + ViewHeight) / _cell));
        int left = (int)(ViewLeft / _cell), right = Math.Min(map.ColumnCount, (int)Math.Ceiling((ViewLeft + ViewWidth) / _cell));
        if (top >= bottom || left >= right) return;

        var looks = new Dictionary<string, Look>(map.Codes);
        Look LookOf(string code) => looks.TryGetValue(code, out var look) ? look : looks[code] = new Look(BinOf(code));
        double X(double column) => _left + column * _cell;
        double Y(double row) => HeaderHeight + row * _cell;

        drawing.DrawRectangle(Brushes.White, null, new Rect(X(left), Y(top), (right - left) * _cell, (bottom - top) * _cell));
        for (int row = top; row < bottom; row++)
            for (int start = left, end; start < right; start = end) // 이어진 같은 칸은 한 번에 칠한다
            {
                string code = map[row, start];
                for (end = start + 1; end < right && map[row, end] == code; end++) { }
                drawing.DrawRectangle(LookOf(code).Fill, null, new Rect(X(start), Y(row), (end - start) * _cell, _cell));
            }

        if (_cell > MinCell)
        {
            for (int row = top; row <= bottom; row++) drawing.DrawLine(LinePen, new Point(X(left), Y(row) + 0.5), new Point(X(right), Y(row) + 0.5));
            for (int column = left; column <= right; column++) drawing.DrawLine(LinePen, new Point(X(column) + 0.5, Y(top)), new Point(X(column) + 0.5, Y(bottom)));
        }
        else drawing.DrawRectangle(null, LinePen, new Rect(X(0) + 0.5, Y(0) + 0.5, map.ColumnCount * _cell, map.RowCount * _cell));

        if (_cell >= 13 && _cell >= Text(new string('0', map.Width), Muted).Width + 3)
            for (int row = top; row < bottom; row++)
                for (int column = left; column < right; column++)
                {
                    var look = LookOf(map[row, column]);
                    var text = look.Text ??= Text(map[row, column], look.Ink);
                    drawing.DrawText(text, new Point(X(column) + Math.Round((_cell - text.Width) / 2), Y(row) + Math.Round((_cell - text.Height) / 2)));
                }

        // 번호: 스크롤한 칸 위에 덮어 그리고, 겹치지 않을 만큼씩 건너뛴다
        int[] steps = { 1, 2, 5, 10, 20, 50, 100 };
        int across = steps.First(step => step * _cell >= $"{map.ColumnCount}".Length * 7 + 5 || step == 100), down = steps.First(step => step * _cell >= 14 || step == 100);
        drawing.DrawRectangle(Brushes.White, null, new Rect(ViewLeft, ViewTop, RenderSize.Width - ViewLeft, HeaderHeight));
        for (int column = left + 1; column <= right; column++)
            if (column == 1 || column % across == 0)
            {
                var text = Text($"{column}", Muted);
                drawing.DrawText(text, new Point(X(column - 0.5) - text.Width / 2, ViewTop + 1));
            }
        drawing.DrawRectangle(Brushes.White, null, new Rect(ViewLeft, ViewTop, _left, RenderSize.Height - ViewTop));
        drawing.PushClip(new RectangleGeometry(new Rect(ViewLeft, ViewTop + (ViewTop > 0 ? HeaderHeight : 0), _left, RenderSize.Height)));
        for (int row = top + 1; row <= bottom; row++)
            if (row == 1 || row % down == 0)
            {
                var text = Text($"{row}", Muted);
                drawing.DrawText(text, new Point(ViewLeft + _left - 5 - text.Width, Y(row - 0.5) - text.Height / 2));
            }
        drawing.Pop();
        ShowMarks();
    }

    FormattedText Text(string text, Brush brush) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, 11, brush, null, TextFormattingMode.Display, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    BinRow? BinOf(string code) => Bins?.FirstOrDefault(bin => Map!.Codes.Equals(bin.Code, code));

    // ---------- 고르기 ----------

    MapArea Area => new(Math.Min(_from.Row, _to.Row), Math.Min(_from.Column, _to.Column), Math.Max(_from.Row, _to.Row), Math.Max(_from.Column, _to.Column));

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (Map == null) return;
        Go(CellAt(e.GetPosition(this)), widen: Keyboard.Modifiers == ModifierKeys.Shift);
        _isDragging = PaintCommand != null && CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Map == null) return;
        var cell = CellAt(e.GetPosition(this));
        if (_isDragging) Go(cell, widen: true);
        else Point(cell);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (Map != null) Point(_to);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_isDragging) return;
        _isDragging = false;
        ReleaseMouseCapture();
        Paint();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _isDragging = false; // 다른 창으로 넘어갔다: 끌던 것은 하지 않는다
        ShowMarks();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Map is not { } map) return;
        var (row, column) = _to;
        switch (e.Key)
        {
            case Key.Escape when _isDragging: ReleaseMouseCapture(); break;
            case Key.Space when PaintCommand != null: Paint(); break;
            case Key.Up: Move(row - 1, column); break;
            case Key.Down: Move(row + 1, column); break;
            case Key.Left: Move(row, column - 1); break;
            case Key.Right: Move(row, column + 1); break;
            case Key.Home: Move(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 0 : row, 0); break;
            case Key.End: Move(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? map.RowCount - 1 : row, map.ColumnCount - 1); break;
            default: return;
        }
        e.Handled = true;

        void Move(int toRow, int toColumn)
        {
            Go((Math.Clamp(toRow, 0, map.RowCount - 1), Math.Clamp(toColumn, 0, map.ColumnCount - 1)), widen: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            var cell = CellRect(_to.Row, _to.Column, _to.Row, _to.Column);
            BringIntoView(new Rect(cell.X - _left, cell.Y - HeaderHeight, cell.Width + _left, cell.Height + HeaderHeight)); // 번호에 가리지 않게
        }
    }

    void Paint()
    {
        if (PaintCommand is { } command && command.CanExecute(Area)) command.Execute(Area);
        _from = _to;
        ShowMarks();
    }

    void Go((int Row, int Column) cell, bool widen)
    {
        _to = cell;
        if (!widen) _from = cell;
        Point(cell);
        ShowMarks();
    }

    void Point((int Row, int Column) cell)
    {
        _pointed = cell;
        string code = Map![cell.Row, cell.Column];
        SetValue(PointedKey, $"{cell.Row + 1}행 {cell.Column + 1}열, {BinOf(code)?.Text ?? code}");
        if (UIElementAutomationPeer.FromElement(this) is { } peer) peer.RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, "", Pointed);
    }

    // 번호를 가리키면 가장 가까운 보이는 칸
    (int, int) CellAt(Point at) => (Math.Clamp((int)((Math.Max(at.Y, ViewTop + HeaderHeight) - HeaderHeight) / _cell), 0, Map!.RowCount - 1), Math.Clamp((int)((Math.Max(at.X, ViewLeft + _left) - _left) / _cell), 0, Map.ColumnCount - 1));

    Rect CellRect(int top, int left, int bottom, int right) => new(_left + left * _cell, HeaderHeight + top * _cell, (right - left + 1) * _cell + 1, (bottom - top + 1) * _cell + 1);

    void ShowMarks()
    {
        using var drawing = _marks.RenderOpen();
        if (Map == null || !IsKeyboardFocused && !_isDragging) return;
        drawing.PushClip(new RectangleGeometry(new Rect(ViewLeft + _left, ViewTop + HeaderHeight, RenderSize.Width, RenderSize.Height))); // 번호 위로는 그리지 않는다
        var area = Area;
        var rect = CellRect(area.Top, area.Left, area.Bottom, area.Right);
        drawing.DrawRectangle(null, CursorPen, rect);
        if (rect.Width > 8 && rect.Height > 8) drawing.DrawRectangle(null, InnerPen, Rect.Inflate(rect, -1.5, -1.5)); // 진한 칸 위에서도 보이게
    }

    static void OnMapChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var grid = (MapGrid)d;
        if (grid.Map is not { } map) return;
        (int, int) Inside((int Row, int Column) cell) => (Math.Min(cell.Row, map.RowCount - 1), Math.Min(cell.Column, map.ColumnCount - 1));
        (grid._from, grid._to) = (Inside(grid._from), Inside(grid._to));
        grid.Point(grid._to);
        grid.InvalidateMeasure(); // 크기가 바뀌었을 수 있다
        grid.InvalidateVisual();
    }

    static DependencyProperty Register<T>(string name, T value, PropertyChangedCallback? changed = null) =>
        DependencyProperty.Register(name, typeof(T), typeof(MapGrid), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, changed));

    static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    // Bin 하나의 모양
    sealed class Look
    {
        public Look(BinRow? bin)
        {
            var color = (Color)ColorConverter.ConvertFromString(bin?.Color ?? "#FFFFFF");
            Fill = Frozen(new SolidColorBrush(color));
            Ink = 0.299 * color.R + 0.587 * color.G + 0.114 * color.B > 140 ? Brushes.Black : Brushes.White;
        }

        public Brush Fill { get; }

        public Brush Ink { get; }

        public FormattedText? Text { get; set; }
    }

    // ---------- 화면을 읽는 프로그램에 알리기 ----------

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer : FrameworkElementAutomationPeer, IValueProvider
    {
        public Peer(MapGrid grid) : base(grid) { }

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;

        protected override string GetClassNameCore() => nameof(MapGrid);

        protected override string GetLocalizedControlTypeCore() => "맵";

        public override object? GetPattern(PatternInterface pattern) => pattern == PatternInterface.Value ? this : base.GetPattern(pattern);

        public string Value => ((MapGrid)Owner).Pointed;

        public bool IsReadOnly => true;

        public void SetValue(string value) => throw new InvalidOperationException();
    }
}
