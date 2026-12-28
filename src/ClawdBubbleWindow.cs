using System;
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
    /// Minimalist anti-aliased dark-glass activity pill &amp; inline quick-reply bubble.
    /// Features a spinning 8-ray coral starburst, 5-second cadence shimmer sweep,
    /// hover-reveal circular action controls, and inline Follow-up / Ask Claude composer.
    /// </summary>
    internal sealed class ClawdBubbleWindow : Window
    {
        private readonly Action<string> _onSend;
        private readonly Action _onOpenClaude;
        private readonly Action _onRequestComposer;
        private readonly Action _onCollapseComposer;

        private bool _forceClosing = false;
        private bool _composerOpen = false;
        private DateTime _composerOpenedAt = DateTime.MinValue;
        private double _anchorRightX = 0;
        private double _anchorBottomY = 0;
        private double _shimmerPhase = 0.0;

        private Border _rimBorder;
        private Border _sheenOverlay;
        private Grid _statusBlock;
        private Canvas _starburstCanvas;
        private RotateTransform _starburstRotate;
        private double _starAngle = 0.0;
        private TextBlock _inlineIconText;
        private TextBlock _titleText;
        private TextBlock _subtitleText;
        private LinearGradientBrush _shimmerBrush;
        private StackPanel _hoverActions;

        private Border _followUpPill;
        private TextBox _inputBox;
        private TextBlock _placeholderText;
        private Border _tabBadge;
        private Border _sendCircle;
        private string _suggestion = "";
        private bool _showStatusMode = false;

        public ClawdBubbleWindow(
            Action<string> onSend,
            Action onOpenClaude,
            Action onRequestComposer,
            Action onCollapseComposer)
        {
            _onSend = onSend;
            _onOpenClaude = onOpenClaude;
            _onRequestComposer = onRequestComposer;
            _onCollapseComposer = onCollapseComposer;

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

        private void BuildBubbleUi()
        {
            var outerRim = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            outerRim.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#33FFFFFF"), 0.0));
            outerRim.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#1FFFFFFF"), 0.12));
            outerRim.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#1FFFFFFF"), 0.88));
            outerRim.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#14FFFFFF"), 1.0));
            outerRim.Freeze();

            _rimBorder = new Border
            {
                Margin = new Thickness(18, 14, 18, 18),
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
            var bevelBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            bevelBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#18FFFFFF"), 0.0));
            bevelBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#00FFFFFF"), 0.14));
            bevelBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#00FFFFFF"), 0.88));
            bevelBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#0AFFFFFF"), 1.0));
            bevelBrush.Freeze();

            _sheenOverlay = new Border
            {
                CornerRadius = new CornerRadius(27),
                BorderBrush = bevelBrush,
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false
            };
            innerHost.Children.Add(_sheenOverlay);

            var stack = new StackPanel();

            // Activity header block (330px x 56px min)
            _statusBlock = new Grid
            {
                MinHeight = 56,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            _statusBlock.MouseEnter += (s, e) => { _hoverActions.Opacity = 1.0; _hoverActions.IsHitTestVisible = true; };
            _statusBlock.MouseLeave += (s, e) => { _hoverActions.Opacity = 0.0; _hoverActions.IsHitTestVisible = false; };
            _statusBlock.MouseLeftButtonDown += (s, e) =>
            {
                if (!_composerOpen)
                {
                    e.Handled = true;
                    _onRequestComposer();
                }
            };

            var textStack = new StackPanel
            {
                Margin = new Thickness(16, 12, 16, 12),
                VerticalAlignment = VerticalAlignment.Center
            };

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _starburstCanvas = new Canvas
            {
                Width = 14,
                Height = 14,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            _starburstRotate = new RotateTransform(0, 7.0, 7.0);
            _starburstCanvas.RenderTransform = _starburstRotate;
            var starBrush = B("#D87656");
            for (int i = 0; i < 4; i++)
            {
                var ray = new Rectangle
                {
                    Width = 1.75,
                    Height = 11.2,
                    RadiusX = 0.85,
                    RadiusY = 0.85,
                    Fill = starBrush,
                    RenderTransform = new RotateTransform(i * 45.0, 0.875, 5.6)
                };
                Canvas.SetLeft(ray, 7.0 - 0.875);
                Canvas.SetTop(ray, 7.0 - 5.6);
                _starburstCanvas.Children.Add(ray);
            }

            _inlineIconText = new TextBlock
            {
                Text = "",
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = B("#30D158"),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            _titleText = new TextBlock
            {
                Text = "Claude",
                FontSize = 13,
                LineHeight = 16,
                FontWeight = FontWeights.Bold,
                Foreground = B("#F5F5F5"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 270,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(_starburstCanvas);
            titleRow.Children.Add(_inlineIconText);
            titleRow.Children.Add(_titleText);

            _shimmerBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.5),
                EndPoint = new Point(1, 0.5)
            };
            _shimmerBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#9E9E9E"), 0.0));
            _shimmerBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#F5F5F5"), 0.14));
            _shimmerBrush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#9E9E9E"), 0.28));

            _subtitleText = new TextBlock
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
            textStack.Children.Add(_subtitleText);
            _statusBlock.Children.Add(textStack);

            // Hover-reveal 32x32 circular glass controls
            _hoverActions = new StackPanel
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
                if (_composerOpen) _onCollapseComposer();
                else _onRequestComposer();
            });
            btnReply.Margin = new Thickness(0, 0, 8, 0);
            var btnOpen = MakeCircleAction("↗", "Open Claude", () => _onOpenClaude());
            _hoverActions.Children.Add(btnReply);
            _hoverActions.Children.Add(btnOpen);
            _statusBlock.Children.Add(_hoverActions);

            stack.Children.Add(_statusBlock);

            // Inline Follow-up / Ask Claude pill composer
            _followUpPill = new Border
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
            _placeholderText = new TextBlock
            {
                Text = "Follow up",
                FontSize = 13,
                Foreground = B("#8E8B82"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false,
                Margin = new Thickness(1, 0, 2, 0)
            };
            _inputBox = new TextBox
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
            _inputBox.TextChanged += (s, e) => RefreshPlaceholderVisual();
            _inputBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Tab && string.IsNullOrEmpty(_inputBox.Text) && !string.IsNullOrEmpty(_suggestion))
                {
                    e.Handled = true;
                    AcceptSuggestion();
                }
                else if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    SubmitInput();
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    _onCollapseComposer();
                }
            };
            boxWrap.Children.Add(_placeholderText);
            boxWrap.Children.Add(_inputBox);
            Grid.SetColumn(boxWrap, 0);
            inGrid.Children.Add(boxWrap);

            _tabBadge = new Border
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
            _tabBadge.Child = new TextBlock
            {
                Text = "Tab",
                FontSize = 10,
                FontWeight = FontWeights.Medium,
                Foreground = B("#B0ADA4"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _tabBadge.MouseLeftButtonDown += (s, e) => { e.Handled = true; AcceptSuggestion(); };
            _tabBadge.MouseEnter += (s, e) => _tabBadge.Background = B("#2EFFFFFF");
            _tabBadge.MouseLeave += (s, e) => _tabBadge.Background = B("#1CFFFFFF");
            Grid.SetColumn(_tabBadge, 1);
            inGrid.Children.Add(_tabBadge);

            _sendCircle = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = B("#20FFFFFF"),
                Cursor = Cursors.Hand,
                Margin = new Thickness(6, 0, 0, 0)
            };
            _sendCircle.Child = new TextBlock
            {
                Text = "↑",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("#F5F4EE"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -1, 0, 0)
            };
            _sendCircle.MouseLeftButtonDown += (s, e) => { e.Handled = true; SubmitInput(); };
            Grid.SetColumn(_sendCircle, 2);
            inGrid.Children.Add(_sendCircle);

            _followUpPill.Child = inGrid;
            stack.Children.Add(_followUpPill);

            innerHost.Children.Add(stack);
            _rimBorder.Child = innerHost;
            Content = _rimBorder;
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

        private void AcceptSuggestion()
        {
            if (string.IsNullOrEmpty(_suggestion)) return;
            _inputBox.Text = _suggestion;
            _inputBox.CaretIndex = _inputBox.Text.Length;
            _inputBox.Focus();
            RefreshPlaceholderVisual();
        }

        private void RefreshPlaceholderVisual()
        {
            bool empty = string.IsNullOrEmpty(_inputBox.Text);
            bool hasSug = !string.IsNullOrEmpty(_suggestion);
            _placeholderText.Text = hasSug ? _suggestion : (_showStatusMode ? "Follow up" : "Ask Claude…");
            _placeholderText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            _tabBadge.Visibility = (empty && hasSug) ? Visibility.Visible : Visibility.Collapsed;
            _sendCircle.Background = empty ? B("#20FFFFFF") : B("#D87656");
        }

        private void SubmitInput()
        {
            string t = (_inputBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(t)) return;
            _inputBox.Text = "";
            _suggestion = "";
            RefreshPlaceholderVisual();
            _onSend(t);
        }

        public void StepShimmer(bool working)
        {
            if (!working) return;
            _starAngle = (_starAngle + 14.0) % 360.0;
            _starburstRotate.Angle = _starAngle;

            // 5-second cadence shimmer: smooth sweep during first 40%, calm rest for 60%
            _shimmerPhase = (_shimmerPhase + 0.026) % 1.0;
            if (_shimmerPhase <= 0.40)
            {
                double t = _shimmerPhase / 0.40;
                double p = -0.20 + t * 1.40;
                _shimmerBrush.GradientStops[0].Offset = Math.Max(0.0, Math.Min(1.0, p - 0.16));
                _shimmerBrush.GradientStops[1].Offset = Math.Max(0.0, Math.Min(1.0, p));
                _shimmerBrush.GradientStops[2].Offset = Math.Max(0.0, Math.Min(1.0, p + 0.16));
            }
            else
            {
                _shimmerBrush.GradientStops[0].Offset = 1.0;
                _shimmerBrush.GradientStops[1].Offset = 1.0;
                _shimmerBrush.GradientStops[2].Offset = 1.0;
            }
        }

        public void UpdateContent(
            bool showStatus,
            bool composerOpen,
            string title,
            string inlineIcon,
            string iconColor,
            string subtitle,
            bool useShimmer,
            string suggestion,
            double anchorRightX,
            double anchorBottomY,
            DateTime openedAt)
        {
            bool wasComposer = _composerOpen;
            _composerOpen = composerOpen;
            _showStatusMode = showStatus;
            _suggestion = (suggestion ?? "").Trim();
            _composerOpenedAt = openedAt;
            _anchorRightX = anchorRightX;
            _anchorBottomY = anchorBottomY;

            _statusBlock.Visibility = showStatus ? Visibility.Visible : Visibility.Collapsed;
            _titleText.Text = title;
            if (!string.IsNullOrEmpty(inlineIcon))
            {
                _starburstCanvas.Visibility = Visibility.Collapsed;
                _inlineIconText.Text = inlineIcon;
                _inlineIconText.Foreground = B(iconColor);
                _inlineIconText.Visibility = Visibility.Visible;
            }
            else if (showStatus)
            {
                _inlineIconText.Visibility = Visibility.Collapsed;
                _starburstCanvas.Visibility = Visibility.Visible;
            }
            else
            {
                _inlineIconText.Visibility = Visibility.Collapsed;
                _starburstCanvas.Visibility = Visibility.Collapsed;
            }

            _subtitleText.Text = subtitle;
            _subtitleText.Foreground = useShimmer ? (Brush)_shimmerBrush : B("#B5B1A8");
            _followUpPill.Visibility = composerOpen ? Visibility.Visible : Visibility.Collapsed;

            if (composerOpen && !showStatus)
            {
                Width = 316; // 280px single-row quick-chat pill + 18px shadow margin each side
                _rimBorder.CornerRadius = new CornerRadius(20);
                _sheenOverlay.CornerRadius = new CornerRadius(19);
                _followUpPill.Background = Brushes.Transparent;
                _followUpPill.Margin = new Thickness(0);
                _followUpPill.Padding = new Thickness(14, 6, 6, 6);
            }
            else if (composerOpen)
            {
                Width = 366;
                _rimBorder.CornerRadius = new CornerRadius(28);
                _sheenOverlay.CornerRadius = new CornerRadius(27);
                _followUpPill.Background = B("#2C2C2E");
                _followUpPill.Margin = new Thickness(14, 0, 14, 14);
                _followUpPill.Padding = new Thickness(12, 6, 6, 6);
            }
            else
            {
                Width = 366;
                _rimBorder.CornerRadius = new CornerRadius(28);
                _sheenOverlay.CornerRadius = new CornerRadius(27);
            }
            RefreshPlaceholderVisual();

            if (!IsVisible) Show();
            Reposition();

            if (composerOpen && !wasComposer)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { Activate(); _inputBox.Focus(); } catch { }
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
        }

        public void HideBubble()
        {
            _composerOpen = false;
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
