using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExileCompanion.Core;
using ExileCompanion.Core.Modules;
using GgpXedit;

namespace ExileCompanion.Modules.GameTweaks;

public sealed class GameTweaksModule : ICompanionModule
{
    public string Id => "gametweaks";
    public string DisplayName => "Оптимизация PoE 2";
    public string IconId => "sliders";
    public int NavOrder => 40;
    public bool RequiresAdmin => false;
    public bool EnabledByDefault => true;

    private ModuleContext _ctx = null!;
    private string _backupDir = "";
    private string _rulesDir = "";
    private string _cdnCacheDir = "";
    private readonly SemaphoreSlim _opLock = new(1, 1);
    private volatile bool _busy;

    private static readonly (string Id, string Group, string Label, string Desc)[] PatchCatalog =
    {
        // Карта и обзор
        ("minimapreveal",     "map", "Убрать туман войны (миникарта)", "Раскрывает геометрию всей миникарты/оверлея заранее, сохраняя различие между исследованной и неисследованной областью."),
        ("nullatlasfog",      "map", "Убрать туман на Атласе",         "Убирает туман войны на карте Атласа (видны все узлы и башни заранее)."),
        ("monsterhpbar",      "map", "Всегда показывать HP монстров",  "Полоски здоровья отображаются над всеми врагами постоянно, даже до первого удара."),
        ("nulldeliriumfog",   "map", "Убрать туман Делириума",         "Убирает серую дымку и туман Делириума — резко улучшает видимость и FPS."),
        ("nulldarkness",      "map", "Убрать темноту (nulldarkness)",  "Осветляет слишком тёмные локации и подземелья, сохраняя критические босс-арены."),
        ("forcezoom",         "map", "Отдалить камеру (Zoom)",         "Фиксирует камеру с увеличенным отдалением для лучшего обзора на картах."),

        // FPS и эффекты
        ("nullaoparticles",   "fps", "Убрать частицы и шлейфы",        "Отключает лишние частицы и следы умений (с защитой критичных индикаторов боссов)."),
        ("nullenvironment",   "fps", "Убрать эффекты окружения",       "Отключает тяжёлое освещение окружения, воду и пост-обработку — сильный буст FPS."),
        ("nullshadows",       "fps", "Убрать тени окружения",          "Полностью отключает тени окружения в файлах локаций."),
        ("nullshadowshaders", "fps", "Убрать контактные тени (шейдеры)","Отключает шейдеры экранных контактных теней (DX12 / Vulkan)."),
        ("nullbloomshaders",  "fps", "Убрать Bloom (шейдеры)",         "Отключает шейдерное свечение Bloom (DX12 / Vulkan) — меньше слепит глаза."),
        ("nullfog",           "fps", "Убрать туман локаций",           "Отключает атмосферный туман и дымку на локациях."),
        ("removecorpses",     "fps", "Убирать трупы монстров",         "Быстро скрывает тела убитых монстров, разгружая видеокарту в больших замесах."),
        ("removeshatter",     "fps", "Убрать осколки льда (Shatter)",  "Отключает тяжёлый эффект разлетающихся ледяных осколков при смерти мобов."),
        ("nullmtx",           "fps", "Убрать MTX-эффекты",             "Отключает визуальные эффекты микротранзакций (косметики) в городах и пати."),
    };

    public Task InitializeAsync(ModuleContext ctx, CancellationToken ct)
    {
        _ctx = ctx;
        _backupDir = Path.Combine(ctx.Config.DataDir, "gametweaks_backup");
        _rulesDir = Path.Combine(ctx.Config.DataDir, "ggpx_rules");
        _cdnCacheDir = Path.Combine(ctx.Config.DataDir, "ggpx_cdncache");
        Directory.CreateDirectory(_backupDir);
        Directory.CreateDirectory(_rulesDir);
        Directory.CreateDirectory(_cdnCacheDir);

        try
        {
            GameContext.Version = GameVersion.PoE2;
            Rules.SeedMandatory(_rulesDir);
        }
        catch (Exception ex)
        {
            _ctx.Log($"[GameTweaks] SeedMandatory warning: {ex.Message}");
        }

        var cfg = _ctx.Config.GetModuleSection(Id);
        if (string.IsNullOrWhiteSpace(cfg["poe2GameDir"]?.GetValue<string>()))
        {
            var detected = DetectPoe2InstallDir();
            if (!string.IsNullOrEmpty(detected))
            {
                cfg["poe2GameDir"] = detected;
                _ctx.Config.Save();
            }
        }
        return Task.CompletedTask;
    }

    public void RegisterIpcHandlers(IIpcRegistry ipc)
    {
        ipc.Register("gametweaks.getConfig", (_, _) =>
        {
            var cfg = _ctx.Config.GetModuleSection(Id);
            var gameDir = cfg["poe2GameDir"]?.GetValue<string>() ?? "";
            var target = ResolvePatchTarget(gameDir);
            bool hasIniBackup = File.Exists(Path.Combine(_backupDir, "poe2_production_Config.ini.bak"));
            var ggpkBakPath = GetGgpkBackupFile();
            bool hasGgpkBackup = File.Exists(ggpkBakPath);
            long ggpkBackupMb = hasGgpkBackup ? new FileInfo(ggpkBakPath).Length / (1024 * 1024) : 0;
            bool gameRunning = IsGameRunning();

            string[] appliedPatches = Array.Empty<string>();
            if (!string.IsNullOrEmpty(target))
            {
                try
                {
                    GameContext.Version = GameVersion.PoE2;
                    appliedPatches = StateStore.Load(target).OrderBy(x => x).ToArray();
                }
                catch { }
            }

            return Task.FromResult<object?>(new
            {
                config = cfg.DeepClone(),
                gameDirFound = !string.IsNullOrEmpty(gameDir) && Directory.Exists(gameDir),
                targetPath = target ?? "",
                targetFound = !string.IsNullOrEmpty(target),
                hasBackup = hasIniBackup,
                hasGgpkBackup,
                ggpkBackupMb,
                gameRunning,
                busy = _busy,
                iniPath = GetProductionIniPath(),
                appliedPatches,
                catalog = PatchCatalog.Select(p => new { id = p.Id, group = p.Group, label = p.Label, desc = p.Desc }).ToArray()
            });
        });

        ipc.Register("gametweaks.saveConfig", (payload, _) =>
        {
            if (payload.HasValue) _ctx.Config.UpdateModuleSection(Id, payload.Value);
            return Task.FromResult<object?>(new { saved = true });
        });

        ipc.Register("gametweaks.detectDir", (_, _) =>
        {
            var dir = DetectPoe2InstallDir();
            if (!string.IsNullOrEmpty(dir))
            {
                _ctx.Config.GetModuleSection(Id)["poe2GameDir"] = dir;
                _ctx.Config.Save();
            }
            var target = ResolvePatchTarget(dir ?? "");
            return Task.FromResult<object?>(new
            {
                found = !string.IsNullOrEmpty(dir),
                path = dir ?? "",
                targetFound = !string.IsNullOrEmpty(target),
                targetPath = target ?? ""
            });
        });

        ipc.Register("gametweaks.applyGgpk", async (payload, ct) =>
        {
            if (IsGameRunning())
                return new { ok = false, message = "Закройте Path of Exile 2 перед изменением файлов игры!" };

            if (!await _opLock.WaitAsync(0, ct))
                return new { ok = false, message = "Уже выполняется операция с файлами PoE 2, дождитесь завершения." };

            try
            {
                _busy = true;
                var cfg = _ctx.Config.GetModuleSection(Id);
                var gameDir = cfg["poe2GameDir"]?.GetValue<string>() ?? "";
                var target = ResolvePatchTarget(gameDir);
                if (string.IsNullOrEmpty(target))
                    return new { ok = false, message = "Не найден Bundles2\\_.index.bin или Content.ggpk. Проверьте путь к папке PoE 2." };

                var selectedIds = new List<string>();
                string zoomFactor = cfg["ggpxZoomFactor"]?.GetValue<string>() ?? "1.5";
                if (payload.HasValue && payload.Value.TryGetProperty("patches", out var pEl) && pEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in pEl.EnumerateArray())
                    {
                        var id = item.GetString();
                        if (!string.IsNullOrWhiteSpace(id)) selectedIds.Add(id);
                    }
                }
                if (payload.HasValue && payload.Value.TryGetProperty("zoomFactor", out var zEl) && zEl.ValueKind == JsonValueKind.String)
                {
                    zoomFactor = zEl.GetString() ?? zoomFactor;
                }

                if (selectedIds.Count == 0)
                    return new { ok = false, message = "Не выбран ни один патч. Для отката используйте кнопки восстановления." };

                return await Task.Run<object?>(() =>
                {
                    GameContext.Version = GameVersion.PoE2;
                    Rules.SeedMandatory(_rulesDir);

                    PushProgress(true, 5, "Проверка состояния PoE 2...", target);

                    // Если раньше были применены патчи, которых больше нет в новом выборе — сначала откатимся к чистому оригиналу
                    var prevApplied = StateStore.Load(target);
                    bool needReset = prevApplied.Any(oldId => !selectedIds.Contains(oldId, StringComparer.OrdinalIgnoreCase));
                    if (needReset)
                    {
                        var bakFile = GetGgpkBackupFile();
                        if (File.Exists(bakFile))
                        {
                            PushProgress(true, 10, "Сброс снятых патчей из локального бэкапа...", "");
                            using var restoreSession = new GgpkSession(target);
                            BackupService.Restore(
                                restoreSession.Index,
                                bakFile,
                                write: true,
                                reportDecrypt: null,
                                report: (cur, tot) =>
                                {
                                    int pct = tot > 0 ? 10 + (int)(20.0 * cur / tot) : 15;
                                    PushProgress(true, pct, "Восстановление оригиналов перед пересборкой...", $"{cur}/{tot}");
                                });
                            restoreSession.Save();
                            StateStore.Clear(target);
                        }
                        else
                        {
                            var webRoot = TryReadWebRoot(gameDir);
                            if (!string.IsNullOrEmpty(webRoot))
                            {
                                PushProgress(true, 12, "Сброс снятых патчей через официальный CDN GGG...", webRoot);
                                CdnRestore.RunIndexSwap(target, webRoot, _cdnCacheDir, write: true,
                                    msg => _ctx.Log($"[GGPK CDN] {msg}"), ct);
                                StateStore.Clear(target);
                            }
                        }
                    }

                    PushProgress(true, 30, "Открытие архива PoE 2 (Bundles2 / GGPK)...", Path.GetFileName(target));
                    using var session = new GgpkSession(target);

                    var appliedNow = new List<string>();
                    int totalChanged = 0;
                    int totalPatches = selectedIds.Count;
                    var details = new List<string>();

                    for (int i = 0; i < totalPatches; i++)
                    {
                        var patchId = selectedIds[i];
                        var patch = PatchRegistry.ById(patchId);
                        if (patch == null)
                        {
                            _ctx.Log($"[GGPK] Патч не найден в реестре: {patchId}");
                            continue;
                        }

                        if (patch is ForceZoomPatch fzp && !string.IsNullOrWhiteSpace(zoomFactor))
                        {
                            fzp.ZoomFactor = zoomFactor;
                        }

                        int basePct = 35 + (int)(55.0 * i / Math.Max(1, totalPatches));
                        PushProgress(true, basePct, $"Применение: {patch.Name} ({i + 1}/{totalPatches})", patchId);

                        var pCtx = new PatchContext
                        {
                            Index = session.Index,
                            DryRun = false,
                            Filter = new Filter(),
                            RulesDir = _rulesDir,
                            Log = msg => _ctx.Log($"[GGPK:{patchId}] {msg}"),
                            Progress = (cur, tot) =>
                            {
                                if (tot > 0 && (cur == tot || cur % 200 == 0))
                                {
                                    int subPct = basePct + (int)((55.0 / Math.Max(1, totalPatches)) * cur / tot);
                                    PushProgress(true, Math.Min(90, subPct), $"Применение: {patch.Name} ({i + 1}/{totalPatches})", $"{cur}/{tot}");
                                }
                            }
                        };

                        var res = patch.Apply(pCtx);
                        totalChanged += res.Changed;
                        appliedNow.Add(patchId);
                        details.Add($"{patchId}: {res.Changed}");
                        _ctx.Log($"[GGPK] {patchId}: scanned={res.Scanned}, changed={res.Changed}, skipped={res.Skipped}");
                    }

                    PushProgress(true, 93, "Сохранение изменений в индекс PoE 2...", "session.Save()");
                    session.Save();
                    StateStore.Enable(target, appliedNow);

                    cfg["lastGgpkAppliedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    _ctx.Config.Save();

                    PushProgress(false, 100, "Готово!", $"Изменено файлов: {totalChanged}");
                    return new
                    {
                        ok = true,
                        changedFiles = totalChanged,
                        appliedPatches = StateStore.Load(target).OrderBy(x => x).ToArray(),
                        message = $"Готово! Применено патчей: {appliedNow.Count}, изменено файлов игры: {totalChanged} ({string.Join(", ", details)})."
                    };
                }, ct);
            }
            catch (Exception ex)
            {
                _ctx.Log($"[GGPK] Ошибка применения патчей: {ex}");
                PushProgress(false, 0, "Ошибка", ex.Message);
                return new { ok = false, message = $"Ошибка патчинга: {ex.Message}" };
            }
            finally
            {
                _busy = false;
                _opLock.Release();
            }
        });

        ipc.Register("gametweaks.createGgpkBackup", async (_, ct) =>
        {
            if (IsGameRunning())
                return new { ok = false, message = "Закройте Path of Exile 2 перед созданием бэкапа!" };

            if (!await _opLock.WaitAsync(0, ct))
                return new { ok = false, message = "Уже выполняется операция с файлами PoE 2." };

            try
            {
                _busy = true;
                var gameDir = _ctx.Config.GetModuleSection(Id)["poe2GameDir"]?.GetValue<string>() ?? "";
                var target = ResolvePatchTarget(gameDir);
                if (string.IsNullOrEmpty(target))
                    return new { ok = false, message = "Не найден Bundles2\\_.index.bin или Content.ggpk." };

                return await Task.Run<object?>(() =>
                {
                    GameContext.Version = GameVersion.PoE2;
                    var bakFile = GetGgpkBackupFile();
                    PushProgress(true, 10, "Открытие архива PoE 2 для бэкапа...", "");
                    using var session = new GgpkSession(target);
                    var (count, bytes, _) = BackupService.BackupAll(session.Index, bakFile, null, (cur, tot) =>
                    {
                        if (tot > 0 && (cur == tot || cur % 300 == 0))
                        {
                            int pct = 10 + (int)(85.0 * cur / tot);
                            PushProgress(true, pct, "Создание локального бэкапа файлов PoE 2...", $"{cur}/{tot}");
                        }
                    });
                    long mb = File.Exists(bakFile) ? new FileInfo(bakFile).Length / (1024 * 1024) : 0;
                    PushProgress(false, 100, "Бэкап создан!", $"{count} файлов ({mb} МБ)");
                    return new { ok = true, message = $"Локальный бэкап создан: {count} файлов ({mb} МБ)." };
                }, ct);
            }
            catch (Exception ex)
            {
                PushProgress(false, 0, "Ошибка бэкапа", ex.Message);
                return new { ok = false, message = $"Ошибка создания бэкапа: {ex.Message}" };
            }
            finally
            {
                _busy = false;
                _opLock.Release();
            }
        });

        ipc.Register("gametweaks.restoreGgpkBackup", async (_, ct) =>
        {
            if (IsGameRunning())
                return new { ok = false, message = "Закройте Path of Exile 2 перед откатом!" };

            if (!await _opLock.WaitAsync(0, ct))
                return new { ok = false, message = "Уже выполняется операция с файлами PoE 2." };

            try
            {
                _busy = true;
                var gameDir = _ctx.Config.GetModuleSection(Id)["poe2GameDir"]?.GetValue<string>() ?? "";
                var target = ResolvePatchTarget(gameDir);
                var bakFile = GetGgpkBackupFile();
                if (string.IsNullOrEmpty(target))
                    return new { ok = false, message = "Не найден Bundles2\\_.index.bin или Content.ggpk." };
                if (!File.Exists(bakFile))
                    return new { ok = false, message = "Локальный бэкап не создан. Используйте «Сбросить к оригиналу (CDN GGG)»." };

                return await Task.Run<object?>(() =>
                {
                    GameContext.Version = GameVersion.PoE2;
                    PushProgress(true, 10, "Открытие архива PoE 2...", "");
                    using var session = new GgpkSession(target);
                    var (restored, skipped, _) = BackupService.Restore(
                        session.Index,
                        bakFile,
                        write: true,
                        reportDecrypt: (cur, tot) =>
                        {
                            if (tot > 0 && cur % 500 == 0)
                                PushProgress(true, 15 + (int)(25.0 * cur / tot), "Распаковка локального бэкапа...", $"{cur}/{tot}");
                        },
                        report: (cur, tot) =>
                        {
                            if (tot > 0 && (cur == tot || cur % 300 == 0))
                                PushProgress(true, 40 + (int)(50.0 * cur / tot), "Восстановление файлов PoE 2...", $"{cur}/{tot}");
                        });
                    PushProgress(true, 95, "Сохранение индекса PoE 2...", "");
                    session.Save();
                    StateStore.Clear(target);
                    PushProgress(false, 100, "Восстановлено!", $"Файлов восстановлено: {restored}");
                    return new { ok = true, message = $"Оригиналы восстановлены из бэкапа (изменено: {restored}, без изменений: {skipped})." };
                }, ct);
            }
            catch (Exception ex)
            {
                PushProgress(false, 0, "Ошибка восстановления", ex.Message);
                return new { ok = false, message = $"Ошибка восстановления из бэкапа: {ex.Message}" };
            }
            finally
            {
                _busy = false;
                _opLock.Release();
            }
        });

        ipc.Register("gametweaks.restoreGgpkCdn", async (_, ct) =>
        {
            if (IsGameRunning())
                return new { ok = false, message = "Закройте Path of Exile 2 перед сбросом к оригиналу!" };

            if (!await _opLock.WaitAsync(0, ct))
                return new { ok = false, message = "Уже выполняется операция с файлами PoE 2." };

            try
            {
                _busy = true;
                var gameDir = _ctx.Config.GetModuleSection(Id)["poe2GameDir"]?.GetValue<string>() ?? "";
                var target = ResolvePatchTarget(gameDir);
                if (string.IsNullOrEmpty(target))
                    return new { ok = false, message = "Не найден Bundles2\\_.index.bin или Content.ggpk." };

                return await Task.Run<object?>(() =>
                {
                    GameContext.Version = GameVersion.PoE2;
                    PushProgress(true, 10, "Определение версии клиента (LatestClient.txt)...", "");
                    var webRoot = TryReadWebRoot(gameDir);
                    if (string.IsNullOrEmpty(webRoot))
                        return new { ok = false, message = "Не удалось прочитать версию клиента из logs\\LatestClient.txt. Запустите и закройте PoE 2 один раз или проверьте целостность файлов в Steam." };

                    PushProgress(true, 30, "Скачивание оригинального индекса с CDN GGG...", CdnRestore.VersionOf(webRoot));
                    var res = CdnRestore.RunIndexSwap(
                        target,
                        webRoot,
                        _cdnCacheDir,
                        write: true,
                        msg =>
                        {
                            _ctx.Log($"[GGPK CDN] {msg}");
                            PushProgress(true, 65, "Сброс к оригиналу (CDN GGG)...", msg);
                        },
                        ct);

                    StateStore.Clear(target);
                    PushProgress(false, 100, "Оригинал восстановлен!", "");
                    var msgText = res.AlreadyDefault
                        ? "Файлы PoE 2 уже соответствуют оригиналу (изменений не требовалось)."
                        : $"Оригинальный индекс PoE 2 восстановлен с CDN GGG (удалено временных бандлов: {res.OrphanBundlesRemoved}).";
                    return new { ok = true, message = msgText };
                }, ct);
            }
            catch (Exception ex)
            {
                PushProgress(false, 0, "Ошибка CDN-сброса", ex.Message);
                return new { ok = false, message = $"Ошибка восстановления с CDN GGG: {ex.Message}" };
            }
            finally
            {
                _busy = false;
                _opLock.Release();
            }
        });

        ipc.Register("gametweaks.applyIniPreset", (_, _) =>
        {
            if (IsGameRunning())
                return Task.FromResult<object?>(new { ok = false, message = "Закройте PoE 2 перед применением настроек!" });

            var ini = GetProductionIniPath();
            if (!File.Exists(ini))
                return Task.FromResult<object?>(new { ok = false, message = $"Не найден {ini}" });

            var bak = Path.Combine(_backupDir, "poe2_production_Config.ini.bak");
            if (!File.Exists(bak)) File.Copy(ini, bak, overwrite: true);

            var cfg = _ctx.Config.GetModuleSection(Id);
            var lines = File.ReadAllLines(ini).ToList();
            var applied = new List<string>();
            if (cfg["optVsync"]?.GetValue<bool>() ?? true) { SetIniValue(lines, "DISPLAY", "vsync", "false"); applied.Add("VSync Off"); }
            if (cfg["optShadows"]?.GetValue<bool>() ?? true) { SetIniValue(lines, "DISPLAY", "shadow_type", "Low"); applied.Add("Тени Low"); }
            if (cfg["optGi"]?.GetValue<bool>() ?? true) { SetIniValue(lines, "DISPLAY", "global_illumination_detail", "Off"); applied.Add("GI Off"); }
            if (cfg["optBloom"]?.GetValue<bool>() ?? true) { SetIniValue(lines, "DISPLAY", "bloom_strength", "0.00"); applied.Add("Bloom 0"); }
            if (cfg["optDynRes"]?.GetValue<bool>() ?? true) { SetIniValue(lines, "DISPLAY", "dynamic_resolution_fps", "60"); applied.Add("DynRes 60"); }
            if (cfg["optWater"]?.GetValue<bool>() ?? false) { SetIniValue(lines, "DISPLAY", "water_detail", "Low"); applied.Add("Вода Low"); }
            if (cfg["optLights"]?.GetValue<bool>() ?? false) { SetIniValue(lines, "DISPLAY", "lights_detail", "Low"); applied.Add("Свет Low"); }
            File.WriteAllLines(ini, lines);

            cfg["lastAppliedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            _ctx.Config.Save();
            var summary = applied.Count > 0 ? string.Join(", ", applied) : "ничего не выбрано";
            return Task.FromResult<object?>(new { ok = true, message = $"Применено: {summary} (бэкап сохранён)." });
        });

        ipc.Register("gametweaks.restoreBackup", (_, _) =>
        {
            var bak = Path.Combine(_backupDir, "poe2_production_Config.ini.bak");
            var ini = GetProductionIniPath();
            if (!File.Exists(bak))
                return Task.FromResult<object?>(new { ok = false, message = "Резервная копия ещё не создана." });

            File.Copy(bak, ini, overwrite: true);
            return Task.FromResult<object?>(new { ok = true, message = "Оригинальный poe2_production_Config.ini восстановлен." });
        });
    }

    public void RegisterHotkeys(IHotkeyRegistry hotkeys) { }

    public IReadOnlyList<TrayMenuAction> GetTrayActions() => Array.Empty<TrayMenuAction>();

    public ModuleStatusSnapshot GetStatus() => _busy
        ? new(ModuleHealthState.Active, "Патчинг...")
        : new(ModuleHealthState.Idle, "Готов");

    public void Dispose() => _opLock.Dispose();

    private void PushProgress(bool busy, int percent, string stage, string detail)
    {
        try
        {
            _ctx.UiPush.Push("gametweaks.progress", new { busy, percent, stage, detail });
        }
        catch { }
    }

    private string GetGgpkBackupFile() => Path.Combine(_backupDir, "poe2_ggpk.backup");

    private static string? ResolvePatchTarget(string gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir)) return null;
        if (File.Exists(gameDir)) return gameDir;
        if (!Directory.Exists(gameDir)) return null;

        var steamIdx = Path.Combine(gameDir, "Bundles2", "_.index.bin");
        if (File.Exists(steamIdx)) return steamIdx;

        var ggpk = Path.Combine(gameDir, "Content.ggpk");
        if (File.Exists(ggpk)) return ggpk;

        return null;
    }

    private static string? TryReadWebRoot(string gameDir)
    {
        try
        {
            if (Directory.Exists(gameDir))
                return CdnRestore.ReadWebRoot(gameDir);
        }
        catch { }
        return null;
    }

    private string GetProductionIniPath()
    {
        var poeDir = _ctx.Config.GetSection("general")["poe2Folder"]?.GetValue<string>()
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Path of Exile 2");
        return Path.Combine(poeDir, "poe2_production_Config.ini");
    }

    private static bool IsGameRunning() =>
        Process.GetProcessesByName("PathOfExileSteam").Length > 0 ||
        Process.GetProcessesByName("PathOfExile_x64Steam").Length > 0 ||
        Process.GetProcessesByName("PathOfExile").Length > 0;

    private static string? DetectPoe2InstallDir()
    {
        var candidates = new[]
        {
            @"C:\Program Files (x86)\Steam\steamapps\common\Path of Exile 2",
            @"D:\SteamLibrary\steamapps\common\Path of Exile 2",
            @"E:\SteamLibrary\steamapps\common\Path of Exile 2",
            @"F:\SteamLibrary\steamapps\common\Path of Exile 2",
            @"C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2",
            @"D:\Games\Path of Exile 2"
        };
        return candidates.FirstOrDefault(d => Directory.Exists(d) && ResolvePatchTarget(d) != null);
    }

    private static void SetIniValue(List<string> lines, string section, string key, string value)
    {
        int secIdx = lines.FindIndex(l => l.Trim().Equals($"[{section}]", StringComparison.OrdinalIgnoreCase));
        if (secIdx < 0)
        {
            lines.Add("");
            lines.Add($"[{section}]");
            lines.Add($"{key}={value}");
            return;
        }
        int endIdx = lines.FindIndex(secIdx + 1, l => l.TrimStart().StartsWith("["));
        if (endIdx < 0) endIdx = lines.Count;
        for (int i = secIdx + 1; i < endIdx; i++)
        {
            if (lines[i].TrimStart().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = $"{key}={value}";
                return;
            }
        }
        lines.Insert(secIdx + 1, $"{key}={value}");
    }
}
