// The window: window bar with file facts and actions, photo stage (single or compare), properties pane over the photo.
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace vPhoto
{
    enum Cmp { None = -1, Reference = 0, Overlay = 1 }

    partial class MainWindow : Window
    {
        readonly Loader loader;
        readonly List<string> items = new List<string>();
        int index = -1, lastDir = 1;
        bool selection;
        long listToken;
        List<string> burst;
        readonly DateTime started = DateTime.Now;

        // compare
        Cmp mode = Cmp.None, lastMode = Cmp.Reference;
        string refPath;
        bool refRight, lineH;
        double split = 0.5;
        int flip = -1;                     // Shift held: -1 = both panes, 0 = left photo only, 1 = right photo only
        bool splitDrag;
        string entryPath;                  // photo on screen when compare opened

        // delete with undo: the file goes to the Recycle Bin when the countdown ends
        class Pending
        {
            public string Path, Ref;
            public List<string> Items;
            public int Index;
            public Cmp Mode;
            public bool RefRight, Selection;
            public long Token;
        }
        Pending pending;
        readonly UndoToast undo = new UndoToast();

        // window state
        bool full, wasMax;
        Rect normal;
        IntPtr hwnd;
        readonly WindowChrome chrome = new WindowChrome();

        // UI
        readonly Grid root = new Grid(), body = new Grid(), stage = new Grid();
        readonly Grid title = new Grid();
        readonly Border pane = new Border();
        readonly StackPanel paneRows = new StackPanel();
        TextBlock tName, tInfo, tCount, tZoom, tApp;
        Pressable zoomPill;
        Border barCount, barZoom;
        IconButton bInfo, bCompare, bMax, bFull, bDelete, bRotate, bOpen, bPrev, bNext, bCmpAction;
        readonly PhotoView A = new PhotoView(), B = new PhotoView();
        Border labelA, labelB;
        TextBlock labelAText, labelBText;
        readonly Canvas divLayer = new Canvas();
        Border divLine, divHandle, divHit;
        Border cmpBar;
        // Reference mode: a Shift-key hint (not a button) that lights up while Shift is held.
        Border shiftHint;
        System.Windows.Shapes.Path shiftIcon;
        bool shiftHeld;
        bool rightWheel;   // the wheel browsed photos while the right button was held: no menu on release
        Segmented seg;
        Grid empty, navLayer;
        readonly Toast toast = new Toast();
        Grid dropLayer;
        readonly Grid[] dropZone = new Grid[2];
        readonly Rectangle[] dropRect = new Rectangle[2];
        Rectangle emptyRect;
        IconButton bClose;
        // Compare opened with fewer than two photos: each side waits for a dropped photo (slot[0] left, slot[1] right).
        bool slots;
        readonly string[] slot = new string[2];
        Grid slotLayer;
        readonly Rectangle[] slotRect = new Rectangle[2];
        readonly Grid[] slotZone = new Grid[2];
        readonly StackPanel[] slotFull = new StackPanel[2];
        readonly TextBlock[] slotShort = new TextBlock[2];
        Card card;
        readonly DispatcherTimer idle = new DispatcherTimer(), navHide = new DispatcherTimer();
        Point lastMouse;
        const double PaneW = 300;
        const double EmptyGap = 8;   // empty screen: the visible gap (ink to ink) above and below "OR"
        const double FontLeading = 5;   // space the font adds round those lines at these sizes (measured: margin 8 gave 13 px of ink gap)
        bool paneOpen;

        public MainWindow()
        {
            loader = new Loader(Dispatcher);
            loader.Done += OnDone;

            Title = "vPhoto";
            Background = Theme.Chrome;
            FontFamily = Theme.Font;
            UseLayoutRounding = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            MinWidth = 640;
            MinHeight = 380;
            AllowDrop = true;
            BitmapSource ic = Res.Png("icon.png");
            if (ic != null) Icon = ic;
            chrome.CaptionHeight = 32;
            chrome.ResizeBorderThickness = new Thickness(6);
            chrome.GlassFrameThickness = new Thickness(0, 0, 0, 1);
            chrome.CornerRadius = new CornerRadius(0);
            chrome.UseAeroCaptionButtons = false;
            WindowChrome.SetWindowChrome(this, chrome);

            BuildTitle();
            BuildStage();
            BuildPane();

            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(pane, 1);
            body.Children.Add(stage);
            body.Children.Add(pane);
            Grid.SetRow(body, 1);
            root.Children.Add(body);
            root.Children.Add(title);
            Content = root;

            PreviewKeyDown += OnKey;
            PreviewKeyUp += OnKeyUp;
            Deactivated += delegate { SetShiftHeld(false); };   // the key-up goes to another window
            MouseMove += OnWindowMouse;
            DragEnter += OnDrag;
            DragOver += OnDrag;
            DragLeave += delegate { ClearDrop(); };
            Drop += OnDrop;
            SourceInitialized += OnSourceInitialized;
            StateChanged += delegate { FixMaxPadding(); UpdateMaxIcon(); };
            SizeChanged += delegate { FixMaxPadding(); FitTitle(); };
            Closing += delegate { SaveState(); CommitDelete(false); };

            idle.Interval = TimeSpan.FromMilliseconds(2500);
            idle.Tick += delegate { idle.Stop(); if (full && card == null) Mouse.OverrideCursor = Cursors.None; };
            navHide.Interval = TimeSpan.FromMilliseconds(1800);
            navHide.Tick += delegate { navHide.Stop(); ShowNav(false); };

            if (Prefs.Bool("Props", false)) { paneOpen = true; pane.Width = PaneW; pane.Visibility = Visibility.Visible; }
            int lm = (int)Prefs.Num("CompareMode", 0);
            if (lm >= 0 && lm <= 1) lastMode = (Cmp)lm;   // an old 2 (Side by side, removed) falls back to Reference
            lineH = Prefs.Get("SplitLine", "v") == "h";
            ShowAll(false);
        }

        string Current { get { return index >= 0 && index < items.Count ? items[index] : null; } }
        static bool Eq(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        // ================= building =================

        void BuildTitle()
        {
            title.Height = 32;
            title.Background = Theme.Chrome;
            title.VerticalAlignment = VerticalAlignment.Top;
            DockPanel d = new DockPanel();
            d.LastChildFill = true;

            bClose = new IconButton(Icons.Close, "Close", 46, 32);
            bClose.CornerRadius = new CornerRadius(0);
            bClose.BorderThickness = new Thickness(0);   // the 1.5 px focus-ring border would leave a ring of bar colour round the hover fill
            bClose.HoverBrush = Theme.Danger;
            bClose.Focusable = false;
            bClose.Click += Close;
            bMax = new IconButton(Icons.Max, "Maximize", 46, 32);
            bMax.CornerRadius = new CornerRadius(0);
            bMax.BorderThickness = new Thickness(0);
            bMax.Focusable = false;
            bMax.Click += delegate
            {
                if (full) { SetFull(false); return; }   // in full screen the restore button leaves full screen
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            };
            IconButton bMin = new IconButton(Icons.Min, "Minimize", 46, 32);
            bMin.CornerRadius = new CornerRadius(0);
            bMin.BorderThickness = new Thickness(0);
            bMin.Focusable = false;
            bMin.Click += delegate { WindowState = WindowState.Minimized; };
            foreach (UIElement u in new UIElement[] { bClose, bMax, bMin }) { DockPanel.SetDock(u, Dock.Right); d.Children.Add(u); }

            Border sep = new Border();
            sep.Width = 1;
            sep.Margin = new Thickness(6, 8, 6, 8);
            sep.Background = Theme.Line;
            DockPanel.SetDock(sep, Dock.Right);
            d.Children.Add(sep);

            // Actions, right to left: More, Properties, Full screen, Compare, Rotate, Delete, Open.
            IconButton more = BarButton(Icons.More, "More");
            more.Click += delegate { MoreMenu(more); };
            bInfo = BarButton(Icons.Info, "Properties (I)");
            bInfo.Click += TogglePane;
            bFull = BarButton(Icons.Full, "Full screen (F)");
            bFull.Click += delegate { SetFull(!full); };
            bCompare = BarButton(Icons.Compare, "Compare (P)");
            bCompare.Click += ToggleCompare;
            bCompare.MouseRightButtonUp += delegate(object o, MouseButtonEventArgs e) { CompareMenu(bCompare); e.Handled = true; };
            bRotate = BarButton(Icons.Rotate, "Rotate (R)");
            bRotate.Click += delegate { Rotate(1); };
            bDelete = BarButton(Icons.Delete, "Delete (Delete)");
            bDelete.Click += AskDelete;
            bOpen = BarButton(Icons.Open, "Open (Ctrl+O)");
            bOpen.Click += OpenDialog;
            foreach (UIElement u in new UIElement[] { more, bInfo, bFull, bCompare, bRotate, bDelete, bOpen }) { DockPanel.SetDock(u, Dock.Right); d.Children.Add(u); }

            zoomPill = new Pressable();
            zoomPill.Padding = new Thickness(4, 3, 4, 4);
            zoomPill.Margin = new Thickness(0, 4, 0, 4);
            zoomPill.MinWidth = 40;
            tZoom = Theme.Label("", 12, Theme.Text);
            tZoom.HorizontalAlignment = HorizontalAlignment.Center;
            tZoom.FontFeatures();
            zoomPill.Child = tZoom;
            zoomPill.ToolTip = Theme.Tip("Zoom · click: fit / 100% (Z)");
            AutomationProperties.SetName(zoomPill, "Zoom");
            zoomPill.Click += ToggleZoom;
            DockPanel.SetDock(zoomPill, Dock.Right);
            d.Children.Add(zoomPill);
            barZoom = FactBar();
            DockPanel.SetDock(barZoom, Dock.Right);
            d.Children.Add(barZoom);

            tCount = Theme.Label("", 12, Theme.Dim);
            tCount.Margin = new Thickness(0, 0, 0, 1);
            tCount.FontFeatures();
            DockPanel.SetDock(tCount, Dock.Right);
            d.Children.Add(tCount);
            barCount = FactBar();
            DockPanel.SetDock(barCount, Dock.Right);
            d.Children.Add(barCount);
            tInfo = Theme.Label("", 12, Theme.Dim);
            tInfo.Margin = new Thickness(16, 0, 0, 1);
            DockPanel.SetDock(tInfo, Dock.Right);
            d.Children.Add(tInfo);

            StackPanel left = new StackPanel();
            left.Orientation = Orientation.Horizontal;
            Image logo = new Image();
            logo.Source = Res.Png("icon.png");
            logo.Width = logo.Height = 16;
            logo.Margin = new Thickness(12, 0, 8, 0);
            RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
            left.Children.Add(logo);
            tApp = Theme.Label("vPhoto", 12, Theme.Dim);
            tApp.Margin = new Thickness(0, 0, 0, 1);
            left.Children.Add(tApp);
            DockPanel.SetDock(left, Dock.Left);
            d.Children.Add(left);
            tName = Theme.Label("", 12, Theme.Text);
            tName.Margin = new Thickness(10, 0, 0, 1);
            tName.FontWeight = FontWeights.SemiBold;
            d.Children.Add(tName);
            title.Children.Add(d);
        }

        // Hairline vertical bar between the file facts in the window bar: light and thin (1 device pixel).
        static Border FactBar()
        {
            Border b = new Border();
            b.Width = 0.5;   // half a pixel: drawn anti-aliased, so it reads as a very fine line
            b.Height = 11;
            b.Margin = new Thickness(9, 0, 9, 0);
            b.Background = Theme.FactLine;
            b.SnapsToDevicePixels = false;
            b.UseLayoutRounding = false;
            b.VerticalAlignment = VerticalAlignment.Center;
            b.IsHitTestVisible = false;
            return b;
        }

        // parts[i] is shown after icons[i] (null = text only), the parts separated by thin bars.
        static void SetFacts(TextBlock t, List<string> parts, List<string> icons)
        {
            t.Inlines.Clear();
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0)
                {
                    InlineUIContainer c = new InlineUIContainer(FactBar());
                    c.BaselineAlignment = BaselineAlignment.Center;
                    t.Inlines.Add(c);
                }
                if (icons[i] != null) AddFactIcon(t, icons[i]);
                t.Inlines.Add(new Run(parts[i]));
            }
        }

        static void AddFactIcon(TextBlock t, string icon)
        {
            System.Windows.Shapes.Path p = Icons.Make(icon, Theme.Dim, 14);
            p.Margin = new Thickness(0, 0, 5, 0);
            InlineUIContainer c = new InlineUIContainer(p);
            c.BaselineAlignment = BaselineAlignment.Center;
            t.Inlines.Add(c);
        }

        static IconButton BarButton(string icon, string tip)
        {
            IconButton b = new IconButton(icon, tip, 34, 28);
            b.Margin = new Thickness(2, 2, 0, 2);
            return b;
        }

        void BuildStage()
        {
            stage.Background = Theme.Bg;
            stage.ClipToBounds = true;
            stage.ColumnDefinitions.Add(new ColumnDefinition());
            stage.ColumnDefinitions.Add(new ColumnDefinition());
            foreach (PhotoView v in new PhotoView[] { A, B })
            {
                PhotoView me = v;
                v.UserChanged += delegate { if (mode != Cmp.None && flip < 0) Other(me).Follow(me); };
                v.Changed += delegate { if (me == Primary) UpdateZoom(); };
                v.NeedFull += delegate { if (me.Path != null) loader.Want(me.Path, 1, 1); };
                stage.Children.Add(v);
            }
            Grid.SetColumn(B, 1);

            labelA = Chip(out labelAText);
            labelB = Chip(out labelBText);
            stage.Children.Add(labelA);
            stage.Children.Add(labelB);

            // Overlay divider.
            Grid.SetColumnSpan(divLayer, 2);
            divLayer.Visibility = Visibility.Collapsed;
            divHit = new Border();
            divHit.Background = Brushes.Transparent;
            divLine = new Border();
            divLine.Background = new SolidColorBrush(Color.FromArgb(0xe6, 0xff, 0xff, 0xff));
            divLine.IsHitTestVisible = false;
            divHandle = new Border();
            divHandle.Width = divHandle.Height = 32;
            divHandle.CornerRadius = new CornerRadius(16);
            divHandle.Background = Theme.Chrome;
            divHandle.BorderBrush = Brushes.White;
            divHandle.BorderThickness = new Thickness(1.5);
            divHandle.Child = Icons.Make(Icons.Grab, Theme.Text, 16);
            divHandle.ToolTip = Theme.Tip("Drag to compare · [ and ] move the line");
            divLayer.Children.Add(divLine);
            divLayer.Children.Add(divHit);
            divLayer.Children.Add(divHandle);
            foreach (Border b in new Border[] { divHit, divHandle })
            {
                b.Cursor = Cursors.SizeWE;
                b.MouseLeftButtonDown += delegate(object o, MouseButtonEventArgs e) { StartSplit((UIElement)o, e); };
                b.MouseMove += delegate(object o, MouseEventArgs e) { MoveSplit(e); };
                b.MouseLeftButtonUp += delegate(object o, MouseButtonEventArgs e) { EndSplit((UIElement)o); };
            }
            stage.Children.Add(divLayer);
            stage.MouseLeftButtonDown += delegate(object o, MouseButtonEventArgs e) { if (mode == Cmp.Overlay && flip < 0 && !e.Handled) StartSplit(stage, e); };
            stage.MouseMove += delegate(object o, MouseEventArgs e) { if (splitDrag) MoveSplit(e); OnStageMouse(e); };
            stage.MouseLeftButtonUp += delegate { if (splitDrag) EndSplit(stage); };
            stage.MouseLeave += delegate { navHide.Stop(); navHide.Start(); };
            stage.PreviewMouseRightButtonDown += delegate { rightWheel = false; };
            // Hold the right button or Ctrl and turn the wheel: previous / next photo (instead of zoom).
            // After a right-button browse the menu stays closed on release.
            stage.PreviewMouseWheel += delegate(object o, MouseWheelEventArgs e)
            {
                bool right = e.RightButton == MouseButtonState.Pressed, ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                if ((!right && !ctrl) || card != null) return;
                if (right) rightWheel = true;
                e.Handled = true;
                if (e.Delta != 0) Go(e.Delta < 0 ? 1 : -1);
            };
            stage.MouseRightButtonUp += delegate(object o, MouseButtonEventArgs e)
            {
                e.Handled = true;
                if (rightWheel) { rightWheel = false; return; }
                ContextMenuAt();
            };
            stage.SizeChanged += delegate { UpdateSplit(); };

            // Previous / next buttons on the sides.
            navLayer = new Grid();
            Grid.SetColumnSpan(navLayer, 2);
            navLayer.Opacity = 0;
            navLayer.Visibility = Visibility.Collapsed;
            bPrev = NavButton(Icons.Left, "Previous (Left arrow)", HorizontalAlignment.Left);
            bPrev.Click += delegate { Go(-1); };
            bNext = NavButton(Icons.Right, "Next (Right arrow)", HorizontalAlignment.Right);
            bNext.Click += delegate { Go(1); };
            navLayer.Children.Add(bPrev);
            navLayer.Children.Add(bNext);
            stage.Children.Add(navLayer);

            // Compare toolbar.
            cmpBar = new Border();
            Grid.SetColumnSpan(cmpBar, 2);
            cmpBar.HorizontalAlignment = HorizontalAlignment.Center;
            cmpBar.VerticalAlignment = VerticalAlignment.Top;
            cmpBar.Margin = new Thickness(0, 12, 0, 0);
            cmpBar.Background = Theme.FlyoutHalf;   // 50 % see-through; the labels and icons stay solid so they remain readable
            cmpBar.BorderBrush = Theme.LineHalf;
            cmpBar.BorderThickness = new Thickness(1);
            cmpBar.CornerRadius = new CornerRadius(8);
            cmpBar.Padding = new Thickness(4);
            cmpBar.Visibility = Visibility.Collapsed;
            StackPanel cb = new StackPanel();
            cb.Orientation = Orientation.Horizontal;
            seg = new Segmented(new string[] { "Reference", "Overlay" },
                new string[] { "Left photo stays, arrows change the right · hold Shift + Left / Right to see one photo (1)", "Two photos on top of each other, drag the line (2)" });
            seg.Picked += delegate(int i) { SetMode((Cmp)i); };
            cb.Children.Add(seg);
            Border s2 = new Border();
            s2.Width = 1;
            s2.Margin = new Thickness(6, 4, 4, 4);
            s2.Background = Theme.Line;
            cb.Children.Add(s2);
            bCmpAction = new IconButton(Icons.Swap, "Swap sides (S)", 32, 28);
            bCmpAction.Click += delegate { if (mode == Cmp.Reference) Swap(); else if (mode == Cmp.Overlay) ToggleLine(); };
            cb.Children.Add(bCmpAction);
            shiftHint = new Border();
            shiftHint.Width = 32;
            shiftHint.Height = 28;
            shiftHint.Margin = new Thickness(2, 0, 0, 0);
            shiftHint.CornerRadius = new CornerRadius(4);
            shiftHint.Background = Brushes.Transparent;   // hit-testable for the tooltip, but no click handler
            shiftIcon = Icons.Make(Icons.Shift, Theme.Dim, 16);
            shiftHint.Child = shiftIcon;
            shiftHint.ToolTip = Theme.Tip("Hold Shift + Left / Right to see only the left or right photo");
            ToolTipService.SetInitialShowDelay(shiftHint, 300);
            AutomationProperties.SetName(shiftHint, "Hold Shift and press Left or Right to see one photo");
            cb.Children.Add(shiftHint);
            IconButton bCmpClose = new IconButton(Icons.Close, "Close compare (Esc)", 32, 28);
            bCmpClose.Margin = new Thickness(2, 0, 0, 0);
            bCmpClose.Click += ExitCompare;
            cb.Children.Add(bCmpClose);
            cmpBar.Child = cb;
            stage.Children.Add(cmpBar);

            // Empty state: a dashed drop box around the icon, text and Open button; it turns blue while files are dragged over it.
            empty = new Grid();
            Grid.SetColumnSpan(empty, 2);
            StackPanel unused;
            empty.Children.Add(DropBox(out emptyRect, out unused, OpenDialog));
            stage.Children.Add(empty);

            // Compare with fewer than two photos open: one open-screen drop box per side (its button picks the photo for
            // that side) until both sides have a photo.
            slotLayer = new Grid();
            Grid.SetColumnSpan(slotLayer, 2);
            slotLayer.ColumnDefinitions.Add(new ColumnDefinition());
            slotLayer.ColumnDefinitions.Add(new ColumnDefinition());
            slotLayer.Visibility = Visibility.Collapsed;
            for (int i = 0; i < 2; i++)
            {
                int side = i;
                Grid z = DropBox(out slotRect[i], out slotFull[i], delegate { PickForSide(side); });
                Grid.SetColumn(z, i);
                TextBlock st = Theme.Label("Drop to open", 16, Theme.Text);
                st.HorizontalAlignment = HorizontalAlignment.Center;
                st.VerticalAlignment = VerticalAlignment.Center;
                st.IsHitTestVisible = false;
                z.Children.Add(st);
                slotShort[i] = st;
                slotZone[i] = z;
                slotLayer.Children.Add(z);
            }
            stage.Children.Add(slotLayer);

            // Dragging files over open photos: dashed box(es) with "Drop to open" (one over the whole photo, or one per side in
            // compare, where a drop replaces that side's photo). The box under the pointer is blue.
            dropLayer = new Grid();
            Grid.SetColumnSpan(dropLayer, 2);
            dropLayer.ColumnDefinitions.Add(new ColumnDefinition());
            dropLayer.ColumnDefinitions.Add(new ColumnDefinition());
            dropLayer.RowDefinitions.Add(new RowDefinition());   // rows: Overlay with a horizontal line (top / bottom zones)
            dropLayer.RowDefinitions.Add(new RowDefinition());
            dropLayer.IsHitTestVisible = false;
            dropLayer.Visibility = Visibility.Collapsed;
            for (int i = 0; i < 2; i++)
            {
                Grid z = new Grid();
                Grid.SetColumn(z, i);
                z.Margin = new Thickness(16);
                dropRect[i] = DashRect();
                z.Children.Add(dropRect[i]);
                Border pill = new Border();   // dark pill so the text reads on any photo
                pill.Background = Theme.Scrim;
                pill.CornerRadius = new CornerRadius(6);
                pill.Padding = new Thickness(14, 6, 14, 8);
                pill.HorizontalAlignment = HorizontalAlignment.Center;
                pill.VerticalAlignment = VerticalAlignment.Center;
                pill.Child = Theme.Label("Drop to open", 16, Theme.Text);
                z.Children.Add(pill);
                dropZone[i] = z;
                dropLayer.Children.Add(z);
            }
            stage.Children.Add(dropLayer);

            Grid.SetColumnSpan(toast, 2);
            stage.Children.Add(toast);
            Grid.SetColumnSpan(undo, 2);
            undo.Undo += UndoDelete;
            undo.Expired += delegate { CommitDelete(true); };
            stage.Children.Add(undo);
        }

        static Border Chip(out TextBlock t)
        {
            Border b = new Border();
            b.Background = new SolidColorBrush(Color.FromArgb(0xd0, 0x22, 0x22, 0x22));
            b.CornerRadius = new CornerRadius(4);
            b.Padding = new Thickness(8, 3, 8, 4);
            b.VerticalAlignment = VerticalAlignment.Bottom;
            b.HorizontalAlignment = HorizontalAlignment.Center;
            b.Margin = new Thickness(12);
            b.IsHitTestVisible = false;
            b.Visibility = Visibility.Collapsed;
            t = Theme.Label("", 12, Theme.Text);
            t.MaxWidth = 360;   // long file names end in an ellipsis instead of overflowing the pane
            b.Child = t;
            return b;
        }

        static IconButton NavButton(string icon, string tip, HorizontalAlignment side)
        {
            IconButton b = new IconButton(icon, tip, 40, 40);
            b.CornerRadius = new CornerRadius(20);
            b.RestBrush = new SolidColorBrush(Color.FromArgb(0x5c, 0x26, 0x26, 0x26));   // half the old opacity (0xb8 / 0xf0)
            b.HoverBrush = new SolidColorBrush(Color.FromArgb(0x78, 0x3a, 0x3a, 0x3a));
            b.HorizontalAlignment = side;
            b.VerticalAlignment = VerticalAlignment.Center;
            b.Margin = new Thickness(12, 0, 12, 0);
            b.Focusable = false;
            b.Repaint();
            return b;
        }

        void BuildPane()
        {
            pane.Width = 0;
            pane.Visibility = Visibility.Collapsed;
            pane.Background = Theme.Pane;
            pane.ClipToBounds = true;
            pane.HorizontalAlignment = HorizontalAlignment.Right;
            Grid g = new Grid();
            g.Width = PaneW;
            g.HorizontalAlignment = HorizontalAlignment.Left;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition());
            DockPanel head = new DockPanel();
            head.Margin = new Thickness(20, 12, 8, 6);
            IconButton x = new IconButton(Icons.Close, "Close properties (I)", 32, 28);
            x.Click += TogglePane;
            DockPanel.SetDock(x, Dock.Right);
            head.Children.Add(x);
            TextBlock h = Theme.Label("Properties", 15, Theme.Text);
            h.FontWeight = FontWeights.SemiBold;
            head.Children.Add(h);
            g.Children.Add(head);
            ScrollViewer sv = new ScrollViewer();
            sv.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            sv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            sv.Focusable = false;
            paneRows.Margin = new Thickness(20, 4, 20, 20);
            sv.Content = paneRows;
            Grid.SetRow(sv, 1);
            g.Children.Add(sv);
            pane.Child = g;
        }

        // ================= showing photos =================

        PhotoView Other(PhotoView v) { return v == A ? B : A; }

        // The view whose zoom the title bar shows: the photo the arrows move.
        PhotoView Primary
        {
            get
            {
                if (mode == Cmp.Overlay && flip < 0) return B;
                if (mode == Cmp.Reference && flip < 0) return refRight ? A : B;
                return A;
            }
        }

        void Pair(out string left, out string right)
        {
            string cur = Current;
            left = right = null;
            switch (mode)
            {
                case Cmp.None: left = cur; break;
                case Cmp.Reference: left = refRight ? cur : refPath; right = refRight ? refPath : cur; break;
                case Cmp.Overlay: left = refPath; right = cur; break;
            }
        }

        void ShowAll(bool fade)
        {
            if (slots) { ShowSlots(); return; }
            if (items.Count == 0 || Current == null)
            {
                index = -1;
                mode = Cmp.None;
                A.Clear();
                B.Clear();
                empty.Visibility = Visibility.Visible;
                Arrange();
                UpdateChrome();
                return;
            }
            empty.Visibility = Visibility.Collapsed;
            string l, r;
            Pair(out l, out r);
            if (flip >= 0 && mode != Cmp.None && mode != Cmp.Overlay) { l = flip == 0 ? l : r; r = null; }
            Arrange();
            Put(A, l, fade);
            if (r != null) Put(B, r, fade); else B.Clear();
            Prefetch();
            UpdateChrome();
        }

        void Put(PhotoView v, string path, bool fade)
        {
            if (path == null) { v.Clear(); return; }
            if (Eq(v.Shown, path) && Eq(v.Path, path)) return;
            bool isFull;
            BitmapSource b = loader.Best(path, out isFull);
            PhotoInfo i = Loader.CachedInfo(path);
            if (b != null && i != null)
            {
                v.Show(path, b, isFull, i.W > 0 ? i.W : b.PixelWidth, i.H > 0 ? i.H : b.PixelHeight, fade);
                AfterShow(v, i, isFull);
            }
            else
            {
                v.Expect(path);
                loader.Want(path, 0, 0);
            }
        }

        void AfterShow(PhotoView v, PhotoInfo i, bool isFull)
        {
            PhotoView o = Other(v);
            if (mode != Cmp.None && flip < 0 && o.HasImage && !o.IsFit) v.Follow(o);
            // JPEG: decode every pixel in the background so zooming in is sharp at once.
            if (!isFull && !i.Raw) loader.Want(v.Path, 1, 3);
        }

        void OnDone(Result r)
        {
            bool shown = false;
            foreach (PhotoView v in new PhotoView[] { A, B })
            {
                if (!Eq(v.Path, r.Path)) continue;
                shown = true;
                if (r.Bmp == null)
                {
                    if (!Eq(v.Shown, r.Path)) v.Fail(r.Path, "Can't open " + Path.GetFileName(r.Path) + "\n" + r.Error);
                    continue;
                }
                bool isFull;
                BitmapSource b = loader.Best(r.Path, out isFull);
                if (b == null) { b = r.Bmp; isFull = r.IsFull; }
                PhotoInfo i = r.Info;
                double w = i.W > 0 ? i.W : b.PixelWidth, h = i.H > 0 ? i.H : b.PixelHeight;
                if (!Eq(v.Shown, r.Path))
                {
                    v.Show(r.Path, b, isFull, w, h, true);
                    AfterShow(v, i, isFull);
                }
                else if (!v.IsFull) v.Upgrade(r.Path, b, isFull, w, h);
            }
            if (shown && r.WantFull) loader.Want(r.Path, 1, 1);
            if (Eq(r.Path, Current) || Eq(r.Path, refPath)) UpdateChrome();
        }

        void Prefetch()
        {
            loader.DropBelow(4);
            int d = lastDir;
            WantAt(index + d, 4);
            WantAt(index + d * 2, 5);
            WantAt(index - d, 6);
        }

        void WantAt(int i, int prio) { if (i >= 0 && i < items.Count) loader.Want(items[i], 0, prio); }

        // ================= layout of the stage =================

        void Arrange()
        {
            bool cmp = mode != Cmp.None && items.Count > 0;
            bool single = !cmp || (flip >= 0 && mode != Cmp.Overlay);
            bool overlay = cmp && mode == Cmp.Overlay;
            Grid.SetColumnSpan(A, single || overlay ? 2 : 1);
            Grid.SetColumn(B, overlay ? 0 : 1);
            Grid.SetColumnSpan(B, overlay ? 2 : 1);
            B.Visibility = single ? Visibility.Collapsed : Visibility.Visible;
            A.Margin = !single && !overlay ? new Thickness(0, 0, 1, 0) : new Thickness(0);
            B.Margin = !single && !overlay ? new Thickness(1, 0, 0, 0) : new Thickness(0);
            stage.Background = Theme.Bg;
            if (!overlay) A.Clip = B.Clip = null;
            divLayer.Visibility = overlay ? Visibility.Visible : Visibility.Collapsed;
            if (!single && !overlay) stage.Background = Theme.Chrome;   // 2 px seam between the panes
            A.Background = !single && !overlay ? Theme.Bg : Brushes.Transparent;
            B.Background = !single && !overlay ? Theme.Bg : Brushes.Transparent;
            cmpBar.Visibility = cmp ? Visibility.Visible : Visibility.Collapsed;
            if (cmp)
            {
                seg.Selected = (int)mode;
                shiftHint.Visibility = mode == Cmp.Reference ? Visibility.Visible : Visibility.Collapsed;
                PaintShiftHint();
                if (mode == Cmp.Reference) { bCmpAction.SetIcon(Icons.Swap); bCmpAction.SetTip("Swap sides (S)"); }
                else { bCmpAction.SetIcon(lineH ? Icons.Compare : Icons.CompareH); bCmpAction.SetTip(lineH ? "Vertical line (D)" : "Horizontal line (D)"); }
            }
            UpdateSplit();
            UpdateLabels();
        }

        void UpdateLabels()
        {
            if (slots)
            {
                for (int i = 0; i < 2; i++)
                {
                    Border b = i == 0 ? labelA : labelB;
                    Grid.SetColumn(b, i); Grid.SetColumnSpan(b, 1);
                    b.HorizontalAlignment = HorizontalAlignment.Center;
                    b.VerticalAlignment = VerticalAlignment.Bottom;
                    b.Margin = new Thickness(12);
                    (i == 0 ? labelAText : labelBText).Text = slot[i] != null ? Path.GetFileName(slot[i]) : "";
                    b.Visibility = slot[i] != null ? Visibility.Visible : Visibility.Collapsed;
                }
                return;
            }
            bool cmp = mode != Cmp.None && Current != null;
            if (!cmp) { labelA.Visibility = labelB.Visibility = Visibility.Collapsed; return; }
            string l, r;
            Pair(out l, out r);
            Func<string, string> tag = delegate(string p)
            {
                if (p == null) return "";
                string n = Path.GetFileName(p);
                return Eq(p, refPath) ? "Reference · " + n : n;
            };
            if (flip >= 0 && mode != Cmp.Overlay)
            {
                Grid.SetColumn(labelA, 0);
                Grid.SetColumnSpan(labelA, 2);
                labelA.HorizontalAlignment = HorizontalAlignment.Center;
                labelA.VerticalAlignment = VerticalAlignment.Bottom;
                labelAText.Text = tag(flip == 0 ? l : r) + (flip == 0 ? "  ·  left" : "  ·  right");
                labelA.Visibility = Visibility.Visible;
                labelB.Visibility = Visibility.Collapsed;
                return;
            }
            labelAText.Text = tag(l);
            labelBText.Text = tag(r);
            labelA.Visibility = Visibility.Visible;
            labelB.Visibility = r != null ? Visibility.Visible : Visibility.Collapsed;
            if (mode == Cmp.Overlay)
            {
                // A = reference: left part (vertical line) or bottom part (horizontal line).
                Grid.SetColumn(labelA, 0); Grid.SetColumnSpan(labelA, 2);
                Grid.SetColumn(labelB, 0); Grid.SetColumnSpan(labelB, 2);
                labelA.HorizontalAlignment = HorizontalAlignment.Left;
                labelB.HorizontalAlignment = lineH ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                labelA.VerticalAlignment = VerticalAlignment.Bottom;
                labelB.VerticalAlignment = lineH ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                labelA.Margin = new Thickness(12);
                labelB.Margin = new Thickness(12, lineH ? 60 : 12, 12, 12);
            }
            else
            {
                Grid.SetColumn(labelA, 0); Grid.SetColumnSpan(labelA, 1);
                Grid.SetColumn(labelB, 1); Grid.SetColumnSpan(labelB, 1);
                labelA.HorizontalAlignment = labelB.HorizontalAlignment = HorizontalAlignment.Center;
                labelA.VerticalAlignment = labelB.VerticalAlignment = VerticalAlignment.Bottom;
                labelA.Margin = labelB.Margin = new Thickness(12);
            }
        }

        // ================= overlay divider =================

        void UpdateSplit()
        {
            if (mode != Cmp.Overlay) return;
            double W = stage.ActualWidth, H = stage.ActualHeight;
            if (W <= 0) return;
            if (!lineH)
            {
                double px = Math.Round(split * W);
                // Each photo only on its own side of the line: a larger photo never shows behind the other one.
                A.Clip = new RectangleGeometry(new Rect(0, 0, px, H));
                B.Clip = new RectangleGeometry(new Rect(px, 0, Math.Max(0, W - px), H));
                Place(divLine, px - 1, 0, 2, H);
                Place(divHit, px - 10, 0, 20, H);
                Place(divHandle, px - 16, H / 2 - 16, 32, 32);
                divHit.Cursor = divHandle.Cursor = Cursors.SizeWE;
                divHandle.Child.RenderTransform = null;
            }
            else
            {
                // The reference (A) shows below the line, the moving photo (B) above it.
                double py = Math.Round(split * H);
                A.Clip = new RectangleGeometry(new Rect(0, py, W, Math.Max(0, H - py)));
                B.Clip = new RectangleGeometry(new Rect(0, 0, W, py));
                Place(divLine, 0, py - 1, W, 2);
                Place(divHit, 0, py - 10, W, 20);
                Place(divHandle, W / 2 - 16, py - 16, 32, 32);
                divHit.Cursor = divHandle.Cursor = Cursors.SizeNS;
                divHandle.Child.RenderTransformOrigin = new Point(0.5, 0.5);
                divHandle.Child.RenderTransform = new RotateTransform(90);
            }
        }

        static void Place(FrameworkElement e, double x, double y, double w, double h)
        {
            Canvas.SetLeft(e, x);
            Canvas.SetTop(e, y);
            e.Width = Math.Max(0, w);
            e.Height = Math.Max(0, h);
        }

        void StartSplit(UIElement who, MouseButtonEventArgs e)
        {
            splitDrag = true;
            who.CaptureMouse();
            MoveSplit(e);
            e.Handled = true;
        }

        void MoveSplit(MouseEventArgs e)
        {
            if (!splitDrag) return;
            Point p = e.GetPosition(stage);
            split = lineH ? Util.Clamp(p.Y / Math.Max(1, stage.ActualHeight), 0, 1) : Util.Clamp(p.X / Math.Max(1, stage.ActualWidth), 0, 1);
            UpdateSplit();
        }

        void EndSplit(UIElement who)
        {
            splitDrag = false;
            who.ReleaseMouseCapture();
        }

        void ToggleLine()
        {
            lineH = !lineH;
            Prefs.Set("SplitLine", lineH ? "h" : "v");
            Arrange();
        }

        // ================= navigation =================

        void Go(int d)
        {
            if (items.Count == 0) return;
            int max = items.Count - 1;
            int n = index + d;
            if (mode == Cmp.Reference || mode == Cmp.Overlay)
                while (n >= 0 && n <= max && Eq(items[n], refPath)) n += d;
            if (n < 0 || n > max) { Edge(d); return; }
            index = n;
            lastDir = d;
            ShowAll(true);
        }

        void GoTo(int n)
        {
            if (items.Count == 0) return;
            int max = items.Count - 1;
            n = Math.Max(0, Math.Min(max, n));
            if (n == index) return;
            lastDir = n > index ? 1 : -1;
            index = n;
            ShowAll(true);
        }

        void Edge(int d)
        {
            string where = selection ? "selection" : "folder";
            toast.Show(d > 0 ? "That's the last photo in this " + where : "That's the first photo in this " + where);
            PhotoView v = Primary;
            if (v.HasImage) v.Nudge(d);
        }

        void OnStageMouse(MouseEventArgs e)
        {
            Point p = e.GetPosition(stage);
            if ((p - lastMouse).Length < 1) return;
            lastMouse = p;
            if (items.Count > 1 && card == null) { ShowNav(true); navHide.Stop(); navHide.Start(); }
        }

        void ShowNav(bool on)
        {
            if (on)
            {
                int max = items.Count - 1;
                bPrev.Enabled = index > 0;
                bNext.Enabled = index < max;
                bPrev.Visibility = index > 0 ? Visibility.Visible : Visibility.Hidden;
                bNext.Visibility = index < max ? Visibility.Visible : Visibility.Hidden;
                if (navLayer.Visibility != Visibility.Visible) navLayer.Visibility = Visibility.Visible;
                Theme.Fade(navLayer, 1, Theme.NavIn, null);
            }
            else if (navLayer.Visibility == Visibility.Visible && !navLayer.IsMouseOver)
                Theme.Fade(navLayer, 0, Theme.NavOut, delegate { if (navLayer.Opacity < 0.01) navLayer.Visibility = Visibility.Collapsed; });
            else if (on == false && navLayer.IsMouseOver) navHide.Start();
        }

        // ================= compare =================

        void ToggleCompare() { if (slots) ExitSlots(); else if (mode == Cmp.None) EnterCompare(lastMode); else ExitCompare(); }

        void EnterCompare(Cmp m)
        {
            if (items.Count < 2) { if (!slots) StartSlots(); return; }   // not enough photos: drop one on each side
            if (mode == Cmp.None)
            {
                refPath = Current;
                entryPath = Current;
                index = index + 1 < items.Count ? index + 1 : index - 1;
                lastDir = 1;
                refRight = false;
                mode = m;
                lastMode = m;
                flip = -1;
                ShowAll(false);
                return;
            }
            SetMode(m);
        }

        void SetMode(Cmp m)
        {
            if (mode == Cmp.None) { EnterCompare(m); return; }
            if (m == mode) return;
            mode = m;
            lastMode = m;
            flip = -1;
            ShowAll(false);
        }

        void ExitCompare()
        {
            if (slots) { ExitSlots(); return; }
            if (mode == Cmp.None) return;
            // Always back to the photo that was on screen when compare opened (browsed or not).
            if (entryPath != null)
            {
                int i = items.FindIndex(delegate(string s) { return Eq(s, entryPath); });
                if (i >= 0) index = i;
            }
            mode = Cmp.None;
            flip = -1;
            refPath = null;
            entryPath = null;
            ShowAll(false);
        }

        void Swap()
        {
            refRight = !refRight;
            ShowAll(false);
        }

        void Flip(int side)
        {
            if (flip == side) return;
            flip = side;
            ShowAll(false);
        }

        void CompareMenu(UIElement at)
        {
            Menu m = new Menu();
            m.Add(mode == Cmp.Reference ? "✓  Reference" : "     Reference", "1", delegate { EnterCompare(Cmp.Reference); });
            m.Add(mode == Cmp.Overlay ? "✓  Overlay" : "     Overlay", "2", delegate { EnterCompare(Cmp.Overlay); });
            if (mode != Cmp.None) { m.Separator(); m.Add("Close compare", "Esc", ExitCompare); }
            m.OpenBelowRight(at);
        }

        // ================= chrome updates =================

        void UpdateChrome()
        {
            string cur = Current;
            PhotoInfo i = cur != null ? Loader.CachedInfo(cur) : null;
            if (cur == null)
            {
                tName.Text = "";
                tInfo.Text = "";
                tCount.Inlines.Clear();
                Title = "vPhoto";
            }
            else
            {
                tName.Text = Path.GetFileName(cur);
                Title = Path.GetFileName(cur) + " - vPhoto";
                List<string> parts = new List<string>(), icons = new List<string>();
                parts.Add(i != null ? i.Type : Util.TypeName(cur)); icons.Add(null);
                if (i != null && i.W > 0) { parts.Add(i.W.ToString("N0", CultureInfo.CurrentCulture) + " × " + i.H.ToString("N0", CultureInfo.CurrentCulture)); icons.Add(Icons.Resolution); }
                if (i != null) { parts.Add(Util.Size(i.Bytes)); icons.Add(Icons.FileSize); }
                SetFacts(tInfo, parts, icons);
                tCount.Inlines.Clear();
                AddFactIcon(tCount, Icons.Frames);
                tCount.Inlines.Add(new Run((index + 1) + " / " + items.Count + (selection ? " selected" : "")));
            }
            bool has = cur != null;
            bDelete.Enabled = has;
            bRotate.Enabled = has;
            bCompare.Enabled = true;   // with fewer than two photos it opens the two drop boxes
            bCompare.On = mode != Cmp.None || slots;
            bInfo.On = paneOpen;
            bFull.SetIcon(full ? Icons.ExitFull : Icons.Full);
            bFull.SetTip(full ? "Exit full screen (F)" : "Full screen (F)");
            UpdateMaxIcon();
            UpdateZoom();
            UpdateLabels();
            FillPane(i, cur);
            FitTitle();
        }

        void UpdateZoom()
        {
            PhotoView v = Primary;
            zoomPill.Visibility = v != null && v.HasImage ? Visibility.Visible : Visibility.Collapsed;
            UpdateBars();
            if (v == null || !v.HasImage) return;
            double p = v.Percent;
            tZoom.Text = (p < 10 ? p.ToString("0.#", CultureInfo.CurrentCulture) : Math.Round(p).ToString(CultureInfo.CurrentCulture)) + "%";
        }

        // Narrow windows drop the file facts first, then the counter, then the app name and Open.
        void FitTitle()
        {
            double w = ActualWidth;
            tInfo.Visibility = w < 1040 ? Visibility.Collapsed : Visibility.Visible;
            tCount.Visibility = w < 820 ? Visibility.Collapsed : Visibility.Visible;
            UpdateBars();
            tApp.Visibility = w < 720 ? Visibility.Collapsed : Visibility.Visible;
            bOpen.Visibility = w < 720 ? Visibility.Collapsed : Visibility.Visible;
        }

        void UpdateBars()
        {
            bool info = tInfo.Visibility == Visibility.Visible && tInfo.Inlines.Count > 0;
            bool count = tCount.Visibility == Visibility.Visible && tCount.Inlines.Count > 0;
            bool zoom = zoomPill.Visibility == Visibility.Visible;
            barCount.Visibility = info && count ? Visibility.Visible : Visibility.Collapsed;
            barZoom.Visibility = (info || count) && zoom ? Visibility.Visible : Visibility.Collapsed;
        }

        void UpdateMaxIcon()
        {
            bool m = WindowState == WindowState.Maximized || full;
            bMax.SetIcon(m ? Icons.Restore : Icons.Max);
            bMax.SetTip(full ? "Exit full screen" : m ? "Restore" : "Maximize");
        }

        // ================= properties pane =================

        void TogglePane()
        {
            bool show = !paneOpen;
            paneOpen = show;
            Prefs.Set("Props", show);
            if (show)
            {
                pane.Visibility = Visibility.Visible;
                Theme.To(pane, WidthProperty, PaneW, Theme.Normal, null);
            }
            else Theme.To(pane, WidthProperty, 0, Theme.Fast, delegate { if (!paneOpen) pane.Visibility = Visibility.Collapsed; });
            bInfo.On = show;
            UpdateChrome();
        }

        void FillPane(PhotoInfo i, string path)
        {
            if (!paneOpen) return;
            paneRows.Children.Clear();
            if (path == null)
            {
                paneRows.Children.Add(Theme.Label("No photo open", 13, Theme.Dim));
                return;
            }
            Section("File");
            Row("Name", Path.GetFileName(path));
            Row("Folder", Path.GetDirectoryName(path));
            if (i != null)
            {
                Row("Type", i.Type + (i.Format.Length > 0 ? " · " + i.Format : ""));
                if (i.W > 0) Row("Dimensions", i.W.ToString("N0", CultureInfo.CurrentCulture) + " × " + i.H.ToString("N0", CultureInfo.CurrentCulture) + "  (" + (i.W * (double)i.H / 1e6).ToString("0.#", CultureInfo.CurrentCulture) + " MP)");
                Row("Size", Util.Size(i.Bytes) + "  (" + i.Bytes.ToString("N0", CultureInfo.CurrentCulture) + " bytes)");
                Row("Modified", i.Modified.ToString("g", CultureInfo.CurrentCulture));
                PhotoMeta m = i.Meta;
                if (m != null)
                {
                    bool any = m.Taken != DateTime.MinValue || m.Make.Length > 0 || m.Model.Length > 0 || m.Lens.Length > 0 || m.Iso > 0 || m.Exposure > 0;
                    if (any)
                    {
                        Section("Camera");
                        if (m.Taken != DateTime.MinValue) Row("Taken", m.Taken.ToString("g", CultureInfo.CurrentCulture));
                        string cam = m.Model.Length > 0 && m.Model.IndexOf(m.Make.Split(' ')[0], StringComparison.OrdinalIgnoreCase) < 0 ? (m.Make + " " + m.Model).Trim() : (m.Model.Length > 0 ? m.Model : m.Make);
                        if (cam.Length > 0) Row("Camera", cam);
                        if (m.Lens.Length > 0) Row("Lens", m.Lens);
                        if (m.Exposure > 0) Row("Shutter", Util.Shutter(m.Exposure));
                        if (m.FNumber > 0) Row("Aperture", "f/" + m.FNumber.ToString("0.#", CultureInfo.InvariantCulture));
                        if (m.Iso > 0) Row("ISO", m.Iso.ToString(CultureInfo.InvariantCulture));
                        if (m.Focal > 0) Row("Focal length", m.Focal.ToString("0.#", CultureInfo.InvariantCulture) + " mm");
                        if (m.Orientation > 1) Row("Orientation", OrientName(m.Orientation));
                    }
                }
            }
            TextButton show = new TextButton("Show in folder", Theme.On, Theme.Hover);
            show.HorizontalAlignment = HorizontalAlignment.Left;
            show.Margin = new Thickness(0, 20, 0, 0);
            show.Click += delegate { ShowInFolder(path); };
            paneRows.Children.Add(show);
        }

        static string OrientName(int o)
        {
            switch (o)
            {
                case 2: return "Mirrored"; case 3: return "Rotated 180°"; case 4: return "Flipped";
                case 5: return "Mirrored, 90° left"; case 6: return "Rotated 90° right"; case 7: return "Mirrored, 90° right"; case 8: return "Rotated 90° left";
            }
            return "Normal";
        }

        void Section(string text)
        {
            TextBlock t = Theme.Label(text.ToUpperInvariant(), 11, Theme.Dim);
            t.FontWeight = FontWeights.SemiBold;
            t.Margin = new Thickness(0, paneRows.Children.Count == 0 ? 6 : 20, 0, 8);
            paneRows.Children.Add(t);
        }

        void Row(string label, string value)
        {
            Grid g = new Grid();
            g.Margin = new Thickness(0, 0, 0, 8);
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            TextBlock l = Theme.Label(label, 12.5, Theme.Dim);
            l.VerticalAlignment = VerticalAlignment.Top;
            g.Children.Add(l);
            TextBlock v = Theme.Label(value, 12.5, Theme.Text);
            v.TextWrapping = TextWrapping.Wrap;
            v.TextTrimming = TextTrimming.None;
            v.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(v, 1);
            g.Children.Add(v);
            paneRows.Children.Add(g);
        }

        // ================= opening =================

        public void OpenPaths(string[] paths)
        {
            List<string> files = new List<string>();
            string dir = null;
            foreach (string p0 in paths)
            {
                string p;
                try { p = Path.GetFullPath(p0); } catch { continue; }
                if (Directory.Exists(p)) { if (dir == null) dir = p; }
                else if (File.Exists(p)) files.Add(p);
            }
            if (files.Count == 0 && dir != null) { OpenFolder(dir); return; }
            if (files.Count == 1) { OpenFile(files[0]); return; }
            List<string> imgs = files.FindAll(delegate(string f) { return MetaReader.IsImage(Path.GetExtension(f)); });
            if (imgs.Count == 0) { if (files.Count > 0) toast.Show("None of these files are photos vPhoto can open"); return; }
            if (imgs.Count == 1) { OpenFile(imgs[0]); return; }
            OpenSet(imgs, imgs[0]);
        }

        void Reset()
        {
            mode = Cmp.None;
            flip = -1;
            refPath = null;
            listToken++;
        }

        void OpenFile(string path)
        {
            Reset();
            selection = false;
            items.Clear();
            items.Add(path);
            index = 0;
            ShowAll(true);
            ListFolder(Path.GetDirectoryName(path), path);
        }

        void OpenFolder(string dir)
        {
            Reset();
            selection = false;
            items.Clear();
            index = -1;
            ShowAll(false);
            ListFolder(dir, null);
        }

        void OpenSet(List<string> files, string focus)
        {
            Reset();
            selection = true;
            List<string> l = new List<string>();
            foreach (string f in files) if (!l.Exists(delegate(string x) { return Eq(x, f); })) l.Add(f);
            l.Sort(Util.Compare);
            items.Clear();
            items.AddRange(l);
            index = Math.Max(0, items.FindIndex(delegate(string x) { return Eq(x, focus); }));
            ShowAll(true);
        }

        void ListFolder(string dir, string keep)
        {
            long tok = listToken;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<string> l = new List<string>();
                try
                {
                    foreach (FileInfo f in new DirectoryInfo(dir).EnumerateFiles())
                    {
                        if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        if (MetaReader.IsImage(f.Extension)) l.Add(f.FullName);
                    }
                }
                catch (Exception ex) { Log.Error("list " + dir, ex); }
                l.Sort(Util.Compare);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (tok != listToken || selection) return;
                    if (pending != null) l.RemoveAll(delegate(string x) { return Eq(x, pending.Path); });
                    string cur = Current ?? keep;
                    if (cur != null && !l.Exists(delegate(string x) { return Eq(x, cur); })) { l.Add(cur); l.Sort(Util.Compare); }
                    bool first = items.Count == 0;
                    items.Clear();
                    items.AddRange(l);
                    index = cur != null ? items.FindIndex(delegate(string x) { return Eq(x, cur); }) : (items.Count > 0 ? 0 : -1);
                    if (first) { ShowAll(true); if (items.Count == 0) toast.Show("No photos in this folder"); }
                    else { UpdateChrome(); Prefetch(); }
                }));
            });
        }

        // Explorer starts one vPhoto per selected file; the first one collects the others (see App.Burst).
        public void AddBurst(string path)
        {
            if (!File.Exists(path) || (DateTime.Now - started).TotalSeconds > 8) return;
            if (burst == null)
            {
                burst = new List<string>();
                if (Current != null) burst.Add(Current);
            }
            if (!burst.Exists(delegate(string x) { return Eq(x, path); })) burst.Add(path);
            if (burst.Count > 1) OpenSet(burst, burst[0]);
            Activate();
        }

        void OpenDialog()
        {
            Microsoft.Win32.OpenFileDialog d = new Microsoft.Win32.OpenFileDialog();
            d.Multiselect = true;
            d.Title = "Open photos";
            List<string> pats = new List<string>();
            foreach (string e in MetaReader.AllExt()) pats.Add("*" + e);
            d.Filter = "Photos|" + string.Join(";", pats.ToArray()) + "|All files|*.*";
            string cur = Current;
            if (cur != null) d.InitialDirectory = Path.GetDirectoryName(cur);
            if (d.ShowDialog(this) == true) OpenPaths(d.FileNames);
        }

        void OnDrag(object sender, DragEventArgs e)
        {
            bool ok = e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            HighlightDrop(ok, SideAt(e));
        }

        void HighlightDrop(bool ok, int side)
        {
            if (slots)
            {
                PaintSlots(ok ? side : -1);
            }
            else if (empty.Visibility == Visibility.Visible) SetDropHi(emptyRect, ok);
            else if (!ok) dropLayer.Visibility = Visibility.Collapsed;
            else
            {
                bool two = TwoSides;
                if (two && StackedSides)
                {
                    // Horizontal overlay line: the reference (side 0) is the bottom part, the other photo the top part.
                    Grid.SetColumn(dropZone[0], 0); Grid.SetColumnSpan(dropZone[0], 2); Grid.SetRow(dropZone[0], 1); Grid.SetRowSpan(dropZone[0], 1);
                    Grid.SetColumn(dropZone[1], 0); Grid.SetColumnSpan(dropZone[1], 2); Grid.SetRow(dropZone[1], 0); Grid.SetRowSpan(dropZone[1], 1);
                }
                else
                {
                    Grid.SetColumn(dropZone[0], 0); Grid.SetColumnSpan(dropZone[0], two ? 1 : 2); Grid.SetRow(dropZone[0], 0); Grid.SetRowSpan(dropZone[0], 2);
                    Grid.SetColumn(dropZone[1], 1); Grid.SetColumnSpan(dropZone[1], 1); Grid.SetRow(dropZone[1], 0); Grid.SetRowSpan(dropZone[1], 2);
                }
                dropZone[1].Visibility = two ? Visibility.Visible : Visibility.Collapsed;
                for (int i = 0; i < 2; i++) SetDropHi(dropRect[i], two ? i == side : true);
                dropLayer.Visibility = Visibility.Visible;
            }
        }

        void ClearDrop()
        {
            dropLayer.Visibility = Visibility.Collapsed;
            SetDropHi(emptyRect, false);
            PaintSlots(-1);
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            ClearDrop();
            string[] f = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (f == null || f.Length == 0) return;
            if (slots) DropOnSide(SideAt(e), f);
            else if (TwoSides) ReplaceSide(SideAt(e), f);
            else OpenPaths(f);
            Activate();
        }

        // Side under the pointer: 0 = left (the reference in compare), 1 = right; with a horizontal overlay line 0 = bottom
        // (reference), 1 = top.
        int SideAt(DragEventArgs e)
        {
            Point p = e.GetPosition(stage);
            if (TwoSides && StackedSides) return p.Y < stage.ActualHeight / 2 ? 1 : 0;
            return p.X < stage.ActualWidth / 2 ? 0 : 1;
        }

        bool StackedSides { get { return mode == Cmp.Overlay && lineH; } }

        // The open-screen drop box: dashed rectangle (up to 380 x 240, smaller in a small window: stretch + max size keeps
        // it centred) around the icon, "Drag & drop here", OR and the Open photo button. content = that inner stack.
        Grid DropBox(out Rectangle rect, out StackPanel content, Action open)
        {
            Grid box = new Grid();
            box.Margin = new Thickness(24);
            box.MaxWidth = 380;
            box.MaxHeight = 240;
            rect = DashRect();
            box.Children.Add(rect);
            StackPanel es = new StackPanel();
            es.VerticalAlignment = VerticalAlignment.Center;
            es.HorizontalAlignment = HorizontalAlignment.Center;
            es.Children.Add(Icons.Make(Icons.Photo, Theme.Dim, 48));
            TextBlock et = Theme.Label("Drag & drop here", 16, Theme.Text);
            et.HorizontalAlignment = HorizontalAlignment.Center;
            et.Margin = new Thickness(0, 16, 0, EmptyGap - FontLeading);
            es.Children.Add(et);
            TextBlock eh = Theme.Label("OR", 13, Theme.Dim);
            eh.HorizontalAlignment = HorizontalAlignment.Center;
            es.Children.Add(eh);
            TextButton eo = new TextButton("Open photo", Theme.OpenBlue, Theme.OpenBlueHover);
            eo.HorizontalAlignment = HorizontalAlignment.Center;
            eo.Margin = new Thickness(0, EmptyGap - FontLeading, 0, 0);   // same gap above and below "OR"
            eo.Click += open;
            es.Children.Add(eo);
            box.Children.Add(es);
            content = es;
            return box;
        }

        // Compare drop boxes: an empty side keeps the full open-screen box until both sides have a photo; a filled side shows
        // its box (just "Drop to open") only while a drop would replace its photo.
        void PaintSlots(int hiSide)
        {
            for (int i = 0; i < 2; i++)
            {
                bool filled = slot[i] != null;
                SetDropHi(slotRect[i], i == hiSide);
                slotZone[i].Visibility = !filled || i == hiSide ? Visibility.Visible : Visibility.Hidden;
                slotFull[i].Visibility = filled ? Visibility.Collapsed : Visibility.Visible;
                slotShort[i].Visibility = filled ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        // Dashed rounded box used for the empty screen and the compare drop boxes.
        static Rectangle DashRect()
        {
            Rectangle r = new Rectangle();
            r.RadiusX = r.RadiusY = 12;
            r.StrokeDashArray = new DoubleCollection(new double[] { 4, 3 });
            r.IsHitTestVisible = false;
            SetDropHi(r, false);
            return r;
        }

        static void SetDropHi(Rectangle r, bool on)
        {
            r.Stroke = on ? Theme.OpenBlue : Theme.Faint;
            r.StrokeThickness = on ? 2 : 1.5;
            r.Fill = on ? Theme.DropTint : Brushes.Transparent;
        }

        // ================= compare drop boxes =================

        void StartSlots()
        {
            slots = true;
            slot[0] = Current;
            slot[1] = null;
            flip = -1;
            ShowSlots();
            UpdateChrome();
            toast.Show("Drop a photo on each side to compare");
        }

        void ShowSlots()
        {
            empty.Visibility = Visibility.Collapsed;
            cmpBar.Visibility = Visibility.Collapsed;
            divLayer.Visibility = Visibility.Collapsed;
            A.Clip = B.Clip = null;
            Grid.SetColumn(A, 0); Grid.SetColumnSpan(A, 1);
            Grid.SetColumn(B, 1); Grid.SetColumnSpan(B, 1);
            B.Visibility = Visibility.Visible;
            A.Margin = new Thickness(0, 0, 1, 0);
            B.Margin = new Thickness(1, 0, 0, 0);
            stage.Background = Theme.Chrome;   // 2 px seam between the sides
            A.Background = B.Background = Theme.Bg;
            Put(A, slot[0], true);
            Put(B, slot[1], true);
            slotLayer.Visibility = Visibility.Visible;
            PaintSlots(-1);
            UpdateLabels();
        }

        // Photos dropped on one side: the first one goes there; a second one fills the other side if it is still empty.
        // A dropped folder gives its first two photos.
        void DropOnSide(int side, string[] paths)
        {
            List<string> imgs = DroppedPhotos(paths);
            if (imgs.Count == 0) { toast.Show("None of these files are photos vPhoto can open"); return; }
            int other = 1 - side;
            if (imgs.Count == 1 && Eq(imgs[0], slot[other])) { toast.Show("That photo is already on the other side"); return; }
            slot[side] = imgs[0];
            if (imgs.Count > 1 && slot[other] == null && !Eq(imgs[1], imgs[0])) slot[other] = imgs[1];
            if (slot[0] != null && slot[1] != null && !Eq(slot[0], slot[1])) { FinishSlots(); return; }
            ShowSlots();
            UpdateChrome();
        }

        // Compare with two photos: the side under the pointer (Reference: the left / right pane; Overlay: the left half is
        // the reference) gets the first dropped photo. A photo from the list is just selected there; a new one joins the list.
        void ReplaceSide(int side, string[] paths)
        {
            List<string> imgs = DroppedPhotos(paths);
            if (imgs.Count == 0) { toast.Show("None of these files are photos vPhoto can open"); return; }
            string p = imgs[0];
            bool isRef = mode == Cmp.Overlay ? side == 0 : (side == 0) != refRight;
            string other = isRef ? Current : refPath;
            if (Eq(p, other)) { toast.Show("That photo is already on the other side"); return; }
            if (isRef) refPath = p;
            else
            {
                int i = items.FindIndex(delegate(string x) { return Eq(x, p); });
                if (i < 0) { items.Add(p); items.Sort(Util.Compare); i = items.FindIndex(delegate(string x) { return Eq(x, p); }); }
                index = i;
            }
            flip = -1;
            ShowAll(true);
        }

        // Two panes on screen (compare, not the Shift single view).
        bool TwoSides { get { return mode != Cmp.None && !slots && flip < 0 && items.Count > 1; } }

        // Photos from dropped paths: image files as given, a folder gives its first two photos.
        static List<string> DroppedPhotos(string[] paths)
        {
            List<string> imgs = new List<string>();
            foreach (string p0 in paths)
            {
                string p;
                try { p = Path.GetFullPath(p0); } catch { continue; }
                if (File.Exists(p)) { if (MetaReader.IsImage(Path.GetExtension(p))) imgs.Add(p); }
                else if (Directory.Exists(p))
                {
                    List<string> l = new List<string>();
                    try
                    {
                        foreach (FileInfo fi in new DirectoryInfo(p).EnumerateFiles())
                            if ((fi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && MetaReader.IsImage(fi.Extension)) l.Add(fi.FullName);
                    }
                    catch (Exception ex) { Log.Error("list " + p, ex); }
                    l.Sort(Util.Compare);
                    imgs.AddRange(l.GetRange(0, Math.Min(2, l.Count)));
                }
                if (imgs.Count >= 2) break;
            }
            return imgs;
        }

        // Both sides filled: a normal Reference compare of the two photos (the other modes work from here).
        void FinishSlots()
        {
            string l = slot[0], r = slot[1];
            slots = false;
            slot[0] = slot[1] = null;
            slotLayer.Visibility = Visibility.Collapsed;
            Reset();
            selection = true;
            items.Clear();
            items.Add(l);
            items.Add(r);
            index = 1;
            refPath = l;
            refRight = false;
            entryPath = l;
            mode = Cmp.Reference;
            ShowAll(false);
        }

        void PickForSide(int side)
        {
            Microsoft.Win32.OpenFileDialog d = new Microsoft.Win32.OpenFileDialog();
            d.Title = side == 0 ? "Photo for the left side" : "Photo for the right side";
            List<string> pats = new List<string>();
            foreach (string e in MetaReader.AllExt()) pats.Add("*" + e);
            d.Filter = "Photos|" + string.Join(";", pats.ToArray()) + "|All files|*.*";
            string near = slot[1 - side];
            if (near != null) d.InitialDirectory = Path.GetDirectoryName(near);
            if (d.ShowDialog(this) == true) DropOnSide(side, new string[] { d.FileName });
        }

        void ExitSlots()
        {
            string keep = slot[0] ?? slot[1];
            slots = false;
            slot[0] = slot[1] = null;
            slotLayer.Visibility = Visibility.Collapsed;
            ClearDrop();
            if (keep != null && !Eq(keep, Current)) OpenFile(keep);
            else ShowAll(false);
        }

        // ================= file actions =================

        // The photo a file action applies to: in two-pane compare, the pane under the pointer.
        string Target()
        {
            if (mode != Cmp.None && mode != Cmp.Overlay && flip < 0)
            {
                if (A.IsMouseOver && A.Path != null) return A.Path;
                if (B.IsMouseOver && B.Path != null) return B.Path;
            }
            if (flip >= 0 && A.Path != null) return A.Path;
            return Current;
        }

        void AskDelete()
        {
            string p = Target();
            if (p == null) return;
            if (!Prefs.Bool("ConfirmDelete", true)) { DoDelete(p); return; }
            Card c = new Card("Delete this photo?", 400);
            TextBlock n = c.Line(Path.GetFileName(p), Theme.Text);
            n.FontWeight = FontWeights.SemiBold;
            c.Line("It will be moved to the Recycle Bin.", Theme.Dim);
            CheckRow dont = new CheckRow("Don't ask me again");
            dont.Margin = new Thickness(-4, 8, 0, 0);
            c.Body.Children.Add(dont);
            Action yes = delegate
            {
                if (dont.Checked) Prefs.Set("ConfirmDelete", false);
                CloseCard();
                DoDelete(p);
            };
            c.Button("Delete", false, true, yes);
            c.Button("Cancel", false, false, CloseCard);
            c.OnAccept = yes;
            c.OnCancel = CloseCard;
            OpenCard(c);
        }

        // The photo leaves the list at once; the file goes to the Recycle Bin when the 5 s undo countdown ends
        // (or earlier: next delete, closing the window).
        void DoDelete(string p)
        {
            CommitDelete(true);
            Pending d = new Pending();
            d.Path = p;
            d.Items = new List<string>(items);
            d.Index = index;
            d.Mode = mode;
            d.Ref = refPath;
            d.RefRight = refRight;
            d.Selection = selection;
            d.Token = listToken;
            pending = d;
            int i = items.FindIndex(delegate(string x) { return Eq(x, p); });
            if (i >= 0)
            {
                items.RemoveAt(i);
                if (i < index) index--;
            }
            if (Eq(p, refPath)) { mode = Cmp.None; refPath = null; }
            if (items.Count < 2) mode = Cmp.None;
            flip = -1;
            int max = items.Count - 1;
            index = Math.Min(index, max);
            if (mode != Cmp.None && Eq(Current, refPath)) index = index > 0 ? index - 1 : Math.Min(index + 1, max);
            if (A.Path != null && Eq(A.Path, p)) A.Clear();
            if (B.Path != null && Eq(B.Path, p)) B.Clear();
            ShowAll(true);
            toast.Margin = new Thickness(0, 0, 0, 84);   // ordinary messages go above the undo toast
            undo.Show("Deleted " + Path.GetFileName(p));
        }

        void UndoDelete()
        {
            Pending d = pending;
            if (d == null) return;
            pending = null;
            undo.Hide();
            toast.Margin = new Thickness(0, 0, 0, 28);
            if (d.Token != listToken) { toast.Show("Kept " + Path.GetFileName(d.Path)); return; }   // another folder is open now
            items.Clear();
            items.AddRange(d.Items);
            index = d.Index;
            mode = items.Count > 1 ? d.Mode : Cmp.None;
            refPath = d.Ref;
            refRight = d.RefRight;
            selection = d.Selection;
            flip = -1;
            ShowAll(true);
        }

        // Sends the pending photo to the Recycle Bin. async: off the UI thread (countdown ended); else now (closing).
        void CommitDelete(bool async)
        {
            Pending d = pending;
            if (d == null) return;
            pending = null;
            undo.Hide();
            toast.Margin = new Thickness(0, 0, 0, 28);
            loader.Forget(d.Path);
            WaitCallback work = delegate
            {
                try
                {
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(d.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Log.Error("delete " + d.Path, ex);
                    if (async) Dispatcher.BeginInvoke(new Action(delegate { toast.Show("Couldn't delete " + Path.GetFileName(d.Path) + ": " + ex.Message); }));
                }
            };
            if (!async) { work(null); return; }
            // STA for the shell's error dialogs; foreground so closing the window does not cut the delete short.
            Thread t = new Thread(delegate() { work(null); });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        void CopyFile()
        {
            string p = Target();
            if (p == null) return;
            try
            {
                StringCollection sc = new StringCollection();
                sc.Add(p);
                Clipboard.SetFileDropList(sc);
                toast.Show("Copied");
            }
            catch (Exception ex) { toast.Show("Couldn't copy: " + ex.Message); }
        }

        // Full path as text (no quotes), e.g. for a file field or a chat.
        void CopyPath()
        {
            string p = Target();
            if (p == null) return;
            try { Clipboard.SetText(p); toast.Show("Path copied"); }
            catch (Exception ex) { toast.Show("Couldn't copy: " + ex.Message); }
        }

        static void ShowInFolder(string p)
        {
            try { Process.Start("explorer.exe", "/select,\"" + p + "\""); } catch (Exception ex) { Log.Error("explorer", ex); }
        }

        void ContextMenuAt()
        {
            string p = Target();
            if (p == null) return;   // nothing to act on (Open was removed from this menu)
            Menu m = new Menu();
            {
                m.Add("Show in folder", "", delegate { ShowInFolder(p); });
                m.Add("Copy", "Ctrl+C", CopyFile);
                m.Add("Copy path", "Ctrl+Shift+C", CopyPath);
                m.Separator();
                m.Add("Rotate right", "R", delegate { Rotate(1); });
                m.Add("Rotate left", "Shift+R", delegate { Rotate(-1); });
                m.Separator();
                m.Add(full ? "Exit full screen" : "Full screen", "F", delegate { SetFull(!full); });
                m.Add(mode == Cmp.None && !slots ? "Compare" : "Close compare", "P", ToggleCompare);
                m.Add("Properties", "I", TogglePane);
                m.Separator();
                m.Add("Delete", "Delete", AskDelete);
            }
            m.Open(stage, PlacementMode.MousePoint);
        }

        void MoreMenu(UIElement at)
        {
            Menu m = new Menu();
            m.Add("Keyboard shortcuts", "F1", ShowKeys);
            m.Add("Set as default photo viewer…", "", delegate
            {
                string err = App.Register();
                if (err != null) toast.Show(err);
                else
                {
                    try { Process.Start("ms-settings:defaultapps?registeredAppUser=vPhoto"); }
                    catch { Process.Start("ms-settings:defaultapps"); }
                }
            });
            m.OpenBelowRight(at);
        }

        void ShowKeys()
        {
            Card c = new Card("Keyboard shortcuts", 460);
            string[,] k = {
                { "Left / Right", "Previous / next photo" }, { "Home / End", "First / last photo" },
                { "Mouse wheel, + / -", "Zoom in / out" }, { "Ctrl / right button + wheel", "Previous / next photo" }, { "Z, double-click", "Fit / 100%" },
                { "R, Shift+R", "Rotate right / left" },
                { "Delete, Ctrl+Z", "Delete (Recycle Bin), undo" }, { "F, F11", "Full screen" }, { "P", "Compare" },
                { "1 / 2", "Reference / Overlay" }, { "S", "Swap sides (Reference)" },
                { "D, [ and ]", "Line direction, move line (Overlay)" }, { "Shift + Left / Right", "Show one of the two photos" },
                { "I, Alt+Enter", "Properties" }, { "Ctrl+O, Ctrl+C", "Open, copy file" }, { "Ctrl+Shift+C", "Copy path" }, { "Esc", "Close compare / full screen" }, { "F1", "Keyboard shortcuts" } };
            for (int i = 0; i < k.GetLength(0); i++)
            {
                Grid g = new Grid();
                g.Margin = new Thickness(0, 0, 0, 6);
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.Children.Add(Theme.Label(k[i, 0], 12.5, Theme.Text));
                TextBlock d = Theme.Label(k[i, 1], 12.5, Theme.Dim);
                Grid.SetColumn(d, 1);
                g.Children.Add(d);
                c.Body.Children.Add(g);
            }
            c.Button("Close", true, false, CloseCard);
            c.OnAccept = c.OnCancel = CloseCard;
            OpenCard(c);
        }

        void OpenCard(Card c)
        {
            if (card != null) root.Children.Remove(card);
            card = c;
            Grid.SetRowSpan(c, 2);
            Panel.SetZIndex(c, 100);
            root.Children.Add(c);
            Mouse.OverrideCursor = null;
            Theme.To(c, OpacityProperty, 1, Theme.Fast, null);
            if (c.Primary != null) c.Primary.Focus();
        }

        void CloseCard()
        {
            Card c = card;
            if (c == null) return;
            card = null;
            Theme.To(c, OpacityProperty, 0, Theme.Fast, delegate { root.Children.Remove(c); });
            c.IsHitTestVisible = false;
            Keyboard.Focus(this);
        }

        // ================= keys =================

        void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.LeftShift || e.Key == Key.RightShift) SetShiftHeld(true);
            Key k = e.Key == Key.System ? e.SystemKey : e.Key;
            if (HandleKey(k, Keyboard.Modifiers)) e.Handled = true;
        }

        bool HandleKey(Key k, ModifierKeys m)
        {
            bool ctrl = (m & ModifierKeys.Control) != 0, shift = (m & ModifierKeys.Shift) != 0, alt = (m & ModifierKeys.Alt) != 0;
            if (card != null)
            {
                if (k == Key.Escape) { card.Cancel(); return true; }
                if (k == Key.Enter && !(Keyboard.FocusedElement is Pressable && Keyboard.FocusedElement != card.Primary)) { card.Accept(); return true; }
                return k != Key.Tab && k != Key.Space && k != Key.Enter;
            }
            bool done = true;
            switch (k)
            {
                case Key.Left:
                case Key.Right:
                    {
                        int d = k == Key.Right ? 1 : -1;
                        if (shift && mode == Cmp.Reference) Flip(d > 0 ? 1 : 0);
                        else if (!ctrl && !alt) Go(d);
                        break;
                    }
                case Key.Home: GoTo(0); break;
                case Key.End: GoTo(items.Count - 1); break;
                case Key.Delete: AskDelete(); break;
                case Key.F11: SetFull(!full); break;
                case Key.F: if (!ctrl && !alt) SetFull(!full); else done = false; break;
                case Key.Escape:
                    if (mode != Cmp.None || slots) ExitCompare();
                    else if (full) SetFull(false);
                    else done = false;
                    break;
                case Key.P: if (!ctrl) ToggleCompare(); break;
                case Key.S: if (mode == Cmp.Reference && !ctrl) Swap(); else done = false; break;
                case Key.D: if (mode == Cmp.Overlay && !ctrl) ToggleLine(); else done = false; break;
                case Key.I: if (!ctrl) TogglePane(); break;
                case Key.Enter: if (alt) TogglePane(); else done = false; break;
                case Key.O: if (ctrl) OpenDialog(); else done = false; break;
                case Key.C: if (ctrl && shift) CopyPath(); else if (ctrl) CopyFile(); else done = false; break;
                case Key.Z:
                    if (ctrl) { if (pending != null) UndoDelete(); else done = false; }
                    else if (!alt) ToggleZoom();
                    else done = false;
                    break;
                case Key.R: if (!alt) Rotate(shift ? -1 : 1); else done = false; break;
                case Key.D1: case Key.NumPad1: if (!ctrl && mode != Cmp.None) SetMode(Cmp.Reference); else done = false; break;
                case Key.D2: case Key.NumPad2: if (!ctrl && mode != Cmp.None) SetMode(Cmp.Overlay); else done = false; break;
                case Key.OemPlus: case Key.Add: Zoom(1); break;
                case Key.OemMinus: case Key.Subtract: Zoom(-1); break;
                case Key.OemOpenBrackets: case Key.OemCloseBrackets:
                    if (mode == Cmp.Overlay) { split = Util.Clamp(split + (k == Key.OemCloseBrackets ? 0.05 : -0.05), 0, 1); UpdateSplit(); }
                    else done = false;
                    break;
                case Key.F1: ShowKeys(); break;
                default: done = false; break;
            }
            return done;
        }

        void SetShiftHeld(bool on)
        {
            if (shiftHeld == on) return;
            shiftHeld = on;
            PaintShiftHint();
        }

        void PaintShiftHint()
        {
            if (shiftHint == null) return;
            shiftHint.Background = shiftHeld ? Theme.OpenBlue : Brushes.Transparent;
            shiftIcon.Stroke = shiftHeld ? Brushes.White : Theme.Dim;
        }

        void OnKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.LeftShift || e.Key == Key.RightShift) SetShiftHeld(false);
            if ((e.Key == Key.LeftShift || e.Key == Key.RightShift) && flip >= 0)
            {
                flip = -1;
                ShowAll(false);
            }
        }

        void Fit() { foreach (PhotoView v in Views) v.FitAnimated(false); }

        // Z / zoom pill: fit <-> 100%.
        void ToggleZoom()
        {
            PhotoView p = Primary;
            if (!p.HasImage) return;
            if (p.IsFit) p.Actual(new Point(p.ActualWidth / 2, p.ActualHeight / 2));
            else Fit();
        }

        // Rotates the view of the photo a file action applies to (view only, kept for this session).
        void Rotate(int dir)
        {
            string t = Target();
            if (t == null) return;
            foreach (PhotoView v in new PhotoView[] { A, B })
                if (v.HasImage && v.Visibility == Visibility.Visible && Eq(v.Shown, t)) { v.Rotate(dir); return; }
        }
        void Zoom(int d) { PhotoView p = Primary; if (p.HasImage) p.ZoomStep(d); }

        IEnumerable<PhotoView> Views
        {
            get
            {
                if (A.HasImage) yield return A;
                if (B.HasImage && B.Visibility == Visibility.Visible) yield return B;
            }
        }

        // ================= full screen and window state =================

        void SetFull(bool on)
        {
            if (on == full || hwnd == IntPtr.Zero) return;
            if (on)
            {
                wasMax = WindowState == WindowState.Maximized;
                normal = wasMax ? RestoreBounds : new Rect(Left, Top, Width, Height);
                full = true;
                chrome.CaptionHeight = 0;
                chrome.ResizeBorderThickness = new Thickness(0);
                chrome.GlassFrameThickness = new Thickness(0);   // the 1 px glass edge and the Windows 11 border showed round the photo
                Native.Border(hwnd, false);
                if (wasMax) WindowState = WindowState.Normal;
                Native.MONITORINFO mi = Native.Monitor(Native.MonitorFromWindow(hwnd, 2));
                Native.RECT r = mi.rcMonitor;
                Native.Corners(hwnd, false);
                int ox = Offscreen ? -30000 - r.Left : 0;
                Native.SetWindowPos(hwnd, IntPtr.Zero, r.Left + ox, r.Top, r.Right - r.Left, r.Bottom - r.Top, Native.SWP_NOZORDER | Native.SWP_FRAMECHANGED | (Offscreen ? Native.SWP_NOACTIVATE : 0));
            }
            else
            {
                full = false;
                Mouse.OverrideCursor = null;
                chrome.CaptionHeight = 32;
                chrome.ResizeBorderThickness = new Thickness(6);
                chrome.GlassFrameThickness = new Thickness(0, 0, 0, 1);
                Native.Border(hwnd, true);
                Native.Corners(hwnd, true);
                Left = normal.X; Top = normal.Y; Width = normal.Width; Height = normal.Height;
                if (wasMax) WindowState = WindowState.Maximized;
            }
            PlaceChrome();
            FixMaxPadding();
            UpdateChrome();
        }

        // Full screen: the window bar floats over the photo and appears when the pointer reaches the top edge.
        void PlaceChrome()
        {
            if (full)
            {
                Grid.SetRow(title, 1);
                Panel.SetZIndex(title, 20);
                Reveal(title, false);
            }
            else
            {
                Grid.SetRow(title, 0);
                Panel.SetZIndex(title, 0);
                title.BeginAnimation(OpacityProperty, null);
                title.Opacity = 1;
                title.Visibility = Visibility.Visible;
            }
        }

        void Reveal(UIElement u, bool on)
        {
            if (on)
            {
                if (u.Visibility == Visibility.Visible && u.Opacity > 0.99) return;
                u.Visibility = Visibility.Visible;
                Theme.To(u, OpacityProperty, 1, Theme.Fast, null);
            }
            else if (u.Visibility == Visibility.Visible)
                Theme.To(u, OpacityProperty, 0, Theme.Normal, delegate { if (full && u.Opacity < 0.01) u.Visibility = Visibility.Collapsed; });
        }

        void OnWindowMouse(object sender, MouseEventArgs e)
        {
            Point p = e.GetPosition(root);
            if (!full) return;
            if (Mouse.OverrideCursor != null) Mouse.OverrideCursor = null;
            idle.Stop();
            idle.Start();
            Reveal(title, p.Y < 10 || (title.Visibility == Visibility.Visible && p.Y < 44));
        }

        void OnSourceInitialized(object sender, EventArgs e)
        {
            hwnd = new WindowInteropHelper(this).Handle;
            Native.DarkFrame(hwnd);
            Native.Corners(hwnd, true);
            // Window mode always opens centred on the display under the pointer, at the last size.
            IntPtr mon = Native.CursorMonitor();
            Native.MONITORINFO mi = Native.Monitor(mon);
            double k = Native.MonitorScale(mon);
            Native.RECT wa = mi.rcWork;
            int ww = wa.Right - wa.Left, wh = wa.Bottom - wa.Top;
            int pw = (int)Math.Min(ww, Prefs.Num("W", 1280) * k), ph = (int)Math.Min(wh, Prefs.Num("H", 820) * k);
            pw = Math.Max(pw, (int)(MinWidth * k));
            ph = Math.Max(ph, (int)(MinHeight * k));
            Native.SetWindowPos(hwnd, IntPtr.Zero, wa.Left + (ww - pw) / 2, wa.Top + (wh - ph) / 2, pw, ph, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            if (Offscreen) Native.SetWindowPos(hwnd, IntPtr.Zero, -30000, wa.Top, pw, ph, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            if (Prefs.Bool("Max", false) && !Offscreen) WindowState = WindowState.Maximized;
            if (Prefs.Bool("Fullscreen", false))
                Dispatcher.BeginInvoke(new Action(delegate { SetFull(true); wasMax = Prefs.Bool("Max", false); }), DispatcherPriority.Loaded);
            UpdateMaxIcon();
            // Added after WindowChrome's own hook so it runs first (HwndSource calls the newest hook first).
            Dispatcher.BeginInvoke(new Action(delegate { HwndSource src = HwndSource.FromHwnd(hwnd); if (src != null) src.AddHook(EdgeHook); }), DispatcherPriority.Loaded);
        }

        // WindowChrome lets hit-test-visible elements (the caption buttons) win over the resize band, so the top-right
        // corner could not be grabbed. The band along every edge resizes first, as in other windows.
        IntPtr EdgeHook(IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled)
        {
            const int WM_NCHITTEST = 0x84;
            if (msg != WM_NCHITTEST || full || WindowState != WindowState.Normal) return IntPtr.Zero;
            long v = lp.ToInt64();
            int x = (short)(v & 0xffff), y = (short)((v >> 16) & 0xffff);
            Native.RECT r;
            if (!Native.GetWindowRect(hwnd, out r)) return IntPtr.Zero;
            PresentationSource ps = PresentationSource.FromVisual(this);
            double k = ps != null && ps.CompositionTarget != null ? ps.CompositionTarget.TransformToDevice.M11 : 1;
            int band = (int)Math.Round(chrome.ResizeBorderThickness.Top * k);
            bool l = x < r.Left + band, rt = x >= r.Right - band, t = y < r.Top + band, b = y >= r.Bottom - band;
            int ht = t ? (l ? 13 : rt ? 14 : 12) : b ? (l ? 16 : rt ? 17 : 15) : l ? 10 : rt ? 11 : 0;   // HTTOP(LEFT/RIGHT), HTBOTTOM.., HTLEFT, HTRIGHT
            if (ht == 0) return IntPtr.Zero;
            handled = true;
            return new IntPtr(ht);
        }

        // A maximized WindowChrome window hangs over the monitor edges by the frame size: pad the content back in.
        void FixMaxPadding()
        {
            if (hwnd == IntPtr.Zero) return;
            if (WindowState != WindowState.Maximized || full) { root.Margin = new Thickness(0); return; }
            Native.RECT w;
            Native.GetWindowRect(hwnd, out w);
            Native.RECT a = Native.Monitor(Native.MonitorFromWindow(hwnd, 2)).rcWork;
            PresentationSource ps = PresentationSource.FromVisual(this);
            double k = ps != null && ps.CompositionTarget != null ? ps.CompositionTarget.TransformToDevice.M11 : 1;
            root.Margin = new Thickness(Math.Max(0, a.Left - w.Left) / k, Math.Max(0, a.Top - w.Top) / k, Math.Max(0, w.Right - a.Right) / k, Math.Max(0, w.Bottom - a.Bottom) / k);
        }

        void SaveState()
        {
            Prefs.Set("Fullscreen", full);
            bool max = full ? wasMax : WindowState == WindowState.Maximized;
            Rect r = full ? normal : (WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds);
            Prefs.Set("Max", max);
            if (r.Width > 0 && r.Height > 0 && !double.IsInfinity(r.Width)) { Prefs.Set("W", r.Width); Prefs.Set("H", r.Height); }
            Prefs.Set("CompareMode", (double)(int)lastMode);
            Prefs.Save();
        }
    }

    static class TextExt
    {
        // Tabular figures so the zoom label does not jitter.
        public static void FontFeatures(this TextBlock t) { System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular); }
    }
}
