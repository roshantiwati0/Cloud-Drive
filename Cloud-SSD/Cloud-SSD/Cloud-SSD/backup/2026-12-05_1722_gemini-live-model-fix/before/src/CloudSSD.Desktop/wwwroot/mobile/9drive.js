/*
 * 9Drive Full Look & Workspace Shell for Cloud-SSD Web / Mobile UI
 * Adds Desktop Glass Sidebar, Top Header + Advanced Filters, Sun/Moon Toggle,
 * Bell Status Info, Storage Breakdown Widget, Scale Modes (xs/sm/md/lg),
 * Custom Folder Colors & Icons, Drag-and-Drop Move & Upload Drawer,
 * Right-Click Context Menu, Slide-Over Details Drawer, and full Workspace Pages
 * (Quota Tracker, Shared Links, Starred, Recent, Archived, Recycle Bin,
 *  Activity Log, API Keys & cURL/JS Docs, Emerald/Amber Config Backup & Restore).
 */
(function () {
  'use strict';

  const $ = (id) => document.getElementById(id);
  const ND_LOOKS = ['9drive-dark', '9drive-light'];
  const COLORS = ['#3B82F6', '#6366F1', '#8B5CF6', '#EC4899', '#EF4444', '#F59E0B', '#10B981', '#06B6D4'];
  const ICONS = [
    ['folder', '📁'], ['briefcase', '💼'], ['code', '💻'], ['film', '🎬'],
    ['music', '🎵'], ['book', '📚'], ['star', '⭐'], ['archive', '📦'],
    ['heart', '❤️'], ['camera', '📷'], ['database', '🗄️'], ['shield', '🛡️'],
    ['layers', '🗂️'], ['compass', '🧭'], ['cpu', '⚙️'], ['sparkles', '✨']
  ];
  const ICON_MAP = Object.fromEntries(ICONS);

  let host = null;
  let state = {
    view: 'home', // 'home' | 'ssd' | 'quota' | 'shared' | 'starred' | 'recent' | 'archived' | 'trash' | 'activity' | 'api' | 'search'
    scale: (typeof localStorage !== 'undefined' && localStorage.getItem('cloudssd_9drive_scale')) || 'md',
    meta: { starred: [], folders: [], recent: [], archived: [] },
    breakdown: null,
    autoRefreshQuota: false,
    quotaTimer: 0,
    ctxTarget: null,
    folderEditTarget: null,
    detailsItem: null,
    uploads: [],
    filters: { kind: 'all', minMb: '', maxMb: '', startDate: '', endDate: '' },
    lastSearchResults: []
  };

  function isNineDrive() {
    return ND_LOOKS.includes(document.documentElement.dataset.look || '');
  }
  function esc(s) {
    return host ? host.esc(s) : String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  }
  function fmtBytes(b) { return host ? host.fmtBytes(b) : (Number(b || 0) + ' B'); }
  function fmtDate(d) { return host ? host.fmtDate(d) : String(d || ''); }
  function toast(m) { if (host) host.toast(m); }
  function itemId(item) {
    if (!item || !item.path) return '';
    if (host && host.isCloudId && host.isCloudId(item.path)) return item.path;
    return (window.CloudSsdFs && window.CloudSsdFs.idOf(item.path)) || item.path || '';
  }
  function copyText(text, label) {
    if (!text) return;
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).then(() => toast((label || 'Copied') + ' copied'), () => toast(text));
    } else toast(text);
  }

  function svg(d) {
    return `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${d}"/></svg>`;
  }

  // ------------------------------------------------------------------ Build Shell DOM
  function buildDom() {
    if ($('nd-sidebar')) return;

    const navItems = [
      ['Overview', [
        ['home', 'Home', 'M10 20v-6h4v6h5v-8h3L12 3 2 12h3v8z'],
        ['ssd', 'All Files', 'M10 4H4c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2h-8l-2-2z'],
        ['quota', 'Quota Tracker', 'M3 13h8V3H3v10zm0 8h8v-6H3v6zm10 0h8V11h-8v10zm0-18v6h8V3h-8z']
      ]],
      ['Workspace', [
        ['shared', 'Shared Links', 'M3.9 12c0-1.71 1.39-3.1 3.1-3.1h4V7H7c-2.76 0-5 2.24-5 5s2.24 5 5 5h4v-1.9H7c-1.71 0-3.1-1.39-3.1-3.1zM8 13h8v-2H8v2zm9-6h-4v1.9h4c1.71 0 3.1 1.39 3.1 3.1s-1.39 3.1-3.1 3.1h-4V17h4c2.76 0 5-2.24 5-5s-2.24-5-5-5z'],
        ['starred', 'Starred', 'M12 17.27L18.18 21l-1.64-7.03L22 9.24l-7.19-.61L12 2 9.19 8.63 2 9.24l5.46 4.73L5.82 21z'],
        ['recent', 'Recent', 'M11.99 2C6.47 2 2 6.48 2 12s4.47 10 9.99 10C17.52 22 22 17.52 22 12S17.52 2 11.99 2zM12 20c-4.42 0-8-3.58-8-8s3.58-8 8-8 8 3.58 8 8-3.58 8-8 8zm.5-13H11v6l5.25 3.15.75-1.23-4.5-2.67z'],
        ['archived', 'Archived', 'M20.54 5.23l-1.39-1.68C18.88 3.21 18.47 3 18 3H6c-.47 0-.88.21-1.16.55L3.46 5.23C3.17 5.57 3 6.02 3 6.5V19c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V6.5c0-.48-.17-.93-.46-1.27zM12 17.5L6.5 12H10v-2h4v2h3.5L12 17.5zM5.12 5l.81-1h12l.94 1H5.12z'],
        ['trash', 'Recycle Bin', 'M6 19c0 1.1.9 2 2 2h8c1.1 0 2-.9 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z'],
        ['activity', 'Activity Log', 'M13 3a9 9 0 0 0-9 9H1l3.89 3.89.07.14L9 12H6c0-3.87 3.13-7 7-7s7 3.13 7 7-3.13 7-7 7c-1.93 0-3.68-.79-4.94-2.06l-1.42 1.42A8.954 8.954 0 0 0 13 21a9 9 0 0 0 0-18zm-1 5v5l4.28 2.54.72-1.21-3.5-2.08V8H12z'],
        ['api', 'API Keys & Backup', 'M12.65 10A5.99 5.99 0 0 0 7 6c-3.31 0-6 2.69-6 6s2.69 6 6 6a5.99 5.99 0 0 0 5.65-4H17v4h4v-4h2v-4H12.65zM7 14c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2z']
      ]],
      ['Device', [
        ['tab:browser', 'Phone Files', 'M17 1.01L7 1c-1.1 0-2 .9-2 2v18c0 1.1.9 2 2 2h10c1.1 0 2-.9 2-2V3c0-1.1-.9-1.99-2-1.99zM17 19H7V5h10v14z'],
        ['tab:gaming', 'Gaming HUD', 'M21 6H3c-1.1 0-2 .9-2 2v8c0 1.1.9 2 2 2h18c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2zm-10 7H8v3H6v-3H3v-2h3V8h2v3h3v2zm4.5 2c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5zm4-3c-.83 0-1.5-.67-1.5-1.5S18.67 9 19.5 9s1.5.67 1.5 1.5-.67 1.5-1.5 1.5z'],
        ['tab:more', 'Settings & More', 'M19.14 12.94c.04-.3.06-.61.06-.94s-.02-.64-.07-.94l2.03-1.58c.18-.14.23-.41.12-.61l-1.92-3.32c-.12-.22-.37-.29-.59-.22l-2.39.96c-.5-.38-1.03-.7-1.62-.94l-.36-2.54a.484.484 0 0 0-.48-.41h-3.84c-.24 0-.43.17-.47.41l-.36 2.54c-.59.24-1.13.57-1.62.94l-2.39-.96c-.22-.08-.47 0-.59.22L2.74 8.87c-.12.21-.08.47.12.61l2.03 1.58c-.05.3-.09.63-.09.94s.02.64.07.94l-2.03 1.58c-.18.14-.23.41-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.03.7 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.08.47 0 .59-.22l1.92-3.32c.12-.22.07-.47-.12-.61l-2.01-1.58zM12 15.6c-1.98 0-3.6-1.62-3.6-3.6s1.62-3.6 3.6-3.6 3.6 1.62 3.6 3.6-1.62 3.6-3.6 3.6z']
      ]]
    ];

    const backdrop = document.createElement('div');
    backdrop.id = 'nd-sidebar-backdrop';
    backdrop.className = 'nd-sidebar-backdrop';

    const sidebar = document.createElement('aside');
    sidebar.id = 'nd-sidebar';
    sidebar.className = 'nd-sidebar';
    sidebar.innerHTML = `
      <div class="nd-brand">
        <div class="nd-brand-badge">CS</div>
        <div>
          <div class="nd-brand-title">Cloud-SSD</div>
          <div class="nd-brand-sub" id="nd-brand-sub">Cloud Workspace</div>
        </div>
      </div>
      ${navItems.map(([cap, rows]) => `
        <div class="nd-nav-group">
          <div class="nd-nav-caption">${cap}</div>
          ${rows.map(([k, label, path]) => `
            <button type="button" class="nd-nav-btn" data-nd-nav="${k}">
              ${svg(path)}<span>${label}</span>
              ${k === 'starred' ? '<span class="nd-nav-pill" id="nd-cnt-starred" style="display:none">0</span>' : ''}
            </button>`).join('')}
        </div>`).join('')}
      <div class="nd-breakdown-card" id="nd-breakdown-card">
        <div class="nd-bd-head"><span>Storage Breakdown</span><span id="nd-bd-pct">—</span></div>
        <div class="nd-bd-bar">
          <div class="nd-bd-seg nd-bd-photo" id="nd-bd-photo-bar" style="width:0%"></div>
          <div class="nd-bd-seg nd-bd-video" id="nd-bd-video-bar" style="width:0%"></div>
          <div class="nd-bd-seg nd-bd-doc" id="nd-bd-doc-bar" style="width:0%"></div>
          <div class="nd-bd-seg nd-bd-other" id="nd-bd-other-bar" style="width:0%"></div>
        </div>
        <div class="nd-bd-sub" id="nd-bd-summary">Connect PC to load storage</div>
        <div class="nd-bd-legend">
          <div class="nd-bd-row"><i class="nd-bd-dot nd-bd-photo"></i><span>Photo</span><strong id="nd-bd-photo">—</strong></div>
          <div class="nd-bd-row"><i class="nd-bd-dot nd-bd-video"></i><span>Video</span><strong id="nd-bd-video">—</strong></div>
          <div class="nd-bd-row"><i class="nd-bd-dot nd-bd-doc"></i><span>Document</span><strong id="nd-bd-doc">—</strong></div>
          <div class="nd-bd-row"><i class="nd-bd-dot nd-bd-other"></i><span>Free Storage</span><strong id="nd-bd-free">—</strong></div>
        </div>
      </div>`;

    const topbar = document.createElement('header');
    topbar.id = 'nd-topbar';
    topbar.className = 'nd-topbar';
    topbar.innerHTML = `
      <button type="button" class="nd-icon-btn nd-menu-btn" id="nd-menu-btn" aria-label="Menu">
        <svg viewBox="0 0 24 24"><path d="M4 6h16M4 12h16M4 18h16"/></svg>
      </button>
      <div class="nd-search-wrap">
        <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2"><circle cx="11" cy="11" r="7"/><path d="M21 21l-4.3-4.3"/></svg>
        <input type="text" id="nd-search-input" placeholder="Search files…" autocomplete="off">
        <button type="button" class="nd-filter-btn" id="nd-filter-btn" title="Advanced Search Filters">
          <svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2"><path d="M4 6h16l-6 7v5l-4 2v-7L4 6z"/></svg>
          <span class="nd-filter-label">Filters</span>
        </button>
      </div>
      <div class="nd-top-spacer"></div>
      <button type="button" class="nd-icon-btn" id="nd-theme-toggle" title="Toggle Dark / Light Glass"></button>
      <button type="button" class="nd-icon-btn" id="nd-info-btn" title="Workspace Status &amp; Info">
        <svg viewBox="0 0 24 24"><path d="M18 8a6 6 0 1 0-12 0c0 7-3 9-3 9h18s-3-2-3-9"/><path d="M13.73 21a2 2 0 0 1-3.46 0"/></svg>
      </button>
      <button type="button" class="nd-me-pill" id="nd-me-btn">
        <span class="nd-me-avatar" id="nd-me-avatar">?</span>
        <span id="nd-me-name">Workspace</span>
      </button>`;

    const filterPop = document.createElement('div');
    filterPop.id = 'nd-filter-pop';
    filterPop.className = 'nd-popover';
    filterPop.innerHTML = `
      <div class="nd-popover-title"><span>Advanced Search Filters</span><button type="button" class="nd-btn" id="nd-flt-close">×</button></div>
      <div class="nd-field">File Type
        <select id="nd-flt-kind">
          <option value="all">All files</option>
          <option value="photos">Photos</option>
          <option value="videos">Videos</option>
          <option value="documents">Documents</option>
          <option value="audio">Audio</option>
          <option value="other">Other</option>
        </select>
      </div>
      <div class="nd-form-grid">
        <label class="nd-field">Min Size (MB)<input type="number" id="nd-flt-min" min="0" placeholder="0"></label>
        <label class="nd-field">Max Size (MB)<input type="number" id="nd-flt-max" min="0" placeholder="Any"></label>
        <label class="nd-field">From Date<input type="date" id="nd-flt-start"></label>
        <label class="nd-field">To Date<input type="date" id="nd-flt-end"></label>
      </div>
      <div style="display:flex;gap:8px;justify-content:flex-end;">
        <button type="button" class="nd-btn" id="nd-flt-reset">Reset</button>
        <button type="button" class="nd-btn nd-btn-primary" id="nd-flt-apply">Apply Filters</button>
      </div>`;

    const infoPop = document.createElement('div');
    infoPop.id = 'nd-info-pop';
    infoPop.className = 'nd-popover';

    const workspacePane = document.createElement('section');
    workspacePane.id = 'nd-workspace-pane';
    workspacePane.className = 'nd-workspace';

    const ssdBar = document.createElement('div');
    ssdBar.id = 'nd-ssd-bar';
    ssdBar.className = 'nd-ssd-bar';
    ssdBar.innerHTML = `
      <div class="nd-chips">
        <button type="button" class="nd-chip active" data-nd-chip="ssd">All Files</button>
        <button type="button" class="nd-chip" data-nd-chip="starred">★ Starred</button>
        <button type="button" class="nd-chip" data-nd-chip="recent">Recent</button>
        <button type="button" class="nd-chip" data-nd-chip="shared">Shared</button>
        <button type="button" class="nd-chip" data-nd-chip="archived">Archived</button>
        <button type="button" class="nd-chip" data-nd-chip="trash">Recycle Bin</button>
      </div>
      <div class="nd-scale-group" title="Thumbnail scale">
        ${['xs', 'sm', 'md', 'lg'].map(s => `<button type="button" class="nd-scale-btn ${state.scale === s ? 'active' : ''}" data-nd-scale="${s}">${s}</button>`).join('')}
      </div>
      <button type="button" class="nd-btn" id="nd-ssd-newdir">+ Folder</button>
      <button type="button" class="nd-btn nd-btn-primary" id="nd-ssd-upload">Upload</button>`;

    const moreHub = document.createElement('div');
    moreHub.id = 'nd-more-hub';
    moreHub.className = 'nd-more-hub';
    const showAppUpdate = !!(window.CloudSsdNative || window.__cloudssdApp);
    moreHub.innerHTML = `
      <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;">
        <strong style="font-size:14px;">Cloud Workspace</strong>
        <button type="button" class="nd-btn" id="nd-more-update-btn" style="display:none;" data-act="app-update-check">Check App Update</button>
      </div>
      <div class="nd-more-hub-grid">
        <button type="button" class="nd-more-tile" data-nd-nav="quota">📊 Quota Tracker</button>
        <button type="button" class="nd-more-tile" data-nd-nav="starred">⭐ Starred</button>
        <button type="button" class="nd-more-tile" data-nd-nav="recent">🕒 Recent</button>
        <button type="button" class="nd-more-tile" data-nd-nav="shared">🔗 Shared Links</button>
        <button type="button" class="nd-more-tile" data-nd-nav="archived">📦 Archived</button>
        <button type="button" class="nd-more-tile" data-nd-nav="trash">🗑️ Recycle Bin</button>
        <button type="button" class="nd-more-tile" data-nd-nav="activity">📜 Activity Log</button>
        <button type="button" class="nd-more-tile" data-nd-nav="api">🔑 API &amp; Backup</button>
      </div>`;

    const drawerBackdrop = document.createElement('div');
    drawerBackdrop.id = 'nd-drawer-backdrop';
    drawerBackdrop.className = 'nd-drawer-backdrop';
    const drawer = document.createElement('aside');
    drawer.id = 'nd-drawer';
    drawer.className = 'nd-drawer';

    const folderModal = document.createElement('div');
    folderModal.id = 'nd-folder-modal';
    folderModal.className = 'nd-modal-backdrop';
    folderModal.innerHTML = `
      <div class="nd-modal">
        <div style="display:flex;justify-content:space-between;align-items:center;">
          <strong style="font-size:16px;">Customize Folder Color &amp; Icon</strong>
          <button type="button" class="nd-btn" id="nd-fm-close">×</button>
        </div>
        <div class="nd-row-meta" id="nd-fm-name"></div>
        <div>
          <div class="nd-field" style="margin-bottom:6px;">Color</div>
          <div class="nd-color-grid" id="nd-fm-colors">${COLORS.map(c => `<button type="button" class="nd-color-swatch" data-color="${c}" style="background:${c}"></button>`).join('')}</div>
        </div>
        <div>
          <div class="nd-field" style="margin-bottom:6px;">Icon</div>
          <div class="nd-icon-grid" id="nd-fm-icons">${ICONS.map(([k, g]) => `<button type="button" class="nd-glyph-btn" data-icon="${k}" title="${k}">${g}</button>`).join('')}</div>
        </div>
        <div style="display:flex;justify-content:flex-end;gap:8px;">
          <button type="button" class="nd-btn" id="nd-fm-reset">Default</button>
          <button type="button" class="nd-btn nd-btn-primary" id="nd-fm-save">Save Look</button>
        </div>
      </div>`;

    const ctxMenu = document.createElement('div');
    ctxMenu.id = 'nd-ctx-menu';
    ctxMenu.className = 'nd-ctx-menu';

    const uploadDrawer = document.createElement('div');
    uploadDrawer.id = 'nd-upload-drawer';
    uploadDrawer.className = 'nd-upload-drawer';

    const searchHeader = document.querySelector('.search-header');
    document.body.insertBefore(backdrop, document.body.firstChild);
    document.body.insertBefore(sidebar, backdrop.nextSibling);
    document.body.insertBefore(topbar, searchHeader ? searchHeader.nextSibling : sidebar.nextSibling);
    document.body.appendChild(filterPop);
    document.body.appendChild(infoPop);

    const tabSsd = $('tab-ssd');
    if (tabSsd) {
      document.body.insertBefore(workspacePane, tabSsd);
      const ssdItems = $('ssd-items-container');
      if (ssdItems && ssdItems.parentNode) ssdItems.parentNode.insertBefore(ssdBar, ssdItems);
    } else {
      document.body.appendChild(workspacePane);
    }

    const tabMore = $('tab-more');
    const moreCardsTitle = tabMore && tabMore.querySelector('.more-cards-title');
    if (tabMore) tabMore.insertBefore(moreHub, moreCardsTitle || null);

    document.body.appendChild(drawerBackdrop);
    document.body.appendChild(drawer);
    document.body.appendChild(folderModal);
    document.body.appendChild(ctxMenu);
    document.body.appendChild(uploadDrawer);
  }

  // ------------------------------------------------------------------ Helpers & Backend API
  function online() { return !!(host && host.link && host.link.state === 'online'); }
  async function apiGet(path, params) {
    if (!host || !online()) return null;
    try {
      const r = await host.api(path, { params, timeout: 15000, noAsk: true });
      return r && r.ok ? r.data : null;
    } catch (e) { return null; }
  }
  async function apiPost(path, body, params) {
    if (!host || !online()) { toast('Connect PC first'); return null; }
    try {
      const r = await host.api(path, {
        method: 'POST',
        params,
        body: body !== undefined ? JSON.stringify(body) : undefined,
        timeout: 20000
      });
      return r;
    } catch (e) { return { ok: false, data: { error: 'Request failed' } }; }
  }

  async function refreshMeta() {
    const d = await apiGet('/api/workspace/meta');
    if (d) {
      state.meta = {
        starred: d.starred || [],
        folders: d.folders || [],
        recent: d.recent || [],
        archived: d.archived || []
      };
      const badge = $('nd-cnt-starred');
      if (badge) {
        badge.textContent = String(state.meta.starred.length);
        badge.style.display = state.meta.starred.length ? 'inline-block' : 'none';
      }
      decorateSsdItems();
    }
  }

  async function refreshBreakdown() {
    const bd = await apiGet('/api/workspace/breakdown');
    if (!bd) return;
    state.breakdown = bd;
    const total = bd.totalBytes || 0;
    const used = bd.usedBytes || 0;
    const free = bd.freeBytes || Math.max(0, total - used);
    const pct = total > 0 ? Math.min(100, Math.round((used / total) * 100)) : 0;
    const w = (n) => (total > 0 ? Math.max(n > 0 ? 1.5 : 0, (n / total) * 100).toFixed(1) : 0) + '%';
    const set = (id, t) => { const e = $(id); if (e) e.textContent = t; };
    const bar = (id, v) => { const e = $(id); if (e) e.style.width = w(v); };

    set('nd-bd-pct', pct + '%');
    set('nd-bd-summary', `${fmtBytes(used)} of ${fmtBytes(total || used)}`);
    set('nd-bd-photo', fmtBytes(bd.photosBytes || 0));
    set('nd-bd-video', fmtBytes(bd.videosBytes || 0));
    set('nd-bd-doc', fmtBytes(bd.documentsBytes || 0));
    set('nd-bd-free', fmtBytes(free));
    bar('nd-bd-photo-bar', bd.photosBytes || 0);
    bar('nd-bd-video-bar', bd.videosBytes || 0);
    bar('nd-bd-doc-bar', bd.documentsBytes || 0);
    bar('nd-bd-other-bar', bd.otherBytes || 0);
  }

  function updateHeaderChrome() {
    const look = document.documentElement.dataset.look || '';
    const isDark = look === '9drive-dark' || document.documentElement.dataset.theme === 'dark';
    const tbtn = $('nd-theme-toggle');
    if (tbtn) {
      tbtn.innerHTML = isDark
        ? '<svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M6.34 17.66l-1.41 1.41M19.07 4.93l-1.41 1.41"/></svg>'
        : '<svg viewBox="0 0 24 24"><path d="M21 12.79A9 9 0 1 1 11.21 3a7 7 0 0 0 9.79 9.79z"/></svg>';
    }
    const name = (host && host.link && host.link.pcName) || 'Workspace';
    const av = $('nd-me-avatar');
    const mn = $('nd-me-name');
    const sub = $('nd-brand-sub');
    if (av) av.textContent = (name[0] || 'C').toUpperCase();
    if (mn) mn.textContent = name;
    if (sub) sub.textContent = online() ? `${name} · Connected` : 'Cloud Workspace';
    const upBtn = $('nd-more-update-btn');
    if (upBtn) upBtn.style.display = (typeof CloudSsdNative !== 'undefined') ? '' : 'none';

    document.querySelectorAll('.nd-nav-btn').forEach(b => {
      const k = b.dataset.ndNav;
      let active = false;
      if (state.view && !['home', 'ssd'].includes(state.view)) active = k === state.view;
      else if (host && host.getActiveTab) {
        const tab = host.getActiveTab();
        active = (k === tab) || (k === 'tab:' + tab);
      }
      b.classList.toggle('active', active);
    });
  }

  // ------------------------------------------------------------------ Workspace Navigation & Views
  function leaveWorkspace(targetTab, keepSsdLevel) {
    state.view = targetTab || 'home';
    document.body.classList.remove('nd-in-workspace');
    const wp = $('nd-workspace-pane');
    if (wp) wp.classList.remove('active');
    stopQuotaAuto();
    if (host && targetTab) {
      if (targetTab === 'ssd' && keepSsdLevel && host.ssd && online()) {
        host.ssd.level = 'device';
        host.switchTab('ssd', true);
        if (host.openSsdTab) host.openSsdTab();
      } else {
        host.switchTab(targetTab, !!keepSsdLevel);
      }
    }
    updateHeaderChrome();
    closeMobileSidebar();
  }

  function openWorkspace(viewKey) {
    state.view = viewKey;
    document.body.classList.add('nd-in-workspace');
    const wp = $('nd-workspace-pane');
    if (wp) wp.classList.add('active');
    closeMobileSidebar();
    updateHeaderChrome();
    renderWorkspace(viewKey);
  }

  function stopQuotaAuto() {
    state.autoRefreshQuota = false;
    if (state.quotaTimer) { clearInterval(state.quotaTimer); state.quotaTimer = 0; }
  }

  async function renderWorkspace(key) {
    const wp = $('nd-workspace-pane');
    if (!wp) return;
    if (key !== 'quota') stopQuotaAuto();

    const header = (title, sub, actionsHtml = '') => `
      <div class="nd-ws-head">
        <div><div class="nd-ws-title">${esc(title)}</div><div class="nd-ws-sub">${esc(sub)}</div></div>
        <div class="nd-ws-actions">
          ${actionsHtml}
          <button type="button" class="nd-btn" data-nd-act="back-files">Open All Files</button>
        </div>
      </div>`;

    if (!online() && key !== 'search') {
      wp.innerHTML = header(titleFor(key), 'PC is not connected right now') +
        `<div class="nd-table-card"><div class="nd-row-item"><div class="nd-row-main"><div class="nd-row-name">Connect or pair your PC first</div><div class="nd-row-meta">Cloud Workspace views talk live with Cloud-SSD on your PC.</div></div><button type="button" class="nd-btn nd-btn-primary" data-nd-act="go-home">Go Home</button></div></div>`;
      return;
    }

    wp.innerHTML = header(titleFor(key), 'Loading…') + '<div class="nd-table-card"><div class="nd-row-item">Fetching workspace data…</div></div>';

    if (key === 'quota') await renderQuotaView(wp, header);
    else if (key === 'shared') await renderSharedView(wp, header);
    else if (key === 'starred') await renderStarredView(wp, header);
    else if (key === 'recent') await renderRecentView(wp, header);
    else if (key === 'archived') await renderArchivedView(wp, header);
    else if (key === 'trash') await renderTrashView(wp, header);
    else if (key === 'activity') await renderActivityView(wp, header);
    else if (key === 'api') await renderApiView(wp, header);
    else if (key === 'search') renderAdvancedSearchResults(wp, header);
  }

  function titleFor(k) {
    return ({
      quota: 'Storage Quota Tracker', shared: 'Shared Links', starred: 'Starred Items',
      recent: 'Recent Activity & Files', archived: 'Archived Items', trash: 'Recycle Bin',
      activity: 'Activity Log', api: 'API Management & Backups', search: 'Filtered Search Results'
    })[k] || 'Workspace';
  }

  async function renderQuotaView(wp, header) {
    const [qData, bdData] = await Promise.all([apiGet('/api/storage/quota'), apiGet('/api/workspace/breakdown')]);
    const drives = (qData && qData.accounts) || (qData && qData.drives) || [];
    const total = (bdData && bdData.totalBytes) || drives.reduce((s, d) => s + (d.totalBytes || 0), 0);
    const used = (bdData && bdData.usedBytes) || drives.reduce((s, d) => s + (d.usedBytes || 0), 0);
    const free = Math.max(0, total - used);

    wp.innerHTML = header('Storage Quota Tracker', 'Real-time storage distribution across mounted cloud accounts',
      `<button type="button" class="nd-btn ${state.autoRefreshQuota ? 'nd-btn-primary' : ''}" data-nd-act="toggle-quota-auto">${state.autoRefreshQuota ? 'Auto-refresh ON (35s)' : 'Auto-refresh OFF'}</button>
       <button type="button" class="nd-btn" data-nd-act="reload-ws">Refresh</button>`) +
      `<div class="nd-kpi-grid">
        <div class="nd-kpi-card"><div class="nd-kpi-label">Total Storage</div><div class="nd-kpi-val">${esc(fmtBytes(total))}</div><div class="nd-kpi-sub">Combined pool</div></div>
        <div class="nd-kpi-card"><div class="nd-kpi-label">Used Storage</div><div class="nd-kpi-val">${esc(fmtBytes(used))}</div><div class="nd-kpi-sub">${total ? Math.round((used / total) * 100) : 0}% used</div></div>
        <div class="nd-kpi-card"><div class="nd-kpi-label">Available</div><div class="nd-kpi-val">${esc(fmtBytes(free))}</div><div class="nd-kpi-sub">Ready for uploads</div></div>
        <div class="nd-kpi-card"><div class="nd-kpi-label">Accounts</div><div class="nd-kpi-val">${drives.length || (bdData ? bdData.accountCount : 0)}</div><div class="nd-kpi-sub">Connected clouds</div></div>
      </div>
      <div class="nd-table-card">
        ${drives.length ? drives.map(d => {
          const dt = d.totalBytes || 0, du = d.usedBytes || 0, pct = dt ? Math.round((du / dt) * 100) : 0;
          return `<div class="nd-row-item">
            <div class="nd-row-main">
              <div class="nd-row-name">${esc(d.name || d.driveLetter || d.accountId || 'Cloud Account')}</div>
              <div class="nd-row-meta">${esc(fmtBytes(du))} of ${esc(fmtBytes(dt))} (${pct}%) · ${esc(d.provider || 'Cloud')}</div>
              <div class="nd-bd-bar" style="margin-top:6px;"><div class="nd-bd-seg nd-bd-photo" style="width:${pct}%;background:var(--nd-btn-grad);"></div></div>
            </div>
            <span class="nd-badge nd-b-up">${d.mounted === false ? 'Unmounted' : 'Online'}</span>
          </div>`;
        }).join('') : '<div class="nd-row-item"><div class="nd-row-main">No detailed account quota records available yet.</div></div>'}
      </div>`;
  }

  async function renderSharedView(wp, header) {
    const d = await apiGet('/api/links');
    const links = (d && d.links) || [];
    const active = links.filter(l => l.usable);
    wp.innerHTML = header('Shared Links', 'Public Web Viewer URLs (/v/) & direct stream links',
      '<button type="button" class="nd-btn" data-nd-act="reload-ws">Refresh</button>') +
      `<div class="nd-kpi-grid">
        <div class="nd-kpi-card"><div class="nd-kpi-label">Active Links</div><div class="nd-kpi-val">${active.length}</div></div>
        <div class="nd-kpi-card"><div class="nd-kpi-label">Total Links</div><div class="nd-kpi-val">${links.length}</div></div>
        <div class="nd-kpi-card"><div class="nd-kpi-label">Downloads</div><div class="nd-kpi-val">${links.reduce((s, l) => s + (l.downloads || 0), 0)}</div></div>
      </div>
      <div class="nd-table-card">
        ${links.length ? links.map(l => `
          <div class="nd-row-item">
            <div class="nd-row-main">
              <div class="nd-row-name">${esc(l.name)} <span class="nd-badge ${l.usable ? 'nd-b-up' : 'nd-b-del'}">${l.usable ? 'Active' : 'Expired'}</span></div>
              <div class="nd-row-meta">${l.downloads || 0}${l.maxDownloads ? '/' + l.maxDownloads : ''} downloads · ${esc(l.viewerUrl || '')}</div>
            </div>
            <div class="nd-row-btns">
              <button type="button" class="nd-btn" data-nd-copy="${esc(l.viewerUrl)}">Copy Link</button>
              <button type="button" class="nd-btn" data-nd-copy="${esc(`<iframe src="${l.viewerUrl}" width="100%" height="520" style="border:0;border-radius:12px;"></iframe>`)}">Embed HTML</button>
              <button type="button" class="nd-btn" data-nd-open-url="${esc(l.viewerUrl)}">Open</button>
              ${l.usable ? `<button type="button" class="nd-btn danger" data-nd-revoke-link="${esc(l.id)}">Revoke</button>` : ''}
            </div>
          </div>`).join('') : '<div class="nd-row-item"><div class="nd-row-main">No shared links created yet. Use Share on any file!</div></div>'}
      </div>`;
  }

  async function renderStarredView(wp, header) {
    await refreshMeta();
    const list = state.meta.starred || [];
    wp.innerHTML = header('Starred Items', 'Pinned favorite files and folders synced with Desktop',
      '<button type="button" class="nd-btn" data-nd-act="reload-ws">Refresh</button>') +
      `<div class="nd-table-card">
        ${list.length ? list.map((s, idx) => `
          <div class="nd-row-item">
            <div class="nd-row-main">
              <div class="nd-row-name">${s.isDir ? '📁' : '📄'} ${esc(s.name)}</div>
              <div class="nd-row-meta">${esc(s.path)} ${s.sizeBytes ? '· ' + esc(fmtBytes(s.sizeBytes)) : ''}</div>
            </div>
            <div class="nd-row-btns">
              <button type="button" class="nd-btn" data-nd-open-star="${idx}">Open</button>
              <button type="button" class="nd-btn danger" data-nd-unstar="${idx}">Unstar</button>
            </div>
          </div>`).join('') : '<div class="nd-row-item"><div class="nd-row-main">No starred items yet. Tap Star on any file or folder in All Files.</div></div>'}
      </div>`;
  }

  async function renderRecentView(wp, header) {
    await refreshMeta();
    const list = state.meta.recent || [];
    wp.innerHTML = header('Recent Files', 'Latest opened, uploaded, and shared items',
      '<button type="button" class="nd-btn" data-nd-act="reload-ws">Refresh</button>') +
      `<div class="nd-table-card">
        ${list.length ? list.map((r, idx) => `
          <div class="nd-row-item">
            <div class="nd-row-main">
              <div class="nd-row-name">${esc(r.name)} <span class="nd-badge nd-b-info">${esc(r.action || 'Opened')}</span></div>
              <div class="nd-row-meta">${esc(r.path)} · ${esc(fmtDate(r.accessedAt))}</div>
            </div>
            <div class="nd-row-btns">
              <button type="button" class="nd-btn" data-nd-open-recent="${idx}">Open</button>
            </div>
          </div>`).join('') : '<div class="nd-row-item"><div class="nd-row-main">No recent items recorded yet.</div></div>'}
      </div>`;
  }

  async function renderArchivedView(wp, header) {
    await refreshMeta();
    const list = state.meta.archived || [];
    wp.innerHTML = header('Archived Items', 'Items tucked away cleanly from active folders without losing them',
      '<button type="button" class="nd-btn" data-nd-act="reload-ws">Refresh</button>') +
      `<div class="nd-table-card">
        ${list.length ? list.map(a => `
          <div class="nd-row-item">
            <div class="nd-row-main">
              <div class="nd-row-name">${a.isDir ? '📦' : '📄'} ${esc(a.name)}</div>
              <div class="nd-row-meta">From: ${esc(a.originalPath)} · ${esc(fmtBytes(a.sizeBytes || 0))}</div>
            </div>
            <div class="nd-row-btns">
              <button type="button" class="nd-btn nd-btn-primary" data-nd-unarchive="${esc(a.id)}">Restore</button>
              <button type="button" class="nd-btn danger" data-nd-unarchive-del="${esc(a.id)}">Delete Permanently</button>
            </div>
          </div>`).join('') : '<div class="nd-row-item"><div class="nd-row-main">Archive is empty.</div></div>'}
      </div>`;
  }

  async function renderTrashView(wp, header) {
    const d = await apiGet('/api/trash/list');
    const items = (d && (d.items || d.files)) || [];
    wp.innerHTML = header('Recycle Bin', 'Safely deleted files waiting for restore or cleanup',
      `<button type="button" class="nd-btn" data-nd-act="reload-ws">Refresh</button>
       ${items.length ? '<button type="button" class="nd-btn danger" data-nd-act="empty-trash">Empty Bin</button>' : ''}`) +
      `<div class="nd-table-card">
        ${items.length ? items.map(t => `
          <div class="nd-row-item">
            <div class="nd-row-main">
              <div class="nd-row-name">${esc(t.name)}</div>
              <div class="nd-row-meta">Original: ${esc(t.originalPath || t.path || '—')} · ${esc(fmtBytes(t.sizeBytes || t.size || 0))}</div>
            </div>
            <div class="nd-row-btns">
              <button type="button" class="nd-btn nd-btn-primary" data-nd-restore-trash="${esc(t.id)}">Restore</button>
            </div>
          </div>`).join('') : '<div class="nd-row-item"><div class="nd-row-main">Recycle Bin is empty.</div></div>'}
      </div>`;
  }

  function badgeClass(type) {
    const t = String(type || '').toUpperCase();
    if (t.includes('UPLOAD') || t.includes('CREATE')) return 'nd-b-up';
    if (t.includes('DOWNLOAD')) return 'nd-b-dl';
    if (t.includes('SHARE') || t.includes('LINK')) return 'nd-b-shr';
    if (t.includes('DELETE') || t.includes('TRASH')) return 'nd-b-del';
    if (t.includes('MOVE') || t.includes('ARCHIVE')) return 'nd-b-mov';
    return 'nd-b-info';
  }

  async function renderActivityView(wp, header) {
    const d = await apiGet('/api/activity/logs', { limit: 100 });
    const logs = (d && (d.entries || d.logs)) || [];
    wp.innerHTML = header('Activity Log', 'Color-coded file & workspace audit trail',
      '<button type="button" class="nd-btn" data-nd-act="reload-ws">Refresh</button>') +
      `<div class="nd-table-card">
        ${logs.length ? logs.map(e => `
          <div class="nd-row-item">
            <div class="nd-row-main">
              <div class="nd-row-name"><span class="nd-badge ${badgeClass(e.action || e.type)}">${esc(e.action || e.type || 'EVENT')}</span> ${esc(e.fileName || e.target || e.message || '')}</div>
              <div class="nd-row-meta">${esc(e.details || e.path || '')} · ${esc(fmtDate(e.timestamp || e.at))}</div>
            </div>
          </div>`).join('') : '<div class="nd-row-item"><div class="nd-row-main">No workspace events recorded yet.</div></div>'}
      </div>`;
  }

  async function renderApiView(wp, header) {
    const d = await apiGet('/api/keys');
    const keys = (d && d.keys) || [];
    const base = (host && host.link && host.link.server) || location.origin;
    const sampleKey = (keys[0] && keys[0].prefix ? keys[0].prefix + '…' : 'YOUR_API_KEY');
    const curlCode = `curl -H "X-API-Key: ${sampleKey}" "${base}/api/v1/files"`;
    const jsCode = `const res = await fetch("${base}/api/v1/files", {\n  headers: { "X-API-Key": "${sampleKey}" }\n});\nconst data = await res.json();`;

    wp.innerHTML = header('API Keys & Config Backup', 'Headless developer API keys, cURL/JS docs, and JSON config backup/restore',
      '<button type="button" class="nd-btn nd-btn-primary" data-nd-act="create-api-key">+ New API Key</button>') +
      `<div class="nd-kpi-grid">
        <div class="nd-kpi-card"><div class="nd-kpi-label">Active Keys</div><div class="nd-kpi-val">${keys.filter(k => !k.revoked).length}</div></div>
        <div class="nd-kpi-card"><div class="nd-kpi-label">Used Keys</div><div class="nd-kpi-val">${keys.filter(k => (k.useCount || 0) > 0).length}</div></div>
        <div class="nd-kpi-card"><div class="nd-kpi-label">Endpoint</div><div class="nd-kpi-val" style="font-size:16px;">1 Live</div><div class="nd-kpi-sub">${esc(base)}/api/v1</div></div>
      </div>
      <div class="nd-table-card">
        ${keys.length ? keys.map(k => `
          <div class="nd-row-item">
            <div class="nd-row-main">
              <div class="nd-row-name">${esc(k.name)} <span class="nd-badge ${k.revoked ? 'nd-b-del' : 'nd-b-up'}">${esc(k.prefix || 'cs_')}…</span></div>
              <div class="nd-row-meta">Scope: ${esc(k.scope || 'read')} · Uses: ${k.useCount || 0}</div>
            </div>
            <button type="button" class="nd-btn danger" data-nd-revoke-key="${esc(k.id)}">Revoke</button>
          </div>`).join('') : '<div class="nd-row-item"><div class="nd-row-main">No API keys created yet.</div></div>'}
      </div>
      <div class="nd-two-col">
        <div class="nd-card" style="padding:14px;">
          <div style="display:flex;justify-content:space-between;margin-bottom:8px;"><strong>cURL Example</strong><button type="button" class="nd-btn" data-nd-copy="${esc(curlCode)}">Copy</button></div>
          <pre class="nd-code-box">${esc(curlCode)}</pre>
        </div>
        <div class="nd-card" style="padding:14px;">
          <div style="display:flex;justify-content:space-between;margin-bottom:8px;"><strong>JavaScript Fetch</strong><button type="button" class="nd-btn" data-nd-copy="${esc(jsCode)}">Copy</button></div>
          <pre class="nd-code-box">${esc(jsCode)}</pre>
        </div>
      </div>
      <div class="nd-two-col">
        <div class="nd-emerald-card">
          <div style="font-size:15px;font-weight:700;margin-bottom:4px;">Download Configuration Backup</div>
          <div class="nd-row-meta" style="margin-bottom:12px;">Export encrypted settings, folder colors, starred items &amp; paired devices snapshot.</div>
          <button type="button" class="nd-btn nd-btn-primary" data-nd-act="download-backup">Download JSON Backup</button>
        </div>
        <div class="nd-amber-card">
          <div style="font-size:15px;font-weight:700;margin-bottom:4px;">Restore Configuration Backup</div>
          <div class="nd-row-meta" style="margin-bottom:12px;">Select a previously exported Cloud-SSD configuration JSON file to restore safely.</div>
          <label class="nd-btn" style="cursor:pointer;">Choose Backup JSON<input type="file" id="nd-restore-file" accept=".json,application/json" style="display:none;"></label>
        </div>
      </div>`;
  }

  function renderAdvancedSearchResults(wp, header) {
    const list = state.lastSearchResults || [];
    wp.innerHTML = header('Filtered Search Results', `${list.length} matching entries found`,
      '<button type="button" class="nd-btn" id="nd-open-flt-again">Edit Filters</button>') +
      `<div class="nd-table-card">
        ${list.length ? list.map((f, idx) => `
          <div class="nd-row-item">
            <div class="nd-row-main">
              <div class="nd-row-name">${f.isDirectory || f.isFolder ? '📁' : '📄'} ${esc(f.name)}</div>
              <div class="nd-row-meta">${esc(f.path || '')} · ${f.size ? esc(fmtBytes(f.size)) : '—'}</div>
            </div>
            <div class="nd-row-btns">
              <button type="button" class="nd-btn" data-nd-open-search="${idx}">Details</button>
            </div>
          </div>`).join('') : '<div class="nd-row-item"><div class="nd-row-main">No files matched those filters.</div></div>'}
      </div>`;
  }

  // ------------------------------------------------------------------ Cloud SSD File Enhancements
  function folderStyleFor(fo) {
    if (!fo || !state.meta.folders) return null;
    const id = itemId(fo).toLowerCase();
    const p = (fo.path || '').toLowerCase();
    return state.meta.folders.find(s => {
      const sp = String(s.path || '').toLowerCase();
      return sp && (sp === id || sp === p);
    }) || null;
  }

  function decorateSsdItems() {
    const box = $('ssd-items-container');
    if (!box) return;
    ['xs', 'sm', 'md', 'lg'].forEach(s => box.classList.remove('nd-scale-' + s));
    box.classList.add('nd-scale-' + state.scale);

    const folders = (host && host.ssd && host.ssd.view && host.ssd.view.folders) || [];
    const files = (host && host.ssd && host.ssd.view && host.ssd.view.files) || [];

    box.querySelectorAll('.folder-item').forEach(el => {
      const idx = +el.dataset.i;
      const fo = folders[idx];
      if (!fo) return;
      const sty = folderStyleFor(fo);
      const iconBox = el.querySelector('.folder-icon');
      if (iconBox && sty) {
        if (sty.color) { iconBox.style.color = sty.color; el.style.borderColor = sty.color + '44'; }
        const glyph = sty.iconKey && ICON_MAP[sty.iconKey];
        if (glyph) {
          let badge = iconBox.querySelector('.nd-folder-glyph');
          if (!badge) {
            badge = document.createElement('span');
            badge.className = 'nd-folder-glyph';
            const svgEl = iconBox.querySelector('svg');
            if (svgEl) svgEl.style.display = 'none';
            iconBox.insertBefore(badge, iconBox.firstChild);
          }
          badge.textContent = glyph;
        }
      }
      // Drop target for Drag & Drop Move
      el.addEventListener('dragover', (e) => { if (isNineDrive()) { e.preventDefault(); el.classList.add('nd-drop-target'); } });
      el.addEventListener('dragleave', () => el.classList.remove('nd-drop-target'));
      el.addEventListener('drop', async (e) => {
        el.classList.remove('nd-drop-target');
        if (!isNineDrive()) return;
        const srcId = e.dataTransfer && e.dataTransfer.getData('text/cloudssd-id');
        const destId = itemId(fo);
        if (srcId && destId && srcId !== destId) {
          e.preventDefault(); e.stopPropagation();
          const r = await apiPost('/api/fs/move', { path: srcId, to: destId });
          if (r && r.ok) { toast('Moved into ' + fo.name); host.loadSsd(host.ssd.path); }
          else toast((r && r.data && r.data.error) || 'Move failed');
        }
      });
    });

    box.querySelectorAll('.file-item').forEach(el => {
      const idx = +el.dataset.i;
      const f = files[idx];
      if (!f) return;
      el.setAttribute('draggable', 'true');
      el.addEventListener('dragstart', (e) => {
        if (e.dataTransfer) e.dataTransfer.setData('text/cloudssd-id', itemId(f));
      });
      if (!el.querySelector('.nd-quick-acts')) {
        const qa = document.createElement('div');
        qa.className = 'nd-quick-acts';
        qa.innerHTML = `
          <button type="button" class="nd-qbtn" title="Copy Share Link" data-nd-qact="link" data-i="${idx}">Link</button>
          <button type="button" class="nd-qbtn" title="Star" data-nd-qact="star" data-i="${idx}">★</button>
          <button type="button" class="nd-qbtn" title="File Details" data-nd-qact="details" data-i="${idx}">Info</button>`;
        const moreBtn = el.querySelector('.item-more-btn');
        if (moreBtn) el.insertBefore(qa, moreBtn);
        else el.appendChild(qa);
      }
    });
  }

  // ------------------------------------------------------------------ Slide-Over Details Drawer
  async function openDetailsDrawer(f) {
    state.detailsItem = f;
    const id = itemId(f);
    const starred = (state.meta.starred || []).some(s => String(s.path).toLowerCase() === String(id).toLowerCase());
    const dr = $('nd-drawer'), bd = $('nd-drawer-backdrop');
    if (!dr || !bd) return;
    const isImg = /\.(png|jpe?g|gif|webp|bmp)$/i.test(f.name || '');
    const previewUrl = (!f.isFolder && !f.isDirectory && host && id) ? host.apiUrl('/api/fs/read', { path: id }) : '';
    dr.innerHTML = `
      <div style="display:flex;justify-content:space-between;align-items:center;">
        <strong style="font-size:16px;">File Details</strong>
        <button type="button" class="nd-btn" id="nd-dr-close">×</button>
      </div>
      <div class="nd-card" style="padding:14px;text-align:center;">
        ${isImg && previewUrl ? `<img src="${esc(previewUrl)}" alt="" style="max-width:100%;max-height:220px;border-radius:10px;">` : `<div style="font-size:40px;">${f.isFolder ? '📁' : '📄'}</div>`}
        <div style="font-weight:700;margin-top:8px;word-break:break-word;">${esc(f.name)}</div>
        <div class="nd-row-meta">${f.isFolder ? 'Folder' : esc(fmtBytes(f.size || 0))}</div>
      </div>
      <div class="nd-card" style="padding:12px;font-size:12.5px;display:flex;flex-direction:column;gap:6px;">
        <div><span style="color:var(--dim)">Location:</span><div style="word-break:break-all;margin-top:2px;">${esc(f.path || id)}</div></div>
        <div><span style="color:var(--dim)">Modified:</span> ${esc(fmtDate(f.modified) || '—')}</div>
      </div>
      <div style="display:grid;grid-template-columns:1fr 1fr;gap:8px;">
        <button type="button" class="nd-btn nd-btn-primary" id="nd-dr-star">${starred ? '★ Unstar' : '☆ Star'}</button>
        ${!f.isFolder ? '<button type="button" class="nd-btn" id="nd-dr-share">🔗 Share Link</button>' : '<button type="button" class="nd-btn" id="nd-dr-style">🎨 Folder Style</button>'}
        <button type="button" class="nd-btn" id="nd-dr-archive">📦 Archive</button>
        <button type="button" class="nd-btn" id="nd-dr-full">Full Info Sheet</button>
      </div>`;
    bd.classList.add('open');
    dr.classList.add('open');
    if (online() && id && !f.isFolder) {
      apiPost('/api/workspace/recent', { path: id, name: f.name, isDir: false, sizeBytes: f.size || 0, action: 'Viewed' });
    }
  }
  function closeDrawer() {
    $('nd-drawer')?.classList.remove('open');
    $('nd-drawer-backdrop')?.classList.remove('open');
  }

  // ------------------------------------------------------------------ Folder Style Modal
  function openFolderStyleModal(item) {
    state.folderEditTarget = item;
    const sty = folderStyleFor(item) || { color: COLORS[0], iconKey: 'folder' };
    $('nd-fm-name').textContent = item.name || item.path;
    document.querySelectorAll('#nd-fm-colors .nd-color-swatch').forEach(b => b.classList.toggle('active', b.dataset.color === (sty.color || COLORS[0])));
    document.querySelectorAll('#nd-fm-icons .nd-glyph-btn').forEach(b => b.classList.toggle('active', b.dataset.icon === (sty.iconKey || 'folder')));
    $('nd-folder-modal').classList.add('open');
  }

  // ------------------------------------------------------------------ Drag & Drop OS File Upload + Progress Drawer
  function uploadFilesWithProgress(files, folderId) {
    if (!files.length || !folderId || !host) return;
    const drawer = $('nd-upload-drawer');
    const url = host.apiUrl('/api/upload', { path: folderId });
    Array.from(files).forEach((file) => {
      const item = { name: file.name, pct: 0, status: 'Uploading…' };
      state.uploads.unshift(item);
      renderUploadDrawer();
      const xhr = new XMLHttpRequest();
      xhr.open('POST', url, true);
      xhr.upload.onprogress = (e) => {
        if (e.lengthComputable) { item.pct = Math.round((e.loaded / e.total) * 100); renderUploadDrawer(); }
      };
      xhr.onload = () => {
        item.pct = 100;
        item.status = xhr.status >= 200 && xhr.status < 300 ? 'Done' : 'Failed';
        renderUploadDrawer();
        if (xhr.status >= 200 && xhr.status < 300 && host.ssd.path) host.loadSsd(host.ssd.path);
      };
      xhr.onerror = () => { item.status = 'Error'; renderUploadDrawer(); };
      const fd = new FormData();
      fd.append('file', file, file.name);
      xhr.send(fd);
    });
    if (drawer) drawer.classList.add('open');
  }
  function renderUploadDrawer() {
    const d = $('nd-upload-drawer');
    if (!d) return;
    const list = state.uploads.slice(0, 4);
    d.classList.toggle('open', list.length > 0);
    d.innerHTML = `<div style="display:flex;justify-content:space-between;align-items:center;"><strong style="font-size:13px;">Uploads (${list.length})</strong><button type="button" class="nd-btn" id="nd-up-clear">Clear</button></div>` +
      list.map(u => `<div><div style="display:flex;justify-content:space-between;font-size:12px;"><span>${esc(u.name)}</span><span>${esc(u.status === 'Done' ? 'Done' : u.pct + '%')}</span></div><div class="nd-bd-bar" style="margin-top:4px;"><div class="nd-bd-seg nd-bd-photo" style="width:${u.pct}%;background:var(--nd-btn-grad);"></div></div></div>`).join('');
  }

  // ------------------------------------------------------------------ Context Menu & Actions
  function showContextMenu(x, y, item) {
    const m = $('nd-ctx-menu');
    if (!m) return;
    state.ctxTarget = item;
    const id = itemId(item);
    const starred = (state.meta.starred || []).some(s => String(s.path).toLowerCase() === String(id).toLowerCase());
    m.innerHTML = `
      <button type="button" class="nd-ctx-item" data-nd-ctx="details">ℹ️ Details &amp; Preview</button>
      <button type="button" class="nd-ctx-item" data-nd-ctx="star">${starred ? '★ Unstar' : '☆ Add to Starred'}</button>
      ${item.isFolder
        ? '<button type="button" class="nd-ctx-item" data-nd-ctx="style">🎨 Folder Color &amp; Icon</button>'
        : '<button type="button" class="nd-ctx-item" data-nd-ctx="share">🔗 Create Share Link</button>'}
      <button type="button" class="nd-ctx-item" data-nd-ctx="archive">📦 Move to Archive</button>
      <button type="button" class="nd-ctx-item danger" data-nd-ctx="more">⋯ All File Actions</button>`;
    m.style.left = Math.min(x, window.innerWidth - 210) + 'px';
    m.style.top = Math.min(y, window.innerHeight - 220) + 'px';
    m.classList.add('open');
  }
  function hideContextMenu() { $('nd-ctx-menu')?.classList.remove('open'); }
  function closeMobileSidebar() {
    $('nd-sidebar')?.classList.remove('open');
    $('nd-sidebar-backdrop')?.classList.remove('open');
  }

  // ------------------------------------------------------------------ Event Wiring
  function wire() {
    const searchIn = $('nd-search-input');
    const origSearch = $('global-search-input');
    if (searchIn && origSearch) {
      searchIn.addEventListener('input', () => {
        origSearch.value = searchIn.value;
        origSearch.dispatchEvent(new Event('input', { bubbles: true }));
      });
      searchIn.addEventListener('keydown', (e) => {
        if (e.key === 'Enter' && searchIn.value.trim().length >= 2) {
          host.runSearch(searchIn.value.trim());
        }
      });
    }

    $('nd-menu-btn')?.addEventListener('click', () => {
      $('nd-sidebar')?.classList.toggle('open');
      $('nd-sidebar-backdrop')?.classList.toggle('open');
    });
    $('nd-sidebar-backdrop')?.addEventListener('click', closeMobileSidebar);

    const toggleLightDark = () => {
      if (!host) return;
      const cur = host.lookMode();
      host.setLook(cur === '9drive-light' ? '9drive-dark' : '9drive-light');
      updateHeaderChrome();
    };
    $('nd-theme-toggle')?.addEventListener('click', toggleLightDark);
    $('nd-more-theme-btn')?.addEventListener('click', toggleLightDark);

    $('nd-me-btn')?.addEventListener('click', () => { if (host) host.openProfile(); });

    $('nd-filter-btn')?.addEventListener('click', (e) => {
      e.stopPropagation();
      $('nd-info-pop')?.classList.remove('open');
      $('nd-filter-pop')?.classList.toggle('open');
    });
    $('nd-flt-close')?.addEventListener('click', () => $('nd-filter-pop')?.classList.remove('open'));
    $('nd-flt-reset')?.addEventListener('click', () => {
      $('nd-flt-kind').value = 'all';
      $('nd-flt-min').value = '';
      $('nd-flt-max').value = '';
      $('nd-flt-start').value = '';
      $('nd-flt-end').value = '';
    });
    $('nd-flt-apply')?.addEventListener('click', async () => {
      $('nd-filter-pop')?.classList.remove('open');
      const params = {
        path: (host && host.ssd && host.ssd.path) || (host && host.ssdPlaces && (host.ssdPlaces()[0] || {}).root) || '',
        q: ($('nd-search-input')?.value || '').trim(),
        kind: $('nd-flt-kind').value
      };
      const minMb = parseFloat($('nd-flt-min').value);
      const maxMb = parseFloat($('nd-flt-max').value);
      if (!isNaN(minMb) && minMb > 0) params.minSize = Math.round(minMb * 1024 * 1024);
      if (!isNaN(maxMb) && maxMb > 0) params.maxSize = Math.round(maxMb * 1024 * 1024);
      if ($('nd-flt-start').value) params.startDate = $('nd-flt-start').value;
      if ($('nd-flt-end').value) params.endDate = $('nd-flt-end').value;
      const r = await apiGet('/api/fs/search', params);
      state.lastSearchResults = (r && (r.entries || r.results)) || [];
      openWorkspace('search');
    });

    $('nd-info-btn')?.addEventListener('click', (e) => {
      e.stopPropagation();
      $('nd-filter-pop')?.classList.remove('open');
      const pop = $('nd-info-pop');
      if (!pop) return;
      const pc = (host && host.link && host.link.pcName) || 'PC';
      const st = online() ? 'Online · Connected' : 'Offline';
      const bd = state.breakdown;
      pop.innerHTML = `
        <div class="nd-popover-title"><span>Workspace Status &amp; Info</span><button type="button" class="nd-btn" id="nd-info-close">×</button></div>
        <div class="nd-row-meta"><strong>${esc(pc)}</strong> · ${esc(st)}</div>
        ${bd ? `<div class="nd-row-meta">Storage: ${esc(fmtBytes(bd.usedBytes))} used across ${bd.accountCount} accounts</div>` : ''}
        <div style="display:flex;gap:8px;flex-wrap:wrap;margin-top:4px;">
          <button type="button" class="nd-btn" id="nd-info-activity">View Activity Log</button>
          <button type="button" class="nd-btn" id="nd-info-settings">Open Settings</button>
        </div>`;
      pop.classList.toggle('open');
    });

    // Global delegated clicks
    document.addEventListener('click', async (e) => {
      if (!e.target.closest('#nd-ctx-menu')) hideContextMenu();
      if (!e.target.closest('#nd-filter-pop') && !e.target.closest('#nd-filter-btn')) $('nd-filter-pop')?.classList.remove('open');
      if (!e.target.closest('#nd-info-pop') && !e.target.closest('#nd-info-btn')) $('nd-info-pop')?.classList.remove('open');

      if (e.target.id === 'nd-info-close') $('nd-info-pop')?.classList.remove('open');
      if (e.target.id === 'nd-info-activity') { $('nd-info-pop')?.classList.remove('open'); openWorkspace('activity'); }
      if (e.target.id === 'nd-info-settings') { $('nd-info-pop')?.classList.remove('open'); if (host) host.openSettings(); }
      if (e.target.id === 'nd-open-flt-again') { $('nd-filter-pop')?.classList.add('open'); }
      if (e.target.id === 'nd-dr-close' || e.target.id === 'nd-drawer-backdrop') closeDrawer();
      if (e.target.id === 'nd-fm-close') $('nd-folder-modal')?.classList.remove('open');
      if (e.target.id === 'nd-up-clear') { state.uploads = []; renderUploadDrawer(); }

      const navBtn = e.target.closest('[data-nd-nav]');
      if (navBtn) {
        const k = navBtn.dataset.ndNav;
        if (k === 'home') leaveWorkspace('home');
        else if (k === 'ssd') leaveWorkspace('ssd', true);
        else if (k.startsWith('tab:')) leaveWorkspace(k.slice(4));
        else openWorkspace(k);
        return;
      }

      const chip = e.target.closest('[data-nd-chip]');
      if (chip) {
        const k = chip.dataset.ndChip;
        if (k !== 'ssd') openWorkspace(k);
        return;
      }

      const scaleBtn = e.target.closest('[data-nd-scale]');
      if (scaleBtn) {
        state.scale = scaleBtn.dataset.ndScale;
        localStorage.setItem('cloudssd_9drive_scale', state.scale);
        document.querySelectorAll('[data-nd-scale]').forEach(b => b.classList.toggle('active', b.dataset.ndScale === state.scale));
        decorateSsdItems();
        return;
      }

      if (e.target.id === 'nd-ssd-newdir' && host && host.actions['fs-menu']) { host.actions['fs-menu'](); return; }
      if (e.target.id === 'nd-ssd-upload' && host) {
        const up = document.createElement('input');
        up.type = 'file'; up.multiple = true;
        up.onchange = () => {
          const fid = window.CloudSsdFs && window.CloudSsdFs.idOf(host.ssd.path);
          if (fid) uploadFilesWithProgress(up.files, fid);
          else toast('Open a cloud folder first');
        };
        up.click();
        return;
      }

      // Quick inline hover actions on SSD items
      const qact = e.target.closest('[data-nd-qact]');
      if (qact) {
        e.stopPropagation();
        const f = host && host.ssd && host.ssd.view && host.ssd.view.files[+qact.dataset.i];
        if (!f) return;
        const fid = itemId(f);
        if (qact.dataset.ndQact === 'details') openDetailsDrawer(f);
        else if (qact.dataset.ndQact === 'star') {
          await apiPost('/api/workspace/star', { path: fid, name: f.name, isDir: false, sizeBytes: f.size || 0 });
          await refreshMeta(); toast('Updated Starred');
        } else if (qact.dataset.ndQact === 'link') {
          const r = await apiPost('/api/links/create', { path: fid, hours: 24 });
          if (r && r.ok && r.data && r.data.link) copyText(r.data.link.viewerUrl, 'Share link');
          else toast((r && r.data && r.data.error) || 'Could not create link');
        }
        return;
      }

      // Drawer actions
      if (e.target.id === 'nd-dr-star' && state.detailsItem) {
        const it = state.detailsItem, id = itemId(it);
        await apiPost('/api/workspace/star', { path: id, name: it.name, isDir: !!it.isFolder, sizeBytes: it.size || 0 });
        await refreshMeta(); openDetailsDrawer(it);
      } else if (e.target.id === 'nd-dr-share' && state.detailsItem) {
        const r = await apiPost('/api/links/create', { path: itemId(state.detailsItem), hours: 24 });
        if (r && r.ok && r.data && r.data.link) copyText(r.data.link.viewerUrl, 'Share link');
      } else if (e.target.id === 'nd-dr-style' && state.detailsItem) {
        closeDrawer(); openFolderStyleModal(state.detailsItem);
      } else if (e.target.id === 'nd-dr-archive' && state.detailsItem) {
        const r = await apiPost('/api/workspace/archive', { path: itemId(state.detailsItem) });
        if (r && r.ok) { closeDrawer(); toast('Archived'); await refreshMeta(); host.loadSsd(host.ssd.path); }
      } else if (e.target.id === 'nd-dr-full' && state.detailsItem && host) {
        closeDrawer(); host.openDetails(state.detailsItem);
      }

      // Folder Style Modal buttons
      if (e.target.classList.contains('nd-color-swatch')) {
        document.querySelectorAll('#nd-fm-colors .nd-color-swatch').forEach(b => b.classList.toggle('active', b === e.target));
      } else if (e.target.classList.contains('nd-glyph-btn')) {
        document.querySelectorAll('#nd-fm-icons .nd-glyph-btn').forEach(b => b.classList.toggle('active', b === e.target));
      } else if (e.target.id === 'nd-fm-save' && state.folderEditTarget) {
        const c = document.querySelector('#nd-fm-colors .nd-color-swatch.active')?.dataset.color || '';
        const g = document.querySelector('#nd-fm-icons .nd-glyph-btn.active')?.dataset.icon || '';
        await apiPost('/api/workspace/folder-style', { path: itemId(state.folderEditTarget), color: c, iconKey: g });
        $('nd-folder-modal').classList.remove('open');
        await refreshMeta(); toast('Folder look saved');
      } else if (e.target.id === 'nd-fm-reset' && state.folderEditTarget) {
        await apiPost('/api/workspace/folder-style', { path: itemId(state.folderEditTarget), color: '', iconKey: '' });
        $('nd-folder-modal').classList.remove('open');
        await refreshMeta(); toast('Folder look reset');
      }

      // Context menu commands
      const ctxBtn = e.target.closest('[data-nd-ctx]');
      if (ctxBtn && state.ctxTarget) {
        const act = ctxBtn.dataset.ndCtx, it = state.ctxTarget;
        hideContextMenu();
        if (act === 'details') openDetailsDrawer(it);
        else if (act === 'style') openFolderStyleModal(it);
        else if (act === 'star') { await apiPost('/api/workspace/star', { path: itemId(it), name: it.name, isDir: !!it.isFolder, sizeBytes: it.size || 0 }); await refreshMeta(); toast('Updated Starred'); }
        else if (act === 'share') { const r = await apiPost('/api/links/create', { path: itemId(it), hours: 24 }); if (r && r.ok && r.data && r.data.link) copyText(r.data.link.viewerUrl, 'Share link'); }
        else if (act === 'archive') { const r = await apiPost('/api/workspace/archive', { path: itemId(it) }); if (r && r.ok) { toast('Archived'); await refreshMeta(); host.loadSsd(host.ssd.path); } }
        else if (act === 'more' && host) { host.openDetails(it); }
      }

      // Workspace row actions
      const actBtn = e.target.closest('[data-nd-act]');
      if (actBtn) {
        const a = actBtn.dataset.ndAct;
        if (a === 'back-files') leaveWorkspace('ssd', true);
        else if (a === 'go-home') leaveWorkspace('home');
        else if (a === 'reload-ws') renderWorkspace(state.view);
        else if (a === 'toggle-quota-auto') {
          state.autoRefreshQuota = !state.autoRefreshQuota;
          if (state.autoRefreshQuota) {
            state.quotaTimer = setInterval(() => { if (state.view === 'quota') renderWorkspace('quota'); }, 35000);
          } else stopQuotaAuto();
          renderWorkspace('quota');
        } else if (a === 'empty-trash') {
          if (await host.confirmDialog('Empty Recycle Bin?', 'All deleted items will be permanently removed.', 'Empty Bin')) {
            await apiPost('/api/trash/empty', {}); renderWorkspace('trash'); toast('Recycle Bin emptied');
          }
        } else if (a === 'create-api-key') {
          const name = window.CloudSsdFs ? await window.CloudSsdFs.ask('New API key name', 'Automation Key', 'Create') : 'Automation Key';
          if (name) {
            const r = await apiPost('/api/keys/create', { name, scope: 'read,write' });
            if (r && r.ok && r.data && r.data.key) copyText(r.data.key.rawKey || r.data.key.prefix, 'API Key');
            renderWorkspace('api');
          }
        } else if (a === 'download-backup') {
          window.open(host.apiUrl('/api/config/backup'), '_blank');
        }
      }

      if (e.target.dataset.ndCopy) copyText(e.target.dataset.ndCopy, 'Text');
      if (e.target.dataset.ndOpenUrl) window.open(e.target.dataset.ndOpenUrl, '_blank');
      if (e.target.dataset.ndRevokeLink) { await apiPost('/api/links/revoke', { id: e.target.dataset.ndRevokeLink }); renderWorkspace('shared'); toast('Link revoked'); }
      if (e.target.dataset.ndRevokeKey) { await apiPost('/api/keys/revoke', { id: e.target.dataset.ndRevokeKey }); renderWorkspace('api'); toast('Key revoked'); }
      if (e.target.dataset.ndRestoreTrash) { await apiPost('/api/trash/restore', { id: e.target.dataset.ndRestoreTrash }); renderWorkspace('trash'); toast('Restored'); }
      if (e.target.dataset.ndUnarchive) { await apiPost('/api/workspace/unarchive', { id: e.target.dataset.ndUnarchive }); renderWorkspace('archived'); toast('Restored'); }
      if (e.target.dataset.ndUnarchiveDel) { await apiPost('/api/workspace/unarchive', { id: e.target.dataset.ndUnarchiveDel, permanent: true }); renderWorkspace('archived'); toast('Deleted permanently'); }
      if (e.target.dataset.ndUnstar != null) {
        const s = state.meta.starred[+e.target.dataset.ndUnstar];
        if (s) { await apiPost('/api/workspace/star', { path: s.path, name: s.name, isDir: !!s.isDir }); renderWorkspace('starred'); }
      }
      if (e.target.dataset.ndOpenStar != null) {
        const s = state.meta.starred[+e.target.dataset.ndOpenStar];
        if (s) { if (s.isDir) { leaveWorkspace('ssd', true); host.ssd.path = s.path; host.loadSsd(s.path); } else openDetailsDrawer({ name: s.name, path: s.path, size: s.sizeBytes, isFolder: false }); }
      }
      if (e.target.dataset.ndOpenRecent != null) {
        const r = state.meta.recent[+e.target.dataset.ndOpenRecent];
        if (r) openDetailsDrawer({ name: r.name, path: r.path, size: r.sizeBytes, isFolder: !!r.isDir, modified: r.accessedAt });
      }
      if (e.target.dataset.ndOpenSearch != null) {
        const f = state.lastSearchResults[+e.target.dataset.ndOpenSearch];
        if (f) openDetailsDrawer({ name: f.name, path: f.path, size: f.sizeBytes || f.size, isFolder: !!(f.isDirectory || f.isFolder), modified: f.modified });
      }
    });

    // Config restore file picker
    document.addEventListener('change', async (e) => {
      if (e.target && e.target.id === 'nd-restore-file' && e.target.files && e.target.files[0]) {
        const txt = await e.target.files[0].text();
        e.target.value = '';
        const r = await apiPost('/api/config/backup', JSON.parse(txt));
        toast(r && r.ok ? 'Configuration restored' : 'Restore failed');
        refreshMeta(); refreshBreakdown();
      }
    });

    // Right-click & OS File Drag-Drop on Cloud SSD container
    const box = $('ssd-items-container');
    if (box) {
      box.addEventListener('contextmenu', (e) => {
        if (!isNineDrive()) return;
        const row = e.target.closest('.explorer-item');
        if (!row || !host || !host.ssd || !host.ssd.view) return;
        e.preventDefault();
        const isDir = row.classList.contains('folder-item');
        const idx = +row.dataset.i;
        const item = isDir ? Object.assign({}, host.ssd.view.folders[idx], { isFolder: true }) : host.ssd.view.files[idx];
        if (item) showContextMenu(e.clientX, e.clientY, item);
      });
      box.addEventListener('dragover', (e) => {
        if (isNineDrive() && e.dataTransfer && Array.from(e.dataTransfer.types || []).includes('Files')) {
          e.preventDefault();
          box.classList.add('nd-file-drop');
        }
      });
      box.addEventListener('dragleave', () => box.classList.remove('nd-file-drop'));
      box.addEventListener('drop', (e) => {
        box.classList.remove('nd-file-drop');
        if (!isNineDrive() || !e.dataTransfer || !e.dataTransfer.files || !e.dataTransfer.files.length) return;
        const fid = window.CloudSsdFs && window.CloudSsdFs.idOf(host.ssd.path);
        if (fid) { e.preventDefault(); uploadFilesWithProgress(e.dataTransfer.files, fid); }
      });
    }

    // Extra actions injected into fs.js action sheets for phones & touch
    window.CloudSsd9DriveActions = {
      extraActions: (item, id) => {
        const starred = (state.meta.starred || []).some(s => String(s.path).toLowerCase() === String(id).toLowerCase());
        const out = [
          { icon: '⭐', title: starred ? 'Unstar' : 'Star', sub: 'Pin inside Starred workspace', fn: async () => { await apiPost('/api/workspace/star', { path: id, name: item.name, isDir: !!item.isFolder, sizeBytes: item.size || 0 }); await refreshMeta(); toast(starred ? 'Removed from Starred' : 'Added to Starred'); } },
          { icon: '📦', title: 'Archive', sub: 'Move to Cloud Archive', fn: async () => { const r = await apiPost('/api/workspace/archive', { path: id }); if (r && r.ok) { toast('Archived'); await refreshMeta(); host.loadSsd(host.ssd.path); } } },
          { icon: 'ℹ️', title: 'Details', sub: 'Preview & workspace properties', fn: () => openDetailsDrawer(item) }
        ];
        if (item.isFolder) {
          out.push({ icon: '🎨', title: 'Customize folder', sub: 'Pick folder color & icon', fn: () => openFolderStyleModal(item) });
        }
        return out;
      }
    };

    window.addEventListener('cloudssd:theme', updateHeaderChrome);
    window.addEventListener('cloudssd:ssd-rendered', decorateSsdItems);
    let wasOnline = false;
    window.addEventListener('cloudssd:link', (e) => {
      updateHeaderChrome();
      const nowOnline = !!(e && e.detail && e.detail.online);
      if (nowOnline && !wasOnline) {
        refreshBreakdown();
        refreshMeta();
        if (state.view && !['home', 'ssd', 'browser', 'gaming', 'more', 'search'].includes(state.view)) {
          renderWorkspace(state.view);
        }
      }
      wasOnline = nowOnline;
    });
    document.querySelectorAll('.nav-tab').forEach(b => b.addEventListener('click', () => {
      document.body.classList.remove('nd-in-workspace');
      $('nd-workspace-pane')?.classList.remove('active');
      state.view = b.dataset.tab || 'home';
      updateHeaderChrome();
    }));
  }

  function start() {
    host = window.CloudSsdApp || null;
    buildDom();
    wire();
    updateHeaderChrome();
    setTimeout(() => { refreshBreakdown(); refreshMeta(); updateHeaderChrome(); }, 1200);
    setInterval(() => { if (online()) { refreshBreakdown(); refreshMeta(); } updateHeaderChrome(); }, 30000);
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start);
  else start();
})();
