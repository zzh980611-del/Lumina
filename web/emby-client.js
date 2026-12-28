/**
 * Emby REST API Client (via Electron IPC Zero-CORS Proxy)
 * Includes an offline Cinema Demo mode so users can test all UI, themes & subtitle features immediately.
 */

window.EmbyClient = (function () {
  const DEVICE_ID = 'lumina-emby-win-desktop';
  const CLIENT_HEADER = `MediaBrowser Client="Lumina Emby", Device="Windows Desktop", DeviceId="${DEVICE_ID}", Version="1.0.0"`;

  function cleanUrl(url) {
    return (url || '').trim().replace(/\/+$/, '');
  }

  function makeHeaders(token) {
    const h = {
      'Accept': 'application/json',
      'X-Emby-Authorization': token ? `${CLIENT_HEADER}, Token="${token}"` : CLIENT_HEADER
    };
    if (token) h['X-Emby-Token'] = token;
    return h;
  }

  async function request(server, endpoint, opts = {}) {
    const base = cleanUrl(server.url);
    const sep = endpoint.includes('?') ? '&' : '?';
    const url = `${base}${endpoint}${server.token ? `${sep}api_key=${encodeURIComponent(server.token)}` : ''}`;
    const headers = { ...makeHeaders(server.token), ...(opts.headers || {}) };
    if (opts.body && !headers['Content-Type']) {
      headers['Content-Type'] = 'application/json';
    }
    return window.luminaAPI.embyRequest({
      url,
      method: opts.method || 'GET',
      headers,
      body: opts.body || null,
      responseType: opts.responseType || 'json'
    });
  }

  async function authenticateByName(serverUrl, username, password) {
    const base = cleanUrl(serverUrl);
    const res = await window.luminaAPI.embyRequest({
      url: `${base}/emby/Users/AuthenticateByName`,
      method: 'POST',
      headers: {
        ...makeHeaders(''),
        'Content-Type': 'application/json'
      },
      body: { Username: username, Pw: password }
    });
    if (!res.ok) {
      // Fallback without /emby prefix
      const res2 = await window.luminaAPI.embyRequest({
        url: `${base}/Users/AuthenticateByName`,
        method: 'POST',
        headers: { ...makeHeaders(''), 'Content-Type': 'application/json' },
        body: { Username: username, Pw: password }
      });
      if (!res2.ok) return res2;
      return { ok: true, data: res2.data, prefix: '' };
    }
    return { ok: true, data: res.data, prefix: '/emby' };
  }

  async function connectWithApiKey(serverUrl, apiKey) {
    const base = cleanUrl(serverUrl);
    for (const prefix of ['/emby', '']) {
      const res = await window.luminaAPI.embyRequest({
        url: `${base}${prefix}/Users?api_key=${encodeURIComponent(apiKey)}`,
        method: 'GET',
        headers: makeHeaders(apiKey)
      });
      if (res.ok && Array.isArray(res.data) && res.data.length) {
        return {
          ok: true,
          prefix,
          userId: res.data[0].Id,
          userName: res.data[0].Name
        };
      }
    }
    return { ok: false, error: '无法通过 API Key 连接到 Emby 服务器，请检查地址和密钥' };
  }

  function getImageUrl(server, itemId, type = 'Primary', maxWidth = 420) {
    if (!server || server.isDemo) return null;
    const base = cleanUrl(server.url);
    const p = server.prefix ?? '/emby';
    return `${base}${p}/Items/${itemId}/Images/${type}?maxWidth=${maxWidth}&quality=90&api_key=${encodeURIComponent(server.token)}`;
  }

  async function getViews(server) {
    const p = server.prefix ?? '/emby';
    return request(server, `${p}/Users/${server.userId}/Views`);
  }

  async function getResumeItems(server) {
    const p = server.prefix ?? '/emby';
    return request(server, `${p}/Users/${server.userId}/Items/Resume?Limit=12&Recursive=true&Fields=Overview,PrimaryImageAspectRatio,UserData,MediaSources&ImageTypeLimit=1`);
  }

  async function getLatestItems(server, parentId = '') {
    const p = server.prefix ?? '/emby';
    const q = parentId ? `&ParentId=${parentId}` : '';
    return request(server, `${p}/Users/${server.userId}/Items/Latest?Limit=18&Fields=Overview,CommunityRating,ProductionYear,UserData${q}`);
  }

  async function getItems(server, { parentId = '', search = '', favoritesOnly = false, sortBy = 'DateCreated', sortOrder = 'Descending', limit = 60 } = {}) {
    const p = server.prefix ?? '/emby';
    const params = new URLSearchParams({
      Recursive: 'true',
      IncludeItemTypes: 'Movie,Series',
      Fields: 'Overview,CommunityRating,ProductionYear,RunTimeTicks,UserData,Genres',
      SortBy: sortBy,
      SortOrder: sortOrder,
      Limit: String(limit)
    });
    if (parentId) params.set('ParentId', parentId);
    if (search) params.set('SearchTerm', search);
    if (favoritesOnly) params.set('Filters', 'IsFavorite');
    return request(server, `${p}/Users/${server.userId}/Items?${params.toString()}`);
  }

  async function getItemDetail(server, itemId) {
    const p = server.prefix ?? '/emby';
    return request(server, `${p}/Users/${server.userId}/Items/${itemId}`);
  }

  async function getSeasons(server, seriesId) {
    const p = server.prefix ?? '/emby';
    return request(server, `${p}/Shows/${seriesId}/Seasons?UserId=${server.userId}`);
  }

  async function getEpisodes(server, seriesId, seasonId) {
    const p = server.prefix ?? '/emby';
    return request(server, `${p}/Shows/${seriesId}/Episodes?SeasonId=${seasonId}&UserId=${server.userId}&Fields=Overview,RunTimeTicks,UserData`);
  }

  async function getPlaybackInfo(server, itemId) {
    const p = server.prefix ?? '/emby';
    return request(server, `${p}/Items/${itemId}/PlaybackInfo?UserId=${server.userId}`, {
      method: 'POST',
      body: {
        DeviceProfile: {
          MaxStreamingBitrate: 120000000,
          DirectPlayProfiles: [
            { Container: 'mp4,m4v,webm,mkv', Type: 'Video', VideoCodec: 'h264,hevc,vp9,av1', AudioCodec: 'aac,mp3,opus,flac,ac3,eac3' }
          ],
          TranscodingProfiles: [
            { Container: 'ts', Type: 'Video', VideoCodec: 'h264', AudioCodec: 'aac', Protocol: 'hls', Context: 'Streaming' }
          ],
          SubtitleProfiles: [
            { Format: 'vtt', Method: 'External' },
            { Format: 'srt', Method: 'External' },
            { Format: 'ass', Method: 'External' },
            { Format: 'ssa', Method: 'External' }
          ]
        }
      }
    });
  }

  function buildStreamUrls(server, itemId, mediaSource, audioStreamIndex = null) {
    const base = cleanUrl(server.url);
    const p = server.prefix ?? '/emby';
    const msId = mediaSource.Id || itemId;
    const tk = encodeURIComponent(server.token);
    const audioQ = audioStreamIndex !== null ? `&AudioStreamIndex=${audioStreamIndex}` : '';
    const directUrl = `${base}${p}/Videos/${itemId}/stream?Static=true&MediaSourceId=${msId}&DeviceId=${DEVICE_ID}&api_key=${tk}`;
    const hlsUrl = mediaSource.TranscodingUrl
      ? `${base}${mediaSource.TranscodingUrl.startsWith('/') ? '' : '/'}${mediaSource.TranscodingUrl}`
      : `${base}${p}/Videos/${itemId}/master.m3u8?MediaSourceId=${msId}&DeviceId=${DEVICE_ID}&VideoCodec=h264&AudioCodec=aac${audioQ}&api_key=${tk}`;
    const mp4TranscodeUrl = `${base}${p}/Videos/${itemId}/stream.mp4?MediaSourceId=${msId}&DeviceId=${DEVICE_ID}&VideoCodec=h264&AudioCodec=aac&MaxStreamingBitrate=40000000${audioQ}&api_key=${tk}`;
    return { directUrl, hlsUrl, mp4TranscodeUrl };
  }

  function buildSubtitleUrl(server, itemId, mediaSourceId, streamIndex, format = 'vtt') {
    const base = cleanUrl(server.url);
    const p = server.prefix ?? '/emby';
    return `${base}${p}/Videos/${itemId}/${mediaSourceId}/Subtitles/${streamIndex}/Stream.${format}?api_key=${encodeURIComponent(server.token)}`;
  }

  async function searchRemoteSubtitles(server, itemId, language = 'chi') {
    const p = server.prefix ?? '/emby';
    return request(server, `${p}/Items/${itemId}/RemoteSearch/Subtitles/${language}`);
  }

  async function downloadRemoteSubtitle(server, itemId, subtitleId) {
    const p = server.prefix ?? '/emby';
    return request(server, `${p}/Items/${itemId}/RemoteSearch/Subtitles/${encodeURIComponent(subtitleId)}`, { method: 'POST' });
  }

  async function toggleFavorite(server, itemId, isFav) {
    const p = server.prefix ?? '/emby';
    return request(server, `${p}/Users/${server.userId}/FavoriteItems/${itemId}`, { method: isFav ? 'DELETE' : 'POST' });
  }

  async function reportProgress(server, itemId, mediaSourceId, positionSec, isPaused = false) {
    if (!server || server.isDemo) return;
    const p = server.prefix ?? '/emby';
    await request(server, `${p}/Sessions/Playing/Progress`, {
      method: 'POST',
      body: {
        ItemId: itemId,
        MediaSourceId: mediaSourceId,
        PositionTicks: Math.floor(positionSec * 10000000),
        IsPaused: isPaused,
        PlayMethod: 'DirectStream'
      }
    }).catch(() => {});
  }

  // ==================== Built-in Monochrome Minimalist Demo Data ====================
  function makePosterSvg(title, sub, c1, c2) {
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="400" height="600" viewBox="0 0 400 600">
      <defs>
        <linearGradient id="g" x1="0" y1="0" x2="1" y2="1">
          <stop offset="0%" stop-color="${c1}"/>
          <stop offset="100%" stop-color="${c2}"/>
        </linearGradient>
      </defs>
      <rect width="400" height="600" fill="url(#g)"/>
      <circle cx="320" cy="110" r="140" fill="rgba(255,255,255,0.06)"/>
      <rect x="34" y="420" width="56" height="4" rx="2" fill="rgba(255,255,255,0.55)"/>
      <text x="34" y="472" fill="#FFFFFF" font-family="Segoe UI, Microsoft YaHei UI, sans-serif" font-size="34" font-weight="700">${title}</text>
      <text x="34" y="512" fill="rgba(255,255,255,0.72)" font-family="Segoe UI, sans-serif" font-size="16" letter-spacing="2">${sub}</text>
    </svg>`;
    return `data:image/svg+xml;charset=utf-8,${encodeURIComponent(svg)}`;
  }

  function makeBackdropSvg(title, c1, c2) {
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="1200" height="520" viewBox="0 0 1200 520">
      <defs>
        <linearGradient id="bg" x1="0" y1="0" x2="1" y2="1">
          <stop offset="0%" stop-color="${c1}"/>
          <stop offset="100%" stop-color="${c2}"/>
        </linearGradient>
      </defs>
      <rect width="1200" height="520" fill="url(#bg)"/>
      <circle cx="920" cy="240" r="240" fill="rgba(255,255,255,0.05)"/>
      <circle cx="920" cy="240" r="140" fill="rgba(255,255,255,0.06)"/>
      <text x="920" y="255" text-anchor="middle" fill="rgba(255,255,255,0.14)" font-family="Segoe UI, sans-serif" font-size="72" font-weight="700">${title}</text>
    </svg>`;
    return `data:image/svg+xml;charset=utf-8,${encodeURIComponent(svg)}`;
  }

  const DEMO_SUB_ZH = `1
00:00:00,600 --> 00:00:04,500
欢迎使用 Lumina Emby 桌面客户端，这是一段离线双语字幕演示。

2
00:00:04,800 --> 00:00:09,200
你可以在右上角自由切换「深邃黑」与「纯净白」双主题。

3
00:00:09,600 --> 00:00:14,500
点击下方字幕图标，体验双语上下互换、0.1秒轴微调与样式工作室。

4
00:00:15,000 --> 00:00:20,000
右侧台词侧边栏支持全文检索、点击跳转、单句循环与盲听遮罩。

5
00:00:20,500 --> 00:00:26,000
你也可以按 P 键保存带有当前双语字幕样式的高清影院截图。

6
00:00:26,500 --> 00:00:34,000
在「设置」中填入你的 Emby 服务器地址，即可零跨域直连私有影音库。`;

  const DEMO_SUB_EN = `1
00:00:00,600 --> 00:00:04,500
Welcome to Lumina Emby Desktop — an offline bilingual subtitle showcase.

2
00:00:04,800 --> 00:00:09,200
Switch effortlessly between Obsidian Dark and Porcelain Light themes anytime.

3
00:00:09,600 --> 00:00:14,500
Open the Subtitle Studio to swap dual tracks, fine-tune sync, and style fonts.

4
00:00:15,000 --> 00:00:20,000
Use the transcript sidebar to search lines, jump to timestamps, or repeat cues.

5
00:00:20,500 --> 00:00:26,000
Press P to capture a crisp PNG screenshot with styled subtitles burned in.

6
00:00:26,500 --> 00:00:34,000
Connect your real Emby server in Settings for CORS-free private streaming.`;

  const DEMO_LIBRARY = [
    {
      Id: 'demo-1',
      Name: '静谧纪元',
      OriginalTitle: 'THE SILENT EPOCH',
      Type: 'Movie',
      ProductionYear: 2025,
      CommunityRating: 8.9,
      Genres: ['科幻', '剧情'],
      Overview: '在群星寂静的远航中，一艘孤独的观测舰捕捉到了来自五十年前的加密回声。这是一部用于测试 Lumina Emby 双语字幕与影院画质引擎的演示片目。',
      Progress: 38,
      Poster: makePosterSvg('静谧纪元', 'THE SILENT EPOCH', '#1d2433', '#0c0f16'),
      Backdrop: makeBackdropSvg('EPOCH', '#1c2331', '#0c0f14'),
      Favorite: true
    },
    {
      Id: 'demo-2',
      Name: '白昼与微光',
      OriginalTitle: 'DAYLIGHT & GLIMMER',
      Type: 'Movie',
      ProductionYear: 2024,
      CommunityRating: 8.5,
      Genres: ['纪录', '摄影'],
      Overview: '穿梭于北欧极昼与东京雨夜之间，以极简构图记录光影的细腻流动。点击播放可直接测试双语字幕样式与台词检索。',
      Progress: 72,
      Poster: makePosterSvg('白昼微光', 'DAYLIGHT & GLIMMER', '#323846', '#14171e'),
      Backdrop: makeBackdropSvg('GLIMMER', '#2d3442', '#12151c'),
      Favorite: false
    },
    {
      Id: 'demo-3',
      Name: '边境回响',
      OriginalTitle: 'FRONTIER ECHOES',
      Type: 'Series',
      ProductionYear: 2026,
      CommunityRating: 9.1,
      Genres: ['悬疑', '剧集'],
      Overview: '六集迷你剧。在远离陆地的海上观测站，时间轴开始出现无法解释的 0.3 秒偏移。',
      Progress: 15,
      Poster: makePosterSvg('边境回响', 'SEASON 01 · 6 EPISODES', '#262930', '#0e1014'),
      Backdrop: makeBackdropSvg('ECHOES', '#23262e', '#0d0f13'),
      Favorite: true,
      Episodes: [
        { Id: 'demo-3-e1', IndexNumber: 1, Name: '第 1 集 · 偏移量', Overview: '观测站主时钟第一次出现无法校准的延迟。', Duration: '46 分钟' },
        { Id: 'demo-3-e2', IndexNumber: 2, Name: '第 2 集 · 空白磁带', Overview: '深海浮标传回一段未曾录制的双语通话记录。', Duration: '48 分钟' },
        { Id: 'demo-3-e3', IndexNumber: 3, Name: '第 3 集 · 镜面校准', Overview: '团队尝试用人工时间轴重新对齐信号。', Duration: '51 分钟' }
      ]
    },
    {
      Id: 'demo-4',
      Name: '纸上建筑师',
      OriginalTitle: 'PAPER ARCHITECT',
      Type: 'Movie',
      ProductionYear: 2023,
      CommunityRating: 8.2,
      Genres: ['传记', '艺术'],
      Overview: '从极简草图到跨越海湾的混凝土桥梁，探讨秩序、留白与克制的设计哲学。',
      Progress: 0,
      Poster: makePosterSvg('纸上建筑师', 'PAPER ARCHITECT', '#3c4049', '#191b20'),
      Backdrop: makeBackdropSvg('ARCHITECT', '#363a42', '#16181d'),
      Favorite: false
    }
  ];

  return {
    authenticateByName,
    connectWithApiKey,
    getImageUrl,
    getViews,
    getResumeItems,
    getLatestItems,
    getItems,
    getItemDetail,
    getSeasons,
    getEpisodes,
    getPlaybackInfo,
    buildStreamUrls,
    buildSubtitleUrl,
    searchRemoteSubtitles,
    downloadRemoteSubtitle,
    toggleFavorite,
    reportProgress,
    DEMO_LIBRARY,
    DEMO_SUB_ZH,
    DEMO_SUB_EN
  };
})();
