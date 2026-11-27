// ChromiumTsfPatch: in-memory patch for the Chromium TSF hang after an RDP session switch
// (https://issues.chromium.org/issues/328859185).
//
// Chromium's TSFTextStore::RequestLock (ui/base/ime/win/tsf_text_store.cc) has an early return
//     if (text_input_client_->GetTextInputType() == ui::TEXT_INPUT_TYPE_NONE) return E_FAIL;
// When a TSF read/write lock request hits it (it does right after an RDP connection restarts
// ctfmon.exe while no editable element has focus), TSF never asks for a read/write lock again
// and the window stops receiving keyboard and mouse input.
//
// This tool turns the conditional jump of that check into NOPs in RUNNING processes only.
// Nothing on disk is modified; restarting an app undoes the patch, so a small background
// watcher re-applies it to newly started Chromium-based apps (Chrome, VS Code, Electron apps).
//
//   ChromiumTsfPatch.exe               management window (status, log, install / uninstall / start / stop)
//   ChromiumTsfPatch.exe /install      install for the current user and start (no admin needed)
//   ChromiumTsfPatch.exe /uninstall    stop and remove
//   ChromiumTsfPatch.exe /start        start the background watcher
//   ChromiumTsfPatch.exe /stop         stop it
//   ChromiumTsfPatch.exe /run          the background watcher itself (no window)
//
// This file: locating and applying the patch. App.cs: setup, watcher loop and the window.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;

static class Native
{
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, int size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, int size, out IntPtr written);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool VirtualProtectEx(IntPtr h, IntPtr addr, UIntPtr size, uint prot, out uint old);
    [DllImport("kernel32.dll")] public static extern bool FlushInstructionCache(IntPtr h, IntPtr addr, UIntPtr size);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}

enum PatchState { Patched, AlreadyPatched, NotPatched, Error }

class Site
{
    public bool Found;
    public long Rva;
    public int Len;
    public byte[] Orig;
    public byte[] Context;
    public int Before;
}

static class Patcher
{
    const int CHUNK = 4 * 1024 * 1024;
    const int OVERLAP = 128;
    const int CONTEXT_BEFORE = 12;
    const int SEARCH_WINDOW = 56;

    // mov edi,80004005h ; cmp byte ptr [rsi+28h],0     (E_FAIL preset + is_empty_text_store_ check)
    static readonly byte[] Anchor = { 0xBF, 0x05, 0x40, 0x00, 0x80, 0x80, 0x7E, 0x28, 0x00 };
    // cmp qword ptr [rsi+30h],0                         (text_store_acp_sink_ check that follows)
    static readonly byte[] Tail = { 0x48, 0x83, 0x7E, 0x30, 0x00 };

    static readonly Dictionary<string, Site> cache = new Dictionary<string, Site>();

    static bool At(byte[] d, int i, byte[] p, int limit)
    {
        if (i < 0 || i + p.Length > limit) return false;
        for (int k = 0; k < p.Length; k++) if (d[i + k] != p[k]) return false;
        return true;
    }

    // Locates "test eax,eax ; je ..." of the TEXT_INPUT_TYPE_NONE check in a module file.
    // Found only if the pattern matches exactly once in a 64-bit PE.
    public static Site Find(string path)
    {
        FileInfo fi = new FileInfo(path);
        string key = path.ToLowerInvariant() + "|" + fi.LastWriteTimeUtc.Ticks + "|" + fi.Length;
        Site s;
        lock (cache) { if (cache.TryGetValue(key, out s)) return s; }
        s = new Site();
        try
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan))
            {
                byte[] hdr = new byte[8192];
                int hn = fs.Read(hdr, 0, hdr.Length);
                int pe = BitConverter.ToInt32(hdr, 0x3C);
                bool x64 = hn > pe + 24 && pe > 0 && hdr[pe] == 'P' && hdr[pe + 1] == 'E' && BitConverter.ToUInt16(hdr, pe + 4) == 0x8664;
                if (x64)
                {
                    long hitOffset = -1; int hitLen = 0, hits = 0; byte[] hitContext = null;
                    byte[] buf = new byte[CHUNK + OVERLAP];
                    for (long pos = 0; pos < fi.Length; pos += CHUNK)
                    {
                        fs.Position = pos;
                        int n = 0, r;
                        while (n < buf.Length && (r = fs.Read(buf, n, buf.Length - n)) > 0) n += r;
                        int scanEnd = Math.Min(n, CHUNK);
                        for (int i = 0; i < scanEnd; i++)
                        {
                            if (buf[i] != 0xBF || !At(buf, i, Anchor, n)) continue;
                            int from = i + Anchor.Length;
                            for (int j = from; j < from + SEARCH_WINDOW && j + 2 < n; j++)
                            {
                                if (buf[j] != 0x85 || buf[j + 1] != 0xC0) continue;       // test eax,eax
                                int je = j + 2, len = 0;
                                if (je + 1 < n && buf[je] == 0x0F && buf[je + 1] == 0x84) len = 6;   // je rel32
                                else if (buf[je] == 0x74) len = 2;                                    // je rel8
                                if (len == 0 || !At(buf, je + len, Tail, n)) continue;
                                hits++;
                                hitOffset = pos + je; hitLen = len;
                                hitContext = new byte[CONTEXT_BEFORE + len + Tail.Length];
                                Array.Copy(buf, je - CONTEXT_BEFORE, hitContext, 0, hitContext.Length);
                                break;
                            }
                        }
                    }
                    if (hits == 1)
                    {
                        int nsec = BitConverter.ToUInt16(hdr, pe + 6), opt = BitConverter.ToUInt16(hdr, pe + 20), sec = pe + 24 + opt;
                        for (int k = 0; k < nsec && sec + k * 40 + 40 <= hn; k++)
                        {
                            int b = sec + k * 40;
                            uint va = BitConverter.ToUInt32(hdr, b + 12), rawSize = BitConverter.ToUInt32(hdr, b + 16), raw = BitConverter.ToUInt32(hdr, b + 20);
                            if (hitOffset >= raw && hitOffset < (long)raw + rawSize)
                            {
                                s.Rva = hitOffset - raw + va; s.Len = hitLen; s.Before = CONTEXT_BEFORE; s.Context = hitContext;
                                s.Orig = new byte[hitLen]; Array.Copy(hitContext, CONTEXT_BEFORE, s.Orig, 0, hitLen);
                                s.Found = true;
                                break;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception) { s.Found = false; }
        lock (cache) { cache[key] = s; }
        return s;
    }

    public static PatchState Apply(int pid, long moduleBase, Site s, bool dryRun, out string message)
    {
        message = "";
        IntPtr h = Native.OpenProcess(0x0438, false, pid); // VM_OPERATION | VM_READ | VM_WRITE | QUERY_INFORMATION
        if (h == IntPtr.Zero) { message = "cannot open the process (error " + Marshal.GetLastWin32Error() + "; is it running as administrator?)"; return PatchState.Error; }
        try
        {
            IntPtr ctxAddr = new IntPtr(moduleBase + s.Rva - s.Before), addr = new IntPtr(moduleBase + s.Rva), n;
            byte[] mem = new byte[s.Context.Length];
            if (!Native.ReadProcessMemory(h, ctxAddr, mem, mem.Length, out n)) { message = "cannot read memory (error " + Marshal.GetLastWin32Error() + ")"; return PatchState.Error; }
            // Everything around the jump must equal the file, otherwise this is not the code we located.
            bool allNop = true, allOrig = true;
            for (int k = 0; k < mem.Length; k++)
            {
                bool inJump = k >= s.Before && k < s.Before + s.Len;
                if (!inJump) { if (mem[k] != s.Context[k]) { message = "memory differs from the file around the patch site, left untouched"; return PatchState.Error; } continue; }
                if (mem[k] != 0x90) allNop = false;
                if (mem[k] != s.Orig[k - s.Before]) allOrig = false;
            }
            if (allNop) return PatchState.AlreadyPatched;
            if (!allOrig) { message = "unexpected bytes at the patch site, left untouched"; return PatchState.Error; }
            if (dryRun) return PatchState.NotPatched;

            byte[] nops = new byte[s.Len];
            for (int k = 0; k < s.Len; k++) nops[k] = 0x90;
            uint old, tmp;
            if (!Native.VirtualProtectEx(h, addr, new UIntPtr((uint)s.Len), 0x40, out old)) { message = "VirtualProtectEx failed (error " + Marshal.GetLastWin32Error() + ")"; return PatchState.Error; }
            bool ok = Native.WriteProcessMemory(h, addr, nops, nops.Length, out n);
            int err = Marshal.GetLastWin32Error();
            Native.VirtualProtectEx(h, addr, new UIntPtr((uint)s.Len), old, out tmp);
            Native.FlushInstructionCache(h, addr, new UIntPtr((uint)s.Len));
            if (!ok) { message = "WriteProcessMemory failed (error " + err + ")"; return PatchState.Error; }
            byte[] chk = new byte[s.Len];
            if (!Native.ReadProcessMemory(h, addr, chk, chk.Length, out n)) { message = "verify read failed"; return PatchState.Error; }
            for (int k = 0; k < s.Len; k++) if (chk[k] != 0x90) { message = "verify mismatch after write"; return PatchState.Error; }
            return PatchState.Patched;
        }
        finally { Native.CloseHandle(h); }
    }
}

class Target
{
    public int Pid;
    public string Name;
    public string Module;
    public PatchState State;
    public string Message;
}

// Finds Chromium-based processes of the current session and applies (or just checks) the patch.
static class Scanner
{
    const long ELECTRON_MIN_EXE_BYTES = 60L * 1024 * 1024;   // Electron apps link Chromium into the main exe
    const int SETTLE_SECONDS = 30;                           // a young process may not have loaded its DLLs yet
    static readonly string[] ChromiumDlls = { "chrome.dll", "msedge.dll" };

    static readonly HashSet<string> notApplicable = new HashSet<string>();
    static readonly Dictionary<string, bool> isChild = new Dictionary<string, bool>();

    static bool IsChromiumChild(int pid)
    {
        try
        {
            using (ManagementObjectSearcher q = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId = " + pid))
            using (ManagementObjectCollection rows = q.Get())
                foreach (ManagementBaseObject row in rows)
                {
                    string cmd = row["CommandLine"] as string;
                    return cmd != null && cmd.Contains("--type=");   // renderer, gpu-process, utility, ...
                }
        }
        catch (Exception) { }
        return false;
    }

    public static List<Target> Scan(bool apply)
    {
        List<Target> result = new List<Target>();
        int session = Process.GetCurrentProcess().SessionId;
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                if (p.Id <= 4 || p.SessionId != session) continue;
                DateTime started = p.StartTime;
                string key = p.Id + ":" + started.Ticks;
                if (notApplicable.Contains(key)) continue;
                bool settled = (DateTime.Now - started).TotalSeconds > SETTLE_SECONDS;

                ProcessModule module = null;
                bool viaDll = false;
                foreach (ProcessModule m in p.Modules)
                    foreach (string dll in ChromiumDlls)
                        if (string.Equals(m.ModuleName, dll, StringComparison.OrdinalIgnoreCase)) { module = m; viaDll = true; }
                if (module == null && new FileInfo(p.MainModule.FileName).Length >= ELECTRON_MIN_EXE_BYTES) module = p.MainModule;
                if (module == null) { if (settled) notApplicable.Add(key); continue; }

                bool child;
                if (!isChild.TryGetValue(key, out child)) { child = IsChromiumChild(p.Id); isChild[key] = child; }
                if (child) { notApplicable.Add(key); continue; }
                // Electron also starts windowless helpers from the same exe (language servers etc.); only the window owner matters.
                if (!viaDll && p.MainWindowHandle == IntPtr.Zero) continue;

                Site site = Patcher.Find(module.FileName);
                if (!site.Found) { notApplicable.Add(key); continue; }

                Target t = new Target();
                t.Pid = p.Id; t.Name = p.ProcessName; t.Module = Path.GetFileName(module.FileName);
                t.State = Patcher.Apply(p.Id, module.BaseAddress.ToInt64(), site, !apply, out t.Message);
                result.Add(t);
            }
            catch (Win32Exception) { }           // access denied or 32-bit process: not ours to touch
            catch (InvalidOperationException) { } // process exited meanwhile
            finally { p.Dispose(); }
        }
        return result;
    }
}
