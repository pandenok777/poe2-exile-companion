using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace ExileCompanion.Modules.Threat;

// Verbatim working PoE 2 memory offsets & scanner ported 1-to-1 from F:\poe2_threat_presser
public sealed class Offsets
{
    public string ProcessName { get; set; } = "PathOfExileSteam";
    public List<string> ProcessNames { get; set; } = new() { "PathOfExileSteam", "PathOfExile" };
    public string GameStatesPattern { get; set; } = "48 39 2D ?? ?? ?? ?? 0F 85 ?? ?? ?? ?? B9 ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B F8 48 89 44 24 50";
    public int PatternDisplacementIndex { get; set; } = 3;
    public int GameState_States { get; set; } = 80;
    public int GameState_StateStride { get; set; } = 16;
    public int InGameStateIndex { get; set; } = 4;
    public int InGameState_AreaInstance { get; set; } = 656;
    public int AreaInstance_LocalPlayer { get; set; } = 1512;
    public int AreaInstance_Entities { get; set; } = 1872;
    public int AreaInstance_AreaLevel { get; set; } = 204;
    public int AreaInstance_AreaHash { get; set; } = 300;
    public int StdMap_Head { get; set; } = 0;
    public int StdMap_Size { get; set; } = 8;
    public int StdMapNode_Left { get; set; } = 0;
    public int StdMapNode_Parent { get; set; } = 8;
    public int StdMapNode_Right { get; set; } = 16;
    public int StdMapNode_EntityPtr { get; set; } = 40;
    public int Entity_EntityDetailsPtr { get; set; } = 8;
    public int Entity_ComponentList { get; set; } = 16;
    public int Entity_Id { get; set; } = 136;
    public int Entity_IsValid { get; set; } = 140;
    public int EntityDetails_Name { get; set; } = 8;
    public int EntityDetails_ComponentLookUpPtr { get; set; } = 40;
    public int ComponentLookUp_NamesAndIndexes { get; set; } = 40;
    public int ComponentNameAndIndex_Stride { get; set; } = 16;
    public int Life_Health { get; set; } = 432;
    public int Life_Mana { get; set; } = 520;
    public int Vital_ReservedFlat { get; set; } = 16;
    public int Vital_ReservedPercent { get; set; } = 20;
    public int Vital_Current { get; set; } = 48;
    public int Vital_Total { get; set; } = 44;
    public int Positioned_Reaction { get; set; } = 480;
    public int Positioned_GridPos { get; set; } = 1100;
    public int Targetable_IsTargetable { get; set; } = 105;
    public int Targetable_HiddenFromPlayer { get; set; } = 115;

    // Verified live Ritual UI offsets (PoE 2 Build 333965: IGS+0x5C0 -> vec(0xE0)[i]+0x28+0xB8 -> 'X XXX дани')
    public int Ritual_UiStateOffset { get; set; } = 0x5C0;
    public int Ritual_WindowIsVisible { get; set; } = 0x28;
    public int Ritual_ItemsVectorOffset { get; set; } = 0xE0;

    // Verified live Player component offsets (PoE 2 Build 333965: +0x1B0 std::wstring Name, +0x1E0 uint XP, +0x1E4 Str/Dex/Int, +0x20C byte Level)
    public int Player_Name { get; set; } = 0x1B0;
    public int Player_Experience { get; set; } = 0x1E0;
    public int Player_Level { get; set; } = 0x20C;

    public static Offsets Load(string path)
    {
        if (!File.Exists(path)) return new Offsets();
        try
        {
            var o = JsonSerializer.Deserialize<Offsets>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new Offsets();
            if (o.ProcessNames.Count == 0 && !string.IsNullOrWhiteSpace(o.ProcessName))
                o.ProcessNames.Add(o.ProcessName);
            if (!o.ProcessNames.Contains("PathOfExile")) o.ProcessNames.Add("PathOfExile");
            return o;
        }
        catch { return new Offsets(); }
    }
}

public sealed class GameMemory : IDisposable
{
    private const int PROCESS_VM_READ = 0x0010;
    private const int PROCESS_QUERY_INFORMATION = 0x0400;

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadProcessMemory(IntPtr h, long addr, byte[] buf, int size, out int read);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern int VirtualQueryEx(IntPtr h, long addr, out MEMORY_BASIC_INFORMATION info, int len);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr h, out uint exitCode);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_BASIC_INFORMATION
    {
        public IntPtr BaseAddress, AllocationBase;
        public int AllocationProtect, __align;
        public IntPtr RegionSize;
        public int State, Protect, Type, __align2;
    }

    private readonly Offsets _o;
    private IntPtr _handle;
    private long _moduleBase;
    private int _moduleSize;
    private long _gameState;

    public GameMemory(Offsets o) { _o = o; }
    public bool Attached => _handle != IntPtr.Zero && _handle != new IntPtr(-1);
    public int ProcessId { get; private set; }
    public string Status { get; private set; } = "Ожидание PoE 2";
    public long GameStateAddress => _gameState;

    public bool IsProcessAlive() => Attached && GetExitCodeProcess(_handle, out uint code) && code == 259;

    public bool ReadBytesRaw(long addr, byte[] buf, out int read) => ReadProcessMemory(_handle, addr, buf, buf.Length, out read);
    public long ReadPtrRaw(long addr)
    {
        var b = new byte[8];
        return addr > 0x10000 && ReadProcessMemory(_handle, addr, b, 8, out int r) && r == 8 ? BitConverter.ToInt64(b, 0) : 0;
    }
    public int ReadInt32Raw(long addr)
    {
        var b = new byte[4];
        return addr > 0x10000 && ReadProcessMemory(_handle, addr, b, 4, out int r) && r == 4 ? BitConverter.ToInt32(b, 0) : 0;
    }
    public string ReadUtf16Raw(long addr, int maxChars = 64)
    {
        if (addr <= 0x10000) return "";
        var b = new byte[maxChars * 2];
        if (!ReadProcessMemory(_handle, addr, b, b.Length, out int r) || r < 2) return "";
        int end = 0;
        while (end + 1 < r && (b[end] != 0 || b[end + 1] != 0)) end += 2;
        return end > 0 ? Encoding.Unicode.GetString(b, 0, end) : "";
    }
    public string DumpRitualOffsetsCandidateReport(string? targetRewardHint = null)
    {
        Attach();
        var sb = new StringBuilder();
        sb.AppendLine($"=== ExileCompanion Ritual Offset Dump ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");
        sb.AppendLine($"PID={ProcessId} Attached={Attached} GameStatesRoot=0x{_gameState:X} Status={Status}");
        if (!Attached || _gameState == 0) return sb.ToString();

        // Properly dereference GameStates -> States[InGameStateIndex] (index 4, stride 16)!
        long inGameState = ReadPtr(_gameState + _o.GameState_States + _o.InGameStateIndex * _o.GameState_StateStride);
        long areaPtr = inGameState > 0x10000 ? ReadPtr(inGameState + _o.InGameState_AreaInstance) : 0;
        sb.AppendLine($"InGameState=0x{inGameState:X} AreaInstance=0x{areaPtr:X} (AreaOff={_o.InGameState_AreaInstance}/0x{_o.InGameState_AreaInstance:X})");
        if (inGameState <= 0x10000) return sb.ToString();

        var needles = new[] { "Дары", "дани", "Поднести", "Ritual", "Favours", "Tribute", "Defer", "Reroll", "Inventory", "Stash", "Хозяину" };
        bool IsHeapPtr(long p) => p > 0x10000000000 && p < 0x7FFFFFFFFFFF;
        bool IsAsciiOrRu(string s) => s.Length >= 3 && s.Length <= 48 && s.All(c => c >= 32 && c != 0xFFFD);

        sb.AppendLine("\n--- Scan InGameState [0x000..0x600] for UI/Ritual pointers & child vectors ---");
        var buf = new byte[0x600];
        if (ReadProcessMemory(_handle, inGameState, buf, buf.Length, out int rd) && rd >= 0x200)
        {
            for (int off = 0; off < rd - 8; off += 8)
            {
                long p = BitConverter.ToInt64(buf, off);
                if (!IsHeapPtr(p)) continue;

                var childBuf = new byte[0x180];
                if (!ReadProcessMemory(_handle, p, childBuf, childBuf.Length, out int cr) || cr < 0x80) continue;

                string hitStr = "";
                for (int co = 0; co < cr - 16; co += 8)
                {
                    long sp = BitConverter.ToInt64(childBuf, co);
                    if (IsHeapPtr(sp))
                    {
                        var st = ReadUtf16Raw(sp, 32);
                        if (IsAsciiOrRu(st) && needles.Any(n => st.Contains(n, StringComparison.OrdinalIgnoreCase)))
                        { hitStr = $"[+0x{co:X}]='{st}'"; break; }
                    }
                }

                var vecHits = new List<string>();
                for (int vo = 0x18; vo < cr - 16; vo += 8)
                {
                    long beg = BitConverter.ToInt64(childBuf, vo);
                    long end = BitConverter.ToInt64(childBuf, vo + 8);
                    long diff = end - beg;
                    if (IsHeapPtr(beg) && IsHeapPtr(end) && diff >= 8 && diff <= 250 * 8 && diff % 8 == 0)
                        vecHits.Add($"vec+0x{vo:X}({diff / 8})");
                }

                if (hitStr.Length > 0 || vecHits.Count >= 1)
                {
                    sb.AppendLine($"  IGS+0x{off:X3} ({off}) -> 0x{p:X} {hitStr} {string.Join(" ", vecHits.Take(6))}");
                }
            }
        }

        // Scan AreaInstance -> ServerData/Ritual hints
        sb.AppendLine($"\n--- AreaInstance=0x{areaPtr:X} ---");
        if (IsHeapPtr(areaPtr))
        {
            var abuf = new byte[0x900];
            if (ReadProcessMemory(_handle, areaPtr, abuf, abuf.Length, out int ar) && ar >= 0x400)
            {
                for (int off = 0; off < ar - 16; off += 8)
                {
                    long p = BitConverter.ToInt64(abuf, off);
                    if (!IsHeapPtr(p)) continue;
                    var objBuf = new byte[0x100];
                    if (!ReadProcessMemory(_handle, p, objBuf, objBuf.Length, out int or1) || or1 < 0x80) continue;
                    for (int co = 0; co < or1 - 8; co += 8)
                    {
                        long sp = BitConverter.ToInt64(objBuf, co);
                        if (!IsHeapPtr(sp)) continue;
                        var st = ReadUtf16Raw(sp, 32);
                        if (IsAsciiOrRu(st) && needles.Any(n => st.Contains(n, StringComparison.OrdinalIgnoreCase)))
                        {
                            sb.AppendLine($"  Area+0x{off:X3} ({off}) -> 0x{p:X} [+0x{co:X}]='{st}'");
                            break;
                        }
                    }
                }
            }
        }

        // Deep 3-level pointer walk on key InGameState candidates to find exact Ritual UI / Metadata/Items chains
        sb.AppendLine($"\n--- Deep Walk (depth 3) targetHint='{targetRewardHint ?? ""}' ---");
        var deepNeedlesList = new List<string> { "Metadata/Items/", "Дары", "Поднести", "дани", "Ritual", "Favours", "Tribute" };
        if (!string.IsNullOrWhiteSpace(targetRewardHint))
        {
            var raw = targetRewardHint.Trim();
            deepNeedlesList.Insert(0, raw);
            var compact = raw.Replace(" ", "").Replace("'", "").Replace("-", "");
            if (compact.Length >= 4 && !compact.Equals(raw, StringComparison.OrdinalIgnoreCase))
                deepNeedlesList.Insert(1, compact);
        }
        var deepNeedles = deepNeedlesList.ToArray();
        var visited = new HashSet<long>();
        int deepHits = 0;

        void Walk(long addr, string path, int depth)
        {
            if (depth > 3 || deepHits >= 45 || !IsHeapPtr(addr) || !visited.Add(addr)) return;
            var b = new byte[depth == 0 ? 0x180 : 0x100];
            if (!ReadProcessMemory(_handle, addr, b, b.Length, out int r) || r < 0x40) return;

            for (int off = 0; off < r - 8; off += 8)
            {
                long p = BitConverter.ToInt64(b, off);
                if (!IsHeapPtr(p)) continue;

                // Check UTF-16 string directly at p
                var st = ReadUtf16Raw(p, 56);
                if (st.Length >= 4 && st.All(c => c >= 32 && c != 0xFFFD) && deepNeedles.Any(n => st.Contains(n, StringComparison.OrdinalIgnoreCase)))
                {
                    sb.AppendLine($"  HIT {path}+0x{off:X} -> '{st}'");
                    deepHits++;
                    if (deepHits >= 45) return;
                }
                else if (depth < 2 && off >= 0x10 && off <= 0x150)
                {
                    // Also check StdVector (begin..end) elements
                    if (off + 8 <= r - 8)
                    {
                        long end = BitConverter.ToInt64(b, off + 8);
                        long diff = end - p;
                        if (IsHeapPtr(end) && diff >= 8 && diff <= 40 * 8 && diff % 8 == 0)
                        {
                            int cnt = (int)(diff / 8);
                            for (int i = 0; i < Math.Min(cnt, 16); i++)
                            {
                                long elem = ReadPtrRaw(p + i * 8);
                                if (IsHeapPtr(elem)) Walk(elem, $"{path}+vec(0x{off:X})[{i}]", depth + 1);
                            }
                            continue;
                        }
                    }
                    Walk(p, $"{path}+0x{off:X}", depth + 1);
                }
            }
        }

        foreach (int rootOff in new[] { 0x308, 0x320, 0x5C0, 0x300, 0x310, 0x338, 0x388, 0x458, 0x468 })
        {
            long rp = ReadPtrRaw(inGameState + rootOff);
            if (IsHeapPtr(rp)) Walk(rp, $"IGS+0x{rootOff:X}", 0);
        }
        sb.AppendLine($"Total deep hits: {deepHits}, visited nodes: {visited.Count}");

        // Inspect EXACT Ritual node hit: IGS+0x5C0 -> vec(0xE0)[0..20] -> inspect every child & item!
        long uiRoot = ReadPtrRaw(inGameState + 0x5C0);
        if (IsHeapPtr(uiRoot))
        {
            long vecBeg = ReadPtrRaw(uiRoot + 0xE0);
            long vecEnd = ReadPtrRaw(uiRoot + 0xE8);
            long count = (vecEnd - vecBeg) / 8;
            sb.AppendLine($"\n--- EXACT UI NODE: IGS+0x5C0=0x{uiRoot:X}, vec(0xE0) count={count} ---");
            for (int i = 0; i < Math.Min(count, 25); i++)
            {
                long child = ReadPtrRaw(vecBeg + i * 8);
                if (!IsHeapPtr(child)) continue;
                var info = new List<string>();
                // Dump visible-like byte flags near 0x100..0x180 & any strings/vectors
                var cb = new byte[0x180];
                if (!ReadProcessMemory(_handle, child, cb, cb.Length, out int cr)) continue;
                for (int o = 0; o < cr - 8; o += 8)
                {
                    long sp = BitConverter.ToInt64(cb, o);
                    if (!IsHeapPtr(sp)) continue;
                    var st = ReadUtf16Raw(sp, 36);
                    if (st.Length >= 2 && st.Length <= 36 && st.All(c => c >= 32 && c != 0xFFFD))
                        info.Add($"s+0x{o:X}='{st}'");
                    if (o == 0x28)
                    {
                        long inner = sp;
                        for (int io = 0x80; io <= 0x140; io += 8)
                        {
                            long ip = ReadPtrRaw(inner + io);
                            if (IsHeapPtr(ip))
                            {
                                var ist = ReadUtf16Raw(ip, 36);
                                if (ist.Length >= 2 && ist.Length <= 36 && ist.All(c => c >= 32 && c != 0xFFFD))
                                    info.Add($"in28+0x{io:X}='{ist}'");
                            }
                        }
                    }
                }
                // Check for nested StdVector (item grid / children)
                for (int vo = 0x18; vo < cr - 16; vo += 8)
                {
                    long b2 = BitConverter.ToInt64(cb, vo);
                    long e2 = BitConverter.ToInt64(cb, vo + 8);
                    long d2 = e2 - b2;
                    if (IsHeapPtr(b2) && IsHeapPtr(e2) && d2 >= 8 && d2 <= 200 * 8 && d2 % 8 == 0)
                        info.Add($"v+0x{vo:X}({d2 / 8})");
                }
                sb.AppendLine($"  [{i}] 0x{child:X}: {string.Join(" ", info.Take(10))}");
            }

            // Focused search inside IGS+0x5C0 for ASCII/UTF-16 "Metadata/Items" or ".dds" icon paths (depth 4)
            sb.AppendLine("\n--- Focused search inside IGS+0x5C0 for item metadata/icons ---");
            var seen2 = new HashSet<long>();
            int iconHits = 0;
            void FindItems(long node, string path, int d)
            {
                if (d > 4 || iconHits >= 40 || !IsHeapPtr(node) || !seen2.Add(node)) return;
                var nb = new byte[0x180];
                if (!ReadProcessMemory(_handle, node, nb, nb.Length, out int nr) || nr < 0x40) return;
                for (int o = 0; o < nr - 8; o += 8)
                {
                    long p = BitConverter.ToInt64(nb, o);
                    if (!IsHeapPtr(p)) continue;
                    // Check UTF-16
                    var st = ReadUtf16Raw(p, 72);
                    if (st.Length >= 8 && st.All(c => c >= 32 && c < 127) &&
                        (st.Contains("Metadata/Items", StringComparison.OrdinalIgnoreCase) || st.Contains("Art/2DItems", StringComparison.OrdinalIgnoreCase) || st.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)))
                    {
                        sb.AppendLine($"  ITEM {path}+0x{o:X} -> '{st}'");
                        iconHits++;
                        if (iconHits >= 40) return;
                        continue;
                    }
                    // Check StdVector of child UI/item pointers (count 1..30)
                    if (d < 3 && o >= 0x18 && o + 8 < nr - 8)
                    {
                        long e = BitConverter.ToInt64(nb, o + 8);
                        long diff = e - p;
                        if (IsHeapPtr(e) && diff >= 8 && diff <= 30 * 8 && diff % 8 == 0)
                        {
                            int cnt = (int)(diff / 8);
                            for (int j = 0; j < Math.Min(cnt, 20); j++)
                            {
                                long el = ReadPtrRaw(p + j * 8);
                                if (IsHeapPtr(el)) FindItems(el, $"{path}+v(0x{o:X})[{j}]", d + 1);
                            }
                            continue;
                        }
                    }
                    if (d < 2 && o >= 0x10 && o <= 0x120) FindItems(p, $"{path}+0x{o:X}", d + 1);
                }
            }
            FindItems(uiRoot, "UI", 0);
            sb.AppendLine($"Total item/icon hits: {iconHits}, visited: {seen2.Count}");
        }

        return sb.ToString();
    }

    public void Attach()
    {
        if (Attached && IsProcessAlive() && _gameState != 0) return;
        if (Attached) Dispose();

        Process? proc = null;
        foreach (var pname in _o.ProcessNames)
        {
            foreach (var p in Process.GetProcessesByName(pname))
                if (p.MainWindowHandle != IntPtr.Zero) { proc = p; break; }
            if (proc is not null) break;
        }
        if (proc is null) { Status = "Процесс PoE 2 не найден"; return; }
        try
        {
            _handle = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, proc.Id);
            if (!Attached) { Status = "OpenProcess не удался (нужны права Администратора)"; return; }
            ProcessId = proc.Id;
            var mod = proc.MainModule!;
            _moduleBase = mod.BaseAddress.ToInt64();
            _moduleSize = mod.ModuleMemorySize;
            ResolveStaticAddresses();
        }
        catch (Exception ex) { Status = "Ошибка подключения: " + ex.Message; }
    }

    private void ResolveStaticAddresses()
    {
        if (!TryParsePattern(_o.GameStatesPattern, out var bytes, out var mask))
        { Status = "Неверный паттерн GameStates в offsets.json"; return; }
        long match = ScanModule(bytes, mask);
        if (match == 0) { Status = "Сигнатура GameStates не найдена — обновите offsets.json"; return; }

        int dispIndex = _o.PatternDisplacementIndex;
        int disp = BitConverter.ToInt32(ReadBytes(match + dispIndex, 4), 0);
        long staticGameStates = match + dispIndex + 4 + disp;
        long gameStatesObj = ReadPtr(staticGameStates);
        if (!IsReadable(gameStatesObj)) { Status = "GameStates не читается"; return; }
        _gameState = gameStatesObj;
        Status = $"Подключено (PID {ProcessId})";
    }

    private static bool TryParsePattern(string pattern, out byte[] bytes, out bool[] mask)
    {
        bytes = Array.Empty<byte>(); mask = Array.Empty<bool>();
        if (string.IsNullOrWhiteSpace(pattern)) return false;
        var parts = pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bytes = new byte[parts.Length]; mask = new bool[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] is "??" or "?") { bytes[i] = 0; mask[i] = false; }
            else if (byte.TryParse(parts[i], NumberStyles.HexNumber, null, out var b)) { bytes[i] = b; mask[i] = true; }
            else return false;
        }
        return true;
    }

    private long ScanModule(byte[] pattern, bool[] mask)
    {
        const int chunk = 8 * 1024 * 1024;
        for (long off = 0; off < _moduleSize; off += chunk - pattern.Length)
        {
            int size = (int)Math.Min(chunk, _moduleSize - off);
            if (size < pattern.Length) break;
            var data = ReadBytes(_moduleBase + off, size);
            for (int i = 0; i <= data.Length - pattern.Length; i++)
            {
                bool ok = true;
                for (int j = 0; j < pattern.Length; j++)
                    if (mask[j] && data[i + j] != pattern[j]) { ok = false; break; }
                if (ok) return _moduleBase + off + i;
            }
        }
        return 0;
    }

    public bool IsReadable(long addr)
    {
        if (addr <= 0) return false;
        return VirtualQueryEx(_handle, addr, out var mbi, Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) != 0
               && mbi.State == 0x1000 && mbi.Protect != 0x01;
    }

    public byte[] ReadBytes(long addr, int size)
    {
        var buf = new byte[size];
        if (!IsReadable(addr)) return buf;
        ReadProcessMemory(_handle, addr, buf, size, out _);
        return buf;
    }

    public long ReadPtr(long addr) => BitConverter.ToInt64(ReadBytes(addr, 8), 0);
    public int ReadInt(long addr) => BitConverter.ToInt32(ReadBytes(addr, 4), 0);
    public byte ReadByte(long addr) => ReadBytes(addr, 1)[0];

    public string ReadWideString(long addr, int maxChars = 512)
    {
        var hdr = ReadBytes(addr, 32);
        int len = BitConverter.ToInt32(hdr, 16);
        int cap = BitConverter.ToInt32(hdr, 24);
        if (len <= 0 || len > maxChars) return "";
        long dataAddr = cap <= 8 ? addr + 8 : BitConverter.ToInt64(hdr, 0);
        return Encoding.Unicode.GetString(ReadBytes(dataAddr, len * 2));
    }

    public string ReadStdWString(long addr, int maxChars = 64)
    {
        var hdr = ReadBytes(addr, 32);
        int len = BitConverter.ToInt32(hdr, 16);
        int cap = BitConverter.ToInt32(hdr, 24);
        if (len <= 0 || len > maxChars || cap < len || cap > 512) return "";
        byte[] raw = cap <= 7 ? hdr[..(len * 2)] : ReadBytes(BitConverter.ToInt64(hdr, 0), len * 2);
        var s = Encoding.Unicode.GetString(raw);
        foreach (char ch in s) if (ch < 32 || ch == 0xFFFD) return "";
        return s.Trim();
    }

    public string ReadNullTerminatedUnicode(long addr, int maxChars = 128)
    {
        var raw = ReadBytes(addr, maxChars * 2);
        int end = 0;
        for (int i = 0; i + 1 < raw.Length; i += 2)
            if (raw[i] == 0 && raw[i + 1] == 0) { end = i; break; }
        return Encoding.Unicode.GetString(raw, 0, end);
    }

    public string ReadAnsi(long addr, int max = 64)
    {
        var raw = ReadBytes(addr, max);
        int end = Array.IndexOf(raw, (byte)0);
        return Encoding.UTF8.GetString(raw, 0, end < 0 ? raw.Length : end);
    }

    public Dictionary<string, long> ResolveComponents(long entity, long details)
    {
        var dict = new Dictionary<string, long>(StringComparer.Ordinal);
        long lookup = ReadPtr(details + _o.EntityDetails_ComponentLookUpPtr);
        if (!IsReadable(lookup)) return dict;
        long lb = ReadPtr(entity + _o.Entity_ComponentList), le = ReadPtr(entity + _o.Entity_ComponentList + 8);
        if (!IsReadable(lb) || le <= lb) return dict;
        int cc = (int)((le - lb) / 8);
        if (cc <= 0 || cc > 256) return dict;
        long nb = ReadPtr(lookup + _o.ComponentLookUp_NamesAndIndexes), ne = ReadPtr(lookup + _o.ComponentLookUp_NamesAndIndexes + 8);
        if (!IsReadable(nb) || ne <= nb) return dict;
        int nc = (int)((ne - nb) / _o.ComponentNameAndIndex_Stride);
        if (nc <= 0 || nc > 256) return dict;
        for (int i = 0; i < nc; i++)
        {
            long e = nb + i * _o.ComponentNameAndIndex_Stride;
            long np = ReadPtr(e);
            int idx = ReadInt(e + 8);
            if (idx < 0 || idx >= cc || !IsReadable(np)) continue;
            var nm = ReadAnsi(np, 64);
            if (!string.IsNullOrEmpty(nm)) dict[nm] = ReadPtr(lb + idx * 8);
        }
        return dict;
    }

    public void Dispose()
    {
        if (Attached) CloseHandle(_handle);
        _handle = IntPtr.Zero;
        _gameState = 0;
        ProcessId = 0;
    }
}

public sealed class PlayerVitalsResult
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public int HpCurrent { get; set; }
    public int HpTotal { get; set; }
    public double HpPercent { get; set; } = 100;
    public int ManaCurrent { get; set; }
    public int ManaTotal { get; set; }
    public double ManaPercent { get; set; } = 100;
}

public sealed class ThreatScanResult
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public int ThreatCount { get; set; }
    public int EntitiesVisited { get; set; }
    public int AreaLevel { get; set; }
    public List<string> ThreatSamples { get; } = new();
}

public sealed record WorldDropItem(uint EntityId, string MetaPath, string RuBaseName, string ArtPath, int StackSize);

public sealed record PlayerProgressResult(bool Ok, string CharacterName, int Level, uint Xp, int Str, int Dex, int Intel, string? Error = null);

public sealed class ThreatScanner
{
    private readonly Offsets _o;
    private readonly GameMemory _m;
    private int _cachedWorldItemEntOffset = -1;
    private static readonly string[] IgnoredPathTokens =
    {
        "Daemon", "Totem", "Trap", "Mine", "Pet", "NPC", "Doodad",
        "Companion", "RaisedZombie", "RaisedSkeleton", "Summoned"
    };

    public ThreatScanner(Offsets o, GameMemory m) { _o = o; _m = m; }

    private long GetAreaInstance(out string? error)
    {
        error = null;
        if (!_m.Attached) { error = _m.Status; return 0; }
        if (_m.GameStateAddress == 0) { error = "GameStates не найден"; return 0; }
        long inGameState = _m.ReadPtr(_m.GameStateAddress + _o.GameState_States + _o.InGameStateIndex * _o.GameState_StateStride);
        if (!_m.IsReadable(inGameState)) { error = "Не в игре"; return 0; }
        long area = _m.ReadPtr(inGameState + _o.InGameState_AreaInstance);
        if (!_m.IsReadable(area)) { error = "Локация не загружена"; return 0; }
        return area;
    }

    public PlayerVitalsResult ReadPlayerVitals()
    {
        var r = new PlayerVitalsResult();
        long area = GetAreaInstance(out var err);
        if (area == 0) { r.Error = err; return r; }
        long player = _m.ReadPtr(area + _o.AreaInstance_LocalPlayer);
        if (!_m.IsReadable(player)) { r.Error = "Персонаж не найден"; return r; }
        long details = _m.ReadPtr(player + _o.Entity_EntityDetailsPtr);
        if (!_m.IsReadable(details)) { r.Error = "EntityDetails недоступен"; return r; }
        var comps = ResolveComponents(player, details);
        if (!comps.TryGetValue("Life", out long life) || !_m.IsReadable(life)) { r.Error = "Компонент Life не найден"; return r; }

        ReadVital(life + _o.Life_Health, out int hpCur, out int hpTot, out double hpPct);
        ReadVital(life + _o.Life_Mana, out int mpCur, out int mpTot, out double mpPct);
        r.HpCurrent = hpCur; r.HpTotal = hpTot; r.HpPercent = hpPct;
        r.ManaCurrent = mpCur; r.ManaTotal = mpTot; r.ManaPercent = mpPct;
        r.Ok = hpTot > 0;
        return r;
    }

    public PlayerProgressResult ReadPlayerProgress()
    {
        long area = GetAreaInstance(out var err);
        if (area == 0) return new PlayerProgressResult(false, "", 0, 0, 0, 0, 0, err);
        long player = _m.ReadPtr(area + _o.AreaInstance_LocalPlayer);
        if (!_m.IsReadable(player)) return new PlayerProgressResult(false, "", 0, 0, 0, 0, 0, "Персонаж не найден");
        long details = _m.ReadPtr(player + _o.Entity_EntityDetailsPtr);
        if (!_m.IsReadable(details)) return new PlayerProgressResult(false, "", 0, 0, 0, 0, 0, "EntityDetails недоступен");
        var comps = ResolveComponents(player, details);
        if (!comps.TryGetValue("Player", out long pComp) || !_m.IsReadable(pComp))
            return new PlayerProgressResult(false, "", 0, 0, 0, 0, 0, "Компонент Player не найден");

        string name = _m.ReadStdWString(pComp + _o.Player_Name, 48);
        uint xp = unchecked((uint)_m.ReadInt(pComp + _o.Player_Experience));
        int str = _m.ReadInt(pComp + _o.Player_Experience + 4);
        int dex = _m.ReadInt(pComp + _o.Player_Experience + 8);
        int intel = _m.ReadInt(pComp + _o.Player_Experience + 12);
        int lvl = _m.ReadByte(pComp + _o.Player_Level);
        if (lvl < 1 || lvl > 100)
            return new PlayerProgressResult(false, name, lvl, xp, str, dex, intel, $"Неожиданный уровень ({lvl})");
        return new PlayerProgressResult(true, name, lvl, xp, str, dex, intel);
    }

    private void ReadVital(long addr, out int current, out int total, out double percent)
    {
        current = _m.ReadInt(addr + _o.Vital_Current);
        total = _m.ReadInt(addr + _o.Vital_Total);
        int resFlat = _m.ReadInt(addr + _o.Vital_ReservedFlat);
        int resPct = _m.ReadInt(addr + _o.Vital_ReservedPercent);
        int unreserved = total - ((int)Math.Ceiling(resPct / 10000.0 * total) + resFlat);
        int denom = unreserved > 0 ? unreserved : total;
        percent = denom > 0 ? Math.Clamp(current * 100.0 / denom, 0.0, 100.0) : 100.0;
    }

    public ThreatScanResult Scan(double threatRadiusMeters = 0)
    {
        var r = new ThreatScanResult();
        long area = GetAreaInstance(out var err);
        if (area == 0) { r.Error = err; return r; }
        double radiusGrid = Math.Max(0, threatRadiusMeters) * 10.0;
        int playerX = 0, playerY = 0;
        if (radiusGrid > 0)
        {
            long player = _m.ReadPtr(area + _o.AreaInstance_LocalPlayer);
            if (!_m.IsReadable(player)) return r;
            var comps = ResolveComponents(player, _m.ReadPtr(player + _o.Entity_EntityDetailsPtr));
            if (!comps.TryGetValue("Positioned", out long pp) || !_m.IsReadable(pp)) return r;
            playerX = _m.ReadInt(pp + _o.Positioned_GridPos);
            playerY = _m.ReadInt(pp + _o.Positioned_GridPos + 4);
        }

        long headNode = _m.ReadPtr(area + _o.AreaInstance_Entities + _o.StdMap_Head);
        if (!_m.IsReadable(headNode)) return r;
        long rootNode = _m.ReadPtr(headNode + _o.StdMapNode_Parent);
        r.AreaLevel = _m.ReadInt(area + _o.AreaInstance_AreaLevel);

        var entityPtrs = new List<long>();
        CollectNodes(rootNode, entityPtrs, new HashSet<long>(), new HashSet<long>(), 0);
        r.EntitiesVisited = entityPtrs.Count;

        var mobIds = new HashSet<uint>();
        foreach (var ent in entityPtrs) CheckThreat(ent, r, mobIds, playerX, playerY, radiusGrid);
        r.Ok = true;
        return r;
    }

    public (bool Ok, uint AreaHash, int AreaLevel, List<WorldDropItem> Items, string Note) ScanWorldItems()
    {
        var list = new List<WorldDropItem>();
        long area = GetAreaInstance(out var err);
        if (area == 0) return (false, 0, 0, list, err ?? "no area");

        uint areaHash = unchecked((uint)_m.ReadInt(area + _o.AreaInstance_AreaHash));
        int areaLevel = _m.ReadInt(area + _o.AreaInstance_AreaLevel);
        long headNode = _m.ReadPtr(area + _o.AreaInstance_Entities + _o.StdMap_Head);
        if (!_m.IsReadable(headNode)) return (false, areaHash, areaLevel, list, "AwakeEntities head unreadable");
        long rootNode = _m.ReadPtr(headNode + _o.StdMapNode_Parent);

        var entityPtrs = new List<long>();
        CollectNodes(rootNode, entityPtrs, new HashSet<long>(), new HashSet<long>(), 0);

        int worldItemEntities = 0;
        foreach (var ent in entityPtrs)
        {
            try
            {
                if ((_m.ReadByte(ent + _o.Entity_IsValid) & 0x01) != 0) continue;
                long details = _m.ReadPtr(ent + _o.Entity_EntityDetailsPtr);
                if (!_m.IsReadable(details)) continue;
                string path = _m.ReadWideString(details + _o.EntityDetails_Name);
                if (!path.Contains("WorldItem", StringComparison.OrdinalIgnoreCase)) continue;
                worldItemEntities++;

                uint entityId = unchecked((uint)_m.ReadInt(ent + _o.Entity_Id));
                if (entityId == 0) continue;

                var comps = ResolveComponents(ent, details);
                if (!comps.TryGetValue("WorldItem", out long wiComp) || !_m.IsReadable(wiComp)) continue;

                long itemEnt = 0;
                string itemMeta = "";
                if (_cachedWorldItemEntOffset >= 0)
                {
                    long cand = _m.ReadPtr(wiComp + _cachedWorldItemEntOffset);
                    if (TryReadItemMeta(cand, out itemMeta)) itemEnt = cand;
                }
                if (itemEnt == 0)
                {
                    for (int off = 0x18; off <= 0x60; off += 8)
                    {
                        long cand = _m.ReadPtr(wiComp + off);
                        if (TryReadItemMeta(cand, out itemMeta))
                        {
                            itemEnt = cand;
                            _cachedWorldItemEntOffset = off;
                            break;
                        }
                    }
                }
                if (itemEnt == 0) continue;

                long itemDet = _m.ReadPtr(itemEnt + _o.Entity_EntityDetailsPtr);
                var itemComps = _m.IsReadable(itemDet) ? ResolveComponents(itemEnt, itemDet) : new Dictionary<string, long>();

                string ruName = "";
                if (itemComps.TryGetValue("Base", out long baseComp) && _m.IsReadable(baseComp))
                {
                    long baseInfo = _m.ReadPtr(baseComp + 0x10);
                    if (_m.IsReadable(baseInfo))
                    {
                        long namePtr = _m.ReadPtr(baseInfo + 0x30);
                        if (_m.IsReadable(namePtr)) ruName = _m.ReadUtf16Raw(namePtr, 64).Trim();
                    }
                }

                string artPath = "";
                if (itemComps.TryGetValue("RenderItem", out long renderComp) && _m.IsReadable(renderComp))
                {
                    for (int off = 0x18; off <= 0x50; off += 8)
                    {
                        long p = _m.ReadPtr(renderComp + off);
                        if (!_m.IsReadable(p)) continue;
                        var s = _m.ReadUtf16Raw(p, 128);
                        if (s.StartsWith("Art/2DItems/", StringComparison.OrdinalIgnoreCase) ||
                            s.StartsWith("Art\\2DItems\\", StringComparison.OrdinalIgnoreCase))
                        {
                            artPath = s;
                            break;
                        }
                    }
                }

                int stackSize = 1;
                if (itemComps.TryGetValue("Stack", out long stackComp) && _m.IsReadable(stackComp))
                {
                    int sz = _m.ReadInt(stackComp + 0x18);
                    if (sz >= 1 && sz <= 500000) stackSize = sz;
                }

                list.Add(new WorldDropItem(entityId, itemMeta, ruName, artPath, stackSize));
            }
            catch { }
        }

        return (true, areaHash, areaLevel, list, $"WorldItems: {worldItemEntities}, распознано: {list.Count}");
    }

    private bool TryReadItemMeta(long ent, out string meta)
    {
        meta = "";
        if (!_m.IsReadable(ent)) return false;
        long det = _m.ReadPtr(ent + _o.Entity_EntityDetailsPtr);
        if (!_m.IsReadable(det)) return false;
        var p = _m.ReadWideString(det + _o.EntityDetails_Name);
        if (p.StartsWith("Metadata/Items/", StringComparison.OrdinalIgnoreCase))
        {
            meta = p;
            return true;
        }
        return false;
    }

    private void CollectNodes(long node, List<long> outList, HashSet<long> seen, HashSet<long> visited, int depth)
    {
        if (node <= 0 || depth > 4096 || !_m.IsReadable(node) || !visited.Add(node)) return;
        if (_m.ReadByte(node + 25) != 0) return;
        CollectNodes(_m.ReadPtr(node + _o.StdMapNode_Left), outList, seen, visited, depth + 1);
        long ent = _m.ReadPtr(node + _o.StdMapNode_EntityPtr);
        if (ent > 0 && outList.Count < 20000 && seen.Add(ent)) outList.Add(ent);
        CollectNodes(_m.ReadPtr(node + _o.StdMapNode_Right), outList, seen, visited, depth + 1);
    }

    private void CheckThreat(long ent, ThreatScanResult res, HashSet<uint> mobIds, int px, int py, double radiusGrid)
    {
        try
        {
            if ((_m.ReadByte(ent + _o.Entity_IsValid) & 0x01) != 0) return;
            long details = _m.ReadPtr(ent + _o.Entity_EntityDetailsPtr);
            if (!_m.IsReadable(details)) return;
            string path = _m.ReadWideString(details + _o.EntityDetails_Name);
            if (!path.StartsWith("Metadata/Monsters/", StringComparison.OrdinalIgnoreCase)) return;
            foreach (var tok in IgnoredPathTokens) if (path.Contains(tok, StringComparison.OrdinalIgnoreCase)) return;

            var comps = ResolveComponents(ent, details);
            if (!comps.ContainsKey("Monster") || comps.ContainsKey("Player") || comps.ContainsKey("NPC")) return;
            if (!comps.TryGetValue("Life", out long life) || !_m.IsReadable(life)) return;
            if (_m.ReadInt(life + _o.Life_Health + _o.Vital_Current) <= 0) return;

            if (comps.TryGetValue("Positioned", out long pos) && _m.IsReadable(pos))
            {
                if ((_m.ReadByte(pos + _o.Positioned_Reaction) & 0x7F) == 1) return;
                if (radiusGrid > 0)
                {
                    double dx = _m.ReadInt(pos + _o.Positioned_GridPos) - px;
                    double dy = _m.ReadInt(pos + _o.Positioned_GridPos + 4) - py;
                    if (dx * dx + dy * dy > radiusGrid * radiusGrid) return;
                }
            }
            else if (radiusGrid > 0) return;

            if (comps.TryGetValue("Targetable", out long targ) && _m.IsReadable(targ))
                if (_m.ReadByte(targ + _o.Targetable_IsTargetable) == 0 || _m.ReadByte(targ + _o.Targetable_HiddenFromPlayer) != 0) return;

            if (comps.TryGetValue("Buffs", out long buffs) && _m.IsReadable(buffs) && HasFriendlyCompanionBuff(buffs)) return;
            if (!mobIds.Add((uint)_m.ReadInt(ent + _o.Entity_Id))) return;

            res.ThreatCount++;
            if (res.ThreatSamples.Count < 5) res.ThreatSamples.Add(path[(path.LastIndexOf('/') + 1)..]);
        }
        catch { }
    }

    private bool HasFriendlyCompanionBuff(long comp)
    {
        long begin = _m.ReadPtr(comp + 0x160), end = _m.ReadPtr(comp + 0x168);
        if (!_m.IsReadable(begin) || end <= begin) return false;
        int count = (int)((end - begin) / 8);
        if (count <= 0 || count > 256) return false;
        for (int i = 0; i < count; i++)
        {
            long p = _m.ReadPtr(begin + i * 8);
            long def = _m.IsReadable(p) ? _m.ReadPtr(p + 8) : 0;
            long np = _m.IsReadable(def) ? _m.ReadPtr(def) : 0;
            if (!_m.IsReadable(np)) continue;
            var nm = _m.ReadNullTerminatedUnicode(np, 64);
            if (nm.Equals("beast_companion", StringComparison.OrdinalIgnoreCase) || nm.Equals("minion_buff", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public Dictionary<string, long> ResolveComponents(long entity, long details)
    {
        var dict = new Dictionary<string, long>(StringComparer.Ordinal);
        long lookup = _m.ReadPtr(details + _o.EntityDetails_ComponentLookUpPtr);
        if (!_m.IsReadable(lookup)) return dict;
        long lb = _m.ReadPtr(entity + _o.Entity_ComponentList), le = _m.ReadPtr(entity + _o.Entity_ComponentList + 8);
        if (!_m.IsReadable(lb) || le <= lb) return dict;
        int cc = (int)((le - lb) / 8);
        if (cc <= 0 || cc > 256) return dict;
        long nb = _m.ReadPtr(lookup + _o.ComponentLookUp_NamesAndIndexes), ne = _m.ReadPtr(lookup + _o.ComponentLookUp_NamesAndIndexes + 8);
        if (!_m.IsReadable(nb) || ne <= nb) return dict;
        int nc = (int)((ne - nb) / _o.ComponentNameAndIndex_Stride);
        if (nc <= 0 || nc > 256) return dict;
        for (int i = 0; i < nc; i++)
        {
            long e = nb + i * _o.ComponentNameAndIndex_Stride;
            long np = _m.ReadPtr(e);
            int idx = _m.ReadInt(e + 8);
            if (idx < 0 || idx >= cc || !_m.IsReadable(np)) continue;
            var nm = _m.ReadAnsi(np, 64);
            if (!string.IsNullOrEmpty(nm)) dict[nm] = _m.ReadPtr(lb + idx * 8);
        }
        return dict;
    }
}
