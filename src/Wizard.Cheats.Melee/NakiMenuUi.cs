// layer: game | responsibility: NAKI Framer panel 1:1 (ss14nkpanel) — F8 show/hide
using System.Numerics;
using Content.Client.Resources;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Enums;
using Robust.Shared.Input;
using Robust.Shared.IoC;
using Robust.Shared.Maths;
using Wizard.Cheats.Melee.Seams;

namespace Wizard.Cheats.Melee;

/// <summary>1:1 with https://ss14nkpanel.framer.website/ — floating draggable panel only (no full-screen wash).</summary>
internal sealed class NakiMenuUi : PanelContainer
{
    private const float PanelW = 1040f;
    private const float PanelH = 780f;
    private const float HeaderDragH = 40f;

    private static readonly Color Ink = NakiTheme.Ink;
    private static readonly Color Muted = NakiTheme.Muted;

    private readonly Dictionary<string, NakiSwitch> _switches = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Size, bool Bold), Font> _fonts = new();
    private Button? _bindBtn;
    private Button? _tabEspBtn;
    private Button? _tabMeleeBtn;
    private Button? _tabAimBtn;
    private Button? _tabBindBtn;
    private Button? _tabMoveBtn;
    private Button? _tabPatchesBtn;
    private Button? _tabPlayersBtn;
    private Control? _espPage;
    private Control? _meleePage;
    private Control? _aimPage;
    private Control? _bindPage;
    private Control? _movePage;
    private Control? _patchesPage;
    private Control? _playersPage;
    private BoxContainer? _playersListHost;
    private BoxContainer? _playersLogHost;
    private ScrollContainer? _playersScroll;
    private ScrollContainer? _logsScroll;
    private Label? _playersCountLabel;
    private int _playersSeenRev = -1;
    private Label? _zoomLevelLabel;
    private static Texture? _portraitTex;
    private bool _dragging;
    private Vector2 _dragOffset;
    private bool _placed;
    private enum NakiTab { Esp, Melee, SilentAim, Capture, Movement, Patches, Players }
    private NakiTab _tab;

    public NakiMenuUi()
    {
        Visible = false;
        MouseFilter = MouseFilterMode.Stop;
        MinSize = new Vector2(PanelW, PanelH);
        MaxSize = new Vector2(PanelW, PanelH);
        PanelOverride = NakiTheme.PanelStyle();

        var root = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 18,
        };
        root.AddChild(BuildChromeHeader());
        root.AddChild(BuildTabRow());
        root.AddChild(BuildBody());
        root.AddChild(BuildFooter());
        AddChild(root);

        ShowTab(NakiTab.Esp);
        CheatFlags.Changed += SyncFromFlags;
        SyncFromFlags();
    }

    public void SetOpen(bool open)
    {
        Visible = open;
        CheatFlags.MenuOpen = open;
        if (open)
            EnsureCenteredOnce();
        else
        {
            _dragging = false;
            CheatFlags.ListeningForTargetBind = false;
            RefreshBindButton();
        }
    }

    public void ToggleOpen() => SetOpen(!Visible);

    /// <summary>Rebuild the players tab when the session list or join log changes. Other tabs stay put.</summary>
    public void TickPlayers()
    {
        if (!Visible || _tab != NakiTab.Players)
            return;
        if (_playersSeenRev == PlayerListStore.Revision)
            return;
        RefreshPlayersPage();
    }

    private void EnsureCenteredOnce()
    {
        if (_placed || Parent is null)
            return;
        var parentSize = Parent.Size;
        if (parentSize.X < 1f || parentSize.Y < 1f)
            return;
        var pos = new Vector2(
            MathF.Max(0f, (parentSize.X - PanelW) * 0.5f),
            MathF.Max(0f, (parentSize.Y - PanelH) * 0.5f));
        LayoutContainer.SetPosition(this, pos);
        _placed = true;
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.UIClick)
            return;
        // Drag from top chrome strip (like a Windows title bar).
        if (args.RelativePosition.Y > HeaderDragH)
            return;
        _dragging = true;
        _dragOffset = args.PointerLocation.Position / UIScale - Position;
        args.Handle();
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Function != EngineKeyFunctions.UIClick)
            return;
        _dragging = false;
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        if (!_dragging || Parent is null)
            return;
        var global = Vector2.Clamp(args.GlobalPosition, Vector2.Zero, Parent.Size);
        var next = global - _dragOffset;
        next = Vector2.Clamp(next, Vector2.Zero, Parent.Size - new Vector2(PanelW, PanelH));
        LayoutContainer.SetPosition(this, next);
    }

    /// <summary>Top chrome: NAKI · version — also the drag handle.</summary>
    private Control BuildChromeHeader()
    {
        var row = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 12,
            MinHeight = 28,
            MouseFilter = MouseFilterMode.Ignore,
        };
        var brand = MakeLabel("NAKI", 22, Ink, bold: true);
        brand.HorizontalExpand = true;
        brand.MouseFilter = MouseFilterMode.Ignore;
        row.AddChild(brand);
        var ver = MakeLabel("НЕОФИЦИАЛЬНОЕ МЕМ-МЕНЮ / V. 1.0", 12, Muted);
        ver.HorizontalAlignment = HAlignment.Right;
        ver.VerticalAlignment = VAlignment.Center;
        ver.MouseFilter = MouseFilterMode.Ignore;
        row.AddChild(ver);
        return row;
    }

    private Control BuildTabRow()
    {
        var row = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 10,
            MinHeight = 36,
        };

        _tabEspBtn = MakeTabButton("esp", () => ShowTab(NakiTab.Esp));
        _tabMeleeBtn = MakeTabButton("мили", () => ShowTab(NakiTab.Melee));
        _tabAimBtn = MakeTabButton("Silent Aim", () => ShowTab(NakiTab.SilentAim));
        _tabBindBtn = MakeTabButton("Захват", () => ShowTab(NakiTab.Capture));
        _tabMoveBtn = MakeTabButton("мувмент", () => ShowTab(NakiTab.Movement));
        _tabPatchesBtn = MakeTabButton("патчи", () => ShowTab(NakiTab.Patches));
        _tabPlayersBtn = MakeTabButton("игроки", () => ShowTab(NakiTab.Players));
        row.AddChild(_tabEspBtn);
        row.AddChild(_tabMeleeBtn);
        row.AddChild(_tabAimBtn);
        row.AddChild(_tabBindBtn);
        row.AddChild(_tabMoveBtn);
        row.AddChild(_tabPatchesBtn);
        row.AddChild(_tabPlayersBtn);
        return row;
    }

    private Button MakeTabButton(string text, Action onPress)
    {
        var btn = new Button
        {
            Text = text,
            MinHeight = 34,
            MinWidth = 88,
            TextAlign = Label.AlignMode.Center,
            StyleBoxOverride = NakiTheme.BindButtonStyle(),
        };
        btn.Label.FontColorOverride = Ink;
        btn.OnPressed += _ => onPress();
        return btn;
    }

    private void ShowTab(NakiTab tab)
    {
        _tab = tab;
        if (_espPage is not null)
            _espPage.Visible = tab == NakiTab.Esp;
        if (_meleePage is not null)
            _meleePage.Visible = tab == NakiTab.Melee;
        if (_aimPage is not null)
            _aimPage.Visible = tab == NakiTab.SilentAim;
        if (_bindPage is not null)
            _bindPage.Visible = tab == NakiTab.Capture;
        if (_movePage is not null)
            _movePage.Visible = tab == NakiTab.Movement;
        if (_patchesPage is not null)
            _patchesPage.Visible = tab == NakiTab.Patches;
        if (_playersPage is not null)
            _playersPage.Visible = tab == NakiTab.Players;
        if (tab == NakiTab.Players)
            RefreshPlayersPage();
        StyleTabButton(_tabEspBtn, tab == NakiTab.Esp);
        StyleTabButton(_tabMeleeBtn, tab == NakiTab.Melee);
        StyleTabButton(_tabAimBtn, tab == NakiTab.SilentAim);
        StyleTabButton(_tabBindBtn, tab == NakiTab.Capture);
        StyleTabButton(_tabMoveBtn, tab == NakiTab.Movement);
        StyleTabButton(_tabPatchesBtn, tab == NakiTab.Patches);
        StyleTabButton(_tabPlayersBtn, tab == NakiTab.Players);
    }

    private void StyleTabButton(Button? btn, bool active)
    {
        if (btn is null)
            return;
        btn.StyleBoxOverride = active ? NakiTheme.TabActiveStyle() : NakiTheme.TabIdleStyle();
        btn.Label.FontColorOverride = active ? Ink : Muted;
    }

    private Control BuildBody()
    {
        var stack = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            VerticalExpand = true,
            HorizontalExpand = true,
        };

        _espPage = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 32,
            VerticalExpand = true,
            HorizontalExpand = true,
        };
        _espPage.AddChild(BuildSidebar());
        _espPage.AddChild(BuildEspMain());

        _meleePage = BuildMeleePage();
        _meleePage.Visible = false;
        _aimPage = BuildSilentAimPage();
        _aimPage.Visible = false;
        _bindPage = BuildCapturePage();
        _bindPage.Visible = false;
        _movePage = BuildMovementPage();
        _movePage.Visible = false;
        _patchesPage = BuildPatchesPage();
        _patchesPage.Visible = false;
        _playersPage = BuildPlayersPage();
        _playersPage.Visible = false;

        stack.AddChild(_espPage);
        stack.AddChild(_meleePage);
        stack.AddChild(_aimPage);
        stack.AddChild(_bindPage);
        stack.AddChild(_movePage);
        stack.AddChild(_patchesPage);
        stack.AddChild(_playersPage);
        return stack;
    }

    private Control BuildSilentAimPage()
    {
        var col = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 14,
            HorizontalExpand = true,
            VerticalExpand = true,
        };
        col.AddChild(MakeLabel("ОРУЖИЕ В РУКЕ → SILENT", 12, Muted));
        col.AddChild(MakeLabel("Silent Aim", 40, Ink, bold: true));
        col.AddChild(MakeLabel("Магнит пуль к захвату. Всегда silent — тело не крутит.", 15, Muted));

        var card = new PanelContainer
        {
            HorizontalExpand = true,
            VerticalExpand = true,
            PanelOverride = NakiTheme.CardStyle(),
        };
        var inner = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 10,
        };

        inner.AddChild(MasterRow(
            "silentAim",
            "silent aim",
            "Мастер (F11) — пушка в руке",
            () => CheatFlags.SilentAim,
            MeleeHost.SetSilentAimMaster));

        inner.AddChild(SubRow(
            "autofire",
            "автоогонь",
            () => CheatFlags.AutoFire,
            v =>
            {
                CheatFlags.AutoFire = v;
                CheatConfigStore.SaveMasters();
            }));

        inner.AddChild(SubRow(
            "faceTarget",
            "face target → голова",
            () => CheatFlags.FaceTarget,
            v =>
            {
                CheatFlags.FaceTarget = v;
                CheatConfigStore.SaveMasters();
            }));

        inner.AddChild(SubRow(
            "collateral",
            "сопут. ущерб",
            () => CheatFlags.AllowCollateral,
            v =>
            {
                CheatFlags.AllowCollateral = v;
                CheatConfigStore.SaveMasters();
            }));

        card.AddChild(inner);
        col.AddChild(card);
        return col;
    }

    private Control BuildCapturePage()
    {
        var col = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 14,
            HorizontalExpand = true,
            VerticalExpand = true,
        };
        col.AddChild(MakeLabel("ОБЩИЙ ЗАХВАТ", 12, Muted));
        col.AddChild(MakeLabel("Захват цели", 40, Ink, bold: true));
        col.AddChild(MakeLabel("Один бинд для мили-аима и silent aim. Дальше решает оружие в руке.", 15, Muted));

        var card = new PanelContainer
        {
            HorizontalExpand = true,
            PanelOverride = NakiTheme.CardStyle(),
        };
        var inner = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 10,
        };
        inner.AddChild(MakeLabel("Бинд захвата", 15, Ink));
        _bindBtn = new Button
        {
            Text = BindButtonText(),
            MinHeight = 42,
            HorizontalExpand = true,
            TextAlign = Label.AlignMode.Center,
            StyleBoxOverride = NakiTheme.BindButtonStyle(),
        };
        _bindBtn.Label.FontColorOverride = Ink;
        _bindBtn.OnPressed += _ =>
        {
            CheatFlags.ListeningForTargetBind = !CheatFlags.ListeningForTargetBind;
            RefreshBindButton();
            if (CheatFlags.ListeningForTargetBind)
                MeleeHost.Log("naki: press a key/mouse for capture bind…");
        };
        inner.AddChild(_bindBtn);
        card.AddChild(inner);
        col.AddChild(card);
        return col;
    }

    private Control BuildSidebar()
    {
        var col = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 12,
            MinWidth = 280,
            MaxWidth = 280,
        };

        col.AddChild(BuildPortrait());
        col.AddChild(MakeLabel("Майкл Наки", 22, Ink, bold: true));
        col.AddChild(MakeLabel("Всё под контролем. Почти.", 15, Ink));

        var quote = new PanelContainer
        {
            HorizontalExpand = true,
            PanelOverride = NakiTheme.QuoteStyle(),
        };
        var qCol = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 6,
        };
        qCol.AddChild(MakeLabel("Вижу. Знаю. Комментирую.", 15, Ink, bold: true));
        qCol.AddChild(MakeLabel(
            "Фанатский интерфейс. Не связан с Майклом Наки и не подключён к игре.",
            12,
            Ink));
        quote.AddChild(qCol);
        col.AddChild(quote);
        return col;
    }

    private Control BuildPortrait()
    {
        _portraitTex ??= TryLoadPortrait();
        if (_portraitTex is not null)
        {
            return new TextureRect
            {
                Texture = _portraitTex,
                Stretch = TextureRect.StretchMode.KeepAspectCentered,
                MinSize = new Vector2(280, 300),
                MaxSize = new Vector2(280, 300),
                HorizontalAlignment = HAlignment.Left,
            };
        }

        // Fallback lime plate if PNG missing.
        return new PanelContainer
        {
            MinSize = new Vector2(280, 300),
            MaxSize = new Vector2(280, 300),
            PanelOverride = new StyleBoxFlat { BackgroundColor = NakiTheme.CardBg, BorderColor = NakiTheme.Line, BorderThickness = new Thickness(1) },
        };
    }

    private Control BuildEspMain()
    {
        var col = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 14,
            HorizontalExpand = true,
            VerticalExpand = true,
        };
        col.AddChild(MakeLabel("ТВОЙ ОБЗОР — ТВОИ ПРАВИЛА", 12, Muted));
        col.AddChild(MakeLabel("esp", 40, Ink, bold: true));
        col.AddChild(MakeLabel("esp, esp+, eyes / ice+. Мили, захват, мувмент, патчи — свои вкладки.", 15, Muted));
        col.AddChild(BuildEspCards());
        return col;
    }

    private Control BuildEspCards()
    {
        var grid = new GridContainer
        {
            Columns = 2,
            HSeparationOverride = 16,
            VSeparationOverride = 16,
            HorizontalExpand = true,
            VerticalExpand = true,
        };

        grid.AddChild(FeatureCard(
            masterId: "esp",
            title: "esp",
            subtitle: "Базовый обзор",
            masterGet: () => CheatFlags.Esp,
            masterSet: v =>
            {
                CheatFlags.Esp = v;
                MeleeHost.ApplyEspFlag(v);
            },
            rows:
            [
                ("nick", "ник", () => CheatFlags.Nick, v => CheatFlags.Nick = v),
                ("ckey", "сикей", () => CheatFlags.Ckey, v => CheatFlags.Ckey = v),
                ("ip", "ip", () => CheatFlags.Ip, v => CheatFlags.Ip = v),
            ]));

        grid.AddChild(FeatureCard(
            masterId: "espPlus",
            title: "esp+",
            subtitle: "Чуть больше информации",
            masterGet: () => CheatFlags.EspPlus,
            masterSet: v =>
            {
                CheatFlags.EspPlus = v;
                MeleeHost.ApplyEspPlusFlag(v);
            },
            rows:
            [
                ("food", "еда/вода", () => CheatFlags.FoodWater, v =>
                {
                    CheatFlags.FoodWater = v;
                    EspVisorHud.Apply();
                }),
            ]));

        grid.AddChild(FeatureCard(
            masterId: "eyes",
            title: "eyes",
            subtitle: "Смотри шире",
            masterGet: () => CheatFlags.Eyes,
            masterSet: v =>
            {
                CheatFlags.Eyes = v;
                if (!v)
                    CheatFlags.Ice = false; // eyes+ only meaningful with eyes
                MeleeHost.ApplyEyesFlags();
            },
            rows:
            [
                ("ice", "ice+ / eyes+", () => CheatFlags.Ice, v =>
                {
                    CheatFlags.Ice = v;
                    if (v)
                        CheatFlags.Eyes = true; // ice+ implies eyes
                    MeleeHost.ApplyEyesFlags();
                }),
            ]));

        return grid;
    }

    private Control BuildMeleePage()
    {
        var col = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 14,
            HorizontalExpand = true,
            VerticalExpand = true,
        };
        col.AddChild(MakeLabel("МИЛИ В РУКЕ → AIM", 12, Muted));
        col.AddChild(MakeLabel("мили", 40, Ink, bold: true));
        col.AddChild(MakeLabel("Авто-удары по захвату. Пушка → вкладка Silent Aim.", 15, Muted));

        var card = new PanelContainer
        {
            HorizontalExpand = true,
            VerticalExpand = true,
            PanelOverride = NakiTheme.CardStyle(),
        };
        var inner = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 10,
        };
        inner.AddChild(MasterRow(
            "melee",
            "мили",
            "Melee aim — мили в руке (F10)",
            () => CheatFlags.Melee,
            MeleeHost.SetMeleeMaster));
        inner.AddChild(MakeLabel("Захват цели — вкладка «Захват».", 12, Muted));
        inner.AddChild(MakeLabel(
            ForkCaps.Available("goob-martial")
                ? "Боевые искусства: авто-комбо на Goob/Reserve (soft-fail на Vanilla)."
                : "Боевые искусства: на этом клиенте нет Goob martial — обычные удары.",
            12,
            Muted));
        card.AddChild(inner);
        col.AddChild(card);
        return col;
    }

    private Control BuildMovementPage()
    {
        var col = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 14,
            HorizontalExpand = true,
            VerticalExpand = true,
        };
        col.AddChild(MakeLabel("ДВИЖЕНИЕ + HUD", 12, Muted));
        col.AddChild(MakeLabel("мувмент", 40, Ink, bold: true));
        col.AddChild(MakeLabel("Церберус-поведение: анти мыло, афк, зум, info. Патчи — соседняя вкладка.", 15, Muted));

        var grid = new GridContainer
        {
            Columns = 2,
            HSeparationOverride = 16,
            VSeparationOverride = 16,
            HorizontalExpand = true,
            VerticalExpand = true,
        };

        grid.AddChild(FeatureCard(
            "antiSoap",
            "анти мыло",
            ForkCapsLabel("anti-soap", "Walk на мыле (edge)"),
            () => CheatFlags.AntiSoap,
            MeleeHost.SetAntiSoap,
            []));

        grid.AddChild(FeatureCard(
            "antiAfk",
            "анти афк",
            "Редкий импульс шага",
            () => CheatFlags.AntiAfk,
            v =>
            {
                CheatFlags.AntiAfk = v;
                CheatConfigStore.SaveMasters();
            },
            []));

        grid.AddChild(BuildZoomCard());

        grid.AddChild(FeatureCard(
            "infoHud",
            "info hud",
            "FPS / Ping / Online / Coords / TPS",
            () => CheatFlags.InfoHud,
            v => { CheatFlags.InfoHud = v; CheatConfigStore.SaveMasters(); },
            [
                ("infoFps", "fps", () => CheatFlags.InfoFps, v => CheatFlags.InfoFps = v),
                ("infoPing", "ping", () => CheatFlags.InfoPing, v => CheatFlags.InfoPing = v),
                ("infoOnline", "online", () => CheatFlags.InfoOnline, v => CheatFlags.InfoOnline = v),
                ("infoCoords", "coords", () => CheatFlags.InfoCoords, v => CheatFlags.InfoCoords = v),
                ("infoTps", "tps", () => CheatFlags.InfoTps, v => CheatFlags.InfoTps = v),
            ]));

        col.AddChild(grid);
        return col;
    }

    private Control BuildPatchesPage()
    {
        var col = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 14,
            HorizontalExpand = true,
            VerticalExpand = true,
        };
        col.AddChild(MakeLabel("ВИЗУАЛЬНЫЕ ПАТЧИ", 12, Muted));
        col.AddChild(MakeLabel("патчи", 40, Ink, bold: true));
        col.AddChild(MakeLabel("Как у Церберуса. Нет типа на форке → soft-fail, остальное живёт.", 15, Muted));

        var grid = new GridContainer
        {
            Columns = 2,
            HSeparationOverride = 16,
            VSeparationOverride = 16,
            HorizontalExpand = true,
            VerticalExpand = true,
        };

        grid.AddChild(FeatureCard(
            "noClyde",
            "без клайда",
            ForkCapsLabel("no-clyde", "Без occlusion walls"),
            () => CheatFlags.NoClyde,
            v => { CheatFlags.NoClyde = v; CheatConfigStore.SaveMasters(); },
            []));

        grid.AddChild(FeatureCard(
            "noSmoke",
            "без дыма",
            ForkCapsLabel("no-smoke", "Глушить smoke visuals"),
            () => CheatFlags.NoSmoke,
            v => { CheatFlags.NoSmoke = v; CheatConfigStore.SaveMasters(); },
            []));

        grid.AddChild(FeatureCard(
            "noOverlays",
            "убрать эффекты",
            "DamageOverlay off",
            () => CheatFlags.NoOverlays,
            v => { CheatFlags.NoOverlays = v; CheatConfigStore.SaveMasters(); },
            []));

        grid.AddChild(FeatureCard(
            "noRecoil",
            "камера без отдачи",
            ForkCapsLabel("no-recoil", "KickCamera skip"),
            () => CheatFlags.NoRecoil,
            v => { CheatFlags.NoRecoil = v; CheatConfigStore.SaveMasters(); },
            []));

        col.AddChild(grid);
        return col;
    }

    private PanelContainer BuildZoomCard()
    {
        var card = new PanelContainer
        {
            MinSize = new Vector2(300, 200),
            HorizontalExpand = true,
            VerticalExpand = true,
            PanelOverride = NakiTheme.CardStyle(),
        };
        var col = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 10,
        };
        col.AddChild(MasterRow(
            "zoomEnabled",
            "увеличение",
            ForkCapsLabel("eye-zoom", "Eye.Zoom — может быть видно на скрине"),
            () => CheatFlags.ZoomEnabled,
            v =>
            {
                CheatFlags.ZoomEnabled = v;
                if (!v)
                    CheatFlags.Zoom = 1f;
                else if (CheatFlags.Zoom < 1.01f)
                    CheatFlags.Zoom = 2f;
                RefreshZoomLabel();
                CheatConfigStore.SaveMasters();
                EyeZoom.Tick();
            }));

        var stepper = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 10,
            MinHeight = 36,
        };
        var minus = new Button { Text = "−", MinWidth = 44, MinHeight = 32 };
        minus.OnPressed += _ => NudgeZoom(-0.5f);
        var plus = new Button { Text = "+", MinWidth = 44, MinHeight = 32 };
        plus.OnPressed += _ => NudgeZoom(0.5f);
        _zoomLevelLabel = MakeLabel(ZoomLabelText(), 15, Ink, bold: true);
        _zoomLevelLabel.HorizontalExpand = true;
        _zoomLevelLabel.HorizontalAlignment = HAlignment.Center;
        _zoomLevelLabel.VerticalAlignment = VAlignment.Center;
        stepper.AddChild(minus);
        stepper.AddChild(_zoomLevelLabel);
        stepper.AddChild(plus);
        col.AddChild(stepper);
        col.AddChild(MakeLabel("Шаг 0.5 · диапазон 0.5–8 (больше = дальше камера).", 12, Muted));
        card.AddChild(col);
        return card;
    }

    private void NudgeZoom(float delta)
    {
        if (!CheatFlags.ZoomEnabled)
        {
            CheatFlags.ZoomEnabled = true;
            SetSwitch("zoomEnabled", true);
        }

        CheatFlags.Zoom = Math.Clamp(CheatFlags.Zoom + delta, 0.5f, 8f);
        RefreshZoomLabel();
        CheatConfigStore.SaveMasters();
        EyeZoom.Tick();
        MeleeHost.Log($"naki: zoom={CheatFlags.Zoom:0.#}");
    }

    private void RefreshZoomLabel()
    {
        if (_zoomLevelLabel is not null)
            _zoomLevelLabel.Text = ZoomLabelText();
    }

    private static string ZoomLabelText() =>
        CheatFlags.ZoomEnabled ? $"{CheatFlags.Zoom:0.#}×" : "off";

    private static string ForkCapsLabel(string id, string ok) =>
        Seams.ForkCaps.Available(id) ? ok : $"{ok} (нет на этом билде)";

    private Control BuildPlayersPage()
    {
        var col = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 10,
            HorizontalExpand = true,
            VerticalExpand = true,
            RectClipContent = true,
        };
        col.AddChild(MakeLabel("СЕССИЯ", 12, Muted));
        col.AddChild(MakeLabel("игроки", 40, Ink, bold: true));
        col.AddChild(MakeLabel("Список / логи / друзья / priority.", 15, Muted));

        var split = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 16,
            HorizontalExpand = true,
            VerticalExpand = true,
            MinHeight = 220,
            RectClipContent = true,
        };

        var left = new PanelContainer
        {
            HorizontalExpand = true,
            VerticalExpand = true,
            MinWidth = 280,
            RectClipContent = true,
            PanelOverride = NakiTheme.CardStyle(),
        };
        var leftCol = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 6,
            HorizontalExpand = true,
            VerticalExpand = true,
        };
        _playersCountLabel = MakeLabel("Онлайн", 15, Ink, bold: true);
        leftCol.AddChild(_playersCountLabel);
        _playersListHost = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 4,
            HorizontalExpand = true,
        };
        _playersScroll = new ScrollContainer
        {
            HorizontalExpand = true,
            VerticalExpand = true,
            MinHeight = 160,
            HScrollEnabled = false,
            RectClipContent = true,
        };
        _playersScroll.AddChild(_playersListHost);
        leftCol.AddChild(_playersScroll);
        left.AddChild(leftCol);

        var right = new PanelContainer
        {
            HorizontalExpand = true,
            VerticalExpand = true,
            MinWidth = 240,
            RectClipContent = true,
            PanelOverride = NakiTheme.CardStyle(),
        };
        var rightCol = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 4,
            HorizontalExpand = true,
            VerticalExpand = true,
        };
        rightCol.AddChild(MakeLabel("Логи", 15, Ink, bold: true));
        _playersLogHost = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 4,
            HorizontalExpand = true,
        };
        _logsScroll = new ScrollContainer
        {
            HorizontalExpand = true,
            VerticalExpand = true,
            MinHeight = 160,
            HScrollEnabled = false,
            RectClipContent = true,
        };
        _logsScroll.AddChild(_playersLogHost);
        rightCol.AddChild(_logsScroll);
        right.AddChild(rightCol);

        split.AddChild(left);
        split.AddChild(right);
        col.AddChild(split);
        RefreshPlayersPage();
        return col;
    }

    private void RefreshPlayersPage()
    {
        if (_playersListHost is null || _playersLogHost is null)
            return;

        var listScroll = _playersScroll?.VScroll ?? 0f;
        var logScroll = _logsScroll?.VScroll ?? 0f;

        _playersListHost.RemoveAllChildren();
        var snap = PlayerListStore.Snapshot();
        if (_playersCountLabel is not null)
            _playersCountLabel.Text = snap.Count == 0 ? "Онлайн · пусто" : $"Онлайн · {snap.Count}";

        if (snap.Count == 0)
        {
            var empty = MakeLabel("пусто — зайди в раунд", 12, Muted);
            empty.ClipText = true;
            _playersListHost.AddChild(empty);
        }
        else
        {
            foreach (var row in snap.Take(80))
            {
                var ckey = row.Ckey;
                var line = new BoxContainer
                {
                    Orientation = BoxContainer.LayoutOrientation.Horizontal,
                    SeparationOverride = 8,
                    MinHeight = 32,
                    HorizontalExpand = true,
                };
                var name = row.Name is "—" or "?" or "" ? ckey : $"{ckey}  {row.Name}";
                if (row.Status != SessionStatus.InGame)
                    name += $"  {row.Status}";
                var label = MakeLabel(NakiTheme.Truncate(name, 12, 220f), 12, Ink);
                label.ClipText = true;
                label.HorizontalExpand = true;
                label.MinSize = new Vector2(0f, 28f);
                label.VerticalAlignment = VAlignment.Center;
                line.RectClipContent = true;
                line.AddChild(label);

                var friendOn = PlayerListStore.Friends.Contains(ckey);
                var friend = MakePlayerButton(friendOn ? "друг✓" : "друг", friendOn);
                friend.OnPressed += _ =>
                {
                    PlayerListStore.ToggleFriend(ckey);
                    RefreshPlayersPage();
                    MeleeHost.Log($"naki: friend {ckey}");
                };
                var prioOn = PlayerListStore.Priority.Contains(ckey);
                var prio = MakePlayerButton(prioOn ? "prio✓" : "prio", prioOn);
                prio.OnPressed += _ =>
                {
                    PlayerListStore.TogglePriority(ckey);
                    RefreshPlayersPage();
                    MeleeHost.Log($"naki: priority {ckey}");
                };
                line.AddChild(friend);
                line.AddChild(prio);
                _playersListHost.AddChild(line);
            }
        }

        _playersLogHost.RemoveAllChildren();
        var logs = PlayerListStore.Logs;
        if (logs.Count == 0)
        {
            var emptyLog = MakeLabel("логов пока нет", 11, Muted);
            emptyLog.ClipText = true;
            _playersLogHost.AddChild(emptyLog);
        }
        else
        {
            foreach (var line in logs.Take(40))
            {
                var label = MakeLabel(NakiTheme.Truncate(line, 11, 220f), 11, Muted);
                label.ClipText = true;
                label.HorizontalExpand = true;
                label.MinSize = new Vector2(0f, 16f);
                _playersLogHost.AddChild(label);
            }
        }

        if (_playersScroll is not null)
            _playersScroll.VScroll = listScroll;
        if (_logsScroll is not null)
            _logsScroll.VScroll = logScroll;
        _playersSeenRev = PlayerListStore.Revision;
    }

    private Button MakePlayerButton(string text, bool on)
    {
        var button = new Button
        {
            Text = text,
            MinWidth = 72,
            MinHeight = 28,
            HorizontalExpand = false,
            TextAlign = Label.AlignMode.Center,
            StyleBoxOverride = NakiTheme.PlayerButtonStyle(on),
        };
        button.Label.FontColorOverride = on ? NakiTheme.Bg : Ink;
        return button;
    }

    private PanelContainer FeatureCard(
        string masterId,
        string title,
        string subtitle,
        Func<bool> masterGet,
        Action<bool> masterSet,
        (string id, string label, Func<bool> get, Action<bool> set)[] rows)
    {
        var card = new PanelContainer
        {
            MinSize = new Vector2(300, 200),
            HorizontalExpand = true,
            VerticalExpand = true,
            PanelOverride = NakiTheme.CardStyle(),
        };
        var col = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 10,
        };
        col.AddChild(MasterRow(masterId, title, subtitle, masterGet, masterSet));
        foreach (var row in rows)
            col.AddChild(SubRow(row.id, row.label, row.get, row.set));
        card.AddChild(col);
        return card;
    }

    /// <summary>Title + subtitle left, master switch right (Framer card header).</summary>
    private Control MasterRow(string id, string title, string subtitle, Func<bool> get, Action<bool> set)
    {
        var row = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 12,
            MinHeight = 48,
        };
        var text = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 2,
            HorizontalExpand = true,
        };
        text.AddChild(MakeLabel(title, 22, Ink, bold: true));
        text.AddChild(MakeLabel(subtitle, 12, Muted));
        row.AddChild(text);

        var sw = MakeSwitch(id, get, set, title);
        sw.VerticalAlignment = VAlignment.Center;
        row.AddChild(sw);
        return row;
    }

    private Control SubRow(string id, string label, Func<bool> get, Action<bool> set)
    {
        var row = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 10,
            MinHeight = 32,
        };
        var text = MakeLabel(label, 15, Ink);
        text.HorizontalExpand = true;
        text.VerticalAlignment = VAlignment.Center;
        row.AddChild(text);
        var sw = MakeSwitch(id, get, set, label);
        sw.VerticalAlignment = VAlignment.Center;
        row.AddChild(sw);
        return row;
    }

    private NakiSwitch MakeSwitch(string id, Func<bool> get, Action<bool> set, string logName)
    {
        var sw = new NakiSwitch { Pressed = get() };
        sw.OnToggled += on =>
        {
            set(on);
            CheatFlags.Notify();
            MeleeHost.Log($"naki: {logName}={(on ? "on" : "off")}");
        };
        _switches[id] = sw;
        return sw;
    }

    private Control BuildFooter()
    {
        var row = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 12,
            MinHeight = 20,
        };
        var left = MakeLabel("ТОЛЬКО ИНТЕРФЕЙС. НИКАКОЙ МАГИИ.", 12, Muted);
        left.HorizontalExpand = true;
        row.AddChild(left);
        row.AddChild(MakeLabel("NAKI EDITION", 12, Muted));
        return row;
    }

    private void SyncFromFlags()
    {
        SetSwitch("esp", CheatFlags.Esp);
        SetSwitch("nick", CheatFlags.Nick);
        SetSwitch("ckey", CheatFlags.Ckey);
        SetSwitch("ip", CheatFlags.Ip);
        SetSwitch("espPlus", CheatFlags.EspPlus);
        SetSwitch("food", CheatFlags.FoodWater);
        SetSwitch("eyes", CheatFlags.Eyes);
        SetSwitch("ice", CheatFlags.Ice);
        SetSwitch("melee", CheatFlags.Melee);
        SetSwitch("silentAim", CheatFlags.SilentAim);
        SetSwitch("autofire", CheatFlags.AutoFire);
        SetSwitch("faceTarget", CheatFlags.FaceTarget);
        SetSwitch("collateral", CheatFlags.AllowCollateral);
        SetSwitch("antiSoap", CheatFlags.AntiSoap);
        SetSwitch("antiAfk", CheatFlags.AntiAfk);
        SetSwitch("noClyde", CheatFlags.NoClyde);
        SetSwitch("noSmoke", CheatFlags.NoSmoke);
        SetSwitch("noOverlays", CheatFlags.NoOverlays);
        SetSwitch("noRecoil", CheatFlags.NoRecoil);
        SetSwitch("infoHud", CheatFlags.InfoHud);
        SetSwitch("infoFps", CheatFlags.InfoFps);
        SetSwitch("infoPing", CheatFlags.InfoPing);
        SetSwitch("infoOnline", CheatFlags.InfoOnline);
        SetSwitch("infoCoords", CheatFlags.InfoCoords);
        SetSwitch("infoTps", CheatFlags.InfoTps);
        SetSwitch("zoomEnabled", CheatFlags.ZoomEnabled);
        RefreshZoomLabel();
        RefreshBindButton();
    }

    private void SetSwitch(string id, bool on)
    {
        if (_switches.TryGetValue(id, out var sw))
            sw.SetPressedSilent(on);
    }

    public void RefreshBindButton()
    {
        if (_bindBtn is not null)
            _bindBtn.Text = BindButtonText();
    }

    private static string BindButtonText() =>
        CheatFlags.ListeningForTargetBind
            ? "Нажми клавишу…"
            : $"{CheatFlags.TargetBindLabel} · изменить бинд";

    private Label MakeLabel(string text, int size, Color color, bool bold = false)
    {
        var label = new Label { Text = text, FontColorOverride = color };
        if (IoCManager.Instance is null)
            return label;

        var cache = IoCManager.Resolve<IResourceCache>();
        var key = (size, bold);
        if (!_fonts.TryGetValue(key, out var font))
        {
            var path = bold
                ? "/Fonts/NotoSans/NotoSans-Bold.ttf"
                : "/Fonts/NotoSans/NotoSans-Regular.ttf";
            font = cache.GetFont(path, size);
            _fonts[key] = font;
        }

        label.FontOverride = font;
        return label;
    }

    private static Texture? TryLoadPortrait()
    {
        try
        {
            var clyde = IoCManager.Resolve<IClyde>();
            var asm = typeof(NakiMenuUi).Assembly;
            using var embedded = asm.GetManifestResourceStream("Wizard.Cheats.Melee.naki-portrait.png");
            if (embedded is not null)
                return clyde.LoadTextureFromPNGStream(embedded, "naki-portrait");

            var beside = Path.Combine(Path.GetDirectoryName(asm.Location) ?? "", "naki-portrait.png");
            if (File.Exists(beside))
            {
                using var fs = File.OpenRead(beside);
                return clyde.LoadTextureFromPNGStream(fs, "naki-portrait");
            }
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("naki-portrait", ex);
        }

        return null;
    }

    public static NakiMenuUi Mount()
    {
        var ui = IoCManager.Resolve<IUserInterfaceManager>();
        var menu = new NakiMenuUi();
        // Only the panel — no full-screen wash so the game stays visible.
        ui.PopupRoot.AddChild(menu);
        return menu;
    }
}

/// <summary>Framer pill: 46×26, lime track, black knob.</summary>
internal sealed class NakiSwitch : LayoutContainer
{
    private readonly PanelContainer _track;
    private readonly PanelContainer _knob;
    private bool _pressed;

    public bool Pressed
    {
        get => _pressed;
        set => SetPressed(value, notify: true);
    }

    public event Action<bool>? OnToggled;

    public NakiSwitch()
    {
        MinSize = new Vector2(46, 26);
        MaxSize = new Vector2(46, 26);
        MouseFilter = MouseFilterMode.Stop;

        _track = new PanelContainer
        {
            MouseFilter = MouseFilterMode.Ignore,
            PanelOverride = new StyleBoxFlat { BackgroundColor = NakiTheme.CardBg, BorderColor = NakiTheme.Line, BorderThickness = new Thickness(1) },
        };
        AddChild(_track);
        SetAnchorPreset(_track, LayoutPreset.Wide);

        _knob = new PanelContainer
        {
            MinSize = new Vector2(20, 20),
            MaxSize = new Vector2(20, 20),
            MouseFilter = MouseFilterMode.Ignore,
            PanelOverride = new StyleBoxFlat { BackgroundColor = NakiTheme.Ink },
        };
        AddChild(_knob);
        PlaceKnob(on: false);

        OnKeyBindDown += args =>
        {
            if (args.Function != EngineKeyFunctions.UIClick)
                return;
            SetPressed(!_pressed, notify: true);
            args.Handle();
        };
    }

    public void SetPressedSilent(bool on) => SetPressed(on, notify: false);

    private void SetPressed(bool on, bool notify)
    {
        _pressed = on;
        _track.PanelOverride = new StyleBoxFlat
        {
            BackgroundColor = on ? NakiTheme.StatusOn : NakiTheme.CardBg,
            BorderColor = on ? NakiTheme.StatusOn : NakiTheme.Line,
            BorderThickness = new Thickness(1),
        };
        PlaceKnob(on);
        if (notify)
            OnToggled?.Invoke(on);
    }

    private void PlaceKnob(bool on)
    {
        SetAnchorPreset(_knob, on ? LayoutPreset.CenterRight : LayoutPreset.CenterLeft);
        SetMarginLeft(_knob, on ? 0 : 3);
        SetMarginRight(_knob, on ? 3 : 0);
    }
}
