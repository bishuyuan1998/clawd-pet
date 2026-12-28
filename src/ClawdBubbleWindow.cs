using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ClawdPet
{
    /// <summary>
    /// Native WPF Multi-Task Notification Stack &amp; Liquid-Glass Activity Pill.
    /// Supports single task pill, collapsed peeking card deck (2+ tasks), expanded vertical stack
    /// (up to 4 visible cards with smooth wheel scrolling), per-card inline Follow-up with Tab prompt
    /// suggestion, dismiss / mark-read controls, and idle QuickChat pill.
    /// </summary>
    internal sealed class ClawdBubbleWindow : Window
    {
        private const int MaxVisibleCards = 4;

        private readonly Action<string, string, string> _onSend;
        private readonly Action<string, long, string, bool> _onOpenClaude;
        private readonly Action<string> _onRequestComposer;
        private readonly Action _onCollapseComposer;
        private readonly Action<bool> _onToggleStack;
        private readonly Action<string, long> _onDismissTask;

        private bool _forceClosing = false;
        private bool _composerOpen = false;
        private string _composerSessionKey = null;
        private bool _stackExpanded = false;
        private int _totalTaskCount = 0;
        private int _scrollOffset = 0;
        private DateTime _composerOpenedAt = DateTime.MinValue;
        private double _anchorRightX = 0;
        private double _anchorBottomY = 0;
        private double _shimmerPhase = 0.0;
        private double _starAngle = 0.0;
        private List<ClawdTaskItem> _lastTasks = new List<ClawdTaskItem>();

        private StackPanel _rootStack;
        private Grid _deckHost;
        private Border _deckBack2;
        private Border _deckBack1;
        private StackPanel _cardsPanel;
        private readonly CardSlot[] _slots = new CardSlot[MaxVisibleCards];

        // Idle QuickChat pill (280px, radius 20)
        private Border _quickChatRim;
        private TextBox _quickInputBox;
        private TextBlock _quickPlaceholder;
        private Border _quickSendCircle;

        private sealed class CardSlot
        {
            public Border Rim;
            public Border Sheen;
            public Grid StatusBlock;
            public Canvas StarburstCanvas;
            public RotateTransform StarburstRotate;
            public TextBlock InlineIconText;
            public TextBlock TitleText;
            public TextBlock SubtitleText;
            public LinearGradientBrush ShimmerBrush;
            public StackPanel HoverActions;
            public Border DismissBtn;
            public Border FollowUpPill;
            public TextBox InputBox;
            public TextBlock PlaceholderText;
            public Border TabBadge;
            public Border SendCircle;

            public string SessionKey = "";
            public string Title = "Claude";
            public long RequestSeq = 0;
            public string Suggestion = "";
            public bool IsWorking = false;
            public bool UseShimmer = false;
            public bool ComposerActive = false;
        }

        public ClawdBubbleWindow(
            Action<string, string, string> onSend,
            Action<string, long, string, bool> onOpenClaude,
            Action<string> onRequestComposer,
            Action onCollapseComposer,
            Action<bool> onToggleStack,
            Action<string, long> onDismissTask)
        {
            _onSend = onSend;
            _onOpenClaude = onOpenClaude;
            _onRequestComposer = onRequestComposer;
            _onCollapseComposer = onCollapseComposer;
            _onToggleStack = onToggleStack;
            _onDismissTask = onDismissTask;

            Title = "Clawd Bubble";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = 366; // 330px card + 18px shadow margin each side
            SizeToContent = SizeToContent.Height;
            FontFamily = new FontFamily("Noto Serif CJK SC, Georgia, Segoe UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            BuildBubbleUi();

            SizeChanged += (s, e) => Reposition();
            PreviewMouseWheel += OnBubbleMouseWheel;
            Deactivated += (s, e) =>
            {
                if (_composerOpen && (DateTime.Now - _composerOpenedAt).TotalMilliseconds > 260)
                    _onCollapseComposer();
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int ex = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
                NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, ex | NativeMethods.WS_EX_TOOLWINDOW);
            }
            catch { }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!_forceClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnClosing(e);
        }

        public void EnsureTopmost()
        {
            try
            {
                if (!IsVisible) return;
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    NativeMethods.SetWindowPos(
                        hwnd,
                        NativeMethods.HWND_TOPMOST,
                        0, 0, 0, 0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                }
            }
            catch { }
        }

        private static LinearGradientBrush MakeOuterRimBrush()
        {
            var outerRim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            outerRim.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#33FFFFFF"), 0.0));
            outerRim.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#1FFFFFFF"), 0.12));
            outerRim.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#1FFFFFFF"), 0.88));
            outerRim.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#14FFFFFF"), 1.0));
            outerRim.Freeze();
            return outerRim;
        }

        private static LinearGradientBrush MakeInnerBevelBrush()
        {
            var bevelBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            bevelBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#18FFFFFF"), 0.0));
            bevelBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#00FFFFFF"), 0.14));
            bevelBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#00FFFFFF"), 0.88));
            bevelBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#0AFFFFFF"), 1.0));
            bevelBrush.Freeze();
            return bevelBrush;
        }

        private void BuildBubbleUi()
        {
            var outerRim = MakeOuterRimBrush();
            var bevelBrush = MakeInnerBevelBrush();

            _rootStack = new StackPanel
            {
                Margin = new Thickness(18, 12, 18, 18)
            };

            _deckHost = new Grid();

            // Collapsed stack backing layer 2 (peeking 12px above top when 3+ tasks & collapsed)
            _deckBack2 = new Border
            {
                Width = 298,
                Height = 36,
                CornerRadius = new CornerRadius(22),
                Background = B("#881B1B1D"),
                BorderBrush = B("#16FFFFFF"),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Cursor = Cursors.Hand,
                Visibility = Visibility.Collapsed
            };
            _deckBack2.MouseLeftButtonDown += (s, e) => { e.Handled = true; _onToggleStack(true); };
            _deckHost.Children.Add(_deckBack2);

            // Collapsed stack backing layer 1 (peeking 6px above top when 2+ tasks & collapsed)
            _deckBack1 = new Border
            {
                Width = 314,
                Height = 40,
                CornerRadius = new CornerRadius(24),
                Background = B("#C21E1E20"),
                BorderBrush = B("#22FFFFFF"),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Cursor = Cursors.Hand,
                Visibility = Visibility.Collapsed
            };
            _deckBack1.MouseLeftButtonDown += (s, e) => { e.Handled = true; _onToggleStack(true); };
            _deckHost.Children.Add(_deckBack1);

            _cardsPanel = new StackPanel();
            for (int i = 0; i < MaxVisibleCards; i++)
            {
                _slots[i] = BuildCardSlot(outerRim, bevelBrush);
                _slots[i].Rim.Visibility = Visibility.Collapsed;
                _cardsPanel.Children.Add(_slots[i].Rim);
            }
            _deckHost.Children.Add(_cardsPanel);
            _rootStack.Children.Add(_deckHost);

            BuildQuickChatPill(outerRim, bevelBrush);
            _rootStack.Children.Add(_quickChatRim);

            Content = _rootStack;
        }

        private CardSlot BuildCardSlot(LinearGradientBrush outerRim, LinearGradientBrush bevelBrush)
        {
            var slot = new CardSlot();

            slot.Rim = new Border
            {
                CornerRadius = new CornerRadius(28),
                Background = B("#E6202020"),
                BorderBrush = outerRim,
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect
                {
                    BlurRadius = 16,
                    ShadowDepth = 3,
                    Direction = 270,
                    Color = Colors.Black,
                    Opacity = 0.35
                }
            };

            var innerHost = new Grid();
            slot.Sheen = new Border
            {
                CornerRadius = new CornerRadius(27),
                BorderBrush = bevelBrush,
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false
            };
            innerHost.Children.Add(slot.Sheen);

            var cardStack = new StackPanel();

            slot.StatusBlock = new Grid
            {
                MinHeight = 56,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            slot.StatusBlock.MouseEnter += (s, e) => { slot.HoverActions.Opacity = 1.0; slot.HoverActions.IsHitTestVisible = true; };
            slot.StatusBlock.MouseLeave += (s, e) => { slot.HoverActions.Opacity = 0.0; slot.HoverActions.IsHitTestVisible = false; };
            slot.StatusBlock.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                if (_totalTaskCount > 1 && !_stackExpanded && !slot.ComposerActive)
                {
                    _onToggleStack(true);
                }
                else if (slot.ComposerActive)
                {
                    _onCollapseComposer();
                }
                else
                {
                    _onRequestComposer(slot.SessionKey);
                }
            };

            var textStack = new StackPanel
            {
                Margin = new Thickness(16, 12, 16, 12),
                VerticalAlignment = VerticalAlignment.Center
            };

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            slot.StarburstCanvas = new Canvas
            {
                Width = 14,
                Height = 14,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            slot.StarburstRotate = new RotateTransform(0, 7.0, 7.0);
            slot.StarburstCanvas.RenderTransform = slot.StarburstRotate;
            var starBrush = B("#D87656");
            for (int r = 0; r < 4; r++)
            {
                var ray = new Rectangle
                {
                    Width = 1.75,
                    Height = 11.2,
                    RadiusX = 0.85,
                    RadiusY = 0.85,
                    Fill = starBrush,
                    RenderTransform = new RotateTransform(r * 45.0, 0.875, 5.6)
                };
                Canvas.SetLeft(ray, 7.0 - 0.875);
                Canvas.SetTop(ray, 7.0 - 5.6);
                slot.StarburstCanvas.Children.Add(ray);
            }

            slot.InlineIconText = new TextBlock
            {
                Text = "",
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = B("#30D158"),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            slot.TitleText = new TextBlock
            {
                Text = "Claude",
                FontSize = 13,
                LineHeight = 16,
                FontWeight = FontWeights.Bold,
                Foreground = B("#F5F5F5"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 266,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(slot.StarburstCanvas);
            titleRow.Children.Add(slot.InlineIconText);
            titleRow.Children.Add(slot.TitleText);

            slot.ShimmerBrush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            slot.ShimmerBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#9E9E9E"), 0.0));
            slot.ShimmerBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#F5F5F5"), 0.14));
            slot.ShimmerBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#9E9E9E"), 0.28));

            slot.SubtitleText = new TextBlock
            {
                Text = "Thinking",
                FontSize = 13,
                LineHeight = 16,
                FontWeight = FontWeights.Normal,
                Foreground = B("#A3A3A3"),
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 34,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            textStack.Children.Add(titleRow);
            textStack.Children.Add(slot.SubtitleText);
            slot.StatusBlock.Children.Add(textStack);

            // Hover-reveal 32x32 circular glass controls
            slot.HoverActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 12, 16, 0),
                Opacity = 0.0,
                IsHitTestVisible = false
            };
            var btnReply = MakeCircleAction("↩", "Follow up", () =>
            {
                if (slot.ComposerActive) _onCollapseComposer();
                else _onRequestComposer(slot.SessionKey);
            });
            btnReply.Margin = new Thickness(0, 0, 8, 0);
            var btnOpen = MakeCircleAction("↗", "Open Claude", () => _onOpenClaude(slot.SessionKey, slot.RequestSeq, slot.Title, !slot.IsWorking));
            slot.DismissBtn = MakeCircleAction("×", "Dismiss", () => _onDismissTask(slot.SessionKey, slot.RequestSeq));
            slot.DismissBtn.Margin = new Thickness(8, 0, 0, 0);
            slot.DismissBtn.Visibility = Visibility.Collapsed;

            slot.HoverActions.Children.Add(btnReply);
            slot.HoverActions.Children.Add(btnOpen);
            slot.HoverActions.Children.Add(slot.DismissBtn);
            slot.StatusBlock.Children.Add(slot.HoverActions);

            cardStack.Children.Add(slot.StatusBlock);

            // Inline Follow-up composer pill
            slot.FollowUpPill = new Border
            {
                CornerRadius = new CornerRadius(24),
                Background = B("#2C2C2E"),
                Margin = new Thickness(14, 0, 14, 14),
                Padding = new Thickness(12, 6, 6, 6),
                Visibility = Visibility.Collapsed
            };
            var inGrid = new Grid();
            inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var boxWrap = new Grid();
            slot.PlaceholderText = new TextBlock
            {
                Text = "Follow up",
                FontSize = 13,
                Foreground = B("#8E8B82"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false,
                Margin = new Thickness(1, 0, 2, 0)
            };
            slot.InputBox = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = B("#F6F5F0"),
                CaretBrush = B("#D87656"),
                FontSize = 13,
                VerticalContentAlignment = VerticalAlignment.Center,
                AcceptsReturn = false,
                MaxLength = 4000,
                MinHeight = 24
            };
            slot.InputBox.TextChanged += (s, e) => RefreshSlotPlaceholder(slot);
            slot.InputBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Tab && string.IsNullOrEmpty(slot.InputBox.Text) && !string.IsNullOrEmpty(slot.Suggestion))
                {
                    e.Handled = true;
                    AcceptSlotSuggestion(slot);
                }
                else if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    SubmitSlotInput(slot);
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    _onCollapseComposer();
                }
            };
            boxWrap.Children.Add(slot.PlaceholderText);
            boxWrap.Children.Add(slot.InputBox);
            Grid.SetColumn(boxWrap, 0);
            inGrid.Children.Add(boxWrap);

            slot.TabBadge = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = B("#1CFFFFFF"),
                BorderBrush = B("#2CFFFFFF"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(5, 1, 5, 1),
                Height = 19,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 2, 0),
                Cursor = Cursors.Hand,
                ToolTip = "Press Tab to accept prompt suggestion",
                Visibility = Visibility.Collapsed
            };
            slot.TabBadge.Child = new TextBlock
            {
                Text = "Tab",
                FontSize = 10,
                FontWeight = FontWeights.Medium,
                Foreground = B("#B0ADA4"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            slot.TabBadge.MouseLeftButtonDown += (s, e) => { e.Handled = true; AcceptSlotSuggestion(slot); };
            slot.TabBadge.MouseEnter += (s, e) => slot.TabBadge.Background = B("#2EFFFFFF");
            slot.TabBadge.MouseLeave += (s, e) => slot.TabBadge.Background = B("#1CFFFFFF");
            Grid.SetColumn(slot.TabBadge, 1);
            inGrid.Children.Add(slot.TabBadge);

            slot.SendCircle = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = B("#20FFFFFF"),
                Cursor = Cursors.Hand,
                Margin = new Thickness(6, 0, 0, 0)
            };
            slot.SendCircle.Child = new TextBlock
            {
                Text = "↑",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("#F5F4EE"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -1, 0, 0)
            };
            slot.SendCircle.MouseLeftButtonDown += (s, e) => { e.Handled = true; SubmitSlotInput(slot); };
            Grid.SetColumn(slot.SendCircle, 2);
            inGrid.Children.Add(slot.SendCircle);

            slot.FollowUpPill.Child = inGrid;
            cardStack.Children.Add(slot.FollowUpPill);

            innerHost.Children.Add(cardStack);
            slot.Rim.Child = innerHost;
            return slot;
        }

        private void BuildQuickChatPill(LinearGradientBrush outerRim, LinearGradientBrush bevelBrush)
        {
            _quickChatRim = new Border
            {
                Width = 280,
                HorizontalAlignment = HorizontalAlignment.Right,
                CornerRadius = new CornerRadius(20),
                Background = B("#E6202020"),
                BorderBrush = outerRim,
                BorderThickness = new Thickness(1),
                Visibility = Visibility.Collapsed,
                Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Color = Colors.Black, Opacity = 0.35 }
            };
            var host = new Grid();
            host.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(19),
                BorderBrush = bevelBrush,
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false
            });
            var row = new Grid { Margin = new Thickness(14, 6, 6, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var wrap = new Grid();
            _quickPlaceholder = new TextBlock
            {
                Text = "Ask Claude…",
                FontSize = 13,
                Foreground = B("#8E8B82"),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _quickInputBox = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = B("#F6F5F0"),
                CaretBrush = B("#D87656"),
                FontSize = 13,
                VerticalContentAlignment = VerticalAlignment.Center,
                AcceptsReturn = false,
                MaxLength = 4000,
                MinHeight = 24
            };
            _quickInputBox.TextChanged += (s, e) => RefreshQuickPlaceholder();
            _quickInputBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; SubmitQuickInput(); }
                else if (e.Key == Key.Escape) { e.Handled = true; _onCollapseComposer(); }
            };
            wrap.Children.Add(_quickPlaceholder);
            wrap.Children.Add(_quickInputBox);
            Grid.SetColumn(wrap, 0);
            row.Children.Add(wrap);

            _quickSendCircle = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = B("#20FFFFFF"),
                Cursor = Cursors.Hand,
                Margin = new Thickness(6, 0, 0, 0)
            };
            _quickSendCircle.Child = new TextBlock
            {
                Text = "↑",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("#F5F4EE"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -1, 0, 0)
            };
            _quickSendCircle.MouseLeftButtonDown += (s, e) => { e.Handled = true; SubmitQuickInput(); };
            Grid.SetColumn(_quickSendCircle, 1);
            row.Children.Add(_quickSendCircle);

            host.Children.Add(row);
            _quickChatRim.Child = host;
        }

        private Border MakeCircleAction(string sym, string tip, Action onClick)
        {
            var b = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(16),
                Background = B("#26FFFFFF"),
                Cursor = Cursors.Hand,
                ToolTip = tip
            };
            b.Child = new TextBlock
            {
                Text = sym,
                FontSize = 13,
                Foreground = B("#F7F7F7"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; onClick(); };
            b.MouseEnter += (s, e) => b.Background = B("#2EFFFFFF");
            b.MouseLeave += (s, e) => b.Background = B("#26FFFFFF");
            return b;
        }

        private void OnBubbleMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_totalTaskCount <= 1) return;
            e.Handled = true;
            if (!_stackExpanded)
            {
                if (e.Delta > 0) _onToggleStack(true);
                return;
            }
            int maxOff = Math.Max(0, _totalTaskCount - MaxVisibleCards);
            if (maxOff > 0)
            {
                if (e.Delta > 0 && _scrollOffset > 0)
                {
                    _scrollOffset--;
                    ReapplyCurrentTasks();
                }
                else if (e.Delta < 0)
                {
                    if (_scrollOffset < maxOff)
                    {
                        _scrollOffset++;
                        ReapplyCurrentTasks();
                    }
                    else
                    {
                        _onToggleStack(false);
                    }
                }
            }
            else if (e.Delta < 0)
            {
                _onToggleStack(false);
            }
        }

        private void ReapplyCurrentTasks()
        {
            UpdateTasks(_lastTasks, _stackExpanded, _composerOpen, _composerSessionKey, _anchorRightX, _anchorBottomY, _composerOpenedAt);
        }

        private static void AcceptSlotSuggestion(CardSlot slot)
        {
            if (string.IsNullOrEmpty(slot.Suggestion)) return;
            slot.InputBox.Text = slot.Suggestion;
            slot.InputBox.CaretIndex = slot.InputBox.Text.Length;
            slot.InputBox.Focus();
            RefreshSlotPlaceholder(slot);
        }

        private static void RefreshSlotPlaceholder(CardSlot slot)
        {
            bool empty = string.IsNullOrEmpty(slot.InputBox.Text);
            bool hasSug = !string.IsNullOrEmpty(slot.Suggestion);
            slot.PlaceholderText.Text = hasSug ? slot.Suggestion : "Follow up";
            slot.PlaceholderText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            slot.TabBadge.Visibility = (empty && hasSug) ? Visibility.Visible : Visibility.Collapsed;
            slot.SendCircle.Background = empty ? B("#20FFFFFF") : B("#D87656");
        }

        private void SubmitSlotInput(CardSlot slot)
        {
            string t = (slot.InputBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(t)) return;
            slot.InputBox.Text = "";
            slot.Suggestion = "";
            RefreshSlotPlaceholder(slot);
            _onSend(slot.SessionKey, slot.Title, t);
        }

        private void RefreshQuickPlaceholder()
        {
            bool empty = string.IsNullOrEmpty(_quickInputBox.Text);
            _quickPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            _quickSendCircle.Background = empty ? B("#20FFFFFF") : B("#D87656");
        }

        private void SubmitQuickInput()
        {
            string t = (_quickInputBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(t)) return;
            _quickInputBox.Text = "";
            RefreshQuickPlaceholder();
            _onSend("", "", t);
        }

        public void StepShimmer(bool anyWorking)
        {
            if (!anyWorking) return;
            _starAngle = (_starAngle + 14.0) % 360.0;
            _shimmerPhase = (_shimmerPhase + 0.026) % 1.0;

            double o0 = 1.0, o1 = 1.0, o2 = 1.0;
            if (_shimmerPhase <= 0.40)
            {
                double t = _shimmerPhase / 0.40;
                double p = -0.20 + t * 1.40;
                o0 = Math.Max(0.0, Math.Min(1.0, p - 0.16));
                o1 = Math.Max(0.0, Math.Min(1.0, p));
                o2 = Math.Max(0.0, Math.Min(1.0, p + 0.16));
            }

            for (int i = 0; i < MaxVisibleCards; i++)
            {
                var slot = _slots[i];
                if (slot.Rim.Visibility != Visibility.Visible) continue;
                if (slot.IsWorking) slot.StarburstRotate.Angle = _starAngle;
                if (slot.UseShimmer)
                {
                    slot.ShimmerBrush.GradientStops[0].Offset = o0;
                    slot.ShimmerBrush.GradientStops[1].Offset = o1;
                    slot.ShimmerBrush.GradientStops[2].Offset = o2;
                }
            }
        }

        public void UpdateTasks(
            List<ClawdTaskItem> tasks,
            bool stackExpanded,
            bool composerOpen,
            string composerSessionKey,
            double anchorRightX,
            double anchorBottomY,
            DateTime openedAt)
        {
            bool wasComposer = _composerOpen;
            string prevComposerKey = _composerSessionKey;
            _lastTasks = tasks ?? new List<ClawdTaskItem>();
            _totalTaskCount = _lastTasks.Count;
            _stackExpanded = stackExpanded && _totalTaskCount > 1;
            _composerOpen = composerOpen;
            _composerSessionKey = composerSessionKey;
            _composerOpenedAt = openedAt;
            _anchorRightX = anchorRightX;
            _anchorBottomY = anchorBottomY;

            // Mode 0: Idle QuickChat pill
            if (_totalTaskCount == 0)
            {
                _deckHost.Visibility = Visibility.Collapsed;
                _quickChatRim.Visibility = composerOpen ? Visibility.Visible : Visibility.Collapsed;
                RefreshQuickPlaceholder();

                if (!IsVisible) Show();
                Reposition();

                if (composerOpen && !wasComposer)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { Activate(); _quickInputBox.Focus(); } catch { }
                    }), DispatcherPriority.Loaded);
                }
                return;
            }

            _quickChatRim.Visibility = Visibility.Collapsed;
            _deckHost.Visibility = Visibility.Visible;

            int maxOff = _stackExpanded ? Math.Max(0, _totalTaskCount - MaxVisibleCards) : 0;
            if (_scrollOffset > maxOff) _scrollOffset = maxOff;
            if (_scrollOffset < 0) _scrollOffset = 0;

            bool showDeck1 = (_totalTaskCount >= 2 && !_stackExpanded);
            bool showDeck2 = (_totalTaskCount >= 3 && !_stackExpanded);
            _deckBack1.Visibility = showDeck1 ? Visibility.Visible : Visibility.Collapsed;
            _deckBack2.Visibility = showDeck2 ? Visibility.Visible : Visibility.Collapsed;

            if (showDeck2)
            {
                _deckBack2.Margin = new Thickness(0, 0, 0, 0);
                _deckBack1.Margin = new Thickness(0, 6, 0, 0);
                _cardsPanel.Margin = new Thickness(0, 12, 0, 0);
            }
            else if (showDeck1)
            {
                _deckBack1.Margin = new Thickness(0, 0, 0, 0);
                _cardsPanel.Margin = new Thickness(0, 6, 0, 0);
            }
            else
            {
                _cardsPanel.Margin = new Thickness(0);
            }

            int slotsToShow = _stackExpanded ? Math.Min(MaxVisibleCards, _totalTaskCount - _scrollOffset) : 1;
            CardSlot newlyFocusedSlot = null;

            for (int i = 0; i < MaxVisibleCards; i++)
            {
                var slot = _slots[i];
                if (i >= slotsToShow)
                {
                    slot.Rim.Visibility = Visibility.Collapsed;
                    slot.ComposerActive = false;
                    continue;
                }

                var item = _lastTasks[_stackExpanded ? (_scrollOffset + i) : 0];
                slot.Rim.Visibility = Visibility.Visible;
                slot.Rim.Margin = (i == 0) ? new Thickness(0) : new Thickness(0, 8, 0, 0);

                slot.SessionKey = item.SessionKey;
                slot.Title = item.Title;
                slot.RequestSeq = item.RequestSeq;
                slot.IsWorking = item.Active;
                slot.UseShimmer = item.UseShimmer;
                slot.Suggestion = (item.Suggestion ?? "").Trim();

                slot.TitleText.Text = item.Title;
                if (!string.IsNullOrEmpty(item.InlineIcon))
                {
                    slot.StarburstCanvas.Visibility = Visibility.Collapsed;
                    slot.InlineIconText.Text = item.InlineIcon;
                    slot.InlineIconText.Foreground = B(item.IconColor);
                    slot.InlineIconText.Visibility = Visibility.Visible;
                }
                else
                {
                    slot.InlineIconText.Visibility = Visibility.Collapsed;
                    slot.StarburstCanvas.Visibility = Visibility.Visible;
                }
                slot.SubtitleText.Text = item.Subtitle;
                slot.SubtitleText.Foreground = item.UseShimmer ? (Brush)slot.ShimmerBrush : B("#B5B1A8");

                slot.DismissBtn.Visibility = !item.Active ? Visibility.Visible : Visibility.Collapsed;

                bool showSlotComposer = composerOpen && string.Equals(item.SessionKey, composerSessionKey, StringComparison.Ordinal);
                slot.ComposerActive = showSlotComposer;
                slot.FollowUpPill.Visibility = showSlotComposer ? Visibility.Visible : Visibility.Collapsed;
                RefreshSlotPlaceholder(slot);

                if (showSlotComposer && (!wasComposer || prevComposerKey != composerSessionKey))
                    newlyFocusedSlot = slot;
            }

            if (!IsVisible) Show();
            Reposition();

            if (newlyFocusedSlot != null)
            {
                var target = newlyFocusedSlot;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { Activate(); target.InputBox.Focus(); } catch { }
                }), DispatcherPriority.Loaded);
            }
        }

        public void PositionAbove(double anchorRightX, double anchorBottomY)
        {
            _anchorRightX = anchorRightX;
            _anchorBottomY = anchorBottomY;
            Reposition();
        }

        private void Reposition()
        {
            double w = ActualWidth > 10 ? ActualWidth : Width;
            double h = ActualHeight > 10 ? ActualHeight : 88;
            var wa = SystemParameters.WorkArea;
            double left = _anchorRightX - (w - 18);
            double top = _anchorBottomY - (h - 18) - 6;
            if (left < wa.Left - 10) left = wa.Left - 10;
            if (top < wa.Top - 6) top = wa.Top - 6;
            if (left + w > wa.Right + 12) left = Math.Max(wa.Left - 10, wa.Right - w + 12);
            if (top + h > wa.Bottom + 12) top = Math.Max(wa.Top - 6, wa.Bottom - h + 12);
            Left = Math.Round(left);
            Top = Math.Round(top);
            EnsureTopmost();
        }

        public void HideBubble()
        {
            _composerOpen = false;
            _composerSessionKey = null;
            if (IsVisible) Hide();
        }

        public void ForceClose()
        {
            _forceClosing = true;
            try { Close(); } catch { }
        }

        private static SolidColorBrush B(string hex)
        {
            var br = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            br.Freeze();
            return br;
        }
    }
}
