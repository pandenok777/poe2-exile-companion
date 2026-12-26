(function () {
  const pending = new Map();
  const listeners = new Map();
  let reqSeq = 1;

  const isWebView = !!(window.chrome && window.chrome.webview);

  if (isWebView) {
    window.chrome.webview.addEventListener('message', (ev) => {
      const msg = typeof ev.data === 'string' ? JSON.parse(ev.data) : ev.data;
      if (msg.event) {
        const list = listeners.get(msg.event) || [];
        list.forEach((fn) => fn(msg.data));
        return;
      }
      if (msg.id && pending.has(msg.id)) {
        const { resolve, reject } = pending.get(msg.id);
        pending.delete(msg.id);
        if (msg.ok) resolve(msg.data);
        else reject(new Error(msg.error?.message || 'IPC error'));
      }
    });
  }

  function mockCall(action) {
    if (action === 'app.init') {
      return Promise.resolve({
        isAdmin: true,
        config: {
          general: { league: 'Conquerors of Wraeclast', ownAccountName: 'ZloyENOT777#0089', poe2Folder: 'Documents\\My Games\\Path of Exile 2' },
          appearance: { mainTheme: 'obsidian-brass', popupSkin: 'obsidian-brass', hudTheme: 'obsidian-brass' }
        },
        themes: [
          { id: 'obsidian-brass', name: 'Обсидиан и старинная латунь', targets: ['main', 'popup', 'hud'] },
          { id: 'frost-glass', name: 'Ледяное стекло Атласа', targets: ['main', 'popup', 'hud'] },
          { id: 'compact-hud', name: 'Компактный HUD (быстрый фарм)', targets: ['popup', 'hud'] }
        ],
        modules: [
          { id: 'threat', displayName: 'Помощник', iconId: 'threat', navOrder: 10, enabled: true, status: { state: 1, label: 'PID 16836' } },
          { id: 'autofilter', displayName: 'Авто-фильтр', iconId: 'filter', navOrder: 20, enabled: true, status: { state: 1, label: 'Готов' } },
          { id: 'pricechecker', displayName: 'Прайс-чекер', iconId: 'scales', navOrder: 30, enabled: true, status: { state: 1, label: 'Ctrl+D' } },
          { id: 'settings', displayName: 'База и Настройки', iconId: 'settings', navOrder: 900, enabled: true, status: { state: 0, label: 'ОК' } }
        ],
        economy: { league: 'Conquerors of Wraeclast', divineToChaos: 24.5, divineToExalted: 312, itemCount: 1152, availableLeagues: ['Conquerors of Wraeclast', 'Standard'] }
      });
    }
    if (action === 'threat.getConfig') {
      return Promise.resolve({
        running: true, isAdmin: true, attachedPid: 16836, hpPct: 96, manaPct: 78, threatCount: 0,
        config: { hpEnabled: true, hpThresholdPercent: 90, hpKeys: '1', manaEnabled: true, manaThresholdPercent: 55, manaKeys: '2', threatEnabled: false, threatRadiusMeters: 3, pressKey: 'w', toggleHotkey: 'Q', hudX: 18, hudY: 150 }
      });
    }
    if (action === 'autofilter.getConfig') {
      return Promise.resolve({
        config: { activeProfile: 't15_strict', activeFilterStyle: 'obsidian_brass', soundMode: 'random', selectedSoundThemes: ['dota2', 'warcraft3', 'diablo2', 'simpsons'], soundVolume: 220, fontScaleOffset: 0 },
        profiles: [
          { id: 't15_strict', name: 'Фарм T15 (Строгий)' },
          { id: 'sekhemas_carry', name: 'Кэрри Сехем' },
          { id: 'craft_hunt', name: 'Крафт-охота' },
          { id: 'league_start', name: 'Старт лиги (Мягкий)' }
        ],
        styles: [{
          id: 'obsidian_brass', name: 'Обсидиан и Латунь', isBuiltIn: true,
          tiers: {
            'S+': { fontSize: 45, text: [180,20,20,255], border: [212,168,83,255], bg: [250,245,235,255], beam: 'Red' },
            'S':  { fontSize: 42, text: [255,232,163,255], border: [212,168,83,255], bg: [92,22,22,245], beam: 'Yellow' },
            'A':  { fontSize: 38, text: [234,228,215,255], border: [212,168,83,235], bg: [24,28,36,240], beam: 'Orange' },
            'B':  { fontSize: 34, text: [220,215,200,255], border: [110,96,72,220], bg: [16,18,22,225], beam: 'White' },
            'C':  { fontSize: 28, text: [175,168,155,235], border: [70,64,54,180], bg: [12,14,18,190], beam: null }
          }
        }],
        sounds: { themes: [{ id: 'dota2', name: 'Dota 2', sounds: [] }, { id: 'simpsons', name: 'Симпсоны', sounds: [] }, { id: 'warcraft3', name: 'Warcraft 3', sounds: [] }] }
      });
    }
    if (action === 'pricecheck.getConfig') {
      return Promise.resolve({ config: { hotkey: 'D', fastSaleDiscountPercent: 15, statMinMultiplier: 0.88, excludeOwnAccount: true }, history: [], rateLimitWaitSec: 0 });
    }
    if (action === 'data.getStatus') {
      return Promise.resolve({ general: { league: 'Conquerors of Wraeclast', ownAccountName: 'ZloyENOT777#0089' }, economy: { league: 'Conquerors of Wraeclast', itemCount: 1152 }, offsetsExists: true, offsetsContent: '{\n  "ProcessName": "PathOfExileSteam"\n}' });
    }
    return Promise.resolve({ ok: true });
  }

  window.ExileIpc = {
    call(action, payload = null) {
      if (!isWebView) return mockCall(action, payload);
      const id = 'req-' + reqSeq++;
      return new Promise((resolve, reject) => {
        pending.set(id, { resolve, reject });
        window.chrome.webview.postMessage({ id, action, payload });
      });
    },
    on(eventName, fn) {
      if (!listeners.has(eventName)) listeners.set(eventName, []);
      listeners.get(eventName).push(fn);
    }
  };
})();
