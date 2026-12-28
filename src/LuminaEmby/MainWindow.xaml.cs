using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LuminaEmby.Controls;
using LuminaEmby.Models;
using LuminaEmby.Services;
using Microsoft.Win32;

namespace LuminaEmby;

public partial class MainWindow : Window
{
    private readonly EmbyApiService _emby = new();
    private readonly MpvEngine _mpv = new();
    private MpvVideoHost? _mpvHost;
    private AppConfig _config = ConfigService.Load();
    private EmbyServerConfig? _activeServer;

    private List<EmbyLibraryView> _libraries = new();
    private string _currentViewName = "home";
    private string _previousViewBeforeDetail = "home";
    private string _currentLibraryId = "";
    private string _currentLibraryTitle = "全部媒体";
    private string _currentSearchTerm = "";
    private bool _favoritesOnly = false;

    private EmbyItem? _heroItem;
    private EmbyItem? _detailItem;
    private List<EmbyMediaSource> _detailMediaSources = new();
    private List<EmbyItem> _currentSeasonEpisodes = new();
    private int _currentEpisodeIdx = -1;

    // Active Playback Session State
    private EmbyItem? _playingItem;
    private EmbyMediaSource? _playingMediaSource;
    private string _playingSessionId = "";
    private QualityProfile _currentQuality = QualityProfile.All[0];
    private int? _selectedEmbyAudioIdx;
    private bool _isPlayerOpen = false;
    private bool _isSeeking = false;
    private bool _isFullscreen = false;
    private WindowState _prevWindowState = WindowState.Normal;
    private WindowStyle _prevWindowStyle = WindowStyle.SingleBorderWindow;
    private ResizeMode _prevResizeMode = ResizeMode.CanResize;
    private bool _suppressComboEvents = false;
    private bool _subVisible = true;
    private double _subDelay = 0.0;
    private double? _abStart;
    private double? _abEnd;
    private int _repeatCueIdx = -1;
    private List<SubtitleCue> _allCues = new();
    private DateTime _lastProgressReportUtc = DateTime.MinValue;

    private readonly DispatcherTimer _playerTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.6) };

    public MainWindow()
    {
        InitializeComponent();

        _playerTimer.Tick += PlayerTimer_Tick;
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastBanner.Visibility = Visibility.Collapsed; };

        _mpv.FileLoaded += () => Dispatcher.InvokeAsync(OnMpvFileLoaded);
        _mpv.FileEnded += () => Dispatcher.InvokeAsync(OnMpvFileEnded);

        GlobalSearchBox.TextChanged += (_, _) =>
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(GlobalSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;

        SourceInitialized += (_, _) => ApplyTheme(_config.Theme, false);
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        InitStaticControls();
        ApplyTheme(_config.Theme, false);

        if (!string.IsNullOrEmpty(_config.ActiveServerId))
        {
            _activeServer = _config.Servers.FirstOrDefault(s => s.Id == _config.ActiveServerId);
        }
        UpdateServerStatusUI();
        RenderSavedServers();
        RenderRecentLocal();

        if (_activeServer != null)
        {
            await LoadHomeAsync();
        }
        else
        {
            HomeOnboardingBanner.Visibility = Visibility.Visible;
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _playerTimer.Stop();
        _mpv.Dispose();
        _mpvHost?.Dispose();
    }

    private void InitStaticControls()
    {
        _suppressComboEvents = true;
        SettingsQualityCombo.ItemsSource = QualityProfile.All;
        DetailQualityCombo.ItemsSource = QualityProfile.All;
        PlayerQualityCombo.ItemsSource = QualityProfile.All;

        var defQ = QualityProfile.All.FirstOrDefault(q => q.Id == _config.Playback.DefaultQualityId) ?? QualityProfile.All[0];
        SettingsQualityCombo.SelectedItem = defQ;
        DetailQualityCombo.SelectedItem = defQ;
        PlayerQualityCombo.SelectedItem = defQ;
        _currentQuality = defQ;

        SettingsHwdecCheck.IsChecked = _config.Playback.HardwareDecode;
        VolumeSlider.Value = _config.Playback.Volume;
        VolumeText.Text = $"{_config.Playback.Volume}%";

        // Theme combo
        foreach (ComboBoxItem item in SettingsThemeCombo.Items)
        {
            if (item.Tag?.ToString() == _config.Theme) { SettingsThemeCombo.SelectedItem = item; break; }
        }

        // Subtitle style sliders
        SubScaleSlider.Value = _config.Subtitles.Scale;
        SubScaleValText.Text = $"{_config.Subtitles.Scale:F2}x";
        SubPosSlider.Value = _config.Subtitles.Pos;
        SubPosValText.Text = $"{_config.Subtitles.Pos}%";
        SubBorderSlider.Value = _config.Subtitles.BorderSize;
        SubBorderValText.Text = $"{_config.Subtitles.BorderSize:F1}";
        SubBackSlider.Value = _config.Subtitles.BackOpacity * 100;
        SubBackValText.Text = $"{Math.Round(_config.Subtitles.BackOpacity * 100)}%";

        foreach (ComboBoxItem item in SubCodepageCombo.Items)
        {
            if (item.Tag?.ToString() == _config.Subtitles.Codepage) { SubCodepageCombo.SelectedItem = item; break; }
        }
        foreach (ComboBoxItem item in SubAssOverrideCombo.Items)
        {
            if (item.Tag?.ToString() == _config.Subtitles.AssOverride) { SubAssOverrideCombo.SelectedItem = item; break; }
        }
        _suppressComboEvents = false;
    }

    private void ShowToast(string msg)
    {
        ToastText.Text = msg;
        ToastBanner.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // ==================== Dual Theme System (Native WinUI 3 Dark / Light / System) ====================
    private static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v == 1;
        }
        catch { }
        return false;
    }

    private void ApplyTheme(string mode, bool save = true)
    {
        _config.Theme = mode;
        bool isDark = mode == "system" ? !IsSystemLightTheme() : mode != "light";

        Application.Current.ThemeMode = isDark ? ThemeMode.Dark : ThemeMode.Light;

        var dicts = Application.Current.Resources.MergedDictionaries;
        dicts.Clear();
        dicts.Add(new ResourceDictionary
        {
            Source = new Uri(isDark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml", UriKind.Relative)
        });

        WindowBackdropHelper.Apply(this, isDark);

        ThemeDarkSegBtn.Background = isDark ? (Brush)FindResource("AccentBrush") : Brushes.Transparent;
        ThemeDarkSegBtn.Foreground = isDark ? (Brush)FindResource("AccentFgBrush") : (Brush)FindResource("TextSecondaryBrush");
        ThemeLightSegBtn.Background = !isDark ? (Brush)FindResource("AccentBrush") : Brushes.Transparent;
        ThemeLightSegBtn.Foreground = !isDark ? (Brush)FindResource("AccentFgBrush") : (Brush)FindResource("TextSecondaryBrush");

        if (save) ConfigService.Save(_config);
    }

    private void SetDarkTheme_Click(object sender, RoutedEventArgs e) => ApplyTheme("dark");
    private void SetLightTheme_Click(object sender, RoutedEventArgs e) => ApplyTheme("light");

    private void SettingsThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents) return;
        if (SettingsThemeCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string tag)
            ApplyTheme(tag);
    }

    // ==================== Navigation ====================
    private void SwitchView(string view)
    {
        if (view != "detail") _previousViewBeforeDetail = view;
        _currentViewName = view;

        ViewHome.Visibility = view == "home" ? Visibility.Visible : Visibility.Collapsed;
        ViewLibrary.Visibility = view == "library" ? Visibility.Visible : Visibility.Collapsed;
        ViewDetail.Visibility = view == "detail" ? Visibility.Visible : Visibility.Collapsed;
        ViewLocal.Visibility = view == "local" ? Visibility.Visible : Visibility.Collapsed;
        ViewSettings.Visibility = view == "settings" ? Visibility.Visible : Visibility.Collapsed;
        BackPageBtn.Visibility = view == "detail" ? Visibility.Visible : Visibility.Collapsed;

        NavHomeBtn.Tag = view == "home" ? "Active" : null;
        NavLibraryBtn.Tag = (view == "library" && !_favoritesOnly && string.IsNullOrEmpty(_currentLibraryId)) ? "Active" : null;
        NavFavoritesBtn.Tag = (view == "library" && _favoritesOnly) ? "Active" : null;
        NavLocalBtn.Tag = view == "local" ? "Active" : null;
        NavSettingsBtn.Tag = view == "settings" ? "Active" : null;

        foreach (UIElement child in SidebarLibrariesPanel.Children)
        {
            if (child is Button b)
                b.Tag = (view == "library" && !_favoritesOnly && b.CommandParameter?.ToString() == _currentLibraryId) ? "Active" : null;
        }
    }

    private async void NavHome_Click(object sender, RoutedEventArgs e)
    {
        SwitchView("home");
        if (_activeServer != null) await LoadHomeAsync();
    }

    private async void NavLibrary_Click(object sender, RoutedEventArgs e)
    {
        _currentLibraryId = "";
        _currentLibraryTitle = "全部媒体";
        _favoritesOnly = false;
        _currentSearchTerm = "";
        SwitchView("library");
        await LoadLibraryAsync();
    }

    private async void NavFavorites_Click(object sender, RoutedEventArgs e)
    {
        _currentLibraryId = "";
        _currentLibraryTitle = "我的收藏";
        _favoritesOnly = true;
        _currentSearchTerm = "";
        SwitchView("library");
        await LoadLibraryAsync();
    }

    private void NavLocal_Click(object sender, RoutedEventArgs e)
    {
        RenderRecentLocal();
        SwitchView("local");
    }

    private void NavSettings_Click(object sender, RoutedEventArgs e)
    {
        RenderSavedServers();
        SwitchView("settings");
    }

    private void ServerBadge_Click(object sender, MouseButtonEventArgs e) => NavSettings_Click(sender, e);
    private void BackFromDetail_Click(object sender, RoutedEventArgs e) => SwitchView(_previousViewBeforeDetail);

    private async void RefreshCurrentView_Click(object sender, RoutedEventArgs e)
    {
        if (_activeServer == null) { ShowToast("请先连接 Emby 服务器"); return; }
        if (_currentViewName == "home") await LoadHomeAsync();
        else if (_currentViewName == "library") await LoadLibraryAsync();
        else if (_currentViewName == "detail" && _detailItem != null) await OpenDetailAsync(_detailItem);
        ShowToast("已刷新");
    }

    private async void GlobalSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await TriggerSearchAsync();
    }

    private async void SearchBtn_Click(object sender, RoutedEventArgs e) => await TriggerSearchAsync();

    private async Task TriggerSearchAsync()
    {
        _currentSearchTerm = GlobalSearchBox.Text.Trim();
        _favoritesOnly = false;
        _currentLibraryId = "";
        _currentLibraryTitle = string.IsNullOrEmpty(_currentSearchTerm) ? "全部媒体" : $"搜索: {_currentSearchTerm}";
        SwitchView("library");
        await LoadLibraryAsync();
    }

    // ==================== Emby Data Loading & Mambo Card Builders ====================
    private void UpdateServerStatusUI()
    {
        if (_activeServer != null)
        {
            ServerStatusDot.Fill = (Brush)FindResource("SuccessBrush");
            ServerStatusText.Text = $"{_activeServer.Name} ({_activeServer.UserName})";
            HomeOnboardingBanner.Visibility = Visibility.Collapsed;
        }
        else
        {
            ServerStatusDot.Fill = (Brush)FindResource("TextMutedBrush");
            ServerStatusText.Text = "未连接 Emby";
            HomeOnboardingBanner.Visibility = Visibility.Visible;
            HomeHeroCard.Visibility = Visibility.Collapsed;
            ResumeSectionHeader.Visibility = Visibility.Collapsed;
            LatestSectionHeader.Visibility = Visibility.Collapsed;
            ResumePanel.Children.Clear();
            LatestPanel.Children.Clear();
            SidebarLibrariesPanel.Children.Clear();
            LibrariesHeaderLabel.Visibility = Visibility.Collapsed;
        }
    }

    private async Task LoadHomeAsync()
    {
        if (_activeServer == null) return;
        try
        {
            var viewsTask = _emby.GetViewsAsync(_activeServer);
            var resumeTask = _emby.GetResumeItemsAsync(_activeServer);
            var latestTask = _emby.GetLatestItemsAsync(_activeServer, "", 24);
            await Task.WhenAll(viewsTask, resumeTask, latestTask);

            _libraries = viewsTask.Result;
            RenderSidebarLibraries();

            var resume = resumeTask.Result;
            var latest = latestTask.Result;

            _heroItem = latest.FirstOrDefault() ?? resume.FirstOrDefault();
            if (_heroItem != null)
            {
                HomeHeroCard.Visibility = Visibility.Visible;
                HeroTitleText.Text = _heroItem.Name;
                HeroMetaText.Text = $"{_heroItem.DisplaySubtitle}  {_heroItem.RatingBadge}".Trim();
                HeroOverviewText.Text = string.IsNullOrWhiteSpace(_heroItem.Overview) ? "点击立即播放，体验原生 libmpv 硬解与双语字幕。" : _heroItem.Overview;
                HeroBackdropImg.Source = CreateBitmap(_heroItem.BackdropUrl, 1280);
            }
            else
            {
                HomeHeroCard.Visibility = Visibility.Collapsed;
            }

            ResumePanel.Children.Clear();
            ResumeSectionHeader.Visibility = resume.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var it in resume) ResumePanel.Children.Add(BuildLandscapeCard(it));

            LatestPanel.Children.Clear();
            LatestSectionHeader.Visibility = latest.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var it in latest) LatestPanel.Children.Add(BuildPosterCard(it));
        }
        catch (Exception ex)
        {
            ShowToast($"加载片库失败：{ex.Message}");
        }
    }

    private void RenderSidebarLibraries()
    {
        SidebarLibrariesPanel.Children.Clear();
        LibrariesHeaderLabel.Visibility = _libraries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var lib in _libraries)
        {
            var btn = new Button
            {
                Style = (Style)FindResource("NavButtonStyle"),
                CommandParameter = lib.Id,
                Content = new TextBlock { Text = lib.Name, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            btn.Click += async (_, _) =>
            {
                _currentLibraryId = lib.Id;
                _currentLibraryTitle = lib.Name;
                _favoritesOnly = false;
                _currentSearchTerm = "";
                SwitchView("library");
                await LoadLibraryAsync();
            };
            SidebarLibrariesPanel.Children.Add(btn);
        }
    }

    private async Task LoadLibraryAsync()
    {
        LibraryPageTitle.Text = _currentLibraryTitle;
        LibraryItemsPanel.Children.Clear();
        if (_activeServer == null)
        {
            LibraryItemsPanel.Children.Add(new TextBlock { Text = "请先在设置中连接 Emby 服务器。", Foreground = (Brush)FindResource("TextMutedBrush") });
            return;
        }

        string sortTag = (LibrarySortCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "DateCreated:Descending";
        var parts = sortTag.Split(':');
        var items = await _emby.GetItemsAsync(_activeServer, _currentLibraryId, _currentSearchTerm, _favoritesOnly, parts[0], parts[1], 100);
        if (items.Count == 0)
        {
            LibraryItemsPanel.Children.Add(new TextBlock { Text = "未找到匹配的影片", Foreground = (Brush)FindResource("TextMutedBrush"), Margin = new Thickness(0, 20, 0, 0) });
            return;
        }
        foreach (var it in items) LibraryItemsPanel.Children.Add(BuildPosterCard(it));
    }

    private async void LibrarySortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_currentViewName == "library" && _activeServer != null) await LoadLibraryAsync();
    }

    private static BitmapImage? CreateBitmap(string url, int decodeWidth = 360)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(url, UriKind.Absolute);
            bmp.DecodePixelWidth = decodeWidth;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            return bmp;
        }
        catch { return null; }
    }

    private Border BuildLandscapeCard(EmbyItem item)
    {
        var img = new Image { Source = CreateBitmap(item.ThumbUrl, 480), Stretch = Stretch.UniformToFill };
        var thumbGrid = new Grid { Height = 132 };
        thumbGrid.Children.Add(img);

        if (item.PlayedPercentage > 1)
        {
            var barBg = new Border { Height = 4, VerticalAlignment = VerticalAlignment.Bottom, Background = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)) };
            var barFill = new Border
            {
                Height = 4,
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 236 * Math.Clamp(item.PlayedPercentage / 100.0, 0, 1),
                Background = (Brush)FindResource("AccentBrush")
            };
            barBg.Child = barFill;
            thumbGrid.Children.Add(barBg);
        }

        var thumbClip = new Border { CornerRadius = new CornerRadius(7), ClipToBounds = true, Background = (Brush)FindResource("CardSurfaceBrush"), Child = thumbGrid };

        var sp = new StackPanel();
        sp.Children.Add(thumbClip);
        sp.Children.Add(new TextBlock { Text = item.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 7, 2, 1) });
        sp.Children.Add(new TextBlock { Text = item.DisplaySubtitle, FontSize = 11.5, Foreground = (Brush)FindResource("TextMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 0, 2, 0) });

        var card = new Border
        {
            Width = 248,
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 12, 12),
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = sp
        };
        card.MouseEnter += (_, _) => card.Background = (Brush)FindResource("CardSurfaceBrush");
        card.MouseLeave += (_, _) => card.Background = Brushes.Transparent;
        card.MouseLeftButtonUp += async (_, _) =>
        {
            if (item.Type == "Episode") await StartEmbyPlaybackAsync(item);
            else await OpenDetailAsync(item);
        };
        return card;
    }

    private Border BuildPosterCard(EmbyItem item)
    {
        var thumbGrid = new Grid { Height = 224 };
        thumbGrid.Children.Add(new Image { Source = CreateBitmap(item.PosterUrl, 320), Stretch = Stretch.UniformToFill });

        if (!string.IsNullOrEmpty(item.RatingBadge))
        {
            thumbGrid.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(6),
                Padding = new Thickness(6, 2, 6, 2),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromArgb(190, 20, 20, 20)),
                Child = new TextBlock { Text = item.RatingBadge, Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold }
            });
        }

        thumbGrid.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6),
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Color.FromArgb(175, 20, 20, 20)),
            Child = new TextBlock { Text = item.TypeBadge, Foreground = Brushes.White, FontSize = 10.5 }
        });

        var thumbClip = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = (Brush)FindResource("CardSurfaceBrush"), Child = thumbGrid };

        var sp = new StackPanel();
        sp.Children.Add(thumbClip);
        sp.Children.Add(new TextBlock { Text = item.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 7, 2, 1) });
        sp.Children.Add(new TextBlock { Text = item.DisplaySubtitle, FontSize = 11.5, Foreground = (Brush)FindResource("TextMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 0, 2, 0) });

        var card = new Border
        {
            Width = 162,
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 12, 14),
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = sp
        };
        card.MouseEnter += (_, _) => card.Background = (Brush)FindResource("CardSurfaceBrush");
        card.MouseLeave += (_, _) => card.Background = Brushes.Transparent;
        card.MouseLeftButtonUp += async (_, _) => await OpenDetailAsync(item);
        return card;
    }

    private async void HeroPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_heroItem == null) return;
        if (_heroItem.Type == "Series") await OpenDetailAsync(_heroItem);
        else await StartEmbyPlaybackAsync(_heroItem);
    }

    private async void HeroDetail_Click(object sender, RoutedEventArgs e)
    {
        if (_heroItem != null) await OpenDetailAsync(_heroItem);
    }

    // ==================== Detail & Series Episodes Page ====================
    private async Task OpenDetailAsync(EmbyItem item)
    {
        if (_activeServer == null) return;
        var detail = await _emby.GetItemDetailAsync(_activeServer, item.Id) ?? item;
        _detailItem = detail;

        DetailPosterImg.Source = CreateBitmap(detail.PosterUrl, 360);
        DetailTitleText.Text = detail.Name;
        DetailMetaText.Text = $"{detail.DisplaySubtitle}   {detail.RatingBadge}".Trim();
        DetailOverviewText.Text = string.IsNullOrWhiteSpace(detail.Overview) ? "暂无简介" : detail.Overview;
        DetailFavBtn.Content = detail.IsFavorite ? "♥ 已收藏" : "♡ 收藏";
        DetailPlayBtn.Content = detail.Type == "Series" ? "▶ 播放第 1 集" : "▶ 立即播放";

        SwitchView("detail");

        SeasonTabsPanel.Children.Clear();
        EpisodesListPanel.Children.Clear();
        _currentSeasonEpisodes.Clear();

        if (detail.Type == "Series")
        {
            DetailMediaOptionsPanel.Visibility = Visibility.Collapsed;
            DetailSeriesSection.Visibility = Visibility.Visible;
            var seasons = await _emby.GetSeasonsAsync(_activeServer, detail.Id);
            for (int i = 0; i < seasons.Count; i++)
            {
                var season = seasons[i];
                var tabBtn = new Button
                {
                    Content = season.Name,
                    Style = (Style)FindResource(i == 0 ? "AccentButtonStyle" : "SubtleButtonStyle"),
                    Margin = new Thickness(0, 0, 8, 8)
                };
                tabBtn.Click += async (_, _) =>
                {
                    foreach (Button b in SeasonTabsPanel.Children) b.Style = (Style)FindResource("SubtleButtonStyle");
                    tabBtn.Style = (Style)FindResource("AccentButtonStyle");
                    await LoadSeasonEpisodesAsync(detail.Id, season.Id);
                };
                SeasonTabsPanel.Children.Add(tabBtn);
            }
            if (seasons.Count > 0) await LoadSeasonEpisodesAsync(detail.Id, seasons[0].Id);
        }
        else
        {
            DetailSeriesSection.Visibility = Visibility.Collapsed;
            DetailMediaOptionsPanel.Visibility = Visibility.Visible;
            var (sources, _) = await _emby.GetPlaybackInfoAsync(_activeServer, detail.Id);
            _detailMediaSources = sources;
            DetailVersionCombo.ItemsSource = sources.Select(s => s.SummaryLabel).ToList();
            if (sources.Count > 0) DetailVersionCombo.SelectedIndex = 0;
        }
    }

    private async Task LoadSeasonEpisodesAsync(string seriesId, string seasonId)
    {
        if (_activeServer == null) return;
        EpisodesListPanel.Children.Clear();
        _currentSeasonEpisodes = await _emby.GetEpisodesAsync(_activeServer, seriesId, seasonId);

        for (int i = 0; i < _currentSeasonEpisodes.Count; i++)
        {
            int idx = i;
            var ep = _currentSeasonEpisodes[i];
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var thumb = new Border { Width = 148, Height = 84, CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = (Brush)FindResource("AppMicaBrush"), Child = new Image { Source = CreateBitmap(ep.ThumbUrl, 320), Stretch = Stretch.UniformToFill } };
            Grid.SetColumn(thumb, 0);
            g.Children.Add(thumb);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
            info.Children.Add(new TextBlock { Text = $"第 {ep.IndexNumber ?? (idx + 1)} 集 · {ep.Name}", FontSize = 14, FontWeight = FontWeights.SemiBold });
            info.Children.Add(new TextBlock { Text = ep.Overview, FontSize = 12, Foreground = (Brush)FindResource("TextSecondaryBrush"), TextWrapping = TextWrapping.Wrap, MaxHeight = 36, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) });
            Grid.SetColumn(info, 1);
            g.Children.Add(info);

            var playLbl = new TextBlock { Text = ep.Played ? "已看 ▶" : "播放 ▶", VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("AccentBrush"), FontWeight = FontWeights.SemiBold };
            Grid.SetColumn(playLbl, 2);
            g.Children.Add(playLbl);

            var row = new Border
            {
                Background = (Brush)FindResource("CardSurfaceBrush"),
                BorderBrush = (Brush)FindResource("BorderHairlineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = Cursors.Hand,
                Child = g
            };
            row.MouseEnter += (_, _) => row.Background = (Brush)FindResource("CardHoverBrush");
            row.MouseLeave += (_, _) => row.Background = (Brush)FindResource("CardSurfaceBrush");
            row.MouseLeftButtonUp += async (_, _) =>
            {
                _currentEpisodeIdx = idx;
                await StartEmbyPlaybackAsync(ep);
            };
            EpisodesListPanel.Children.Add(row);
        }
    }

    private async void DetailPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_detailItem == null) return;
        if (_detailItem.Type == "Series")
        {
            if (_currentSeasonEpisodes.Count > 0)
            {
                _currentEpisodeIdx = 0;
                await StartEmbyPlaybackAsync(_currentSeasonEpisodes[0]);
            }
            return;
        }

        if (DetailQualityCombo.SelectedItem is QualityProfile q) _currentQuality = q;
        int msIdx = Math.Max(0, DetailVersionCombo.SelectedIndex);
        await StartEmbyPlaybackAsync(_detailItem, msIdx);
    }

    private async void DetailFav_Click(object sender, RoutedEventArgs e)
    {
        if (_activeServer == null || _detailItem == null) return;
        bool ok = await _emby.ToggleFavoriteAsync(_activeServer, _detailItem.Id, _detailItem.IsFavorite);
        if (ok)
        {
            _detailItem.IsFavorite = !_detailItem.IsFavorite;
            DetailFavBtn.Content = _detailItem.IsFavorite ? "♥ 已收藏" : "♡ 收藏";
            ShowToast(_detailItem.IsFavorite ? "已加入收藏" : "已取消收藏");
        }
    }

    // ==================== Settings & Multi-Server Management ====================
    private async void ConnectServer_Click(object sender, RoutedEventArgs e)
    {
        string url = ServerUrlBox.Text.Trim();
        if (string.IsNullOrEmpty(url)) { ShowToast("请输入 Emby 服务器地址"); return; }

        ConnectServerBtn.IsEnabled = false;
        ConnectStatusLabel.Text = "正在连接...";
        try
        {
            string apiKey = ServerApiKeyBox.Text.Trim();
            (bool ok, EmbyServerConfig? srv, string err) result = !string.IsNullOrEmpty(apiKey)
                ? await _emby.LoginByApiKeyAsync(url, apiKey)
                : await _emby.LoginByPasswordAsync(url, ServerUserBox.Text.Trim(), ServerPassBox.Password);

            if (!result.ok || result.srv == null)
            {
                ConnectStatusLabel.Text = $"失败：{result.err}";
                ShowToast($"连接失败：{result.err}");
                return;
            }

            _config.Servers.RemoveAll(s => s.Url.Equals(result.srv.Url, StringComparison.OrdinalIgnoreCase));
            _config.Servers.Insert(0, result.srv);
            _config.ActiveServerId = result.srv.Id;
            _activeServer = result.srv;
            ConfigService.Save(_config);

            ConnectStatusLabel.Text = $"已连接 ({result.srv.UserName})";
            UpdateServerStatusUI();
            RenderSavedServers();
            ShowToast($"已连接到 {result.srv.Name}");
            SwitchView("home");
            await LoadHomeAsync();
        }
        finally
        {
            ConnectServerBtn.IsEnabled = true;
        }
    }

    private void RenderSavedServers()
    {
        SavedServersPanel.Children.Clear();
        if (_config.Servers.Count == 0) return;

        SavedServersPanel.Children.Add(new TextBlock { Text = "已保存的服务器", FontSize = 12, Foreground = (Brush)FindResource("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 6) });
        foreach (var srv in _config.Servers.ToList())
        {
            bool isActive = _activeServer?.Id == srv.Id;
            var g = new Grid();
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = $"{srv.Name}{(isActive ? " · 当前使用" : "")}", FontWeight = FontWeights.SemiBold, FontSize = 13 });
            sp.Children.Add(new TextBlock { Text = $"{srv.Url} ({srv.UserName})", FontSize = 11.5, Foreground = (Brush)FindResource("TextMutedBrush") });
            g.Children.Add(sp);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            if (!isActive)
            {
                var useBtn = new Button { Content = "切换", Style = (Style)FindResource("SubtleButtonStyle"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
                useBtn.Click += async (_, _) =>
                {
                    _activeServer = srv;
                    _config.ActiveServerId = srv.Id;
                    ConfigService.Save(_config);
                    UpdateServerStatusUI();
                    RenderSavedServers();
                    SwitchView("home");
                    await LoadHomeAsync();
                };
                btns.Children.Add(useBtn);
            }
            var delBtn = new Button { Content = "删除", Style = (Style)FindResource("SubtleButtonStyle"), Padding = new Thickness(10, 4, 10, 4) };
            delBtn.Click += (_, _) =>
            {
                _config.Servers.RemoveAll(x => x.Id == srv.Id);
                if (_activeServer?.Id == srv.Id) { _activeServer = null; _config.ActiveServerId = null; }
                ConfigService.Save(_config);
                UpdateServerStatusUI();
                RenderSavedServers();
            };
            btns.Children.Add(delBtn);
            g.Children.Add(btns);

            SavedServersPanel.Children.Add(new Border
            {
                Background = (Brush)FindResource("PageSurfaceBrush"),
                BorderBrush = (Brush)FindResource("BorderHairlineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Child = g
            });
        }
    }

    private void SettingsQualityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents) return;
        if (SettingsQualityCombo.SelectedItem is QualityProfile q)
        {
            _config.Playback.DefaultQualityId = q.Id;
            _currentQuality = q;
            ConfigService.Save(_config);
        }
    }

    private void SettingsHwdec_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressComboEvents) return;
        _config.Playback.HardwareDecode = SettingsHwdecCheck.IsChecked == true;
        ConfigService.Save(_config);
        if (_mpv.IsInitialized) _mpv.SetProperty("hwdec", _config.Playback.HardwareDecode ? "auto-safe" : "no");
    }

    // ==================== Local Video & Drag/Drop ====================
    private void RenderRecentLocal()
    {
        RecentLocalPanel.Children.Clear();
        if (_config.RecentLocal.Count == 0)
        {
            RecentLocalPanel.Children.Add(new TextBlock { Text = "暂无本地播放记录", Foreground = (Brush)FindResource("TextMutedBrush") });
            return;
        }
        foreach (var item in _config.RecentLocal)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, FontSize = 13.5 });
            sp.Children.Add(new TextBlock { Text = item.Path, FontSize = 11.5, Foreground = (Brush)FindResource("TextMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            var row = new Border
            {
                Background = (Brush)FindResource("CardSurfaceBrush"),
                BorderBrush = (Brush)FindResource("BorderHairlineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand,
                Child = sp
            };
            row.MouseLeftButtonUp += (_, _) => StartLocalPlayback(item.Path);
            RecentLocalPanel.Children.Add(row);
        }
    }

    private void OpenLocalVideo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择本地视频文件",
            Filter = "视频文件|*.mp4;*.mkv;*.webm;*.mov;*.m4v;*.avi;*.ts;*.flv;*.wmv|所有文件|*.*"
        };
        if (dlg.ShowDialog() == true) StartLocalPlayback(dlg.FileName);
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        string[] subExts = { ".srt", ".ass", ".ssa", ".vtt", ".lrc", ".sub" };
        string? video = null;
        var subs = new List<string>();
        foreach (var fp in files)
        {
            string ext = Path.GetExtension(fp).ToLowerInvariant();
            if (subExts.Contains(ext)) subs.Add(fp);
            else if (video == null) video = fp;
        }

        if (video != null)
        {
            StartLocalPlayback(video);
            foreach (var sf in subs) AttachLocalSubtitleFile(sf);
        }
        else if (subs.Count > 0 && _isPlayerOpen)
        {
            foreach (var sf in subs) AttachLocalSubtitleFile(sf);
            ShowToast($"已挂载 {subs.Count} 个外挂字幕");
        }
    }

    // ==================== Native libmpv Player Core ====================
    private bool EnsureMpvHostReady()
    {
        if (!MpvEngine.IsLibraryPresent())
        {
            MessageBox.Show("未找到解码核心 libmpv-2.dll，请确认使用完整安装包或便携包运行。", "Lumina Emby", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        if (_mpvHost == null)
        {
            _mpvHost = new MpvVideoHost();
            _mpvHost.HandleCreated += hwnd =>
            {
                _mpv.Initialize(hwnd, _config.Playback.HardwareDecode, _config.Subtitles, _config.Playback.Volume);
            };
            _mpvHost.VideoClicked += () => Dispatcher.InvokeAsync(() => { TogglePlayPause(); Focus(); });
            _mpvHost.VideoDoubleClicked += () => Dispatcher.InvokeAsync(ToggleFullscreen);
            _mpvHost.VideoMouseWheel += delta => Dispatcher.InvokeAsync(() =>
            {
                VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + delta, 0, 150);
            });
            VideoHostContainer.Child = _mpvHost;
        }

        PlayerViewGrid.Visibility = Visibility.Visible;
        MainShellGrid.Visibility = Visibility.Collapsed;
        UpdateLayout();

        if (!_mpv.IsInitialized && _mpvHost.VideoHandle != IntPtr.Zero)
        {
            _mpv.Initialize(_mpvHost.VideoHandle, _config.Playback.HardwareDecode, _config.Subtitles, _config.Playback.Volume);
        }

        return _mpv.IsInitialized;
    }

    private async Task StartEmbyPlaybackAsync(EmbyItem item, int mediaSourceIndex = 0)
    {
        if (_activeServer == null) return;
        ShowToast("正在获取片源与音轨/字幕信息...");
        var (sources, sessionId) = await _emby.GetPlaybackInfoAsync(_activeServer, item.Id);
        if (sources.Count == 0)
        {
            ShowToast("无法获取 Emby 播放源");
            return;
        }

        if (!EnsureMpvHostReady()) return;

        var ms = sources[Math.Clamp(mediaSourceIndex, 0, sources.Count - 1)];
        _playingItem = item;
        _playingMediaSource = ms;
        _playingSessionId = sessionId;
        _selectedEmbyAudioIdx = null;
        _isPlayerOpen = true;
        _abStart = null;
        _abEnd = null;
        _repeatCueIdx = -1;
        _subDelay = 0;
        SubDelayValText.Text = "0.0s";
        _allCues.Clear();
        TranscriptListBox.ItemsSource = null;

        PlayerTitleText.Text = item.Type == "Episode" && !string.IsNullOrEmpty(item.SeriesName)
            ? $"{item.SeriesName} · E{item.IndexNumber ?? 1} · {item.Name}"
            : item.Name;

        bool hasEpisodes = item.Type == "Episode" && _currentSeasonEpisodes.Count > 1;
        PrevEpisodeBtn.Visibility = hasEpisodes && _currentEpisodeIdx > 0 ? Visibility.Visible : Visibility.Collapsed;
        NextEpisodeBtn.Visibility = hasEpisodes && _currentEpisodeIdx >= 0 && _currentEpisodeIdx < _currentSeasonEpisodes.Count - 1 ? Visibility.Visible : Visibility.Collapsed;

        _suppressComboEvents = true;
        PlayerQualityCombo.SelectedItem = _currentQuality;
        _suppressComboEvents = false;

        double resumeSec = item.PlaybackPositionTicks > 50000000 ? item.PlaybackPositionTicks / 10000000.0 : 0;
        string url = _emby.BuildStreamUrl(_activeServer, item.Id, ms, _currentQuality, _playingSessionId, _selectedEmbyAudioIdx);
        UpdateStreamInfoBadge();

        _mpv.LoadFile(url, resumeSec);
        _playerTimer.Start();
        if (resumeSec > 5) ShowToast($"已从 {FormatTime(resumeSec)} 继续播放");
    }

    private void StartLocalPlayback(string filePath)
    {
        if (!File.Exists(filePath)) { ShowToast("找不到本地视频文件"); return; }
        if (!EnsureMpvHostReady()) return;

        string name = Path.GetFileName(filePath);
        _config.RecentLocal.RemoveAll(x => x.Path.Equals(filePath, StringComparison.OrdinalIgnoreCase));
        _config.RecentLocal.Insert(0, new LocalHistoryItem { Path = filePath, Name = name });
        if (_config.RecentLocal.Count > 12) _config.RecentLocal = _config.RecentLocal.Take(12).ToList();
        ConfigService.Save(_config);

        _playingItem = null;
        _playingMediaSource = null;
        _isPlayerOpen = true;
        _abStart = null;
        _abEnd = null;
        _repeatCueIdx = -1;
        _subDelay = 0;
        SubDelayValText.Text = "0.0s";
        _allCues.Clear();
        TranscriptListBox.ItemsSource = null;

        PlayerTitleText.Text = name;
        PlayerStreamInfoText.Text = "本地文件 · libmpv 硬解";
        PrevEpisodeBtn.Visibility = Visibility.Collapsed;
        NextEpisodeBtn.Visibility = Visibility.Collapsed;

        _mpv.LoadFile(filePath);
        _playerTimer.Start();
    }

    private void UpdateStreamInfoBadge()
    {
        if (_playingMediaSource == null) return;
        var v = _playingMediaSource.MediaStreams.FirstOrDefault(s => s.Type == "Video");
        string res = v != null && v.Height > 0 ? $"{v.Height}p {v.Codec.ToUpperInvariant()}" : _playingMediaSource.Container.ToUpperInvariant();
        PlayerStreamInfoText.Text = _currentQuality.Id == "direct" ? $"{res} · 原画直连" : $"{_currentQuality.Label}";
    }

    private async void OnMpvFileLoaded()
    {
        if (!_isPlayerOpen) return;

        // Mount Emby subtitles so BOTH Direct Play external subs & Transcode mode subs ALWAYS work!
        if (_activeServer != null && _playingItem != null && _playingMediaSource != null)
        {
            bool isTranscode = _currentQuality.Id != "direct";
            var subStreams = _playingMediaSource.MediaStreams
                .Where(s => s.Type == "Subtitle" && (s.IsExternal || (isTranscode && (s.IsTextSubtitleStream || s.Codec.Equals("srt", StringComparison.OrdinalIgnoreCase) || s.Codec.Equals("subrip", StringComparison.OrdinalIgnoreCase) || s.Codec.Equals("ass", StringComparison.OrdinalIgnoreCase) || s.Codec.Equals("ssa", StringComparison.OrdinalIgnoreCase) || s.Codec.Equals("vtt", StringComparison.OrdinalIgnoreCase)))))
                .ToList();

            foreach (var sub in subStreams)
            {
                string subUrl = _emby.BuildSubtitleDownloadUrl(_activeServer, _playingItem.Id, _playingMediaSource.Id, sub);
                _mpv.AddSubtitle(subUrl, "auto", sub.FriendlyLabel, sub.Language);
            }

            // Also load first text subtitle into the interactive Transcript Search sidebar!
            var firstTextSub = _playingMediaSource.MediaStreams
                .FirstOrDefault(s => s.Type == "Subtitle" && (s.IsTextSubtitleStream || s.Codec.Equals("subrip", StringComparison.OrdinalIgnoreCase) || s.Codec.Equals("srt", StringComparison.OrdinalIgnoreCase) || s.Codec.Equals("ass", StringComparison.OrdinalIgnoreCase)));
            if (firstTextSub != null)
            {
                string textUrl = _emby.BuildSubtitleDownloadUrl(_activeServer, _playingItem.Id, _playingMediaSource.Id, firstTextSub, "srt");
                _ = LoadTranscriptFromUrlAsync(textUrl, $"{firstTextSub.FriendlyLabel}.srt");
            }
        }

        // Wait briefly for external subtitle URLs to register in libmpv, then refresh tracks
        RefreshMpvTracksUI();
        await Task.Delay(900);
        if (_isPlayerOpen) RefreshMpvTracksUI();
    }

    private async Task LoadTranscriptFromUrlAsync(string url, string filenameHint)
    {
        var bytes = await _emby.DownloadBytesAsync(url, _activeServer?.Token);
        if (bytes == null || bytes.Length == 0) return;
        string text = SubtitleParser.DecodeSmart(bytes, _config.Subtitles.Codepage);
        var cues = SubtitleParser.Parse(text, filenameHint);
        if (cues.Count > 0)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                _allCues = cues;
                TranscriptListBox.ItemsSource = _allCues;
            });
        }
    }

    private void OnMpvFileEnded()
    {
        if (!_isPlayerOpen) return;
        if (_currentSeasonEpisodes.Count > 0 && _currentEpisodeIdx >= 0 && _currentEpisodeIdx < _currentSeasonEpisodes.Count - 1)
        {
            NextEpisode_Click(this, new RoutedEventArgs());
        }
    }

    private void RefreshMpvTracksUI()
    {
        var tracks = _mpv.GetTracks();
        var audios = tracks.Where(t => t.Type == "audio").ToList();
        var subs = tracks.Where(t => t.Type == "sub").ToList();

        var offSub = new MpvTrackInfo { Id = 0, Type = "sub", Title = "关闭" };
        var subItems = new List<MpvTrackInfo> { offSub };
        subItems.AddRange(subs);

        int.TryParse(_mpv.GetProperty("aid"), out int curAid);
        int.TryParse(_mpv.GetProperty("sid"), out int curSid);
        int.TryParse(_mpv.GetProperty("secondary-sid"), out int curSecSid);

        _suppressComboEvents = true;
        PlayerAudioCombo.ItemsSource = audios;
        PlayerAudioCombo.SelectedItem = audios.FirstOrDefault(a => a.Id == curAid) ?? audios.FirstOrDefault();

        PrimarySubCombo.ItemsSource = subItems;
        PrimarySubCombo.SelectedItem = subItems.FirstOrDefault(s => s.Id == curSid) ?? offSub;

        SecondarySubCombo.ItemsSource = subItems.ToList();
        SecondarySubCombo.SelectedItem = SecondarySubCombo.Items.Cast<MpvTrackInfo>().FirstOrDefault(s => s.Id == curSecSid) ?? SecondarySubCombo.Items.Cast<MpvTrackInfo>().First();
        _suppressComboEvents = false;
    }

    private void PlayerTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isPlayerOpen || !_mpv.IsInitialized) return;
        _mpv.DrainEvents();

        double cur = _mpv.GetDouble("time-pos");
        double dur = _mpv.GetDouble("duration");
        bool paused = _mpv.GetBool("pause");

        PlayPauseBtn.Content = paused ? "▶" : "⏸";
        PlayerCurTimeText.Text = FormatTime(cur);
        PlayerTotalTimeText.Text = FormatTime(dur);

        if (!_isSeeking && dur > 0)
        {
            PlayerSeekSlider.Maximum = dur;
            PlayerSeekSlider.Value = Math.Clamp(cur, 0, dur);
        }

        // A-B Loop
        if (_abStart.HasValue && _abEnd.HasValue && cur >= _abEnd.Value)
        {
            _mpv.SeekAbsolute(_abStart.Value);
        }

        // Single-cue Repeat
        if (_repeatCueIdx >= 0 && _repeatCueIdx < _allCues.Count)
        {
            var cue = _allCues[_repeatCueIdx];
            if (cur >= cue.EndSec + _subDelay)
            {
                _mpv.SeekAbsolute(cue.StartSec + _subDelay + 0.02);
            }
        }

        // Periodic Emby Progress Reporting (every 10s)
        if (_activeServer != null && _playingItem != null && _playingMediaSource != null &&
            (DateTime.UtcNow - _lastProgressReportUtc).TotalSeconds >= 10)
        {
            _lastProgressReportUtc = DateTime.UtcNow;
            _ = _emby.ReportProgressAsync(_activeServer, _playingItem.Id, _playingMediaSource.Id, _playingSessionId, cur, paused);
        }
    }

    private static string FormatTime(double sec)
    {
        if (!double.IsFinite(sec) || sec < 0) return "00:00:00";
        return TimeSpan.FromSeconds(sec).ToString(@"hh\:mm\:ss");
    }

    // ==================== Player Controls Handlers ====================
    private async void PlayerBack_Click(object sender, RoutedEventArgs e)
    {
        if (_isFullscreen) ToggleFullscreen();
        if (_activeServer != null && _playingItem != null && _playingMediaSource != null)
        {
            double cur = _mpv.GetDouble("time-pos");
            await _emby.ReportProgressAsync(_activeServer, _playingItem.Id, _playingMediaSource.Id, _playingSessionId, cur, true, true);
        }
        _playerTimer.Stop();
        _mpv.Stop();
        _isPlayerOpen = false;
        PlayerViewGrid.Visibility = Visibility.Collapsed;
        MainShellGrid.Visibility = Visibility.Visible;
    }

    private void TogglePlayPause()
    {
        if (!_mpv.IsInitialized) return;
        bool paused = _mpv.GetBool("pause");
        _mpv.SetProperty("pause", paused ? "no" : "yes");
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlayPause();
    private void SeekBack_Click(object sender, RoutedEventArgs e) => _mpv.SeekRelative(-10);
    private void SeekFwd_Click(object sender, RoutedEventArgs e) => _mpv.SeekRelative(10);
    private void SeekSlider_MouseDown(object sender, MouseButtonEventArgs e) => _isSeeking = true;
    private void SeekSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _isSeeking = false;
        _mpv.SeekAbsolute(PlayerSeekSlider.Value);
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressComboEvents) return;
        int vol = (int)Math.Round(VolumeSlider.Value);
        VolumeText.Text = $"{vol}%";
        _config.Playback.Volume = vol;
        if (_mpv.IsInitialized) _mpv.SetProperty("volume", vol.ToString(CultureInfo.InvariantCulture));
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        bool muted = _mpv.GetBool("mute");
        _mpv.SetProperty("mute", muted ? "no" : "yes");
        MuteBtn.Content = muted ? "🔊" : "🔇";
    }

    // Live Video Quality & Bitrate Switching (Preserves Exact Timestamp!)
    private void PlayerQualityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents || !_isPlayerOpen || _activeServer == null || _playingItem == null || _playingMediaSource == null) return;
        if (PlayerQualityCombo.SelectedItem is not QualityProfile nextQ || nextQ.Id == _currentQuality.Id) return;

        double curPos = _mpv.GetDouble("time-pos");
        _currentQuality = nextQ;
        UpdateStreamInfoBadge();
        string nextUrl = _emby.BuildStreamUrl(_activeServer, _playingItem.Id, _playingMediaSource, _currentQuality, _playingSessionId, _selectedEmbyAudioIdx);
        _mpv.LoadFile(nextUrl, curPos);
        ShowToast($"已切换画质：{nextQ.Label}");
    }

    // Live Audio Track Switching (Direct in libmpv!)
    private void PlayerAudioCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents || !_isPlayerOpen) return;
        if (PlayerAudioCombo.SelectedItem is MpvTrackInfo track && track.Id > 0)
        {
            _mpv.SetProperty("aid", track.Id.ToString(CultureInfo.InvariantCulture));
            ShowToast($"已切换音轨：{track.DisplayName}");
        }
    }

    private void PlayerSpeedCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents || !_isPlayerOpen) return;
        if (PlayerSpeedCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string sp)
        {
            _mpv.SetProperty("speed", sp);
            ShowToast($"倍速：{sp}x");
        }
    }

    private void AbLoop_Click(object sender, RoutedEventArgs e)
    {
        double cur = _mpv.GetDouble("time-pos");
        if (!_abStart.HasValue)
        {
            _abStart = cur;
            AbLoopBtn.Tag = "Active";
            ShowToast($"已设 A 点 ({FormatTime(cur)})，再点一次设 B 点");
        }
        else if (!_abEnd.HasValue)
        {
            if (cur <= _abStart.Value + 0.5) { ShowToast("B 点需晚于 A 点"); return; }
            _abEnd = cur;
            ShowToast($"A-B 复读已开启 ({FormatTime(_abStart.Value)} - {FormatTime(_abEnd.Value)})");
        }
        else
        {
            _abStart = null;
            _abEnd = null;
            AbLoopBtn.Tag = null;
            ShowToast("已关闭 A-B 复读");
        }
    }

    private void Screenshot_Click(object sender, RoutedEventArgs e)
    {
        if (!_mpv.IsInitialized) return;
        var dlg = new SaveFileDialog
        {
            Title = "保存带字幕高清截图",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            FileName = $"Lumina_{DateTime.Now:yyyyMMdd_HHmmss}.png",
            Filter = "PNG 图像 (*.png)|*.png"
        };
        if (dlg.ShowDialog() == true)
        {
            _mpv.ScreenshotToFile(dlg.FileName);
            ShowToast("带字幕高清截图已保存");
        }
    }

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _prevWindowState = WindowState;
            _prevWindowStyle = WindowStyle;
            _prevResizeMode = ResizeMode;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            _isFullscreen = true;
        }
        else
        {
            WindowStyle = _prevWindowStyle;
            ResizeMode = _prevResizeMode;
            WindowState = _prevWindowState;
            _isFullscreen = false;
        }
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleSubDrawer_Click(object sender, RoutedEventArgs e)
    {
        bool open = SubtitleDrawer.Visibility == Visibility.Visible;
        SubtitleDrawer.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        ToggleSubDrawerBtn.Tag = open ? null : "Active";
    }

    private async void PrevEpisode_Click(object sender, RoutedEventArgs e)
    {
        if (_currentEpisodeIdx > 0)
        {
            _currentEpisodeIdx--;
            await StartEmbyPlaybackAsync(_currentSeasonEpisodes[_currentEpisodeIdx]);
        }
    }

    private async void NextEpisode_Click(object sender, RoutedEventArgs e)
    {
        if (_currentEpisodeIdx >= 0 && _currentEpisodeIdx < _currentSeasonEpisodes.Count - 1)
        {
            _currentEpisodeIdx++;
            await StartEmbyPlaybackAsync(_currentSeasonEpisodes[_currentEpisodeIdx]);
        }
    }

    // ==================== All-in-One Subtitle Studio Handlers (Direct libmpv Control!) ====================
    private void PrimarySubCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents || !_isPlayerOpen) return;
        if (PrimarySubCombo.SelectedItem is MpvTrackInfo t)
        {
            _mpv.SetProperty("sid", t.Id == 0 ? "no" : t.Id.ToString(CultureInfo.InvariantCulture));
            if (t.Id > 0 && !_subVisible) { _subVisible = true; _mpv.SetProperty("sub-visibility", "yes"); SubVisToggleBtn.Content = "字幕已开"; }
        }
    }

    private void SecondarySubCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents || !_isPlayerOpen) return;
        if (SecondarySubCombo.SelectedItem is MpvTrackInfo t)
        {
            _mpv.SetProperty("secondary-sid", t.Id == 0 ? "no" : t.Id.ToString(CultureInfo.InvariantCulture));
        }
    }

    private void SubVisToggle_Click(object sender, RoutedEventArgs e)
    {
        _subVisible = !_subVisible;
        _mpv.SetProperty("sub-visibility", _subVisible ? "yes" : "no");
        SubVisToggleBtn.Content = _subVisible ? "字幕已开" : "字幕已关";
        ShowToast(_subVisible ? "字幕已开启" : "字幕已隐藏");
    }

    private void SwapDualSub_Click(object sender, RoutedEventArgs e)
    {
        string sid = _mpv.GetProperty("sid") ?? "no";
        string sec = _mpv.GetProperty("secondary-sid") ?? "no";
        _mpv.SetProperty("sid", "no");
        _mpv.SetProperty("secondary-sid", "no");
        _mpv.SetProperty("sid", sec);
        _mpv.SetProperty("secondary-sid", sid);
        RefreshMpvTracksUI();
        ShowToast("已互换主 / 副双语字幕");
    }

    private void AdjustSubDelay(double delta)
    {
        _subDelay = Math.Round(_subDelay + delta, 1);
        _mpv.SetProperty("sub-delay", _subDelay.ToString("0.0", CultureInfo.InvariantCulture));
        SubDelayValText.Text = $"{(_subDelay >= 0 ? "+" : "")}{_subDelay:0.0}s";
        ShowToast($"字幕偏移：{SubDelayValText.Text}");
    }

    private void SubDelayMinus05_Click(object sender, RoutedEventArgs e) => AdjustSubDelay(-0.5);
    private void SubDelayMinus01_Click(object sender, RoutedEventArgs e) => AdjustSubDelay(-0.1);
    private void SubDelayPlus01_Click(object sender, RoutedEventArgs e) => AdjustSubDelay(0.1);
    private void SubDelayPlus05_Click(object sender, RoutedEventArgs e) => AdjustSubDelay(0.5);
    private void SubDelayReset_Click(object sender, RoutedEventArgs e)
    {
        _subDelay = 0;
        _mpv.SetProperty("sub-delay", "0");
        SubDelayValText.Text = "0.0s";
        ShowToast("字幕时间轴已复位");
    }

    private void SubCodepageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents) return;
        if (SubCodepageCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string cp)
        {
            _config.Subtitles.Codepage = cp;
            ConfigService.Save(_config);
            if (_mpv.IsInitialized)
            {
                _mpv.SetProperty("sub-codepage", cp);
                _mpv.Command("sub-reload");
                ShowToast($"字幕编码已设为 {cp}");
            }
        }
    }

    private void LoadLocalSub_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择外挂字幕文件",
            Multiselect = true,
            Filter = "字幕文件|*.srt;*.ass;*.ssa;*.vtt;*.lrc;*.sub|所有文件|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            foreach (var fp in dlg.FileNames) AttachLocalSubtitleFile(fp);
            ShowToast($"已挂载 {dlg.FileNames.Length} 条外挂字幕");
        }
    }

    private async void AttachLocalSubtitleFile(string filePath)
    {
        _mpv.AddSubtitle(filePath, "select", Path.GetFileName(filePath));
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(filePath);
            string text = SubtitleParser.DecodeSmart(bytes, _config.Subtitles.Codepage);
            var cues = SubtitleParser.Parse(text, filePath);
            if (cues.Count > 0)
            {
                _allCues = cues;
                TranscriptListBox.ItemsSource = _allCues;
            }
        }
        catch { }
        await Task.Delay(350);
        RefreshMpvTracksUI();
    }

    private void RefreshMpvTracks_Click(object sender, RoutedEventArgs e)
    {
        RefreshMpvTracksUI();
        ShowToast("已刷新音轨与字幕轨道");
    }

    private void SubStyle_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressComboEvents) return;
        _config.Subtitles.Scale = Math.Round(SubScaleSlider.Value, 2);
        _config.Subtitles.Pos = (int)Math.Round(SubPosSlider.Value);
        _config.Subtitles.BorderSize = Math.Round(SubBorderSlider.Value, 1);
        _config.Subtitles.BackOpacity = Math.Round(SubBackSlider.Value / 100.0, 2);

        SubScaleValText.Text = $"{_config.Subtitles.Scale:F2}x";
        SubPosValText.Text = $"{_config.Subtitles.Pos}%";
        SubBorderValText.Text = $"{_config.Subtitles.BorderSize:F1}";
        SubBackValText.Text = $"{Math.Round(SubBackSlider.Value)}%";

        if (_mpv.IsInitialized)
        {
            _mpv.SetProperty("sub-scale", _config.Subtitles.Scale.ToString("0.00", CultureInfo.InvariantCulture));
            _mpv.SetProperty("sub-pos", _config.Subtitles.Pos.ToString(CultureInfo.InvariantCulture));
            _mpv.SetProperty("sub-border-size", _config.Subtitles.BorderSize.ToString("0.0", CultureInfo.InvariantCulture));
            byte alpha = (byte)Math.Clamp((int)(_config.Subtitles.BackOpacity * 255), 0, 255);
            _mpv.SetProperty("sub-back-color", $"#{alpha:X2}000000");
        }
        ConfigService.Save(_config);
    }

    private void SubColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string hex)
        {
            _config.Subtitles.Color = hex;
            ConfigService.Save(_config);
            if (_mpv.IsInitialized) _mpv.SetProperty("sub-color", hex);
            ShowToast("已应用字幕配色");
        }
    }

    private void SubAssOverride_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressComboEvents) return;
        if (SubAssOverrideCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string mode)
        {
            _config.Subtitles.AssOverride = mode;
            ConfigService.Save(_config);
            if (_mpv.IsInitialized) _mpv.SetProperty("sub-ass-override", mode);
        }
    }

    private void ResetSubStyle_Click(object sender, RoutedEventArgs e)
    {
        _config.Subtitles = new SubtitleSettings();
        ConfigService.Save(_config);
        InitStaticControls();
        if (_mpv.IsInitialized)
        {
            _mpv.SetProperty("sub-scale", "1.0");
            _mpv.SetProperty("sub-pos", "96");
            _mpv.SetProperty("sub-border-size", "2.5");
            _mpv.SetProperty("sub-back-color", "#00000000");
            _mpv.SetProperty("sub-color", "#FFFFFFFF");
            _mpv.SetProperty("sub-ass-override", "no");
        }
        ShowToast("字幕样式已恢复默认");
    }

    private void TranscriptSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string kw = TranscriptSearchBox.Text.Trim();
        TranscriptListBox.ItemsSource = string.IsNullOrEmpty(kw)
            ? _allCues
            : _allCues.Where(c => c.Text.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void TranscriptListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TranscriptListBox.SelectedItem is SubtitleCue cue)
        {
            _mpv.SeekAbsolute(cue.StartSec + _subDelay + 0.02);
            if (_repeatCueIdx >= 0) _repeatCueIdx = cue.Index;
        }
    }

    private void RepeatCue_Click(object sender, RoutedEventArgs e)
    {
        if (_repeatCueIdx >= 0)
        {
            _repeatCueIdx = -1;
            RepeatCueBtn.Content = "单句循环";
            ShowToast("已关闭单句循环");
        }
        else if (TranscriptListBox.SelectedItem is SubtitleCue cue)
        {
            _repeatCueIdx = cue.Index;
            RepeatCueBtn.Content = "循环中 ✓";
            ShowToast("已开启当前台词单句循环");
        }
        else
        {
            ShowToast("请先在下方列表点击一句台词");
        }
    }

    private async void SearchRemoteSub_Click(object sender, RoutedEventArgs e)
    {
        if (_activeServer == null || _playingItem == null)
        {
            ShowToast("请先播放 Emby 服务器中的影片");
            return;
        }
        string lang = (RemoteSubLangCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "chi";
        RemoteSubResultsPanel.Children.Clear();
        RemoteSubResultsPanel.Children.Add(new TextBlock { Text = "正在向 Emby 检索在线字幕...", FontSize = 12.5, Foreground = (Brush)FindResource("TextMutedBrush") });

        var list = await _emby.SearchRemoteSubtitlesAsync(_activeServer, _playingItem.Id, lang);
        RemoteSubResultsPanel.Children.Clear();
        if (list.Count == 0)
        {
            RemoteSubResultsPanel.Children.Add(new TextBlock { Text = "未搜索到在线字幕（请确认 Emby 后台已启用 OpenSubtitles / Subscene 插件）", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = (Brush)FindResource("TextMutedBrush") });
            return;
        }

        foreach (var sub in list.Take(15))
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = sub.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = sub.Name });
            sp.Children.Add(new TextBlock { Text = $"{sub.ProviderName} · {sub.Format.ToUpperInvariant()}", FontSize = 10.5, Foreground = (Brush)FindResource("TextMutedBrush") });
            Grid.SetColumn(sp, 0);
            g.Children.Add(sp);

            var dlBtn = new Button { Content = "下载", Style = (Style)FindResource("SubtleButtonStyle"), Padding = new Thickness(8, 4, 8, 4), FontSize = 11.5 };
            dlBtn.Click += async (_, _) =>
            {
                dlBtn.IsEnabled = false;
                bool ok = await _emby.DownloadRemoteSubtitleAsync(_activeServer, _playingItem.Id, sub.Id);
                if (ok)
                {
                    ShowToast("已下载至 Emby，正在重新挂载字幕轨...");
                    var (sources, _) = await _emby.GetPlaybackInfoAsync(_activeServer, _playingItem.Id);
                    var updatedMs = sources.FirstOrDefault(x => x.Id == _playingMediaSource?.Id) ?? sources.FirstOrDefault();
                    if (updatedMs != null)
                    {
                        _playingMediaSource = updatedMs;
                        var newest = updatedMs.MediaStreams.LastOrDefault(s => s.Type == "Subtitle" && s.IsExternal);
                        if (newest != null)
                        {
                            string u = _emby.BuildSubtitleDownloadUrl(_activeServer, _playingItem.Id, updatedMs.Id, newest);
                            _mpv.AddSubtitle(u, "select", newest.FriendlyLabel, newest.Language);
                            await Task.Delay(500);
                            RefreshMpvTracksUI();
                        }
                    }
                }
                else
                {
                    ShowToast("字幕下载失败");
                    dlBtn.IsEnabled = true;
                }
            };
            Grid.SetColumn(dlBtn, 1);
            g.Children.Add(dlBtn);

            RemoteSubResultsPanel.Children.Add(new Border
            {
                Background = (Brush)FindResource("CardSurfaceBrush"),
                BorderBrush = (Brush)FindResource("BorderHairlineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 6),
                Child = g
            });
        }
    }

    // ==================== Global Keyboard Shortcuts ====================
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is PasswordBox) return;

        if (e.Key == Key.T)
        {
            bool currentlyDark = _config.Theme == "system" ? !IsSystemLightTheme() : _config.Theme != "light";
            ApplyTheme(currentlyDark ? "light" : "dark");
            e.Handled = true;
            return;
        }

        if (!_isPlayerOpen) return;

        switch (e.Key)
        {
            case Key.Space:
                TogglePlayPause();
                e.Handled = true;
                break;
            case Key.Left:
                _mpv.SeekRelative(-10);
                e.Handled = true;
                break;
            case Key.Right:
                _mpv.SeekRelative(10);
                e.Handled = true;
                break;
            case Key.Up:
                VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + 5, 0, 150);
                e.Handled = true;
                break;
            case Key.Down:
                VolumeSlider.Value = Math.Clamp(VolumeSlider.Value - 5, 0, 150);
                e.Handled = true;
                break;
            case Key.F:
                ToggleFullscreen();
                e.Handled = true;
                break;
            case Key.C:
                SubVisToggle_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.S:
                SwapDualSub_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.OemOpenBrackets:
                AdjustSubDelay(-0.1);
                e.Handled = true;
                break;
            case Key.OemCloseBrackets:
                AdjustSubDelay(0.1);
                e.Handled = true;
                break;
            case Key.P:
                Screenshot_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.Escape:
                if (_isFullscreen) ToggleFullscreen();
                else PlayerBack_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
        }
    }
}
