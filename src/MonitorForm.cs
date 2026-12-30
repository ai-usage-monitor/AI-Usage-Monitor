using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Diagnostics;
using DisplayLimits = UsageMonitor.DesktopBounds;

namespace UsageMonitor;

internal sealed partial class MonitorForm : Form
{
    private const int NameWidth = 58, ServiceWidth = NameWidth + QuotaWidth + 1, SingleWidth = ServiceWidth - 60;
    /// <summary>Room above a service, for its moving mark: the edge or the line above is not touched.</summary>
    internal const int TopRoom = 4;
    internal const int RowHeight = 42 + TopRoom;
    private const int ExpandedToolsWidth = 94;
    private const int MenuWidth = 52;
    private static readonly Color Background = Color.FromArgb(32, 38, 46);
    private static readonly Color LabelColor = Color.FromArgb(220, 228, 236);
    private static readonly Color TimeColor = Color.FromArgb(207, 217, 228);
    private static readonly Color Muted = Color.FromArgb(149, 161, 174);
    private readonly Icon applicationIcon = LoadApplicationIcon();
    private readonly UsageSource[] sources;
    private readonly MonitorSettings settings;
    private ConnectionForm? connections;
    private UpdateNotice? updateNotice;
    private readonly string? noticeDirectory;
    internal bool HasUnreadUpdate => updateNotice is { IsRead: false };
    internal int BlinkingNoticeButton => !HasUnreadUpdate ? -1 : toolsExpanded ? 7 : 8;
    private Color NoticeInk => Color.FromArgb((int)(80 + 175 * (.5 + .5 * Math.Sin(EffectTime * Math.PI / 1.4))), 255, 210, 135);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer orangeTimer = new() { Interval = 33 };
    private OrangeWalker orange = new(OrangeWalker.Characters[0]);
    private OutsideCharacterForm? outsideCharacter;
    private double? visitStarted;
    private double visitAnimationTime;
    private bool visitFromOutside;
    private readonly CharacterRoaming roaming = new();
    private bool roamingInitialized;
    private double roamingTime;
    private bool trackReverse;
    private bool DesktopCharacter => settings.CharacterDisplay is CharacterDisplay.FreeRoam or CharacterDisplay.FollowMouse;
    internal bool CharacterVisitActive => visitStarted is not null;
    private readonly ContextMenuStrip characterMenu = new() { ImageScalingSize = new Size(24, 24) };
    private readonly List<Image> characterIcons = new();
    private int selectedCharacter;
    private NotifyIcon? trayIcon;
    private ContextMenuStrip? trayMenu;
    private readonly Stopwatch orangeClock = new();
    private readonly long[] refreshStarts;
    private readonly bool[] refreshObserved;
    private bool interactiveMove;
    private readonly bool liveAnimation;
    private double orangeDistance, orangeTime;
    private readonly ServiceMarks.Clock[] markClocks;
    private readonly (int Frame, int Refresh)[] shownMarks; // what the last invalidation asked to draw
    private readonly Dictionary<ServiceKind, Bitmap> markSheets = new(); // opened when first drawn
    private readonly ImageAttributes fade = new();
    private readonly ColorMatrix fadeMatrix = new();
    private readonly PointF[] corners = new PointF[3];
    private double EffectTime => orangeTime;
    private readonly Font planFont = new("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font accountFont = new("맑은 고딕", 9f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly ToolTip tooltip = new() { AutoPopDelay = 20000, InitialDelay = 300, ReshowDelay = 100 };
    // 픽셀 글꼴과 단일 배율로 모든 요소를 함께 확대·축소합니다.
    private readonly Font labelFont = new("Segoe UI", 11.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font percentFont = new("Segoe UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font valueFont = new("맑은 고딕", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font timeFont = new("Segoe UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Font brandFont = new("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Dictionary<(string Name, int Color), (Bitmap Image, float Width)[]> brandGlyphs = new();
    private float brandRasterScale;
    private readonly StringFormat brandFormat = (StringFormat)StringFormat.GenericTypographic.Clone();
    private readonly Font buttonFont = new("맑은 고딕", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
    private bool vertical;
    private bool toolsExpanded;
    private Size displayedDesign;
    private int hoverPart = -1;
    private int EnabledCount => sources is null ? 2 : sources.Count(source => source.Enabled);
    private int ServiceAreaWidth => folded ? FoldedAreaWidth : sources is null ? ServiceWidth * 2 : EnabledCount == 0 ? 260 :
        vertical ? ServiceWidth : ActiveSources.Sum(PanelWidth);
    /// <summary>One limit alone: its line is broken in two, so the row is as full as with two limits, and narrower.</summary>
    private static bool Single(UsageSource source) => source.Enabled && !source.Connecting && !source.NeedsCli && QuotaRows(source.Data).Count == 1;
    private int PanelWidth(UsageSource source) => !vertical && Single(source) ? SingleWidth : ServiceWidth;
    private IEnumerable<(UsageSource Source, Rectangle Bounds)> Panels()
    {
        int x = 0, y = 0;
        if (folded)
        {
            foreach (var cell in FoldedCells()) yield return cell;
            yield break;
        }
        foreach (var s in ActiveSources)
        {
            int width = PanelWidth(s);
            yield return (s, new Rectangle(x, y + TopRoom, width, RowHeight - TopRoom));
            if (vertical) y += RowHeight; else x += width;
        }
    }
    private int ToolsWidth => MenuWidth + (toolsExpanded ? ExpandedToolsWidth : 0);
    internal bool ToolsExpanded => toolsExpanded;
    internal Size DesignSize => folded ? FoldedSize : new(ServiceAreaWidth + ToolsWidth, RowHeight * (vertical ? Math.Max(1, EnabledCount) : 1));
    private IEnumerable<UsageSource> ActiveSources
    {
        // The 3D office's order.
        get { return sources.Where(source => source.Enabled).OrderBy(source => source.Kind switch { ServiceKind.Claude => 0, ServiceKind.Codex => 1, ServiceKind.Gemini => 2, _ => 3 }); }
    }
    internal int OrangeFrame => orange.FrameAt(characterAnimationTime);
    internal int OrangeAngle => (int)orange.PoseAt(orangeDistance, DesignSize).Angle;
    internal float OrangeHeight => orange.Height(DesignSize);
    internal int SelectedCharacter => selectedCharacter;
    internal bool TrayVisible => trayIcon?.Visible == true;
    internal bool TrayUsesApplicationIcon => ReferenceEquals(trayIcon?.Icon, applicationIcon);
    internal static Rectangle[] WorkAreas => Screen.AllScreens.Select(screen => screen.WorkingArea).ToArray();
    internal static bool WithinDesktop(Rectangle rectangle) => DisplayLimits.Area(rectangle, WorkAreas).Contains(rectangle);

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rectangle Rectangle => Rectangle.FromLTRB(Left, Top, Right, Bottom);
        public NativeRect(Rectangle rectangle) { Left = rectangle.Left; Top = rectangle.Top; Right = rectangle.Right; Bottom = rectangle.Bottom; }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo { public NativePoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] internal static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    public MonitorForm(UsageSource codex, UsageSource claude, bool live = true, MonitorSettings? settings = null, UsageSource? antigravity = null,
        UpdateNotice? notice = null, string? noticeDirectory = null, IReadOnlyList<UsageSource>? additionalClaude = null, UsageSource? gemini = null)
    {
        // Additional Claude accounts sit right after the first one: Codex, Claude accounts, Antigravity, then Gemini.
        sources = new[] { codex, claude }.Concat(additionalClaude ?? Array.Empty<UsageSource>())
            .Concat(new[] { antigravity, gemini }.OfType<UsageSource>()).ToArray();
        refreshStarts = Enumerable.Repeat(-1L, sources.Length).ToArray();
        refreshObserved = new bool[sources.Length];
        markClocks = new ServiceMarks.Clock[sources.Length];
        shownMarks = Enumerable.Repeat((ServiceMarks.Rest, -1), sources.Length).ToArray();
        this.settings = settings ?? (live ? MonitorSettings.Load() : new MonitorSettings());
        if (!Enum.IsDefined(this.settings.CharacterDisplay)) this.settings.CharacterDisplay = CharacterDisplay.Inside;
        this.noticeDirectory = noticeDirectory;
        updateNotice = notice ?? (live ? UpdateNoticeStore.LoadForCurrentVersion(AppUpdater.CurrentVersion, noticeDirectory) : null);
        foreach (var source in sources) source.SetEnabled(this.settings.IsEnabled(source));
        liveAnimation = live;
        folded = this.settings.Folded ?? live;
        SetTitles();
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        MaximizeBox = false;
        displayedDesign = DesignSize;
        if (this.settings.CharacterDisplay == CharacterDisplay.Both) this.settings.CharacterDisplay = CharacterDisplay.Inside;
        orangeDistance = this.settings.CharacterTrackDistance * orange.Perimeter(DesignSize);
        trackReverse = this.settings.CharacterFacingLeft;
        // Folded as big as in the 3D office, which follows the screen's scale.
        if (live) foldedScale = DeviceDpi / 96.0;
        ClientSize = folded ? new Size((int)Math.Round(displayedDesign.Width * foldedScale), (int)Math.Round(displayedDesign.Height * foldedScale)) : displayedDesign;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = folded ? FoldedBackground : Background;
        DoubleBuffered = true;
        ShowInTaskbar = false;
        TopMost = true;
        Icon = applicationIcon;
        foreach (var source in sources) source.Changed += RefreshDisplay;
        for (int i = 0; i < OrangeWalker.Characters.Length; i++)
        {
            int selection = i;
            using var preview = new OrangeWalker(OrangeWalker.Characters[i]);
            var icon = preview.Thumbnail();
            characterIcons.Add(icon);
            var item = new ToolStripMenuItem(OrangeWalker.Characters[i].Shown, icon) { Checked = i == selectedCharacter };
            item.Click += (_, _) => SelectCharacter(selection);
            characterMenu.Items.Add(item);
        }
        characterMenu.Items.Add(new ToolStripSeparator());
        characterMenu.Items.Add(CreateCharacterDisplayMenu());
        LocationChanged += (_, _) => UpdateOutsideCharacter();
        ClientSizeChanged += (_, _) => UpdateOutsideCharacter();
        VisibleChanged += (_, _) => { if (!Visible) { ClearCharacterHover(); CancelCharacterPress(); } UpdateOutsideCharacter(); };
        FormClosing += (_, _) => { CancelCharacterPress(); SaveCharacterPlacement(); };
        Deactivate += (_, _) => { if (characterPress is not null && !dragWasOutside && !updatingCharacterOverlay) CancelCharacterPress(); };
        if (live) CreateTray();
        orangeTimer.Tick += (_, _) =>
        {

            var before = orange.PoseAt(orangeDistance, DesignSize).Bounds;
            double now = orangeClock.Elapsed.TotalSeconds;
            AdvanceCharacter(now, Cursor.Position);
            var after = orange.PoseAt(orangeDistance, DesignSize).Bounds;
            var damage = RectangleF.Union(before, after);
            var reactionBounds = RectangleF.Empty;
            if (CurrentCharacterEffect != CharacterEffect.None)
            {
                var reactionPose = orange.PoseAt(orangeDistance, DesignSize);
                reactionBounds = CharacterVisual.Bounds(reactionPose.Center, orange.Height(DesignSize), reactionPose.Angle,
                    CurrentCharacterEffect, CurrentCharacterReactionProgress);
                damage = RectangleF.Union(damage, reactionBounds);
            }
            if (!reactionDamage.IsEmpty) damage = RectangleF.Union(damage, reactionDamage);
            reactionDamage = CurrentCharacterEffect == CharacterEffect.None ? RectangleF.Empty : reactionBounds;
            float sx = ClientSize.Width / (float)DesignSize.Width, sy = ClientSize.Height / (float)DesignSize.Height;
            var region = Rectangle.Ceiling(new RectangleF(damage.X * sx, damage.Y * sy, damage.Width * sx, damage.Height * sy));
            region.Inflate(2, 2);
            if (CharacterInside) Invalidate(region);
            if (BlinkingNoticeButton is var noticeButton && noticeButton >= 0)
            {
                var box = ButtonBounds(noticeButton);
                Invalidate(Rectangle.Ceiling(new RectangleF(box.X * sx, box.Y * sy, box.Width * sx, box.Height * sy)));
            }
            if (Office3dButtonBlinks)
            {
                var box = ButtonBounds(Office3dButton);
                Invalidate(Rectangle.Ceiling(new RectangleF(box.X * sx, box.Y * sy, box.Width * sx, box.Height * sy)));
            }
            AnimateMarks();
            if (this.settings.VisualEffects && !folded) // the folded bars stand still, as in the 3D office
            {
                foreach (var panel in Panels())
                {
                    var box = panel.Bounds;
                    if (panel.Source.Data is not { } data) continue;
                    var (left, width) = data.ModelLimits.Count > 0 || Single(panel.Source) ? (NameWidth, box.Width - NameWidth - 1) : (NameWidth + LabelWidth, BarWidth); // two columns of bars
                    Invalidate(Rectangle.Ceiling(new RectangleF((box.X + left) * sx, (box.Y - TopRoom) * sy, width * sx, RowHeight * sy)));
                }
            }
        };
        timer.Tick += async (_, _) =>
        {
            if (Environment.TickCount64 >= nextUpdateCheck) ScheduleUpdateCheck();
            if (!interactiveMove) Invalidate();
            bool gone = UserIdle.Gone;
            if (wasGone && !gone) foreach (var source in sources) source.Look(); // back at the computer
            wasGone = gone;
            await Task.WhenAll(sources.Select(source => source.TickAsync()));
        };
        if (live) Shown += async (_, _) =>
        {
            Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
            timer.Start();
            orangeClock.Start();
            orangeTimer.Start();
            ScheduleUpdateCheck();
            await Task.WhenAll(sources.Select(source => source.TickAsync(true)));
        };
    }

    private bool wasGone;

    private void OnSessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        bool? away = e.Reason switch
        {
            Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect => true,
            Microsoft.Win32.SessionSwitchReason.SessionUnlock or Microsoft.Win32.SessionSwitchReason.ConsoleConnect or Microsoft.Win32.SessionSwitchReason.RemoteConnect => false,
            _ => null
        };
        if (away is { } value && IsHandleCreated && !IsDisposed) BeginInvoke(() => SetAway(value));
    }

    internal void SetAway(bool away)
    {
        foreach (var source in sources) source.SetAway(away);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        SetAway(false);
        foreach (var source in sources) source.Look();
    }

    private void RefreshDisplay()
    {
        if (IsDisposed) return;
        foreach (var source in sources)
        {
            int index = SourceIndex(source);
            if (source.Refreshing && !refreshObserved[index]) refreshStarts[index] = Environment.TickCount64;
            refreshObserved[index] = source.Refreshing;
        }
        RefreshLayout();
        Invalidate();
        hoverPart = -1;
    }

    internal void ToggleLayout()
    {
        vertical = !vertical;
        RefreshLayout();
    }

    internal void ToggleTools()
    {
        toolsExpanded = !toolsExpanded;
        RefreshLayout();
    }

    private void RefreshLayout()
    {
        var size = DesignSize;
        if (size == displayedDesign) return;
        double scale = displayedDesign.Width > 0 ? ClientSize.Width / (double)displayedDesign.Width : 1;
        double fraction = displayedDesign.Width > 0 ? orangeDistance / orange.Perimeter(displayedDesign) : 0;
        displayedDesign = size;
        SetBounds(Left, Top, (int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale));
        orangeDistance = fraction * orange.Perimeter(size);
        UpdateOutsideCharacter();
        hoverPart = -1;
        Invalidate();
    }

    internal void ChangeOrangeSize(int delta)
    {
        double fraction = orangeDistance / orange.Perimeter(DesignSize);
        orange.ChangeSize(delta, DesignSize);
        orangeDistance = fraction * orange.Perimeter(DesignSize);
        UpdateOutsideCharacter();
        Invalidate();
    }

    internal void SelectCharacter(int index)
    {
        if (selectedCharacter == index) return;
        ClearCharacterHover();
        CancelCharacterPress();
        double fraction = orangeDistance / orange.Perimeter(DesignSize);
        var replacement = new OrangeWalker(OrangeWalker.Characters[index], orange.PreferredSize);
        orange.Dispose();
        orange = replacement;
        selectedCharacter = index;
        orangeDistance = fraction * orange.Perimeter(DesignSize);
        for (int i = 0; i < OrangeWalker.Characters.Length; i++) ((ToolStripMenuItem)characterMenu.Items[i]).Checked = i == index;
        trayNamesCharacter = true;
        if (trayIcon is not null) trayIcon.Text = TrayText;
        UpdateOutsideCharacter();
        BeginCharacterVisit();
        Invalidate();
    }

    private ToolStripMenuItem CreateCharacterDisplayMenu()
    {
        var menu = new ToolStripMenuItem(Lang.T("캐릭터 표시 위치", "Character position"));
        foreach (var (mode, name) in new[] { (CharacterDisplay.None, Lang.T("끔", "Off")), (CharacterDisplay.Inside, Lang.T("내부만", "Inside only")),
            (CharacterDisplay.Outside, Lang.T("외부만", "Outside only")),
            (CharacterDisplay.FreeRoam, Lang.T("자유 이동", "Roam freely")), (CharacterDisplay.FollowMouse, Lang.T("마우스 따라가기", "Follow mouse")) })
        {
            var item = new ToolStripMenuItem(name) { Tag = mode };
            item.Click += (_, _) => SetCharacterDisplay(mode);
            menu.DropDownItems.Add(item);
        }
        menu.DropDownOpening += (_, _) =>
        {
            foreach (ToolStripMenuItem item in menu.DropDownItems)
                item.Checked = (CharacterDisplay)item.Tag! == settings.CharacterDisplay;
        };
        return menu;
    }

    internal void SetCharacterDisplay(CharacterDisplay mode)
    {
        if (!Enum.IsDefined(mode)) return;
        if (mode == CharacterDisplay.Both) mode = CharacterDisplay.Inside;
        ClearCharacterHover();
        CancelCharacterPress();
        visitStarted = null;
        outsideCharacter?.ReleaseVisitSurface();
        roamingInitialized = false;
        settings.CharacterDisplay = mode;
        if (mode is CharacterDisplay.FreeRoam or CharacterDisplay.FollowMouse) settings.CharacterDesktopMovement = mode;
        UpdateOutsideCharacter();
        Invalidate();
        try { if (liveAnimation) settings.Save(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { MessageBox.Show(this, Lang.T("캐릭터 표시 설정을 저장하지 못했습니다.", "Could not save the character setting.")); }
    }

    private void UpdateOutsideCharacter(Point? screenPointer = null)
    {
        if (Disposing || IsDisposed) return;
        if (visitStarted is { } started && orangeTime - started >= CharacterVisit.Duration)
        {
            visitStarted = null;
            outsideCharacter?.ReleaseVisitSurface();
            roamingTime = orangeTime;
            Invalidate();
        }
        if (!Visible || (!draggingCharacter && !CharacterVisitActive && !DesktopCharacter && !settings.CharacterDisplay.HasFlag(CharacterDisplay.Outside)))
        {
            outsideCharacter?.Hide();
            return;
        }
        if (outsideCharacter is null)
        {
            outsideCharacter = new OutsideCharacterForm();
            outsideCharacter.PointerPressed += point => BeginCharacterPress(point, fromOutside: true);
            outsideCharacter.PointerMoved += MoveCharacterPress;
            outsideCharacter.PointerReleased += EndCharacterPress;
            outsideCharacter.PointerCanceled += CancelCharacterPress;
            outsideCharacter.BodyHoverChanged += SetCharacterHover;
        }
        outsideCharacter.ClickThrough = false;
        if (draggingCharacter)
        {
            outsideCharacter.UpdatePose(this, orange, dragCenter, orange.Height(DesignSize) * ClientSize.Width / DesignSize.Width,
                0, DesktopCharacter ? roaming.AnimationSeconds : orangeTime, SystemInformation.VirtualScreen, smooth: true,
                mirrorX: dragFacingLeft, effect: CurrentCharacterEffect, reactionProgress: CurrentCharacterReactionProgress);
            return;
        }
        if (DesktopCharacter && !roamingInitialized)
        {
            var start = settings.CharacterDesktopX is float savedX && settings.CharacterDesktopY is float savedY
                ? new PointF(savedX, savedY) : PointToScreen(new Point(ClientSize.Width / 2, 0));
            roaming.Reset(start);
            roaming.Relocate(start, settings.CharacterFacingLeft);
            roaming.Step(.001, Screen.FromControl(this).WorkingArea, orange.Height(DesignSize) * ClientSize.Width / DesignSize.Width);
            roamingTime = orangeTime;
            roamingInitialized = true;
        }
        if (CharacterVisitActive)
        {
            var design = DesignSize;
            float scale = ClientSize.Width / (float)design.Width;
            var pose = AttachedCharacterPose(visitFromOutside);
            var origin = PointToScreen(Point.Empty);
            var center = new PointF(origin.X + pose.Center.X * scale, origin.Y + pose.Center.Y * scale);
            float spriteSize = orange.Height(design) * scale;
            if (DesktopCharacter)
            {
                center = roaming.Position;
                pose = pose with { Angle = 0 };
                roamingTime = orangeTime;
            }
            var area = Screen.FromPoint(Point.Round(center)).WorkingArea;
            var visit = CharacterVisit.PoseAt(orangeTime - visitStarted!.Value, center, spriteSize, pose.Angle, area, orange.Face,
                mirrorX: DesktopCharacter ? roaming.FacingLeft : trackReverse);
            outsideCharacter.UpdatePose(this, orange, visit.Center, visit.Size, visit.Angle, visitAnimationTime, area, smooth: true, visiting: true,
                mirrorX: DesktopCharacter ? roaming.FacingLeft : trackReverse);
        }
        else if (DesktopCharacter)
        {
            PointF? pointer = settings.CharacterDisplay == CharacterDisplay.FollowMouse ? screenPointer ?? Cursor.Position : null;
            var area = pointer is not null && !roaming.Nearby ? DisplayLimits.Envelope(WorkAreas) : Screen.FromPoint(Point.Round(roaming.Position)).WorkingArea;
            float spriteSize = orange.Height(DesignSize) * ClientSize.Width / DesignSize.Width;
            Rectangle? pointerArea = pointer is { } cursor ? Screen.FromPoint(Point.Round(cursor)).WorkingArea : null;
            var center = characterPress is null && !CharacterHoverPaused ? roaming.Step(orangeTime - roamingTime, area, spriteSize, pointer, pointerArea,
                orange.NormalizedBodyBounds) : roaming.Position;
            if (CurrentCharacterEffect != CharacterEffect.None && !CharacterHoverPaused)
            {
                center = CharacterVisual.FitCenter(center, spriteSize, 0, CurrentCharacterEffect,
                    Screen.FromPoint(Point.Round(center)).WorkingArea, CurrentCharacterReactionProgress);
                roaming.ConstrainPosition(center);
            }
            roamingTime = orangeTime;
            outsideCharacter.UpdatePose(this, orange, center, spriteSize, 0, roaming.AnimationSeconds, SystemInformation.VirtualScreen, smooth: true,
                mirrorX: roaming.FacingLeft, effect: CurrentCharacterEffect, reactionProgress: CurrentCharacterReactionProgress);
        }
        else
        {
            float scale = ClientSize.Width / (float)DesignSize.Width;
            var pose = AttachedCharacterPose(true);
            var origin = PointToScreen(Point.Empty);
            outsideCharacter.UpdatePose(this, orange, new PointF(origin.X + pose.Center.X * scale, origin.Y + pose.Center.Y * scale),
                orange.Height(DesignSize) * scale, pose.Angle, characterAnimationTime, SystemInformation.VirtualScreen, mirrorX: trackReverse,
                effect: CurrentCharacterEffect, reactionProgress: CurrentCharacterReactionProgress);
        }
    }

    internal bool BeginCharacterVisit(bool fromOutside = false)
    {
        if (!Visible || settings.CharacterDisplay == CharacterDisplay.None || CharacterVisitActive) return false;
        visitAnimationTime = DesktopCharacter ? roaming.AnimationSeconds : characterAnimationTime;
        ClearCharacterHover();
        visitStarted = orangeTime;
        visitFromOutside = fromOutside || settings.CharacterDisplay == CharacterDisplay.Outside;
        UpdateOutsideCharacter();
        Invalidate();
        return true;
    }

    private bool HitInsideCharacter(PointF point)
    {
        if (CharacterVisitActive || !CharacterInside) return false;
        for (int button = toolsExpanded ? 0 : 8; button <= FoldButton; button++)
            if (ButtonBounds(button).Contains(point)) return false;
        var pose = orange.PoseAt(orangeDistance, DesignSize);
        return orange.HitTestSprite(point, pose.Center, pose.Angle, characterAnimationTime, orange.Height(DesignSize), mirrorX: trackReverse,
            effect: CurrentCharacterEffect, reactionProgress: CurrentCharacterReactionProgress);
    }

    internal void CreateTray()
    {
        if (trayIcon is not null) return;
        trayMenu = BuildTrayMenu();
        trayIcon = new NotifyIcon { Icon = applicationIcon, Text = TrayText, ContextMenuStrip = trayMenu, Visible = true };
        trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    /// <summary>The tray menu in the current language; made again when the language changes.</summary>
    internal ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(Lang.T("창 표시 / 숨기기", "Show / hide window"), null, (_, _) => { if (Visible) HideToTray(); else RestoreFromTray(); });
        var pin = new ToolStripMenuItem(Lang.T("최상단 고정", "Keep on top"));
        pin.Click += (_, _) => { TogglePin(); pin.Checked = TopMost; };
        menu.Items.Add(pin);
        var characters = new ToolStripMenuItem(Lang.T("캐릭터 선택", "Choose character"));
        for (int i = 0; i < OrangeWalker.Characters.Length; i++)
        {
            int selection = i;
            characters.DropDownItems.Add(OrangeWalker.Characters[i].Shown, null, (_, _) => SelectCharacter(selection));
        }
        menu.Items.Add(characters);
        menu.Items.Add(CreateCharacterDisplayMenu());
        var effects = new ToolStripMenuItem(Lang.T("아이콘·바 애니메이션", "Icon and bar animation")) { Checked = settings.VisualEffects };
        effects.Click += (_, _) =>
        {
            settings.VisualEffects = !settings.VisualEffects;
            try { settings.Save(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                settings.VisualEffects = !settings.VisualEffects;
                MessageBox.Show(this, Lang.T("애니메이션 설정을 저장하지 못했습니다.", "Could not save the animation setting."));
            }
            effects.Checked = settings.VisualEffects;
            Invalidate();
        };
        menu.Items.Add(effects);
        var serviceItems = new List<(UsageSource Source, ToolStripMenuItem Item)>();
        foreach (var source in sources)
        {
            var item = new ToolStripMenuItem(ServiceMenuText(source)) { Checked = source.Enabled };
            item.Click += (_, _) => SetServiceEnabled(source, !source.Enabled);
            menu.Items.Add(item);
            serviceItems.Add((source, item));
        }
        // Both names in both languages, so it is found by someone who reads only one of them.
        var language = new ToolStripMenuItem("언어 / Language");
        foreach (var (english, name) in new[] { (false, "한국어"), (true, "English") })
            language.DropDownItems.Add(new ToolStripMenuItem(name, null, (_, _) => ChooseLanguage(english)) { Checked = Lang.English == english });
        menu.Items.Add(language);
        menu.Items.Add(Lang.T("정보…", "Info…"), null, (_, _) => ShowConnections());
        menu.Items.Add(Lang.T("최신 버전 업데이트…", "Update to latest version…"), null, async (_, _) => await UpdateAppAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Lang.T("종료", "Quit"), null, (_, _) => Close());
        menu.Opening += (_, _) =>
        {
            pin.Checked = TopMost;
            language.Enabled = connections is not { IsDisposed: false, SigningIn: true }; // the window is made again: not during a sign-in
            foreach (var service in serviceItems)
            {
                service.Item.Checked = service.Source.Enabled;
                service.Item.Text = ServiceMenuText(service.Source);
            }
            for (int i = 0; i < characters.DropDownItems.Count; i++) ((ToolStripMenuItem)characters.DropDownItems[i]).Checked = selectedCharacter == i;
        };
        trayServiceItems = serviceItems;
        return menu;
    }

    private bool trayNamesCharacter, downloadingUpdate;
    private string TrayText => downloadingUpdate ? Lang.T("AI 사용량 모니터 · 업데이트 다운로드 중", "AI Usage Monitor · downloading update")
        : trayNamesCharacter ? Lang.T("AI 사용량 · ", "AI usage · ") + OrangeWalker.Characters[selectedCharacter].Shown
        : Lang.T("AI 사용량 모니터", "AI Usage Monitor");

    private void SetTitles()
    {
        Text = Lang.T("AI 사용량 모니터", "AI Usage Monitor");
        AccessibleName = Lang.T("AI 서비스 사용량 모니터", "AI service usage monitor");
    }

    /// <summary>Deferred: the click comes from a menu or a window that is about to be made again.</summary>
    private void ChooseLanguage(bool english)
    {
        if (IsHandleCreated) BeginInvoke(() => SetLanguage(english));
        else SetLanguage(english);
    }

    internal void SetLanguage(bool english)
    {
        if (Lang.Follow is { } file) Lang.Save(english, file); // if it cannot be saved, this run still changes
        if (Lang.English == english) return;
        Lang.English = english;
        ApplyLanguage();
    }

    /// <summary>Everything that keeps a text is written again; drawn words follow at the next paint.</summary>
    private void ApplyLanguage()
    {
        if (IsDisposed || Disposing) return;
        SetTitles();
        for (int i = 0; i < OrangeWalker.Characters.Length; i++) characterMenu.Items[i].Text = OrangeWalker.Characters[i].Shown;
        var display = characterMenu.Items[^1];
        characterMenu.Items.Remove(display);
        display.Dispose();
        characterMenu.Items.Add(CreateCharacterDisplayMenu());
        if (trayIcon is not null)
        {
            var previous = trayMenu;
            trayMenu = BuildTrayMenu();
            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.Text = TrayText;
            previous?.Dispose();
        }
        hoverPart = -1;
        tooltip.SetToolTip(this, "");
        if (outsideCharacter is not null) outsideCharacter.Text = OutsideCharacterForm.Title;
        office3dIntro?.Retranslate();
        if (connections is { IsDisposed: false, SigningIn: false } shown)
        {
            var position = shown.Location;
            shown.Close();
            OpenConnections(position);
        }
        Invalidate();
    }

    private List<(UsageSource Source, ToolStripMenuItem Item)>? trayServiceItems;
    private static string ServiceMenuText(UsageSource source) => Lang.T(source.DisplayName + " 활성화", "Enable " + Lang.Show(source.DisplayName));
    /// <summary>Tray service toggle texts in menu order, refreshed the same way as when the menu opens.</summary>
    internal string[] TrayServiceTexts => trayServiceItems?.Select(service => ServiceMenuText(service.Source)).ToArray() ?? Array.Empty<string>();
    internal void ClickTrayService(int index) => trayServiceItems![index].Item.PerformClick();
    private int SourceIndex(UsageSource source) => Array.IndexOf(sources, source);

    private bool updatingApp;
    private long nextUpdateCheck = long.MaxValue;
    private readonly CancellationTokenSource updateLifetime = new();

    private void ScheduleUpdateCheck()
    {
        nextUpdateCheck = Environment.TickCount64 + (long)TimeSpan.FromMinutes(10).TotalMilliseconds;
        _ = UpdateAppAsync(automatic: true);
    }

    private async Task UpdateAppAsync(bool automatic = false)
    {
        if (updatingApp || (automatic && Office3dInstalling)) return; // 3D 설치 중에 앱이 꺼지지 않게 다음 확인으로 미룬다.
        updatingApp = true;
        SetUpdateStatus(() => Lang.T("확인 중…", "Checking…"));
        try
        {
            var token = updateLifetime.Token;
            if (updateNotice is null)
            {
                // Older installers did not save notes. Recover the current release on first launch.
                try
                {
                    var current = await AppUpdater.GetCurrentReleaseAsync(AppUpdater.CurrentVersion, token);
                    if (current is not null && UpdateNoticeStore.Save(current, noticeDirectory))
                    {
                        updateNotice = UpdateNoticeStore.LoadForCurrentVersion(AppUpdater.CurrentVersion, noticeDirectory);
                        if (connections is { IsDisposed: false }) connections.SetReleaseNotice(updateNotice);
                        Invalidate();
                    }
                }
                catch (Exception error) when (error is HttpRequestException or IOException or System.Text.Json.JsonException or OperationCanceledException) { }
            }
            var release = await AppUpdater.CheckAsync(token);
            token.ThrowIfCancellationRequested();
            Form owner = connections is { IsDisposed: false, Visible: true } ? connections : this;
            if (release is null)
            {
                if (!automatic) MessageBox.Show(owner, Lang.T($"현재 버전 {AppUpdater.CurrentVersion}입니다. 설치할 새 릴리스가 없습니다.",
                    $"You have version {AppUpdater.CurrentVersion}. There is no newer release."), Lang.T("업데이트", "Update"));
                return;
            }
            if (!automatic && MessageBox.Show(owner, Lang.T($"{release.Version} 버전을 설치하고 모니터를 다시 시작할까요?", $"Install version {release.Version} and restart the monitor?"),
                Lang.T("업데이트", "Update"), MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            SetUpdateStatus(() => Lang.T("다운로드 중…", "Downloading…"));
            downloadingUpdate = true;
            if (trayIcon is not null) trayIcon.Text = TrayText;
            await AppUpdater.InstallAsync(release, token);
            UpdateNoticeStore.Save(release, noticeDirectory);
            Application.Exit();
        }
        catch (Exception ex)
        {
            if (!automatic && !IsDisposed && !Disposing) MessageBox.Show(this, ex.Message, Lang.T("업데이트 실패", "Update failed"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            updatingApp = false;
            SetUpdateStatus(() => null);
            downloadingUpdate = trayNamesCharacter = false;
            if (!IsDisposed && trayIcon is not null) trayIcon.Text = TrayText;
        }
    }

    // Kept, so that an information window made again shows the same step in its language.
    private Func<string?> updateStatus = () => null;
    private void SetUpdateStatus(Func<string?> status)
    {
        updateStatus = status;
        if (connections is { IsDisposed: false }) connections.SetUpdateStatus(status());
    }

    internal void SetServiceEnabled(UsageSource source, bool enabled)
    {
        bool previous = source.Enabled;
        // Several Claude accounts are toggled per folder; a single account keeps using ClaudeEnabled.
        string? accountKey = source.Claude ? source.AccountKey : null;
        bool? previousAccount = accountKey is null ? null : settings.ClaudeAccountSetting(accountKey);
        if (accountKey is null) settings.SetEnabled(source.Kind, enabled);
        else settings.SetClaudeAccountEnabled(accountKey, enabled);
        try { if (liveAnimation) settings.Save(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (accountKey is null) settings.SetEnabled(source.Kind, previous);
            else settings.SetClaudeAccountEnabled(accountKey, previousAccount);
            MessageBox.Show(this, Lang.T("활성화 설정을 저장하지 못했습니다. 저장 폴더 권한을 확인해 주세요.", "Could not save the setting. Check the folder permissions."),
                Lang.T("설정 저장 실패", "Save failed"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        source.SetEnabled(enabled);
        if (enabled && liveAnimation) _ = source.TickAsync(true);
    }

    internal void ShowConnections(bool acknowledgeUpdate = false)
    {
        foreach (var source in sources.Where(source => source.Enabled)) _ = source.RefreshAsync();
        if (connections is { IsDisposed: false }) connections.Activate();
        else OpenConnections();
        if (acknowledgeUpdate && HasUnreadUpdate && UpdateNoticeStore.Acknowledge(AppUpdater.CurrentVersion, noticeDirectory))
        {
            updateNotice = updateNotice! with { IsRead = true };
            Invalidate();
        }
    }

    private void OpenConnections(Point? position = null)
    {
        connections = new ConnectionForm(sources, SetServiceEnabled, ChooseLanguage) { TopMost = TopMost };
        connections.SetReleaseNotice(updateNotice);
        connections.SetUpdateStatus(updateStatus());
        connections.UpdateRequested += async (_, _) => await UpdateAppAsync();
        if (position is { } place)
        {
            connections.StartPosition = FormStartPosition.Manual;
            connections.Location = place;
        }
        connections.Show(this);
    }

    internal void HideToTray()
    {
        visitStarted = null;
        outsideCharacter?.ReleaseVisitSurface();
        orangeTimer.Stop();
        orangeClock.Stop();
        Hide();
    }

    internal async void RestoreFromTray()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show(); Activate(); BringToFront();
        if (!liveAnimation) return;
        if (Lang.Follow is { } file) // the 3D office may have changed the language meanwhile
        {
            bool before = Lang.English;
            Lang.Load(file);
            if (Lang.English != before) ApplyLanguage();
        }
        orangeClock.Start(); orangeTimer.Start();
        await Task.WhenAll(sources.Select(source => source.TickAsync(true)));
    }

    internal void PreviewOrange(double fraction, double seconds)
    {
        orangeDistance = fraction * orange.Perimeter(DesignSize);
        orangeTime = seconds;
        characterAnimationTime = seconds;
        UpdateOutsideCharacter();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (!liveAnimation || orangeTimer is null || !Visible || interactiveMove) return;
        if (WindowState == FormWindowState.Minimized) HideToTray();
        else { orangeClock.Start(); orangeTimer.Start(); }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Set before the window exists, the value alone does not reach Windows: the pin looked on while the window was not on top.
        if (TopMost) { TopMost = false; TopMost = true; }
    }

    internal void TogglePin()
    {
        TopMost = !TopMost;
        UpdateOutsideCharacter();
        hoverPart = -1;
        Invalidate();
    }

    internal static Rectangle FitBounds(Rectangle proposed, Rectangle area, Size design, int edge = 0)
    {
        double maxScale = Math.Min(area.Width / (double)design.Width, area.Height / (double)design.Height);
        double scale = edge is 3 or 6 ? proposed.Height / (double)design.Height : proposed.Width / (double)design.Width;
        scale = Math.Clamp(scale, Math.Min(0.65, maxScale), maxScale);
        int width = Math.Max(1, Math.Min(area.Width, (int)Math.Round(design.Width * scale)));
        int height = Math.Max(1, Math.Min(area.Height, (int)Math.Round(design.Height * scale)));
        int x = edge is 1 or 4 or 7 ? proposed.Right - width : proposed.Left;
        int y = edge is 3 or 4 or 5 ? proposed.Bottom - height : proposed.Top;
        x = Math.Clamp(x, area.Left, area.Right - width);
        y = Math.Clamp(y, area.Top, area.Bottom - height);
        return new Rectangle(x, y, width, height);
    }

    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
    {
        if (width > 0 && height > 0 && WindowState == FormWindowState.Normal)
        {
            var proposed = new Rectangle(x, y, width, height);
            var fitted = DisplayLimits.Fit(proposed, WorkAreas, DesignSize);
            x = fitted.X; y = fitted.Y; width = fitted.Width; height = fitted.Height;
            specified = BoundsSpecified.All;
        }
        base.SetBoundsCore(x, y, width, height, specified);
    }

    protected override void SetClientSizeCore(int width, int height)
    {
        if (width > 0 && height > 0 && WindowState == FormWindowState.Normal)
        {
            var proposed = new Rectangle(Left, Top, width, height);
            var fitted = DisplayLimits.Fit(proposed, WorkAreas, DesignSize);
            width = fitted.Width;
            height = fitted.Height;
        }
        base.SetClientSizeCore(width, height);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x231) // WM_ENTERSIZEMOVE
        {
            interactiveMove = true;
            orangeTimer.Stop();
            orangeClock.Stop();
        }
        if (message.Msg is 0x214 or 0x216) // WM_SIZING / WM_MOVING
        {
            var proposed = Marshal.PtrToStructure<NativeRect>(message.LParam).Rectangle;
            var fitted = DisplayLimits.Fit(proposed, WorkAreas, DesignSize,
                message.Msg == 0x214 ? message.WParam.ToInt32() : 0);
            Marshal.StructureToPtr(new NativeRect(fitted), message.LParam, false);
            message.Result = (IntPtr)1;
            return;
        }
        base.WndProc(ref message);
        if (message.Msg == 0x232) // WM_EXITSIZEMOVE, including a cancelled drag
        {
            interactiveMove = false;
            if (liveAnimation && Visible && WindowState == FormWindowState.Normal)
            {
                orangeClock.Start();
                orangeTimer.Start();
            }
            Invalidate();
        }
        if (message.Msg == 0x84 && WindowState == FormWindowState.Normal) // WM_NCHITTEST
        {
            long packed = message.LParam.ToInt64();
            var point = PointToClient(new Point(unchecked((short)(packed & 0xffff)), unchecked((short)((packed >> 16) & 0xffff))));
            const int grip = 4;
            bool left = point.X < grip, right = point.X >= ClientSize.Width - grip;
            bool top = point.Y < grip, bottom = point.Y >= ClientSize.Height - grip;
            int hit = top && left ? 13 : top && right ? 14 : bottom && left ? 16 : bottom && right ? 17 :
                left ? 10 : right ? 11 : top ? 12 : bottom ? 15 : 1;
            if (characterPress is not null || HitInsideCharacter(LogicalPoint(point))) hit = 1;
            message.Result = (IntPtr)hit;
        }
        else if (message.Msg == 0x24) // WM_GETMINMAXINFO
        {
            var info = Marshal.PtrToStructure<MinMaxInfo>(message.LParam);
            var area = DisplayLimits.Envelope(WorkAreas);
            var design = DesignSize;
            double maxScale = Math.Min(area.Width / (double)design.Width, area.Height / (double)design.Height);
            double minScale = Math.Min(0.65, maxScale);
            info.MinTrackSize = new NativePoint { X = (int)Math.Round(design.Width * minScale), Y = (int)Math.Round(design.Height * minScale) };
            info.MaxTrackSize = new NativePoint { X = (int)Math.Round(design.Width * maxScale), Y = (int)Math.Round(design.Height * maxScale) };
            Marshal.StructureToPtr(info, message.LParam, false);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        var size = DesignSize;
        g.ScaleTransform(ClientSize.Width / (float)size.Width, ClientSize.Height / (float)size.Height);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var divider = new Pen(Color.FromArgb(80, 93, 107));
        foreach (var (source, bounds) in Panels())
        {
            if (folded) { DrawFolded(g, source, bounds); continue; }
            if (bounds.X != 0 || bounds.Y != TopRoom)
            {
                if (vertical) g.DrawLine(divider, 10, bounds.Y - TopRoom, ServiceAreaWidth - 8, bounds.Y - TopRoom);
                else g.DrawLine(divider, bounds.X, 8, bounds.X, RowHeight - 8);
            }
            DrawService(g, source, bounds.X, bounds.Y,
                RemainingColor(100, source.Kind), source.Name);
        }
        if (!draggingCharacter && !CharacterVisitActive && CharacterInside)
        {
            var pose = orange.PoseAt(orangeDistance, size);
            orange.DrawSprite(g, pose.Center, pose.Angle, characterAnimationTime, orange.Height(size), mirrorX: trackReverse,
                effect: CurrentCharacterEffect, reactionProgress: CurrentCharacterReactionProgress,
                alertClip: new RectangleF(PointF.Empty, size));
        }
        if (toolsExpanded)
        {
            DrawButton(g, 0, "", TopMost);
            DrawButton(g, 1, vertical ? "↔" : "↕", vertical);
            DrawButton(g, 2, "＋", false);
            DrawButton(g, 3, "×", false);
            DrawButton(g, 4, "−", false);
            DrawButton(g, 5, "−", false);
            DrawButton(g, 6, "", false);
            DrawButton(g, 7, "", connections is { IsDisposed: false });
        }
        RefreshOffice3dPath();
        DrawButton(g, Office3dButton, "3D", false);
        DrawFoldArrow(g);
        DrawButton(g, 8, "", toolsExpanded);
        var menu = ButtonBounds(8);
        float menuMiddle = menu.Y + menu.Height / 2;
        using (var icon = new Pen(BlinkingNoticeButton == 8 ? NoticeInk : LabelColor, 1.5f))
        {
            if (toolsExpanded)
            {
                g.DrawLine(icon, menu.X + menu.Width / 2 - 3, menuMiddle - 5, menu.X + menu.Width / 2 + 3, menuMiddle);
                g.DrawLine(icon, menu.X + menu.Width / 2 + 3, menuMiddle, menu.X + menu.Width / 2 - 3, menuMiddle + 5);
            }
            else for (int line = 0; line < 3; line++) g.DrawLine(icon, menu.X + menu.Width / 2 - 5, menuMiddle - 4 + line * 4, menu.X + menu.Width / 2 + 5, menuMiddle - 4 + line * 4);
        }
        using var border = new Pen(folded ? FoldedLine : Color.White, folded ? 2 : 3);
        float edge = border.Width / 2;
        g.DrawRectangle(border, edge, edge, size.Width - border.Width, size.Height - border.Width);
    }

    internal RectangleF ButtonBounds(int button)
    {
        if (folded) return FoldedButton(button);
        // 메뉴 칸: 왼쪽은 한 줄 높이의 접기(10), 오른쪽 위는 3D 사무실(9), 아래는 목록 펼치기(8).
        if (button == FoldButton) return new RectangleF(DesignSize.Width - MenuWidth + 2, 5, 20, RowHeight - 10);
        if (button == Office3dButton) return new RectangleF(DesignSize.Width - 26, 5, 22, 17);
        if (button == 8) return new RectangleF(DesignSize.Width - 26, 24, 22, 17);
        int toolsX = DesignSize.Width - ToolsWidth;
        return new RectangleF(toolsX + 5 + (button >= 6 ? 3 : button % 3) * 22, button < 3 || button == 6 ? 5 : 24, 18, 17);
    }

    private void DrawButton(Graphics g, int button, string label, bool active)
    {
        var area = ButtonBounds(button);
        bool notice = BlinkingNoticeButton == button || (button == Office3dButton && Office3dButtonBlinks);
        using var background = new SolidBrush(active ? Color.FromArgb(51, 81, 72) : Color.FromArgb(36, 43, 51));
        using var outline = new Pen(notice ? NoticeInk : button is 2 or 5 ? Color.FromArgb(166, 119, 81) : active ? Color.FromArgb(112, 181, 156) : Color.FromArgb(73, 88, 102));
        g.FillRectangle(background, area);
        g.DrawRectangle(outline, area.X, area.Y, area.Width, area.Height);
        Color ink = notice ? NoticeInk : active ? Color.FromArgb(160, 224, 194) : LabelColor;
        if (button is not (0 or 6 or 7))
        {
            if (label.Length > 0) DrawText(g, label, button == Office3dButton ? office3dFont : buttonFont, ink, area, true);
            return;
        }
        var saved = g.Save();
        g.TranslateTransform(area.X + 9, area.Y + 9);
        using var pen = new Pen(ink, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (button == 0)
        {
            g.RotateTransform(30);
            g.DrawPolygon(pen, new PointF[] { new(-3,-5), new(3,-5), new(2,-1), new(4,2), new(-4,2), new(-2,-1) });
            g.DrawLine(pen, 0, 2, 0, 6);
        }
        else if (button == 6)
        {
            using var paw = new SolidBrush(ink);
            g.FillEllipse(paw, -3.6f, -.5f, 7.2f, 5.7f);
            g.FillEllipse(paw, -5.6f, -3, 2.8f, 3.6f);
            g.FillEllipse(paw, -1.5f, -5.7f, 3, 4);
            g.FillEllipse(paw, 2.8f, -3, 2.8f, 3.6f);
        }
        else
        {
            g.DrawEllipse(pen, -6, -6, 12, 12);
            g.DrawLine(pen, 0, -3, 0, .5f);
            using var dot = new SolidBrush(ink);
            g.FillEllipse(dot, -1, 2.5f, 2, 2);
        }
        g.Restore(saved);
    }

    private static Icon LoadApplicationIcon()
    {
        using var stream = typeof(MonitorForm).Assembly.GetManifestResourceStream("AppIcon.ico")!;
        using var icon = new Icon(stream, 32, 32);
        return (Icon)icon.Clone();
    }

    private bool RefreshSpinActive(UsageSource source) => source.Refreshing ||
        SourceIndex(source) is var index && index >= 0 && refreshStarts[index] >= 0 && Environment.TickCount64 - refreshStarts[index] < 800;

    internal static RectangleF MarkBounds(Rectangle panel) => new(panel.X + (NameWidth - 22) / 2, panel.Y - 2, 22, 22);
    private static RectangleF NameBounds(Rectangle panel) => new(panel.X + 1, panel.Y + 10, NameWidth - 2, 23);

    // The marks move all the time while animation is on, also when nothing is asked of the service.
    private int MarkFrame(UsageSource source)
    {
        ref var clock = ref markClocks[SourceIndex(source)];
        return settings.VisualEffects ? clock.Advance(EffectTime, source.Kind) : clock.Stop();
    }

    // While asking, the mark slowly fades and returns, a new step every 40 ms.
    private int RefreshStep(UsageSource source) => RefreshSpinActive(source) ?
        (int)(Math.Max(0, Environment.TickCount64 - refreshStarts[SourceIndex(source)]) / (1000 / ServiceMarks.Fps)) : -1;

    /// <summary>Asks to draw again only the marks and names that look different now; how many panels those are.</summary>
    internal int AnimateMarks()
    {
        float sx = ClientSize.Width / (float)DesignSize.Width, sy = ClientSize.Height / (float)DesignSize.Height;
        Rectangle Scaled(RectangleF box) => Rectangle.FromLTRB((int)(box.Left * sx), (int)(box.Top * sy),
            (int)Math.Ceiling(box.Right * sx), (int)Math.Ceiling(box.Bottom * sy));
        int changed = 0;
        foreach (var (source, bounds) in Panels())
        {
            var now = (MarkFrame(source), RefreshStep(source));
            if (now == shownMarks[SourceIndex(source)]) continue;
            shownMarks[SourceIndex(source)] = now;
            Invalidate(Scaled(folded ? FoldedMark(bounds) : MarkBounds(bounds)));
            Invalidate(Scaled(folded ? FoldedName(bounds) : NameBounds(bounds)));
            changed++;
        }
        return changed;
    }

    // Null for a solid picture: GDI+ draws much slower through attributes.
    private ImageAttributes? Fade(float opacity)
    {
        if (opacity >= 1) return null;
        fadeMatrix.Matrix33 = opacity;
        fade.SetColorMatrix(fadeMatrix);
        return fade;
    }

    private void DrawMark(Graphics g, UsageSource source, int x, int y, int frame) => DrawMark(g, source, MarkBounds(new Rectangle(x, y, 0, 0)), frame);

    private void DrawMark(Graphics g, UsageSource source, RectangleF area, int frame)
    {
        if (!markSheets.TryGetValue(source.Kind, out var sheet)) markSheets.Add(source.Kind, sheet = ServiceMarks.Sheet(source.Kind));
        int step = RefreshStep(source);
        var solid = Fade(step < 0 ? 1 : .7f + .3f * MathF.Cos(step * MathF.Tau / (1.6f * ServiceMarks.Fps)));
        var saved = g.Save();
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(sheet, Rectangle.Round(area), frame % ServiceMarks.Columns * ServiceMarks.Cell,
            frame / ServiceMarks.Columns * ServiceMarks.Cell, ServiceMarks.Cell, ServiceMarks.Cell, GraphicsUnit.Pixel, solid);
        g.Restore(saved);
    }

    internal static RectangleF ServiceIconBounds(Rectangle panel) => new(panel.X + (NameWidth - 32) / 2, panel.Y, 32, 23);

    private void DrawBrand(Graphics g, ServiceKind kind, string name, Color color, RectangleF area, int frame)
    {
        // One size for every name: the letters are kept until the window's size changes.
        float rasterScale = Math.Max(1, MathF.Ceiling(ClientSize.Width / (float)DesignSize.Width * NameGrowth * 4) / 4);
        if (brandRasterScale != rasterScale)
        {
            ClearBrandGlyphs();
            brandRasterScale = rasterScale;
        }
        const int padding = 2;
        var key = (name, color.ToArgb());
        if (!brandGlyphs.TryGetValue(key, out var glyphs))
        {
            glyphs = name.Select(character => character.ToString())
                .Select(glyph =>
                {
                    float width = g.MeasureString(glyph, brandFont, PointF.Empty, brandFormat).Width;
                    var image = new Bitmap((int)Math.Ceiling((width + padding * 2) * rasterScale),
                        (int)Math.Ceiling((brandFont.GetHeight(g) + padding * 2) * rasterScale), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    image.SetResolution(g.DpiX, g.DpiY);
                    using var raster = Graphics.FromImage(image);
                    raster.ScaleTransform(rasterScale, rasterScale);
                    raster.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    using var brush = new SolidBrush(color);
                    raster.DrawString(glyph, brandFont, brush, new PointF(padding, padding), brandFormat);
                    return (image, width);
                }).ToArray();
            brandGlyphs.Add(key, glyphs);
        }
        float unit = brandFont.Size / ServiceMarks.Em, gap = ServiceMarks.Gap(kind) * unit;
        float x = area.X + (area.Width - glyphs.Sum(glyph => glyph.Width) - gap * (glyphs.Length - 1)) / 2;
        float ascent = brandFont.Size * brandFont.FontFamily.GetCellAscent(brandFont.Style) / brandFont.FontFamily.GetEmHeight(brandFont.Style);
        float baseline = area.Y + (area.Height - brandFont.GetHeight(g)) / 2 + ascent;
        for (int index = 0; index < glyphs.Length; index++)
        {
            var (image, width) = glyphs[index];
            var pose = ServiceMarks.Letter(kind, index, frame);
            var saved = g.Save();
            // Rasterize once, then interpolate coverage between pixels instead of snapping DrawString to its grid.
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.TranslateTransform(x + width / 2, baseline);
            using (var shape = new Matrix(pose.A, pose.B, pose.C, pose.D, pose.X * unit, pose.Y * unit)) g.MultiplyTransform(shape);
            float weight = pose.Weight * unit; // the added stroke of a puffed letter, as a little more width and height
            if (weight > 0) g.ScaleTransform(1 + weight / width, 1 + weight / brandFont.Size);
            float left = -width / 2 - padding, top = -ascent - padding;
            corners[0] = new(left, top); corners[1] = new(left + image.Width / rasterScale, top); corners[2] = new(left, top + image.Height / rasterScale);
            g.DrawImage(image, corners, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, Fade(pose.Opacity));
            g.Restore(saved);
            x += width + gap;
        }
    }

    private void ClearBrandGlyphs()
    {
        foreach (var glyphs in brandGlyphs.Values)
            foreach (var glyph in glyphs) glyph.Image.Dispose();
        brandGlyphs.Clear();
    }

    private void DrawService(Graphics g, UsageSource source, int x, int y, Color accent, string name)
    {
        int frame = MarkFrame(source);
        DrawMark(g, source, x, y, frame);
        string? plan = source.Data?.PlanLabel;
        string? account = source.AccountLabel is { } own ? Lang.Show(own) : null;
        bool secondLine = plan is not null || account is not null;
        DrawName(g, source, accent, new RectangleF(x + 1, y + (secondLine ? 17 : 23), NameWidth - 2, 13), frame);
        DrawPlan(g, plan, account, new RectangleF(x + 3, y + 28.5f, NameWidth - 6, 12));
        y -= TopRoom / 2; // what stands beside the mark: in the middle of the row
        if (!source.Enabled || source.Connecting)
        {
            DrawWords(g, x, y, Lang.Show(source.Enabled ? "브라우저 로그인 대기 중" : "비활성"), source.Enabled ? null : Lang.T("정보(!)에서 켜기", "Turn on in Info (!)"), source.Enabled ? LabelColor : Muted);
            return;
        }
        if (source.NeedsCli)
        {
            DrawWords(g, x, y, Lang.Show(source.CliOutdated ? "CLI 업데이트 필요" : "CLI 설치 필요"), Lang.T("정보(!)에서 글 복사", "Copy the text in Info (!)"), LabelColor);
            return;
        }
        var rows = QuotaRows(source.Data);
        if (rows.Count == 0)
        {
            DrawWords(g, x, y, Lang.Show(source.Status), source.Status == "로그인 필요" ? Lang.T("정보(!)에서 브라우저 로그인", "Sign in from Info (!)") : null, LabelColor);
            return;
        }
        bool outdated = source.Failed || DateTimeOffset.UtcNow - source.Data!.Retrieved > TimeSpan.FromMinutes(7); // nobody there: asked every 5 minutes
        bool pro = UsesPremiumPalette(source.Kind, source.Data);
        if (source.Data!.ModelLimits is { Count: > 0 } models && models.Any(limit => limit.Gemini) && models.Any(limit => !limit.Gemini))
        {
            DrawModelQuotas(g, models, x + NameWidth, y, source.Kind, outdated);
            return;
        }
        if (rows.Count == 1)
        {
            DrawSingle(g, rows[0].Quota, x + NameWidth, y, rows[0].Title, source.Kind, outdated, PanelWidth(source) - NameWidth - 1, pro, LimitColor(source, rows, 0));
            return;
        }
        // One line per limit, all alike. Three take the height of two, with smaller letters and thinner bars.
        bool close = rows.Count > 2;
        int step = close ? 9 : QuotaLine + 1, top = y + (RowHeight - TopRoom - step * (rows.Count - 1) - QuotaLine) / 2;
        for (int row = 0; row < rows.Count; row++)
            DrawQuota(g, rows[row].Quota, x + NameWidth, top + row * step, rows[row].Title, source.Kind, outdated, QuotaWidth, pro, LimitColor(source, rows, row), close);
    }

    /// <summary>Claude's five hours and week are alike, a model's own week (Fable) a little deeper. Null: the color of the share left.</summary>
    private static Color? LimitColor(UsageSource source, IReadOnlyList<(string Title, Quota Quota, bool Scoped)> rows, int row) =>
        source.Kind != ServiceKind.Claude || rows[row].Quota.Remaining <= 20 ? null :
        rows[row].Scoped ? Color.FromArgb(230, 132, 84) : Color.FromArgb(255, 180, 116);

    /// <summary>The name with its moving letters. Claude's puff up; the others are as big as those at their largest. Too long a name
    /// (Antigravity) gets smaller letters, narrowed by a tenth at most.</summary>
    private void DrawName(Graphics g, UsageSource source, Color color, RectangleF area, int frame, float scale = .92f)
    {
        if (!source.Claude) scale *= NameGrowth;
        float natural = g.MeasureString(source.Name, brandFont, PointF.Empty, brandFormat).Width + ServiceMarks.Gap(source.Kind) * brandFont.Size / ServiceMarks.Em * (source.Name.Length - 1);
        float across = Math.Min(scale, area.Width / natural);
        scale = Math.Min(scale, across / .9f);
        var saved = g.Save();
        g.TranslateTransform(area.X, area.Y);
        g.ScaleTransform(across, scale);
        DrawBrand(g, source.Kind, source.Name, color, new RectangleF(0, 0, area.Width / across, area.Height / scale), frame);
        g.Restore(saved);
    }
    private const float NameGrowth = 1.2f;

    /// <summary>The plan under the brand; with several Claude accounts the account label before it. Narrowed a little rather than cut;
    /// a label too long for that stands alone.</summary>
    private void DrawPlan(Graphics g, string? plan, string? account, RectangleF area)
    {
        if ((plan ?? account) is null) return;
        var font = account is null ? planFont : accountFont;
        float Fit(string text) => (area.Width - 2) / g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width;
        string text = account is null ? plan! : plan is null ? account : account + " · " + plan;
        if (account is not null && plan is not null && Fit(text) < .7f) text = account;
        float scale = Math.Min(account is null ? 1 : .88f, Fit(text));
        var saved = g.Save();
        g.TranslateTransform(area.X + area.Width / 2, area.Y);
        g.ScaleTransform(scale, 1);
        DrawText(g, text, font, TimeColor, new RectangleF(-area.Width, 0, area.Width * 2, area.Height), true);
        g.Restore(saved);
    }

    // A line: name, bar, share left and time, close together.
    private const int QuotaLine = 16, CloseLine = 13, LabelWidth = 20, BarWidth = 42, PercentWidth = 35, TimeWidth = 37, QuotaWidth = LabelWidth + BarWidth + PercentWidth + TimeWidth;

    /// <summary>The limits this account has, in the 3D office's order; a missing one is not drawn.</summary>
    internal static IReadOnlyList<(string Title, Quota Quota, bool Scoped)> QuotaRows(Snapshot? data)
    {
        var rows = new List<(string, Quota, bool)>();
        if (data?.FiveHour is { } five) rows.Add((data.PrimaryLabel ?? "5시간", five, false));
        if (data?.Weekly is { } weekly) rows.Add((data.SecondaryLabel ?? "주간", weekly, false));
        foreach (var limit in data?.ModelLimits ?? []) rows.Add((limit.Title, limit.Quota, false));
        if (data?.ScopedWeekly is [var scoped, ..]) rows.Add((scoped.Label, scoped.Quota, true));
        return rows;
    }

    /// <summary>The same short names as the 3D office (usage-hud.js SHORT_TITLES).</summary>
    internal static string ShortTitle(string title) => title switch
    {
        "5시간" => "5h", "주간" => "7d", "월간" => "30d", "Fable" => "Fa", "Opus" => "Op", "Sonnet" => "Sn", "Haiku" => "Hk",
        "Gemini 5시간" => "G 5h", "Gemini 주간" => "G 7d", "Claude·GPT 5시간" => "C 5h", "Claude·GPT 주간" => "C 7d",
        _ => title.Length > 3 ? title[..2] : title
    };

    /// <summary>Antigravity's limits in full words, one line each: the share left and the time until the reset. "" without any.</summary>
    internal static string LimitDetails(Snapshot? data) => string.Join("\n", (data?.ModelLimits ?? []).Select(limit =>
        Lang.Show(limit.Title) + (limit.Quota.Expired ? "" : Lang.T($" · {limit.Quota.Remaining:0.#}% 남음", $" · {limit.Quota.Remaining:0.#}% left")) +
        (limit.Quota.Reset is null ? "" : " · " + (limit.Quota.Expired ? Countdown(limit.Quota.Reset) :
            Lang.T(Countdown(limit.Quota.Reset) + " 초기화", "resets " + Countdown(limit.Quota.Reset))))));

    private void DrawWords(Graphics g, int x, int y, string text, string? hint, Color color)
    {
        DrawFitted(g, text, valueFont, color, new RectangleF(x + NameWidth, y + (hint is null ? 17 : 8), QuotaWidth, 20), end: false);
        if (hint is not null) DrawFitted(g, hint, hintFont, Muted, new RectangleF(x + NameWidth, y + 27, QuotaWidth, 18), end: false);
    }

    private readonly Font closeFont = new("Segoe UI", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel), closeTimeFont = new("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Pixel); // three lines
    private readonly Font hintFont = new("맑은 고딕", 11f, FontStyle.Regular, GraphicsUnit.Pixel);

    // Fable bar fill: blend the band toward crimson (text stays untouched). The <=20% warning band is left
    // as-is, so its bright pink-red stays distinguishable from the darker crimson-tinted normal bands.
    private static readonly Color Crimson = Color.FromArgb(200, 24, 60);
    internal static Color CrimsonTint(Color c, float amount = .55f) => Color.FromArgb(
        (int)(c.R + (Crimson.R - c.R) * amount), (int)(c.G + (Crimson.G - c.G) * amount), (int)(c.B + (Crimson.B - c.B) * amount));

    internal static Color RemainingColor(double remaining, bool isClaude)
    {
        if (remaining <= 20) return Color.FromArgb(255, 112, 124);
        if (isClaude)
            return remaining >= 80 ? Color.FromArgb(255, 180, 116) :
                remaining >= 60 ? Color.FromArgb(248, 205, 139) :
                remaining >= 40 ? Color.FromArgb(255, 174, 153) : Color.FromArgb(247, 145, 189);
        return remaining >= 80 ? Color.FromArgb(81, 221, 190) :
            remaining >= 60 ? Color.FromArgb(149, 224, 121) :
            remaining >= 40 ? Color.FromArgb(244, 215, 102) : Color.FromArgb(255, 169, 96);
    }

    internal void DrawQuota(Graphics g, Quota? quota, int x, int y, string title, bool isClaude, bool outdated)
        => DrawQuota(g, quota, x, y, title, isClaude ? ServiceKind.Claude : ServiceKind.Codex, outdated);

    private static Color RemainingColor(double remaining, ServiceKind kind)
    {
        if (kind is not (ServiceKind.Antigravity or ServiceKind.Gemini)) return RemainingColor(remaining, kind == ServiceKind.Claude);
        return remaining <= 20 ? Color.FromArgb(255, 112, 124) : remaining >= 80 ? Color.FromArgb(135, 190, 255) :
            remaining >= 60 ? Color.FromArgb(166, 181, 255) : remaining >= 40 ? Color.FromArgb(204, 174, 255) : Color.FromArgb(255, 184, 126);
    }

    internal static bool UsesPremiumPalette(ServiceKind kind, Snapshot? data) => data is not null &&
        (kind == ServiceKind.Codex ? data.CodexPro : kind == ServiceKind.Claude && data.PlanLabel is "Max" or "Max 5x" or "Max 20x");

    private static Brush ProFill(float x, float y, float length, Color band, bool crimson = false)
    {
        Color Tint(Color c) => crimson ? CrimsonTint(c) : c;
        var brush = new LinearGradientBrush(new RectangleF(x, y, Math.Max(1, length), 7), band, band, 0f);
        brush.InterpolationColors = new ColorBlend {
            Positions = [0, .22f, .48f, .73f, 1],
            Colors = [band, Tint(Color.FromArgb(55, 225, 232)), Tint(Color.FromArgb(108, 135, 255)),
                    Tint(Color.FromArgb(207, 111, 255)), Tint(Color.FromArgb(255, 131, 177))]
        };
        return brush;
    }

    private void DrawQuota(Graphics g, Quota? quota, int x, int y, string title, ServiceKind kind, bool outdated, int width = QuotaWidth, bool pro = false, Color? own = null, bool close = false)
    {
        // "5h [bar] 81% 3h36m": x and y are the line's corner, width its whole length.
        bool valid = quota is not null && !quota.Expired;
        int fillH = close ? 4 : 5;
        RectangleF Cell(int left, int cellWidth) => new(x + left, y - 2, cellWidth, QuotaLine + 4);
        var color = valid ? own ?? RemainingColor(pro ? 100 : quota!.Remaining, kind) : Muted;
        int bar = width - LabelWidth - PercentWidth - TimeWidth;
        DrawFitted(g, ShortTitle(title), close ? closeFont : labelFont, valid ? own ?? LabelColor : LabelColor, Cell(0, LabelWidth - 3));
        DrawFitted(g, valid ? $"{quota!.Remaining:0}%" : "—", close ? closeFont : percentFont, color, Cell(LabelWidth + bar + 3, PercentWidth - 3), end: false);
        DrawFitted(g, ShortCountdown(quota?.Reset), close ? closeTimeFont : timeFont, TimeColor, Cell(width - TimeWidth + 1, TimeWidth - 1), end: false);
        DrawBar(g, valid ? quota : null, x + LabelWidth, y + (QuotaLine - fillH - 2) / 2, bar, fillH, color, kind, outdated, pro && own is null);
    }

    /// <summary>One limit alone, on the two lines of a service with two and with the same letters: name and time, below them a shorter bar and the share left.</summary>
    private void DrawSingle(Graphics g, Quota quota, int x, int y, string title, ServiceKind kind, bool outdated, int width, bool pro, Color? own)
    {
        const int fillH = 5, step = QuotaLine + 1, across = 67, bar = 32;
        bool valid = !quota.Expired;
        int left = x + 4, top = y + (RowHeight - TopRoom - step - QuotaLine) / 2;
        if (width >= QuotaWidth) left = x + LabelWidth; // stacked services: under the others' bars
        RectangleF Cell(int from, int line, int cellWidth) => new(left + from, top + line * step - 2, cellWidth, QuotaLine + 4);
        var color = valid ? own ?? RemainingColor(pro ? 100 : quota.Remaining, kind) : Muted;
        DrawFitted(g, ShortTitle(title), labelFont, valid ? own ?? LabelColor : LabelColor, Cell(0, 0, 21), end: false);
        DrawFitted(g, valid ? $"{quota.Remaining:0}%" : "—", percentFont, color, Cell(bar + 1, 1, across - bar - 1));
        DrawBar(g, valid ? quota : null, left, top + step + (QuotaLine - fillH - 2) / 2, bar, fillH, color, kind, outdated, pro && own is null);
        DrawFitted(g, ShortCountdown(quota.Reset), timeFont, TimeColor, Cell(24, 0, across - 24));
    }

    /// <summary>Antigravity in a panel as wide as the others: Gemini on the left, Claude·GPT on the right; five hours above the week.
    /// Only the limits there are; their reset times are in the hint.</summary>
    private void DrawModelQuotas(Graphics g, IReadOnlyList<ModelQuota> limits, int x, int y, ServiceKind kind, bool outdated)
    {
        const int column = (QuotaWidth - LabelWidth) / 2, bar = column - PercentWidth - 1, fillH = 5;
        int top = y + (RowHeight - TopRoom - CloseLine * 2 - QuotaLine) / 2;
        RectangleF Cell(int left, int line, int width) => new(x + left, top + line * CloseLine - 2, width, QuotaLine + 4);
        DrawFitted(g, "Gemini", hintFont, TimeColor, Cell(LabelWidth, 0, column - 4), end: false);
        DrawFitted(g, "Claude", hintFont, TimeColor, Cell(LabelWidth + column, 0, column - 4), end: false);
        DrawFitted(g, "5h", labelFont, LabelColor, Cell(0, 1, LabelWidth - 3));
        DrawFitted(g, "7d", labelFont, LabelColor, Cell(0, 2, LabelWidth - 3));
        foreach (var limit in limits)
        {
            int left = LabelWidth + (limit.Gemini ? 0 : column), line = limit.Weekly ? 2 : 1;
            bool valid = !limit.Quota.Expired;
            var color = valid ? RemainingColor(limit.Quota.Remaining, kind) : Muted;
            DrawBar(g, valid ? limit.Quota : null, x + left, top + line * CloseLine + (QuotaLine - fillH - 2) / 2, bar, fillH, color, kind, outdated);
            DrawFitted(g, valid ? $"{limit.Quota.Remaining:0}%" : "—", percentFont, color, Cell(left + bar + 3, line, PercentWidth - 3), end: false);
        }
    }

    /// <summary>The bar alone: the share left, or an empty track without <paramref name="quota"/>.</summary>
    private void DrawBar(Graphics g, Quota? quota, int x, int y, int width, int fillH, Color band, ServiceKind kind, bool outdated, bool pro = false, bool crimson = false)
    {
        using var track = new SolidBrush(Color.FromArgb(12, 16, 22));
        using var outline = new Pen(outdated ? Color.FromArgb(211, 157, 92) : Color.FromArgb(151, 166, 185));
        g.FillRectangle(track, x, y, width, fillH + 2);
        if (quota is not null)
        {
            float length = (float)((width - 2) * quota.Remaining / 100);
            if (settings.VisualEffects && length > 1)
            {
                double t = EffectTime + (int)kind * .41;
                var state = g.Save();
                g.SetClip(new RectangleF(x + 1, y + 1, length, fillH), CombineMode.Intersect);
                using Brush palette = pro ? ProFill(x + 1, y + 1, length, band, crimson) : new SolidBrush(band);
                if (palette is LinearGradientBrush rainbow) rainbow.WrapMode = WrapMode.TileFlipX;
                using var lightA = LightWave(64, pro ? .48f : .22f);
                using var lightB = LightWave(91, pro ? .54f : .28f);
                for (int row = 0; row < fillH; row++)
                {
                    float v = row / (float)(fillH - 1);
                    float bend = (float)Math.Sin(v * 3.5 + t * 1.7);
                    if (palette is LinearGradientBrush gradient)
                    {
                        gradient.ResetTransform();
                        gradient.TranslateTransform(bend * Math.Min(length * .14f, 17), 0);
                    }
                    float line = y + 1 + row;
                    g.FillRectangle(palette, x + 1, line, length, 1);
                    lightA.ResetTransform();
                    lightA.TranslateTransform(x + 1 + (float)(t * 28 % 64) + bend * 13, 0);
                    lightB.ResetTransform();
                    lightB.TranslateTransform(x + 1 + (float)(t * 19 % 91) + (float)Math.Sin(v * 4.1 - t * 1.1) * 18, 0);
                    g.FillRectangle(lightA, x + 1, line, length, 1);
                    g.FillRectangle(lightB, x + 1, line, length, 1);
                }
                g.Restore(state);
            }
            else
            {
                using Brush fill = pro ? ProFill(x + 1, y + 1, length, band, crimson) : new SolidBrush(band);
                g.FillRectangle(fill, x + 1, y + 1, length, fillH);
            }
        }
        g.DrawRectangle(outline, x + 0.5f, y + 0.5f, width - 1, fillH + 1);
    }

    private static LinearGradientBrush LightWave(int period, float strength)
    {
        var brush = new LinearGradientBrush(new Rectangle(0, 0, period, 7), Color.FromArgb(0, Color.White),
            Color.FromArgb((int)(strength * 255), Color.White), 0f);
        brush.SetSigmaBellShape(.5f);
        return brush;
    }

    internal static string Countdown(DateTimeOffset? reset)
    {
        if (reset is null) return "";
        var left = reset.Value - DateTimeOffset.UtcNow;
        if (left <= TimeSpan.Zero) return Lang.T("초기화 여부 확인 중", "checking reset");
        if (left.TotalDays >= 1) return Lang.T($"{(int)left.TotalDays}일 {left.Hours}시간 후", $"in {(int)left.TotalDays}d {left.Hours}h");
        if (left.TotalHours >= 1) return Lang.T($"{(int)left.TotalHours}시간 {left.Minutes}분 후", $"in {(int)left.TotalHours}h {left.Minutes}m");
        int minutes = Math.Max(1, (int)Math.Ceiling(left.TotalMinutes));
        return Lang.T($"{minutes}분 후", $"in {minutes}m");
    }

    /// <summary>As the 3D office: "5d22h", "3h36m", "12m".</summary>
    internal static string ShortCountdown(DateTimeOffset? reset)
    {
        if (reset is null) return "";
        var left = reset.Value - DateTimeOffset.UtcNow;
        if (left <= TimeSpan.Zero) return Lang.T("확인 중", "checking");
        if (left.TotalDays >= 1) return $"{(int)left.TotalDays}d{left.Hours}h";
        if (left.TotalHours >= 1) return $"{(int)left.TotalHours}h{left.Minutes}m";
        return $"{Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))}m";
    }

    /// <summary>Narrowed rather than cut when it is too long; right-aligned unless <paramref name="end"/> is false.</summary>
    private static void DrawFitted(Graphics g, string text, Font font, Color color, RectangleF area, bool end = true)
    {
        if (text.Length == 0 || !g.IsVisible(area)) return;
        float measured = g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width;
        var state = g.Save();
        g.TranslateTransform(end ? area.Right : area.X, area.Y);
        g.ScaleTransform(Math.Min(1, (area.Width - 3) / measured), 1);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, new PointF(end ? -measured : 0, (area.Height - font.GetHeight(g)) / 2), StringFormat.GenericTypographic);
        g.Restore(state);
    }

    private static void DrawText(Graphics g, string text, Font font, Color color, RectangleF area, bool centered = false)
    {
        if (!g.IsVisible(area)) return;
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = centered ? StringAlignment.Center : StringAlignment.Near,
            LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(text, font, brush, area, format);
    }

    private PointF LogicalPoint(Point point) => new(point.X * DesignSize.Width / (float)ClientSize.Width,
        point.Y * DesignSize.Height / (float)ClientSize.Height);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (characterPress is not null) { MoveCharacterPress(PointToScreen(e.Location)); return; }
        var point = LogicalPoint(e.Location);
        bool overCharacter = HitInsideCharacter(point);
        SetCharacterHover(overCharacter);
        if (overCharacter)
        {
            Cursor = Cursors.Hand;
            hoverPart = -20;
            tooltip.SetToolTip(this, Lang.T("캐릭터 클릭: 가까이 보기", "Click the character for a close-up"));
            return;
        }
        int button = -1;
        for (int i = toolsExpanded ? 0 : 8; i <= FoldButton; i++) if (ButtonBounds(i).Contains(point)) { button = i; break; }
        var source = Panels().FirstOrDefault(p => p.Bounds.Contains((int)point.X, (int)point.Y)).Source;
        int service = source is null ? -1 : (int)source.Kind;
        int part = button >= 0 ? button + 4 : service;
        bool overIcon = !folded && Panels().Any(panel => ServiceIconBounds(panel.Bounds).Contains(point));
        Cursor = button >= 0 || overIcon ? Cursors.Hand : Cursors.SizeAll;
        // The limits in words follow the numbers while the pointer moves over them.
        string details = button >= 0 || source is null ? "" : folded ? FoldedDetails(source) : point.X < ServiceAreaWidth ? LimitDetails(source.Data) : "";
        if (part == hoverPart && details.Length == 0) return;
        hoverPart = part;
        if (button >= 0)
        {
            tooltip.SetToolTip(this, button switch
            {
                0 => TopMost ? Lang.T("최상단 고정 해제", "Stop keeping on top") : Lang.T("최상단 고정", "Keep on top"),
                1 => vertical ? Lang.T("가로 모드로 전환", "Switch to horizontal") : Lang.T("세로 모드로 전환", "Switch to vertical"),
                2 => Lang.T("캐릭터 크기 키우기", "Bigger character"),
                3 => Lang.T("종료", "Quit"),
                4 => Lang.T("트레이로 숨기기", "Hide to tray"),
                5 => Lang.T("캐릭터 크기 줄이기", "Smaller character"),
                6 => Lang.T("캐릭터 선택", "Choose character"),
                7 => Lang.T("정보", "Info"),
                FoldButton => folded ? Lang.T("숫자까지 펼치기", "Show the numbers") : Lang.T("작게 접기", "Fold to icons"),
                Office3dButton => Office3dAvailable ? Lang.T("3D 사무실 열기", "Open the 3D office") : Lang.T("3D 사무실 소개·설치", "About and install the 3D office"),
                _ => toolsExpanded ? Lang.T("버튼 목록 접기", "Hide buttons") : Lang.T("버튼 목록 펼치기", "Show buttons")
            });
            return;
        }
        string help = source is null || (!folded && point.X >= ServiceAreaWidth) ? "" : (details.Length == 0 ? "" : details + "\n") + Lang.T("아이콘 클릭: 연결 새로고침", "Click the icon to refresh");
        if (tooltip.GetToolTip(this) != help) tooltip.SetToolTip(this, help);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right) { ShowConnections(); return; }
        if (e.Button != MouseButtons.Left) return;
        var point = LogicalPoint(e.Location);
        if (HitInsideCharacter(point)) { BeginCharacterPress(PointToScreen(e.Location), fromOutside: false); return; }
        for (int i = toolsExpanded ? 0 : 8; i <= FoldButton; i++)
        {
            if (!ButtonBounds(i).Contains(point)) continue;
            switch (i) { case 0: TogglePin(); break; case 1: ToggleLayout(); break; case 2: ChangeOrangeSize(4); break; case 3: Close(); break; case 4: HideToTray(); break; case 5: ChangeOrangeSize(-4); break; case 6: characterMenu.Show(this, new Point(e.X, e.Y)); break; case 7: ShowConnections(acknowledgeUpdate: true); break; case 8: ToggleTools(); break; case Office3dButton: UseOffice3dButton(); break; case FoldButton: ToggleFold(); break; }
            return;
        }
        if (folded) { MoveFolded(e.Location, point); return; }
        foreach (var panel in Panels())
        {
            if (!ServiceIconBounds(panel.Bounds).Contains(point)) continue;
            _ = panel.Source.RefreshAsync();
            return;
        }
        MoveWindow(e.Location);
    }

    private void MoveWindow(Point point)
    {
        var screen = PointToScreen(point);
        var position = (IntPtr)unchecked((screen.Y << 16) | (screen.X & 0xffff));
        ReleaseCapture();
        SendMessage(Handle, 0xA1, (IntPtr)2, position);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (!IsDisposed) { updateLifetime.Cancel(); updateLifetime.Dispose(); }
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
            timer.Dispose(); tooltip.Dispose();
            connections?.Close();
            office3dIntro?.Close();
            outsideCharacter?.Dispose();
            snapPreview?.Dispose();
            orangeTimer.Dispose(); orangeClock.Stop(); orange.Dispose();
            trayIcon?.Dispose(); trayMenu?.Dispose(); characterMenu.Dispose();
            foreach (var icon in characterIcons) icon.Dispose();
            foreach (var source in sources) source.Changed -= RefreshDisplay;
            applicationIcon.Dispose(); fade.Dispose();
            foreach (var sheet in markSheets.Values) sheet.Dispose();
            labelFont.Dispose(); percentFont.Dispose(); valueFont.Dispose(); timeFont.Dispose(); brandFont.Dispose(); buttonFont.Dispose(); office3dFont.Dispose(); foldedFont.Dispose(); foldedSmallFont.Dispose(); planFont.Dispose(); accountFont.Dispose();
            hintFont.Dispose();
            brandFormat.Dispose();
            ClearBrandGlyphs();
        }
        base.Dispose(disposing);
    }
}
