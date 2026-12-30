// GpuTune: keeps Radeon manual tuning (power limit, voltage offset, fan curve, zero RPM) in place.
// Uses AMD ADLX (amdadlx64.dll from the driver). Vtable indexes are taken from ADLX SDK v1.5 (1.5.0.124).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

class Profile
{
    public int Power, Voltage;
    public bool ZeroRpm;
    public List<int[]> Fan = new List<int[]>(); // {temperature, speed %}

    public string FanText() { return string.Join(", ", Fan.Select(p => p[0] + ":" + p[1]).ToArray()); }

    public string Describe()
    {
        return "Лимит мощности: " + Power + " %\r\nСмещение напряжения: " + Voltage + " мВ\r\nНулевые обороты: "
            + (ZeroRpm ? "вкл" : "выкл") + "\r\nКривая (°C:%): " + FanText();
    }

    public List<string> Diff(Profile o)
    {
        var d = new List<string>();
        if (Power != o.Power) d.Add("power " + o.Power + " -> " + Power);
        if (Voltage != o.Voltage) d.Add("voltage " + o.Voltage + " -> " + Voltage);
        if (ZeroRpm != o.ZeroRpm) d.Add("zerorpm " + o.ZeroRpm + " -> " + ZeroRpm);
        if (FanText() != o.FanText()) d.Add("fan [" + o.FanText() + "] -> [" + FanText() + "]");
        return d;
    }

    public void Save(string path)
    {
        File.WriteAllText(path, "power=" + Power + "\r\nvoltage=" + Voltage + "\r\nzerorpm=" + (ZeroRpm ? 1 : 0)
            + "\r\nfan=" + FanText() + "\r\n", new UTF8Encoding(false));
    }

    public static Profile Load(string path)
    {
        var kv = new Dictionary<string, string>();
        foreach (var line in File.ReadAllLines(path))
        {
            int i = line.IndexOf('=');
            if (i > 0 && !line.TrimStart().StartsWith("#")) kv[line.Substring(0, i).Trim().ToLowerInvariant()] = line.Substring(i + 1).Trim();
        }
        var p = new Profile { Power = int.Parse(kv["power"]), Voltage = int.Parse(kv["voltage"]), ZeroRpm = kv["zerorpm"] == "1" };
        foreach (var s in kv["fan"].Split(','))
        {
            var a = s.Split(':');
            p.Fan.Add(new[] { int.Parse(a[0].Trim()), int.Parse(a[1].Trim()) });
        }
        return p;
    }
}

class Gpu : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct Range { public int Min, Max, Step; }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryEx(string f, IntPtr h, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr h, string n);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnVer(out ulong v);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnInit(ulong v, out IntPtr sys);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FnTerm();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnRelease(IntPtr t);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnQuery(IntPtr t, [MarshalAs(UnmanagedType.LPWStr)] string iid, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnOutPtr(IntPtr t, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnGpuOutPtr(IntPtr t, IntPtr gpu, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnGpuOutBool(IntPtr t, IntPtr gpu, out byte o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint FnSize(IntPtr t);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnAt(IntPtr t, uint i, out IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnOutInt(IntPtr t, out int o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnSetInt(IntPtr t, int v);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnOutBool(IntPtr t, out byte o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnSetBool(IntPtr t, byte v);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnOutRange(IntPtr t, out Range r);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnOutRange2(IntPtr t, out Range a, out Range b);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnValid(IntPtr t, IntPtr list, out int err);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FnSetPtr(IntPtr t, IntPtr p);

    static T Vt<T>(IntPtr obj, int index) where T : class
    {
        IntPtr fn = Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), index * IntPtr.Size);
        return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
    }

    static void Ok(int r, string what) { if (r != 0) throw new Exception(what + ": ADLX error " + r); }

    readonly List<IntPtr> owned = new List<IntPtr>();
    IntPtr Own(IntPtr p, string what) { if (p == IntPtr.Zero) throw new Exception(what + ": null"); owned.Add(p); return p; }

    FnTerm term;
    IntPtr tuning, gpu, gfx, pwr, fan;
    public string Name, Version;

    public Gpu(string nameMatch)
    {
        const uint SYSTEM32 = 0x800;
        IntPtr dll = LoadLibraryEx("amdadlx64.dll", IntPtr.Zero, SYSTEM32);
        if (dll == IntPtr.Zero) throw new Exception("amdadlx64.dll не найдена");
        ulong ver;
        Ok(((FnVer)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll, "ADLXQueryFullVersion"), typeof(FnVer)))(out ver), "QueryFullVersion");
        Version = (ver >> 48) + "." + ((ver >> 32) & 0xffff) + "." + ((ver >> 16) & 0xffff) + "." + (ver & 0xffff);
        // A new major version may have a different layout: refuse instead of calling the wrong function.
        if ((ver >> 48) != 1) throw new Exception("Неподдерживаемая версия ADLX " + Version + ": утилиту надо обновить");
        IntPtr sys;
        Ok(((FnInit)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll, "ADLXInitialize"), typeof(FnInit)))(ver, out sys), "Initialize");
        term = (FnTerm)Marshal.GetDelegateForFunctionPointer(GetProcAddress(dll, "ADLXTerminate"), typeof(FnTerm));
        try { Open(sys, nameMatch); } catch { Dispose(); throw; }
    }

    void Open(IntPtr sys, string nameMatch)
    {
        IntPtr p, list;
        Ok(Vt<FnOutPtr>(sys, 1)(sys, out list), "GetGPUs"); Own(list, "GetGPUs");
        uint n = Vt<FnSize>(list, 3)(list);
        for (uint i = 0; i < n && gpu == IntPtr.Zero; i++)
        {
            Ok(Vt<FnAt>(list, 11)(list, i, out p), "GPU At"); Own(p, "GPU");
            IntPtr s; Ok(Vt<FnOutPtr>(p, 7)(p, out s), "GPU Name");
            string name = Marshal.PtrToStringAnsi(s);
            if (name.IndexOf(nameMatch, StringComparison.OrdinalIgnoreCase) >= 0) { gpu = p; Name = name; }
        }
        if (gpu == IntPtr.Zero) throw new Exception("Видеокарта " + nameMatch + " не найдена");
        Ok(Vt<FnOutPtr>(sys, 8)(sys, out tuning), "GetGPUTuningServices"); Own(tuning, "Tuning");
        gfx = Sub(14, "IADLXManualGraphicsTuning2");
        fan = Sub(16, "IADLXManualFanTuning");
        pwr = Sub(17, "IADLXManualPowerTuning");
    }

    IntPtr Sub(int index, string iid)
    {
        IntPtr b, o;
        Ok(Vt<FnGpuOutPtr>(tuning, index)(tuning, gpu, out b), "Get " + iid); Own(b, iid);
        Ok(Vt<FnQuery>(b, 2)(b, iid, out o), "Query " + iid);
        return Own(o, iid);
    }

    public bool IsFactory() { byte b; Ok(Vt<FnGpuOutBool>(tuning, 4)(tuning, gpu, out b), "IsAtFactory"); return b != 0; }

    int GetInt(IntPtr o, int idx, string w) { int v; Ok(Vt<FnOutInt>(o, idx)(o, out v), w); return v; }
    Range GetRange(IntPtr o, int idx, string w) { Range r; Ok(Vt<FnOutRange>(o, idx)(o, out r), w); return r; }

    List<IntPtr> States(out IntPtr list)
    {
        Ok(Vt<FnOutPtr>(fan, 4)(fan, out list), "GetFanTuningStates"); Own(list, "Fan states");
        var r = new List<IntPtr>();
        uint n = Vt<FnSize>(list, 3)(list);
        for (uint i = 0; i < n; i++) { IntPtr s; Ok(Vt<FnAt>(list, 11)(list, i, out s), "Fan At"); r.Add(Own(s, "Fan state")); }
        return r;
    }

    public Profile Read()
    {
        var p = new Profile { Power = GetInt(pwr, 4, "GetPowerLimit"), Voltage = GetInt(gfx, 10, "GetGPUVoltage") };
        byte z; Ok(Vt<FnOutBool>(fan, 9)(fan, out z), "GetZeroRPM"); p.ZeroRpm = z != 0;
        IntPtr list;
        foreach (var s in States(out list)) p.Fan.Add(new[] { GetInt(s, 5, "GetTemperature"), GetInt(s, 3, "GetFanSpeed") });
        return p;
    }

    public string Ranges()
    {
        Range a = GetRange(pwr, 3, "PowerRange"), b = GetRange(gfx, 9, "VoltageRange"), c, d;
        Ok(Vt<FnOutRange2>(fan, 3)(fan, out c, out d), "FanRanges");
        return string.Format("power {0}..{1}, voltage {2}..{3}, fan {4}..{5} %, temp {6}..{7}", a.Min, a.Max, b.Min, b.Max, c.Min, c.Max, d.Min, d.Max);
    }

    static void Check(int v, Range r, string w) { if (v < r.Min || v > r.Max) throw new Exception(w + "=" + v + " вне диапазона " + r.Min + ".." + r.Max); }

    // Everything is validated before the first write; only values that differ are written.
    public void Apply(Profile want)
    {
        Profile cur = Read();
        Check(want.Power, GetRange(pwr, 3, "PowerRange"), "power");
        Check(want.Voltage, GetRange(gfx, 9, "VoltageRange"), "voltage");
        Range sr, tr;
        Ok(Vt<FnOutRange2>(fan, 3)(fan, out sr, out tr), "FanRanges");
        foreach (var f in want.Fan) { Check(f[0], tr, "fan temp"); Check(f[1], sr, "fan speed"); }
        if (want.Fan.Count != cur.Fan.Count) throw new Exception("В кривой должно быть точек: " + cur.Fan.Count);

        if (cur.FanText() != want.FanText())
        {
            IntPtr list; var st = States(out list);
            for (int i = 0; i < st.Count; i++)
            {
                Ok(Vt<FnSetInt>(st[i], 6)(st[i], want.Fan[i][0]), "SetTemperature");
                Ok(Vt<FnSetInt>(st[i], 4)(st[i], want.Fan[i][1]), "SetFanSpeed");
            }
            int err; Ok(Vt<FnValid>(fan, 6)(fan, list, out err), "Кривая не принята драйвером");
            Ok(Vt<FnSetPtr>(fan, 7)(fan, list), "SetFanTuningStates");
        }
        if (cur.ZeroRpm != want.ZeroRpm) Ok(Vt<FnSetBool>(fan, 10)(fan, (byte)(want.ZeroRpm ? 1 : 0)), "SetZeroRPM");
        if (cur.Power != want.Power) Ok(Vt<FnSetInt>(pwr, 5)(pwr, want.Power), "SetPowerLimit");
        if (cur.Voltage != want.Voltage) Ok(Vt<FnSetInt>(gfx, 11)(gfx, want.Voltage), "SetGPUVoltage");
    }

    public void Dispose()
    {
        for (int i = owned.Count - 1; i >= 0; i--) Vt<FnRelease>(owned[i], 1)(owned[i]);
        owned.Clear();
        if (term != null) { term(); term = null; }
    }
}

static class Program
{
    const string Card = "9070 XT";
    static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string Cfg = Path.Combine(Dir, "profile.ini");
    static readonly string LogFile = Path.Combine(Dir, "GpuTune.log");

    static void Log(string s)
    {
        string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + s;
        try { File.AppendAllText(LogFile, line + "\r\n", Encoding.UTF8); } catch { }
        Console.WriteLine(line);
    }

    // Returns true if the saved profile is in effect afterwards.
    static bool ApplyOnce(string reason)
    {
        Profile want = Profile.Load(Cfg);
        using (var g = new Gpu(Card))
        {
            var diff = want.Diff(g.Read());
            if (diff.Count == 0) return true;
            Log(reason + ": настройки слетели (" + string.Join("; ", diff.ToArray()) + "), factory=" + g.IsFactory());
            g.Apply(want);
            var left = want.Diff(g.Read());
            Log(left.Count == 0 ? "восстановлено" : "НЕ применилось: " + string.Join("; ", left.ToArray()));
            return left.Count == 0;
        }
    }

    // ADLX crashes when initialized twice in one process, so each check runs in its own process.
    static bool ApplyInChild(string reason)
    {
        var i = new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, "apply \"" + reason + "\"") { UseShellExecute = false };
        using (var p = System.Diagnostics.Process.Start(i))
        {
            if (!p.WaitForExit(30000)) { p.Kill(); Log("ошибка: проверка зависла"); return false; }
            if (p.ExitCode != 0 && p.ExitCode != 1) Log("ошибка: код " + p.ExitCode);
            return p.ExitCode == 0;
        }
    }

    // Logon mode: AMD software loads its own settings with a delay, so check several times, then exit.
    static int Startup(string waits)
    {
        bool ok = false;
        foreach (string wait in waits.Split(','))
        {
            Thread.Sleep(int.Parse(wait) * 1000);
            ok = ApplyInChild("вход в систему");
        }
        Log(ok ? "проверка при входе: профиль активен" : "проверка при входе: профиль НЕ активен");
        return ok ? 0 : 1;
    }

    static int Dialog()
    {
        string text; Profile cur;
        using (var g = new Gpu(Card)) { cur = g.Read(); text = g.Name + "\r\n\r\nСЕЙЧАС\r\n" + cur.Describe(); }
        if (!File.Exists(Cfg))
        {
            if (MessageBox.Show(text + "\r\n\r\nСохранить как постоянный профиль?", "GpuTune", MessageBoxButtons.YesNo) == DialogResult.Yes) cur.Save(Cfg);
            return 0;
        }
        text += "\r\n\r\nСОХРАНЕНО\r\n" + Profile.Load(Cfg).Describe()
            + "\r\n\r\nДа: применить сохранённый профиль\r\nНет: запомнить текущие настройки как новый профиль\r\nОтмена: ничего не менять";
        var r = MessageBox.Show(text, "GpuTune", MessageBoxButtons.YesNoCancel);
        if (r == DialogResult.Yes) MessageBox.Show(ApplyInChild("вручную") ? "Профиль активен" : "Не применилось, см. GpuTune.log", "GpuTune");
        if (r == DialogResult.No) { cur.Save(Cfg); Log("профиль сохранён: " + cur.Describe().Replace("\r\n", "; ")); }
        return 0;
    }

    [STAThread]
    static int Main(string[] a)
    {
        string cmd = a.Length > 0 ? a[0].ToLowerInvariant() : "";
        bool first;
        using (new Mutex(true, "Local\\GpuTune-" + (cmd == "" ? "dialog" : cmd), out first))
        {
            if (!first) return 2;
            try
            {
                switch (cmd)
                {
                    case "status":
                        using (var g = new Gpu(Card))
                            Console.WriteLine(g.Name + "\r\nADLX " + g.Version + "\r\nfactory=" + g.IsFactory() + "\r\n" + g.Ranges() + "\r\n" + g.Read().Describe());
                        return 0;
                    case "save":
                        using (var g = new Gpu(Card)) g.Read().Save(Cfg);
                        return 0;
                    case "apply": return ApplyOnce(a.Length > 1 ? a[1] : "вручную") ? 0 : 1;
                    case "startup": return Startup(a.Length > 1 ? a[1] : "20,40,60,120");
                    default: return Dialog();
                }
            }
            catch (Exception e)
            {
                Log("ошибка: " + e.Message);
                if (cmd == "") MessageBox.Show(e.Message, "GpuTune");
                return 1;
            }
        }
    }
}
