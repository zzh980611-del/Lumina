/**
 * Lumina Emby Desktop — Main Renderer Controller
 */

(async function () {
  const $ = (id) => document.getElementById(id);
  const api = window.luminaAPI;
  const subEngine = window.SubtitleEngine;
  const emby = window.EmbyClient;

  // ==================== Global State ====================
  let config = await api.getConfig();
  let activeServer = null; // null => Demo mode
  let libraryViews = [];
  let currentLibraryParentId = '';
  let cachedItems = [];

  // Player & Subtitle Runtime State
  let hlsInstance = null;
  let demoCanvasTimer = null;
  let progressReportTimer = null;
  let osdHideTimer = null;

  const playerState = {
    open: false,
    isDemo: false,
    item: null,
    mediaSource: null,
    currentMediaUrl: '',
    tracks: [], // { id, label, cues, rawBuffer, encoding, source }
    primaryTrackId: '',
    secondaryTrackId: '',
    offsetPrimary: 0,
    offsetSecondary: 0,
    subVisible: true,
    blindMode: false,
    repeatCueIndex: -1,
    abStart: null,
    abEnd: null,
    pinned: false,
    fullscreen: false,
    speeds: [0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 2.5, 3.0],
    speedIdx: 2,
    activePrimaryCueIdx: -1
  };

  // ==================== Toast Utility ====================
  let toastTimer = null;
  function showToast(msg) {
    const el = $('toast');
    el.textContent = msg;
    el.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.remove('show'), 2400);
  }

  function formatTime(sec) {
    if (!Number.isFinite(sec) || sec < 0) return '00:00';
    const h = Math.floor(sec / 3600);
    const m = Math.floor((sec % 3600) / 60);
    const s = Math.floor(sec % 60);
    const pad = (n) => String(n).padStart(2, '0');
    return h > 0 ? `${h}:${pad(m)}:${pad(s)}` : `${pad(m)}:${pad(s)}`;
  }

  // ==================== Dual Theme System (Black / White / System) ====================
  async function applyTheme(themePref, persist = true) {
    config.theme = themePref;
    let effective = themePref;
    if (themePref === 'system') {
      effective = await api.getNativeTheme();
    }
    document.documentElement.setAttribute('data-theme', effective);
    api.setThemeColorMeta(effective);

    $('quickThemeLabel').textContent = effective === 'light' ? '浅色 Mica' : '深色 Mica';

    document.querySelectorAll('.theme-seg-btn').forEach((btn) => {
      btn.classList.toggle('active', btn.dataset.setTheme === effective);
    });
    document.querySelectorAll('.theme-option').forEach((card) => {
      card.classList.toggle('active', card.dataset.themeCard === themePref);
    });

    if (persist) {
      await api.saveConfig(config);
    }
  }

  api.onSystemThemeChanged((nativeEffective) => {
    if (config.theme === 'system') {
      applyTheme('system', false);
    }
  });

  // ==================== Window Fullscreen Sync ====================

  api.onFullScreenChanged((isFs) => {
    playerState.fullscreen = isFs;
    $('playerOverlay').classList.toggle('fullscreen-mode', isFs);
  });

  // ==================== Navigation & Views ====================
  function switchView(viewName) {
    document.querySelectorAll('.nav-item').forEach((b) => b.classList.toggle('active', b.dataset.view === viewName));
    document.querySelectorAll('.view-section').forEach((s) => s.classList.toggle('active', s.id === `view-${viewName}`));

    if (viewName === 'library') loadLibraryView();
    if (viewName === 'favorites') loadFavoritesView();
    if (viewName === 'local') renderRecentLocal();
  }

  document.querySelectorAll('.nav-item').forEach((btn) => {
    btn.onclick = () => switchView(btn.dataset.view);
  });

  $('quickThemeBtn').onclick = () => {
    const cur = document.documentElement.getAttribute('data-theme');
    applyTheme(cur === 'dark' ? 'light' : 'dark');
  };

  document.querySelectorAll('.theme-seg-btn').forEach((btn) => {
    btn.onclick = () => applyTheme(btn.dataset.setTheme);
  });

  document.querySelectorAll('.theme-option').forEach((card) => {
    card.onclick = () => applyTheme(card.dataset.themeCard);
  });

  $('serverStatusPill').onclick = () => switchView('settings');

  // ==================== Server & Media Loading ====================
  function updateServerStatusUI() {
    const dot = $('serverStatusDot');
    const text = $('serverStatusText');
    if (activeServer) {
      dot.className = 'status-dot online';
      text.textContent = activeServer.name || activeServer.userName || 'Emby 已连接';
    } else {
      dot.className = 'status-dot demo';
      text.textContent = '演示模式';
    }
    renderSavedServers();
  }

  function renderPosterCard(item) {
    const card = document.createElement('div');
    card.className = 'poster-card';
    const posterUrl = activeServer ? emby.getImageUrl(activeServer, item.Id, 'Primary', 380) : item.Poster;
    const rating = item.CommunityRating ? `★ ${Number(item.CommunityRating).toFixed(1)}` : '';
    const year = item.ProductionYear || '';
    const typeLabel = item.Type === 'Series' ? '剧集' : '电影';
    const progress = item.Progress ?? (item.UserData?.PlayedPercentage || 0);

    card.innerHTML = `
      <div class="poster-thumb">
        <img src="${posterUrl || ''}" alt="${item.Name}" loading="lazy" />
        <span class="poster-type-badge">${typeLabel}</span>
        ${rating ? `<span class="poster-badge">${rating}</span>` : ''}
        <div class="poster-play-hover">
          <div class="play-circle">▶</div>
        </div>
        ${progress > 1 ? `<div class="poster-progress"><div class="poster-progress-fill" style="width:${Math.min(100, progress)}%"></div></div>` : ''}
      </div>
      <div class="poster-title" title="${item.Name}">${item.Name}</div>
      <div class="poster-sub">${year}${item.Genres?.length ? ' · ' + item.Genres.slice(0, 2).join(' / ') : ''}</div>
    `;

    card.onclick = () => openItemDetail(item);
    return card;
  }

  function renderHero(item) {
    if (!item) {
      $('heroContainer').innerHTML = '';
      return;
    }
    const bgUrl = activeServer ? emby.getImageUrl(activeServer, item.Id, 'Backdrop', 1280) : item.Backdrop;
    $('heroContainer').innerHTML = `
      <div class="hero-card">
        <div class="hero-bg" style="background-image:url('${bgUrl || ''}')"></div>
        <div class="hero-scrim"></div>
        <div class="hero-body">
          <span class="hero-tag">${activeServer ? 'Emby 精选推荐' : '内置离线影院演示'}</span>
          <h1 class="hero-title">${item.Name}</h1>
          <div class="hero-meta">
            <span>${item.ProductionYear || ''}</span>
            ${item.CommunityRating ? `<span>★ ${Number(item.CommunityRating).toFixed(1)}</span>` : ''}
            <span>${(item.Genres || []).join(' · ')}</span>
          </div>
          <p class="hero-overview">${item.Overview || '点击立即播放，体验极简影院与专业双语字幕引擎。'}</p>
          <div class="btn-row">
            <button id="heroPlayBtn" class="btn btn-primary">▶ 立即播放</button>
            <button id="heroDetailBtn" class="btn">查看详情</button>
          </div>
        </div>
      </div>
    `;
    $('heroPlayBtn').onclick = () => playEmbyOrDemoItem(item);
    $('heroDetailBtn').onclick = () => openItemDetail(item);
  }

  async function loadHomeView() {
    if (!activeServer) {
      renderHero(emby.DEMO_LIBRARY[0]);
      $('resumeGrid').innerHTML = '';
      emby.DEMO_LIBRARY.filter((x) => x.Progress > 0).forEach((item) => $('resumeGrid').appendChild(renderPosterCard(item)));
      $('latestGrid').innerHTML = '';
      emby.DEMO_LIBRARY.forEach((item) => $('latestGrid').appendChild(renderPosterCard(item)));
      $('libraryQuickNav').innerHTML = '';
      return;
    }

    const [viewsRes, resumeRes, latestRes] = await Promise.all([
      emby.getViews(activeServer),
      emby.getResumeItems(activeServer),
      emby.getLatestItems(activeServer)
    ]);

    libraryViews = viewsRes.ok && viewsRes.data?.Items ? viewsRes.data.Items : [];
    renderSidebarLibraries();

    const resumeItems = resumeRes.ok && resumeRes.data?.Items ? resumeRes.data.Items : [];
    const latestItems = latestRes.ok && Array.isArray(latestRes.data) ? latestRes.data : [];
    cachedItems = [...resumeItems, ...latestItems];

    renderHero(latestItems[0] || resumeItems[0]);

    $('resumeGrid').innerHTML = '';
    if (!resumeItems.length) {
      $('resumeGrid').innerHTML = '<div class="empty-state">暂无继续观看记录</div>';
    } else {
      resumeItems.forEach((it) => $('resumeGrid').appendChild(renderPosterCard(it)));
    }

    $('latestGrid').innerHTML = '';
    if (!latestItems.length) {
      $('latestGrid').innerHTML = '<div class="empty-state">暂无最近添加内容</div>';
    } else {
      latestItems.forEach((it) => $('latestGrid').appendChild(renderPosterCard(it)));
    }
  }

  function renderSidebarLibraries() {
    const wrap = $('libraryQuickNav');
    if (!libraryViews.length) {
      wrap.innerHTML = '';
      return;
    }
    wrap.innerHTML = '<div class="nav-label">我的媒体库</div>';
    const group = document.createElement('div');
    group.className = 'nav-group';
    libraryViews.forEach((lib) => {
      const b = document.createElement('button');
      b.className = 'nav-item';
      b.textContent = lib.Name;
      b.onclick = () => {
        currentLibraryParentId = lib.Id;
        switchView('library');
      };
      group.appendChild(b);
    });
    wrap.appendChild(group);
  }

  async function loadLibraryView() {
    const search = $('globalSearchInput').value.trim();
    const [sortBy, sortOrder] = $('librarySortSelect').value.split(':');
    const chips = $('libraryChips');
    chips.innerHTML = '';

    const allChip = document.createElement('button');
    allChip.className = `chip ${currentLibraryParentId === '' ? 'active' : ''}`;
    allChip.textContent = '全部';
    allChip.onclick = () => { currentLibraryParentId = ''; loadLibraryView(); };
    chips.appendChild(allChip);

    if (activeServer) {
      libraryViews.forEach((v) => {
        const c = document.createElement('button');
        c.className = `chip ${currentLibraryParentId === v.Id ? 'active' : ''}`;
        c.textContent = v.Name;
        c.onclick = () => { currentLibraryParentId = v.Id; loadLibraryView(); };
        chips.appendChild(c);
      });

      $('libraryGrid').innerHTML = '<div class="empty-state">正在加载 Emby 媒体库...</div>';
      const res = await emby.getItems(activeServer, { parentId: currentLibraryParentId, search, sortBy, sortOrder });
      const items = res.ok && res.data?.Items ? res.data.Items : [];
      $('libraryGrid').innerHTML = '';
      if (!items.length) {
        $('libraryGrid').innerHTML = '<div class="empty-state">未找到匹配的影片</div>';
      } else {
        items.forEach((it) => $('libraryGrid').appendChild(renderPosterCard(it)));
      }
    } else {
      let list = [...emby.DEMO_LIBRARY];
      if (search) list = list.filter((i) => i.Name.toLowerCase().includes(search.toLowerCase()) || (i.OriginalTitle || '').toLowerCase().includes(search.toLowerCase()));
      $('libraryGrid').innerHTML = '';
      list.forEach((it) => $('libraryGrid').appendChild(renderPosterCard(it)));
    }
  }

  async function loadFavoritesView() {
    $('favoritesGrid').innerHTML = '';
    if (!activeServer) {
      const favs = emby.DEMO_LIBRARY.filter((x) => x.Favorite);
      favs.forEach((it) => $('favoritesGrid').appendChild(renderPosterCard(it)));
      return;
    }
    const res = await emby.getItems(activeServer, { favoritesOnly: true });
    const items = res.ok && res.data?.Items ? res.data.Items : [];
    if (!items.length) {
      $('favoritesGrid').innerHTML = '<div class="empty-state">暂无收藏影片</div>';
    } else {
      items.forEach((it) => $('favoritesGrid').appendChild(renderPosterCard(it)));
    }
  }

  $('librarySortSelect').onchange = () => loadLibraryView();
  $('refreshHomeBtn').onclick = () => loadHomeView();

  let searchDebounce = null;
  $('globalSearchInput').oninput = () => {
    clearTimeout(searchDebounce);
    searchDebounce = setTimeout(() => {
      switchView('library');
    }, 260);
  };

  // ==================== Detail Modal & Series Episodes ====================
  async function openItemDetail(item) {
    let detail = item;
    if (activeServer) {
      const res = await emby.getItemDetail(activeServer, item.Id);
      if (res.ok && res.data) detail = res.data;
    }

    const bgUrl = activeServer ? emby.getImageUrl(activeServer, detail.Id, 'Backdrop', 1000) : detail.Backdrop;
    $('detailHero').style.backgroundImage = `url('${bgUrl || ''}')`;

    const isFav = activeServer ? Boolean(detail.UserData?.IsFavorite) : Boolean(detail.Favorite);
    $('detailContent').innerHTML = `
      <h2 style="font-size:26px;font-weight:700;margin-bottom:6px;">${detail.Name}</h2>
      <div class="hero-meta" style="margin-bottom:14px;">
        <span>${detail.ProductionYear || ''}</span>
        ${detail.CommunityRating ? `<span>★ ${Number(detail.CommunityRating).toFixed(1)}</span>` : ''}
        <span>${(detail.Genres || []).join(' · ')}</span>
      </div>
      <div class="btn-row" style="margin-bottom:16px;">
        <button id="detailPlayBtn" class="btn btn-primary">▶ ${detail.Type === 'Series' ? '播放第 1 集' : '立即播放'}</button>
        <button id="detailFavBtn" class="btn">${isFav ? '♥ 已收藏' : '♡ 收藏'}</button>
      </div>
      <p style="font-size:13.5px;color:var(--text-secondary);line-height:1.7;margin-bottom:18px;">${detail.Overview || '暂无简介'}</p>
      <div id="episodesContainer"></div>
    `;

    $('detailModal').classList.add('open');

    $('detailFavBtn').onclick = async () => {
      if (activeServer) {
        await emby.toggleFavorite(activeServer, detail.Id, isFav);
      } else {
        detail.Favorite = !detail.Favorite;
      }
      showToast(isFav ? '已取消收藏' : '已加入收藏');
      openItemDetail(detail);
    };

    if (detail.Type === 'Series') {
      await renderEpisodesSection(detail);
    } else {
      $('detailPlayBtn').onclick = () => {
        $('detailModal').classList.remove('open');
        playEmbyOrDemoItem(detail);
      };
    }
  }

  async function renderEpisodesSection(series) {
    const container = $('episodesContainer');
    if (!activeServer) {
      const eps = series.Episodes || [];
      $('detailPlayBtn').onclick = () => {
        $('detailModal').classList.remove('open');
        playEmbyOrDemoItem({ ...series, Name: `${series.Name} · ${eps[0]?.Name || ''}` });
      };
      container.innerHTML = `<strong style="font-size:14px;">剧集列表</strong><div class="episode-list" id="epListBox"></div>`;
      const box = $('epListBox');
      eps.forEach((ep) => {
        const row = document.createElement('div');
        row.className = 'episode-row';
        row.innerHTML = `<div><div style="font-weight:600;font-size:13.5px;">${ep.Name}</div><div style="font-size:12px;color:var(--text-secondary);">${ep.Overview}</div></div><span style="font-size:12px;color:var(--text-muted);">${ep.Duration}</span>`;
        row.onclick = () => {
          $('detailModal').classList.remove('open');
          playEmbyOrDemoItem({ ...series, Name: `${series.Name} · ${ep.Name}` });
        };
        box.appendChild(row);
      });
      return;
    }

    container.innerHTML = '<div style="font-size:13px;color:var(--text-muted);">正在加载季与剧集...</div>';
    const sRes = await emby.getSeasons(activeServer, series.Id);
    const seasons = sRes.ok && sRes.data?.Items ? sRes.data.Items : [];
    if (!seasons.length) {
      container.innerHTML = '';
      return;
    }

    container.innerHTML = `<div class="chip-row" id="seasonChips" style="margin-bottom:10px;"></div><div class="episode-list" id="epListBox"></div>`;
    const loadSeasonEps = async (season) => {
      const eRes = await emby.getEpisodes(activeServer, series.Id, season.Id);
      const eps = eRes.ok && eRes.data?.Items ? eRes.data.Items : [];
      const box = $('epListBox');
      box.innerHTML = '';
      if (eps.length) {
        $('detailPlayBtn').onclick = () => {
          $('detailModal').classList.remove('open');
          playEmbyOrDemoItem(eps[0], series.Name);
        };
      }
      eps.forEach((ep) => {
        const row = document.createElement('div');
        row.className = 'episode-row';
        row.innerHTML = `<div><div style="font-weight:600;font-size:13.5px;">E${ep.IndexNumber || ''} · ${ep.Name}</div><div style="font-size:12px;color:var(--text-secondary);">${ep.Overview || ''}</div></div><span style="font-size:12px;color:var(--text-muted);">${ep.UserData?.Played ? '已看' : '播放 ▶'}</span>`;
        row.onclick = () => {
          $('detailModal').classList.remove('open');
          playEmbyOrDemoItem(ep, series.Name);
        };
        box.appendChild(row);
      });
    };

    seasons.forEach((s, idx) => {
      const chip = document.createElement('button');
      chip.className = `chip ${idx === 0 ? 'active' : ''}`;
      chip.textContent = s.Name;
      chip.onclick = () => {
        document.querySelectorAll('#seasonChips .chip').forEach((c) => c.classList.remove('active'));
        chip.classList.add('active');
        loadSeasonEps(s);
      };
      $('seasonChips').appendChild(chip);
    });
    loadSeasonEps(seasons[0]);
  }

  $('closeDetailBtn').onclick = () => $('detailModal').classList.remove('open');
  $('detailModal').onclick = (e) => { if (e.target === $('detailModal')) $('detailModal').classList.remove('open'); };

  // ==================== Settings: Emby Server Connection ====================
  let authTab = 'password';
  document.querySelectorAll('[data-auth-tab]').forEach((btn) => {
    btn.onclick = () => {
      authTab = btn.dataset.authTab;
      document.querySelectorAll('[data-auth-tab]').forEach((b) => b.classList.toggle('active', b === btn));
      $('authPanePassword').style.display = authTab === 'password' ? 'block' : 'none';
      $('authPaneApikey').style.display = authTab === 'apikey' ? 'block' : 'none';
    };
  });

  $('connectEmbyBtn').onclick = async () => {
    const url = $('embyUrlInput').value.trim();
    if (!url) return showToast('请输入 Emby 服务器地址');

    $('connectEmbyBtn').disabled = true;
    $('connectEmbyBtn').textContent = '连接中...';

    try {
      let newServer = null;
      if (authTab === 'password') {
        const username = $('embyUserInput').value.trim();
        const password = $('embyPassInput').value;
        if (!username) {
          showToast('请输入用户名');
          return;
        }
        const res = await emby.authenticateByName(url, username, password);
        if (!res.ok) {
          showToast(`连接失败：${res.error}`);
          return;
        }
        newServer = {
          id: 'srv-' + Date.now(),
          name: new URL(url).hostname,
          url,
          prefix: res.prefix,
          token: res.data.AccessToken,
          userId: res.data.User.Id,
          userName: res.data.User.Name
        };
      } else {
        const apiKey = $('embyApiKeyInput').value.trim();
        if (!apiKey) {
          showToast('请输入 API Key');
          return;
        }
        const res = await emby.connectWithApiKey(url, apiKey);
        if (!res.ok) {
          showToast(`连接失败：${res.error}`);
          return;
        }
        newServer = {
          id: 'srv-' + Date.now(),
          name: new URL(url).hostname,
          url,
          prefix: res.prefix,
          token: apiKey,
          userId: res.userId,
          userName: res.userName
        };
      }

      config.servers = [newServer, ...(config.servers || []).filter((s) => s.url !== newServer.url)];
      config.activeServerId = newServer.id;
      activeServer = newServer;
      await api.saveConfig(config);
      updateServerStatusUI();
      showToast(`已连接到 Emby (${newServer.userName})`);
      await loadHomeView();
      switchView('home');
    } catch (err) {
      showToast('服务器地址格式无效');
    } finally {
      $('connectEmbyBtn').disabled = false;
      $('connectEmbyBtn').textContent = '连接并保存';
    }
  };

  $('switchDemoBtn').onclick = async () => {
    activeServer = null;
    config.activeServerId = null;
    await api.saveConfig(config);
    updateServerStatusUI();
    await loadHomeView();
    showToast('已切换回离线演示模式');
  };

  function renderSavedServers() {
    const box = $('savedServersList');
    if (!config.servers?.length) {
      box.innerHTML = '';
      return;
    }
    box.innerHTML = '<div style="font-size:12px;color:var(--text-muted);margin-bottom:6px;">已保存的服务器</div>';
    config.servers.forEach((srv) => {
      const row = document.createElement('div');
      row.className = 'recent-row';
      row.style.padding = '8px 12px';
      row.style.marginBottom = '6px';
      const isCur = activeServer?.id === srv.id;
      row.innerHTML = `
        <div>
          <div style="font-size:13px;font-weight:600;">${srv.name} ${isCur ? '· 当前使用' : ''}</div>
          <div style="font-size:11.5px;color:var(--text-muted);">${srv.url} (${srv.userName})</div>
        </div>
        <button class="mini-btn" data-del="${srv.id}">删除</button>
      `;
      row.onclick = async (e) => {
        if (e.target.dataset.del) {
          config.servers = config.servers.filter((s) => s.id !== srv.id);
          if (activeServer?.id === srv.id) {
            activeServer = null;
            config.activeServerId = null;
          }
          await api.saveConfig(config);
          updateServerStatusUI();
          loadHomeView();
          return;
        }
        activeServer = srv;
        config.activeServerId = srv.id;
        await api.saveConfig(config);
        updateServerStatusUI();
        await loadHomeView();
        showToast(`已切换至 ${srv.name}`);
      };
      box.appendChild(row);
    });
  }

  // Playback settings bindings
  $('preferDirectPlayChk').checked = config.playback.preferDirectPlay;
  $('preferDirectPlayChk').onchange = (e) => { config.playback.preferDirectPlay = e.target.checked; api.saveConfig(config); };
  $('autoCompanionSubChk').checked = config.subtitles.autoLoadCompanion;
  $('autoCompanionSubChk').onchange = (e) => { config.subtitles.autoLoadCompanion = e.target.checked; api.saveConfig(config); };
  $('externalPlayerInput').value = config.playback.externalPlayerPath || '';
  $('browseExtPlayerBtn').onclick = async () => {
    const fp = await api.selectExternalPlayer();
    if (fp) {
      config.playback.externalPlayerPath = fp;
      $('externalPlayerInput').value = fp;
      await api.saveConfig(config);
      showToast('已配置外部播放器');
    }
  };

  // ==================== Local Video & Subtitle Drag/Drop ====================
  function renderRecentLocal() {
    const list = $('recentLocalList');
    const recents = config.recentLocal || [];
    list.innerHTML = '';
    if (!recents.length) {
      list.innerHTML = '<div class="empty-state">暂无本地播放记录</div>';
      return;
    }
    recents.forEach((item) => {
      const row = document.createElement('div');
      row.className = 'recent-row';
      row.innerHTML = `
        <div>
          <div style="font-weight:600;font-size:13.5px;">${item.name}</div>
          <div style="font-size:12px;color:var(--text-muted);">${item.path}</div>
        </div>
        <span style="font-size:12px;color:var(--text-secondary);">播放 ▶</span>
      `;
      row.onclick = () => playLocalVideoFile(item.path, item.name);
      list.appendChild(row);
    });
  }

  async function playLocalVideoFile(filePath, fileName) {
    // Save to recent local list
    config.recentLocal = [{ path: filePath, name: fileName }, ...(config.recentLocal || []).filter((x) => x.path !== filePath)].slice(0, 12);
    api.saveConfig(config);

    const fileUrl = api.getLocalStreamUrl(filePath);
    openPlayerBase({
      title: fileName,
      subtitle: '本地视频播放',
      mediaUrl: fileUrl,
      isDemo: false
    });

    // Auto-discover companion subtitles in same folder
    if (config.subtitles.autoLoadCompanion) {
      const comps = await api.findCompanionSubtitles(filePath);
      for (const sub of comps) {
        await addLocalSubtitleFromPath(sub.path, sub.name);
      }
      if (comps.length) {
        showToast(`已自动加载 ${comps.length} 条同目录字幕`);
      }
    }
  }

  $('openLocalVideoBtn').onclick = async () => {
    const res = await api.openVideoDialog();
    if (res) playLocalVideoFile(res.path, res.name);
  };

  $('openDemoPlayerBtn').onclick = () => playEmbyOrDemoItem(emby.DEMO_LIBRARY[0]);

  const dropzone = $('localDropzone');
  ['dragenter', 'dragover'].forEach((ev) => {
    dropzone.addEventListener(ev, (e) => { e.preventDefault(); dropzone.classList.add('drag-over'); });
  });
  ['dragleave', 'drop'].forEach((ev) => {
    dropzone.addEventListener(ev, (e) => { e.preventDefault(); dropzone.classList.remove('drag-over'); });
  });
  dropzone.addEventListener('drop', async (e) => {
    const files = Array.from(e.dataTransfer.files || []);
    const subExts = ['srt', 'ass', 'ssa', 'vtt', 'lrc', 'sub'];
    let videoFile = null;
    const subFiles = [];
    for (const f of files) {
      const ext = f.name.split('.').pop().toLowerCase();
      if (subExts.includes(ext)) subFiles.push(f);
      else if (!videoFile) videoFile = f;
    }
    if (videoFile) {
      const blobUrl = URL.createObjectURL(videoFile);
      openPlayerBase({
        title: videoFile.name,
        subtitle: '本地视频播放 (拖入)',
        mediaUrl: blobUrl,
        isDemo: false
      });
      for (const sf of subFiles) {
        await addLocalSubtitleFromBrowserFile(sf);
      }
      if (subFiles.length) showToast(`已加载 ${subFiles.length} 条拖入字幕`);
    } else if (subFiles.length && playerState.open) {
      for (const sf of subFiles) {
        await addLocalSubtitleFromBrowserFile(sf);
      }
      showToast(`已加载 ${subFiles.length} 条拖入字幕`);
    }
  });

  // Also allow dragging subtitles directly onto the playing video stage
  $('playerStage').addEventListener('dragover', (e) => e.preventDefault());
  $('playerStage').addEventListener('drop', async (e) => {
    e.preventDefault();
    const files = Array.from(e.dataTransfer.files || []);
    for (const f of files) {
      const ext = f.name.split('.').pop().toLowerCase();
      if (['srt', 'ass', 'ssa', 'vtt', 'lrc', 'sub'].includes(ext)) {
        await addLocalSubtitleFromBrowserFile(f);
        showToast(`已加载外挂字幕：${f.name}`);
      }
    }
  });

  // ==================== Player Engine (Emby Direct / HLS / Demo) ====================
  const video = $('videoEl');

  function cleanupPlayerMedia() {
    if (hlsInstance) {
      hlsInstance.destroy();
      hlsInstance = null;
    }
    if (demoCanvasTimer) {
      cancelAnimationFrame(demoCanvasTimer);
      demoCanvasTimer = null;
    }
    clearInterval(progressReportTimer);
    video.pause();
    video.srcObject = null;
    video.removeAttribute('src');
    video.load();
  }

  function createOfflineDemoStream(title) {
    const canvas = document.createElement('canvas');
    canvas.width = 1280;
    canvas.height = 720;
    const ctx = canvas.getContext('2d');
    let startTs = performance.now();

    function drawFrame(now) {
      const t = (now - startTs) / 1000;
      const g = ctx.createLinearGradient(0, 0, 1280, 720);
      g.addColorStop(0, '#0d1017');
      g.addColorStop(1, '#1a202c');
      ctx.fillStyle = g;
      ctx.fillRect(0, 0, 1280, 720);

      // Subtle animated geometric light waves
      ctx.strokeStyle = 'rgba(255,255,255,0.08)';
      ctx.lineWidth = 2;
      for (let i = 0; i < 6; i++) {
        ctx.beginPath();
        const r = 120 + i * 55 + Math.sin(t * 0.9 + i) * 14;
        ctx.arc(640, 320, r, 0, Math.PI * 2);
        ctx.stroke();
      }

      ctx.fillStyle = 'rgba(255,255,255,0.92)';
      ctx.font = '600 42px "Segoe UI", "Microsoft YaHei UI", sans-serif';
      ctx.textAlign = 'center';
      ctx.fillText(title, 640, 305);

      ctx.fillStyle = 'rgba(255,255,255,0.48)';
      ctx.font = '400 18px "Segoe UI", sans-serif';
      ctx.fillText('LUMINA EMBY · OFFLINE CINEMA PREVIEW', 640, 348);

      demoCanvasTimer = requestAnimationFrame(drawFrame);
    }
    demoCanvasTimer = requestAnimationFrame(drawFrame);

    // Record a 36s synthetic video or stream via MediaStream?
    // MediaStream has infinite duration (no seeking). Better: generate a lightweight real WebM/Canvas playback timer OR loopable HTML5 video?
    // Using MediaRecorder for 0.1s is tricky; instead, we can synthesize a tiny silent WebM or control virtual timeline cleanly,
    // OR even cleaner: record 1s? No—let's check! In Chromium/Electron, canvas.captureStream(30) works great, AND we can pair it with a virtual 36s seekable demo clock!
    return canvas.captureStream(30);
  }

  let demoVirtualTime = 0;
  let demoDuration = 36;
  let demoPlaying = false;
  let demoLastTick = 0;

  function getCurrentPlaybackTime() {
    return playerState.isDemo ? demoVirtualTime : (video.currentTime || 0);
  }

  function getCurrentDuration() {
    return playerState.isDemo ? demoDuration : (video.duration || 0);
  }

  function seekToTime(sec) {
    const dur = getCurrentDuration();
    const target = Math.max(0, Math.min(dur || sec, sec));
    if (playerState.isDemo) {
      demoVirtualTime = target;
      renderActiveSubtitles();
      updateTimelineUI();
    } else {
      video.currentTime = target;
    }
  }

  function openPlayerBase({ title, subtitle, mediaUrl, hlsUrl = '', isDemo = false, item = null, mediaSource = null }) {
    cleanupPlayerMedia();

    playerState.open = true;
    playerState.isDemo = isDemo;
    playerState.item = item;
    playerState.mediaSource = mediaSource;
    playerState.currentMediaUrl = mediaUrl || hlsUrl;
    playerState.tracks = [];
    playerState.primaryTrackId = '';
    playerState.secondaryTrackId = '';
    playerState.offsetPrimary = 0;
    playerState.offsetSecondary = 0;
    playerState.abStart = null;
    playerState.abEnd = null;
    playerState.repeatCueIndex = -1;
    playerState.activePrimaryCueIdx = -1;

    $('playerTitle').textContent = title;
    $('playerSubTitle').textContent = subtitle || '';
    $('playerOverlay').classList.add('open');
    $('extPlayNowBtn').style.display = config.playback.externalPlayerPath && !isDemo ? 'inline-flex' : 'none';
    $('audioTrackWrap').style.display = 'none';
    $('timelineAb').style.display = 'none';
    $('abLoopBtn').classList.remove('active');
    $('repeatCueBtn').classList.remove('active');
    updateOffsetLabels();
    refreshTrackSelectors();
    renderTranscriptList();
    applySubtitleStyleToDOM();

    video.volume = config.playback.volume ?? 0.9;
    $('volumeSlider').value = video.volume;

    if (isDemo) {
      demoVirtualTime = 0;
      demoPlaying = true;
      demoLastTick = performance.now();
      video.srcObject = createOfflineDemoStream(title);
      video.muted = true;
      video.play().catch(() => {});
      $('playPauseBtn').textContent = '⏸';
    } else {
      video.muted = false;
      attachVideoSource(mediaUrl, hlsUrl);
    }

    wakeOSD();
  }

  function attachVideoSource(directUrl, hlsUrl) {
    const preferDirect = config.playback.preferDirectPlay && directUrl;
    if (preferDirect) {
      video.src = directUrl;
      video.play().catch(() => {
        if (hlsUrl) loadHlsSource(hlsUrl);
      });
      video.onerror = () => {
        if (hlsUrl && video.src === directUrl) {
          showToast('直连格式不支持，自动切换 Emby 兼容转码流...');
          loadHlsSource(hlsUrl);
        }
      };
    } else if (hlsUrl) {
      loadHlsSource(hlsUrl);
    }
  }

  function loadHlsSource(hlsUrl) {
    if (typeof Hls !== 'undefined' && Hls.isSupported()) {
      if (hlsInstance) hlsInstance.destroy();
      hlsInstance = new Hls({ maxBufferLength: 30 });
      hlsInstance.loadSource(hlsUrl);
      hlsInstance.attachMedia(video);
      hlsInstance.on(Hls.Events.MANIFEST_PARSED, () => video.play().catch(() => {}));
    } else {
      video.src = hlsUrl;
      video.play().catch(() => {});
    }
  }

  async function playEmbyOrDemoItem(item, parentTitle = '') {
    if (!activeServer) {
      openPlayerBase({
        title: item.Name,
        subtitle: item.OriginalTitle || '双语字幕演示',
        isDemo: true,
        item
      });
      addSubtitleTrack('内置中文 (SRT)', emby.DEMO_SUB_ZH, null, 'utf-8', 'demo', 'demo.zh.srt');
      addSubtitleTrack('Built-in English (SRT)', emby.DEMO_SUB_EN, null, 'utf-8', 'demo', 'demo.en.srt');
      return;
    }

    showToast('正在获取 Emby 媒体流与字幕轨...');
    const pbRes = await emby.getPlaybackInfo(activeServer, item.Id);
    if (!pbRes.ok || !pbRes.data?.MediaSources?.length) {
      showToast('获取播放信息失败，请检查 Emby 权限');
      return;
    }
    const ms = pbRes.data.MediaSources[0];
    const { directUrl, mp4TranscodeUrl } = emby.buildStreamUrls(activeServer, item.Id, ms);

    openPlayerBase({
      title: parentTitle ? `${parentTitle} · ${item.Name}` : item.Name,
      subtitle: `${ms.Container?.toUpperCase() || 'STREAM'} · ${activeServer.name}`,
      mediaUrl: directUrl,
      hlsUrl: mp4TranscodeUrl,
      isDemo: false,
      item,
      mediaSource: ms
    });

    // Resume saved Emby position
    if (item.UserData?.PlaybackPositionTicks > 0) {
      const resumeSec = item.UserData.PlaybackPositionTicks / 10000000;
      video.addEventListener('loadedmetadata', () => {
        if (resumeSec > 5 && resumeSec < (video.duration - 15)) {
          video.currentTime = resumeSec;
          showToast(`已从 ${formatTime(resumeSec)} 继续播放`);
        }
      }, { once: true });
    }

    // Audio streams selector
    const audioStreams = (ms.MediaStreams || []).filter((s) => s.Type === 'Audio');
    if (audioStreams.length > 1) {
      $('audioTrackWrap').style.display = 'block';
      $('audioTrackSelect').innerHTML = audioStreams
        .map((a) => `<option value="${a.Index}">${a.DisplayTitle || a.Language || `音轨 #${a.Index}`}</option>`)
        .join('');
      $('audioTrackSelect').onchange = () => {
        const curT = video.currentTime;
        const idx = Number($('audioTrackSelect').value);
        const urls = emby.buildStreamUrls(activeServer, item.Id, ms, idx);
        loadHlsSource(urls.mp4TranscodeUrl);
        video.addEventListener('loadedmetadata', () => { video.currentTime = curT; }, { once: true });
        showToast('已切换音轨');
      };
    }

    // Load Emby remote/embedded text subtitles automatically
    const subStreams = (ms.MediaStreams || []).filter((s) => s.Type === 'Subtitle' && s.IsTextSubtitleStream !== false);
    for (const s of subStreams.slice(0, 6)) {
      const url = emby.buildSubtitleUrl(activeServer, item.Id, ms.Id, s.Index, 'vtt');
      const res = await api.embyRequest({ url, responseType: 'text' });
      if (res.ok && res.data) {
        const label = s.DisplayTitle || `${s.Language || '未知语言'} (#${s.Index})`;
        addSubtitleTrack(label, res.data, null, 'utf-8', 'emby', `${label}.vtt`);
      }
    }

    // Periodic progress report to Emby
    progressReportTimer = setInterval(() => {
      if (playerState.open && !playerState.isDemo && playerState.item) {
        emby.reportProgress(activeServer, playerState.item.Id, ms.Id, video.currentTime, video.paused);
      }
    }, 10000);
  }

  function closePlayer() {
    if (playerState.fullscreen) api.setFullScreen(false);

    cleanupPlayerMedia();
    playerState.open = false;
    $('playerOverlay').classList.remove('open');
    $('subtitlePopover').classList.remove('open');
    $('videoToolsPopover').classList.remove('open');
    $('transcriptSidebar').classList.remove('open');
  }

  $('playerBackBtn').onclick = closePlayer;

  $('extPlayNowBtn').onclick = async () => {
    const res = await api.launchExternalPlayer({
      playerPath: config.playback.externalPlayerPath,
      mediaUrl: playerState.currentMediaUrl
    });
    if (!res.ok) showToast(res.error);
    else showToast('已调用外部播放器');
  };

  // ==================== Subtitle Track Management & Studio ====================
  function addSubtitleTrack(label, text, rawBuffer = null, encoding = 'utf-8', source = 'local', filename = '') {
    const cues = subEngine.parseSubtitle(text, filename || label);
    if (!cues.length) {
      showToast(`字幕 ${label} 未解析到有效时间轴`);
      return;
    }
    const id = 'sub-' + Date.now() + '-' + Math.random().toString(36).slice(2, 6);
    playerState.tracks.push({ id, label, cues, rawBuffer, encoding, source, filename: filename || label });

    // Auto-assign to primary then secondary slot
    if (!playerState.primaryTrackId) {
      playerState.primaryTrackId = id;
    } else if (!playerState.secondaryTrackId) {
      playerState.secondaryTrackId = id;
    }

    refreshTrackSelectors();
    renderTranscriptList();
    renderActiveSubtitles();
  }

  async function addLocalSubtitleFromPath(filePath, fileName) {
    const res = await api.readFileBuffer(filePath);
    if (!res.ok) {
      showToast(`读取字幕失败：${res.error}`);
      return;
    }
    const uint8 = new Uint8Array(res.data);
    const decoded = subEngine.decodeBufferSmart(uint8, 'auto');
    addSubtitleTrack(`${fileName} [${decoded.encoding.toUpperCase()}]`, decoded.text, uint8, decoded.encoding, 'local', fileName);
  }

  async function addLocalSubtitleFromBrowserFile(file) {
    const ab = await file.arrayBuffer();
    const uint8 = new Uint8Array(ab);
    const decoded = subEngine.decodeBufferSmart(uint8, 'auto');
    addSubtitleTrack(`${file.name} [${decoded.encoding.toUpperCase()}]`, decoded.text, uint8, decoded.encoding, 'local', file.name);
  }

  function getTrackById(id) {
    return playerState.tracks.find((t) => t.id === id) || null;
  }

  function refreshTrackSelectors() {
    const makeOpts = (selectedId) => {
      const opts = ['<option value="">关闭</option>'];
      playerState.tracks.forEach((t) => {
        opts.push(`<option value="${t.id}" ${t.id === selectedId ? 'selected' : ''}>${t.label} (${t.cues.length}条)</option>`);
      });
      return opts.join('');
    };
    $('primaryTrackSelect').innerHTML = makeOpts(playerState.primaryTrackId);
    $('secondaryTrackSelect').innerHTML = makeOpts(playerState.secondaryTrackId);
  }

  $('primaryTrackSelect').onchange = (e) => {
    playerState.primaryTrackId = e.target.value;
    renderTranscriptList();
    renderActiveSubtitles();
  };

  $('secondaryTrackSelect').onchange = (e) => {
    playerState.secondaryTrackId = e.target.value;
    renderTranscriptList();
    renderActiveSubtitles();
  };

  function swapDualSubtitles() {
    const tmpId = playerState.primaryTrackId;
    playerState.primaryTrackId = playerState.secondaryTrackId;
    playerState.secondaryTrackId = tmpId;

    const tmpOff = playerState.offsetPrimary;
    playerState.offsetPrimary = playerState.offsetSecondary;
    playerState.offsetSecondary = tmpOff;

    refreshTrackSelectors();
    updateOffsetLabels();
    renderTranscriptList();
    renderActiveSubtitles();
    showToast('已互换主 / 副双语字幕');
  }

  $('swapDualSubBtn').onclick = swapDualSubtitles;

  $('subVisibleToggleBtn').onclick = () => {
    playerState.subVisible = !playerState.subVisible;
    $('subVisibleToggleBtn').textContent = playerState.subVisible ? '已开启' : '已隐藏';
    $('subVisibleToggleBtn').classList.toggle('active', playerState.subVisible);
    renderActiveSubtitles();
  };

  function updateOffsetLabels() {
    const fmt = (v) => `${v >= 0 ? '+' : ''}${v.toFixed(1)}s`;
    $('primaryOffsetVal').textContent = fmt(playerState.offsetPrimary);
    $('secondaryOffsetVal').textContent = fmt(playerState.offsetSecondary);
  }

  document.querySelectorAll('[data-offset-target]').forEach((btn) => {
    btn.onclick = () => {
      const delta = parseFloat(btn.dataset.delta);
      if (btn.dataset.offsetTarget === 'primary') {
        playerState.offsetPrimary = Math.round((playerState.offsetPrimary + delta) * 10) / 10;
      } else {
        playerState.offsetSecondary = Math.round((playerState.offsetSecondary + delta) * 10) / 10;
      }
      updateOffsetLabels();
      renderActiveSubtitles();
    };
  });

  $('loadLocalSubBtn').onclick = async () => {
    const files = await api.openSubtitleDialog();
    for (const f of files) {
      await addLocalSubtitleFromPath(f.path, f.name);
    }
    if (files.length) showToast(`已加载 ${files.length} 个外挂字幕`);
  };

  $('redecodeSubBtn').onclick = () => {
    const enc = $('subEncodingSelect').value;
    const t = getTrackById(playerState.primaryTrackId) || getTrackById(playerState.secondaryTrackId);
    if (!t || !t.rawBuffer) {
      showToast('仅本地外挂字幕支持重新指定字符编码');
      return;
    }
    const decoded = subEngine.decodeBufferSmart(t.rawBuffer, enc);
    t.cues = subEngine.parseSubtitle(decoded.text, t.filename);
    t.encoding = decoded.encoding;
    t.label = `${t.filename} [${decoded.encoding.toUpperCase()}]`;
    refreshTrackSelectors();
    renderTranscriptList();
    renderActiveSubtitles();
    showToast(`已使用 ${decoded.encoding.toUpperCase()} 重新解码`);
  };

  $('exportDualSrtBtn').onclick = async () => {
    const pTrack = getTrackById(playerState.primaryTrackId);
    const sTrack = getTrackById(playerState.secondaryTrackId);
    if (!pTrack) return showToast('请先选择主字幕轨道');
    const srt = subEngine.exportToSRT(pTrack.cues, sTrack ? sTrack.cues : null, playerState.offsetPrimary, playerState.offsetSecondary);
    const res = await api.saveTextFile({
      content: srt,
      defaultName: `${$('playerTitle').textContent || 'subtitles'}.dual.srt`,
      filterName: 'SRT 字幕文件',
      ext: 'srt'
    });
    if (res.ok) showToast('双语 SRT 字幕已导出');
  };

  // Emby Remote Online Subtitles Search
  $('searchRemoteSubBtn').onclick = async () => {
    if (!activeServer || !playerState.item) {
      showToast('请先连接真实 Emby 服务器并播放影片');
      return;
    }
    const lang = $('embyRemoteSubLang').value;
    const box = $('remoteSubResults');
    box.innerHTML = '<div style="font-size:12px;color:var(--text-muted);">正在向 Emby 请求在线字幕...</div>';
    const res = await emby.searchRemoteSubtitles(activeServer, playerState.item.Id, lang);
    if (!res.ok || !Array.isArray(res.data) || !res.data.length) {
      box.innerHTML = '<div style="font-size:12px;color:var(--text-muted);">未检索到可用在线字幕（请确认 Emby 已安装 OpenSubtitles 等字幕插件）</div>';
      return;
    }
    box.innerHTML = '';
    res.data.slice(0, 12).forEach((sub) => {
      const row = document.createElement('div');
      row.className = 'recent-row';
      row.style.padding = '7px 10px';
      row.innerHTML = `
        <div style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;max-width:240px;font-size:12px;" title="${sub.Name}">${sub.Name}</div>
        <button class="mini-btn">下载</button>
      `;
      row.querySelector('button').onclick = async () => {
        const dRes = await emby.downloadRemoteSubtitle(activeServer, playerState.item.Id, sub.Id);
        if (dRes.ok) showToast('字幕已下载至 Emby 服务器，重新打开影片即可加载');
        else showToast('下载失败');
      };
      box.appendChild(row);
    });
  };

  // ==================== Subtitle Style Studio ====================
  function buildPresetChips() {
    const wrap = $('presetChips');
    wrap.innerHTML = '';
    Object.entries(subEngine.PRESETS).forEach(([key, preset]) => {
      const b = document.createElement('button');
      b.className = `mini-btn ${config.subtitles.preset === key ? 'active' : ''}`;
      b.textContent = preset.name;
      b.onclick = () => {
        config.subtitles = { ...config.subtitles, ...preset, preset: key };
        syncStyleControlsFromConfig();
        applySubtitleStyleToDOM();
        api.saveConfig(config);
        buildPresetChips();
      };
      wrap.appendChild(b);
    });
  }

  function syncStyleControlsFromConfig() {
    const s = config.subtitles;
    $('subFontFamily').value = s.fontFamily;
    $('subFontSize').value = s.fontSize;
    $('valFontSize').textContent = s.fontSize;
    $('subSecScale').value = Math.round(s.secondaryScale * 100);
    $('valSecScale').textContent = Math.round(s.secondaryScale * 100);
    $('subBottomOffset').value = s.bottomOffset;
    $('valBottomOffset').textContent = s.bottomOffset;
    $('subPrimaryColor').value = s.primaryColor;
    $('subSecondaryColor').value = s.secondaryColor;
    $('subStrokeWidth').value = s.strokeWidth;
    $('valStroke').textContent = s.strokeWidth;
    $('subBgOpacity').value = Math.round(s.bgOpacity * 100);
    $('valBgOpacity').textContent = Math.round(s.bgOpacity * 100);
    $('subBoldChk').checked = Boolean(s.bold);
  }

  function applySubtitleStyleToDOM() {
    const s = config.subtitles;
    const stage = $('subtitleStage');
    const box = $('subtitleBox');
    const pLine = $('subPrimaryLine');
    const sLine = $('subSecondaryLine');

    stage.style.bottom = `${s.bottomOffset}%`;
    box.style.backgroundColor = `rgba(0, 0, 0, ${s.bgOpacity})`;
    box.style.backdropFilter = s.bgBlur > 0 && s.bgOpacity > 0 ? `blur(${s.bgBlur}px)` : 'none';
    box.style.gap = `${s.lineGap || 6}px`;
    box.classList.toggle('blind-mode', playerState.blindMode);

    const strokeCss = s.strokeWidth > 0 ? `${s.strokeWidth}px ${s.strokeColor}` : '0px transparent';
    const shadowCss = s.shadowBlur > 0 ? `0 2px ${s.shadowBlur}px rgba(0,0,0,0.92)` : 'none';

    [pLine, sLine].forEach((el, idx) => {
      el.style.fontFamily = s.fontFamily;
      el.style.fontWeight = s.bold ? '700' : '500';
      el.style.fontSize = idx === 0 ? `${s.fontSize}px` : `${Math.round(s.fontSize * s.secondaryScale)}px`;
      el.style.color = idx === 0 ? s.primaryColor : s.secondaryColor;
      el.style.webkitTextStroke = strokeCss;
      el.style.paintOrder = 'stroke fill';
      el.style.textShadow = shadowCss;
    });
  }

  const bindStyleInput = (id, handler) => {
    $(id).oninput = (e) => {
      handler(e.target);
      applySubtitleStyleToDOM();
      api.saveConfig(config);
    };
  };

  bindStyleInput('subFontFamily', (el) => { config.subtitles.fontFamily = el.value; });
  bindStyleInput('subFontSize', (el) => { config.subtitles.fontSize = Number(el.value); $('valFontSize').textContent = el.value; });
  bindStyleInput('subSecScale', (el) => { config.subtitles.secondaryScale = Number(el.value) / 100; $('valSecScale').textContent = el.value; });
  bindStyleInput('subBottomOffset', (el) => { config.subtitles.bottomOffset = Number(el.value); $('valBottomOffset').textContent = el.value; });
  bindStyleInput('subPrimaryColor', (el) => { config.subtitles.primaryColor = el.value; });
  bindStyleInput('subSecondaryColor', (el) => { config.subtitles.secondaryColor = el.value; });
  bindStyleInput('subStrokeWidth', (el) => { config.subtitles.strokeWidth = Number(el.value); $('valStroke').textContent = el.value; });
  bindStyleInput('subBgOpacity', (el) => { config.subtitles.bgOpacity = Number(el.value) / 100; $('valBgOpacity').textContent = el.value; });
  bindStyleInput('subBoldChk', (el) => { config.subtitles.bold = el.checked; });

  // Popover tab switching
  document.querySelectorAll('[data-sub-tab]').forEach((tab) => {
    tab.onclick = () => {
      document.querySelectorAll('[data-sub-tab]').forEach((t) => t.classList.toggle('active', t === tab));
      document.querySelectorAll('.pop-pane').forEach((p) => p.classList.toggle('active', p.id === `subPane-${tab.dataset.subTab}`));
    };
  });

  // ==================== Render Subtitles & Interactive Transcript ====================
  function renderActiveSubtitles() {
    const box = $('subtitleBox');
    const pEl = $('subPrimaryLine');
    const sEl = $('subSecondaryLine');

    if (!playerState.subVisible) {
      box.style.display = 'none';
      return;
    }

    const t = getCurrentPlaybackTime();
    const pTrack = getTrackById(playerState.primaryTrackId);
    const sTrack = getTrackById(playerState.secondaryTrackId);

    const pActive = pTrack ? subEngine.findActiveCues(pTrack.cues, t, playerState.offsetPrimary) : [];
    const sActive = sTrack ? subEngine.findActiveCues(sTrack.cues, t, playerState.offsetSecondary) : [];

    const pText = pActive.map((c) => c.text).join('\n');
    const sText = sActive.map((c) => c.text).join('\n');

    if (!pText && !sText) {
      box.style.display = 'none';
    } else {
      box.style.display = 'inline-flex';
      pEl.textContent = pText;
      pEl.style.display = pText ? 'block' : 'none';
      sEl.textContent = sText;
      sEl.style.display = sText ? 'block' : 'none';

      const isTop = pActive.some((c) => c.top);
      $('subtitleStage').classList.toggle('top-align', isTop);
    }

    // Highlight active cue in Transcript Sidebar
    const nextIdx = pActive.length ? pActive[0].index : -1;
    if (nextIdx !== playerState.activePrimaryCueIdx) {
      playerState.activePrimaryCueIdx = nextIdx;
      document.querySelectorAll('.ts-cue.active').forEach((el) => el.classList.remove('active'));
      if (nextIdx >= 0) {
        const el = document.querySelector(`.ts-cue[data-idx="${nextIdx}"]`);
        if (el) {
          el.classList.add('active');
          if ($('transcriptSidebar').classList.contains('open')) {
            el.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
          }
        }
      }
    }
  }

  function renderTranscriptList() {
    const list = $('transcriptList');
    const pTrack = getTrackById(playerState.primaryTrackId);
    const sTrack = getTrackById(playerState.secondaryTrackId);
    const keyword = $('transcriptSearchInput').value.trim().toLowerCase();

    list.innerHTML = '';
    if (!pTrack || !pTrack.cues.length) {
      list.innerHTML = '<div class="empty-state">加载字幕后，可在此检索台词、点击跳转与单句复读</div>';
      return;
    }

    const frag = document.createDocumentFragment();
    pTrack.cues.forEach((cue, idx) => {
      const mid = (cue.start + cue.end) / 2 + playerState.offsetPrimary;
      const secMatch = sTrack ? subEngine.findActiveCues(sTrack.cues, mid, playerState.offsetSecondary) : [];
      const secText = secMatch.map((x) => x.text).join(' ');

      if (keyword && !cue.text.toLowerCase().includes(keyword) && !secText.toLowerCase().includes(keyword)) {
        return;
      }

      const row = document.createElement('div');
      row.className = 'ts-cue';
      row.dataset.idx = idx;
      row.innerHTML = `
        <div class="ts-cue-meta">
          <span>${formatTime(cue.start + playerState.offsetPrimary)}</span>
          <span class="copy-cue-btn" title="复制台词">复制</span>
        </div>
        <div class="ts-cue-primary">${cue.text}</div>
        ${secText ? `<div class="ts-cue-secondary">${secText}</div>` : ''}
      `;
      row.onclick = (e) => {
        if (e.target.classList.contains('copy-cue-btn')) {
          navigator.clipboard.writeText(secText ? `${cue.text}\n${secText}` : cue.text);
          showToast('已复制台词');
          return;
        }
        seekToTime(cue.start + playerState.offsetPrimary + 0.02);
        if (playerState.repeatCueIndex >= 0) {
          playerState.repeatCueIndex = idx;
        }
      };
      frag.appendChild(row);
    });
    list.appendChild(frag);
  }

  $('transcriptSearchInput').oninput = () => renderTranscriptList();

  $('repeatCueBtn').onclick = () => {
    if (playerState.repeatCueIndex >= 0) {
      playerState.repeatCueIndex = -1;
      $('repeatCueBtn').classList.remove('active');
      showToast('已关闭单句循环');
    } else if (playerState.activePrimaryCueIdx >= 0) {
      playerState.repeatCueIndex = playerState.activePrimaryCueIdx;
      $('repeatCueBtn').classList.add('active');
      showToast('已开启当前台词单句循环');
    } else {
      showToast('当前位置无台词可循环');
    }
  };

  // ==================== Player Controls & Main Loop ====================
  function togglePlayPause() {
    if (playerState.isDemo) {
      demoPlaying = !demoPlaying;
      demoLastTick = performance.now();
      $('playPauseBtn').textContent = demoPlaying ? '⏸' : '▶';
    } else {
      if (video.paused) video.play().catch(() => {});
      else video.pause();
    }
  }

  video.onplay = () => { $('playPauseBtn').textContent = '⏸'; };
  video.onpause = () => { $('playPauseBtn').textContent = '▶'; };

  $('playPauseBtn').onclick = togglePlayPause;
  $('videoEl').onclick = () => {
    $('subtitlePopover').classList.remove('open');
    $('videoToolsPopover').classList.remove('open');
    togglePlayPause();
  };
  $('videoEl').ondblclick = () => api.setFullScreen(!playerState.fullscreen);

  $('seekBackBtn').onclick = () => seekToTime(getCurrentPlaybackTime() - (config.playback.skipStep || 10));
  $('seekFwdBtn').onclick = () => seekToTime(getCurrentPlaybackTime() + (config.playback.skipStep || 10));

  $('volumeSlider').oninput = (e) => {
    video.volume = Number(e.target.value);
    video.muted = video.volume === 0;
    config.playback.volume = video.volume;
    $('muteBtn').textContent = video.muted ? '🔇' : '🔊';
  };

  $('muteBtn').onclick = () => {
    video.muted = !video.muted;
    $('muteBtn').textContent = video.muted ? '🔇' : '🔊';
  };

  $('speedBtn').onclick = () => {
    playerState.speedIdx = (playerState.speedIdx + 1) % playerState.speeds.length;
    const sp = playerState.speeds[playerState.speedIdx];
    video.playbackRate = sp;
    $('speedBtn').textContent = `${sp.toFixed(sp % 1 === 0 ? 1 : 2)}x`;
  };

  $('abLoopBtn').onclick = () => {
    const t = getCurrentPlaybackTime();
    if (playerState.abStart === null) {
      playerState.abStart = t;
      $('abLoopBtn').classList.add('active');
      showToast(`已设置 A 点 (${formatTime(t)})，再次点击设置 B 点`);
    } else if (playerState.abEnd === null) {
      if (t <= playerState.abStart + 0.5) return showToast('B 点需晚于 A 点');
      playerState.abEnd = t;
      updateABIndicator();
      showToast(`A-B 复读已开启 (${formatTime(playerState.abStart)} - ${formatTime(playerState.abEnd)})`);
    } else {
      playerState.abStart = null;
      playerState.abEnd = null;
      $('timelineAb').style.display = 'none';
      $('abLoopBtn').classList.remove('active');
      showToast('已关闭 A-B 复读');
    }
  };

  function updateABIndicator() {
    const dur = getCurrentDuration();
    if (!dur || playerState.abStart === null || playerState.abEnd === null) return;
    const leftPct = (playerState.abStart / dur) * 100;
    const widthPct = ((playerState.abEnd - playerState.abStart) / dur) * 100;
    $('timelineAb').style.left = `${leftPct}%`;
    $('timelineAb').style.width = `${widthPct}%`;
    $('timelineAb').style.display = 'block';
  }

  $('blindSubBtn').onclick = () => {
    playerState.blindMode = !playerState.blindMode;
    $('blindSubBtn').classList.toggle('active', playerState.blindMode);
    applySubtitleStyleToDOM();
    showToast(playerState.blindMode ? '盲听遮罩已开启（鼠标移至字幕可偷看）' : '已关闭盲听遮罩');
  };

  // Burn-in Subtitle Screenshot
  $('screenshotBtn').onclick = async () => {
    try {
      const w = video.videoWidth || 1280;
      const h = video.videoHeight || 720;
      const canvas = document.createElement('canvas');
      canvas.width = w;
      canvas.height = h;
      const ctx = canvas.getContext('2d');
      ctx.drawImage(video, 0, 0, w, h);

      if (playerState.subVisible) {
        const pText = $('subPrimaryLine').style.display !== 'none' ? $('subPrimaryLine').textContent : '';
        const sText = $('subSecondaryLine').style.display !== 'none' ? $('subSecondaryLine').textContent : '';
        subEngine.drawSubtitlesOnCanvas(ctx, w, h, pText, sText, config.subtitles);
      }

      const dataUrl = canvas.toDataURL('image/png');
      const res = await api.saveScreenshot({
        dataUrl,
        defaultName: `Lumina_${($('playerTitle').textContent || 'shot').replace(/[\\/:*?"<>|]/g, '_')}_${Math.floor(getCurrentPlaybackTime())}s.png`
      });
      if (res.ok) showToast('带字幕高清截图已保存');
    } catch (err) {
      showToast('截图失败：当前视频源暂不支持画布导出');
    }
  };

  // Popovers & Sidebar Toggles
  $('subtitleStudioBtn').onclick = () => {
    $('videoToolsPopover').classList.remove('open');
    $('subtitlePopover').classList.toggle('open');
  };
  $('videoToolsBtn').onclick = () => {
    $('subtitlePopover').classList.remove('open');
    $('videoToolsPopover').classList.toggle('open');
  };
  $('toggleTranscriptBtn').onclick = () => $('transcriptSidebar').classList.toggle('open');
  $('closeTranscriptBtn').onclick = () => $('transcriptSidebar').classList.remove('open');
  $('fullscreenBtn').onclick = () => api.setFullScreen(!playerState.fullscreen);


  // Video Filters & Aspect Ratio
  function updateVideoFilters() {
    video.style.objectFit = $('aspectRatioSelect').value;
    video.style.filter = `brightness(${$('filterBrightness').value}%) contrast(${$('filterContrast').value}%) saturate(${$('filterSaturate').value}%)`;
  }
  ['aspectRatioSelect', 'filterBrightness', 'filterContrast', 'filterSaturate'].forEach((id) => {
    $(id).oninput = updateVideoFilters;
  });
  $('resetVideoFiltersBtn').onclick = () => {
    $('aspectRatioSelect').value = 'contain';
    $('filterBrightness').value = 100;
    $('filterContrast').value = 100;
    $('filterSaturate').value = 100;
    updateVideoFilters();
  };

  // Timeline Seeking
  $('timelineWrap').onclick = (e) => {
    const rect = $('timelineWrap').getBoundingClientRect();
    const pct = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
    seekToTime(pct * getCurrentDuration());
  };

  function updateTimelineUI() {
    const cur = getCurrentPlaybackTime();
    const dur = getCurrentDuration();
    $('timeReadout').textContent = `${formatTime(cur)} / ${formatTime(dur)}`;
    const pct = dur > 0 ? Math.min(100, (cur / dur) * 100) : 0;
    $('timelineFill').style.width = `${pct}%`;
  }

  // Smooth 60fps Sync Loop for Subtitles, Demo Clock & A-B Loop
  function playerLoop(now) {
    if (playerState.open) {
      if (playerState.isDemo && demoPlaying) {
        const dt = (now - demoLastTick) / 1000;
        demoLastTick = now;
        demoVirtualTime += dt * playerState.speeds[playerState.speedIdx];
        if (demoVirtualTime >= demoDuration) demoVirtualTime = 0;
      } else {
        demoLastTick = now;
      }

      const cur = getCurrentPlaybackTime();

      // A-B Loop enforcement
      if (playerState.abStart !== null && playerState.abEnd !== null && cur >= playerState.abEnd) {
        seekToTime(playerState.abStart);
      }

      // Single-cue repeat enforcement
      if (playerState.repeatCueIndex >= 0) {
        const pTrack = getTrackById(playerState.primaryTrackId);
        const cue = pTrack?.cues[playerState.repeatCueIndex];
        if (cue && cur >= cue.end + playerState.offsetPrimary) {
          seekToTime(cue.start + playerState.offsetPrimary + 0.02);
        }
      }

      updateTimelineUI();
      renderActiveSubtitles();
    }
    requestAnimationFrame(playerLoop);
  }
  requestAnimationFrame(playerLoop);

  // OSD Auto-hide on Mouse Idle
  function wakeOSD() {
    $('playerStage').classList.remove('osd-hidden', 'hide-cursor');
    clearTimeout(osdHideTimer);
    osdHideTimer = setTimeout(() => {
      if (!playerState.open) return;
      if ($('subtitlePopover').classList.contains('open') || $('videoToolsPopover').classList.contains('open')) return;
      $('playerStage').classList.add('osd-hidden', 'hide-cursor');
    }, 3000);
  }
  $('playerStage').addEventListener('mousemove', wakeOSD);

  // ==================== Global Keyboard Shortcuts ====================
  document.addEventListener('keydown', (e) => {
    if (['INPUT', 'TEXTAREA', 'SELECT'].includes(document.activeElement?.tagName)) return;

    if (e.key === 't' || e.key === 'T') {
      const cur = document.documentElement.getAttribute('data-theme');
      applyTheme(cur === 'dark' ? 'light' : 'dark');
      return;
    }

    if (!playerState.open) return;

    switch (e.key) {
      case ' ':
        e.preventDefault();
        togglePlayPause();
        break;
      case 'ArrowLeft':
        e.preventDefault();
        seekToTime(getCurrentPlaybackTime() - 10);
        break;
      case 'ArrowRight':
        e.preventDefault();
        seekToTime(getCurrentPlaybackTime() + 10);
        break;
      case 'ArrowUp':
        e.preventDefault();
        video.volume = Math.min(1, video.volume + 0.05);
        $('volumeSlider').value = video.volume;
        break;
      case 'ArrowDown':
        e.preventDefault();
        video.volume = Math.max(0, video.volume - 0.05);
        $('volumeSlider').value = video.volume;
        break;
      case 'c':
      case 'C':
        $('subVisibleToggleBtn').click();
        break;
      case 's':
      case 'S':
        swapDualSubtitles();
        break;
      case '[':
        playerState.offsetPrimary = Math.round((playerState.offsetPrimary - 0.1) * 10) / 10;
        updateOffsetLabels();
        showToast(`主字幕时间轴：${playerState.offsetPrimary >= 0 ? '+' : ''}${playerState.offsetPrimary.toFixed(1)}s`);
        break;
      case ']':
        playerState.offsetPrimary = Math.round((playerState.offsetPrimary + 0.1) * 10) / 10;
        updateOffsetLabels();
        showToast(`主字幕时间轴：${playerState.offsetPrimary >= 0 ? '+' : ''}${playerState.offsetPrimary.toFixed(1)}s`);
        break;
      case 'b':
      case 'B':
        $('blindSubBtn').click();
        break;
      case 'p':
      case 'P':
        $('screenshotBtn').click();
        break;
      case 'f':
      case 'F':
        api.setFullScreen(!playerState.fullscreen);
        break;
      case 'm':
      case 'M':
        $('muteBtn').click();
        break;
      case 'Escape':
        if (playerState.fullscreen) api.setFullScreen(false);
        else closePlayer();
        break;
    }
  });

  // ==================== Initialize App ====================
  await applyTheme(config.theme || 'dark', false);
  buildPresetChips();
  syncStyleControlsFromConfig();

  if (config.activeServerId && config.servers?.length) {
    activeServer = config.servers.find((s) => s.id === config.activeServerId) || null;
  }
  updateServerStatusUI();
  await loadHomeView();
})();
