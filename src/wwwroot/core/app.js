(async function () {
  const ipc = window.ExileIpc;
  const state = {
    init: null,
    uiMode: 'simple', // 'simple' | 'advanced'
    activeModule: 'autofilter',
    afTab: 'prices',
    afData: null,
    workingStyle: null,
    locks: { 'S+': false, 'S': false, 'A': false, 'B': false, 'C': false },
    styleHistory: [],
    styleHistoryIdx: -1,
    farmFilter: {
      character: 'all', // 'all' | '<CharName>' | '__none__'
      period: 'all', // 'all' | 'today' | 'last10' | 'last25'
      tier: 'all',   // 'all' | '16' | '15' | 'le14'
      activity: 'all',
      onlyProfit: false,
      noDeaths: false,
      search: '',
      sortBy: 'date', // 'date' | 'tier' | 'time' | 'gold' | 'xp' | 'deaths' | 'profit'
      sortDir: 'desc',
      expandedId: null
    }
  };

  try {
    const svgText = await (await fetch('./icons/sprite.svg')).text();
    document.getElementById('svg-sprite-host').innerHTML = svgText;
  } catch {}

  function toast(msg) {
    const host = document.getElementById('toast-host');
    const el = document.createElement('div');
    el.className = 'toast';
    el.textContent = msg;
    host.appendChild(el);
    setTimeout(() => el.remove(), 3600);
  }

  function playSoundFile(relFile, title, vol = 220) {
    try {
      if (window._previewAudio) { window._previewAudio.pause(); }
      const a = new Audio(`https://sounds.local/${relFile}`);
      a.volume = Math.max(0.05, Math.min(1, vol / 300));
      window._previewAudio = a;
      a.play().catch(() => toast('Не удалось воспроизвести звук'));
      if (title) toast(`▶ ${title}`);
    } catch { toast('Ошибка воспроизведения'); }
  }

  // WCAG 2.1 contrast helper
  function relLum([r, g, b]) {
    const f = (c) => { c /= 255; return c <= 0.03928 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4); };
    return 0.2126 * f(r) + 0.7152 * f(g) + 0.0722 * f(b);
  }
  function contrastRatio(c1, c2) {
    const l1 = relLum(c1), l2 = relLum(c2);
    return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05);
  }
  function hslToRgb(h, s, l) {
    s /= 100; l /= 100;
    const k = (n) => (n + h / 30) % 12;
    const a = s * Math.min(l, 1 - l);
    const f = (n) => Math.round(255 * (l - a * Math.max(-1, Math.min(k(n) - 3, Math.min(9 - k(n), 1)))));
    return [f(0), f(8), f(4), 255];
  }
  function generateRandomStyle(baseStyle) {
    const next = JSON.parse(JSON.stringify(baseStyle));
    const h0 = Math.floor(Math.random() * 360);
    const beams = ['Red', 'Yellow', 'Orange', 'Cyan', 'Green', 'Pink', 'White'];
    [['S+', 45, 7.0, true], ['S', 42, 7.0, false], ['A', 38, 4.5, false], ['B', 34, 4.5, false], ['C', 28, 4.5, false]].forEach(([key, fs, minR, inv], idx) => {
      if (state.locks[key]) return;
      const h = (h0 + idx * 38) % 360;
      const bg = inv ? [248, 244, 236, 255] : hslToRgb(h, 28, 10 + (4 - idx) * 2);
      let text = inv ? hslToRgb(h, 78, 28) : hslToRgb(h, 72, 78);
      const border = hslToRgb(h, 80, 58);
      if (contrastRatio(text, bg) < minR) text = inv ? [20, 20, 24, 255] : [245, 242, 235, 255];
      next.tiers[key] = { ...next.tiers[key], fontSize: fs, text, border, bg, beam: idx <= 2 ? beams[(h0 + idx) % beams.length] : null };
    });
    return next;
  }

  function rgbToHex([r, g, b]) { return '#' + [r, g, b].map(x => x.toString(16).padStart(2, '0')).join(''); }
  function hexToRgba(hex, a = 240) {
    const m = /^#?([a-f\d]{2})([a-f\d]{2})([a-f\d]{2})$/i.exec(hex);
    return m ? [parseInt(m[1], 16), parseInt(m[2], 16), parseInt(m[3], 16), a] : [255, 255, 255, a];
  }

  function hotkeyBadge(owner) {
    const st = (state.init?.hotkeyStatuses || []).find(s => s.owner === owner);
    if (!st) return '';
    return st.registered
      ? `<span class="status-pill"><span class="dot ok"></span>Хоткей ${st.display} активен</span>`
      : `<span class="status-pill" style="border-color:var(--danger);color:#ff9494"><span class="dot danger"></span>${st.display} занят другой программой!</span>`;
  }

  function syncModeButtons() {
    document.querySelectorAll('[data-uimode]').forEach(b => b.classList.toggle('active', b.dataset.uimode === state.uiMode));
  }

  function renderDock() {
    const dock = document.getElementById('dock');
    const mods = (state.init?.modules || []).filter((m) => m.enabled);
    const mkBtn = (m) => `
      <button class="dock-btn ${state.activeModule === m.id ? 'active' : ''}" data-nav="${m.id}">
        <svg class="svg-ico"><use href="#icon-${m.iconId || 'plugin'}"/></svg>
        <span class="dock-label">${m.displayName}</span>
      </button>`;
    dock.innerHTML = mods.filter(m => m.navOrder < 900).map(mkBtn).join('') + '<div class="dock-spacer"></div>' + mods.filter(m => m.navOrder >= 900).map(mkBtn).join('');
    dock.querySelectorAll('[data-nav]').forEach((b) => {
      b.onclick = () => { state.activeModule = b.dataset.nav; renderDock(); renderActiveModule(); };
    });
  }

  async function renderActiveModule() {
    const host = document.getElementById('main-view');
    if (state.activeModule === 'threat') await renderThreat(host);
    else if (state.activeModule === 'autofilter') await renderAutoFilter(host);
    else if (state.activeModule === 'pricechecker') await renderPriceChecker(host);
    else if (state.activeModule === 'regexhelper') await renderRegexHelper(host);
    else if (state.activeModule === 'gametweaks') await renderGameTweaks(host);
    else if (state.activeModule === 'altarscanner') await renderAltarScanner(host);
    else if (state.activeModule === 'farmtracker') await renderFarmTracker(host);
    else if (state.activeModule === 'campaign') await renderCampaignTracker(host);
    else await renderSettings(host);
  }

  // ==================== MODULE 1: THREAT PRESSER ====================
  async function renderThreat(host) {
    const d = await ipc.call('threat.getConfig');
    const hk = await ipc.call('app.getHotkeys');
    if (hk?.statuses) state.init.hotkeyStatuses = hk.statuses;
    const c = d.config || {};
    const adv = state.uiMode === 'advanced';
    const hkInfo = (state.init.hotkeyStatuses || []).find(s => s.owner === 'threat');
    const hkDisp = hkInfo?.display || 'Ctrl+Q';

    host.innerHTML = `
      <div class="screen-head">
        <div>
          <div class="screen-title">Помощник (ХП · Мана · Угрозы)</div>
          <div class="row" style="margin-top:4px">${hotkeyBadge('threat')}<span class="screen-sub">${d.memoryStatus || ''}</span></div>
        </div>
        <div class="row">
          ${!d.isAdmin ? `<button class="btn btn-danger" id="btn-admin">Запустить от Админа</button>` : ''}
          <button class="btn" id="btn-hud-auto" title="Поставить HUD ровно над фласками под ваше разрешение">Авто (над фласками)</button>
          <button class="btn" id="btn-move-hud" title="Разрешить перетаскивать HUD мышкой">Двигать HUD</button>
          <button class="btn" id="btn-test-mem">Тест памяти</button>
          <button class="btn ${d.running ? 'btn-danger' : 'btn-primary'}" id="btn-toggle-threat">
            <svg class="svg-ico"><use href="#icon-${d.running ? 'stop' : 'play'}"/></svg>
            ${d.running ? `Остановить [${hkDisp}]` : `Запустить [${hkDisp}]`}
          </button>
        </div>
      </div>

      ${hkInfo && !hkInfo.registered ? `<div class="alert-banner">Хоткей <b>${hkDisp}</b> сейчас занят другой программой (например, старым ThreatPresser). Закройте её или смените клавишу в режиме «Расширенные».</div>` : ''}

      <div class="grid-3" style="margin-bottom:14px">
        <div class="card card-gold">
          <div class="card-title"><span>Здоровье (HP)</span><span class="mono" id="v-hp">${d.hpPct}%</span></div>
          <div class="bar-track"><div class="bar-fill bar-hp" id="b-hp" style="width:${d.hpPct}%"></div></div>
        </div>
        <div class="card card-gold">
          <div class="card-title"><span>Мана (MP)</span><span class="mono" id="v-mp">${d.manaPct}%</span></div>
          <div class="bar-track"><div class="bar-fill bar-mp" id="b-mp" style="width:${d.manaPct}%"></div></div>
        </div>
        <div class="card card-gold">
          <div class="card-title"><span>Враги в радиусе</span><span class="mono" id="v-th">${d.threatCount}</span></div>
          <div class="screen-sub">PoE 2: ${d.attachedPid ? 'PID ' + d.attachedPid : 'Не подключено'}</div>
        </div>
      </div>

      <div class="grid-3">
        <div class="card">
          <div class="card-title">Авто-фласка ХП</div>
          <div class="field"><label><input type="checkbox" id="t-hp-en" ${c.hpEnabled ? 'checked' : ''}/> Пить автоматически</label></div>
          <div class="field" style="margin-top:8px"><label>Если ХП ниже (%)</label><input class="input mono" id="t-hp-th" type="number" value="${c.hpThresholdPercent ?? 90}"/></div>
          <div class="field" style="margin-top:8px"><label>Клавиша(и) (напр. 1)</label><input class="input mono" id="t-hp-key" value="${c.hpKeys ?? '1'}"/></div>
          ${adv ? `
            <div class="grid-2" style="margin-top:8px">
              <div class="field"><label>Проверка (мс)</label><input class="input mono" id="t-hp-chk" type="number" value="${c.hpCheckIntervalMs ?? 250}"/></div>
              <div class="field"><label>Между кл. (мс)</label><input class="input mono" id="t-hp-gap" type="number" value="${c.hpPressIntervalMs ?? 150}"/></div>
            </div>` : ''}
        </div>
        <div class="card">
          <div class="card-title">Авто-фласка Маны</div>
          <div class="field"><label><input type="checkbox" id="t-mp-en" ${c.manaEnabled ? 'checked' : ''}/> Пить автоматически</label></div>
          <div class="field" style="margin-top:8px"><label>Если Мана ниже (%)</label><input class="input mono" id="t-mp-th" type="number" value="${c.manaThresholdPercent ?? 55}"/></div>
          <div class="field" style="margin-top:8px"><label>Клавиша(и) (напр. 2)</label><input class="input mono" id="t-mp-key" value="${c.manaKeys ?? '2'}"/></div>
          ${adv ? `
            <div class="grid-2" style="margin-top:8px">
              <div class="field"><label>Проверка (мс)</label><input class="input mono" id="t-mp-chk" type="number" value="${c.manaCheckIntervalMs ?? 300}"/></div>
              <div class="field"><label>Между кл. (мс)</label><input class="input mono" id="t-mp-gap" type="number" value="${c.manaPressIntervalMs ?? 150}"/></div>
            </div>` : ''}
        </div>
        <div class="card">
          <div class="card-title">Угрозы (враги рядом)</div>
          <div class="field"><label><input type="checkbox" id="t-th-en" ${c.threatEnabled ? 'checked' : ''}/> Нажимать при врагах</label></div>
          <div class="field" style="margin-top:8px"><label>Радиус (м, 0 = вся зона)</label><input class="input mono" id="t-th-rad" type="number" value="${c.threatRadiusMeters ?? 3}"/></div>
          <div class="field" style="margin-top:8px"><label>Клавиша(и) (напр. w)</label><input class="input mono" id="t-th-key" value="${c.pressKey ?? 'w'}"/></div>
          ${adv ? `
            <div class="grid-2" style="margin-top:8px">
              <div class="field"><label>Скан (мс)</label><input class="input mono" id="t-th-scan" type="number" value="${c.scanIntervalMs ?? 500}"/></div>
              <div class="field"><label>Нажатие (мс)</label><input class="input mono" id="t-th-int" type="number" value="${c.pressIntervalMs ?? 333}"/></div>
            </div>
            <div class="row" style="margin-top:8px">
              <label><input type="checkbox" id="t-th-hold" ${c.holdThreatKey ? 'checked' : ''}/> Удерживать</label>
              <input class="input mono" style="width:60px" id="t-th-hsec" type="number" value="${c.threatHoldDurationSeconds ?? 2}"/> <span class="screen-sub">сек</span>
            </div>` : ''}
        </div>
      </div>

      ${adv ? `
      <div class="grid-2" style="margin-top:12px">
        <div class="card">
          <div class="card-title">Хоткей и HUD (Расширенные)</div>
          <div class="row">
            <label><input type="checkbox" id="t-mod-ctrl" ${((c.toggleModifiers ?? 2) & 2) ? 'checked' : ''}/> Ctrl</label>
            <label><input type="checkbox" id="t-mod-alt" ${((c.toggleModifiers ?? 2) & 1) ? 'checked' : ''}/> Alt</label>
            <label><input type="checkbox" id="t-mod-shift" ${((c.toggleModifiers ?? 2) & 4) ? 'checked' : ''}/> Shift</label>
            <input class="input mono" style="width:65px" id="t-hk-key" value="${c.toggleHotkey ?? 'Q'}"/>
            <label style="margin-left:8px"><input type="checkbox" id="t-only-game" ${c.onlyWhenGameActive !== false ? 'checked' : ''}/> Только в PoE 2</label>
          </div>
          <div class="grid-3" style="margin-top:10px">
            <div class="field"><label>HUD X</label><input class="input mono" id="t-hud-x" type="number" value="${c.hudX ?? 18}"/></div>
            <div class="field"><label>HUD Y</label><input class="input mono" id="t-hud-y" type="number" value="${c.hudY ?? 150}"/></div>
            <div class="field"><label>Прозрачность</label><input class="input mono" id="t-hud-op" type="number" step="0.05" value="${c.hudOpacity ?? 0.92}"/></div>
          </div>
        </div>
        <div class="card">
          <div class="card-title"><span>Лог событий</span><button class="btn" id="btn-import-legacy" style="padding:3px 8px;font-size:11px">Импорт старого config</button></div>
          <div class="log-box" id="threat-log-box">${(d.logs || []).map(l => `<div>${l}</div>`).join('') || 'Ожидание событий...'}</div>
        </div>
      </div>` : ''}

      <div style="margin-top:12px" class="row">
        <button class="btn btn-primary" id="btn-save-threat"><svg class="svg-ico"><use href="#icon-save"/></svg>Сохранить настройки</button>
      </div>
    `;

    const adm = document.getElementById('btn-admin');
    if (adm) adm.onclick = () => ipc.call('app.restartAsAdmin');
    document.getElementById('btn-hud-auto').onclick = async () => {
      await ipc.call('threat.resetHudAuto');
      toast('HUD установлен автоматически над фласками (справа от ХП)!');
    };
    document.getElementById('btn-move-hud').onclick = async (e) => {
      const r = await ipc.call('threat.toggleHudMove');
      e.target.textContent = r.movable ? 'Закрепить HUD' : 'Двигать HUD';
      e.target.classList.toggle('btn-primary', !!r.movable);
      toast(r.movable ? 'HUD разблокирован — перетащите его мышкой в нужное место, затем нажмите «Закрепить HUD»!' : 'HUD закреплён и снова пропускает клики!');
    };
    document.getElementById('btn-toggle-threat').onclick = async () => { await ipc.call('threat.toggle'); renderThreat(host); };
    document.getElementById('btn-test-mem').onclick = async () => {
      const r = await ipc.call('threat.testScan');
      toast(r.vitalsOk ? `Память ОК! HP ${r.hp}, MP ${r.mp} (PID ${r.pid})` : `Статус: PID ${r.pid || 'нет'} (подробности в test_scan.txt)`);
      renderThreat(host);
    };
    const imp = document.getElementById('btn-import-legacy');
    if (imp) imp.onclick = async () => { const r = await ipc.call('threat.importLegacy'); toast(r.imported ? 'Импортировано из F:\\poe2_threat_presser!' : 'Папка не найдена'); renderThreat(host); };
    document.getElementById('btn-save-threat').onclick = async () => {
      const patch = {
        hpEnabled: document.getElementById('t-hp-en').checked,
        hpThresholdPercent: +document.getElementById('t-hp-th').value,
        hpKeys: document.getElementById('t-hp-key').value,
        manaEnabled: document.getElementById('t-mp-en').checked,
        manaThresholdPercent: +document.getElementById('t-mp-th').value,
        manaKeys: document.getElementById('t-mp-key').value,
        threatEnabled: document.getElementById('t-th-en').checked,
        threatRadiusMeters: +document.getElementById('t-th-rad').value,
        pressKey: document.getElementById('t-th-key').value
      };
      if (adv) {
        patch.hpCheckIntervalMs = +document.getElementById('t-hp-chk').value;
        patch.hpPressIntervalMs = +document.getElementById('t-hp-gap').value;
        patch.manaCheckIntervalMs = +document.getElementById('t-mp-chk').value;
        patch.manaPressIntervalMs = +document.getElementById('t-mp-gap').value;
        patch.scanIntervalMs = +document.getElementById('t-th-scan').value;
        patch.pressIntervalMs = +document.getElementById('t-th-int').value;
        patch.holdThreatKey = document.getElementById('t-th-hold').checked;
        patch.threatHoldDurationSeconds = +document.getElementById('t-th-hsec').value;
        patch.toggleHotkey = document.getElementById('t-hk-key').value.trim().toUpperCase() || 'Q';
        patch.toggleModifiers = (document.getElementById('t-mod-ctrl').checked ? 2 : 0) | (document.getElementById('t-mod-alt').checked ? 1 : 0) | (document.getElementById('t-mod-shift').checked ? 4 : 0);
        patch.onlyWhenGameActive = document.getElementById('t-only-game').checked;
        patch.hudX = +document.getElementById('t-hud-x').value;
        patch.hudY = +document.getElementById('t-hud-y').value;
        patch.hudOpacity = +document.getElementById('t-hud-op').value;
      }
      await ipc.call('threat.saveConfig', patch);
      toast('Настройки Помощника сохранены и применены!');
      renderThreat(host);
    };
  }

  // ==================== MODULE 2: AUTOFILTER & SOUNDS ====================
  async function renderAutoFilter(host) {
    if (!state.afData) state.afData = await ipc.call('autofilter.getConfig');
    const cfg = state.afData.config;
    const adv = state.uiMode === 'advanced';
    if (!state.workingStyle) {
      state.workingStyle = state.afData.styles.find((s) => s.id === cfg.activeFilterStyle) || state.afData.styles[0];
      state.styleHistory = [JSON.parse(JSON.stringify(state.workingStyle))];
      state.styleHistoryIdx = 0;
    }

    const activeProf = state.afData.profiles.find((p) => p.id === cfg.activeProfile) || state.afData.profiles[0];
    const themesList = state.afData.sounds?.themes || [];
    const selectedSet = new Set(cfg.selectedSoundThemes || []);
    const singleThemeId = cfg.singleSoundTheme || themesList[0]?.id || 'dota2';
    const soundMode = cfg.soundMode || 'random';

    const rgba = (a) => `rgba(${a[0]},${a[1]},${a[2]},${(a[3] ?? 255) / 255})`;
    const beamColorMap = {
      beam_gold: '#F59E0B', beam_red: '#EF4444', beam_cyan: '#22D3EE', beam_green: '#34D399', beam_pink: '#F472B6',
      Yellow: '#F59E0B', Red: '#EF4444', Orange: '#FB923C', Cyan: '#22D3EE', Blue: '#38BDF8', Green: '#34D399', Pink: '#F472B6', White: '#E5E7EB', Grey: '#9CA3AF'
    };
    const iconGlyph = (ic) => {
      if (!ic) return '';
      const ch = ic.shape === 'Star' ? '★' : ic.shape === 'Diamond' ? '◆' : '●';
      const col = beamColorMap[ic.color] || '#F59E0B';
      return `<span style="color:${col};font-size:0.85em;line-height:1">${ch}</span>`;
    };
    const catSamples = {
      currency:    { expensive: 'Divine Orb',            medium: 'Chaos Orb',            cheap: 'Orb of Augmentation' },
      gold:        { expensive: '2450 Gold',             medium: '720 Gold',             cheap: '140 Gold' },
      uniques:     { expensive: 'Heavy Belt (Unique)',   medium: 'Stellar Amulet (Uniq)',cheap: 'Iron Ring (Unique)' },
      rares:       { expensive: 'Chiming Staff (T5)',    medium: 'Vile Robe (T4)',       cheap: 'Rare Armour (T2)' },
      white_bases: { expensive: 'Stellar Amulet (Base)', medium: 'Breach Ring (ilvl82)', cheap: 'Normal Base' },
      tablets:     { expensive: 'Breach Precursor Tablet',medium: 'Precursor Tablet',    cheap: 'Irradiated Tablet' },
      waystones:   { expensive: 'Waystone (Tier 15)',    medium: 'Waystone (Tier 13)',   cheap: 'Waystone (Tier 8)' },
      jewels:      { expensive: 'Time-Lost Diamond',     medium: 'Sapphire Jewel',       cheap: 'Cobalt Jewel' },
      gems:        { expensive: 'Uncut Skill Gem (20)',  medium: 'Uncut Spirit Gem (19)',cheap: 'Uncut Skill Gem (15)' },
      runes:       { expensive: 'Soul Core of Azcapa',   medium: 'Greater Iron Rune',    cheap: 'Lesser Rune' },
      essences:    { expensive: 'Greater Essence',       medium: 'Essence of Haste',     cheap: 'Lesser Essence' },
      league:      { expensive: 'Audience with the King',medium: 'Breach Splinter ×15',  cheap: 'Simulacrum Splinter' },
      flasks:      { expensive: 'Ultimate Flask (Q20)',  medium: 'Ultimate Life Flask',  cheap: 'Colossal Flask' },
      quest:       { expensive: 'Djinn Barya',           medium: 'Quest Item',           cheap: 'Quest Item' }
    };

    const resolvePlateStyle = (styleTier, displayMode) => {
      const t = state.workingStyle.tiers[styleTier] || state.workingStyle.tiers['A'];
      const dm = displayMode || 'normal';
      const dmDelta = dm === 'big' ? 5 : dm === 'compact' ? -5 : 0;
      const gameFs = Math.max(18, Math.min(45, (t.fontSize || 36) + (cfg.fontScaleOffset || 0) + dmDelta));
      const uiFs = Math.max(11, Math.min(23, Math.round(gameFs * 0.49)));
      const beamCol = beamColorMap[dm] || (t.beam ? (beamColorMap[t.beam] || t.beam.toLowerCase()) : null);
      return { t, dm, gameFs, uiFs, beamCol };
    };

    const renderGroundPlate = ({ label, styleTier, displayMode, show = true, soundFile = '', badge = '', cid = '', tk = '' }) => {
      const { t, uiFs, beamCol } = resolvePlateStyle(styleTier, displayMode);
      if (!show) {
        return `
          <div style="display:inline-flex;align-items:center;gap:6px;padding:2px 10px;border:1px dashed rgba(255,255,255,0.18);border-radius:4px;opacity:0.42;font-size:11px;color:var(--muted);text-decoration:line-through">
            <span>${label}</span>
            <span style="text-decoration:none;font-size:10px;padding:0 4px;border-radius:3px;background:rgba(239,68,68,0.2);color:#fca5a5">СКРЫТО</span>
          </div>`;
      }
      const glow = beamCol ? `box-shadow: 0 0 14px ${beamCol}44;` : '';
      return `
        <div class="loot-plate" data-play-tier="${styleTier}" data-play-sound="${(soundFile || '').replace(/"/g, '&quot;')}" data-play-cid="${cid}" data-play-tk="${tk}"
             style="font-size:${uiFs}px;color:${rgba(t.text)};border-color:${rgba(t.border)};background:${rgba(t.bg)};${glow}">
          ${beamCol ? `<div class="loot-beam" style="background:linear-gradient(to top, ${beamCol}, transparent);width:6px;opacity:0.55"></div>` : ''}
          ${iconGlyph(t.icon)}
          <span>${label}</span>
          ${badge ? `<span style="font-size:10px;opacity:0.8;font-family:var(--font-mono);font-weight:500">(${badge})</span>` : ''}
        </div>`;
    };

    const matNow = cfg.categoryMatrix || {};
    if (!state.afPreviewMode) state.afPreviewMode = 'map';
    if (!state.afPreviewCat || !matNow[state.afPreviewCat]) state.afPreviewCat = 'currency';

    let previewHtml = '';
    let previewSubtitle = state.workingStyle.name;

    if (state.afTab === 'matrix') {
      if (state.afPreviewMode === 'cat' && matNow[state.afPreviewCat]) {
        const cObj = matNow[state.afPreviewCat];
        const sMap = catSamples[state.afPreviewCat] || { expensive: cObj.name + ' (Топ)', medium: cObj.name + ' (Сред.)', cheap: cObj.name + ' (Деш.)' };
        previewSubtitle = cObj.name;
        previewHtml = [['expensive', 'Дорогое'], ['medium', 'Среднее'], ['cheap', 'Дешёвое']].map(([tk, tLbl]) => {
          const r = cObj[tk] || { show: true, minValue: 0, styleTier: 'B', displayMode: 'normal', soundFile: '' };
          const unit = cObj.unit && cObj.unit !== '—' ? `от ${r.minValue ?? 0} ${cObj.unit}` : tLbl;
          return `
            <div style="display:flex;flex-direction:column;align-items:center;gap:3px;width:100%">
              <div style="font-size:10.5px;color:var(--muted)">${tLbl} · ${unit} · стиль <b>${r.styleTier}</b></div>
              ${renderGroundPlate({ label: sMap[tk], styleTier: r.styleTier, displayMode: r.displayMode, show: !!r.show, soundFile: r.soundFile, cid: state.afPreviewCat, tk })}
            </div>`;
        }).join('');
      } else {
        previewSubtitle = 'Живой микс из Матрицы';
        const mixList = [
          ['currency', 'expensive', 'Divine Orb'],
          ['uniques', 'expensive', 'Heavy Belt (Unique)'],
          ['gems', 'expensive', 'Uncut Skill Gem (20)'],
          ['currency', 'medium', 'Chaos Orb'],
          ['rares', 'expensive', 'Chiming Staff (T5)'],
          ['tablets', 'medium', 'Precursor Tablet'],
          ['waystones', 'expensive', 'Waystone (Tier 15)'],
          ['gold', 'expensive', '2450 Gold'],
          ['currency', 'cheap', 'Orb of Augmentation']
        ];
        previewHtml = mixList.map(([cid, tk, lbl]) => {
          const r = matNow[cid]?.[tk] || { show: true, styleTier: 'B', displayMode: 'normal', soundFile: '' };
          return renderGroundPlate({ label: lbl, styleTier: r.styleTier, displayMode: r.displayMode, show: !!r.show, soundFile: r.soundFile, cid, tk });
        }).join('');
      }
    } else {
      const samples = [
        ['S+', 'Mirror of Kalandra'],
        ['S', 'Divine Orb'],
        ['A', 'Perfect Jeweller\'s Orb'],
        ['A', 'Precursor Tablet'],
        ['B', 'Waystone (Tier 15)'],
        ['B', 'Exceptional Crescent Dagger'],
        ['C', '1420 Gold']
      ];
      previewHtml = samples.map(([tier, label]) => renderGroundPlate({ label, styleTier: tier, displayMode: 'normal', show: true })).join('');
    }

    let leftBody = '';
    if (state.afTab === 'prices') {
      const th = activeProf.priceThresholds || {};
      const wb = activeProf.whiteBases || {};
      const ml = activeProf.mapsAndLeague || {};
      const rr = activeProf.rares || {};
      leftBody = `
        <div class="card">
          <div class="card-title">Основные параметры фильтра</div>
          <div class="grid-2">
            <div class="field">
              <label>Быстрый этап игры (в 1 клик)</label>
              <div class="row" style="gap:4px;flex-wrap:wrap;margin-bottom:6px">
                ${[['campaign','Кампания'],['early_maps','T1–T10'],['t15_strict','T15+'],['uber_strict','Убер']].map(([pid, lbl]) =>
                  `<button class="btn ${cfg.activeProfile === pid ? 'btn-primary' : ''}" data-quick-prof="${pid}" style="padding:3px 7px;font-size:11px">${lbl}</button>`
                ).join('')}
              </div>
              <label>Профиль активности</label>
              <select class="select" id="af-profile">
                ${state.afData.profiles.map((p) => `<option value="${p.id}" ${p.id === cfg.activeProfile ? 'selected' : ''}>${p.name}</option>`).join('')}
              </select>
            </div>
            <div class="field">
              <label>Размер табличек в игре</label>
              <select class="select" id="af-font-scale">
                <option value="-3" ${cfg.fontScaleOffset === -3 ? 'selected' : ''}>Компакт (-3)</option>
                <option value="0" ${!cfg.fontScaleOffset ? 'selected' : ''}>Стандарт (0)</option>
                <option value="4" ${cfg.fontScaleOffset === 4 ? 'selected' : ''}>Крупный 4K / Ultrawide (+4)</option>
              </select>
            </div>
          </div>
          <div class="field" style="margin-top:10px;display:flex;flex-direction:column;gap:6px">
            <label><input type="checkbox" id="af-keep-unk" ${cfg.keepUnknownNewPatchItems !== false ? 'checked' : ''}/> Патч-защита: не скрывать новые неизвестные предметы до обновления базы</label>
            <label><input type="checkbox" id="af-lvl20-skills" ${cfg.highlightLvl20SkillGear !== false ? 'checked' : ''}/> <b>Умения 20 ур. → дорогой тир (S / S+):</b> Звенящий посох (Chiming Staff) ilvl 81+ (Печать силы 20 ур.), остальные посохи/жезлы/скипетры ilvl 84+ + Uncut-камни 20 ур.</label>
            <label><input type="checkbox" id="af-explicit-top" ${cfg.highlightExplicitTopMods !== false ? 'checked' : ''}/> <b>Опознанные джекпот-моды (HasExplicitMod):</b> подсвечивать 35% MS ботинки (Hellion's), T1 кастер/физ/дух роллы на опознанных вещах</label>
            <label><input type="checkbox" id="af-top-bases" ${cfg.highlightTopEndgameBases === true ? 'checked' : ''}/> <b>Показывать белые крафт-базы ilvl 82+ (тихо, без звука, тир B):</b> T1 оружие/броня/бижа/фласки (Breach Ring ilvl 82+ и TwiceCorrupted всегда активны в тире S)</label>
          </div>
        </div>

        <div class="card" style="margin-top:10px">
          <div class="card-title"><span>Белые базы под Сферу удачи (Orb of Chance)</span><span class="screen-sub">В игре: наведи на белую вещь → Ctrl+D</span></div>
          <div class="grid-2" style="margin-bottom:8px">
            <div class="field"><label>Мин. цена уника (со Сферы удачи, div)</label><input class="input mono" id="wb-min-uniq" type="number" step="0.5" value="${wb.minChanceUniqueDiv ?? 1.0}"/></div>
            <div class="field"><label>Мин. цена самой белой базы (c)</label><input class="input mono" id="wb-min-base" type="number" step="1" value="${wb.minBaseValueChaos ?? 5.0}"/></div>
          </div>
          <div style="max-height:150px;overflow-y:auto">
            <table class="tbl">
              <thead><tr><th>Белая база</th><th>Уник (Сфера удачи)</th><th style="text-align:right">База (~c)</th><th style="text-align:right">Уник</th></tr></thead>
              <tbody>
                ${(state.afData.chanceBases || []).length === 0 ? '<tr><td colspan="4" style="color:var(--muted)">Нажмите «Обновить базу» сверху для загрузки цен уников</td></tr>' :
                  (state.afData.chanceBases || []).map(b => `<tr><td><b>${b.baseRu}</b> <span class="screen-sub">(${b.baseEn})</span></td><td>${b.uniqueRu}</td><td class="mono" style="text-align:right;color:var(--muted)">${b.estBaseChaos} c</td><td class="mono" style="text-align:right;color:var(--accent);font-weight:700">${b.priceDiv >= 1 ? b.priceDiv + ' div' : b.priceChaos + ' c'}</td></tr>`).join('')}
              </tbody>
            </table>
          </div>
        </div>

        ${adv ? `
        <div class="card" style="margin-top:10px">
          <div class="card-title"><span>Тонкая настройка профиля «${activeProf.name}»</span><button class="btn" id="btn-save-prof" style="padding:4px 9px;font-size:11.5px">Сохранить профиль</button></div>
          <div class="grid-3">
            <div class="field"><label>Тир S+ (от div)</label><input class="input mono" id="p-sp" type="number" step="0.5" value="${th.tierSPlusDiv ?? 5}"/></div>
            <div class="field"><label>Тир S (от div)</label><input class="input mono" id="p-s" type="number" step="0.1" value="${th.tierSDiv ?? 1}"/></div>
            <div class="field"><label>Тир A (от c)</label><input class="input mono" id="p-a" type="number" value="${th.tierAChaos ?? 10}"/></div>
            <div class="field"><label>Тир B (от c)</label><input class="input mono" id="p-b" type="number" step="0.5" value="${th.tierBChaos ?? 2}"/></div>
            <div class="field"><label>Скрыть ниже (c)</label><input class="input mono" id="p-c" type="number" step="0.1" value="${th.tierCChaos ?? 1}"/></div>
            <div class="field"><label>Золото от</label><input class="input mono" id="p-gold" type="number" value="${activeProf.gold?.minStackSize ?? 1000}"/></div>
          </div>
          <div class="grid-3" style="margin-top:8px">
            <div class="field"><label>Мин. Waystone</label><input class="input mono" id="p-ws" type="number" value="${ml.minWaystoneTier ?? 14}"/></div>
            <div class="field"><label>Редкие (Unid Tier)</label><input class="input mono" id="p-unid" type="number" value="${rr.minUnidentifiedTier ?? 4}"/></div>
            <div class="field"><label>Шанс-базы (div)</label><input class="input mono" id="p-ch" type="number" value="${wb.minChanceUniqueDiv ?? 25}"/></div>
          </div>
          <div class="field" style="margin-top:8px">
            <label>Белый список крафт-баз (EN, через запятую · ilvl ${wb.minCraftIlvl ?? 82}+)</label>
            <input class="input mono" id="p-wl" value="${(wb.customCraftWhitelist || []).join(', ')}"/>
          </div>
        </div>` : `<div class="screen-sub" style="margin-top:8px">Переключите сверху на <b>«Расширенные»</b>, чтобы менять пороги цен, белые базы, Waystones и Unidentified Tier.</div>`}`;
    } else if (state.afTab === 'matrix') {
      const mat = cfg.categoryMatrix || {};
      const allSounds = themesList.flatMap(t => (t.sounds || []).map(s => ({ file: s.file, label: `[${t.name}] ${s.title}` })));
      const styleTiers = ['S+', 'S', 'A', 'B', 'C'];
      const tierLabels = [['cheap', 'Дешёвое'], ['medium', 'Среднее'], ['expensive', 'Дорогое']];
      const displayModes = [
        ['normal', 'Обычный'],
        ['compact', 'Компакт'],
        ['big', 'Крупный'],
        ['beam_gold', 'Луч: Золотой'],
        ['beam_red', 'Луч: Красный'],
        ['beam_cyan', 'Луч: Бирюзовый'],
        ['beam_green', 'Луч: Зелёный'],
        ['beam_pink', 'Луч: Розовый']
      ];
      const rgba2 = (a) => `rgba(${a[0]},${a[1]},${a[2]},${(a[3] ?? 255) / 255})`;
      const beamHex = { beam_gold: '#F59E0B', beam_red: '#EF4444', beam_cyan: '#22D3EE', beam_green: '#34D399', beam_pink: '#F472B6' };
      // Precompute duplicate maps across ALL visible rows in the matrix
      const lookUsers = {}, sndUsers = {};
      Object.entries(mat).forEach(([cid, cat]) => tierLabels.forEach(([tk, tLbl]) => {
        const row = cat[tk];
        if (!row || !row.show) return;
        const lbl = `${cat.name} (${tLbl})`;
        const lk = `${row.styleTier}|${row.displayMode || 'normal'}`;
        (lookUsers[lk] ||= []).push(lbl);
        if (row.soundFile && row.soundFile !== '__none__' && row.soundFile !== '__default__') (sndUsers[row.soundFile] ||= []).push(lbl);
      }));
      const makeChip = (cid, tk, row) => {
        if (!row.show) {
          return `<span class="mx-preview-chip" data-focus-cat="${cid}" style="display:inline-flex;align-items:center;justify-content:center;min-width:112px;padding:2px 7px;border-radius:3px;border:1px dashed rgba(255,255,255,0.2);background:rgba(0,0,0,0.25);color:var(--muted);font-size:10px;cursor:pointer;text-decoration:line-through" title="Клик — показать категорию в большом превью">СКРЫТО</span>`;
        }
        const { t, dm, beamCol } = resolvePlateStyle(row.styleTier, row.displayMode);
        const sz = dm === 'big' ? '12.5px' : dm === 'compact' ? '9.5px' : '11px';
        const pad = dm === 'big' ? '3px 8px' : dm === 'compact' ? '1px 5px' : '2px 7px';
        const sampleTxt = (catSamples[cid]?.[tk] || row.styleTier).replace(/ \(.*\)$/, '');
        const beamBar = beamCol ? `<span style="width:4px;align-self:stretch;border-radius:2px;background:${beamCol};box-shadow:0 0 6px ${beamCol};flex-shrink:0"></span>` : '';
        const glow = beamCol ? `box-shadow:0 0 8px ${beamCol}33;` : '';
        return `<span class="mx-preview-chip" data-focus-cat="${cid}" style="display:inline-flex;align-items:center;gap:4px;min-width:112px;max-width:145px;padding:${pad};border-radius:3px;border:1.5px solid ${rgba2(t.border)};background:${rgba2(t.bg)};color:${rgba2(t.text)};font-family:var(--font-display,Georgia,serif);font-size:${sz};font-weight:700;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;cursor:pointer;${glow}" title="Стиль ${row.styleTier} · ${dm} · Клик — показать в большом превью">${beamBar}${iconGlyph(t.icon)}<span style="overflow:hidden;text-overflow:ellipsis">${sampleTxt}</span></span>`;
      };
      leftBody = `
        <div class="card">
          <div class="card-title">
            <span>Категории лута (14 × 3 тира · автосохранение)</span>
            <div class="row">
              <button class="btn" id="btn-mx-rand-all" style="padding:4px 8px;font-size:11.5px" title="Зарандомить стиль, вид и звук без повторов">🎲 Рандом (вид+звук)</button>
              <button class="btn" id="btn-check-cov" style="padding:4px 8px;font-size:11.5px">Покрытие базы</button>
              <button class="btn btn-primary" id="btn-save-matrix" style="padding:4px 10px;font-size:11.5px">Сохранить</button>
            </div>
          </div>
          <label class="row" style="margin-bottom:8px;gap:6px;cursor:pointer;font-size:12px">
            <input type="checkbox" id="af-catchall" ${cfg.enableCatchAll !== false ? 'checked' : ''}/>
            <span><b>Catch-All страховка:</b> ярко-розовой рамкой подсвечивать неизвестные редкие/уникальные предметы</span>
          </label>
          <div id="cov-result" class="screen-sub" style="margin-bottom:8px"></div>
          <div style="max-height:calc(100vh - 285px);min-height:420px;overflow-y:auto;padding-right:4px">
            <table class="tbl" style="font-size:11.5px">
              <thead><tr><th>Категория</th><th>Тир</th><th>Показ</th><th>От</th><th>Стиль</th><th>Вид и превью</th><th>Звук (кастом)</th></tr></thead>
              <tbody>
                ${Object.entries(mat).map(([cid, cat]) => tierLabels.map(([tk, tLbl], idx) => {
                  const row = cat[tk] || { show: true, minValue: 0, styleTier: 'B', displayMode: 'normal', soundFile: '' };
                  const meLbl = `${cat.name} (${tLbl})`;
                  const lk = `${row.styleTier}|${row.displayMode || 'normal'}`;
                  const dupLook = row.show ? (lookUsers[lk] || []).filter(x => x !== meLbl) : [];
                  const dupSnd = (row.show && row.soundFile && row.soundFile !== '__none__' && row.soundFile !== '__default__') ? (sndUsers[row.soundFile] || []).filter(x => x !== meLbl) : [];
                  const dupTip = [
                    dupLook.length ? `Такой же вид у: ${dupLook.join(', ')}` : '',
                    dupSnd.length ? `Такой же звук у: ${dupSnd.join(', ')}` : ''
                  ].filter(Boolean).join('\n');
                  const warnBadge = dupTip ? `<span title="${dupTip.replace(/"/g, '&quot;')}" style="color:#F59E0B;font-weight:700;cursor:help;margin-left:2px">(!)</span>` : '';
                  const isFocusedCat = state.afPreviewMode === 'cat' && state.afPreviewCat === cid;
                  const rowStyle = `${!row.show ? 'opacity:0.46;' : ''}${isFocusedCat ? 'background:rgba(212,168,83,0.08);' : ''}`;
                  return `<tr data-mc="${cid}" data-mt="${tk}" style="${rowStyle}">
                    ${idx === 0 ? `<td rowspan="3" style="vertical-align:top;padding-top:8px;cursor:pointer;${isFocusedCat ? 'border-left:3px solid var(--accent);' : ''}" data-focus-cat="${cid}" title="Клик — показать 3 тира этой категории в большом превью справа"><b>${cat.name}</b><div class="screen-sub">${cat.unit || ''}</div></td>` : ''}
                    <td><span class="pc-tier">${tLbl}</span>${warnBadge}</td>
                    <td style="text-align:center"><input type="checkbox" class="mx-show" ${row.show ? 'checked' : ''}/></td>
                    <td><input class="input mono mx-min" type="number" style="width:52px;padding:2px 4px" value="${row.minValue ?? 0}"/></td>
                    <td><select class="select mx-style" style="padding:2px 3px;font-size:11px">${styleTiers.map(st => `<option value="${st}" ${row.styleTier === st ? 'selected' : ''}>${st}</option>`).join('')}</select></td>
                    <td>
                      <div class="row" style="gap:5px;flex-wrap:nowrap;align-items:center">
                        ${makeChip(cid, tk, row)}
                        <select class="select mx-display" style="padding:2px 3px;font-size:11px;max-width:96px">${displayModes.map(([dm, dLbl]) => `<option value="${dm}" ${(row.displayMode || 'normal') === dm ? 'selected' : ''}>${dLbl}</option>`).join('')}</select>
                      </div>
                    </td>
                    <td>
                      <div class="row" style="gap:3px;flex-wrap:nowrap">
                        <select class="select mx-snd" style="max-width:128px;padding:2px 3px;font-size:11px">
                          <option value="">По теме</option>
                          <option value="__none__" ${row.soundFile === '__none__' ? 'selected' : ''}>Без звука</option>
                          <option value="__default__" ${row.soundFile === '__default__' ? 'selected' : ''}>Стандартный (игры)</option>
                          ${allSounds.map(s => `<option value="${s.file}" ${row.soundFile === s.file ? 'selected' : ''}>${s.label}</option>`).join('')}
                        </select>
                        <button class="btn btn-icon mx-play" style="width:22px;height:22px" title="Прослушать">▶</button>
                        <button class="btn btn-icon mx-rand-row" style="width:22px;height:22px" title="Рандом вида и звука">🎲</button>
                      </div>
                    </td>
                  </tr>`;
                }).join('')).join('')}
              </tbody>
            </table>
          </div>
        </div>`;
    } else if (state.afTab === 'sounds') {
      const totalFiles = themesList.reduce((acc, t) => acc + (t.sounds?.length || 0), 0);
      let selectorHtml = '';
      if (soundMode === 'single_theme') {
        const curTh = themesList.find(t => t.id === singleThemeId) || themesList[0];
        selectorHtml = `
          <div class="screen-sub" style="margin-bottom:6px">Выберите <b>одну</b> тему — кликните по карточке, а ниже можно прослушать все её звуки:</div>
          <div class="grid-3" style="max-height:190px;overflow-y:auto;padding-right:4px;margin-bottom:10px">
            ${themesList.map((th) => `
              <div class="theme-card ${th.id === singleThemeId ? 'selected' : ''}" data-single-theme="${th.id}">
                <span>${th.name}</span><span class="mono" style="opacity:0.7">${th.sounds?.length || 0}</span>
              </div>`).join('')}
          </div>
          <div style="border-top:1px solid var(--border);padding-top:8px">
            <div class="card-title" style="margin-bottom:4px"><span>Звуки темы «${curTh?.name || ''}»</span><span class="screen-sub">Клик = прослушать</span></div>
            <div style="max-height:130px;overflow-y:auto">
              ${(curTh?.sounds || []).map(s => `
                <div class="sound-row">
                  <span><span class="pc-tier" style="margin-right:6px">${s.tier_hint || 'A'}</span>${s.title}</span>
                  <button class="btn btn-icon" style="width:24px;height:24px" data-play-file="${s.file}" data-play-title="${s.title}"><svg class="svg-ico" style="width:12px;height:12px"><use href="#icon-play"/></svg></button>
                </div>`).join('')}
            </div>
          </div>`;
      } else if (soundMode === 'manual') {
        const allSounds = themesList.flatMap(t => (t.sounds || []).map(s => ({ ...s, theme: t.name })));
        const ts = cfg.tierSounds || {};
        selectorHtml = ['S+', 'S', 'A', 'B', 'C'].map(tier => `
          <div class="row" style="justify-content:space-between;margin-bottom:6px">
            <span class="mono" style="width:55px;color:var(--accent)">Тир ${tier}</span>
            <select class="select manual-tier-sel" data-tier="${tier}" style="flex:1">
              <option value="">— Авто —</option>
              ${allSounds.map(s => `<option value="${s.file}" ${ts[tier] === s.file ? 'selected' : ''}>[${s.theme}] ${s.title}</option>`).join('')}
            </select>
            <button class="btn btn-icon" data-play-tier-manual="${tier}"><svg class="svg-ico"><use href="#icon-play"/></svg></button>
          </div>`).join('');
      } else {
        selectorHtml = `
          <div class="row" style="margin-bottom:8px">
            <button class="btn" id="btn-snd-all" style="padding:4px 8px;font-size:11.5px">Выбрать все</button>
            <button class="btn" id="btn-snd-none" style="padding:4px 8px;font-size:11.5px">Снять все</button>
            <button class="btn" id="btn-shuffle-snd" style="padding:4px 8px;font-size:11.5px"><svg class="svg-ico"><use href="#icon-dice"/></svg>Перемешать</button>
            <span class="screen-sub">Выбрано тем: ${selectedSet.size}</span>
          </div>
          <div class="grid-3" style="max-height:270px;overflow-y:auto;padding-right:4px">
            ${themesList.map((th) => `
              <label class="theme-card ${selectedSet.has(th.id) ? 'selected' : ''}">
                <span><input type="checkbox" class="snd-theme-cb" value="${th.id}" ${selectedSet.has(th.id) ? 'checked' : ''} style="margin-right:6px"/>${th.name}</span>
                <span class="mono" style="opacity:0.7">${th.sounds?.length || 0}</span>
              </label>`).join('')}
          </div>`;
      }

      leftBody = `
        <div class="card">
          <div class="card-title">
            <span>Звуки (${themesList.length} тем · ${totalFiles} .mp3)</span>
            ${adv ? `<button class="btn" id="btn-open-custom-snd" style="padding:4px 8px;font-size:11.5px"><svg class="svg-ico"><use href="#icon-folder"/></svg>sounds/custom</button>` : ''}
          </div>
          <div class="row" style="margin-bottom:10px;justify-content:space-between">
            <select class="select" id="af-snd-mode">
              <option value="single_theme" ${soundMode === 'single_theme' ? 'selected' : ''}>Одна тема (выбор 1 темы)</option>
              <option value="random" ${soundMode === 'random' ? 'selected' : ''}>Рандом из отмеченных тем</option>
              ${adv ? `<option value="manual" ${soundMode === 'manual' ? 'selected' : ''}>Вручную по тирам</option>` : ''}
            </select>
            <label class="row"><span class="screen-sub">Громкость:</span><input type="range" min="0" max="300" value="${cfg.soundVolume ?? 220}" id="af-snd-vol"/></label>
          </div>
          ${selectorHtml}
        </div>`;
    } else {
      leftBody = `
        <div class="card">
          <div class="card-title">Стиль табличек и замочки «Рандома»</div>
          <div class="field" style="margin-bottom:10px">
            <label>Готовая цветовая схема фильтра</label>
            <select class="select" id="af-style-select">
              ${state.afData.styles.map((s) => `<option value="${s.id}" ${s.id === state.workingStyle.id ? 'selected' : ''}>${s.name}</option>`).join('')}
            </select>
          </div>
          <div class="screen-sub" style="margin-bottom:6px">Заблокируйте понравившийся тир 🔒, чтобы «Рандом» его не менял:</div>
          <div class="row">
            ${['S+', 'S', 'A', 'B', 'C'].map((k) => `
              <button class="btn ${state.locks[k] ? 'btn-primary' : ''}" data-lock="${k}">
                <svg class="svg-ico"><use href="#icon-${state.locks[k] ? 'lock' : 'unlock'}"/></svg> ${k}
              </button>`).join('')}
          </div>
          ${adv ? `
            <div style="margin-top:12px;border-top:1px solid var(--border);padding-top:10px">
              <div class="card-title">Тонкая настройка цветов и шрифтов по тирам</div>
              ${['S+', 'S', 'A', 'B', 'C'].map(k => {
                const t = state.workingStyle.tiers[k];
                return `<div class="row" style="justify-content:space-between;margin-bottom:6px">
                  <span class="mono" style="width:28px;color:var(--accent)">${k}</span>
                  <label class="screen-sub">Шрифт <input class="input mono tier-fs" data-tk="${k}" type="number" min="18" max="45" style="width:54px" value="${t.fontSize}"/></label>
                  <label class="screen-sub">Текст <input type="color" class="tier-col" data-tk="${k}" data-prop="text" value="${rgbToHex(t.text)}"/></label>
                  <label class="screen-sub">Рамка <input type="color" class="tier-col" data-tk="${k}" data-prop="border" value="${rgbToHex(t.border)}"/></label>
                  <label class="screen-sub">Фон <input type="color" class="tier-col" data-tk="${k}" data-prop="bg" value="${rgbToHex(t.bg)}"/></label>
                </div>`;
              }).join('')}
            </div>` : ''}
        </div>`;
    }

    host.innerHTML = `
      <div class="screen-head">
        <div>
          <div class="screen-title">Авто-фильтр и Звуки</div>
          <div class="screen-sub">Живые цены poe.ninja + api.poe2scout.com · 32 темы (305 .mp3)</div>
        </div>
        <button class="btn btn-primary" id="btn-deploy-filter">
          <svg class="svg-ico"><use href="#icon-play"/></svg> Собрать и установить в PoE 2
        </button>
      </div>

      <div class="af-split" style="${state.afTab === 'matrix' ? 'grid-template-columns: minmax(0, 1.75fr) minmax(290px, 0.75fr);' : ''}">
        <div>
          <div class="tabs">
            <button class="tab-btn ${state.afTab === 'prices' ? 'active' : ''}" data-aftab="prices">Профиль и Цены</button>
            <button class="tab-btn ${state.afTab === 'matrix' ? 'active' : ''}" data-aftab="matrix">Матрица 14×3</button>
            <button class="tab-btn ${state.afTab === 'style' ? 'active' : ''}" data-aftab="style">Стиль и Цвета</button>
            <button class="tab-btn ${state.afTab === 'sounds' ? 'active' : ''}" data-aftab="sounds">Звуки (${themesList.length} тем)</button>
          </div>
          ${leftBody}
        </div>

        <div class="card card-gold">
          <div class="card-title">
            <span>Превью на полу карты (клик = звук)</span>
            <span class="mono" style="color:var(--accent)">${previewSubtitle}</span>
          </div>
          ${state.afTab === 'matrix' ? `
            <div class="row" style="gap:6px;margin-bottom:8px">
              <button class="btn ${state.afPreviewMode === 'map' ? 'btn-primary' : ''}" id="btn-prev-map" style="padding:3px 8px;font-size:11px;flex:1">Живая карта (микс)</button>
              <button class="btn ${state.afPreviewMode === 'cat' ? 'btn-primary' : ''}" id="btn-prev-cat" style="padding:3px 8px;font-size:11px;flex:1">Категория (3 тира)</button>
            </div>
          ` : ''}
          <div class="ground-canvas">${previewHtml}</div>
          <div class="row" style="margin-top:12px;justify-content:space-between">
            <div class="row">
              <button class="btn btn-primary" id="btn-rand-style"><svg class="svg-ico"><use href="#icon-dice"/></svg>Рандом</button>
              <button class="btn btn-icon" id="btn-undo-style" title="Откат" ${state.styleHistoryIdx <= 0 ? 'disabled' : ''}><svg class="svg-ico"><use href="#icon-undo"/></svg></button>
              <button class="btn btn-icon" id="btn-redo-style" title="Вперёд" ${state.styleHistoryIdx >= state.styleHistory.length - 1 ? 'disabled' : ''}><svg class="svg-ico"><use href="#icon-redo"/></svg></button>
            </div>
            <button class="btn" id="btn-save-custom-style"><svg class="svg-ico"><use href="#icon-save"/></svg>Сохранить стиль</button>
          </div>
        </div>
      </div>
    `;

    // Bindings
    host.querySelectorAll('[data-aftab]').forEach((b) => b.onclick = () => { state.afTab = b.dataset.aftab; renderAutoFilter(host); });
    host.querySelectorAll('[data-lock]').forEach((b) => b.onclick = () => { state.locks[b.dataset.lock] = !state.locks[b.dataset.lock]; renderAutoFilter(host); });

    // Click-to-play on ground loot preview (respects matrix custom sound + single_theme / random / manual!)
    host.querySelectorAll('[data-play-tier]').forEach((el) => {
      el.onclick = () => {
        const customSnd = el.dataset.playSound || '';
        if (customSnd === '__none__') { toast('Для этой строки выбран режим «Без звука»'); return; }
        if (customSnd === '__default__') { toast('Для этой строки используется стандартный звук PoE 2'); return; }
        if (customSnd) {
          playSoundFile(customSnd, el.textContent.trim(), cfg.soundVolume ?? 220);
          return;
        }
        const rawTier = el.dataset.playTier;
        if (soundMode === 'manual' && cfg.tierSounds?.[rawTier]) {
          playSoundFile(cfg.tierSounds[rawTier], `Тир ${rawTier}`, cfg.soundVolume ?? 220);
          return;
        }
        const activeThemes = soundMode === 'single_theme'
          ? themesList.filter(t => t.id === singleThemeId)
          : themesList.filter(t => selectedSet.size === 0 || selectedSet.has(t.id));
        const pool = activeThemes.flatMap(t => t.sounds || []);
        if (!pool.length) { toast('Выберите хотя бы одну звуковую тему'); return; }
        const tier = rawTier.replace('+', '');
        const tierPool = pool.filter(s => (s.tier_hint || '').toUpperCase() === tier);
        const src = tierPool.length ? tierPool : pool;
        const pick = src[Math.floor(Math.random() * src.length)];
        playSoundFile(pick.file, pick.title, cfg.soundVolume ?? 220);
      };
    });

    // Matrix preview mode & category focus
    const prevMapBtn = document.getElementById('btn-prev-map');
    if (prevMapBtn) prevMapBtn.onclick = () => { state.afPreviewMode = 'map'; renderAutoFilter(host); };
    const prevCatBtn = document.getElementById('btn-prev-cat');
    if (prevCatBtn) prevCatBtn.onclick = () => { state.afPreviewMode = 'cat'; renderAutoFilter(host); };
    host.querySelectorAll('[data-focus-cat]').forEach(el => {
      el.onclick = () => {
        state.afPreviewCat = el.dataset.focusCat;
        state.afPreviewMode = 'cat';
        renderAutoFilter(host);
      };
    });

    host.querySelectorAll('[data-quick-prof]').forEach(b => {
      b.onclick = () => { cfg.activeProfile = b.dataset.quickProf; ipc.call('autofilter.saveConfig', { activeProfile: cfg.activeProfile }); renderAutoFilter(host); };
    });
    const profEl = document.getElementById('af-profile');
    if (profEl) profEl.onchange = () => { cfg.activeProfile = profEl.value; ipc.call('autofilter.saveConfig', { activeProfile: cfg.activeProfile }); renderAutoFilter(host); };
    const fsEl = document.getElementById('af-font-scale');
    if (fsEl) fsEl.onchange = () => { cfg.fontScaleOffset = +fsEl.value; ipc.call('autofilter.saveConfig', { fontScaleOffset: cfg.fontScaleOffset }); renderAutoFilter(host); };
    const unkEl = document.getElementById('af-keep-unk');
    if (unkEl) unkEl.onchange = () => { cfg.keepUnknownNewPatchItems = unkEl.checked; ipc.call('autofilter.saveConfig', { keepUnknownNewPatchItems: unkEl.checked }); };
    const lvl20El = document.getElementById('af-lvl20-skills');
    if (lvl20El) lvl20El.onchange = () => { cfg.highlightLvl20SkillGear = lvl20El.checked; ipc.call('autofilter.saveConfig', { highlightLvl20SkillGear: lvl20El.checked }); };
    const expTopEl = document.getElementById('af-explicit-top');
    if (expTopEl) expTopEl.onchange = () => { cfg.highlightExplicitTopMods = expTopEl.checked; ipc.call('autofilter.saveConfig', { highlightExplicitTopMods: expTopEl.checked }); };
    const topBasesEl = document.getElementById('af-top-bases');
    if (topBasesEl) topBasesEl.onchange = () => { cfg.highlightTopEndgameBases = topBasesEl.checked; ipc.call('autofilter.saveConfig', { highlightTopEndgameBases: topBasesEl.checked }); };

    // Matrix 14×3 bindings with INSTANT AUTO-SAVE (never lose sounds on tab switch!)
    const caEl = document.getElementById('af-catchall');
    if (caEl) caEl.onchange = () => { cfg.enableCatchAll = caEl.checked; ipc.call('autofilter.saveConfig', { enableCatchAll: caEl.checked }); };
    const covBtn = document.getElementById('btn-check-cov');
    if (covBtn) covBtn.onclick = async () => {
      const r = await ipc.call('autofilter.checkCoverage');
      const box = document.getElementById('cov-result');
      box.innerHTML = `Известных баз PoE 2: <b>${r.totalKnownBases}</b> · с ценами в базе: <b>${r.pricedCount}</b> · пример без прямой цены: <span class="mono">${(r.uncoveredSample || []).slice(0, 8).join(', ')}</span>`;
    };
    const collectAndSaveMatrix = async (showToast = false) => {
      const next = JSON.parse(JSON.stringify(cfg.categoryMatrix || {}));
      host.querySelectorAll('tr[data-mc]').forEach(tr => {
        const cid = tr.dataset.mc, tk = tr.dataset.mt;
        if (!next[cid]) next[cid] = {};
        next[cid][tk] = {
          show: tr.querySelector('.mx-show').checked,
          minValue: +tr.querySelector('.mx-min').value || 0,
          styleTier: tr.querySelector('.mx-style').value,
          displayMode: tr.querySelector('.mx-display')?.value || 'normal',
          soundFile: tr.querySelector('.mx-snd').value
        };
      });
      cfg.categoryMatrix = next;
      await ipc.call('autofilter.saveCategoryMatrix', next);
      if (showToast) toast('Матрица 14×3 сохранена! Нажмите «Собрать и установить в PoE 2».');
    };
    host.querySelectorAll('tr[data-mc] input, tr[data-mc] select').forEach(el => {
      el.onchange = async () => { await collectAndSaveMatrix(false); renderAutoFilter(host); };
    });
    const saveMxBtn = document.getElementById('btn-save-matrix');
    if (saveMxBtn) saveMxBtn.onclick = () => collectAndSaveMatrix(true);

    // Tier-aware pools: ALWAYS preserve strict visual hierarchy (cheap < medium < expensive)!
    const tierStylePool = {
      cheap: ['C', 'B'],
      medium: ['B', 'A'],
      expensive: ['S', 'S+']
    };
    const tierDisplayPool = {
      cheap: ['compact', 'normal'],
      medium: ['normal', 'big', 'beam_cyan', 'beam_green'],
      expensive: ['big', 'beam_gold', 'beam_red', 'beam_pink']
    };
    const allSoundsMeta = themesList.flatMap(t => t.sounds || []);
    const pickSoundForTier = (tierKey, usedSnd) => {
      if (!allSoundsMeta.length) return '';
      const hints = tierKey === 'expensive' ? ['S', 'S+'] : tierKey === 'medium' ? ['A', 'B'] : ['C', 'B'];
      let pool = allSoundsMeta.filter(s => hints.includes((s.tier_hint || '').toUpperCase())).map(s => s.file);
      if (!pool.length) pool = allSoundsMeta.map(s => s.file);
      for (let i = 0; i < 30; i++) {
        const sf = pool[Math.floor(Math.random() * pool.length)];
        if (!usedSnd || !usedSnd.has(sf) || i === 29) {
          if (usedSnd) usedSnd.add(sf);
          return sf;
        }
      }
      return pool[0];
    };
    const randomizeRow = (tr, usedLook, usedSnd) => {
      const tk = tr.dataset.mt || 'medium';
      const stPool = tierStylePool[tk] || tierStylePool.medium;
      const dmPool = tierDisplayPool[tk] || tierDisplayPool.medium;
      let pickedLook = '';
      for (let i = 0; i < 25; i++) {
        const st = stPool[Math.floor(Math.random() * stPool.length)];
        const dm = dmPool[Math.floor(Math.random() * dmPool.length)];
        const lk = `${st}|${dm}`;
        if (!usedLook || !usedLook.has(lk) || i === 24) {
          tr.querySelector('.mx-style').value = st;
          const disp = tr.querySelector('.mx-display');
          if (disp) disp.value = dm;
          pickedLook = lk;
          break;
        }
      }
      if (usedLook && pickedLook) usedLook.add(pickedLook);
      const sf = pickSoundForTier(tk, usedSnd);
      if (sf) tr.querySelector('.mx-snd').value = sf;
    };
    host.querySelectorAll('.mx-rand-row').forEach(btn => {
      btn.onclick = async () => {
        const tr = btn.closest('tr');
        randomizeRow(tr, null, null);
        await collectAndSaveMatrix(false);
        const f = tr.querySelector('.mx-snd').value;
        if (f) playSoundFile(f, tr.dataset.mc + ' / ' + tr.dataset.mt, cfg.soundVolume ?? 220);
        renderAutoFilter(host);
      };
    });
    const randAllBtn = document.getElementById('btn-mx-rand-all');
    if (randAllBtn) randAllBtn.onclick = async () => {
      const usedLook = new Set(), usedSnd = new Set();
      host.querySelectorAll('tr[data-mc]').forEach(tr => randomizeRow(tr, usedLook, usedSnd));
      await collectAndSaveMatrix(false);
      toast('Вид и звуки матрицы перемешаны (минимум повторов)!');
      renderAutoFilter(host);
    };
    host.querySelectorAll('.mx-play').forEach(btn => {
      btn.onclick = () => {
        const tr = btn.closest('tr');
        const file = tr.querySelector('.mx-snd').value;
        if (!file) { toast('Сначала выберите кастомный звук в списке'); return; }
        playSoundFile(file, tr.dataset.mc + ' / ' + tr.dataset.mt, cfg.soundVolume ?? 220);
      };
    });

    // Save the 2 white-base thresholds immediately on change
    const wbUniqEl = document.getElementById('wb-min-uniq');
    const wbBaseEl = document.getElementById('wb-min-base');
    const saveWbQuick = async () => {
      activeProf.whiteBases.minChanceUniqueDiv = +wbUniqEl.value;
      activeProf.whiteBases.minBaseValueChaos = +wbBaseEl.value;
      const r = await ipc.call('autofilter.saveProfile', activeProf);
      state.afData.profiles = r.profiles;
      toast('Пороги белых баз сохранены');
    };
    if (wbUniqEl) wbUniqEl.onchange = saveWbQuick;
    if (wbBaseEl) wbBaseEl.onchange = saveWbQuick;

    const saveProf = document.getElementById('btn-save-prof');
    if (saveProf) saveProf.onclick = async () => {
      activeProf.priceThresholds = {
        tierSPlusDiv: +document.getElementById('p-sp').value,
        tierSDiv: +document.getElementById('p-s').value,
        tierAChaos: +document.getElementById('p-a').value,
        tierBChaos: +document.getElementById('p-b').value,
        tierCChaos: +document.getElementById('p-c').value
      };
      activeProf.gold = { minStackSize: +document.getElementById('p-gold').value };
      activeProf.mapsAndLeague.minWaystoneTier = +document.getElementById('p-ws').value;
      activeProf.rares.minUnidentifiedTier = +document.getElementById('p-unid').value;
      activeProf.whiteBases.minChanceUniqueDiv = +document.getElementById('p-ch').value;
      activeProf.whiteBases.customCraftWhitelist = document.getElementById('p-wl').value.split(',').map(x => x.trim()).filter(Boolean);
      const r = await ipc.call('autofilter.saveProfile', activeProf);
      state.afData.profiles = r.profiles;
      toast(`Профиль «${activeProf.name}» сохранён!`);
    };

    // Sound mode & theme selectors
    const sndModeEl = document.getElementById('af-snd-mode');
    if (sndModeEl) sndModeEl.onchange = () => {
      cfg.soundMode = sndModeEl.value;
      ipc.call('autofilter.saveConfig', { soundMode: cfg.soundMode });
      renderAutoFilter(host);
    };
    const sndVolEl = document.getElementById('af-snd-vol');
    if (sndVolEl) sndVolEl.onchange = () => { cfg.soundVolume = +sndVolEl.value; ipc.call('autofilter.saveConfig', { soundVolume: cfg.soundVolume }); };

    host.querySelectorAll('[data-single-theme]').forEach(el => el.onclick = () => {
      cfg.singleSoundTheme = el.dataset.singleTheme;
      ipc.call('autofilter.saveConfig', { singleSoundTheme: cfg.singleSoundTheme });
      renderAutoFilter(host);
    });
    host.querySelectorAll('[data-play-file]').forEach(b => b.onclick = () => playSoundFile(b.dataset.playFile, b.dataset.playTitle, cfg.soundVolume ?? 220));
    host.querySelectorAll('.snd-theme-cb').forEach((cb) => cb.onchange = () => {
      cfg.selectedSoundThemes = [...host.querySelectorAll('.snd-theme-cb:checked')].map((x) => x.value);
      ipc.call('autofilter.saveConfig', { selectedSoundThemes: cfg.selectedSoundThemes });
      renderAutoFilter(host);
    });
    const allBtn = document.getElementById('btn-snd-all');
    if (allBtn) allBtn.onclick = () => { cfg.selectedSoundThemes = themesList.map(t => t.id); ipc.call('autofilter.saveConfig', { selectedSoundThemes: cfg.selectedSoundThemes }); renderAutoFilter(host); };
    const noneBtn = document.getElementById('btn-snd-none');
    if (noneBtn) noneBtn.onclick = () => { cfg.selectedSoundThemes = []; ipc.call('autofilter.saveConfig', { selectedSoundThemes: [] }); renderAutoFilter(host); };
    const shuf = document.getElementById('btn-shuffle-snd');
    if (shuf) shuf.onclick = async () => { await ipc.call('autofilter.shuffleSounds'); toast('Звуки перемешаны!'); };
    const openCust = document.getElementById('btn-open-custom-snd');
    if (openCust) openCust.onclick = () => ipc.call('autofilter.openCustomSounds');

    host.querySelectorAll('.manual-tier-sel').forEach(sel => sel.onchange = () => {
      cfg.tierSounds = cfg.tierSounds || {};
      cfg.tierSounds[sel.dataset.tier] = sel.value;
      ipc.call('autofilter.saveConfig', { tierSounds: cfg.tierSounds });
    });
    host.querySelectorAll('[data-play-tier-manual]').forEach(b => b.onclick = () => {
      const f = cfg.tierSounds?.[b.dataset.playTierManual];
      if (f) playSoundFile(f, `Тир ${b.dataset.playTierManual}`, cfg.soundVolume ?? 220);
      else toast('Сначала выберите звук для этого тира');
    });

    // Style controls
    const stSel = document.getElementById('af-style-select');
    if (stSel) stSel.onchange = () => {
      const found = state.afData.styles.find((s) => s.id === stSel.value);
      if (found) { state.workingStyle = JSON.parse(JSON.stringify(found)); cfg.activeFilterStyle = found.id; ipc.call('autofilter.saveConfig', { activeFilterStyle: found.id }); renderAutoFilter(host); }
    };
    host.querySelectorAll('.tier-fs').forEach(inp => inp.onchange = () => {
      state.workingStyle.tiers[inp.dataset.tk].fontSize = Math.max(18, Math.min(45, +inp.value));
      renderAutoFilter(host);
    });
    host.querySelectorAll('.tier-col').forEach(inp => inp.onchange = () => {
      const t = state.workingStyle.tiers[inp.dataset.tk];
      t[inp.dataset.prop] = hexToRgba(inp.value, t[inp.dataset.prop]?.[3] ?? 245);
      renderAutoFilter(host);
    });

    document.getElementById('btn-rand-style').onclick = () => {
      state.workingStyle = generateRandomStyle(state.workingStyle);
      state.workingStyle.name = 'Рандом #' + (state.styleHistory.length + 1);
      state.styleHistory = state.styleHistory.slice(0, state.styleHistoryIdx + 1);
      state.styleHistory.push(JSON.parse(JSON.stringify(state.workingStyle)));
      if (state.styleHistory.length > 15) state.styleHistory.shift();
      state.styleHistoryIdx = state.styleHistory.length - 1;
      renderAutoFilter(host);
    };
    document.getElementById('btn-undo-style').onclick = () => {
      if (state.styleHistoryIdx > 0) { state.styleHistoryIdx--; state.workingStyle = JSON.parse(JSON.stringify(state.styleHistory[state.styleHistoryIdx])); renderAutoFilter(host); }
    };
    document.getElementById('btn-redo-style').onclick = () => {
      if (state.styleHistoryIdx < state.styleHistory.length - 1) { state.styleHistoryIdx++; state.workingStyle = JSON.parse(JSON.stringify(state.styleHistory[state.styleHistoryIdx])); renderAutoFilter(host); }
    };
    document.getElementById('btn-save-custom-style').onclick = async () => {
      const name = prompt('Название вашего стиля:', state.workingStyle.name) || 'Мой стиль';
      state.workingStyle.id = 'custom_' + Date.now();
      state.workingStyle.name = name;
      const r = await ipc.call('autofilter.saveStyle', state.workingStyle);
      state.afData.styles = r.styles;
      cfg.activeFilterStyle = r.id;
      await ipc.call('autofilter.saveConfig', { activeFilterStyle: r.id });
      toast(`Стиль «${name}» сохранён!`);
      renderAutoFilter(host);
    };
    document.getElementById('btn-deploy-filter').onclick = async () => {
      // Always persist the currently displayed workingStyle (including unsaved Random/color edits!) before compiling
      if (state.workingStyle) {
        const ws = JSON.parse(JSON.stringify(state.workingStyle));
        if (!ws.id || ws.isBuiltIn === false || ws.name.startsWith('Рандом #')) {
          ws.id = 'active_custom';
          const saved = await ipc.call('autofilter.saveStyle', ws);
          state.afData.styles = saved.styles;
          cfg.activeFilterStyle = saved.id;
          await ipc.call('autofilter.saveConfig', { activeFilterStyle: saved.id });
        }
      }
      const r = await ipc.call('autofilter.compileAndDeploy');
      toast(`Установлено в PoE 2! Правил: ${r.rules}, звуков: ${r.soundsCopied} (в корне PoE 2)`);
    };
  }

  // ==================== MODULE 3: PRICE CHECKER ====================
  async function renderPriceChecker(host) {
    const d = await ipc.call('pricecheck.getConfig');
    const hk = await ipc.call('app.getHotkeys');
    if (hk?.statuses) state.init.hotkeyStatuses = hk.statuses;
    const c = d.config || {};
    const adv = state.uiMode === 'advanced';
    const appCfg = state.init.config.appearance || {};
    const popupThemes = (state.init.themes || []).filter((t) => (t.targets || []).includes('popup'));
    const hkInfo = (state.init.hotkeyStatuses || []).find(s => s.owner === 'pricechecker');

    host.innerHTML = `
      <div class="screen-head">
        <div>
          <div class="screen-title">Прайс-чекер</div>
          <div class="row" style="margin-top:4px">
            ${hotkeyBadge('pricechecker')}
            <span class="status-pill mono">Trade2 лимит: ${d.rateLimitRemaining ?? 22}/${d.rateLimitMax ?? 22}</span>
          </div>
        </div>
        <div class="row">
          <button class="btn" id="btn-check-clip">Проверить из буфера</button>
          <button class="btn btn-primary" id="btn-preview-pc"><svg class="svg-ico"><use href="#icon-eye"/></svg> Предпросмотр поп-апа</button>
        </div>
      </div>

      ${hkInfo && !hkInfo.registered ? `<div class="alert-banner">Хоткей <b>${hkInfo.display}</b> занят другой программой (напр., Exiled Exchange 2). Закройте её или смените хоткей в режиме «Расширенные».</div>` : ''}

      <div class="grid-2" style="margin-bottom:14px">
        <div class="card card-gold">
          <div class="card-title">Скин всплывающего окна</div>
          <div class="field">
            <label>Меняется мгновенно без пересборки программы</label>
            <select class="select" id="pc-skin-sel">
              ${popupThemes.map((t) => `<option value="${t.id}" ${t.id === appCfg.popupSkin ? 'selected' : ''}>${t.name}</option>`).join('')}
            </select>
          </div>
          ${adv ? `<button class="btn" style="margin-top:8px" id="btn-open-themes"><svg class="svg-ico"><use href="#icon-folder"/></svg>Открыть папку скинов</button>` : ''}
        </div>
        <div class="card">
          <div class="card-title">Параметры оценки</div>
          <div class="grid-2">
            <div class="field"><label>Быстрая продажа (-%)</label><input class="input mono" id="pc-disc" type="number" value="${c.fastSaleDiscountPercent ?? 15}"/></div>
            <div class="field">
              <label>Профиль вашего билда (Build Compare)</label>
              <select class="select" id="pc-build-prof">
                <option value="universal" ${(c.buildProfile || 'universal') === 'universal' ? 'selected' : ''}>Универсальный</option>
                <option value="spell_es" ${c.buildProfile === 'spell_es' ? 'selected' : ''}>Чары / Энергощит (ES)</option>
                <option value="attack_life" ${c.buildProfile === 'attack_life' ? 'selected' : ''}>Атака / Здоровье (HP)</option>
                <option value="minion_spirit" ${c.buildProfile === 'minion_spirit' ? 'selected' : ''}>Прислужники / Дух</option>
                <option value="bow_crit" ${c.buildProfile === 'bow_crit' ? 'selected' : ''}>Лук / Крит</option>
                <option value="melee_armour" ${c.buildProfile === 'melee_armour' ? 'selected' : ''}>Ближний бой / Броня</option>
              </select>
            </div>
          </div>
          ${adv ? `<div class="field" style="margin-top:8px"><label>Множитель min ролла</label><input class="input mono" id="pc-mult" type="number" step="0.02" value="${c.statMinMultiplier ?? 0.88}"/></div>` : ''}
          ${adv ? `
            <div class="row" style="margin-top:10px">
              <span class="screen-sub">Хоткей:</span>
              <label><input type="checkbox" id="pc-m-ctrl" ${((c.modifiers ?? 2) & 2) ? 'checked' : ''}/> Ctrl</label>
              <label><input type="checkbox" id="pc-m-alt" ${((c.modifiers ?? 2) & 1) ? 'checked' : ''}/> Alt</label>
              <label><input type="checkbox" id="pc-m-shift" ${((c.modifiers ?? 2) & 4) ? 'checked' : ''}/> Shift</label>
              <input class="input mono" style="width:55px" id="pc-hk-key" value="${c.hotkey ?? 'D'}"/>
            </div>
            <div class="row" style="margin-top:8px">
              <label><input type="checkbox" id="pc-excl" ${c.excludeOwnAccount !== false ? 'checked' : ''}/> Исключать мои лоты</label>
              <label><input type="checkbox" id="pc-pause-th" ${c.pauseThreatWhileOpen !== false ? 'checked' : ''}/> Пауза Помощника при открытии</label>
            </div>
            <div class="field" style="margin-top:8px">
              <label>Опасные моды Waystones (через запятую — подсветятся красным)</label>
              <input class="input" id="pc-danger" value="${c.dangerousMapMods ?? 'не могут восстанавливать, максимальному сопротивлению, временные цепи, уязвимость к стихиям'}"/>
            </div>` : ''}
          <button class="btn" style="margin-top:10px" id="btn-save-pc"><svg class="svg-ico"><use href="#icon-save"/></svg>Сохранить</button>
        </div>
      </div>

      <div class="card">
        <div class="card-title">
          <span>Сессия проверок (50 последних) · Итого: <b class="mono" style="color:var(--accent)">${d.sessionTotalDiv ?? 0} div</b></span>
          <button class="btn btn-icon" id="btn-clear-hist" title="Очистить сессию"><svg class="svg-ico"><use href="#icon-trash"/></svg></button>
        </div>
        <table class="tbl">
          <thead><tr><th>Время</th><th>Предмет</th><th>Рынок</th><th>Быстро</th><th>Тег</th><th>Источник</th></tr></thead>
          <tbody>
            ${(d.history || []).length === 0 ? '<tr><td colspan="6" style="color:var(--muted)">Нажмите Ctrl+D на предмете в PoE 2 (Alt+W — PoE2DB Wiki), либо «Проверить из буфера»</td></tr>' :
              d.history.map((h) => `<tr><td class="mono">${h.checkedAt}</td><td>${h.item?.name || h.item?.baseType}</td><td class="mono" style="color:var(--accent)">${h.marketPriceText} ${h.marketCurrencyKey || ''}</td><td class="mono" style="color:var(--ok)">${h.fastSalePriceText} ${h.fastSaleCurrencyKey || ''}</td><td><span class="pc-tier">${h.valueTag || '—'}</span></td><td>${h.liquidityBadge}</td></tr>`).join('')}
          </tbody>
        </table>
      </div>
    `;

    document.getElementById('btn-preview-pc').onclick = () => ipc.call('pricecheck.previewSample');
    document.getElementById('btn-check-clip').onclick = async () => {
      const r = await ipc.call('pricecheck.checkClipboard');
      if (!r.ok) toast(r.message || 'Буфер пуст');
      else renderPriceChecker(host);
    };
    const ot = document.getElementById('btn-open-themes');
    if (ot) ot.onclick = () => ipc.call('app.openFolder', { kind: 'themes' });
    document.getElementById('pc-skin-sel').onchange = async (e) => {
      appCfg.popupSkin = e.target.value;
      await ipc.call('app.setAppearance', { popupSkin: appCfg.popupSkin });
      toast('Скин поп-апа переключён!');
    };
    document.getElementById('btn-save-pc').onclick = async () => {
      const patch = {
        fastSaleDiscountPercent: +document.getElementById('pc-disc').value,
        buildProfile: document.getElementById('pc-build-prof')?.value || 'universal'
      };
      if (adv) {
        patch.statMinMultiplier = +document.getElementById('pc-mult').value;
        patch.hotkey = document.getElementById('pc-hk-key').value.trim().toUpperCase() || 'D';
        patch.modifiers = (document.getElementById('pc-m-ctrl').checked ? 2 : 0) | (document.getElementById('pc-m-alt').checked ? 1 : 0) | (document.getElementById('pc-m-shift').checked ? 4 : 0);
        patch.excludeOwnAccount = document.getElementById('pc-excl').checked;
        patch.pauseThreatWhileOpen = document.getElementById('pc-pause-th').checked;
        patch.dangerousMapMods = document.getElementById('pc-danger').value;
      }
      await ipc.call('pricecheck.saveConfig', patch);
      toast('Настройки Прайс-чекера сохранены!');
      renderPriceChecker(host);
    };
    document.getElementById('btn-clear-hist').onclick = async () => { await ipc.call('pricecheck.clearHistory'); renderPriceChecker(host); };
  }

  // ==================== MODULE: REGEX HELPER (RU + EN) ====================
  async function renderRegexHelper(host) {
    const d = await ipc.call('regex.getConfig');
    const c = d.config || {};
    const catalog = d.catalog || [];
    const lang = state.rxLang || c.lang || 'ru';
    const tab = state.rxTab || 'waystones';
    const selected = new Set(Array.isArray(c.selectedIds) ? c.selectedIds : ['ws_less_rec', 'ws_max_res', 'ws_temp_chains', 'ws_rarity']);
    const minTier = c.minTier || '15+';
    const savedPresets = Array.isArray(c.savedPresets) ? c.savedPresets : [];

    const buildRegexString = () => {
      const pick = (grp) => catalog.filter(t => t.group === grp && selected.has(t.id)).map(t => lang === 'ru' ? t.ru : t.en);
      const parts = [];
      if (tab === 'waystones') {
        if (minTier === '16') parts.push(lang === 'ru' ? '"ур\\. 16"' : '"tier 16"');
        else if (minTier === '15+') parts.push(lang === 'ru' ? '"ур\\. (15|16)"' : '"tier (15|16)"');
        else if (minTier === '14+') parts.push(lang === 'ru' ? '"ур\\. (14|15|16)"' : '"tier (14|15|16)"');
        const bad = pick('ws_bad');
        const good = pick('ws_good');
        if (bad.length > 0) parts.push(`"!${bad.join('|')}"`);
        if (good.length > 0) parts.push(`"${good.join('|')}"`);
      } else if (tab === 'tablets') {
        const tb = pick('tablet');
        if (tb.length > 0) parts.push(`"${tb.join('|')}"`);
      } else {
        const vn = pick('vendor');
        if (vn.length > 0) parts.push(`"${vn.join('|')}"`);
      }
      return parts.join(' ');
    };

    const rxStr = buildRegexString();
    const rxLen = rxStr.length;
    const overLimit = rxLen > 250;

    const renderGroup = (grp, title, accentCol) => {
      const items = catalog.filter(t => t.group === grp);
      return `
        <div class="card" style="margin-bottom:10px">
          <div class="card-title" style="color:${accentCol || 'var(--accent)'}">${title}</div>
          <div class="grid-2" style="gap:6px">
            ${items.map(t => `
              <label class="row" style="gap:6px;cursor:pointer;font-size:12px" title="${t.tip} (${lang === 'ru' ? t.ru : t.en})">
                <input type="checkbox" class="rx-cb" data-rx-id="${t.id}" ${selected.has(t.id) ? 'checked' : ''}/>
                <span>${t.label}</span>
              </label>`).join('')}
          </div>
        </div>`;
    };

    host.innerHTML = `
      <div class="screen-head">
        <div>
          <div class="screen-title">Конструктор Regex (RU / EN)</div>
          <div class="screen-sub">Отметьте нужные моды галочками — программа соберёт рабочий regex под ваш язык клиента PoE 2</div>
        </div>
        <div class="row" style="gap:6px">
          <button class="btn ${lang === 'ru' ? 'btn-primary' : ''}" id="rx-lang-ru">Русский (RU)</button>
          <button class="btn ${lang === 'en' ? 'btn-primary' : ''}" id="rx-lang-en">English (EN)</button>
        </div>
      </div>

      <div class="card card-gold" style="margin-bottom:12px">
        <div class="card-title">
          <span>Готовая строка поиска (Ctrl+V в тайнике или у торговца)</span>
          <span class="mono" style="color:${overLimit ? '#F87171' : 'var(--ok)'}">${rxLen} / 250 симв.${overLimit ? ' (превышен лимит PoE 2!)' : ''}</span>
        </div>
        <div class="row" style="gap:8px">
          <input class="input mono" id="rx-output" style="flex:1;font-size:12.5px" value="${rxStr.replace(/"/g, '&quot;')}" readonly/>
          <button class="btn btn-primary" id="rx-copy">Скопировать</button>
          <button class="btn" id="rx-save-preset">Сохранить пресет</button>
          <button class="btn" id="rx-clear">Сброс</button>
        </div>
      </div>

      <div class="tabs" style="margin-bottom:10px">
        <button class="tab-btn ${tab === 'waystones' ? 'active' : ''}" data-rxtab="waystones">Камни пути (Waystones)</button>
        <button class="tab-btn ${tab === 'tablets' ? 'active' : ''}" data-rxtab="tablets">Плитки Предтеч (Tablets)</button>
        <button class="tab-btn ${tab === 'vendor' ? 'active' : ''}" data-rxtab="vendor">Вендоры и Прокачка</button>
      </div>

      ${tab === 'waystones' ? `
        <div class="card" style="margin-bottom:10px">
          <div class="row" style="gap:10px;align-items:center">
            <span style="font-size:12px;color:var(--muted)">Фильтр тира камня пути:</span>
            ${[['any','Любой'],['14+','T14–T16'],['15+','T15–T16'],['16','Только T16']].map(([val, lbl]) =>
              `<button class="btn ${minTier === val ? 'btn-primary' : ''}" data-rxtier="${val}" style="padding:3px 9px;font-size:11.5px">${lbl}</button>`
            ).join('')}
          </div>
        </div>
        ${renderGroup('ws_bad', 'Исключить опасные моды (добавляет ! в поиск)', '#F87171')}
        ${renderGroup('ws_good', 'Искать выгодные моды (подсвечивает нужные карты)', '#34D399')}
      ` : tab === 'tablets'
        ? renderGroup('tablet', 'Моды и механики Плиток Предтеч (Precursor Tablets)', 'var(--accent)')
        : renderGroup('vendor', 'Поиск экипировки у торговцев и в тайнике (Прокачка / Крафт)', '#38BDF8')}

      ${savedPresets.length > 0 ? `
        <div class="card">
          <div class="card-title">Сохранённые пресеты (переживают обновления)</div>
          <div style="display:flex;flex-direction:column;gap:6px">
            ${savedPresets.map((p, idx) => `
              <div class="row" style="justify-content:space-between;padding:4px 6px;border-radius:5px;background:rgba(255,255,255,0.03)">
                <div style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;max-width:72%">
                  <b>${p.name}</b> <span class="mono" style="font-size:11px;color:var(--muted);margin-left:6px">${p.regex}</span>
                </div>
                <div class="row" style="gap:4px">
                  <button class="btn" data-rx-copy-saved="${idx}" style="padding:2px 8px;font-size:11px">Копировать</button>
                  <button class="btn btn-icon" data-rx-del-saved="${idx}" title="Удалить">✕</button>
                </div>
              </div>`).join('')}
          </div>
        </div>` : ''}
    `;

    const persistRx = async (extra = {}) => {
      const ids = Array.from(selected);
      await ipc.call('regex.saveConfig', { lang, selectedIds: ids, minTier, savedPresets, ...extra });
    };

    document.getElementById('rx-lang-ru').onclick = async () => { state.rxLang = 'ru'; await persistRx({ lang: 'ru' }); renderRegexHelper(host); };
    document.getElementById('rx-lang-en').onclick = async () => { state.rxLang = 'en'; await persistRx({ lang: 'en' }); renderRegexHelper(host); };
    host.querySelectorAll('[data-rxtab]').forEach(b => b.onclick = () => { state.rxTab = b.dataset.rxtab; renderRegexHelper(host); });
    host.querySelectorAll('[data-rxtier]').forEach(b => b.onclick = async () => { await persistRx({ minTier: b.dataset.rxtier }); renderRegexHelper(host); });
    host.querySelectorAll('.rx-cb').forEach(cb => {
      cb.onchange = async () => {
        const id = cb.dataset.rxId;
        if (cb.checked) selected.add(id); else selected.delete(id);
        await persistRx();
        renderRegexHelper(host);
      };
    });
    document.getElementById('rx-copy').onclick = async () => {
      const r = await ipc.call('regex.copyToClipboard', { text: document.getElementById('rx-output').value });
      toast(r.message);
    };
    document.getElementById('rx-clear').onclick = async () => {
      const grpSet = tab === 'waystones' ? ['ws_bad', 'ws_good'] : tab === 'tablets' ? ['tablet'] : ['vendor'];
      catalog.filter(t => grpSet.includes(t.group)).forEach(t => selected.delete(t.id));
      await persistRx({ minTier: 'any' });
      renderRegexHelper(host);
    };
    document.getElementById('rx-save-preset').onclick = async () => {
      const cur = document.getElementById('rx-output').value;
      if (!cur) { toast('Сначала отметьте хотя бы 1 мод'); return; }
      const name = prompt('Название пресета:', tab === 'waystones' ? 'Мои T15 карты' : 'Мой пресет');
      if (!name) return;
      savedPresets.unshift({ name, regex: cur });
      await persistRx({ savedPresets });
      toast(`Пресет «${name}» сохранён!`);
      renderRegexHelper(host);
    };
    host.querySelectorAll('[data-rx-copy-saved]').forEach(b => {
      b.onclick = async () => {
        const p = savedPresets[+b.dataset.rxCopySaved];
        if (!p) return;
        const r = await ipc.call('regex.copyToClipboard', { text: p.regex });
        toast(r.message);
      };
    });
    host.querySelectorAll('[data-rx-del-saved]').forEach(b => {
      b.onclick = async () => {
        savedPresets.splice(+b.dataset.rxDelSaved, 1);
        await persistRx({ savedPresets });
        renderRegexHelper(host);
      };
    });
  }

  // ==================== MODULE: FARM TRACKER (DIV/HR + RECOMMENDATIONS) ====================
  async function renderFarmTracker(host, cachedData = null) {
    const d = cachedData || await ipc.call('farm.getState');
    const c = d.config || {};
    const cur = d.currentRun;
    const pl = d.player || {};
    const chars = d.characters || [];
    const divToC = d.divToChaos || 25;
    const allRuns = d.allRuns || d.recentRuns || [];
    const recs = d.recommendations || [];
    const f = state.farmFilter;
    const hasUnboundRuns = allRuns.some(r => !r.characterName);

    const fmtNum = (n) => Math.round(n || 0).toLocaleString('ru-RU');
    const fmtGold = (n) => {
      const v = Number(n || 0);
      if (Math.abs(v) >= 1_000_000) return (v / 1_000_000).toFixed(2) + 'M';
      if (Math.abs(v) >= 10_000) return (v / 1_000).toFixed(1) + 'K';
      return fmtNum(v);
    };
    const fmtXp = (n, signed = false) => {
      const v = Number(n || 0);
      const sign = signed && v > 0 ? '+' : '';
      if (Math.abs(v) >= 1_000_000) return sign + (v / 1_000_000).toFixed(2) + 'M';
      if (Math.abs(v) >= 1_000) return sign + (v / 1_000).toFixed(1) + 'K';
      return sign + fmtNum(v);
    };
    const fmtWhen = (iso) => {
      if (!iso) return '—';
      try {
        const dt = new Date(iso);
        const now = new Date();
        const hh = String(dt.getHours()).padStart(2, '0');
        const mm = String(dt.getMinutes()).padStart(2, '0');
        if (dt.toDateString() === now.toDateString()) return `${hh}:${mm}`;
        return `${String(dt.getDate()).padStart(2, '0')}.${String(dt.getMonth() + 1).padStart(2, '0')} ${hh}:${mm}`;
      } catch { return '—'; }
    };

    // 1. Применяем быстрые фильтры
    const todayStr = new Date().toDateString();
    let filtered = allRuns.slice();
    if (f.character && f.character !== 'all') {
      if (f.character === '__none__') filtered = filtered.filter(r => !r.characterName);
      else filtered = filtered.filter(r => (r.characterName || '').toLowerCase() === f.character.toLowerCase());
    }
    if (f.period === 'today') filtered = filtered.filter(r => r.startedAtUtc && new Date(r.startedAtUtc).toDateString() === todayStr);
    else if (f.period === 'last10') filtered = filtered.slice(0, 10);
    else if (f.period === 'last25') filtered = filtered.slice(0, 25);

    if (f.tier === '16') filtered = filtered.filter(r => (r.tier || 0) >= 16);
    else if (f.tier === '15') filtered = filtered.filter(r => (r.tier || 0) === 15);
    else if (f.tier === 'le14') filtered = filtered.filter(r => (r.tier || 0) <= 14);

    if (f.activity !== 'all') {
      if (f.activity === 'Обычная') filtered = filtered.filter(r => !(r.activities && r.activities.length));
      else filtered = filtered.filter(r => (r.activities || []).includes(f.activity));
    }
    if (f.onlyProfit) filtered = filtered.filter(r => (r.profitDiv || 0) > 0);
    if (f.noDeaths) filtered = filtered.filter(r => (r.deaths || 0) === 0);
    if (f.search && f.search.trim()) {
      const q = f.search.trim().toLowerCase();
      filtered = filtered.filter(r =>
        (r.mapName || '').toLowerCase().includes(q) ||
        (r.characterName || '').toLowerCase().includes(q) ||
        (r.activities || []).some(a => a.toLowerCase().includes(q)) ||
        (r.lootNotes || []).some(n => n.toLowerCase().includes(q)));
    }

    const isFiltered = f.character !== 'all' || f.period !== 'all' || f.tier !== 'all' || f.activity !== 'all' || f.onlyProfit || f.noDeaths || !!(f.search && f.search.trim());
    const selChar = (f.character !== 'all' && f.character !== '__none__')
      ? chars.find(x => x.name.toLowerCase() === f.character.toLowerCase())
      : (pl.ok ? { name: pl.name, level: pl.level, levelPct: pl.levelPct, xpToNext: pl.xpToNext, str: pl.str, dex: pl.dex, intel: pl.intel } : null);

    // 2. Пересчитываем KPI по отфильтрованной выборке
    const mapSec = filtered.reduce((s, r) => s + (r.activeSeconds || 0), 0);
    const hideSec = isFiltered ? 0 : (d.totalHideoutSeconds || 0);
    const allSec = Math.max(1, mapSec + hideSec);
    const totalProfit = filtered.reduce((s, r) => s + (r.profitDiv || 0), 0);
    const totalRev = filtered.reduce((s, r) => s + (r.revenueDiv || 0), 0);
    const totalCost = filtered.reduce((s, r) => s + (r.costDiv || 0), 0);
    const totalGold = filtered.reduce((s, r) => s + (r.goldFound || 0), 0);
    const totalXp = filtered.reduce((s, r) => s + (r.xpGained || 0), 0);
    const totalDeaths = filtered.reduce((s, r) => s + (r.deaths || 0), 0);
    const avgMin = filtered.length ? Math.round((mapSec / filtered.length / 60) * 10) / 10 : 0;
    const divPerHr = mapSec >= 60 ? Math.round((totalProfit / (allSec / 3600)) * 100) / 100 : 0;
    const chaosPerHr = Math.round(divPerHr * divToC);
    const goldPerHr = mapSec >= 60 ? Math.round(totalGold / (allSec / 3600)) : 0;
    const goldPerMap = filtered.length ? Math.round(totalGold / filtered.length) : 0;
    const xpPerHr = mapSec >= 60 ? Math.round(totalXp / (allSec / 3600)) : 0;
    const xpPerMap = filtered.length ? Math.round(totalXp / filtered.length) : 0;
    const survivePct = filtered.length ? Math.round((filtered.filter(r => (r.deaths || 0) === 0).length * 1000) / filtered.length) / 10 : 100;
    const hideoutPct = isFiltered ? (d.kpi?.hideoutPct ?? 0) : Math.round((hideSec * 1000) / allSec) / 10;
    const mapsToLvl = (pl.ok && pl.xpToNext > 0 && xpPerMap > 10000) ? Math.ceil(pl.xpToNext / xpPerMap) : null;

    // 3. Разбивка по активностям и тирам (по отфильтрованным забегам)
    const actMap = new Map();
    for (const r of filtered) {
      const acts = (r.activities && r.activities.length) ? r.activities : ['Обычная карта'];
      for (const a of acts) {
        const curA = actMap.get(a) || { name: a, count: 0, sec: 0, profit: 0, gold: 0, xp: 0, deaths: 0 };
        curA.count++; curA.sec += (r.activeSeconds || 0); curA.profit += (r.profitDiv || 0);
        curA.gold += (r.goldFound || 0); curA.xp += (r.xpGained || 0); curA.deaths += (r.deaths || 0);
        actMap.set(a, curA);
      }
    }
    const byAct = Array.from(actMap.values()).map(a => {
      const hr = Math.max(60, a.sec) / 3600;
      return {
        name: a.name, count: a.count,
        avgMin: Math.round((a.sec / a.count / 60) * 10) / 10,
        profitDiv: Math.round(a.profit * 100) / 100,
        divPerHour: Math.round((a.profit / hr) * 100) / 100,
        goldPerHour: Math.round(a.gold / hr),
        xpPerHour: Math.round(a.xp / hr)
      };
    }).sort((a, b) => b.divPerHour - a.divPerHour);
    const maxActDiv = Math.max(0.1, ...byAct.map(a => Math.max(0, a.divPerHour || 0)));

    const tierMap = new Map();
    for (const r of filtered) {
      const k = r.tier || 0;
      const curT = tierMap.get(k) || { tier: k, count: 0, sec: 0, profit: 0, gold: 0, xp: 0 };
      curT.count++; curT.sec += (r.activeSeconds || 0); curT.profit += (r.profitDiv || 0);
      curT.gold += (r.goldFound || 0); curT.xp += (r.xpGained || 0);
      tierMap.set(k, curT);
    }
    const byTier = Array.from(tierMap.values()).sort((a, b) => b.tier - a.tier).map(t => {
      const hr = Math.max(60, t.sec) / 3600;
      return {
        tier: `T${t.tier}`, count: t.count,
        avgMin: Math.round((t.sec / t.count / 60) * 10) / 10,
        profitDiv: Math.round(t.profit * 100) / 100,
        divPerHour: Math.round((t.profit / hr) * 100) / 100,
        goldPerHour: Math.round(t.gold / hr),
        xpPerHour: Math.round(t.xp / hr)
      };
    });

    // 4. Топ находок по выбранным забегам
    const topDrops = [];
    const rxDrop = /^(?:\[авто\]\s*)?(.+?)\s*\(\+([\d.,]+)\s*(div|c|ex)\)$/i;
    for (const r of filtered) {
      for (const note of (r.lootNotes || [])) {
        const m = rxDrop.exec(note.trim());
        if (!m) continue;
        const val = parseFloat(m[2].replace(',', '.')) || 0;
        const unit = m[3].toLowerCase();
        const chaos = unit === 'div' ? val * divToC : (unit === 'c' ? val : val * (divToC / 300));
        topDrops.push({ name: m[1].trim(), tag: `+${m[2]} ${m[3]}`, chaos, map: `T${r.tier} ${r.mapName}` });
      }
    }
    topDrops.sort((a, b) => b.chaos - a.chaos);

    // 5. Сортировка таблицы забегов
    const dir = f.sortDir === 'asc' ? 1 : -1;
    const sortedRuns = filtered.slice().sort((a, b) => {
      if (f.sortBy === 'tier') return ((a.tier || 0) - (b.tier || 0)) * dir;
      if (f.sortBy === 'time') return ((a.activeSeconds || 0) - (b.activeSeconds || 0)) * dir;
      if (f.sortBy === 'gold') return ((a.goldFound || 0) - (b.goldFound || 0)) * dir;
      if (f.sortBy === 'xp') return ((a.xpGained || 0) - (b.xpGained || 0)) * dir;
      if (f.sortBy === 'deaths') return ((a.deaths || 0) - (b.deaths || 0)) * dir;
      if (f.sortBy === 'profit') return ((a.profitDiv || 0) - (b.profitDiv || 0)) * dir;
      return (new Date(a.startedAtUtc || 0) - new Date(b.startedAtUtc || 0)) * dir;
    });
    const sortArrow = (col) => f.sortBy === col ? (f.sortDir === 'asc' ? ' ▲' : ' ▼') : '';
    const chipStyle = (active) => active
      ? 'background:rgba(212,168,83,0.22);border-color:var(--accent);color:var(--accent);font-weight:700'
      : 'opacity:0.8';

    const usedActs = Array.from(new Set(allRuns.flatMap(r => r.activities || [])));
    const quickActs = ['all', 'Ритуал', 'Бездна', 'Разлом', 'Делириум', 'Босс', 'Обычная', ...usedActs.filter(a => !['Ритуал','Бездна','Разлом','Делириум','Босс'].includes(a))];

    host.innerHTML = `
      <div class="screen-head">
        <div>
          <div class="screen-title">Трекер фарма, опыта и золота</div>
          <div class="screen-sub">100% автоматический учёт карт, профита (Div/ч), опыта (XP/ч), золота и активностей из памяти PoE 2</div>
        </div>
        <div class="row" style="gap:8px">
          <label class="status-pill" style="cursor:pointer">
            <input type="checkbox" id="ft-enabled" ${d.enabled ? 'checked' : ''} style="margin-right:6px"/>
            <span>${d.enabled ? 'Трекер ВКЛ (в фоне)' : 'Трекер ВЫКЛ'}</span>
          </label>
          <button class="btn" id="ft-refresh">↻ Обновить</button>
          <button class="btn" id="ft-reset" style="color:#FCA5A5">Сбросить</button>
        </div>
      </div>

      <div class="card" style="margin-bottom:12px;padding:9px 12px">
        <div class="row" style="gap:5px;flex-wrap:wrap;align-items:center;margin-bottom:7px;padding-bottom:7px;border-bottom:1px solid rgba(255,255,255,0.06)">
          <span class="screen-sub" style="margin-right:2px">Персонаж:</span>
          <button class="btn ft-f-char" data-val="all" style="padding:2px 9px;font-size:11.5px;${chipStyle(f.character === 'all')}">Все персонажи${chars.length > 0 ? ` (${chars.length})` : ''}</button>
          ${chars.map(ch =>
            `<button class="btn ft-f-char" data-val="${ch.name.replace(/"/g, '&quot;')}" style="padding:2px 9px;font-size:11.5px;display:inline-flex;align-items:center;gap:5px;${chipStyle(f.character.toLowerCase() === ch.name.toLowerCase())}">
              ${ch.isCurrent ? '<span class="dot ok" style="width:6px;height:6px"></span>' : ''}
              <span>${ch.name}</span>
              ${ch.level ? `<span style="opacity:0.65;font-size:10.5px">Ур.${ch.level}</span>` : ''}
            </button>`
          ).join('')}
          ${hasUnboundRuns ? `<button class="btn ft-f-char" data-val="__none__" style="padding:2px 8px;font-size:11px;${chipStyle(f.character === '__none__')}">Старые (без привязки)</button>` : ''}
        </div>
        <div class="row" style="gap:8px;flex-wrap:wrap;align-items:center;justify-content:space-between">
          <div class="row" style="gap:5px;flex-wrap:wrap;align-items:center">
            <span class="screen-sub" style="margin-right:2px">Период:</span>
            ${[['all','Все время'],['today','Сегодня'],['last10','Посл. 10'],['last25','Посл. 25']].map(([k, lbl]) =>
              `<button class="btn ft-f-period" data-val="${k}" style="padding:2px 8px;font-size:11.5px;${chipStyle(f.period === k)}">${lbl}</button>`
            ).join('')}
            <span class="screen-sub" style="margin:0 2px 0 8px">Тир:</span>
            ${[['all','Все'],['16','T16'],['15','T15'],['le14','≤T14']].map(([k, lbl]) =>
              `<button class="btn ft-f-tier" data-val="${k}" style="padding:2px 8px;font-size:11.5px;${chipStyle(f.tier === k)}">${lbl}</button>`
            ).join('')}
          </div>
          <div class="row" style="gap:8px;align-items:center;flex-wrap:wrap">
            <label style="font-size:11.5px;cursor:pointer"><input type="checkbox" id="ft-f-profit" ${f.onlyProfit ? 'checked' : ''}/> Профит &gt; 0</label>
            <label style="font-size:11.5px;cursor:pointer"><input type="checkbox" id="ft-f-nodeath" ${f.noDeaths ? 'checked' : ''}/> Без смертей</label>
            <input class="input" id="ft-f-search" placeholder="Поиск карты или дропа..." value="${(f.search || '').replace(/"/g, '&quot;')}" style="width:170px;padding:3px 8px;font-size:11.5px"/>
            ${isFiltered ? `<button class="btn" id="ft-f-clear" style="padding:2px 8px;font-size:11px;color:#FBBF24">✕ Сбросить фильтр</button>` : ''}
          </div>
        </div>
        <div class="row" style="gap:5px;flex-wrap:wrap;align-items:center;margin-top:7px;padding-top:7px;border-top:1px solid rgba(255,255,255,0.06)">
          <span class="screen-sub" style="margin-right:2px">Активность:</span>
          ${quickActs.map(a =>
            `<button class="btn ft-f-act" data-val="${a}" style="padding:2px 8px;font-size:11px;${chipStyle(f.activity === a)}">${a === 'all' ? 'Все' : a}</button>`
          ).join('')}
          <span class="screen-sub mono" style="margin-left:auto">Показано: ${filtered.length} из ${allRuns.length} карт</span>
        </div>
      </div>

      <div style="display:grid;grid-template-columns:repeat(6,1fr);gap:10px;margin-bottom:12px">
        <div class="card card-gold" style="padding:10px 12px">
          <div class="screen-sub">Темп профита</div>
          <div class="mono" style="font-size:18px;font-weight:700;color:var(--accent)">${divPerHr} div/ч</div>
          <div class="screen-sub mono">≈ ${fmtNum(chaosPerHr)} c/ч</div>
        </div>
        <div class="card" style="padding:10px 12px">
          <div class="screen-sub">Чистый профит</div>
          <div class="mono" style="font-size:18px;font-weight:700;color:${totalProfit >= 0 ? '#34D399' : '#F87171'}">${Math.round(totalProfit * 100) / 100} div</div>
          <div class="screen-sub mono">≈ ${fmtNum(totalProfit * divToC)} c</div>
        </div>
        <div class="card" style="padding:10px 12px">
          <div class="screen-sub">Опыт (XP/час)</div>
          <div class="mono" style="font-size:18px;font-weight:700;color:#60A5FA">${fmtXp(xpPerHr)}/ч</div>
          <div class="screen-sub mono">${selChar && selChar.level ? `Ур.${selChar.level} (${selChar.levelPct}%)${mapsToLvl ? ` · ~${mapsToLvl} карт` : ''}` : `Всего ${fmtXp(totalXp, true)}`}</div>
        </div>
        <div class="card" style="padding:10px 12px">
          <div class="screen-sub">Золото</div>
          <div class="mono" style="font-size:18px;font-weight:700;color:#FBBF24">${fmtGold(goldPerHr)}/ч</div>
          <div class="screen-sub mono">${fmtGold(totalGold)} всего (${fmtGold(goldPerMap)}/к)</div>
        </div>
        <div class="card" style="padding:10px 12px">
          <div class="screen-sub">Карты / Ср. время</div>
          <div class="mono" style="font-size:18px;font-weight:700">${filtered.length} · ${avgMin} м</div>
          <div class="screen-sub mono">Выживаемость: ${survivePct}%</div>
        </div>
        <div class="card" style="padding:10px 12px">
          <div class="screen-sub">Убежище / Смерти</div>
          <div class="mono" style="font-size:18px;font-weight:700;color:${hideoutPct > 25 ? '#FBBF24' : 'var(--text)'}">${hideoutPct}% · ☠${totalDeaths}</div>
          <div class="screen-sub mono">Затраты: ${Math.round(totalCost * 100) / 100} div</div>
        </div>
      </div>

      <div class="card" style="margin-bottom:12px;padding:9px 14px">
        <div class="row" style="justify-content:space-between;flex-wrap:wrap;gap:8px">
          <div class="row" style="gap:10px;flex-wrap:wrap;align-items:center">
            <label style="cursor:pointer;font-size:12.5px"><input type="checkbox" id="ft-autoloot" ${c.autoLootMemory !== false ? 'checked' : ''}/> <b>Авто-учёт лута, золота и XP из памяти PoE 2</b></label>
            <span class="status-pill"><span class="dot ${d.isAdmin ? 'ok' : 'warn'}"></span>${d.autoLootStatus || '—'}</span>
          </div>
          <div class="row" style="gap:8px;align-items:center">
            <span class="screen-sub">Дроп от (c):</span>
            <input class="input mono" id="ft-min-c" type="number" step="0.05" style="width:60px" value="${c.minChaosToTrack ?? 0.05}"/>
            <span class="screen-sub">Затраты/карта (c):</span>
            <input class="input mono" id="ft-def-cost" type="number" min="0" step="1" style="width:58px" value="${c.defaultCostChaos ?? 0}"/>
            <button class="btn" id="ft-probe" style="padding:3px 9px;font-size:11.5px">Проверить память</button>
          </div>
        </div>
      </div>

      <div class="card" style="margin-bottom:12px">
        <div class="card-title">
          <span>Персонажи и общая сводка (клик по строке — фильтр по персонажу)</span>
          <span class="screen-sub mono">${pl.ok && pl.name ? `В игре: ${pl.name} · Ур.${pl.level} (${pl.levelPct}%)` : 'Персонаж определится автоматически при подключении PoE 2'}</span>
        </div>
        ${chars.length === 0 ? '<div class="screen-sub">Пока нет данных о персонажах — запустите PoE 2 от имени Администратора, имя и уровень подтянутся автоматически.</div>' : `
          <table class="tbl">
            <thead>
              <tr>
                <th>Персонаж</th>
                <th>Уровень и XP</th>
                <th>СИЛ / ЛВК / ИНТ</th>
                <th>Карт</th>
                <th>Время</th>
                <th>Профит</th>
                <th>Div/ч</th>
                <th>Золото/ч</th>
                <th>XP/ч</th>
                <th>☠ / Выжив.</th>
              </tr>
            </thead>
            <tbody>
              ${chars.map(ch => {
                const isSel = f.character.toLowerCase() === ch.name.toLowerCase();
                return `
                  <tr class="ft-char-row" data-name="${ch.name.replace(/"/g, '&quot;')}" style="cursor:pointer;${isSel ? 'background:rgba(212,168,83,0.12)' : ''}">
                    <td>
                      <div class="row" style="gap:6px;align-items:center">
                        ${ch.isCurrent ? '<span class="dot ok" title="Сейчас в игре"></span>' : '<span class="dot" style="opacity:0.35"></span>'}
                        <b>${ch.name}</b>
                      </div>
                    </td>
                    <td style="min-width:130px">
                      <div class="mono" style="font-size:11.5px;margin-bottom:2px"><b style="color:#60A5FA">Ур.${ch.level || '?'}</b> <span style="opacity:0.75">${ch.levelPct ?? 0}%</span>${ch.xpToNext ? ` <span class="screen-sub">(-${fmtXp(ch.xpToNext)})</span>` : ''}</div>
                      <div style="height:4px;border-radius:2px;background:rgba(255,255,255,0.08);overflow:hidden">
                        <div style="height:100%;width:${Math.min(100, ch.levelPct || 0)}%;background:#60A5FA"></div>
                      </div>
                    </td>
                    <td class="mono" style="font-size:11.5px;color:var(--muted)">${ch.str || ch.dex || ch.intel ? `<span style="color:#F87171">${ch.str}</span> / <span style="color:#34D399">${ch.dex}</span> / <span style="color:#60A5FA">${ch.intel}</span>` : '—'}</td>
                    <td class="mono">${ch.runsCount}</td>
                    <td class="mono">${ch.totalTimeMin}м</td>
                    <td class="mono" style="color:${ch.totalProfitDiv >= 0 ? '#34D399' : '#F87171'};font-weight:700">${ch.totalProfitDiv} div</td>
                    <td class="mono" style="color:var(--accent);font-weight:700">${ch.divPerHour}</td>
                    <td class="mono" style="color:#FBBF24">${fmtGold(ch.goldPerHour)}</td>
                    <td class="mono" style="color:#60A5FA">${fmtXp(ch.xpPerHour)}</td>
                    <td class="mono">${ch.totalDeaths} · ${ch.surviveRatePct}%</td>
                  </tr>`;
              }).join('')}
            </tbody>
          </table>`}
      </div>

      <div class="grid-2" style="margin-bottom:12px">
        <div class="card">
          <div class="card-title">
            <span>${cur ? `Сейчас на карте: T${cur.tier} ${cur.mapName}` : (d.inHideout ? 'Статус: В убежище (ожидание новой карты)' : 'Ожидание новой карты')}</span>
            ${cur ? `<span class="mono" style="color:#34D399;font-weight:700">+${Math.round((cur.revenueDiv || 0) * divToC)} c · <span style="color:#FBBF24">${fmtGold(cur.goldFound || 0)} зол.</span> · <span style="color:#60A5FA">${fmtXp(cur.xpGained || 0, true)} XP</span></span>` : ''}
          </div>
          ${cur ? `
            <div class="row" style="gap:5px;flex-wrap:wrap;margin-bottom:8px">
              ${(cur.activities || []).length > 0
                ? cur.activities.map(a => `<span class="pc-tier" style="background:rgba(212,168,83,0.18);color:var(--accent);border-color:rgba(212,168,83,0.45)">${a}</span>`).join('')
                : '<span class="screen-sub">Обычная карта (Ритуал, Бездна и др. определяются автоматически)</span>'}
            </div>
            <div class="screen-sub" style="margin-bottom:4px">Авто-зафиксированный дроп на этой карте:</div>
            <div style="max-height:110px;overflow-y:auto;font-size:11.5px;display:flex;flex-direction:column;gap:3px">
              ${(cur.lootNotes || []).length > 0
                ? cur.lootNotes.slice().reverse().map(n => `<div class="mono" style="color:var(--text)">• ${n}</div>`).join('')
                : '<div class="screen-sub">Пока нет ценного дропа выше порога</div>'}
            </div>
          ` : `
            <div class="screen-sub" style="line-height:1.5">
              Трекер полностью автоматический: сам фиксирует вход на карту, тир, время, активности, выпавший лут (без дублей по EntityId), <b>золото</b> и <b>полученный опыт (XP)</b>.
              ${pl.ok ? `<div style="margin-top:8px;padding:7px 10px;border-radius:6px;background:rgba(96,165,250,0.08);border:1px solid rgba(96,165,250,0.25)">
                <div class="row" style="justify-content:space-between;font-size:12px;margin-bottom:4px">
                  <span><b>${pl.name || 'Персонаж'}</b> · <b style="color:#60A5FA">Уровень ${pl.level}</b></span>
                  <span class="mono">${pl.levelPct}% · до ур.${pl.level + 1}: <b>${fmtXp(pl.xpToNext)} XP</b></span>
                </div>
                <div style="height:6px;border-radius:3px;background:rgba(255,255,255,0.08);overflow:hidden">
                  <div style="height:100%;width:${Math.min(100, pl.levelPct || 0)}%;background:#60A5FA"></div>
                </div>
              </div>` : ''}
            </div>
          `}
        </div>

        <div class="card card-gold">
          <div class="card-title">Рекомендации по вашей статистике (без ИИ)</div>
          <div style="display:flex;flex-direction:column;gap:7px">
            ${recs.map(r => {
              const col = r.type === 'good' ? '#34D399' : r.type === 'warn' ? '#FBBF24' : r.type === 'danger' ? '#F87171' : '#38BDF8';
              return `
                <div style="padding:7px 10px;border-radius:6px;background:rgba(255,255,255,0.03);border-left:3px solid ${col}">
                  <div style="font-weight:700;color:${col};font-size:12px">${r.title}</div>
                  <div style="font-size:11.5px;color:var(--text);margin-top:2px">${r.text}</div>
                </div>`;
            }).join('')}
          </div>
        </div>
      </div>

      <div style="display:grid;grid-template-columns:1.1fr 1fr 0.9fr;gap:12px;margin-bottom:12px">
        <div class="card">
          <div class="card-title">По активностям (Div/ч · XP/ч · Золото/ч)</div>
          ${byAct.length === 0 ? '<div class="screen-sub">Нет данных по текущему фильтру.</div>' : byAct.map(a => {
            const pct = Math.max(4, Math.min(100, Math.round((Math.max(0, a.divPerHour) / maxActDiv) * 100)));
            return `
              <div style="margin-bottom:8px">
                <div class="row" style="justify-content:space-between;font-size:11.5px;margin-bottom:2px">
                  <span><b>${a.name}</b> <span class="screen-sub">(${a.count}к · ${a.avgMin}м)</span></span>
                  <span class="mono"><b style="color:var(--accent)">${a.divPerHour} d/ч</b> · <span style="color:#60A5FA">${fmtXp(a.xpPerHour)}/ч</span> · <span style="color:#FBBF24">${fmtGold(a.goldPerHour)}/ч</span></span>
                </div>
                <div style="height:5px;border-radius:3px;background:rgba(255,255,255,0.07);overflow:hidden">
                  <div style="height:100%;width:${pct}%;background:var(--accent)"></div>
                </div>
              </div>`;
          }).join('')}
        </div>

        <div class="card">
          <div class="card-title">Статистика по тирам карт</div>
          ${byTier.length === 0 ? '<div class="screen-sub">Нет данных по текущему фильтру.</div>' : `
            <table class="tbl">
              <thead><tr><th>Тир</th><th>Карт</th><th>Ср.</th><th>Div/ч</th><th>XP/ч</th><th>Зол/ч</th></tr></thead>
              <tbody>
                ${byTier.map(t => `<tr>
                  <td><b>${t.tier}</b></td>
                  <td class="mono">${t.count}</td>
                  <td class="mono">${t.avgMin}м</td>
                  <td class="mono" style="color:var(--accent);font-weight:700">${t.divPerHour}</td>
                  <td class="mono" style="color:#60A5FA">${fmtXp(t.xpPerHour)}</td>
                  <td class="mono" style="color:#FBBF24">${fmtGold(t.goldPerHour)}</td>
                </tr>`).join('')}
              </tbody>
            </table>`}
        </div>

        <div class="card">
          <div class="card-title">Топ находок (авто-дроп)</div>
          ${topDrops.length === 0 ? '<div class="screen-sub">Ценные находки появятся здесь автоматически после забегов.</div>' : `
            <div style="display:flex;flex-direction:column;gap:5px;max-height:175px;overflow-y:auto">
              ${topDrops.slice(0, 8).map((dr, idx) => `
                <div class="row" style="justify-content:space-between;font-size:11.5px;padding:4px 7px;border-radius:5px;background:rgba(255,255,255,0.03)">
                  <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;max-width:66%" title="${dr.name} (${dr.map})"><span class="screen-sub">${idx + 1}.</span> <b>${dr.name}</b></span>
                  <span class="mono" style="color:#34D399;font-weight:700">${dr.tag}</span>
                </div>`).join('')}
            </div>`}
        </div>
      </div>

      <div class="card">
        <div class="card-title">
          <span>Таблица забегов (нажмите на заголовок для сортировки · клик по строке — список дропа)</span>
          <span class="screen-sub mono">Хранится в data/farm_stats.json</span>
        </div>
        <table class="tbl">
          <thead>
            <tr>
              <th class="ft-sort" data-col="date" style="cursor:pointer">Дата${sortArrow('date')}</th>
              <th>Персонаж</th>
              <th>Карта</th>
              <th class="ft-sort" data-col="tier" style="cursor:pointer">Тир${sortArrow('tier')}</th>
              <th class="ft-sort" data-col="time" style="cursor:pointer">Время${sortArrow('time')}</th>
              <th>Активности</th>
              <th class="ft-sort" data-col="gold" style="cursor:pointer">Золото${sortArrow('gold')}</th>
              <th class="ft-sort" data-col="xp" style="cursor:pointer">Опыт (XP)${sortArrow('xp')}</th>
              <th class="ft-sort" data-col="deaths" style="cursor:pointer">☠${sortArrow('deaths')}</th>
              <th class="ft-sort" data-col="profit" style="cursor:pointer">Профит${sortArrow('profit')}</th>
              <th>Дроп</th>
            </tr>
          </thead>
          <tbody>
            ${sortedRuns.length === 0 ? '<tr><td colspan="11" style="color:var(--muted)">Нет забегов по выбранному фильтру — пробегите карту в PoE 2 или сбросьте фильтры</td></tr>' :
              sortedRuns.slice(0, 50).map(r => {
                const isExp = f.expandedId === r.id;
                const notes = r.lootNotes || [];
                const xpColor = (r.xpGained || 0) > 0 ? '#60A5FA' : ((r.xpGained || 0) < 0 ? '#F87171' : 'var(--muted)');
                return `
                  <tr class="ft-run-row" data-id="${r.id}" style="cursor:pointer">
                    <td class="mono" style="font-size:11px;color:var(--muted)">${fmtWhen(r.startedAtUtc)}</td>
                    <td style="font-size:11.5px;color:var(--muted)">${r.characterName || '—'}</td>
                    <td><b>${r.mapName}</b></td>
                    <td class="mono">T${r.tier}</td>
                    <td class="mono">${Math.round((r.activeSeconds || 0) / 60 * 10) / 10}м</td>
                    <td style="font-size:11.5px">${(r.activities || []).join(', ') || '—'}</td>
                    <td class="mono" style="color:#FBBF24">${r.goldFound ? fmtGold(r.goldFound) : '—'}</td>
                    <td class="mono" style="color:${xpColor}">${r.xpGained ? fmtXp(r.xpGained, true) : '—'}</td>
                    <td class="mono" style="color:${(r.deaths || 0) > 0 ? '#F87171' : 'var(--muted)'}">${r.deaths || 0}</td>
                    <td class="mono" style="color:${(r.profitDiv || 0) >= 0 ? '#34D399' : '#F87171'};font-weight:700">${r.profitDiv ?? 0} div</td>
                    <td class="mono" style="font-size:11px;color:var(--muted)">${notes.length > 0 ? `${notes.length} поз. ${isExp ? '▲' : '▼'}` : '—'}</td>
                  </tr>
                  ${isExp ? `<tr><td colspan="11" style="background:rgba(255,255,255,0.025);padding:8px 12px">
                    <div class="screen-sub" style="margin-bottom:4px">Персонаж: <b>${r.characterName || 'Без привязки'}</b> · Выручка: <b>${r.revenueDiv ?? 0} div</b> · Затраты: <b>${r.costDiv ?? 0} div</b> · Золото: <b>${fmtNum(r.goldFound || 0)}</b> · Опыт: <b>${fmtNum(r.xpGained || 0)} XP</b></div>
                    <div class="mono" style="font-size:11.5px;display:flex;flex-wrap:wrap;gap:6px">
                      ${notes.length > 0 ? notes.map(n => `<span style="padding:2px 6px;border-radius:4px;background:rgba(255,255,255,0.05)">${n}</span>`).join('') : '<span class="screen-sub">Ценный дроп не зафиксирован</span>'}
                    </div>
                  </td></tr>` : ''}`;
              }).join('')}
          </tbody>
        </table>
      </div>
    `;

    // Привязка фильтров и сортировки (перерисовка мгновенно без лишнего IPC)
    host.querySelectorAll('.ft-f-char').forEach(b => b.onclick = () => { f.character = b.dataset.val; renderFarmTracker(host, d); });
    host.querySelectorAll('.ft-char-row').forEach(tr => tr.onclick = () => {
      const nm = tr.dataset.name;
      f.character = f.character.toLowerCase() === nm.toLowerCase() ? 'all' : nm;
      renderFarmTracker(host, d);
    });
    host.querySelectorAll('.ft-f-period').forEach(b => b.onclick = () => { f.period = b.dataset.val; renderFarmTracker(host, d); });
    host.querySelectorAll('.ft-f-tier').forEach(b => b.onclick = () => { f.tier = b.dataset.val; renderFarmTracker(host, d); });
    host.querySelectorAll('.ft-f-act').forEach(b => b.onclick = () => { f.activity = b.dataset.val; renderFarmTracker(host, d); });
    document.getElementById('ft-f-profit').onchange = (e) => { f.onlyProfit = e.target.checked; renderFarmTracker(host, d); };
    document.getElementById('ft-f-nodeath').onchange = (e) => { f.noDeaths = e.target.checked; renderFarmTracker(host, d); };
    const searchEl = document.getElementById('ft-f-search');
    searchEl.oninput = (e) => {
      f.search = e.target.value;
      const pos = e.target.selectionStart;
      renderFarmTracker(host, d);
      const el2 = document.getElementById('ft-f-search');
      if (el2) { el2.focus(); try { el2.setSelectionRange(pos, pos); } catch {} }
    };
    const clearBtn = document.getElementById('ft-f-clear');
    if (clearBtn) clearBtn.onclick = () => {
      f.character = 'all'; f.period = 'all'; f.tier = 'all'; f.activity = 'all'; f.onlyProfit = false; f.noDeaths = false; f.search = '';
      renderFarmTracker(host, d);
    };
    host.querySelectorAll('.ft-sort').forEach(th => th.onclick = () => {
      const col = th.dataset.col;
      if (f.sortBy === col) f.sortDir = f.sortDir === 'desc' ? 'asc' : 'desc';
      else { f.sortBy = col; f.sortDir = 'desc'; }
      renderFarmTracker(host, d);
    });
    host.querySelectorAll('.ft-run-row').forEach(tr => tr.onclick = () => {
      f.expandedId = f.expandedId === tr.dataset.id ? null : tr.dataset.id;
      renderFarmTracker(host, d);
    });

    document.getElementById('ft-enabled').onchange = async (e) => {
      await ipc.call('farm.saveConfig', { enabled: e.target.checked });
      renderFarmTracker(host);
    };
    document.getElementById('ft-autoloot').onchange = async (e) => {
      await ipc.call('farm.saveConfig', { autoLootMemory: e.target.checked });
      renderFarmTracker(host);
    };
    document.getElementById('ft-min-c').onchange = (e) => ipc.call('farm.saveConfig', { minChaosToTrack: +e.target.value || 0.05 });
    document.getElementById('ft-probe').onclick = async () => {
      const r = await ipc.call('farm.probeWorldLoot');
      toast(r.message);
    };
    document.getElementById('ft-def-cost').onchange = (e) => ipc.call('farm.saveConfig', { defaultCostChaos: Math.max(0, +e.target.value || 0) });
    document.getElementById('ft-refresh').onclick = () => renderFarmTracker(host);
    document.getElementById('ft-reset').onclick = async () => {
      if (!confirm('Сбросить всю накопленную статистику фарма?')) return;
      const r = await ipc.call('farm.resetStats');
      toast(r.message);
      renderFarmTracker(host);
    };
  }

  // ==================== MODULE: CAMPAIGN TRACKER (ACTS 1-6 + OVERLAY) ====================
  async function renderCampaignTracker(host) {
    const d = await ipc.call('campaign.getState');
    const c = d.config || {};
    const curAct = d.currentAct || 1;
    const hideDone = c.hideCompleted !== false;
    const onlyBonuses = !!c.onlyPermanentBonuses;
    const steps = (d.steps || []).filter(s => s.act === curAct)
      .filter(s => !hideDone || !s.done)
      .filter(s => !onlyBonuses || !!s.bonus);

    const actTabs = [[1,'Акт 1'],[2,'Акт 2'],[3,'Акт 3'],[4,'Жест. А1'],[5,'Жест. А2'],[6,'Жест. А3']];

    host.innerHTML = `
      <div class="screen-head">
        <div>
          <div class="screen-title">Трекер кампании и прокачки</div>
          <div class="screen-sub">Авто-определение локации и выполненных квестов через Client.txt · Постоянные бонусы · Подсказки куда бежать</div>
        </div>
        <div class="row" style="gap:8px">
          <label class="status-pill" style="cursor:pointer">
            <input type="checkbox" id="cp-enabled" ${d.enabled ? 'checked' : ''} style="margin-right:6px"/>
            <span>${d.enabled ? 'Трекер ВКЛ' : 'Трекер ВЫКЛ'}</span>
          </label>
          <button class="btn" id="cp-preview">${d.preview ? 'Скрыть превью' : 'Превью оверлея'}</button>
          <button class="btn btn-primary" id="cp-vendor-rx">Vendor Regex</button>
          <button class="btn" id="cp-reset" style="color:#FCA5A5">Новый персонаж</button>
        </div>
      </div>

      <div class="card" style="margin-bottom:12px">
        <div class="card-title">
          <span>Персонажи и общая сводка (клик по строке — фильтр по персонажу)</span>
          <span class="screen-sub mono">${pl.ok && pl.name ? `В игре: ${pl.name} · Ур.${pl.level} (${pl.levelPct}%)` : 'Персонаж определится автоматически при подключении PoE 2'}</span>
        </div>
        ${chars.length === 0 ? '<div class="screen-sub">Пока нет данных о персонажах — запустите PoE 2 от имени Администратора, имя и уровень подтянутся автоматически.</div>' : `
          <table class="tbl">
            <thead>
              <tr>
                <th>Персонаж</th>
                <th>Уровень и XP</th>
                <th>СИЛ / ЛВК / ИНТ</th>
                <th>Карт</th>
                <th>Время</th>
                <th>Профит</th>
                <th>Div/ч</th>
                <th>Золото/ч</th>
                <th>XP/ч</th>
                <th>☠ / Выжив.</th>
              </tr>
            </thead>
            <tbody>
              ${chars.map(ch => {
                const isSel = f.character.toLowerCase() === ch.name.toLowerCase();
                return `
                  <tr class="ft-char-row" data-name="${ch.name.replace(/"/g, '&quot;')}" style="cursor:pointer;${isSel ? 'background:rgba(212,168,83,0.12)' : ''}">
                    <td>
                      <div class="row" style="gap:6px;align-items:center">
                        ${ch.isCurrent ? '<span class="dot ok" title="Сейчас в игре"></span>' : '<span class="dot" style="opacity:0.35"></span>'}
                        <b>${ch.name}</b>
                      </div>
                    </td>
                    <td style="min-width:130px">
                      <div class="mono" style="font-size:11.5px;margin-bottom:2px"><b style="color:#60A5FA">Ур.${ch.level || '?'}</b> <span style="opacity:0.75">${ch.levelPct ?? 0}%</span>${ch.xpToNext ? ` <span class="screen-sub">(-${fmtXp(ch.xpToNext)})</span>` : ''}</div>
                      <div style="height:4px;border-radius:2px;background:rgba(255,255,255,0.08);overflow:hidden">
                        <div style="height:100%;width:${Math.min(100, ch.levelPct || 0)}%;background:#60A5FA"></div>
                      </div>
                    </td>
                    <td class="mono" style="font-size:11.5px;color:var(--muted)">${ch.str || ch.dex || ch.intel ? `<span style="color:#F87171">${ch.str}</span> / <span style="color:#34D399">${ch.dex}</span> / <span style="color:#60A5FA">${ch.intel}</span>` : '—'}</td>
                    <td class="mono">${ch.runsCount}</td>
                    <td class="mono">${ch.totalTimeMin}м</td>
                    <td class="mono" style="color:${ch.totalProfitDiv >= 0 ? '#34D399' : '#F87171'};font-weight:700">${ch.totalProfitDiv} div</td>
                    <td class="mono" style="color:var(--accent);font-weight:700">${ch.divPerHour}</td>
                    <td class="mono" style="color:#FBBF24">${fmtGold(ch.goldPerHour)}</td>
                    <td class="mono" style="color:#60A5FA">${fmtXp(ch.xpPerHour)}</td>
                    <td class="mono">${ch.totalDeaths} · ${ch.surviveRatePct}%</td>
                  </tr>`;
              }).join('')}
            </tbody>
          </table>`}
      </div>

      <div class="grid-2" style="margin-bottom:12px">
        <div class="card card-gold">
          <div class="card-title">
            <span>Сейчас: ${d.currentZone || '—'}${d.currentZoneLevel ? ` (ур. ${d.currentZoneLevel})` : ''}</span>
            <span class="mono" style="color:var(--accent)">⏱ ${d.timerText || '00:00:00'}</span>
          </div>
          ${d.currentGoal ? `<div style="font-size:13px;font-weight:700;margin-bottom:4px">▶ ${d.currentGoal}${d.currentBonus ? ` <span class="pc-tier" style="background:rgba(52,211,153,0.16);color:#34D399;border-color:rgba(52,211,153,0.4)">${d.currentBonus}</span>` : ''}</div>` : ''}
          <div style="font-size:12.5px;color:#38BDF8;margin-bottom:6px">
            ${d.currentLayoutHint ? `→ <b>Куда бежать:</b> ${d.currentLayoutHint}` : 'Войдите в локацию кампании в PoE 2 — трекер сам определит зону, цель и ориентиры.'}
          </div>
          <div class="screen-sub" style="margin-bottom:6px">Далее: <b>${d.nextGoal || '—'}</b></div>
          <div class="row" style="gap:12px;font-size:12px">
            <span>Авто-прогресс: <b>${d.completedCount}/${d.totalCount}</b></span>
            <span>Постоянные бонусы: <b style="color:#34D399">${d.bonusesDone}/${d.bonusesTotal}</b></span>
          </div>
        </div>

        <div class="card">
          <div class="card-title">Настройки авто-трекера и оверлея</div>
          <div style="display:flex;flex-direction:column;gap:6px;font-size:12px">
            <label><input type="checkbox" id="cp-show-ov" ${c.showOverlay !== false ? 'checked' : ''}/> Показывать компактный оверлей поверх игры</label>
            <label><input type="checkbox" id="cp-only-poe" ${c.onlyWhenPoeActive !== false ? 'checked' : ''}/> Скрывать оверлей, когда PoE 2 свёрнута</label>
            <label><input type="checkbox" id="cp-hide-done" ${hideDone ? 'checked' : ''}/> Скрывать пройденные этапы (только актуальное)</label>
            <label><input type="checkbox" id="cp-only-bonus" ${onlyBonuses ? 'checked' : ''}/> Режим «Только постоянные бонусы» (+очки умений, дух, резисты)</label>
            <label class="row" style="gap:8px;margin-top:2px">
              <span>Прозрачность оверлея:</span>
              <input type="range" id="cp-opacity" min="0.5" max="1" step="0.05" value="${c.overlayOpacity ?? 0.88}"/>
            </label>
          </div>
        </div>
      </div>

      <div class="tabs" style="margin-bottom:10px">
        ${actTabs.map(([num, lbl]) => `<button class="tab-btn ${curAct === num ? 'active' : ''}" data-cp-act="${num}">${lbl}</button>`).join('')}
      </div>

      <div class="card">
        <div class="card-title">Автоматический маршрут — ${actTabs.find(x => x[0] === curAct)?.[1] || ''} (отмечается само по Client.txt)</div>
        ${steps.length === 0 ? '<div class="screen-sub" style="color:#34D399">Все актуальные этапы этого акта пройдены автоматически! Переходите к следующему акту.</div>' : `
          <div style="display:flex;flex-direction:column;gap:6px">
            ${steps.map(s => {
              const badge = s.isCurrent
                ? '<span style="font-size:10.5px;padding:1px 6px;border-radius:4px;background:rgba(212,168,83,0.2);color:var(--accent);font-weight:700;white-space:nowrap">▶ СЕЙЧАС</span>'
                : s.done
                ? '<span style="font-size:10.5px;padding:1px 6px;border-radius:4px;background:rgba(52,211,153,0.16);color:#34D399;white-space:nowrap">✓ Пройдено</span>'
                : '<span style="font-size:10.5px;padding:1px 6px;border-radius:4px;background:rgba(255,255,255,0.06);color:var(--muted);white-space:nowrap">• Впереди</span>';
              const borderLeft = s.isCurrent ? 'border-left:3px solid var(--accent);background:rgba(212,168,83,0.08);' : 'background:rgba(255,255,255,0.03);';
              return `
              <div class="row" style="justify-content:space-between;padding:7px 10px;border-radius:6px;${borderLeft}opacity:${s.done ? '0.52' : '1'}">
                <div class="row" style="gap:9px;align-items:flex-start">
                  ${badge}
                  <div>
                    <div style="font-size:12.5px;font-weight:600;${s.done ? 'text-decoration:line-through' : ''}">${s.title}</div>
                    <div class="screen-sub">${s.zone} · <span style="color:#38BDF8">${s.hint}</span></div>
                  </div>
                </div>
                ${s.bonus ? `<span class="pc-tier" style="background:rgba(52,211,153,0.16);color:#34D399;border-color:rgba(52,211,153,0.4);white-space:nowrap">${s.bonus}</span>` : ''}
              </div>`;
            }).join('')}
          </div>`}
      </div>
    `;

    const saveCp = async (patch) => { await ipc.call('campaign.saveConfig', patch); renderCampaignTracker(host); };
    document.getElementById('cp-enabled').onchange = (e) => saveCp({ enabled: e.target.checked });
    document.getElementById('cp-show-ov').onchange = (e) => saveCp({ showOverlay: e.target.checked });
    document.getElementById('cp-only-poe').onchange = (e) => saveCp({ onlyWhenPoeActive: e.target.checked });
    document.getElementById('cp-hide-done').onchange = (e) => saveCp({ hideCompleted: e.target.checked });
    document.getElementById('cp-only-bonus').onchange = (e) => saveCp({ onlyPermanentBonuses: e.target.checked });
    document.getElementById('cp-opacity').onchange = (e) => saveCp({ overlayOpacity: +e.target.value });
    document.getElementById('cp-preview').onclick = async () => { await ipc.call('campaign.toggleOverlayPreview'); renderCampaignTracker(host); };
    document.getElementById('cp-vendor-rx').onclick = async () => { const r = await ipc.call('campaign.copyVendorRegex'); toast(r.message); };
    document.getElementById('cp-reset').onclick = async () => {
      if (!confirm('Сбросить весь прогресс кампании (новый персонаж)?')) return;
      const r = await ipc.call('campaign.resetProgress');
      toast(r.message);
      renderCampaignTracker(host);
    };
    host.querySelectorAll('[data-cp-act]').forEach(b => b.onclick = async () => { await ipc.call('campaign.setAct', { act: +b.dataset.cpAct }); renderCampaignTracker(host); });
  }

  // ==================== MODULE: GAME TWEAKS ====================
  let _gtProgressBound = false;
  function bindGtProgressOnce() {
    if (_gtProgressBound) return;
    _gtProgressBound = true;
    ipc.on('gametweaks.progress', (p) => {
      const box = document.getElementById('gt-progress-box');
      const bar = document.getElementById('gt-progress-bar');
      const lbl = document.getElementById('gt-progress-label');
      const det = document.getElementById('gt-progress-detail');
      if (!box || !bar || !lbl) return;
      box.style.display = 'block';
      bar.style.width = Math.max(0, Math.min(100, p.percent || 0)) + '%';
      lbl.textContent = p.stage || '';
      if (det) det.textContent = p.detail || '';
    });
  }

  async function renderGameTweaks(host) {
    bindGtProgressOnce();
    const d = await ipc.call('gametweaks.getConfig');
    const c = d.config || {};
    const catalog = d.catalog || [];
    const appliedSet = new Set((d.appliedPatches || []).map(x => x.toLowerCase()));
    const savedSet = new Set(Array.isArray(c.ggpxSelected) ? c.ggpxSelected.map(x => x.toLowerCase()) : []);
    // Миграция старых булевых ключей конфига, если ggpxSelected ещё не сохранялся
    if (!Array.isArray(c.ggpxSelected)) {
      if (c.ggpxFog) savedSet.add('minimapreveal');
      if (c.ggpxMonsterHp) savedSet.add('monsterhpbar');
      if (c.ggpxDelirium) savedSet.add('nulldeliriumfog');
      if (c.ggpxNullDarkness) savedSet.add('nulldarkness');
      if (c.ggpxNullParticles) savedSet.add('nullaoparticles');
      if (c.ggpxNullEnv) savedSet.add('nullenvironment');
      appliedSet.forEach(x => savedSet.add(x));
    }

    const renderPatchItem = (p) => {
      const isChecked = savedSet.has(p.id);
      const isApplied = appliedSet.has(p.id);
      return `
        <label class="row" style="gap:6px;cursor:pointer;align-items:center">
          <input type="checkbox" class="gt-patch-cb" data-patch-id="${p.id}" ${isChecked ? 'checked' : ''}/>
          <span>${p.label}</span>
          ${isApplied ? '<span style="font-size:10px;padding:1px 5px;border-radius:4px;background:rgba(34,197,94,0.18);color:#4ade80;font-weight:600">активен</span>' : ''}
          <span title="${p.desc}" style="color:var(--accent);font-weight:700;cursor:help">(i)</span>
        </label>
      `;
    };

    const mapPatches = catalog.filter(p => p.group === 'map');
    const fpsPatches = catalog.filter(p => p.group === 'fps');
    const canPatch = d.targetFound && !d.gameRunning && !d.busy;

    host.innerHTML = `
      <div class="screen-head">
        <div>
          <div class="screen-title">Оптимизация PoE 2</div>
          <div class="screen-sub">Прямой встроенный патчер файлов PoE 2 (Bundles2 / GGPK) и FPS-пресет конфига с откатом в 1 клик</div>
        </div>
        <div class="row" style="gap:8px">
          <span class="status-pill"><span class="dot ${d.targetFound ? 'ok' : 'warn'}"></span>${d.targetFound ? 'Архив PoE 2 найден' : 'Архив PoE 2 не найден'}</span>
          <span class="status-pill"><span class="dot ${d.gameRunning ? 'warn' : 'ok'}"></span>${d.gameRunning ? 'PoE 2 запущена (закройте перед правкой)' : 'PoE 2 закрыта · Можно применять'}</span>
        </div>
      </div>

      <div class="card card-gold" style="margin-bottom:14px">
        <div class="card-title">Встроенный патчер PoE 2 (туман войны, HP монстров, Делириум, FPS)</div>
        <div class="screen-sub" style="margin-bottom:10px">
          Exile Companion сам изменяет файлы клиента PoE 2 (<b>${d.targetFound ? d.targetPath : 'не найден — укажите папку игры ниже'}</b>) без сторонних программ.
          ${appliedSet.size > 0 ? `<br/>Сейчас активно в игре: <b>${Array.from(appliedSet).join(', ')}</b>` : '<br/>Сейчас в игре: <b>оригинальные файлы (патчей нет)</b>'}
        </div>

        <div class="field-label" style="font-size:12px;color:var(--accent);font-weight:700;margin-bottom:6px">Карта и обзор</div>
        <div class="grid-2" style="gap:6px;margin-bottom:12px">
          ${mapPatches.map(renderPatchItem).join('')}
        </div>

        <div class="row" style="gap:8px;align-items:center;margin-bottom:12px">
          <span style="font-size:12px;color:var(--muted)">Коэффициент зума (для «Отдалить камеру»):</span>
          <input class="input mono" id="gt-zoom-factor" style="width:80px" value="${c.ggpxZoomFactor || '1.5'}" placeholder="1.5"/>
        </div>

        <div class="field-label" style="font-size:12px;color:var(--accent);font-weight:700;margin-bottom:6px">FPS и очистка эффектов</div>
        <div class="grid-2" style="gap:6px;margin-bottom:12px">
          ${fpsPatches.map(renderPatchItem).join('')}
        </div>

        <div id="gt-progress-box" style="display:${d.busy ? 'block' : 'none'};margin-bottom:12px;padding:8px 10px;border-radius:8px;background:rgba(0,0,0,0.25);border:1px solid var(--border)">
          <div class="row" style="justify-content:space-between;font-size:12px;margin-bottom:5px">
            <span id="gt-progress-label">${d.busy ? 'Выполняется операция...' : ''}</span>
            <span id="gt-progress-detail" class="mono" style="color:var(--muted)"></span>
          </div>
          <div style="height:6px;border-radius:4px;background:rgba(255,255,255,0.08);overflow:hidden">
            <div id="gt-progress-bar" style="height:100%;width:0%;background:var(--accent);transition:width 0.2s"></div>
          </div>
        </div>

        <div class="row" style="gap:8px;align-items:center;flex-wrap:wrap">
          <button class="btn btn-primary" id="gt-apply-ggpk" ${canPatch ? '' : 'disabled'}>Применить патчи к PoE 2</button>
          <button class="btn" id="gt-restore-cdn" ${canPatch ? '' : 'disabled'} title="Быстро скачивает оригинальный _.index.bin с официального CDN GGG и удаляет временные бандлы">Сбросить к оригиналу (CDN GGG)</button>
          <button class="btn" id="gt-backup-ggpk" ${canPatch ? '' : 'disabled'} title="Сохранить локальную копию оригинальных редактируемых файлов PoE 2">Создать локальный бэкап</button>
          <button class="btn" id="gt-restore-ggpk" ${canPatch && d.hasGgpkBackup ? '' : 'disabled'}>Откатить из бэкапа${d.hasGgpkBackup ? ` (${d.ggpkBackupMb} МБ)` : ''}</button>
        </div>
        ${c.lastGgpkAppliedAt ? `<div class="screen-sub" style="margin-top:8px">Последнее применение патчей: ${c.lastGgpkAppliedAt}</div>` : ''}
        <div class="screen-sub" style="margin-top:6px">Важно: применяйте и откатывайте патчи только при <b>закрытой PoE 2</b>. Если вы сняли галочку с ранее применённого патча, программа сама сначала сбросит старые правки и применит новый набор.</div>
      </div>

      <div class="card">
        <div class="card-title">Папка игры и настройки poe2_production_Config.ini</div>
        <div class="grid-2" style="gap:10px;margin-bottom:8px">
          <div class="field">
            <label>Путь к установленной PoE 2</label>
            <div class="row">
              <input class="input mono" id="gt-dir" style="flex:1" value="${c.poe2GameDir || ''}" placeholder="Автопоиск Steam / Standalone"/>
              <button class="btn" id="gt-detect">Найти</button>
            </div>
          </div>
          <div class="field">
            <label>Файл конфига (.ini)</label>
            <input class="input mono" readonly value="${d.iniPath || ''}" style="opacity:0.75"/>
          </div>
        </div>
        <div class="field-label" style="margin-top:6px;font-size:12px;color:var(--muted)">Официальные настройки графики в ini (наведите на <b>(i)</b> для описания):</div>
        <div class="grid-2" style="margin-top:6px;gap:6px">
          <label class="row" style="gap:6px;cursor:pointer"><input type="checkbox" id="gt-vsync" ${c.optVsync !== false ? 'checked' : ''}/><span>Отключить VSync</span><span title="Убирает привязку FPS к герцовке монитора и задержку ввода (input lag)." style="color:var(--accent);font-weight:700;cursor:help">(i)</span></label>
          <label class="row" style="gap:6px;cursor:pointer"><input type="checkbox" id="gt-shadows" ${c.optShadows !== false ? 'checked' : ''}/><span>Тени → Low</span><span title="Упрощает тени от монстров и стен — заметный прирост FPS в бою с минимальной потерей читаемости." style="color:var(--accent);font-weight:700;cursor:help">(i)</span></label>
          <label class="row" style="gap:6px;cursor:pointer"><input type="checkbox" id="gt-gi" ${c.optGi !== false ? 'checked' : ''}/><span>Отключить GI</span><span title="Global Illumination (глобальное освещение/отражения света). Один из самых тяжёлых эффектов для видеокарты." style="color:var(--accent);font-weight:700;cursor:help">(i)</span></label>
          <label class="row" style="gap:6px;cursor:pointer"><input type="checkbox" id="gt-bloom" ${c.optBloom !== false ? 'checked' : ''}/><span>Убрать Bloom</span><span title="Убирает яркое размытое свечение от заклинаний и взрывов — меньше слепит глаза и чуть выше FPS." style="color:var(--accent);font-weight:700;cursor:help">(i)</span></label>
          <label class="row" style="gap:6px;cursor:pointer"><input type="checkbox" id="gt-dynres" ${c.optDynRes !== false ? 'checked' : ''}/><span>Dynamic Res → 60</span><span title="Динамически снижает разрешение только в тяжёлых замесах, чтобы FPS не падал ниже 60." style="color:var(--accent);font-weight:700;cursor:help">(i)</span></label>
          <label class="row" style="gap:6px;cursor:pointer"><input type="checkbox" id="gt-water" ${c.optWater ? 'checked' : ''}/><span>Вода → Low</span><span title="Упрощает отражения и волны на воде — небольшой прирост FPS на локациях с водой." style="color:var(--accent);font-weight:700;cursor:help">(i)</span></label>
          <label class="row" style="gap:6px;cursor:pointer"><input type="checkbox" id="gt-lights" ${c.optLights ? 'checked' : ''}/><span>Свет → Low</span><span title="Уменьшает число динамических источников света от скиллов и факелов — помогает на больших паках мобов." style="color:var(--accent);font-weight:700;cursor:help">(i)</span></label>
        </div>
        <div class="row" style="margin-top:12px">
          <button class="btn btn-primary" id="gt-apply">Применить ini-пресет</button>
          <button class="btn" id="gt-restore" ${d.hasBackup ? '' : 'disabled'}>Восстановить ini</button>
        </div>
        ${c.lastAppliedAt ? `<div class="screen-sub" style="margin-top:8px">Последнее применение ini: ${c.lastAppliedAt}</div>` : ''}
      </div>
    `;

    const getSelectedPatches = () =>
      Array.from(host.querySelectorAll('.gt-patch-cb:checked')).map(el => el.getAttribute('data-patch-id'));

    const readGtOpts = () => ({
      poe2GameDir: document.getElementById('gt-dir').value,
      optVsync: document.getElementById('gt-vsync').checked,
      optShadows: document.getElementById('gt-shadows').checked,
      optGi: document.getElementById('gt-gi').checked,
      optBloom: document.getElementById('gt-bloom').checked,
      optDynRes: document.getElementById('gt-dynres').checked,
      optWater: document.getElementById('gt-water').checked,
      optLights: document.getElementById('gt-lights').checked,
      ggpxSelected: getSelectedPatches(),
      ggpxZoomFactor: document.getElementById('gt-zoom-factor').value || '1.5'
    });

    const saveOpts = () => ipc.call('gametweaks.saveConfig', readGtOpts());

    document.getElementById('gt-detect').onclick = async () => {
      const r = await ipc.call('gametweaks.detectDir');
      if (r.found) {
        document.getElementById('gt-dir').value = r.path;
        toast('Папка PoE 2 найдена!');
        renderGameTweaks(host);
      } else {
        toast('Папка игры не найдена автоматически — укажите вручную');
      }
    };
    document.getElementById('gt-dir').onchange = async () => {
      await saveOpts();
      renderGameTweaks(host);
    };
    document.getElementById('gt-zoom-factor').onchange = saveOpts;
    ['gt-vsync','gt-shadows','gt-gi','gt-bloom','gt-dynres','gt-water','gt-lights'].forEach(id => {
      const el = document.getElementById(id);
      if (el) el.onchange = saveOpts;
    });
    host.querySelectorAll('.gt-patch-cb').forEach(el => { el.onchange = saveOpts; });

    const setGgpkButtonsDisabled = (disabled) => {
      ['gt-apply-ggpk','gt-restore-cdn','gt-backup-ggpk','gt-restore-ggpk'].forEach(id => {
        const b = document.getElementById(id);
        if (b) b.disabled = disabled;
      });
    };

    document.getElementById('gt-apply-ggpk').onclick = async () => {
      const opts = readGtOpts();
      await ipc.call('gametweaks.saveConfig', opts);
      setGgpkButtonsDisabled(true);
      const r = await ipc.call('gametweaks.applyGgpk', { patches: opts.ggpxSelected, zoomFactor: opts.ggpxZoomFactor });
      toast(r.message);
      renderGameTweaks(host);
    };
    document.getElementById('gt-restore-cdn').onclick = async () => {
      await saveOpts();
      setGgpkButtonsDisabled(true);
      const r = await ipc.call('gametweaks.restoreGgpkCdn');
      toast(r.message);
      renderGameTweaks(host);
    };
    document.getElementById('gt-backup-ggpk').onclick = async () => {
      await saveOpts();
      setGgpkButtonsDisabled(true);
      const r = await ipc.call('gametweaks.createGgpkBackup');
      toast(r.message);
      renderGameTweaks(host);
    };
    document.getElementById('gt-restore-ggpk').onclick = async () => {
      await saveOpts();
      setGgpkButtonsDisabled(true);
      const r = await ipc.call('gametweaks.restoreGgpkBackup');
      toast(r.message);
      renderGameTweaks(host);
    };

    document.getElementById('gt-apply').onclick = async () => {
      await saveOpts();
      const r = await ipc.call('gametweaks.applyIniPreset');
      toast(r.message);
      renderGameTweaks(host);
    };
    document.getElementById('gt-restore').onclick = async () => {
      const r = await ipc.call('gametweaks.restoreBackup');
      toast(r.message);
    };
  }

  // ==================== MODULE: ALTAR SCANNER ====================
  async function renderAltarScanner(host) {
    const d = await ipc.call('altar.getConfig');
    const c = d.config || {};
    const hist = d.history || [];
    const last = d.lastMatches || [];
    host.innerHTML = `
      <div class="screen-head">
        <div>
          <div class="screen-title">Авто-сканер Алтаря (Ритуал)</div>
          <div class="screen-sub">Автоматический OCR + детект реролла + оверлей, отсортированный по цене (${d.cacheCount || 0} позиций в кэше · 0 запросов Trade2)</div>
        </div>
        <div class="row">
          <button class="btn btn-primary" id="al-scan-now">Сканировать сейчас (Alt+A)</button>
          <button class="btn" id="al-sync-icons" title="Скачать PNG-иконки poe.ninja / poe2scout для распознавания сетки Дары">🖼 Иконки (${d.iconCount || 0})</button>
          <input class="input" id="al-dump-hint" style="width:170px" placeholder="1 награда для дампа (RU/EN)"/>
          <button class="btn" id="al-dump-off" title="Сохранить кандидаты оффсетов окна Ритуала в data/ritual_offsets_dump.txt">🔍 Дамп оффсетов</button>
          <button class="btn" id="al-preview">Показать оверлей</button>
          <button class="btn" id="al-hide">Скрыть оверлей</button>
        </div>
      </div>

      <div class="card card-gold" style="margin-bottom:14px">
        <div class="card-title">Автоматическое сканирование и оверлей</div>
        <div class="grid-3">
          <div class="field">
            <label>Режим сканирования</label>
            <select class="select" id="al-mode">
              <option value="auto" ${(c.scanMode || 'auto') === 'auto' ? 'selected' : ''}>Авто: Память → фолбэк OCR</option>
              <option value="memory" ${c.scanMode === 'memory' ? 'selected' : ''}>Только чтение памяти</option>
              <option value="ocr" ${c.scanMode === 'ocr' ? 'selected' : ''}>Только OCR (с детектом окна)</option>
            </select>
          </div>
          <div class="field">
            <label>Интервал проверки (сек)</label>
            <input class="input mono" id="al-interval" type="number" min="1" max="15" value="${c.scanIntervalSec ?? 2}"/>
          </div>
          <div class="field">
            <label>Мин. цена в оверлее (Chaos)</label>
            <input class="input mono" id="al-minc" type="number" min="0" step="1" value="${c.minChaosFilter ?? 1}"/>
          </div>
        </div>
        <div class="row" style="margin-top:8px;justify-content:space-between">
          <label class="row" style="gap:8px;cursor:pointer">
            <input type="checkbox" id="al-auto" ${c.autoScanEnabled ? 'checked' : ''}/>
            <span><b>Авто-скан</b> (включается только когда найдено окно Алтаря/Ритуала)</span>
          </label>
          <span class="status-pill">${d.activeEngineStatus || 'Ожидание...'}</span>
        </div>
          <label class="row" style="margin-top:8px;gap:8px;cursor:pointer">
            <input type="checkbox" id="al-always" ${c.alwaysShowOverlay !== false ? 'checked' : ''}/>
            <span>Всегда показывать оверлей при скане (даже если ценных наград нет — видно, что сканер отработал)</span>
          </label>
          <div class="grid-4" style="margin-top:8px">
            <div class="field"><label>Зона X (%)</label><input class="input mono" id="al-rx" type="number" min="0" max="80" value="${c.regionX ?? 6}"/></div>
            <div class="field"><label>Зона Y (%)</label><input class="input mono" id="al-ry" type="number" min="0" max="80" value="${c.regionY ?? 14}"/></div>
            <div class="field"><label>Ширина W (%)</label><input class="input mono" id="al-rw" type="number" min="10" max="95" value="${c.regionW ?? 42}"/></div>
            <div class="field"><label>Высота H (%)</label><input class="input mono" id="al-rh" type="number" min="10" max="95" value="${c.regionH ?? 68}"/></div>
          </div>
          <div class="screen-sub" style="margin-top:8px">По умолчанию сканируется только лево-центр (окно Алтаря), чтобы не захватывать надетые вещи справа. Оверлей можно перетаскивать ЛКМ!</div>
      </div>

      <div class="grid-2" style="margin-bottom:14px">
        <div class="card">
          <div class="card-title">Последний авто-скан Алтаря (${last.length})</div>
          ${last.length === 0
            ? `<div class="screen-sub">Пока пусто. Включите авто-скан или нажмите «Сканировать сейчас» в окне Алтаря.</div>`
            : `<table class="table"><thead><tr><th>Предмет</th><th>Цена</th><th>Тег</th></tr></thead><tbody>
                ${last.map(it => `<tr>
                  <td><b>${it.name}</b></td>
                  <td class="mono" style="color:var(--accent)"><b>${it.priceText} ${it.currencyKey}</b></td>
                  <td><span class="status-pill">${it.tag}</span></td>
                </tr>`).join('')}
              </tbody></table>`}
        </div>

        <div class="card">
          <div class="card-title">Мгновенный поиск по кэшу</div>
          <div class="row">
            <input class="input" id="al-search" style="flex:1" placeholder="Omen, Divine, Rathpith..."/>
            <button class="btn" id="al-btn-search">Найти</button>
          </div>
          <div id="al-search-results" style="margin-top:10px"></div>
        </div>
      </div>
    `;

    const saveCfg = () => ipc.call('altar.saveConfig', {
      scanMode: document.getElementById('al-mode').value,
      autoScanEnabled: document.getElementById('al-auto').checked,
      scanIntervalSec: Math.max(1, Math.min(15, +document.getElementById('al-interval').value || 2)),
      minChaosFilter: Math.max(0, +document.getElementById('al-minc').value || 0),
      alwaysShowOverlay: document.getElementById('al-always').checked,
      regionX: Math.max(0, Math.min(80, +document.getElementById('al-rx').value || 6)),
      regionY: Math.max(0, Math.min(80, +document.getElementById('al-ry').value || 14)),
      regionW: Math.max(10, Math.min(95, +document.getElementById('al-rw').value || 42)),
      regionH: Math.max(10, Math.min(95, +document.getElementById('al-rh').value || 68))
    });
    document.getElementById('al-mode').onchange = () => { saveCfg(); toast('Режим сканера Алтаря изменён'); };
    document.getElementById('al-auto').onchange = () => { saveCfg(); toast('Авто-скан Алтаря обновлён'); };
    document.getElementById('al-always').onchange = saveCfg;
    document.getElementById('al-rx').onchange = saveCfg;
    document.getElementById('al-ry').onchange = saveCfg;
    document.getElementById('al-rw').onchange = saveCfg;
    document.getElementById('al-rh').onchange = saveCfg;
    document.getElementById('al-interval').onchange = saveCfg;
    document.getElementById('al-minc').onchange = saveCfg;
    document.getElementById('al-scan-now').onclick = async () => {
      toast('Сканирую окно Алтаря...');
      const r = await ipc.call('altar.scanNow');
      toast(`Найдено ценных наград: ${r.count || 0}`);
      renderAltarScanner(host);
    };
    document.getElementById('al-sync-icons').onclick = async () => {
      toast('Скачиваю иконки для распознавания сетки Дары...');
      const r = await ipc.call('altar.syncIcons');
      toast(r.message || 'Готово');
      renderAltarScanner(host);
    };
    document.getElementById('al-dump-off').onclick = async () => {
      const hint = (document.getElementById('al-dump-hint')?.value || '').trim();
      toast(hint ? `Ищу в памяти '${hint}'...` : 'Снимаю дамп оффсетов Ритуала...');
      const r = await ipc.call('altar.dumpRitualOffsets', { hint });
      toast(r.ok ? `Готово! Строк: ${r.lines} → data/ritual_offsets_dump.txt` : (r.message || 'Ошибка'));
    };
    document.getElementById('al-preview').onclick = () => ipc.call('altar.toggleOverlayPreview');
    document.getElementById('al-hide').onclick = () => ipc.call('altar.hideOverlay');

    const runSearch = async () => {
      const q = document.getElementById('al-search').value.trim();
      const box = document.getElementById('al-search-results');
      if (!q) { box.innerHTML = ''; return; }
      const r = await ipc.call('altar.searchLocal', { query: q });
      const items = r.items || [];
      box.innerHTML = items.length === 0
        ? `<div class="screen-sub">Ничего не найдено в локальном кэше.</div>`
        : `<table class="table"><thead><tr><th>Название</th><th>Цена</th><th>Тег</th></tr></thead><tbody>
            ${items.map(it => `<tr>
              <td><b>${it.name}</b> <span class="screen-sub">${it.baseType}</span></td>
              <td class="mono" style="color:var(--accent)">${it.priceDiv >= 0.95 ? `${it.priceDiv} div` : `${it.priceChaos} c`}</td>
              <td><span class="status-pill">${it.tag}</span></td>
            </tr>`).join('')}
          </tbody></table>`;
    };
    document.getElementById('al-btn-search').onclick = runSearch;
    document.getElementById('al-search').onkeydown = (e) => { if (e.key === 'Enter') runSearch(); };
  }

  // ==================== MODULE 4: SETTINGS ====================
  async function renderSettings(host) {
    const d = await ipc.call('data.getStatus');
    const adv = state.uiMode === 'advanced';
    const appCfg = state.init.config.appearance || {};
    const mainThemes = (state.init.themes || []).filter((t) => (t.targets || []).includes('main'));
    const popupThemes = (state.init.themes || []).filter((t) => (t.targets || []).includes('popup'));
    const hudThemes = (state.init.themes || []).filter((t) => (t.targets || []).includes('hud'));

    host.innerHTML = `
      <div class="screen-head">
        <div>
          <div class="screen-title">База, Темы и Модули</div>
          <div class="screen-sub">Патч-независимые настройки · Темы меняются без пересборки EXE</div>
        </div>
        <div class="row">
          ${adv ? `<button class="btn" id="btn-open-data"><svg class="svg-ico"><use href="#icon-folder"/></svg>Папка data/</button>` : ''}
          <button class="btn" id="btn-reload-ui">Перезагрузить UI</button>
        </div>
      </div>
      <div class="grid-2" style="margin-bottom:14px">
        <div class="card card-gold">
          <div class="card-title">Общие настройки и Темы</div>
          <div class="grid-3">
            <div class="field">
              <label>Тема главного окна (${mainThemes.length})</label>
              <select class="select" id="set-main-theme">${mainThemes.map((t) => `<option value="${t.id}" ${t.id === appCfg.mainTheme ? 'selected' : ''}>${t.name}</option>`).join('')}</select>
            </div>
            <div class="field">
              <label>Тема поп-апа чекера (${popupThemes.length})</label>
              <select class="select" id="set-popup-theme">${popupThemes.map((t) => `<option value="${t.id}" ${t.id === appCfg.popupSkin ? 'selected' : ''}>${t.name}</option>`).join('')}</select>
            </div>
            <div class="field">
              <label>Тема HUD-плашки (${hudThemes.length})</label>
              <select class="select" id="set-hud-theme">${hudThemes.map((t) => `<option value="${t.id}" ${t.id === appCfg.hudTheme ? 'selected' : ''}>${t.name}</option>`).join('')}</select>
            </div>
          </div>
          <div class="row" style="margin-top:8px">
            <button class="btn" id="btn-apply-all-themes" style="padding:4px 10px;font-size:11.5px">Применить тему окна ко всем 3</button>
          </div>
          <div class="grid-2" style="margin-top:8px">
            <div class="field">
              <label>Лига PoE 2</label>
              <select class="select" id="set-league">${(d.economy?.availableLeagues || ['Conquerors of Wraeclast']).map(l => `<option value="${l}" ${l === d.general?.league ? 'selected' : ''}>${l}</option>`).join('')}</select>
            </div>
            <div class="field">
              <label>Аккаунт PoE 2</label>
              <input class="input mono" id="set-acc" value="${d.general?.ownAccountName || ''}"/>
            </div>
          </div>
          ${adv ? `<div class="field" style="margin-top:8px"><label>Папка PoE 2 (для .filter)</label><input class="input mono" id="set-poe-dir" value="${d.general?.poe2Folder || ''}"/></div>` : ''}
          <button class="btn btn-primary" style="margin-top:10px" id="btn-save-gen">Сохранить</button>
        </div>

        <div class="card">
          <div class="card-title">Подключённые модули (ICompanionModule)</div>
          ${(state.init.modules || []).filter((m) => m.id !== 'settings').map((m) => `
            <div class="row" style="justify-content:space-between;padding:7px 0;border-bottom:1px solid var(--border)">
              <span><b>${m.displayName}</b> <span class="screen-sub">(${m.id})</span></span>
              <input type="checkbox" class="mod-toggle" data-mid="${m.id}" ${m.enabled ? 'checked' : ''}/>
            </div>`).join('')}
        </div>
      </div>

      ${adv ? `
      <div class="card">
        <div class="card-title">Редактор offsets.json (обновление после патчей PoE 2 без пересборки)</div>
        <textarea class="input mono" id="set-offsets" style="width:100%;height:140px;resize:vertical">${d.offsetsContent || '{}'}</textarea>
        <button class="btn" style="margin-top:8px" id="btn-save-off">Сохранить offsets.json</button>
      </div>` : ''}
    `;

    document.getElementById('btn-reload-ui').onclick = () => ipc.call('app.reloadUi');
    const od = document.getElementById('btn-open-data');
    if (od) od.onclick = () => ipc.call('app.openFolder', { kind: 'data' });
    document.getElementById('set-main-theme').onchange = async (e) => {
      appCfg.mainTheme = e.target.value;
      document.getElementById('theme-css').href = `./themes/${appCfg.mainTheme}/main.css`;
      await ipc.call('app.setAppearance', { mainTheme: appCfg.mainTheme });
      toast('Тема окна изменена');
    };
    document.getElementById('set-popup-theme').onchange = async (e) => {
      appCfg.popupSkin = e.target.value;
      await ipc.call('app.setAppearance', { popupSkin: appCfg.popupSkin });
      toast('Тема поп-апа прайс-чекера изменена');
    };
    document.getElementById('set-hud-theme').onchange = async (e) => {
      appCfg.hudTheme = e.target.value;
      await ipc.call('app.setAppearance', { hudTheme: appCfg.hudTheme });
      toast('Тема HUD-плашки изменена');
    };
    document.getElementById('btn-apply-all-themes').onclick = async () => {
      const t = document.getElementById('set-main-theme').value;
      appCfg.mainTheme = t; appCfg.popupSkin = t; appCfg.hudTheme = t;
      document.getElementById('theme-css').href = `./themes/${t}/main.css`;
      await ipc.call('app.setAppearance', { mainTheme: t, popupSkin: t, hudTheme: t });
      toast(`Тема «${t}» применена ко всем 3 элементам!`);
      renderSettings(host);
    };
    document.getElementById('btn-save-gen').onclick = async () => {
      const patch = { league: document.getElementById('set-league').value, ownAccountName: document.getElementById('set-acc').value };
      if (adv) patch.poe2Folder = document.getElementById('set-poe-dir').value;
      await ipc.call('data.saveGeneral', patch);
      toast('Настройки сохранены!');
    };
    const soff = document.getElementById('btn-save-off');
    if (soff) soff.onclick = async () => { await ipc.call('data.saveOffsets', { content: document.getElementById('set-offsets').value }); toast('offsets.json сохранён'); };
    host.querySelectorAll('.mod-toggle').forEach((cb) => cb.onchange = async () => {
      await ipc.call('app.toggleModule', { id: cb.dataset.mid, enabled: cb.checked });
      const m = state.init.modules.find((x) => x.id === cb.dataset.mid);
      if (m) m.enabled = cb.checked;
      renderDock();
      toast('Модули обновлены');
    });
  }

  // Dock hover expand
  const grid = document.getElementById('body-grid');
  const dock = document.getElementById('dock');
  dock.addEventListener('mouseenter', () => grid.classList.add('expanded'));
  dock.addEventListener('mouseleave', () => grid.classList.remove('expanded'));

  // Simple / Advanced toggle
  document.querySelectorAll('[data-uimode]').forEach(btn => {
    btn.onclick = async () => {
      state.uiMode = btn.dataset.uimode;
      syncModeButtons();
      await ipc.call('app.setAppearance', { uiMode: state.uiMode });
      renderActiveModule();
    };
  });

  // Topbar smooth pointer-capture drag & controls
  const topbar = document.querySelector('.topbar');
  let wDrag = false, wsx = 0, wsy = 0;
  topbar.addEventListener('pointerdown', (e) => {
    if (e.button !== 0 || e.target.closest('button, select, input')) return;
    wDrag = true; wsx = e.screenX; wsy = e.screenY;
    topbar.setPointerCapture(e.pointerId);
    ipc.call('app.windowAction', { action: 'dragStart' });
  });
  topbar.addEventListener('pointermove', (e) => {
    if (!wDrag) return;
    ipc.call('app.windowAction', { action: 'dragMove', dx: Math.round(e.screenX - wsx), dy: Math.round(e.screenY - wsy) });
  });
  const endWDrag = (e) => { if (!wDrag) return; wDrag = false; try { topbar.releasePointerCapture(e.pointerId); } catch {} };
  topbar.addEventListener('pointerup', endWDrag);
  topbar.addEventListener('pointercancel', endWDrag);
  document.getElementById('btn-min').onclick = () => ipc.call('app.windowAction', { action: 'min' });
  document.getElementById('btn-max').onclick = () => ipc.call('app.windowAction', { action: 'max' });
  document.getElementById('btn-close').onclick = () => ipc.call('app.windowAction', { action: 'close' });
  document.getElementById('btn-sync-all').onclick = async () => {
    toast('Синхронизация лиги, poe.ninja и poe2scout...');
    const r = await ipc.call('data.syncAll');
    document.getElementById('league-ticker').textContent = `${r.league} · 1 div = ${Math.round(r.divineToChaos * 10) / 10} c = ${Math.round(r.divineToExalted)} ex`;
    toast(`База обновлена: ${r.itemCount} позиций!`);
  };

  let pendingUpdate = null;
  async function checkUpdates(silent = false) {
    const btn = document.getElementById('btn-check-update');
    if (!silent) toast('Проверяю обновления на GitHub...');
    const u = await ipc.call('app.checkUpdate');
    if (u && u.hasUpdate && u.downloadUrl) {
      pendingUpdate = u;
      btn.classList.add('btn-primary');
      btn.innerHTML = `<span>⬇ Обновить v${u.latestVersion}</span>`;
      btn.title = `Доступна новая версия v${u.latestVersion}. Нажмите для автоматического обновления.`;
      toast(`Доступно обновление v${u.latestVersion}! Нажмите «Обновить» вверху.`);
    } else if (!silent) {
      toast(u?.error ? `Ошибка проверки: ${u.error}` : `Установлена последняя версия (v${u?.currentVersion || '2.3.0'})`);
    }
  }
  document.getElementById('btn-check-update').onclick = async () => {
    if (pendingUpdate && pendingUpdate.downloadUrl) {
      toast(`Скачиваю обновление v${pendingUpdate.latestVersion}...`);
      const r = await ipc.call('app.installUpdate', { downloadUrl: pendingUpdate.downloadUrl });
      toast(r?.message || 'Запуск обновления...');
    } else {
      await checkUpdates(false);
    }
  };
  setTimeout(() => checkUpdates(true), 3000);

  window.addEventListener('keydown', (e) => {
    if (e.ctrlKey && e.shiftKey && e.key.toLowerCase() === 'r') ipc.call('app.reloadUi');
  });

  ipc.on('app.toast', (t) => toast(t?.message || String(t)));
  ipc.on('threat.log', (e) => {
    const box = document.getElementById('threat-log-box');
    if (box && e?.line) box.innerHTML = `<div>${e.line}</div>` + box.innerHTML;
  });
  ipc.on('threat.vitalsTick', (v) => {
    const dot = document.getElementById('game-dot');
    const txt = document.getElementById('game-status-text');
    if (v.attachedPid > 0) { dot.className = 'dot ok'; txt.textContent = `PoE 2 · PID ${v.attachedPid}`; }
    else { dot.className = 'dot'; txt.textContent = 'Ожидание PoE 2'; }
    const hp = document.getElementById('v-hp'); if (hp) hp.textContent = v.hpPct + '%';
    const bhp = document.getElementById('b-hp'); if (bhp) bhp.style.width = v.hpPct + '%';
    const mp = document.getElementById('v-mp'); if (mp) mp.textContent = v.manaPct + '%';
    const bmp = document.getElementById('b-mp'); if (bmp) bmp.style.width = v.manaPct + '%';
    const th = document.getElementById('v-th'); if (th) th.textContent = v.threatCount;
  });

  // Boot
  state.init = await ipc.call('app.init');
  const verEl = document.getElementById('app-version');
  if (verEl && state.init.version) verEl.textContent = 'v' + state.init.version;
  state.uiMode = state.init.config?.appearance?.uiMode || 'simple';
  syncModeButtons();
  const mt = state.init.config?.appearance?.mainTheme || 'obsidian-brass';
  document.getElementById('theme-css').href = `./themes/${mt}/main.css`;
  const eco = state.init.economy;
  if (eco) document.getElementById('league-ticker').textContent = `${eco.league} · 1 div = ${Math.round(eco.divineToChaos * 10) / 10} c = ${Math.round(eco.divineToExalted)} ex`;
  if (state.init.hotkeyConflicts?.length) {
    toast('Внимание — конфликт хоткеев: ' + state.init.hotkeyConflicts.join(', '));
  }
  renderDock();
  renderActiveModule();
})();
