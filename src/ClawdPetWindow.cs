using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ClawdPet
{
    /// <summary>
    /// Ultra-lightweight native WPF desktop Clawd pet (1:1 12x8 flat #D87656 pixel art).
    /// Stays visible even when Claude is minimized, supports 60fps spring-physics drag &amp; drop bounce,
    /// zero hover clutter, and direct quick-reply into Claude Desktop.
    /// </summary>
    internal sealed class ClawdPetWindow : Window
    {
        private readonly PetConfig _config;
        private readonly SessionMonitor _monitor;
        private readonly Action _onUserDismiss;
        private bool _forceClosing = false;
        private readonly ClawdBubbleWindow _bubbleWin;

        private double _anchorRight = double.NaN;
        private double _anchorBottom = double.NaN;
        private bool _isDragging = false;
        private bool _didDragMove = false;
        private Point _dragStartScreen;
        private Point _dragLastScreen;
        private double _dragOrigAnchorRight;
        private double _dragOrigAnchorBottom;
        private bool _bubbleOpen = false;
        private DateTime _bubbleOpenedAt = DateTime.MinValue;

        // 60fps drag spring physics (pendulum tilt + lift stretch + drop bounce)
        private double _dragVelX = 0.0;
        private double _tiltAngle = 0.0;
        private double _tiltVel = 0.0;
        private double _scaleX = 1.0;
        private double _scaleY = 1.0;
        private double _scaleVelX = 0.0;
        private double _scaleVelY = 0.0;

        // Live state
        private string _state = "idle";
        private string _title = "";
        private string _tool = "";
        private string _snippet = "";
        private string _suggestion = "";
        private string _uiaTitle = "";
        private string _uiaSuggestion = "";
        private DateTime _lastUiaReadAt = DateTime.MinValue;
        private double _elapsedS = 0.0;
        private double _idleS = 0.0;
        private long _lastSeq = 0;
        private int _doneCelebrateTicks = 0;
        private bool _pollBusy = false;
        private string _localNotice = null;
        private DateTime _localNoticeUntil = DateTime.MinValue;

        // Timers
        private int _animTick = 0;
        private readonly DispatcherTimer _animTimer;
        private readonly DispatcherTimer _physTimer;
        private readonly DispatcherTimer _pollTimer;

        // Sprite elements
        private Canvas _spriteCanvas;
        private TranslateTransform _bodyShift;
        private RotateTransform _bodyRotate;
        private ScaleTransform _bodyScale;
        private Rectangle _eyeLeft, _eyeRight;
        private Rectangle _leg0, _leg1, _leg2, _leg3;
        private TextBlock _zzzText;

        public ClawdPetWindow(PetConfig config, SessionMonitor monitor, Action onUserDismiss)
        {
            _config = config;
            _monitor = monitor;
            _onUserDismiss = onUserDismiss;

            Title = "Clawd Pet";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            FontFamily = new FontFamily("Noto Serif CJK SC, Georgia, Segoe UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            BuildUi();
            LoadAnchorPosition();

            _bubbleWin = new ClawdBubbleWindow(
                onSend: SendQuickReplyText,
                onOpenClaude: FocusClaudeWindow,
                onRequestComposer: () => ToggleBubble(true),
                onCollapseComposer: () => ToggleBubble(false));

            SizeChanged += (s, e) => RepositionFromAnchor();

            _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(130) };
            _animTimer.Tick += (s, e) => StepAnimation();

            _physTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _physTimer.Tick += (s, e) => StepPhysics();

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
            _pollTimer.Tick += (s, e) => PollStatusAsync();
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
                DismissByUser();
                return;
            }
            base.OnClosing(e);
        }

        public void ShowPet()
        {
            if (!IsVisible)
            {
                Show();
                RepositionFromAnchor();
            }
            if (!_animTimer.IsEnabled) _animTimer.Start();
            if (!_pollTimer.IsEnabled) _pollTimer.Start();
            PollStatusAsync();
        }

        public void HidePet()
        {
            _bubbleOpen = false;
            if (_bubbleWin != null) _bubbleWin.HideBubble();
            if (_animTimer.IsEnabled) _animTimer.Stop();
            if (_physTimer.IsEnabled) _physTimer.Stop();
            if (_pollTimer.IsEnabled) _pollTimer.Stop();
            if (IsVisible) Hide();
        }

        public void ForceClose()
        {
            _forceClosing = true;
            try { _animTimer.Stop(); } catch { }
            try { _physTimer.Stop(); } catch { }
            try { _pollTimer.Stop(); } catch { }
            try { if (_bubbleWin != null) _bubbleWin.ForceClose(); } catch { }
            try { Close(); } catch { }
        }

        public void ResetPosition()
        {
            var wa = SystemParameters.WorkArea;
            _anchorRight = wa.Right - 20;
            _anchorBottom = wa.Bottom - 14;
            SaveAnchorPosition();
            RepositionFromAnchor();
        }

        private void DismissByUser()
        {
            HidePet();
            if (_onUserDismiss != null) _onUserDismiss();
        }

        private void LoadAnchorPosition()
        {
            var wa = SystemParameters.WorkArea;
            _anchorRight = wa.Right - 20;
            _anchorBottom = wa.Bottom - 14;
            if (!double.IsNaN(_config.AnchorRight) && !double.IsNaN(_config.AnchorBottom))
            {
                if (_config.AnchorRight > wa.Left + 80 && _config.AnchorRight <= wa.Right + 20 &&
                    _config.AnchorBottom > wa.Top + 80 && _config.AnchorBottom <= wa.Bottom + 20)
                {
                    _anchorRight = _config.AnchorRight;
                    _anchorBottom = _config.AnchorBottom;
                }
            }
        }

        private void SaveAnchorPosition()
        {
            _config.AnchorRight = _anchorRight;
            _config.AnchorBottom = _anchorBottom;
            _config.Save();
        }

        private void RepositionFromAnchor()
        {
            if (double.IsNaN(_anchorRight) || double.IsNaN(_anchorBottom)) return;
            double w = ActualWidth > 10 ? ActualWidth : 96;
            double h = ActualHeight > 10 ? ActualHeight : 68;
            var wa = SystemParameters.WorkArea;
            double left = _anchorRight - w;
            double top = _anchorBottom - h;
            if (left < wa.Left + 4) left = wa.Left + 4;
            if (top < wa.Top + 4) top = wa.Top + 4;
            if (left + w > wa.Right - 4) left = Math.Max(wa.Left + 4, wa.Right - w - 4);
            if (top + h > wa.Bottom - 4) top = Math.Max(wa.Top + 4, wa.Bottom - h - 4);
            Left = Math.Round(left);
            Top = Math.Round(top);
            if (_bubbleWin != null && _bubbleWin.IsVisible)
                _bubbleWin.PositionAbove(Left + w - 8, Top + 6);
        }

        private void BuildUi()
        {
            var petDock = new Grid
            {
                Width = 96,
                Height = 68,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };

            var ctx = new ContextMenu();
            var miFocus = new MenuItem { Header = "Open Claude" };
            miFocus.Click += (s, e) => FocusClaudeWindow();
            var miReset = new MenuItem { Header = "Reset position" };
            miReset.Click += (s, e) => ResetPosition();
            var miClose = new MenuItem { Header = "Hide Clawd" };
            miClose.Click += (s, e) => DismissByUser();
            ctx.Items.Add(miFocus);
            ctx.Items.Add(miReset);
            ctx.Items.Add(new Separator());
            ctx.Items.Add(miClose);
            petDock.ContextMenu = ctx;

            BuildPixelClawdSprite();
            petDock.Children.Add(_spriteCanvas);

            petDock.MouseLeftButtonDown += (s, e) =>
            {
                _isDragging = true;
                _didDragMove = false;
                _dragStartScreen = PointToScreen(e.GetPosition(this));
                _dragLastScreen = _dragStartScreen;
                _dragOrigAnchorRight = _anchorRight;
                _dragOrigAnchorBottom = _anchorBottom;
                _dragVelX = 0;
                petDock.CaptureMouse();
                e.Handled = true;
            };
            petDock.MouseMove += (s, e) =>
            {
                if (!_isDragging) return;
                var cur = PointToScreen(e.GetPosition(this));
                double dpiX = 1.0, dpiY = 1.0;
                var src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null)
                {
                    dpiX = src.CompositionTarget.TransformToDevice.M11;
                    dpiY = src.CompositionTarget.TransformToDevice.M22;
                }
                double dx = (cur.X - _dragStartScreen.X) / Math.Max(0.5, dpiX);
                double dy = (cur.Y - _dragStartScreen.Y) / Math.Max(0.5, dpiY);
                double stepDx = (cur.X - _dragLastScreen.X) / Math.Max(0.5, dpiX);
                _dragLastScreen = cur;

                if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4)
                {
                    if (!_didDragMove)
                    {
                        _didDragMove = true;
                        if (!_physTimer.IsEnabled) _physTimer.Start();
                    }
                    _dragVelX = _dragVelX * 0.55 + stepDx * 0.45;
                    _anchorRight = _dragOrigAnchorRight + dx;
                    _anchorBottom = _dragOrigAnchorBottom + dy;
                    RepositionFromAnchor();
                }
            };
            petDock.MouseLeftButtonUp += (s, e) =>
            {
                if (!_isDragging) return;
                _isDragging = false;
                petDock.ReleaseMouseCapture();
                if (_didDragMove)
                {
                    _scaleVelX += 0.20;
                    _scaleVelY -= 0.22;
                    _dragVelX = 0;
                    if (!_physTimer.IsEnabled) _physTimer.Start();
                    SaveAnchorPosition();
                }
                else
                {
                    ToggleBubble(!_bubbleOpen);
                }
                e.Handled = true;
            };

            Content = petDock;
        }

        private void BuildPixelClawdSprite()
        {
            // 1:1 12x8 pixel grid @ 5px = 60x40 (pure flat #D87656 + #000000 square eyes)
            const double px = 5.0;
            const double ox = 18.0;
            const double oy = 14.0;

            _spriteCanvas = new Canvas
            {
                Width = 96,
                Height = 68,
                SnapsToDevicePixels = true,
                Background = Brushes.Transparent
            };

            var bodyGroup = new Canvas
            {
                Width = 96,
                Height = 68,
                SnapsToDevicePixels = true
            };

            double pivotX = ox + 6 * px;
            double pivotY = oy + 1.5 * px;
            _bodyScale = new ScaleTransform(1.0, 1.0, pivotX, oy + 8 * px);
            _bodyRotate = new RotateTransform(0.0, pivotX, pivotY);
            _bodyShift = new TranslateTransform(0, 0);
            var tg = new TransformGroup();
            tg.Children.Add(_bodyScale);
            tg.Children.Add(_bodyRotate);
            tg.Children.Add(_bodyShift);
            bodyGroup.RenderTransform = tg;

            var coral = PetBrush("#D87656");
            var eyeBrush = PetBrush("#000000");

            AddPixRect(bodyGroup, ox + 2 * px, oy + 0 * px, 8 * px, 6 * px, coral);
            AddPixRect(bodyGroup, ox + 0 * px, oy + 2 * px, 2 * px, 2 * px, coral);
            AddPixRect(bodyGroup, ox + 10 * px, oy + 2 * px, 2 * px, 2 * px, coral);
            _eyeLeft = AddPixRect(bodyGroup, ox + 3 * px, oy + 1 * px, 1 * px, 1 * px, eyeBrush);
            _eyeRight = AddPixRect(bodyGroup, ox + 8 * px, oy + 1 * px, 1 * px, 1 * px, eyeBrush);
            _leg0 = AddPixRect(bodyGroup, ox + 2 * px, oy + 6 * px, 1 * px, 2 * px, coral);
            _leg1 = AddPixRect(bodyGroup, ox + 4 * px, oy + 6 * px, 1 * px, 2 * px, coral);
            _leg2 = AddPixRect(bodyGroup, ox + 7 * px, oy + 6 * px, 1 * px, 2 * px, coral);
            _leg3 = AddPixRect(bodyGroup, ox + 9 * px, oy + 6 * px, 1 * px, 2 * px, coral);

            _zzzText = new TextBlock
            {
                Text = "zZz",
                FontSize = 9,
                Foreground = PetBrush("#8A877E"),
                Visibility = Visibility.Collapsed
            };
            Canvas.SetLeft(_zzzText, ox + 10 * px);
            Canvas.SetTop(_zzzText, oy - 9);
            bodyGroup.Children.Add(_zzzText);

            _spriteCanvas.Children.Add(bodyGroup);
        }

        private static Rectangle AddPixRect(Canvas c, double x, double y, double w, double h, Brush fill)
        {
            var r = new Rectangle { Width = w, Height = h, Fill = fill, SnapsToDevicePixels = true };
            Canvas.SetLeft(r, x);
            Canvas.SetTop(r, y);
            c.Children.Add(r);
            return r;
        }

        private void ToggleBubble(bool open)
        {
            _bubbleOpen = open;
            if (open) _bubbleOpenedAt = DateTime.Now;
            UpdateStatusUi();
        }

        private void StepPhysics()
        {
            double targetAngle = 0.0;
            double targetSx = 1.0;
            double targetSy = 1.0;

            if (_isDragging && _didDragMove)
            {
                targetAngle = Math.Max(-22.0, Math.Min(22.0, -_dragVelX * 1.65));
                _dragVelX *= 0.84;
                targetSx = 0.94;
                targetSy = 1.07;
            }

            const double kAng = 0.20, dAng = 0.72;
            _tiltVel = (_tiltVel + (targetAngle - _tiltAngle) * kAng) * dAng;
            _tiltAngle += _tiltVel;

            const double kSc = 0.24, dSc = 0.68;
            _scaleVelX = (_scaleVelX + (targetSx - _scaleX) * kSc) * dSc;
            _scaleVelY = (_scaleVelY + (targetSy - _scaleY) * kSc) * dSc;
            _scaleX += _scaleVelX;
            _scaleY += _scaleVelY;

            _bodyRotate.Angle = _tiltAngle;
            _bodyScale.ScaleX = _scaleX;
            _bodyScale.ScaleY = _scaleY;

            if (!_isDragging &&
                Math.Abs(_tiltAngle) < 0.08 && Math.Abs(_tiltVel) < 0.08 &&
                Math.Abs(_scaleX - 1.0) < 0.003 && Math.Abs(_scaleY - 1.0) < 0.003 &&
                Math.Abs(_scaleVelX) < 0.003 && Math.Abs(_scaleVelY) < 0.003)
            {
                _bodyRotate.Angle = 0;
                _bodyScale.ScaleX = 1.0;
                _bodyScale.ScaleY = 1.0;
                _physTimer.Stop();
            }
        }

        private void StepAnimation()
        {
            _animTick++;
            const double px = 5.0;
            const double ox = 18.0;
            const double oy = 14.0;

            bool working = (_state == "thinking" || _state == "tool" || _state == "writing");
            bool sleepy = (!working && _state != "error" && _idleS > 180.0 && !_bubbleOpen && !_isDragging);

            _zzzText.Visibility = Visibility.Collapsed;
            _eyeLeft.Height = 1 * px;
            _eyeRight.Height = 1 * px;
            Canvas.SetTop(_eyeLeft, oy + 1 * px);
            Canvas.SetTop(_eyeRight, oy + 1 * px);
            Canvas.SetLeft(_eyeLeft, ox + 3 * px);
            Canvas.SetLeft(_eyeRight, ox + 8 * px);
            Canvas.SetTop(_leg0, oy + 6 * px);
            Canvas.SetTop(_leg1, oy + 6 * px);
            Canvas.SetTop(_leg2, oy + 6 * px);
            Canvas.SetTop(_leg3, oy + 6 * px);

            if (_bubbleWin != null && _bubbleWin.IsVisible)
                _bubbleWin.StepShimmer(working);

            if (_isDragging && _didDragMove)
            {
                _bodyShift.Y = -2.0;
                bool kick = (_animTick % 2 == 0);
                Canvas.SetTop(_leg0, oy + (kick ? 5.3 : 6.3) * px);
                Canvas.SetTop(_leg1, oy + (kick ? 6.3 : 5.3) * px);
                Canvas.SetTop(_leg2, oy + (kick ? 5.3 : 6.3) * px);
                Canvas.SetTop(_leg3, oy + (kick ? 6.3 : 5.3) * px);
                return;
            }

            if (_doneCelebrateTicks > 0)
            {
                _doneCelebrateTicks--;
                int phase = _doneCelebrateTicks % 4;
                _bodyShift.Y = (phase == 1 || phase == 2) ? -5.0 : 0.0;
                return;
            }

            if (working)
            {
                int step = _animTick % 4;
                _bodyShift.Y = (step == 1 || step == 3) ? -2.0 : 0.0;
                bool alt = (_animTick % 2 == 0);
                Canvas.SetTop(_leg0, oy + (alt ? 5.5 : 6.0) * px);
                Canvas.SetTop(_leg2, oy + (alt ? 5.5 : 6.0) * px);
                Canvas.SetTop(_leg1, oy + (alt ? 6.0 : 5.5) * px);
                Canvas.SetTop(_leg3, oy + (alt ? 6.0 : 5.5) * px);

                int glance = ((_animTick / 6) % 3) - 1;
                double ex = glance * 1.2;
                Canvas.SetLeft(_eyeLeft, ox + 3 * px + ex);
                Canvas.SetLeft(_eyeRight, ox + 8 * px + ex);
            }
            else if (sleepy)
            {
                _bodyShift.Y = 1.0 + Math.Sin(_animTick * 0.22) * 0.9;
                _eyeLeft.Height = 0.4 * px;
                _eyeRight.Height = 0.4 * px;
                Canvas.SetTop(_eyeLeft, oy + 1.4 * px);
                Canvas.SetTop(_eyeRight, oy + 1.4 * px);
                _zzzText.Visibility = Visibility.Visible;
                Canvas.SetTop(_zzzText, oy - 9 - ((_animTick % 10) * 0.5));
            }
            else
            {
                _bodyShift.Y = Math.Sin(_animTick * 0.28) * 0.9;
                if (_animTick % 28 == 0)
                {
                    _eyeLeft.Height = 0.35 * px;
                    _eyeRight.Height = 0.35 * px;
                    Canvas.SetTop(_eyeLeft, oy + 1.4 * px);
                    Canvas.SetTop(_eyeRight, oy + 1.4 * px);
                }
            }
        }

        private void PollStatusAsync()
        {
            if (_pollBusy || !IsVisible) return;
            _pollBusy = true;
            Task.Run(() =>
            {
                SessionSnapshot snap = null;
                try { snap = _monitor.Poll(); }
                catch { }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _pollBusy = false;
                    if (snap == null) return;

                    bool newTurn = (snap.RequestSeq > _lastSeq && snap.RequestSeq > 0);
                    bool justFinished =
                        snap.State == "done" &&
                        _state != "done" &&
                        snap.RequestSeq > 0 &&
                        snap.RequestSeq >= _lastSeq &&
                        (_state == "thinking" || _state == "tool" || _state == "writing");

                    _state = snap.State;
                    if (!string.IsNullOrEmpty(snap.Title)) _title = snap.Title;
                    _tool = snap.Tool ?? "";
                    if (newTurn)
                    {
                        _snippet = snap.Snippet ?? "";
                        _suggestion = snap.Suggestion ?? "";
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(snap.Snippet)) _snippet = snap.Snippet;
                        if (snap.Suggestion != null) _suggestion = snap.Suggestion;
                    }
                    _elapsedS = snap.ElapsedSeconds;
                    _idleS = snap.IdleSeconds;
                    if (snap.RequestSeq > _lastSeq) _lastSeq = snap.RequestSeq;

                    if (justFinished)
                    {
                        _doneCelebrateTicks = 10;
                        _localNotice = null;
                    }
                    if (_state == "thinking" || _state == "tool" || _state == "writing")
                        _localNotice = null;

                    UpdateStatusUi();
                }));

                // Lightweight read-only UIA sync (every 2.5s) to align title & live prompt suggestion with active Claude tab
                if ((DateTime.Now - _lastUiaReadAt).TotalSeconds >= 2.5)
                {
                    _lastUiaReadAt = DateTime.Now;
                    string uTitle, uSug;
                    if (TryReadClaudeUiaHeader(out uTitle, out uSug))
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            bool changed = false;
                            if (!string.IsNullOrEmpty(uTitle) && uTitle != _uiaTitle) { _uiaTitle = uTitle; changed = true; }
                            if (uSug != null && uSug != _uiaSuggestion) { _uiaSuggestion = uSug; changed = true; }
                            if (changed) UpdateStatusUi();
                        }));
                    }
                }
            });
        }

        private void UpdateStatusUi()
        {
            if (_bubbleWin == null) return;

            bool working = (_state == "thinking" || _state == "tool" || _state == "writing");
            bool hasNotice = !string.IsNullOrEmpty(_localNotice) && DateTime.Now < _localNoticeUntil;
            bool freshDone = (_state == "done" && _idleS < 40.0);
            bool isErr = (_state == "error");
            bool hasSnippet = !string.IsNullOrEmpty(_snippet);

            bool showActivity = working || hasNotice || freshDone || isErr;
            bool showStatusSection = showActivity || (_bubbleOpen && hasSnippet);
            bool showCard = showStatusSection || _bubbleOpen;

            if (!showCard)
            {
                _bubbleWin.HideBubble();
                return;
            }

            string rawTitle = !string.IsNullOrEmpty(_uiaTitle) ? _uiaTitle : (!string.IsNullOrEmpty(_title) ? _title : "Claude");
            string title = rawTitle.Trim();
            if (title.Length > 48) title = title.Substring(0, 48) + "…";

            string inlineIcon = "";
            string iconColor = "#30D158";
            string subtitle = "";
            bool useShimmer = false;

            if (hasNotice)
            {
                inlineIcon = "✓";
                iconColor = "#30D158";
                subtitle = _localNotice;
            }
            else if (_state == "thinking")
            {
                subtitle = (_elapsedS >= 1.0) ? string.Format("Thinking · {0:0}s", _elapsedS) : "Thinking";
                useShimmer = true;
            }
            else if (_state == "tool")
            {
                string tn = string.IsNullOrEmpty(_tool) ? "tool" : _tool;
                if (tn.Length > 24) tn = tn.Substring(0, 24) + "…";
                subtitle = "Running " + tn;
                useShimmer = true;
            }
            else if (_state == "writing")
            {
                if (hasSnippet)
                {
                    subtitle = ExtractLatestReplyLine(_snippet, 92);
                }
                else
                {
                    subtitle = (_elapsedS >= 1.0) ? string.Format("Writing · {0:0}s", _elapsedS) : "Writing";
                    useShimmer = true;
                }
            }
            else if (_state == "done")
            {
                inlineIcon = "✓";
                iconColor = "#30D158";
                if (hasSnippet)
                {
                    subtitle = ExtractLatestReplyLine(_snippet, 96);
                }
                else
                {
                    subtitle = (_elapsedS >= 0.5) ? string.Format("Ready · {0:0.1}s", _elapsedS) : "Ready";
                }
            }
            else if (isErr)
            {
                inlineIcon = "!";
                iconColor = "#FF453A";
                subtitle = "Blocked";
            }

            double w = ActualWidth > 10 ? ActualWidth : 96;
            string liveSug = working ? "" : (!string.IsNullOrEmpty(_uiaSuggestion) ? _uiaSuggestion : _suggestion);
            _bubbleWin.UpdateContent(
                showStatusSection,
                _bubbleOpen,
                title,
                inlineIcon,
                iconColor,
                subtitle,
                useShimmer,
                liveSug,
                Left + w - 8,
                Top + 6,
                _bubbleOpenedAt);
        }

        private static string ExtractLatestReplyLine(string raw, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string[] lines = raw.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            string picked = "";
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string ln = lines[i].Trim();
                if (string.IsNullOrEmpty(ln)) continue;
                if (ln.StartsWith("```") || ln == "---" || ln == "***") continue;
                ln = Regex.Replace(ln, @"^#+\s*", "");
                ln = ln.Replace("**", "").Replace("`", "").Trim();
                if (!string.IsNullOrEmpty(ln))
                {
                    picked = ln;
                    break;
                }
            }
            if (string.IsNullOrEmpty(picked))
                picked = raw.Trim().Replace("\r", " ").Replace("\n", " ");
            if (picked.Length > maxLen)
                picked = "…" + picked.Substring(picked.Length - maxLen);
            return picked;
        }

        private static bool IsGenericClaudePlaceholder(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return true;
            string low = s.Trim().ToLowerInvariant();
            return low.Contains("ctrl+enter")
                || low.StartsWith("reply")
                || low.StartsWith("ask claude")
                || low.StartsWith("message claude")
                || low.StartsWith("how can i help")
                || low.StartsWith("follow up")
                || low == "prompt";
        }

        private static AutomationElement FindClaudePromptEdit(IntPtr hwnd)
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return null;
            var cond = new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.NameProperty, "Prompt"));
            return root.FindFirst(TreeScope.Descendants, cond);
        }

        private static bool TryReadClaudeUiaHeader(out string title, out string suggestion)
        {
            title = "";
            suggestion = null;
            try
            {
                IntPtr hwnd = FindClaudeMainWindow();
                if (hwnd == IntPtr.Zero || NativeMethods.IsIconic(hwnd)) return false;
                var root = AutomationElement.FromHandle(hwnd);
                if (root == null) return false;

                var edit = FindClaudePromptEdit(hwnd);
                if (edit != null)
                {
                    string ht = (edit.Current.HelpText ?? "").Trim();
                    suggestion = IsGenericClaudePlaceholder(ht) ? "" : ht;
                }

                var btnCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
                var btns = root.FindAll(TreeScope.Descendants, btnCond);
                const string suffix = ", rename session";
                for (int i = 0; i < btns.Count; i++)
                {
                    string nm = btns[i].Current.Name ?? "";
                    if (nm.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && nm.Length > suffix.Length)
                    {
                        title = nm.Substring(0, nm.Length - suffix.Length).Trim();
                        break;
                    }
                }
                return !string.IsNullOrEmpty(title) || suggestion != null;
            }
            catch { return false; }
        }

        private static AutomationElement FindClaudeSendButton(AutomationElement root, AutomationElement edit)
        {
            if (root != null)
            {
                var exactSend = new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.NameProperty, "Send"));
                var b = root.FindFirst(TreeScope.Descendants, exactSend);
                if (b != null && b.Current.IsEnabled) return b;
            }
            if (edit != null)
            {
                var walker = TreeWalker.ControlViewWalker;
                AutomationElement container = edit;
                for (int k = 0; k < 4; k++)
                {
                    var p = walker.GetParent(container);
                    if (p != null) container = p;
                }
                var btns = container.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                for (int i = 0; i < btns.Count; i++)
                {
                    var b = btns[i];
                    if (!b.Current.IsEnabled) continue;
                    string nm = (b.Current.Name ?? "").Trim();
                    string low = nm.ToLowerInvariant();
                    if (low == "send" || low.StartsWith("send ") || low.Contains("send message")
                        || low == "submit" || low.StartsWith("submit ")
                        || low == "queue" || low.StartsWith("queue ")
                        || nm.Contains("发送"))
                    {
                        return b;
                    }
                }
            }
            return null;
        }

        private static string TrySendViaUiaSilent(IntPtr hwnd, string msg)
        {
            try
            {
                var root = AutomationElement.FromHandle(hwnd);
                if (root == null) return "Claude unavailable";

                var edit = FindClaudePromptEdit(hwnd);
                if (edit == null)
                    return NativeMethods.IsIconic(hwnd) ? "Unminimize Claude once" : "Prompt box not found";

                object vpObj;
                if (!edit.TryGetCurrentPattern(ValuePattern.Pattern, out vpObj)) return "Input not writable";
                var vp = (ValuePattern)vpObj;
                if (vp.Current.IsReadOnly) return "Input read-only";

                vp.SetValue(msg);

                for (int attempt = 0; attempt < 6; attempt++)
                {
                    Thread.Sleep(80);
                    var sendBtn = FindClaudeSendButton(root, edit);
                    if (sendBtn != null)
                    {
                        object invObj;
                        if (sendBtn.TryGetCurrentPattern(InvokePattern.Pattern, out invObj))
                        {
                            ((InvokePattern)invObj).Invoke();
                            return "Sent";
                        }
                    }
                }
                return "Ready in Claude";
            }
            catch { return "Send failed"; }
        }

        public static IntPtr FindClaudeMainWindow()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("claude"))
                {
                    try
                    {
                        if (p.MainWindowHandle != IntPtr.Zero)
                            return p.MainWindowHandle;
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch { }
            return IntPtr.Zero;
        }

        public static void FocusClaudeWindow()
        {
            IntPtr hwnd = FindClaudeMainWindow();
            if (hwnd == IntPtr.Zero) return;
            try
            {
                if (NativeMethods.IsIconic(hwnd))
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
                NativeMethods.SetForegroundWindow(hwnd);
            }
            catch { }
        }

        private void SendQuickReplyText(string rawMsg)
        {
            string msg = (rawMsg ?? "").Trim();
            if (string.IsNullOrEmpty(msg)) return;

            IntPtr hwnd = FindClaudeMainWindow();
            if (hwnd == IntPtr.Zero)
            {
                _localNotice = "Claude not open";
                _localNoticeUntil = DateTime.Now.AddSeconds(3);
                UpdateStatusUi();
                return;
            }

            _suggestion = "";
            _uiaSuggestion = "";
            _localNotice = "Sending…";
            _localNoticeUntil = DateTime.Now.AddSeconds(3);
            ToggleBubble(false);

            Task.Run(() =>
            {
                string notice = TrySendViaUiaSilent(hwnd, msg);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _localNotice = notice;
                    _localNoticeUntil = DateTime.Now.AddSeconds(2.5);
                    UpdateStatusUi();
                }));
            });
        }

        private static SolidColorBrush PetBrush(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();
            return b;
        }
    }
}
