// Small hand-built dark controls: the stock WPF ones draw light chrome.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;

namespace vPhoto
{
    // Base: hover / press colour eased over 100 ms, keyboard focus ring, Enter / Space = click.
    class Pressable : Border
    {
        public event Action Click;
        protected readonly SolidColorBrush fill = new SolidColorBrush(Colors.Transparent);
        protected bool over, down, on, enabled = true;
        public Brush HoverBrush = Theme.Hover;
        public Brush RestBrush = Brushes.Transparent;
        public Brush OnBrush = Theme.On;

        public Pressable()
        {
            Background = fill;
            CornerRadius = new CornerRadius(4);
            Focusable = true;
            FocusVisualStyle = null;
            BorderThickness = new Thickness(1.5);
            BorderBrush = Brushes.Transparent;
            WindowChrome.SetIsHitTestVisibleInChrome(this, true);
            Cursor = Cursors.Arrow;
            Loaded += delegate { Paint(false); };
        }

        public bool On { get { return on; } set { if (on != value) { on = value; Paint(true); } } }
        public bool Enabled
        {
            get { return enabled; }
            set { if (enabled != value) { enabled = value; Paint(true); OnEnabled(); } }
        }
        protected virtual void OnEnabled() { }

        public void Repaint() { Paint(false); }
        public void TestHover(bool on) { over = on; Paint(false); }   // test hook only

        protected void Paint(bool ease)
        {
            Brush b = !enabled ? RestBrush : down ? Theme.Press : over ? HoverBrush : on ? OnBrush : RestBrush;
            Color c = b is SolidColorBrush ? ((SolidColorBrush)b).Color : Colors.Transparent;
            if (ease && Theme.Motion) fill.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(c, new Duration(TimeSpan.FromMilliseconds(100))));
            else { fill.BeginAnimation(SolidColorBrush.ColorProperty, null); fill.Color = c; }
            BorderBrush = IsKeyboardFocused ? Theme.Accent : Brushes.Transparent;
        }

        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); over = true; Paint(true); }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); over = false; down = false; Paint(true); }
        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); Paint(false); }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); Paint(false); }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            e.Handled = true;
            if (!enabled) return;
            down = true;
            CaptureMouse();
            Paint(false);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            e.Handled = true;
            bool was = down;
            down = false;
            ReleaseMouseCapture();
            over = IsMouseOver;
            Paint(true);
            if (was && over && enabled) Fire();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if ((e.Key == Key.Enter || e.Key == Key.Space) && enabled) { Fire(); e.Handled = true; }
        }

        public void Fire() { if (Click != null) Click(); }
    }

    class IconButton : Pressable
    {
        readonly Path icon;

        public IconButton(string geometry, string tip, double w, double h)
        {
            Width = w;
            Height = h;
            icon = Icons.Make(geometry, Theme.Text, 16);
            Child = icon;
            SetTip(tip);
        }

        public void SetTip(string tip)
        {
            ToolTip = Theme.Tip(tip);
            AutomationProperties.SetName(this, tip);
        }

        public void SetIcon(string geometry) { icon.Data = Geometry.Parse(geometry); }
        protected override void OnEnabled() { icon.Stroke = enabled ? Theme.Text : Theme.Faint; }
    }

    class TextButton : Pressable
    {
        public readonly TextBlock Text;

        public TextButton(string text, Brush rest, Brush hover)
        {
            RestBrush = rest;
            HoverBrush = hover;
            OnBrush = rest;
            Padding = new Thickness(16, 6, 16, 7);
            MinWidth = 96;
            Text = Theme.Label(text, 13, Theme.Text);
            Text.HorizontalAlignment = HorizontalAlignment.Center;
            Child = Text;
            AutomationProperties.SetName(this, text);
        }
    }

    // A row of mutually exclusive choices.
    class Segmented : Border
    {
        public event Action<int> Picked;
        readonly List<Pressable> segs = new List<Pressable>();
        readonly List<TextBlock> texts = new List<TextBlock>();
        int sel = -1;

        public Segmented(string[] labels, string[] tips)
        {
            StackPanel sp = new StackPanel();
            sp.Orientation = Orientation.Horizontal;
            for (int i = 0; i < labels.Length; i++)
            {
                int k = i;
                Pressable p = new Pressable();
                p.Padding = new Thickness(12, 5, 12, 6);
                p.Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0);
                p.OnBrush = Theme.On;
                TextBlock t = Theme.Label(labels[i], 12.5, Theme.Dim);
                p.Child = t;
                p.ToolTip = Theme.Tip(tips[i]);
                AutomationProperties.SetName(p, labels[i]);
                p.Click += delegate { if (Picked != null) Picked(k); };
                segs.Add(p);
                texts.Add(t);
                sp.Children.Add(p);
            }
            Child = sp;
        }

        public int Selected
        {
            get { return sel; }
            set
            {
                sel = value;
                for (int i = 0; i < segs.Count; i++)
                {
                    segs[i].On = i == sel;
                    texts[i].Foreground = i == sel ? Theme.Text : Theme.Dim;
                    texts[i].FontWeight = i == sel ? FontWeights.SemiBold : FontWeights.Normal;
                }
            }
        }
    }

    class CheckRow : Pressable
    {
        bool check;
        readonly Path mark;
        readonly Border box;

        public CheckRow(string text)
        {
            Padding = new Thickness(4, 4, 8, 4);
            HorizontalAlignment = HorizontalAlignment.Left;
            StackPanel sp = new StackPanel();
            sp.Orientation = Orientation.Horizontal;
            box = new Border();
            box.Width = box.Height = 18;
            box.CornerRadius = new CornerRadius(4);
            box.BorderThickness = new Thickness(1);
            mark = Icons.Make("M4,8.5 L7,11.5 L12.5,5", Brushes.White, 16);
            box.Child = mark;
            sp.Children.Add(box);
            TextBlock t = Theme.Label(text, 13, Theme.Text);
            t.Margin = new Thickness(8, 0, 0, 1);
            sp.Children.Add(t);
            Child = sp;
            AutomationProperties.SetName(this, text);
            Click += delegate { Checked = !Checked; };
            Checked = false;
        }

        public bool Checked
        {
            get { return check; }
            set
            {
                check = value;
                mark.Visibility = check ? Visibility.Visible : Visibility.Hidden;
                box.Background = check ? Theme.Accent : Brushes.Transparent;
                box.BorderBrush = check ? Theme.Accent : Theme.Dim;
            }
        }
    }

    // Rounded dark popup menu.
    class Menu
    {
        readonly Popup pop = new Popup();
        readonly StackPanel rows = new StackPanel();

        public Menu()
        {
            pop.AllowsTransparency = true;
            pop.StaysOpen = false;
            pop.PopupAnimation = Theme.Motion ? PopupAnimation.Fade : PopupAnimation.None;
            Border b = new Border();
            b.Background = Theme.Flyout;
            b.BorderBrush = Theme.Line;
            b.BorderThickness = new Thickness(1);
            b.CornerRadius = new CornerRadius(8);
            b.Padding = new Thickness(4);
            b.Margin = new Thickness(12);
            b.MinWidth = 220;
            DropShadowEffect sh = new DropShadowEffect();
            sh.BlurRadius = 16; sh.ShadowDepth = 3; sh.Opacity = 0.45; sh.Color = Colors.Black;
            b.Effect = sh;
            b.Child = rows;
            pop.Child = b;
        }

        public void Add(string text, string keys, Action act) { Add(text, keys, act, true); }

        public void Add(string text, string keys, Action act, bool enabled)
        {
            Pressable p = new Pressable();
            p.Padding = new Thickness(10, 6, 10, 7);
            p.Enabled = enabled;
            DockPanel d = new DockPanel();
            TextBlock k = Theme.Label(keys ?? "", 12, Theme.Dim);
            k.Margin = new Thickness(24, 0, 0, 0);
            DockPanel.SetDock(k, Dock.Right);
            d.Children.Add(k);
            d.Children.Add(Theme.Label(text, 13, enabled ? Theme.Text : Theme.Faint));
            p.Child = d;
            AutomationProperties.SetName(p, text);
            p.Click += delegate { pop.IsOpen = false; act(); };
            rows.Children.Add(p);
        }

        public void Separator()
        {
            Border s = new Border();
            s.Height = 1;
            s.Background = Theme.Line;
            s.Margin = new Thickness(6, 4, 6, 4);
            rows.Children.Add(s);
        }

        public void Open(UIElement target, PlacementMode mode)
        {
            pop.PlacementTarget = target;
            pop.Placement = mode;
            pop.HorizontalOffset = mode == PlacementMode.MousePoint ? -12 : 0;
            pop.VerticalOffset = mode == PlacementMode.MousePoint ? -12 : (mode == PlacementMode.Right ? -12 : 0);
            if (mode == PlacementMode.Right) pop.HorizontalOffset = -6;
            pop.IsOpen = true;
        }

        // Below the button, right edges aligned (for buttons near the right end of the window bar).
        public void OpenBelowRight(UIElement target)
        {
            pop.PlacementTarget = target;
            pop.Placement = PlacementMode.Custom;
            pop.CustomPopupPlacementCallback = delegate(Size popup, Size t, Point offset)
            {
                return new CustomPopupPlacement[] { new CustomPopupPlacement(new Point(t.Width - popup.Width + 12, t.Height - 8), PopupPrimaryAxis.Horizontal) };
            };
            pop.IsOpen = true;
        }

        public bool IsOpen { get { return pop.IsOpen; } set { pop.IsOpen = value; } }
    }

    // "Deleted ... · Undo · 5": counts down, then reports Expired; a thin bar shrinks over the same 5 s.
    class UndoToast : Border
    {
        public event Action Undo, Expired;
        readonly TextBlock msg, count;
        readonly ScaleTransform barScale = new ScaleTransform(1, 1);
        readonly DispatcherTimer tick = new DispatcherTimer();
        int left;
        public const int Seconds = 5;

        public UndoToast()
        {
            Background = Theme.Flyout;
            BorderBrush = Theme.Line;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(8);
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Bottom;
            Margin = new Thickness(0, 0, 0, 28);
            Opacity = 0;
            Visibility = Visibility.Collapsed;
            ClipToBounds = true;
            Grid g = new Grid();
            g.RowDefinitions.Add(new RowDefinition());
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            StackPanel sp = new StackPanel();
            sp.Orientation = Orientation.Horizontal;
            sp.Margin = new Thickness(14, 5, 6, 5);
            msg = Theme.Label("", 13, Theme.Text);
            msg.MaxWidth = 320;
            msg.Margin = new Thickness(0, 0, 10, 1);
            sp.Children.Add(msg);
            TextButton u = new TextButton("Undo", Theme.On, Theme.Hover);
            u.MinWidth = 0;
            u.Padding = new Thickness(12, 4, 12, 5);
            u.Text.FontWeight = FontWeights.SemiBold;
            u.ToolTip = Theme.Tip("Undo delete (Ctrl+Z)");
            u.Click += delegate { if (Undo != null) Undo(); };
            sp.Children.Add(u);
            count = Theme.Label("", 12, Theme.Dim);
            count.Width = 22;
            count.TextAlignment = TextAlignment.Center;
            count.Margin = new Thickness(4, 0, 0, 1);
            System.Windows.Documents.Typography.SetNumeralAlignment(count, FontNumeralAlignment.Tabular);
            AutomationProperties.SetName(count, "Seconds left");
            sp.Children.Add(count);
            g.Children.Add(sp);
            Border bar = new Border();
            bar.Height = 2;
            bar.Background = Theme.Accent;
            bar.RenderTransform = barScale;
            Grid.SetRow(bar, 1);
            g.Children.Add(bar);
            Child = g;
            AutomationProperties.SetLiveSetting(msg, AutomationLiveSetting.Polite);
            tick.Interval = TimeSpan.FromSeconds(1);
            tick.Tick += delegate
            {
                left--;
                count.Text = left.ToString();
                if (left > 0) return;
                Hide();
                if (Expired != null) Expired();
            };
        }

        public bool Showing { get { return tick.IsEnabled; } }

        public void Show(string text)
        {
            msg.Text = text;
            left = Seconds;
            count.Text = left.ToString();
            Visibility = Visibility.Visible;
            Theme.To(this, OpacityProperty, 1, Theme.Fast, null);
            // Reduced motion: the bar stays full and the number alone counts down.
            if (Theme.Motion) barScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0, new Duration(TimeSpan.FromSeconds(Seconds))));
            else { barScale.BeginAnimation(ScaleTransform.ScaleXProperty, null); barScale.ScaleX = 1; }
            tick.Stop();
            tick.Start();
        }

        public void Hide()
        {
            tick.Stop();
            Theme.To(this, OpacityProperty, 0, new Duration(TimeSpan.FromMilliseconds(180)), delegate { if (!tick.IsEnabled && Opacity < 0.01) Visibility = Visibility.Collapsed; });
        }
    }

    // Short message at the bottom of the photo area.
    class Toast : Border
    {
        readonly TextBlock text;
        readonly DispatcherTimer hide = new DispatcherTimer();

        public Toast()
        {
            Background = Theme.Flyout;
            BorderBrush = Theme.Line;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(14, 7, 14, 8);
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Bottom;
            Margin = new Thickness(0, 0, 0, 28);
            IsHitTestVisible = false;
            Opacity = 0;
            Visibility = Visibility.Collapsed;
            text = Theme.Label("", 13, Theme.Text);
            Child = text;
            AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
            hide.Interval = TimeSpan.FromMilliseconds(1600);
            hide.Tick += delegate
            {
                hide.Stop();
                Theme.To(this, OpacityProperty, 0, new Duration(TimeSpan.FromMilliseconds(220)), delegate { if (Opacity < 0.01) Visibility = Visibility.Collapsed; });
            };
        }

        public void Show(string msg)
        {
            text.Text = msg;
            Visibility = Visibility.Visible;
            Theme.To(this, OpacityProperty, 1, Theme.Fast, null);
            hide.Stop();
            hide.Start();
        }
    }

    // In-window modal card over a scrim (Enter / Esc are handled by the window through Accept / Cancel).
    class Card : Grid
    {
        public Action OnAccept, OnCancel;
        public readonly StackPanel Body = new StackPanel();
        readonly StackPanel buttons = new StackPanel();
        public TextButton Primary;

        public Card(string title, double width)
        {
            Background = Theme.Scrim;
            Opacity = 0;
            Border b = new Border();
            b.Width = width;
            b.HorizontalAlignment = HorizontalAlignment.Center;
            b.VerticalAlignment = VerticalAlignment.Center;
            b.Background = Theme.Flyout;
            b.BorderBrush = Theme.Line;
            b.BorderThickness = new Thickness(1);
            b.CornerRadius = new CornerRadius(8);
            b.Padding = new Thickness(24, 20, 24, 20);
            DropShadowEffect sh = new DropShadowEffect();
            sh.BlurRadius = 24; sh.ShadowDepth = 4; sh.Opacity = 0.5; sh.Color = Colors.Black;
            b.Effect = sh;
            StackPanel sp = new StackPanel();
            TextBlock t = Theme.Label(title, 18, Theme.Text);
            t.FontWeight = FontWeights.SemiBold;
            t.Margin = new Thickness(0, 0, 0, 12);
            sp.Children.Add(t);
            // The body scrolls when the window is shorter than the card.
            ScrollViewer sv = new ScrollViewer();
            sv.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            sv.Focusable = false;
            sv.Content = Body;
            sp.Children.Add(sv);
            SizeChanged += delegate { sv.MaxHeight = Math.Max(60, ActualHeight - 190); };
            buttons.Orientation = Orientation.Horizontal;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Margin = new Thickness(0, 20, 0, 0);
            sp.Children.Add(buttons);
            b.Child = sp;
            Children.Add(b);
            b.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; };
            MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; Cancel(); };
            AutomationProperties.SetName(this, title);
        }

        public TextBlock Line(string text, Brush fg)
        {
            TextBlock t = Theme.Label(text, 13, fg);
            t.TextWrapping = TextWrapping.Wrap;
            t.TextTrimming = TextTrimming.None;
            t.Margin = new Thickness(0, 0, 0, 6);
            Body.Children.Add(t);
            return t;
        }

        public TextButton Button(string text, bool primary, bool danger, Action act)
        {
            TextButton b = new TextButton(text, danger ? Theme.Danger : primary ? Theme.Accent : Theme.On,
                danger ? Theme.DangerHover : primary ? Theme.AccentHover : Theme.Hover);
            b.Margin = new Thickness(8, 0, 0, 0);
            b.Click += act;
            buttons.Children.Add(b);
            if (primary || danger) Primary = b;
            return b;
        }

        public void Accept() { if (OnAccept != null) OnAccept(); }
        public void Cancel() { if (OnCancel != null) OnCancel(); }
    }
}
