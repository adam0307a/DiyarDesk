// Native Windows OS integrations for the DiyarDesk Caelestia-style desktop shell.
// Strictly C# 5 compatible (.NET Framework 4.x csc.exe).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class WinAudioDeviceInfo
{
    public string Id = "";
    public string Name = "";
    public bool IsDefault;
}

sealed class WinAudioController : IDisposable
{
    static readonly Guid ClsidEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
    static readonly Guid IidEndpointVol = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
    static readonly Guid ClsidPolicyConfig = new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    static readonly Guid PkeyFriendlyNameFmt = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0");
    const uint PkeyFriendlyNamePid = 14;

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropVariant
    {
        public ushort vt;
        public ushort r1;
        public ushort r2;
        public ushort r3;
        public IntPtr p1;
        public IntPtr p2;
    }

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PropVariant pv);

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IDeviceItem device);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint prop, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
    }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr fmt);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int def, IntPtr fmt);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr fmt, IntPtr mixFmt);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int def, IntPtr p1, IntPtr p2);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr p1);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int fx, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int fx, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, int eRole);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDeviceEnum
    {
        [PreserveSig] int EnumEndpoints(int flow, uint mask, [MarshalAs(UnmanagedType.IUnknown)] out object list);
        [PreserveSig] int GetDefaultEndpoint(int flow, int role, out IDeviceItem dev);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDeviceItem
    {
        [PreserveSig] int ActivateIface(ref Guid iid, uint ctx, IntPtr args, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
        [PreserveSig] int OpenPropStore(uint access, out IntPtr store);
        [PreserveSig] int GetDevId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetDevState(out uint state);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEndpointVol
    {
        [PreserveSig] int S01(IntPtr a);
        [PreserveSig] int S02(IntPtr a);
        [PreserveSig] int S03(out uint n);
        [PreserveSig] int S04(float db, ref Guid ctx);
        [PreserveSig] int SetScalar(float level, ref Guid ctx);
        [PreserveSig] int S06(out float db);
        [PreserveSig] int GetScalar(out float level);
        [PreserveSig] int S08(uint ch, float db, ref Guid ctx);
        [PreserveSig] int S09(uint ch, float level, ref Guid ctx);
        [PreserveSig] int S10(uint ch, out float db);
        [PreserveSig] int S11(uint ch, out float level);
        [PreserveSig] int SetMuteFlag([MarshalAs(UnmanagedType.Bool)] bool flag, ref Guid ctx);
        [PreserveSig] int GetMuteFlag([MarshalAs(UnmanagedType.Bool)] out bool flag);
        [PreserveSig] int S14(out uint step, out uint total);
        [PreserveSig] int S15(ref Guid ctx);
        [PreserveSig] int S16(ref Guid ctx);
        [PreserveSig] int S17(out uint mask);
        [PreserveSig] int S18(out float lo, out float hi, out float inc);
    }

    const uint DEVICE_STATE_ACTIVE = 1;
    readonly WinAudioPeakMeter peakMeter = new WinAudioPeakMeter();
    IDeviceEnum devEnum;
    IDeviceItem spkDev, micDev;
    IEndpointVol spkVol, micVol;
    string spkDevId, micDevId;
    DateTime nextSpkRetry = DateTime.MinValue;
    DateTime nextMicRetry = DateTime.MinValue;
    DateTime lastSpkVerifyUtc = DateTime.MinValue;
    DateTime lastMicVerifyUtc = DateTime.MinValue;
    bool disposed;

    bool EnsureEnumerator()
    {
        if (devEnum != null) return true;
        Type t = Type.GetTypeFromCLSID(ClsidEnumerator, false);
        if (t == null) return false;
        devEnum = Activator.CreateInstance(t) as IDeviceEnum;
        return devEnum != null;
    }

    bool TryGetDefaultDevice(int flow, out IDeviceItem dev, out string id)
    {
        dev = null;
        id = null;
        if (!EnsureEnumerator()) return false;
        if (devEnum.GetDefaultEndpoint(flow, 0 /* eConsole */, out dev) != 0 || dev == null)
        {
            if (dev != null) { try { Marshal.ReleaseComObject(dev); } catch { } dev = null; }
            if (devEnum.GetDefaultEndpoint(flow, 1 /* eMultimedia */, out dev) != 0 || dev == null)
            {
                if (dev != null) { try { Marshal.ReleaseComObject(dev); } catch { } dev = null; }
                return false;
            }
        }
        try
        {
            if (dev.GetDevId(out id) != 0) id = null;
        }
        catch { id = null; }
        return true;
    }

    bool ActivateEndpoint(bool isMic, IDeviceItem dev, string devId)
    {
        if (dev == null) return false;
        Guid iid = IidEndpointVol;
        object iface;
        if (dev.ActivateIface(ref iid, 0x17, IntPtr.Zero, out iface) != 0 || iface == null)
        {
            try { Marshal.ReleaseComObject(dev); } catch { }
            return false;
        }
        var ev = iface as IEndpointVol;
        if (ev == null)
        {
            try { Marshal.ReleaseComObject(iface); } catch { }
            try { Marshal.ReleaseComObject(dev); } catch { }
            return false;
        }
        ReleaseEndpoint(isMic);
        if (isMic)
        {
            micDev = dev;
            micVol = ev;
            micDevId = devId;
            lastMicVerifyUtc = DateTime.UtcNow;
        }
        else
        {
            spkDev = dev;
            spkVol = ev;
            spkDevId = devId;
            lastSpkVerifyUtc = DateTime.UtcNow;
        }
        return true;
    }

    bool EnsureEndpoint(bool isMic, bool forceVerify)
    {
        if (disposed) return false;
        DateTime now = DateTime.UtcNow;
        IEndpointVol cachedVol = isMic ? micVol : spkVol;
        if (cachedVol != null)
        {
            DateTime lastVerify = isMic ? lastMicVerifyUtc : lastSpkVerifyUtc;
            double verifyMs = forceVerify ? 200.0 : 1000.0;
            if ((now - lastVerify).TotalMilliseconds < verifyMs)
                return true;

            if (isMic) lastMicVerifyUtc = now;
            else lastSpkVerifyUtc = now;

            try
            {
                IDeviceItem cachedDev = isMic ? micDev : spkDev;
                string cachedId = isMic ? micDevId : spkDevId;
                uint state = 0;
                bool active = cachedDev != null && cachedDev.GetDevState(out state) == 0 && state == DEVICE_STATE_ACTIVE;

                IDeviceItem curDev;
                string curId;
                if (TryGetDefaultDevice(isMic ? 1 : 0, out curDev, out curId))
                {
                    bool sameDevice = active
                        && !string.IsNullOrEmpty(cachedId)
                        && !string.IsNullOrEmpty(curId)
                        && string.Equals(cachedId, curId, StringComparison.OrdinalIgnoreCase);
                    if (sameDevice)
                    {
                        try { Marshal.ReleaseComObject(curDev); } catch { }
                        return true;
                    }
                    return ActivateEndpoint(isMic, curDev, curId);
                }

                if (active) return true;
                ReleaseEndpoint(isMic);
            }
            catch
            {
                ReleaseEndpoint(isMic);
            }
        }

        if (!forceVerify && (isMic ? (now < nextMicRetry) : (now < nextSpkRetry)))
            return false;
        if (isMic) nextMicRetry = now.AddSeconds(3.0);
        else nextSpkRetry = now.AddSeconds(2.0);
        try
        {
            IDeviceItem dev;
            string devId;
            if (!TryGetDefaultDevice(isMic ? 1 : 0, out dev, out devId))
                return false;
            return ActivateEndpoint(isMic, dev, devId);
        }
        catch
        {
            ReleaseEndpoint(isMic);
            return false;
        }
    }

    void ReleaseEndpoint(bool isMic)
    {
        if (isMic)
        {
            if (micVol != null) { try { Marshal.ReleaseComObject(micVol); } catch { } micVol = null; }
            if (micDev != null) { try { Marshal.ReleaseComObject(micDev); } catch { } micDev = null; }
            micDevId = null;
        }
        else
        {
            if (spkVol != null) { try { Marshal.ReleaseComObject(spkVol); } catch { } spkVol = null; }
            if (spkDev != null) { try { Marshal.ReleaseComObject(spkDev); } catch { } spkDev = null; }
            spkDevId = null;
        }
    }

    void ApplyVolumeToEndpoint(IEndpointVol ev, float clamped)
    {
        Guid g = Guid.Empty;
        ev.SetScalar(clamped, ref g);
        if (clamped > 0.005f)
        {
            bool wasMuted;
            if (ev.GetMuteFlag(out wasMuted) == 0 && wasMuted)
                ev.SetMuteFlag(false, ref g);
        }
    }

    void ApplyToMultimediaSpeakerIfDifferent(float? vol, bool? muted)
    {
        if (disposed || !EnsureEnumerator()) return;
        IDeviceItem mmDev = null;
        object mmObj = null;
        try
        {
            if (devEnum.GetDefaultEndpoint(0, 1 /* eMultimedia */, out mmDev) != 0 || mmDev == null)
                return;
            string mmId = null;
            if (mmDev.GetDevId(out mmId) != 0 || string.IsNullOrEmpty(mmId))
                return;
            if (!string.IsNullOrEmpty(spkDevId) && string.Equals(mmId, spkDevId, StringComparison.OrdinalIgnoreCase))
                return;

            Guid iid = IidEndpointVol;
            if (mmDev.ActivateIface(ref iid, 0x17, IntPtr.Zero, out mmObj) != 0 || mmObj == null)
                return;
            var mmVol = mmObj as IEndpointVol;
            if (mmVol == null) return;

            if (vol.HasValue)
                ApplyVolumeToEndpoint(mmVol, vol.Value);
            if (muted.HasValue)
            {
                Guid g = Guid.Empty;
                mmVol.SetMuteFlag(muted.Value, ref g);
            }
        }
        catch { }
        finally
        {
            if (mmObj != null) { try { Marshal.ReleaseComObject(mmObj); } catch { } }
            if (mmDev != null) { try { Marshal.ReleaseComObject(mmDev); } catch { } }
        }
    }

    public bool GetSpeaker(out float vol, out bool muted)
    {
        vol = 0.5f; muted = false;
        if (!EnsureEndpoint(false, false)) return false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (spkVol != null && spkVol.GetScalar(out vol) == 0 && spkVol.GetMuteFlag(out muted) == 0)
                {
                    vol = Math.Max(0f, Math.Min(1f, vol));
                    return true;
                }
            }
            catch { }
            ReleaseEndpoint(false);
            nextSpkRetry = DateTime.MinValue;
            if (attempt == 0 && EnsureEndpoint(false, true)) continue;
            break;
        }
        return false;
    }

    public void SetSpeakerVolume(float vol)
    {
        float clamped = Math.Max(0f, Math.Min(1f, vol));
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!EnsureEndpoint(false, true)) return;
            try
            {
                Guid g = Guid.Empty;
                int hr = spkVol.SetScalar(clamped, ref g);
                if (hr == 0)
                {
                    if (clamped > 0.005f)
                    {
                        bool wasMuted;
                        if (spkVol.GetMuteFlag(out wasMuted) == 0 && wasMuted)
                            spkVol.SetMuteFlag(false, ref g);
                    }
                    ApplyToMultimediaSpeakerIfDifferent(clamped, null);
                    return;
                }
            }
            catch { }
            ReleaseEndpoint(false);
            nextSpkRetry = DateTime.MinValue;
        }
    }

    public void SetSpeakerMuted(bool muted)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!EnsureEndpoint(false, true)) return;
            try
            {
                Guid g = Guid.Empty;
                int hr = spkVol.SetMuteFlag(muted, ref g);
                if (hr == 0)
                {
                    ApplyToMultimediaSpeakerIfDifferent(null, muted);
                    return;
                }
            }
            catch { }
            ReleaseEndpoint(false);
            nextSpkRetry = DateTime.MinValue;
        }
    }

    public bool GetMic(out float vol, out bool muted)
    {
        vol = 0.5f; muted = false;
        if (!EnsureEndpoint(true, false)) return false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (micVol != null && micVol.GetScalar(out vol) == 0 && micVol.GetMuteFlag(out muted) == 0)
                {
                    vol = Math.Max(0f, Math.Min(1f, vol));
                    return true;
                }
            }
            catch { }
            ReleaseEndpoint(true);
            nextMicRetry = DateTime.MinValue;
            if (attempt == 0 && EnsureEndpoint(true, true)) continue;
            break;
        }
        return false;
    }

    public void SetMicVolume(float vol)
    {
        float clamped = Math.Max(0f, Math.Min(1f, vol));
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!EnsureEndpoint(true, true)) return;
            try
            {
                Guid g = Guid.Empty;
                int hr = micVol.SetScalar(clamped, ref g);
                if (hr == 0)
                {
                    if (clamped > 0.005f)
                    {
                        bool wasMuted;
                        if (micVol.GetMuteFlag(out wasMuted) == 0 && wasMuted)
                            micVol.SetMuteFlag(false, ref g);
                    }
                    return;
                }
            }
            catch { }
            ReleaseEndpoint(true);
            nextMicRetry = DateTime.MinValue;
        }
    }

    public void SetMicMuted(bool muted)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!EnsureEndpoint(true, true)) return;
            try
            {
                Guid g = Guid.Empty;
                int hr = micVol.SetMuteFlag(muted, ref g);
                if (hr == 0) return;
            }
            catch { }
            ReleaseEndpoint(true);
            nextMicRetry = DateTime.MinValue;
        }
    }

    public float SampleAudioPeak()
    {
        return disposed ? 0f : peakMeter.SamplePeak();
    }

    public List<WinAudioDeviceInfo> ListOutputDevices()
    {
        var list = new List<WinAudioDeviceInfo>();
        if (disposed || !EnsureEnumerator())
        {
            list.Add(new WinAudioDeviceInfo { Id = "", Name = "Default Output", IsDefault = true });
            return list;
        }
        object colObj = null;
        IMMDeviceCollection col = null;
        IDeviceItem defDev = null;
        string defId = null;
        try
        {
            if (TryGetDefaultDevice(0, out defDev, out defId))
            {
                if (defDev != null) { try { Marshal.ReleaseComObject(defDev); } catch { } defDev = null; }
            }
            if (devEnum.EnumEndpoints(0, DEVICE_STATE_ACTIVE, out colObj) == 0 && colObj != null)
            {
                col = colObj as IMMDeviceCollection;
                if (col != null)
                {
                    uint count = 0;
                    if (col.GetCount(out count) == 0)
                    {
                        uint limit = Math.Min(count, 24u);
                        for (uint i = 0; i < limit; i++)
                        {
                            IDeviceItem dev = null;
                            IntPtr storePtr = IntPtr.Zero;
                            object storeObj = null;
                            try
                            {
                                if (col.Item(i, out dev) != 0 || dev == null) continue;
                                string devId = null;
                                if (dev.GetDevId(out devId) != 0 || string.IsNullOrEmpty(devId)) continue;
                                string friendly = "Audio Output";
                                if (dev.OpenPropStore(0, out storePtr) == 0 && storePtr != IntPtr.Zero)
                                {
                                    storeObj = Marshal.GetObjectForIUnknown(storePtr);
                                    var store = storeObj as IPropertyStore;
                                    if (store != null)
                                    {
                                        var key = new PropertyKey { fmtid = PkeyFriendlyNameFmt, pid = PkeyFriendlyNamePid };
                                        PropVariant pv;
                                        if (store.GetValue(ref key, out pv) == 0)
                                        {
                                            try
                                            {
                                                if (pv.vt == 31 && pv.p1 != IntPtr.Zero)
                                                {
                                                    string s = Marshal.PtrToStringUni(pv.p1);
                                                    if (!string.IsNullOrEmpty(s)) friendly = s.Trim();
                                                }
                                            }
                                            finally { try { PropVariantClear(ref pv); } catch { } }
                                        }
                                    }
                                }
                                bool isDef = !string.IsNullOrEmpty(defId) && string.Equals(devId, defId, StringComparison.OrdinalIgnoreCase);
                                list.Add(new WinAudioDeviceInfo { Id = devId, Name = friendly, IsDefault = isDef });
                            }
                            catch { }
                            finally
                            {
                                if (storeObj != null) { try { Marshal.ReleaseComObject(storeObj); } catch { } }
                                if (storePtr != IntPtr.Zero) { try { Marshal.Release(storePtr); } catch { } }
                                if (dev != null) { try { Marshal.ReleaseComObject(dev); } catch { } }
                            }
                        }
                    }
                }
            }
        }
        catch { }
        finally
        {
            if (colObj != null) { try { Marshal.ReleaseComObject(colObj); } catch { } }
            if (defDev != null) { try { Marshal.ReleaseComObject(defDev); } catch { } }
        }
        if (list.Count == 0)
            list.Add(new WinAudioDeviceInfo { Id = "", Name = "Default Output", IsDefault = true });
        return list;
    }

    public bool SetDefaultOutputDevice(string deviceId)
    {
        if (disposed || string.IsNullOrEmpty(deviceId)) return false;
        object pcObj = null;
        try
        {
            Type t = Type.GetTypeFromCLSID(ClsidPolicyConfig, false);
            if (t == null) return false;
            pcObj = Activator.CreateInstance(t);
            var pc = pcObj as IPolicyConfig;
            if (pc == null) return false;
            int hr0 = pc.SetDefaultEndpoint(deviceId, 0);
            pc.SetDefaultEndpoint(deviceId, 1);
            pc.SetDefaultEndpoint(deviceId, 2);
            ReleaseEndpoint(false);
            nextSpkRetry = DateTime.MinValue;
            EnsureEndpoint(false, true);
            return hr0 == 0;
        }
        catch { return false; }
        finally
        {
            if (pcObj != null) { try { Marshal.ReleaseComObject(pcObj); } catch { } }
        }
    }

    public void Dispose()
    {
        disposed = true;
        ReleaseEndpoint(false);
        ReleaseEndpoint(true);
        if (devEnum != null) { try { Marshal.ReleaseComObject(devEnum); } catch { } devEnum = null; }
        peakMeter.Dispose();
    }
}

sealed class WinBrightnessController
{
    bool probed;
    bool supported;
    int lastValue = 80;

    public bool Supported
    {
        get
        {
            if (!probed) Probe();
            return supported;
        }
    }

    void Probe()
    {
        probed = true;
        supported = false;
#if HAS_WMI_MANAGEMENT
        try
        {
            var scope = new System.Management.ManagementScope(@"\\.\root\WMI");
            var query = new System.Management.SelectQuery("WmiMonitorBrightness");
            using (var searcher = new System.Management.ManagementObjectSearcher(scope, query))
            using (var results = searcher.Get())
            {
                foreach (System.Management.ManagementBaseObject obj in results)
                {
                    object val = obj["CurrentBrightness"];
                    if (val != null)
                    {
                        lastValue = Math.Max(0, Math.Min(100, Convert.ToInt32(val)));
                        supported = true;
                        break;
                    }
                }
            }
        }
        catch { supported = false; }
#endif
    }

    public int GetBrightness()
    {
        if (!Supported) return lastValue;
#if HAS_WMI_MANAGEMENT
        try
        {
            var scope = new System.Management.ManagementScope(@"\\.\root\WMI");
            var query = new System.Management.SelectQuery("WmiMonitorBrightness");
            using (var searcher = new System.Management.ManagementObjectSearcher(scope, query))
            using (var results = searcher.Get())
            {
                foreach (System.Management.ManagementBaseObject obj in results)
                {
                    object val = obj["CurrentBrightness"];
                    if (val != null)
                    {
                        lastValue = Math.Max(0, Math.Min(100, Convert.ToInt32(val)));
                        return lastValue;
                    }
                }
            }
        }
        catch { supported = false; }
#endif
        return lastValue;
    }

    public void SetBrightness(int pct)
    {
        int target = Math.Max(5, Math.Min(100, pct));
        lastValue = target;
        if (!Supported) return;
#if HAS_WMI_MANAGEMENT
        try
        {
            var scope = new System.Management.ManagementScope(@"\\.\root\WMI");
            var query = new System.Management.SelectQuery("WmiMonitorBrightnessMethods");
            using (var searcher = new System.Management.ManagementObjectSearcher(scope, query))
            using (var results = searcher.Get())
            {
                foreach (System.Management.ManagementObject obj in results)
                {
                    obj.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)target });
                    break;
                }
            }
        }
        catch { }
#endif
    }
}

static class WinVirtualDesktopBridge
{
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    interface IServiceProvider10
    {
        [PreserveSig]
        int QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9")]
    interface IObjectArray
    {
        void GetCount(out int count);
        void GetAt(int index, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object obj);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("3F07F4BE-B107-441A-AF0F-39D82529072C")]
    interface IVirtualDesktop24
    {
        bool IsViewVisible(IntPtr view);
        Guid GetId();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("53F5CA0B-158F-4124-900C-057158060B27")]
    interface IVirtualDesktopManagerInternal24
    {
        int GetCount();
        void MoveViewToDesktop(IntPtr view, IVirtualDesktop24 desktop);
        bool CanViewMoveDesktops(IntPtr view);
        IVirtualDesktop24 GetCurrentDesktop();
        void GetDesktops(out IObjectArray desktops);
        [PreserveSig]
        int GetAdjacentDesktop(IVirtualDesktop24 from, int direction, out IVirtualDesktop24 desktop);
        void SwitchDesktop(IVirtualDesktop24 desktop);
        void SwitchDesktopAndMoveForegroundView(IVirtualDesktop24 desktop);
        IVirtualDesktop24 CreateDesktop();
        void MoveDesktop(IVirtualDesktop24 desktop, int nIndex);
        void RemoveDesktop(IVirtualDesktop24 desktop, IVirtualDesktop24 fallback);
        IVirtualDesktop24 FindDesktop(ref Guid desktopid);
    }

    static readonly Guid ClsidImmersiveShell = new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239");
    static readonly Guid ClsidVdManagerInternal = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");

    [DllImport("user32.dll")]
    static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    const byte VK_LSHIFT = 0xA0;
    const byte VK_RSHIFT = 0xA1;
    const byte VK_LCONTROL = 0xA2;
    const byte VK_LMENU = 0xA4;
    const byte VK_RMENU = 0xA5;
    const byte VK_LWIN = 0x5B;
    const byte VK_LEFT = 0x25;
    const byte VK_RIGHT = 0x27;
    const byte VK_D = 0x44;
    const uint KEYEVENTF_EXTENDED = 0x0001;
    const uint KEYEVENTF_KEYUP = 0x0002;

    static int switching;

    static IVirtualDesktopManagerInternal24 QueryManagerInternal(out object shellObj)
    {
        shellObj = null;
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA) return null;
        try
        {
            Type t = Type.GetTypeFromCLSID(ClsidImmersiveShell);
            if (t == null) return null;
            shellObj = Activator.CreateInstance(t);
            var sp = shellObj as IServiceProvider10;
            if (sp == null) return null;
            Guid svc = ClsidVdManagerInternal;
            Guid iid = typeof(IVirtualDesktopManagerInternal24).GUID;
            object mgrObj;
            if (sp.QueryService(ref svc, ref iid, out mgrObj) != 0 || mgrObj == null) return null;
            return mgrObj as IVirtualDesktopManagerInternal24;
        }
        catch
        {
            if (shellObj != null)
            {
                try { Marshal.ReleaseComObject(shellObj); } catch { }
                shellObj = null;
            }
            return null;
        }
    }

    static bool TryGetStateCom(out int count, out int activeIndex, out Guid activeGuid)
    {
        count = 1;
        activeIndex = 0;
        activeGuid = Guid.Empty;
        object shellObj = null;
        IVirtualDesktopManagerInternal24 mgr = null;
        IVirtualDesktop24 cur = null;
        IObjectArray arr = null;
        try
        {
            mgr = QueryManagerInternal(out shellObj);
            if (mgr == null) return false;
            cur = mgr.GetCurrentDesktop();
            if (cur == null) return false;
            activeGuid = cur.GetId();
            mgr.GetDesktops(out arr);
            if (arr == null) return false;
            int n = 0;
            arr.GetCount(out n);
            count = Math.Max(1, n);
            Guid vdIid = typeof(IVirtualDesktop24).GUID;
            for (int i = 0; i < n; i++)
            {
                object item = null;
                try
                {
                    arr.GetAt(i, ref vdIid, out item);
                    var vd = item as IVirtualDesktop24;
                    if (vd != null && vd.GetId() == activeGuid)
                    {
                        activeIndex = i;
                        break;
                    }
                }
                finally
                {
                    if (item != null) try { Marshal.ReleaseComObject(item); } catch { }
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (cur != null) try { Marshal.ReleaseComObject(cur); } catch { }
            if (arr != null) try { Marshal.ReleaseComObject(arr); } catch { }
            if (mgr != null) try { Marshal.ReleaseComObject(mgr); } catch { }
            if (shellObj != null) try { Marshal.ReleaseComObject(shellObj); } catch { }
        }
    }

    static bool TrySwitchDirectCom(int targetIndex, out Guid targetGuid)
    {
        targetGuid = Guid.Empty;
        object shellObj = null;
        IVirtualDesktopManagerInternal24 mgr = null;
        IObjectArray arr = null;
        object targetItem = null;
        try
        {
            mgr = QueryManagerInternal(out shellObj);
            if (mgr == null) return false;
            int cnt = mgr.GetCount();
            int guard = 0;
            while (cnt <= targetIndex && cnt < 5 && guard < 5)
            {
                guard++;
                IVirtualDesktop24 created = null;
                try { created = mgr.CreateDesktop(); }
                finally { if (created != null) try { Marshal.ReleaseComObject(created); } catch { } }
                cnt = mgr.GetCount();
            }
            mgr.GetDesktops(out arr);
            if (arr == null) return false;
            int arrCnt = 0;
            arr.GetCount(out arrCnt);
            if (arrCnt <= 0) return false;
            int idx = Math.Max(0, Math.Min(arrCnt - 1, targetIndex));
            Guid vdIid = typeof(IVirtualDesktop24).GUID;
            arr.GetAt(idx, ref vdIid, out targetItem);
            var targetVd = targetItem as IVirtualDesktop24;
            if (targetVd == null) return false;
            targetGuid = targetVd.GetId();
            mgr.SwitchDesktop(targetVd);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (targetItem != null) try { Marshal.ReleaseComObject(targetItem); } catch { }
            if (arr != null) try { Marshal.ReleaseComObject(arr); } catch { }
            if (mgr != null) try { Marshal.ReleaseComObject(mgr); } catch { }
            if (shellObj != null) try { Marshal.ReleaseComObject(shellObj); } catch { }
        }
    }

    static bool TryStepDirectCom(int delta, out int newIndex, out Guid targetGuid)
    {
        newIndex = 0;
        targetGuid = Guid.Empty;
        int cnt, act;
        Guid g;
        if (!TryGetStateCom(out cnt, out act, out g)) return false;
        int next = Math.Max(0, Math.Min(cnt - 1, act + (delta > 0 ? 1 : -1)));
        newIndex = next;
        if (next == act)
        {
            targetGuid = g;
            return true;
        }
        return TrySwitchDirectCom(next, out targetGuid);
    }

    public static void GetState(out int count, out int activeIndex, out Guid activeGuid)
    {
        if (TryGetStateCom(out count, out activeIndex, out activeGuid)) return;
        count = 1;
        activeIndex = 0;
        activeGuid = VirtualDesktopHelper.GetCurrentDesktopGuid();
        try
        {
            using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops"))
            {
                if (rk != null)
                {
                    byte[] raw = rk.GetValue("VirtualDesktopIDs") as byte[];
                    if (raw != null && raw.Length >= 16)
                    {
                        int n = raw.Length / 16;
                        if (n >= 1) count = n;
                        for (int i = 0; i < n; i++)
                        {
                            byte[] seg = new byte[16];
                            Buffer.BlockCopy(raw, i * 16, seg, 0, 16);
                            if (new Guid(seg) == activeGuid)
                            {
                                activeIndex = i;
                                break;
                            }
                        }
                    }
                }
            }
        }
        catch { }
    }

    static void SendCtrlWinKey(byte vk, bool extended)
    {
        uint ext = extended ? KEYEVENTF_EXTENDED : 0u;
        keybd_event(VK_LCONTROL, 0, 0, UIntPtr.Zero);
        keybd_event(VK_LWIN, 0, KEYEVENTF_EXTENDED, UIntPtr.Zero);
        keybd_event(vk, 0, ext, UIntPtr.Zero);
        Thread.Sleep(24);
        keybd_event(vk, 0, ext | KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(VK_LWIN, 0, KEYEVENTF_EXTENDED | KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(VK_LCONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    static bool IsVkDown(byte vk)
    {
        return (GetAsyncKeyState(vk) & 0x8000) != 0;
    }

    static void WaitAndClearBlockingModifiers()
    {
        byte[] blockers = new byte[] { VK_LMENU, VK_RMENU, VK_LSHIFT, VK_RSHIFT };
        for (int i = 0; i < 16; i++)
        {
            bool anyDown = false;
            for (int k = 0; k < blockers.Length; k++)
            {
                if (IsVkDown(blockers[k])) { anyDown = true; break; }
            }
            if (!anyDown) break;
            Thread.Sleep(15);
        }
        bool cleared = false;
        for (int k = 0; k < blockers.Length; k++)
        {
            if (IsVkDown(blockers[k]))
            {
                keybd_event(blockers[k], 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                cleared = true;
            }
        }
        if (cleared) Thread.Sleep(18);
    }

    public static void Step(int delta)
    {
        Step(delta, null);
    }

    public static void Step(int delta, Action<int, Guid> onCompleted)
    {
        if (delta == 0) return;
        int nextIdx;
        Guid tg;
        if (TryStepDirectCom(delta, out nextIdx, out tg))
        {
            if (onCompleted != null)
            {
                try { onCompleted(nextIdx, tg); }
                catch { }
            }
            return;
        }
        if (Interlocked.Exchange(ref switching, 1) != 0) return;
        Task.Run(delegate
        {
            try
            {
                WaitAndClearBlockingModifiers();
                int count, active;
                Guid g;
                GetState(out count, out active, out g);
                int fallbackIdx = Math.Max(0, Math.Min(count - 1, active + (delta > 0 ? 1 : -1)));
                SendCtrlWinKey(delta > 0 ? VK_RIGHT : VK_LEFT, true);
                if (onCompleted != null)
                {
                    Thread.Sleep(60);
                    try { onCompleted(fallbackIdx, Guid.Empty); }
                    catch { }
                }
            }
            finally { Interlocked.Exchange(ref switching, 0); }
        });
    }

    public static void SwitchToIndex(int targetIndex)
    {
        SwitchToIndex(targetIndex, null);
    }

    public static void SwitchToIndex(int targetIndex, Action<int, Guid> onCompleted)
    {
        if (targetIndex < 0) targetIndex = 0;
        if (targetIndex > 4) targetIndex = 4;
        Guid tg;
        if (TrySwitchDirectCom(targetIndex, out tg))
        {
            if (onCompleted != null)
            {
                try { onCompleted(targetIndex, tg); }
                catch { }
            }
            return;
        }
        if (Interlocked.Exchange(ref switching, 1) != 0) return;
        Task.Run(delegate
        {
            try
            {
                WaitAndClearBlockingModifiers();
                int count, active;
                Guid g;
                GetState(out count, out active, out g);
                int toCreate = Math.Min(5, targetIndex + 1) - count;
                for (int c = 0; c < toCreate; c++)
                {
                    int prevCount = count;
                    SendCtrlWinKey(VK_D, false);
                    for (int p = 0; p < 10; p++)
                    {
                        Thread.Sleep(35);
                        GetState(out count, out active, out g);
                        if (count > prevCount) break;
                    }
                }
                int diff = targetIndex - active;
                int steps = Math.Min(5, Math.Abs(diff));
                byte arrow = diff > 0 ? VK_RIGHT : VK_LEFT;
                for (int i = 0; i < steps; i++)
                {
                    SendCtrlWinKey(arrow, true);
                    if (i + 1 < steps) Thread.Sleep(70);
                }
                if (onCompleted != null)
                {
                    Thread.Sleep(60);
                    try { onCompleted(targetIndex, Guid.Empty); }
                    catch { }
                }
            }
            finally { Interlocked.Exchange(ref switching, 0); }
        });
    }
}

sealed class ForegroundAppInfo
{
    public IntPtr Hwnd;
    public string Title = "";
    public string ProcessName = "";
    public string ExePath = "";
    public uint Pid;
    public int RamMb;
    public bool IsMinimized;
    public bool IsActive;
}

sealed class WinForegroundTracker
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    static extern IntPtr GetClassLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);

    [DllImport("user32.dll")]
    static extern IntPtr GetLastActivePopup(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern bool IsWindowEnabled(IntPtr hWnd);

    [DllImport("shell32.dll")]
    static extern int SHQueryUserNotificationState(out int state);

    const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    const uint GA_ROOT = 2;
    const uint GW_OWNER = 4;
    const int WS_EX_TOPMOST = 0x00000008;
    const int WS_EX_APPWINDOW = 0x00040000;
    const uint SWP_NOSIZE = 0x0001;
    const uint SWP_NOMOVE = 0x0002;
    const uint SWP_SHOWWINDOW = 0x0040;
    static readonly IntPtr HWND_TOP = IntPtr.Zero;
    static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
    const int SW_MINIMIZE = 6;
    const int SW_MAXIMIZE = 3;
    const int SW_RESTORE = 9;
    const uint WM_CLOSE = 0x0010;
    const uint WM_GETICON = 0x007F;
    const uint WM_SYSCOMMAND = 0x0112;
    const uint SMTO_ABORTIFHUNG = 0x0002;
    const int SC_MINIMIZE = 0xF020;
    const int SC_MAXIMIZE = 0xF030;
    const int SC_RESTORE = 0xF120;
    const int SC_CLOSE = 0xF060;
    const int ERROR_ACCESS_DENIED = 5;
    const int GCL_HICON = -14;
    const int GCL_HICONSM = -34;

    readonly Dictionary<IntPtr, int> windowOrder = new Dictionary<IntPtr, int>();
    int nextOrderSeq = 1;

    public ForegroundAppInfo LastValid { get; private set; }

    public WinForegroundTracker()
    {
        LastValid = new ForegroundAppInfo { Title = "Desktop", ProcessName = "explorer" };
    }

    static IntPtr ResolveRootWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return IntPtr.Zero;
        IntPtr root = GetAncestor(hwnd, GA_ROOT);
        return (root != IntPtr.Zero && Native.IsWindow(root)) ? root : hwnd;
    }

    static bool IsValidOnCurrentDesktop(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd) || !Native.IsWindowVisible(hwnd))
            return false;
        int cloaked = 0;
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0)
            return false;
        try { return VirtualDesktopHelper.IsWindowOnCurrentDesktop(hwnd); }
        catch { return true; }
    }

    ForegroundAppInfo FallbackCurrentLastValid()
    {
        if (LastValid != null && LastValid.Hwnd != IntPtr.Zero && !IsValidOnCurrentDesktop(LastValid.Hwnd))
            LastValid = new ForegroundAppInfo { Title = "Desktop", ProcessName = "explorer" };
        return LastValid;
    }

    public ForegroundAppInfo Poll(uint selfPid)
    {
        IntPtr h = Native.GetForegroundWindow();
        if (h == IntPtr.Zero || !Native.IsWindow(h) || !Native.IsWindowVisible(h))
            return FallbackCurrentLastValid();

        h = ResolveRootWindow(h);
        if (h == IntPtr.Zero) return FallbackCurrentLastValid();

        uint pid = 0;
        Native.GetWindowThreadProcessId(h, out pid);
        if (pid == 0 || pid == selfPid) return FallbackCurrentLastValid();

        int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return FallbackCurrentLastValid();

        var clsSb = new StringBuilder(64);
        Native.GetClassName(h, clsSb, clsSb.Capacity);
        string cls = clsSb.ToString();
        if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd"
            || cls == "NotifyIconOverflowWindow" || cls == "Windows.UI.Core.CoreWindow")
            return FallbackCurrentLastValid();

        var titleSb = new StringBuilder(256);
        GetWindowText(h, titleSb, titleSb.Capacity);
        string title = titleSb.ToString().Trim();

        string procName, exePath;
        int ramMb;
        ReadProcInfo(pid, out procName, out exePath, out ramMb);

        if (string.IsNullOrEmpty(title)) title = string.IsNullOrEmpty(procName) ? "Window" : procName;
        LastValid = new ForegroundAppInfo
        {
            Hwnd = h,
            Title = title,
            ProcessName = procName,
            ExePath = exePath,
            Pid = pid,
            RamMb = ramMb,
            IsMinimized = Native.IsIconic(h),
            IsActive = true
        };
        return LastValid;
    }

    static void ReadProcInfo(uint pid, out string procName, out string exePath, out int ramMb)
    {
        procName = "";
        exePath = "";
        ramMb = 0;
        try
        {
            using (Process p = Process.GetProcessById((int)pid))
            {
                procName = p.ProcessName ?? "";
                ramMb = (int)(p.WorkingSet64 / (1024L * 1024L));
                try { exePath = p.MainModule != null ? (p.MainModule.FileName ?? "") : ""; } catch { }
            }
        }
        catch { }
    }

    static bool IsShellClass(string cls)
    {
        return cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd"
            || cls == "topbar" || cls == "NotifyIconOverflowWindow" || cls == "Windows.UI.Core.CoreWindow"
            || cls == "ApplicationManager_DesktopShellWindow" || cls == "EdgeUiInputTopWndClass";
    }

    public List<ForegroundAppInfo> EnumOpenWindows(uint selfPid, int maxCount)
    {
        var result = new List<ForegroundAppInfo>();
        var seen = new HashSet<IntPtr>();
        IntPtr fgRoot = ResolveRootWindow(Native.GetForegroundWindow());

        Native.EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (result.Count >= maxCount) return false;
            if (h == IntPtr.Zero || !seen.Add(h)) return true;
            if (!Native.IsWindowVisible(h)) return true;

            int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            bool appWin = (ex & WS_EX_APPWINDOW) != 0;
            bool toolWin = (ex & Native.WS_EX_TOOLWINDOW) != 0;
            if (toolWin && !appWin) return true;
            if (!appWin && Native.GetWindow(h, GW_OWNER) != IntPtr.Zero) return true;
            if (GetWindowTextLength(h) <= 0) return true;

            int cloaked = 0;
            if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0)
                return true;
            try
            {
                if (!VirtualDesktopHelper.IsWindowOnCurrentDesktop(h)) return true;
            }
            catch { }

            var clsSb = new StringBuilder(64);
            Native.GetClassName(h, clsSb, clsSb.Capacity);
            if (IsShellClass(clsSb.ToString())) return true;

            uint pid = 0;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid == 0 || pid == selfPid) return true;

            var titleSb = new StringBuilder(256);
            GetWindowText(h, titleSb, titleSb.Capacity);
            string title = titleSb.ToString().Trim();
            if (string.IsNullOrEmpty(title)) return true;

            string procName, exePath;
            int ramMb;
            ReadProcInfo(pid, out procName, out exePath, out ramMb);
            bool isMin = Native.IsIconic(h);
            bool isAct = (h == fgRoot && !isMin);

            if (!windowOrder.ContainsKey(h))
                windowOrder[h] = nextOrderSeq++;

            result.Add(new ForegroundAppInfo
            {
                Hwnd = h,
                Title = title,
                ProcessName = procName,
                ExePath = exePath,
                Pid = pid,
                RamMb = ramMb,
                IsMinimized = isMin,
                IsActive = isAct
            });
            return true;
        }, IntPtr.Zero);

        var deadKeys = new List<IntPtr>();
        foreach (IntPtr k in windowOrder.Keys)
        {
            if (!seen.Contains(k)) deadKeys.Add(k);
        }
        for (int i = 0; i < deadKeys.Count; i++) windowOrder.Remove(deadKeys[i]);

        result.Sort(delegate(ForegroundAppInfo a, ForegroundAppInfo b)
        {
            int oa = windowOrder.ContainsKey(a.Hwnd) ? windowOrder[a.Hwnd] : int.MaxValue;
            int ob = windowOrder.ContainsKey(b.Hwnd) ? windowOrder[b.Hwnd] : int.MaxValue;
            return oa.CompareTo(ob);
        });
        return result;
    }

    public static IntPtr GetWindowIconHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return IntPtr.Zero;
        IntPtr res = IntPtr.Zero;
        int[] msgs = new int[] { 1, 2, 0 };
        for (int i = 0; i < msgs.Length; i++)
        {
            if (Native.SendMessageTimeout(hwnd, WM_GETICON, new IntPtr(msgs[i]), IntPtr.Zero, SMTO_ABORTIFHUNG, 35, out res) != IntPtr.Zero
                && res != IntPtr.Zero)
                return res;
        }
        try
        {
            IntPtr clsBig = GetClassLongPtr(hwnd, GCL_HICON);
            if (clsBig != IntPtr.Zero) return clsBig;
            IntPtr clsSm = GetClassLongPtr(hwnd, GCL_HICONSM);
            if (clsSm != IntPtr.Zero) return clsSm;
        }
        catch { }
        return IntPtr.Zero;
    }

    public static void RaiseWindowToFront(IntPtr hwnd)
    {
        IntPtr root = ResolveRootWindow(hwnd);
        if (root == IntPtr.Zero || !Native.IsWindow(root)) return;

        IntPtr target = root;
        IntPtr popup = GetLastActivePopup(root);
        if (popup != IntPtr.Zero && popup != root && Native.IsWindowVisible(popup) && IsWindowEnabled(popup))
            target = popup;

        uint targetPid = 0;
        uint targetTid = Native.GetWindowThreadProcessId(target, out targetPid);
        Native.AllowSetForegroundWindow(-1);
        if (targetPid != 0) Native.AllowSetForegroundWindow((int)targetPid);

        uint selfTid = Native.GetCurrentThreadId();
        IntPtr curFg = Native.GetForegroundWindow();
        uint fgTid = 0;
        bool attachedFg = false;
        bool attachedTarget = false;
        try
        {
            if (curFg != IntPtr.Zero)
            {
                uint dummy;
                fgTid = Native.GetWindowThreadProcessId(curFg, out dummy);
                if (fgTid != 0 && fgTid != selfTid)
                    attachedFg = AttachThreadInput(selfTid, fgTid, true);
            }
            if (targetTid != 0 && targetTid != selfTid && targetTid != fgTid)
                attachedTarget = AttachThreadInput(selfTid, targetTid, true);

            SwitchToThisWindow(target, true);
            Native.SetWindowPos(target, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            BringWindowToTop(target);
            Native.SetForegroundWindow(target);

            if ((Native.GetWindowLong(target, Native.GWL_EXSTYLE) & WS_EX_TOPMOST) == 0)
            {
                Native.SetWindowPos(target, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
                Native.SetWindowPos(target, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                Native.SetForegroundWindow(target);
            }
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(selfTid, targetTid, false);
            if (attachedFg) AttachThreadInput(selfTid, fgTid, false);
        }
    }

    public static bool ActivateOrToggleWindow(IntPtr hwnd, out bool accessDenied)
    {
        accessDenied = false;
        IntPtr root = ResolveRootWindow(hwnd);
        if (root == IntPtr.Zero) return false;

        IntPtr curFg = ResolveRootWindow(Native.GetForegroundWindow());
        if (root == curFg && !Native.IsIconic(root))
            return Minimize(root, out accessDenied);

        if (Native.IsIconic(root))
        {
            SwitchToThisWindow(root, true);
            if (Native.IsIconic(root))
            {
                if (!PostMessage(root, WM_SYSCOMMAND, new IntPtr(SC_RESTORE), IntPtr.Zero))
                {
                    if (Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED) { accessDenied = true; return false; }
                    ShowWindowAsync(root, SW_RESTORE);
                }
            }
        }

        RaiseWindowToFront(root);
        return true;
    }

    static bool TryGetForegroundVisibleRect(uint selfPid, out IntPtr hwndOut, out Rectangle rectOut)
    {
        hwndOut = IntPtr.Zero;
        rectOut = Rectangle.Empty;
        IntPtr h = Native.GetForegroundWindow();
        if (h == IntPtr.Zero || !Native.IsWindowVisible(h) || Native.IsIconic(h)) return false;
        uint pid = 0;
        Native.GetWindowThreadProcessId(h, out pid);
        if (pid == 0 || pid == selfPid) return false;

        int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return false;
        int cloaked = 0;
        if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0)
            return false;

        var clsSb = new StringBuilder(64);
        Native.GetClassName(h, clsSb, clsSb.Capacity);
        string cls = clsSb.ToString();
        if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd"
            || cls == "ApplicationManager_DesktopShellWindow")
            return false;

        Native.RECT wr;
        if (Native.DwmGetWindowAttribute(h, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out wr, Marshal.SizeOf(typeof(Native.RECT))) != 0)
        {
            if (!Native.GetWindowRect(h, out wr)) return false;
        }
        if (wr.Right <= wr.Left || wr.Bottom <= wr.Top) return false;
        hwndOut = h;
        rectOut = Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom);
        return true;
    }

    public static bool IsForegroundFullscreen(Screen scr, uint selfPid)
    {
        if (scr == null) return false;
        IntPtr h;
        Rectangle wr;
        if (!TryGetForegroundVisibleRect(selfPid, out h, out wr)) return false;

        Rectangle b = scr.Bounds;
        bool covers = wr.Left <= b.Left + 2 && wr.Top <= b.Top + 2
            && wr.Right >= b.Right - 2 && wr.Bottom >= b.Bottom - 2;
        if (!covers) return false;

        int quns;
        try
        {
            if (SHQueryUserNotificationState(out quns) == 0 && quns == QUNS_RUNNING_D3D_FULL_SCREEN)
                return true;
        }
        catch { }

        int style = Native.GetWindowLong(h, Native.GWL_STYLE);
        bool hasNormalFrame = (style & Native.WS_CAPTION) == Native.WS_CAPTION
            || (style & Native.WS_THICKFRAME) != 0;
        if (Native.IsZoomed(h) && hasNormalFrame) return false;
        return true;
    }

    public static bool DoesForegroundOverlapRect(Screen scr, uint selfPid, Rectangle rectPx)
    {
        if (scr == null || rectPx.Width <= 0 || rectPx.Height <= 0) return false;
        IntPtr h;
        Rectangle wr;
        if (!TryGetForegroundVisibleRect(selfPid, out h, out wr)) return false;
        return wr.IntersectsWith(rectPx);
    }

    public static void Minimize(IntPtr hwnd)
    {
        bool ignored;
        Minimize(hwnd, out ignored);
    }

    public static bool Minimize(IntPtr hwnd, out bool accessDenied)
    {
        accessDenied = false;
        IntPtr root = ResolveRootWindow(hwnd);
        if (root == IntPtr.Zero) return false;
        if (PostMessage(root, WM_SYSCOMMAND, new IntPtr(SC_MINIMIZE), IntPtr.Zero)) return true;
        if (Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED) { accessDenied = true; return false; }
        return ShowWindowAsync(root, SW_MINIMIZE);
    }

    public static void ToggleMaximize(IntPtr hwnd)
    {
        bool ignored;
        ToggleMaximize(hwnd, out ignored);
    }

    public static bool ToggleMaximize(IntPtr hwnd, out bool accessDenied)
    {
        accessDenied = false;
        IntPtr root = ResolveRootWindow(hwnd);
        if (root == IntPtr.Zero) return false;
        if (Native.IsIconic(root))
        {
            if (PostMessage(root, WM_SYSCOMMAND, new IntPtr(SC_RESTORE), IntPtr.Zero))
            {
                Native.SetForegroundWindow(root);
                return true;
            }
            if (Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED) { accessDenied = true; return false; }
            bool restored = ShowWindowAsync(root, SW_RESTORE);
            if (restored) Native.SetForegroundWindow(root);
            return restored;
        }
        int sc = Native.IsZoomed(root) ? SC_RESTORE : SC_MAXIMIZE;
        int sw = Native.IsZoomed(root) ? SW_RESTORE : SW_MAXIMIZE;
        if (PostMessage(root, WM_SYSCOMMAND, new IntPtr(sc), IntPtr.Zero)) return true;
        if (Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED) { accessDenied = true; return false; }
        return ShowWindowAsync(root, sw);
    }

    public static void CloseWindow(IntPtr hwnd)
    {
        bool ignored;
        CloseWindow(hwnd, out ignored);
    }

    public static bool CloseWindow(IntPtr hwnd, out bool accessDenied)
    {
        accessDenied = false;
        IntPtr root = ResolveRootWindow(hwnd);
        if (root == IntPtr.Zero) return false;
        if (PostMessage(root, WM_SYSCOMMAND, new IntPtr(SC_CLOSE), IntPtr.Zero)) return true;
        if (Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED) { accessDenied = true; return false; }
        return PostMessage(root, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    public static bool FocusWindowHover(IntPtr hwnd)
    {
        IntPtr root = ResolveRootWindow(hwnd);
        if (root == IntPtr.Zero || !Native.IsWindow(root) || !Native.IsWindowVisible(root) || Native.IsIconic(root) || !IsWindowEnabled(root))
            return false;

        IntPtr target = root;
        IntPtr popup = GetLastActivePopup(root);
        if (popup != IntPtr.Zero && popup != root && Native.IsWindowVisible(popup) && IsWindowEnabled(popup))
            target = popup;

        if (ResolveRootWindow(Native.GetForegroundWindow()) == ResolveRootWindow(target))
            return false;

        uint targetPid = 0;
        uint targetTid = Native.GetWindowThreadProcessId(target, out targetPid);
        Native.AllowSetForegroundWindow(-1);
        if (targetPid != 0) Native.AllowSetForegroundWindow((int)targetPid);

        uint selfTid = Native.GetCurrentThreadId();
        IntPtr curFg = Native.GetForegroundWindow();
        uint fgTid = 0;
        bool attachedFg = false;
        bool attachedTarget = false;
        try
        {
            if (curFg != IntPtr.Zero)
            {
                uint dummy;
                fgTid = Native.GetWindowThreadProcessId(curFg, out dummy);
                if (fgTid != 0 && fgTid != selfTid)
                    attachedFg = AttachThreadInput(selfTid, fgTid, true);
            }
            if (targetTid != 0 && targetTid != selfTid && targetTid != fgTid)
                attachedTarget = AttachThreadInput(selfTid, targetTid, true);

            Native.SetForegroundWindow(target);
            return ResolveRootWindow(Native.GetForegroundWindow()) == ResolveRootWindow(target);
        }
        catch { return false; }
        finally
        {
            if (attachedTarget) AttachThreadInput(selfTid, targetTid, false);
            if (attachedFg) AttachThreadInput(selfTid, fgTid, false);
        }
    }
}

sealed class WinFocusFollowsMouse
{
    [StructLayout(LayoutKind.Sequential)]
    struct GUITHREADINFO
    {
        public uint cbSize;
        public uint flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public Native.RECT rcCaret;
    }

    [DllImport("user32.dll")] static extern bool GetCursorPos(out Native.POINT lpPoint);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hWnd);

    const uint GA_ROOT = 2;
    const uint GUI_INMOVESIZE = 0x02;
    const uint GUI_INMENUMODE = 0x04;
    const uint GUI_SYSTEMMENUMODE = 0x08;
    const uint GUI_POPUPMENUMODE = 0x10;
    const int WS_EX_TRANSPARENT = 0x00000020;
    const int WS_EX_APPWINDOW = 0x00040000;
    const int WS_EX_NOACTIVATE = 0x08000000;

    static readonly HashSet<string> IgnoredClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow", "TaskListThumbnailWnd", "MultitaskingViewFrame",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "SearchHost",
        "#32768", "tooltips_class32", "ComboLBox", "SysShadow", "IME", "MSCTFIME UI",
        "EdgeUiInputTopWndClass", "ApplicationManager_DesktopShellWindow"
    };

    Native.POINT lastMovedPt;
    bool hasInitPt;
    bool armedForMove;
    IntPtr pendingHwnd = IntPtr.Zero;
    DateTime pendingSinceUtc = DateTime.MinValue;

    public bool Tick(uint selfPid, bool enabled, bool pausedByOverlay)
    {
        if (!enabled || pausedByOverlay)
        {
            pendingHwnd = IntPtr.Zero;
            return false;
        }

        Native.POINT curPt;
        if (!GetCursorPos(out curPt)) return false;

        if (!hasInitPt)
        {
            lastMovedPt = curPt;
            hasInitPt = true;
            armedForMove = false;
            return false;
        }

        if (curPt.X != lastMovedPt.X || curPt.Y != lastMovedPt.Y)
        {
            lastMovedPt = curPt;
            armedForMove = true;
        }

        if (!armedForMove)
        {
            pendingHwnd = IntPtr.Zero;
            return false;
        }

        // Skip while mouse buttons, Alt, or Win keys are held
        if ((GetAsyncKeyState(0x01) & 0x8000) != 0
            || (GetAsyncKeyState(0x02) & 0x8000) != 0
            || (GetAsyncKeyState(0x04) & 0x8000) != 0
            || (GetAsyncKeyState(0x12) & 0x8000) != 0
            || (GetAsyncKeyState(0x5B) & 0x8000) != 0
            || (GetAsyncKeyState(0x5C) & 0x8000) != 0)
        {
            pendingHwnd = IntPtr.Zero;
            return false;
        }

        // Skip while dragging/resizing or inside popup/system menus
        try
        {
            var gti = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf(typeof(GUITHREADINFO)) };
            if (GetGUIThreadInfo(0, ref gti)
                && (gti.flags & (GUI_INMOVESIZE | GUI_INMENUMODE | GUI_SYSTEMMENUMODE | GUI_POPUPMENUMODE)) != 0)
            {
                pendingHwnd = IntPtr.Zero;
                return false;
            }
        }
        catch { }

        IntPtr hit = Native.WindowFromPoint(curPt);
        if (hit == IntPtr.Zero)
        {
            pendingHwnd = IntPtr.Zero;
            return false;
        }

        IntPtr root = GetAncestor(hit, GA_ROOT);
        if (root == IntPtr.Zero) root = hit;

        if (!Native.IsWindow(root) || !Native.IsWindowVisible(root) || Native.IsIconic(root) || !IsWindowEnabled(root))
        {
            pendingHwnd = IntPtr.Zero;
            return false;
        }

        uint pid = 0;
        Native.GetWindowThreadProcessId(root, out pid);
        if (pid == 0 || pid == selfPid)
        {
            pendingHwnd = IntPtr.Zero;
            return false;
        }

        IntPtr fg = Native.GetForegroundWindow();
        IntPtr fgRoot = fg != IntPtr.Zero ? GetAncestor(fg, GA_ROOT) : IntPtr.Zero;
        if (fgRoot == IntPtr.Zero) fgRoot = fg;
        if (root == fgRoot)
        {
            pendingHwnd = IntPtr.Zero;
            armedForMove = false;
            return false;
        }

        int ex = Native.GetWindowLong(root, Native.GWL_EXSTYLE);
        if ((ex & WS_EX_NOACTIVATE) != 0 || (ex & WS_EX_TRANSPARENT) != 0)
        {
            pendingHwnd = IntPtr.Zero;
            return false;
        }
        bool appWin = (ex & WS_EX_APPWINDOW) != 0;
        bool toolWin = (ex & Native.WS_EX_TOOLWINDOW) != 0;
        if (toolWin && !appWin)
        {
            pendingHwnd = IntPtr.Zero;
            return false;
        }

        int cloaked = 0;
        if (Native.DwmGetWindowAttribute(root, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0)
        {
            pendingHwnd = IntPtr.Zero;
            return false;
        }

        try
        {
            if (!VirtualDesktopHelper.IsWindowOnCurrentDesktop(root))
            {
                pendingHwnd = IntPtr.Zero;
                return false;
            }
        }
        catch { }

        var clsSb = new StringBuilder(64);
        Native.GetClassName(root, clsSb, clsSb.Capacity);
        if (IgnoredClasses.Contains(clsSb.ToString()))
        {
            pendingHwnd = IntPtr.Zero;
            return false;
        }

        DateTime now = DateTime.UtcNow;
        if (pendingHwnd != root)
        {
            pendingHwnd = root;
            pendingSinceUtc = now;
            return false;
        }

        if ((now - pendingSinceUtc).TotalMilliseconds < 80.0)
            return false;

        pendingHwnd = IntPtr.Zero;
        armedForMove = false;
        return WinForegroundTracker.FocusWindowHover(root);
    }
}

sealed class DriveUsageInfo
{
    public string Name;
    public string Label;
    public double UsedGb;
    public double TotalGb;
    public double Pct;
}

sealed class WinPerformanceMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    struct FILETIME { public uint Low, High; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    class MEMSTAT
    {
        public uint Len = (uint)Marshal.SizeOf(typeof(MEMSTAT));
        public uint MemLoad;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt;
    }

    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kern, out FILETIME user);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto)] static extern bool GlobalMemoryStatusEx([In, Out] MEMSTAT m);
    [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

    public const int HistoryLen = 48;
    public float CpuPct { get; private set; }
    public string CpuBrand { get; private set; }
    public int LogicalCores { get; private set; }
    public float MemPct { get; private set; }
    public double MemUsedGb { get; private set; }
    public double MemTotalGb { get; private set; }
    public float DiskPrimaryPct { get; private set; }
    public List<DriveUsageInfo> Drives { get; private set; }
    public float NetDownKbs { get; private set; }
    public float NetUpKbs { get; private set; }
    public string NetAdapter { get; private set; }
    public string NetIp { get; private set; }
    public string WifiSsid { get; private set; }
    public int WifiSignalPct { get; private set; }
    public string WifiBand { get; private set; }
    public bool NetConnected { get; private set; }
    public bool IsWifi { get; private set; }
    public int BatteryPct { get; private set; }
    public bool BatteryCharging { get; private set; }
    public bool HasBattery { get; private set; }
    public int BatteryRemainMin { get; private set; }
    public TimeSpan Uptime { get; private set; }
    public bool CapsLockOn { get; private set; }
    public bool NumLockOn { get; private set; }

    public readonly float[] CpuHistory = new float[HistoryLen];
    public readonly float[] MemHistory = new float[HistoryLen];
    public readonly float[] NetDownHistory = new float[HistoryLen];
    public readonly float[] NetUpHistory = new float[HistoryLen];

    ulong prevIdle, prevKern, prevUser;
    bool hasCpuPrev;
    long prevRx, prevTx;
    DateTime prevNetUtc = DateTime.MinValue;
    DateTime lastDriveUtc = DateTime.MinValue;
    DateTime lastSsidUtc = DateTime.MinValue;
    int ssidPolling;

    static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    static string DecodeNetshSegment(byte[] raw, int start, int length)
    {
        if (raw == null || length <= 0) return "";
        try
        {
            return StrictUtf8.GetString(raw, start, length).Trim();
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Default.GetString(raw, start, length).Trim();
        }
    }

    public WinPerformanceMonitor()
    {
        Drives = new List<DriveUsageInfo>();
        LogicalCores = Environment.ProcessorCount;
        CpuBrand = ReadCpuBrand();
        NetAdapter = "Offline";
        NetIp = "";
        WifiSsid = "";
        WifiSignalPct = 0;
        WifiBand = "";
        BatteryPct = 100;
        Sample();
    }

    static string ReadCpuBrand()
    {
        try
        {
            using (RegistryKey rk = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            {
                if (rk != null)
                {
                    string s = rk.GetValue("ProcessorNameString") as string;
                    if (!string.IsNullOrEmpty(s)) return s.Trim();
                }
            }
        }
        catch { }
        return "CPU (" + Environment.ProcessorCount + " threads)";
    }

    static ulong PackFt(FILETIME f) { return ((ulong)f.High << 32) | f.Low; }

    static void PushHist(float[] arr, float val)
    {
        Array.Copy(arr, 1, arr, 0, arr.Length - 1);
        arr[arr.Length - 1] = val;
    }

    public void Sample()
    {
        FILETIME fi, fk, fu;
        if (GetSystemTimes(out fi, out fk, out fu))
        {
            ulong idle = PackFt(fi), kern = PackFt(fk), user = PackFt(fu);
            if (hasCpuPrev)
            {
                ulong dIdle = idle >= prevIdle ? idle - prevIdle : 0;
                ulong dTot = (kern >= prevKern ? kern - prevKern : 0) + (user >= prevUser ? user - prevUser : 0);
                if (dTot > 0)
                    CpuPct = (float)Math.Max(0.0, Math.Min(100.0, (1.0 - ((double)dIdle / dTot)) * 100.0));
            }
            prevIdle = idle; prevKern = kern; prevUser = user; hasCpuPrev = true;
        }
        PushHist(CpuHistory, CpuPct);

        try
        {
            var ms = new MEMSTAT();
            if (GlobalMemoryStatusEx(ms) && ms.TotalPhys > 0)
            {
                MemTotalGb = ms.TotalPhys / (1024.0 * 1024.0 * 1024.0);
                MemUsedGb = (ms.TotalPhys - ms.AvailPhys) / (1024.0 * 1024.0 * 1024.0);
                MemPct = ms.MemLoad;
            }
        }
        catch { }
        PushHist(MemHistory, MemPct);

        try { Uptime = TimeSpan.FromMilliseconds(GetTickCount64()); } catch { }
        CapsLockOn = (Native.GetKeyState(0x14) & 1) != 0;
        NumLockOn = (Native.GetKeyState(0x90) & 1) != 0;

        try
        {
            Native.SYSTEM_POWER_STATUS ps;
            if (Native.GetSystemPowerStatus(out ps))
            {
                HasBattery = (ps.BatteryFlag & 128) == 0 && ps.BatteryLifePercent <= 100;
                BatteryPct = ps.BatteryLifePercent <= 100 ? (int)ps.BatteryLifePercent : 100;
                BatteryCharging = ps.ACLineStatus != 0;
                BatteryRemainMin = ps.BatteryLifeTime > 0 ? (ps.BatteryLifeTime / 60) : -1;
            }
        }
        catch { }

        DateTime now = DateTime.UtcNow;
        if ((now - lastDriveUtc).TotalSeconds >= 10.0)
        {
            lastDriveUtc = now;
            var list = new List<DriveUsageInfo>();
            try
            {
                DriveInfo[] dis = DriveInfo.GetDrives();
                for (int i = 0; i < dis.Length; i++)
                {
                    var d = dis[i];
                    if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize <= 0) continue;
                    double tot = d.TotalSize / (1024.0 * 1024.0 * 1024.0);
                    double used = (d.TotalSize - d.AvailableFreeSpace) / (1024.0 * 1024.0 * 1024.0);
                    double pct = Math.Max(0.0, Math.Min(100.0, (used / tot) * 100.0));
                    string lbl = "";
                    try { lbl = d.VolumeLabel ?? ""; } catch { }
                    list.Add(new DriveUsageInfo { Name = d.Name.TrimEnd('\\'), Label = lbl, UsedGb = used, TotalGb = tot, Pct = pct });
                }
            }
            catch { }
            Drives = list;
            DiskPrimaryPct = list.Count > 0 ? (float)list[0].Pct : 0f;
        }

        SampleNetwork(now);
    }

    static bool IsVirtualOrTunnelAdapter(NetworkInterface nic)
    {
        string combo = ((nic.Name ?? "") + " " + (nic.Description ?? "")).ToLowerInvariant();
        return combo.Contains("tailscale") || combo.Contains("wireguard") || combo.Contains("wintun")
            || combo.Contains("zerotier") || combo.Contains("vethernet") || combo.Contains("wsl")
            || combo.Contains("hyper-v") || combo.Contains("virtual") || combo.Contains("vmware")
            || combo.Contains("vbox") || combo.Contains("tap-") || combo.Contains("vpn")
            || combo.Contains("bluetooth") || combo.Contains("npcap");
    }

    void SampleNetwork(DateTime now)
    {
        long rx = 0, tx = 0;
        string bestName = "Offline";
        string bestIp = "";
        bool connected = false;
        bool wifi = false;
        int bestScore = int.MinValue;
        try
        {
            NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
            for (int i = 0; i < nics.Length; i++)
            {
                var nic = nics[i];
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                try
                {
                    var stats = nic.GetIPv4Statistics();
                    rx += stats.BytesReceived;
                    tx += stats.BytesSent;
                }
                catch { }
                try
                {
                    var props = nic.GetIPProperties();
                    string candIp = null;
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            candIp = ua.Address.ToString();
                            break;
                        }
                    }
                    if (string.IsNullOrEmpty(candIp)) continue;

                    int score = 0;
                    bool hasGateway = false;
                    foreach (GatewayIPAddressInformation gw in props.GatewayAddresses)
                    {
                        if (gw.Address != null && gw.Address.AddressFamily == AddressFamily.InterNetwork
                            && !string.Equals(gw.Address.ToString(), "0.0.0.0", StringComparison.Ordinal))
                        {
                            hasGateway = true;
                            break;
                        }
                    }
                    if (hasGateway) score += 100;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                        || nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet
                        || nic.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet)
                    {
                        score += 50;
                    }
                    if (!candIp.StartsWith("169.254.", StringComparison.Ordinal)) score += 20;
                    if (IsVirtualOrTunnelAdapter(nic)) score -= 80;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestIp = candIp;
                        bestName = nic.Name;
                        wifi = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                        connected = true;
                    }
                }
                catch { }
            }
        }
        catch { }

        if (prevNetUtc != DateTime.MinValue)
        {
            double dt = (now - prevNetUtc).TotalSeconds;
            if (dt > 0.15)
            {
                NetDownKbs = (float)Math.Max(0.0, ((rx - prevRx) / 1024.0) / dt);
                NetUpKbs = (float)Math.Max(0.0, ((tx - prevTx) / 1024.0) / dt);
            }
        }
        prevRx = rx; prevTx = tx; prevNetUtc = now;
        NetConnected = connected;
        NetAdapter = bestName;
        NetIp = bestIp;
        IsWifi = wifi;
        PushHist(NetDownHistory, NetDownKbs);
        PushHist(NetUpHistory, NetUpKbs);

        if (!wifi || !connected)
        {
            WifiSsid = "";
            WifiSignalPct = 0;
            WifiBand = "";
            return;
        }

        if ((lastSsidUtc == DateTime.MinValue || (now - lastSsidUtc).TotalSeconds >= 6.0)
            && Interlocked.Exchange(ref ssidPolling, 1) == 0)
        {
            lastSsidUtc = now;
            Task.Run(delegate
            {
                try
                {
                    var psi = new ProcessStartInfo("netsh", "wlan show interfaces");
                    psi.UseShellExecute = false;
                    psi.RedirectStandardOutput = true;
                    psi.CreateNoWindow = true;
                    using (Process p = Process.Start(psi))
                    {
                        byte[] raw;
                        using (var ms = new MemoryStream())
                        {
                            p.StandardOutput.BaseStream.CopyTo(ms);
                            raw = ms.ToArray();
                        }
                        p.WaitForExit(1500);
                        string foundSsid = "";
                        string foundProfile = "";
                        int foundSig = 0;
                        string foundBand = "";
                        int pos = 0;
                        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
                            pos = 3;
                        while (pos < raw.Length)
                        {
                            while (pos < raw.Length && (raw[pos] == 0x0D || raw[pos] == 0x0A)) pos++;
                            if (pos >= raw.Length) break;
                            int lineStart = pos;
                            while (pos < raw.Length && raw[pos] != 0x0D && raw[pos] != 0x0A) pos++;
                            int lineEnd = pos;
                            int colon = Array.IndexOf(raw, (byte)':', lineStart, lineEnd - lineStart);
                            if (colon <= lineStart) continue;
                            string k = DecodeNetshSegment(raw, lineStart, colon - lineStart);
                            string val = DecodeNetshSegment(raw, colon + 1, lineEnd - (colon + 1));
                            if (string.Equals(k, "SSID", StringComparison.OrdinalIgnoreCase))
                            {
                                if (!string.IsNullOrEmpty(val)) foundSsid = val;
                            }
                            else if (k.StartsWith("Profile", StringComparison.OrdinalIgnoreCase) || k.StartsWith("Profil", StringComparison.OrdinalIgnoreCase))
                            {
                                if (!string.IsNullOrEmpty(val)) foundProfile = val;
                            }
                            else if (k.StartsWith("Signal", StringComparison.OrdinalIgnoreCase) || k.StartsWith("Sinyal", StringComparison.OrdinalIgnoreCase))
                            {
                                string digits = "";
                                for (int c = 0; c < val.Length; c++)
                                    if (char.IsDigit(val[c])) digits += val[c];
                                int pct;
                                if (int.TryParse(digits, out pct)) foundSig = Math.Max(0, Math.Min(100, pct));
                            }
                            else if (k.StartsWith("Band", StringComparison.OrdinalIgnoreCase) || k.StartsWith("Bant", StringComparison.OrdinalIgnoreCase))
                            {
                                if (!string.IsNullOrEmpty(val)) foundBand = val;
                            }
                        }
                        if (string.IsNullOrEmpty(foundSsid)) foundSsid = foundProfile;
                        WifiSsid = foundSsid;
                        WifiSignalPct = foundSig;
                        WifiBand = foundBand;
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref ssidPolling, 0); }
            });
        }
    }
}

sealed class WinAppEntry
{
    public string Name;
    public string Subtitle;
    public string LaunchPath;
    public string SearchKey;
}

sealed class WinAppIndexer
{
    readonly object sync = new object();
    List<WinAppEntry> entries = new List<WinAppEntry>();
    bool started;

    public void EnsureIndexedAsync()
    {
        lock (sync)
        {
            if (started) return;
            started = true;
        }
        Task.Run(delegate { ScanAll(); });
    }

    void ScanAll()
    {
        var map = new Dictionary<string, WinAppEntry>(StringComparer.OrdinalIgnoreCase);
        AddBuiltin(map, "Settings", "Windows System Settings", "ms-settings:");
        AddBuiltin(map, "File Explorer", "Browse files & folders", "explorer.exe");
        AddBuiltin(map, "Task Manager", "Processes & performance", "taskmgr.exe");
        AddBuiltin(map, "Windows Terminal", "Command line & shells", "wt.exe");
        AddBuiltin(map, "PowerShell", "Windows PowerShell", "powershell.exe");
        AddBuiltin(map, "Command Prompt", "cmd.exe console", "cmd.exe");
        AddBuiltin(map, "Notepad", "Plain text editor", "notepad.exe");
        AddBuiltin(map, "Calculator", "Windows Calculator", "calc.exe");
        AddBuiltin(map, "Paint", "Image editor", "mspaint.exe");
        AddBuiltin(map, "Snipping Tool", "Screen capture", "ms-screenclip:");
        AddBuiltin(map, "Control Panel", "Classic system settings", "control.exe");

        string[] roots = new string[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs)
        };
        for (int r = 0; r < roots.Length; r++)
        {
            if (string.IsNullOrEmpty(roots[r]) || !Directory.Exists(roots[r])) continue;
            ScanDirectory(roots[r], map, 0);
        }

        var sorted = new List<WinAppEntry>(map.Values);
        sorted.Sort(delegate(WinAppEntry a, WinAppEntry b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
        lock (sync) { entries = sorted; }
    }

    static void AddBuiltin(Dictionary<string, WinAppEntry> map, string name, string sub, string target)
    {
        if (map.ContainsKey(name)) return;
        map[name] = new WinAppEntry { Name = name, Subtitle = sub, LaunchPath = target, SearchKey = (name + " " + sub + " " + target).ToLowerInvariant() };
    }

    static void ScanDirectory(string dir, Dictionary<string, WinAppEntry> map, int depth)
    {
        if (depth > 4) return;
        try
        {
            string[] files = Directory.GetFiles(dir, "*.lnk");
            for (int i = 0; i < files.Length; i++)
            {
                string f = files[i];
                string name = Path.GetFileNameWithoutExtension(f);
                if (string.IsNullOrEmpty(name)) continue;
                string low = name.ToLowerInvariant();
                if (low.Contains("uninstall") || low.Contains("readme") || low.Contains("help") || low.Contains("manual") || low.Contains("website"))
                    continue;
                if (map.ContainsKey(name)) continue;
                string folder = Path.GetFileName(dir) ?? "Application";
                map[name] = new WinAppEntry
                {
                    Name = name,
                    Subtitle = folder,
                    LaunchPath = f,
                    SearchKey = (name + " " + folder).ToLowerInvariant()
                };
            }
            string[] subDirs = Directory.GetDirectories(dir);
            for (int i = 0; i < subDirs.Length; i++)
                ScanDirectory(subDirs[i], map, depth + 1);
        }
        catch { }
    }

    public List<WinAppEntry> Search(string query, int limit)
    {
        List<WinAppEntry> snap;
        lock (sync) { snap = entries; }
        var res = new List<WinAppEntry>();
        string q = (query ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(q))
        {
            for (int i = 0; i < snap.Count && res.Count < limit; i++) res.Add(snap[i]);
            return res;
        }
        var scored = new List<KeyValuePair<int, WinAppEntry>>();
        for (int i = 0; i < snap.Count; i++)
        {
            var e = snap[i];
            int sc = Score(e.Name.ToLowerInvariant(), e.SearchKey, q);
            if (sc > 0) scored.Add(new KeyValuePair<int, WinAppEntry>(sc, e));
        }
        scored.Sort(delegate(KeyValuePair<int, WinAppEntry> a, KeyValuePair<int, WinAppEntry> b)
        {
            int c = b.Key.CompareTo(a.Key);
            return c != 0 ? c : string.Compare(a.Value.Name, b.Value.Name, StringComparison.OrdinalIgnoreCase);
        });
        for (int i = 0; i < scored.Count && res.Count < limit; i++) res.Add(scored[i].Value);
        return res;
    }

    static int Score(string name, string full, string q)
    {
        if (name == q) return 1000;
        if (name.StartsWith(q, StringComparison.Ordinal)) return 700 - name.Length;
        int idx = name.IndexOf(q, StringComparison.Ordinal);
        if (idx >= 0) return 500 - idx * 3;
        if (full.IndexOf(q, StringComparison.Ordinal) >= 0) return 260;
        int qi = 0;
        for (int i = 0; i < name.Length && qi < q.Length; i++)
            if (name[i] == q[qi]) qi++;
        return qi == q.Length ? 150 - name.Length : 0;
    }

    public static bool Launch(WinAppEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.LaunchPath)) return false;
        try
        {
            Process.Start(new ProcessStartInfo(entry.LaunchPath) { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }
}

sealed class WinExpressionEvaluator
{
    string src;
    int pos;

    public static bool TryEvaluate(string raw, out string formatted)
    {
        formatted = "";
        if (string.IsNullOrEmpty(raw)) return false;
        string s = raw.Trim();
        bool explicitMath = false;
        if (s.StartsWith("=")) { s = s.Substring(1).Trim(); explicitMath = true; }
        else if (s.StartsWith(">calc ", StringComparison.OrdinalIgnoreCase)) { s = s.Substring(6).Trim(); explicitMath = true; }
        if (string.IsNullOrEmpty(s)) return false;

        if (!explicitMath)
        {
            bool hasDigit = false, hasOp = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= '0' && c <= '9') hasDigit = true;
                else if (c == '+' || c == '-' || c == '*' || c == '/' || c == '^' || c == '%' || c == '(') hasOp = true;
            }
            if (!hasDigit || !hasOp) return false;
        }

        try
        {
            var eval = new WinExpressionEvaluator { src = s, pos = 0 };
            double val = eval.ParseAddSub();
            eval.SkipWs();
            if (eval.pos < eval.src.Length || double.IsNaN(val) || double.IsInfinity(val)) return false;
            if (Math.Abs(val - Math.Round(val)) < 1e-10 && Math.Abs(val) < 1e14)
                formatted = Math.Round(val).ToString("0", CultureInfo.InvariantCulture);
            else
                formatted = val.ToString("0.######", CultureInfo.InvariantCulture);
            return true;
        }
        catch { return false; }
    }

    void SkipWs() { while (pos < src.Length && char.IsWhiteSpace(src[pos])) pos++; }

    double ParseAddSub()
    {
        double v = ParseMulDiv();
        while (true)
        {
            SkipWs();
            if (pos < src.Length && src[pos] == '+') { pos++; v += ParseMulDiv(); }
            else if (pos < src.Length && src[pos] == '-') { pos++; v -= ParseMulDiv(); }
            else break;
        }
        return v;
    }

    double ParseMulDiv()
    {
        double v = ParsePow();
        while (true)
        {
            SkipWs();
            if (pos < src.Length && src[pos] == '*') { pos++; v *= ParsePow(); }
            else if (pos < src.Length && src[pos] == '/') { pos++; v /= ParsePow(); }
            else if (pos < src.Length && src[pos] == '%') { pos++; v %= ParsePow(); }
            else break;
        }
        return v;
    }

    double ParsePow()
    {
        double v = ParseUnary();
        SkipWs();
        if (pos < src.Length && src[pos] == '^')
        {
            pos++;
            v = Math.Pow(v, ParsePow());
        }
        return v;
    }

    double ParseUnary()
    {
        SkipWs();
        if (pos < src.Length && src[pos] == '+') { pos++; return ParseUnary(); }
        if (pos < src.Length && src[pos] == '-') { pos++; return -ParseUnary(); }
        return ParsePrimary();
    }

    double ParsePrimary()
    {
        SkipWs();
        if (pos >= src.Length) throw new FormatException();
        if (src[pos] == '(')
        {
            pos++;
            double inner = ParseAddSub();
            SkipWs();
            if (pos >= src.Length || src[pos] != ')') throw new FormatException();
            pos++;
            return inner;
        }
        if (char.IsLetter(src[pos]))
        {
            int start = pos;
            while (pos < src.Length && char.IsLetter(src[pos])) pos++;
            string ident = src.Substring(start, pos - start).ToLowerInvariant();
            if (ident == "pi") return Math.PI;
            if (ident == "e") return Math.E;
            SkipWs();
            if (pos >= src.Length || src[pos] != '(') throw new FormatException();
            pos++;
            double arg = ParseAddSub();
            SkipWs();
            if (pos >= src.Length || src[pos] != ')') throw new FormatException();
            pos++;
            if (ident == "sqrt") return Math.Sqrt(arg);
            if (ident == "abs") return Math.Abs(arg);
            if (ident == "sin") return Math.Sin(arg);
            if (ident == "cos") return Math.Cos(arg);
            if (ident == "tan") return Math.Tan(arg);
            if (ident == "log") return Math.Log10(arg);
            if (ident == "ln") return Math.Log(arg);
            if (ident == "round") return Math.Round(arg);
            if (ident == "floor") return Math.Floor(arg);
            if (ident == "ceil") return Math.Ceiling(arg);
            throw new FormatException();
        }
        int numStart = pos;
        bool hasDot = false;
        while (pos < src.Length && (char.IsDigit(src[pos]) || (!hasDot && src[pos] == '.')))
        {
            if (src[pos] == '.') hasDot = true;
            pos++;
        }
        if (pos == numStart) throw new FormatException();
        return double.Parse(src.Substring(numStart, pos - numStart), CultureInfo.InvariantCulture);
    }
}

static class WinPowerActions
{
    [DllImport("user32.dll")] static extern bool LockWorkStation();
    [DllImport("user32.dll")] static extern bool ExitWindowsEx(uint uFlags, uint dwReason);
    [DllImport("powrprof.dll")] static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint esFlags);

    const uint ES_CONTINUOUS = 0x80000000;
    const uint ES_SYSTEM_REQUIRED = 0x00000001;
    const uint ES_DISPLAY_REQUIRED = 0x00000002;

    public static bool KeepAwakeActive { get; private set; }
    public static DateTime KeepAwakeSinceUtc { get; private set; }

    public static void Lock() { try { LockWorkStation(); } catch { } }
    public static void Sleep() { try { SetSuspendState(false, false, false); } catch { } }
    public static void Logout() { try { ExitWindowsEx(0, 0); } catch { } }
    public static void Reboot() { try { Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false }); } catch { } }
    public static void Shutdown() { try { Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false }); } catch { } }

    public static void SetKeepAwake(bool enabled)
    {
        KeepAwakeActive = enabled;
        KeepAwakeSinceUtc = enabled ? DateTime.UtcNow : DateTime.MinValue;
        try
        {
            SetThreadExecutionState(enabled ? (ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED) : ES_CONTINUOUS);
        }
        catch { }
    }

    public static void OpenSnippingTool()
    {
        try { Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true }); } catch { }
    }

    public static void OpenWifiSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-availablenetworks:") { UseShellExecute = true });
        }
        catch
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:network-wifi") { UseShellExecute = true }); } catch { }
        }
    }

    public static bool CaptureFullScreen(out string savedPath)
    {
        savedPath = "";
        try
        {
            Rectangle b = Screen.PrimaryScreen.Bounds;
            using (var bmp = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                    g.CopyFromScreen(b.Left, b.Top, 0, 0, b.Size, CopyPixelOperation.SourceCopy);
                string picDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "DiyarDesk");
                Directory.CreateDirectory(picDir);
                savedPath = Path.Combine(picDir, "caelestia-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                bmp.Save(savedPath, ImageFormat.Png);
                try { Clipboard.SetImage((Image)bmp.Clone()); } catch { }
                return true;
            }
        }
        catch { return false; }
    }
}

sealed class WinAppBarHelper : NativeWindow, IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct ABData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public Native.RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")]
    static extern IntPtr SHAppBarMessage(uint dwMessage, ref ABData pData);

    const uint ABM_NEW = 0;
    const uint ABM_REMOVE = 1;
    const uint ABM_QUERYPOS = 2;
    const uint ABM_SETPOS = 3;
    const uint ABE_LEFT = 0;
    const uint ABE_TOP = 1;
    const uint ABE_RIGHT = 2;
    const uint ABE_BOTTOM = 3;

    bool registered;
    bool disposed;

    public WinAppBarHelper()
    {
        var cp = new CreateParams();
        cp.Style = Native.WS_POPUP;
        cp.ExStyle = Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        CreateHandle(cp);
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    void OnProcessExit(object sender, EventArgs e)
    {
        Remove();
    }

    public void SetReservedLeftWidth(Screen scr, int widthPx)
    {
        SetReservedEdge(scr, ABE_LEFT, widthPx);
    }

    public void SetReservedTopHeight(Screen scr, int heightPx)
    {
        SetReservedEdge(scr, ABE_TOP, heightPx);
    }

    public void SetReservedRightWidth(Screen scr, int widthPx)
    {
        SetReservedEdge(scr, ABE_RIGHT, widthPx);
    }

    public void SetReservedBottomHeight(Screen scr, int heightPx)
    {
        SetReservedEdge(scr, ABE_BOTTOM, heightPx);
    }

    void SetReservedEdge(Screen scr, uint edge, int sizePx)
    {
        if (disposed || scr == null || sizePx <= 0) { Remove(); return; }
        try
        {
            var abd = new ABData();
            abd.cbSize = Marshal.SizeOf(typeof(ABData));
            abd.hWnd = Handle;
            if (!registered)
            {
                abd.uCallbackMessage = 0x8021;
                SHAppBarMessage(ABM_NEW, ref abd);
                registered = true;
            }
            Rectangle b = scr.Bounds;
            abd.uEdge = edge;
            if (edge == ABE_LEFT)
                abd.rc = new Native.RECT { Left = b.Left, Top = b.Top, Right = b.Left + sizePx, Bottom = b.Bottom };
            else if (edge == ABE_TOP)
                abd.rc = new Native.RECT { Left = b.Left, Top = b.Top, Right = b.Right, Bottom = b.Top + sizePx };
            else if (edge == ABE_RIGHT)
                abd.rc = new Native.RECT { Left = b.Right - sizePx, Top = b.Top, Right = b.Right, Bottom = b.Bottom };
            else
                abd.rc = new Native.RECT { Left = b.Left, Top = b.Bottom - sizePx, Right = b.Right, Bottom = b.Bottom };

            SHAppBarMessage(ABM_QUERYPOS, ref abd);

            if (edge == ABE_LEFT) abd.rc.Right = abd.rc.Left + sizePx;
            else if (edge == ABE_TOP) abd.rc.Bottom = abd.rc.Top + sizePx;
            else if (edge == ABE_RIGHT) abd.rc.Left = abd.rc.Right - sizePx;
            else abd.rc.Top = abd.rc.Bottom - sizePx;

            SHAppBarMessage(ABM_SETPOS, ref abd);
        }
        catch { }
    }

    public void Remove()
    {
        if (!registered) return;
        registered = false;
        try
        {
            var abd = new ABData();
            abd.cbSize = Marshal.SizeOf(typeof(ABData));
            abd.hWnd = Handle;
            SHAppBarMessage(ABM_REMOVE, ref abd);
        }
        catch { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        Remove();
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}

sealed class WinTaskbarController : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct ABData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public Native.RECT rc;
        public IntPtr lParam;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool ShowWindowAsync(IntPtr h, int cmd);

    [DllImport("shell32.dll")]
    static extern IntPtr SHAppBarMessage(uint dwMessage, ref ABData pData);

    const int SW_HIDE = 0;
    const int SW_SHOW = 5;
    const uint ABM_GETSTATE = 4;
    const uint ABM_SETSTATE = 10;
    const long ABS_AUTOHIDE = 1;
    const int ERROR_ACCESS_DENIED = 5;

    bool active;
    bool savedAutoHideValid;
    bool origAutoHide;
    readonly HashSet<IntPtr> hiddenHwnds = new HashSet<IntPtr>();
    bool disposed;

    public WinTaskbarController()
    {
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    void OnProcessExit(object sender, EventArgs e)
    {
        Restore();
    }

    static List<IntPtr> FindTaskbarWindows(out IntPtr primaryTray)
    {
        var list = new List<IntPtr>();
        primaryTray = Native.FindWindow("Shell_TrayWnd", null);
        uint primaryPid = 0;
        if (primaryTray != IntPtr.Zero)
        {
            list.Add(primaryTray);
            Native.GetWindowThreadProcessId(primaryTray, out primaryPid);
        }
        Native.EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (h == IntPtr.Zero || list.Contains(h)) return true;
            var sb = new StringBuilder(64);
            Native.GetClassName(h, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls == "Shell_SecondaryTrayWnd")
            {
                list.Add(h);
            }
            else if (cls == "topbar")
            {
                uint pid = 0;
                Native.GetWindowThreadProcessId(h, out pid);
                if (primaryPid == 0 || pid == primaryPid) list.Add(h);
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static void ApplyAutoHide(IntPtr tray, bool autoHide)
    {
        if (tray == IntPtr.Zero) return;
        try
        {
            var abd = new ABData();
            abd.cbSize = Marshal.SizeOf(typeof(ABData));
            abd.hWnd = tray;
            abd.lParam = new IntPtr(autoHide ? ABS_AUTOHIDE : 0L);
            SHAppBarMessage(ABM_SETSTATE, ref abd);
        }
        catch { }
    }

    public bool SetHidden(bool hide, out bool accessDenied)
    {
        accessDenied = false;
        if (disposed || !hide)
        {
            Restore();
            return true;
        }
        IntPtr primary;
        List<IntPtr> wins = FindTaskbarWindows(out primary);
        if (!savedAutoHideValid && primary != IntPtr.Zero)
        {
            try
            {
                var abd = new ABData();
                abd.cbSize = Marshal.SizeOf(typeof(ABData));
                abd.hWnd = primary;
                long st = SHAppBarMessage(ABM_GETSTATE, ref abd).ToInt64();
                origAutoHide = (st & ABS_AUTOHIDE) != 0;
                savedAutoHideValid = true;
            }
            catch { }
        }
        if (primary != IntPtr.Zero && !origAutoHide)
            ApplyAutoHide(primary, true);

        for (int i = 0; i < wins.Count; i++)
        {
            IntPtr h = wins[i];
            if (!ShowWindowAsync(h, SW_HIDE))
            {
                if (Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED)
                    accessDenied = true;
            }
            else
            {
                hiddenHwnds.Add(h);
            }
        }
        active = true;
        return !accessDenied;
    }

    public void EnforceHidden()
    {
        if (!active || disposed) return;
        IntPtr primary;
        List<IntPtr> wins = FindTaskbarWindows(out primary);
        for (int i = 0; i < wins.Count; i++)
        {
            IntPtr h = wins[i];
            if (Native.IsWindowVisible(h))
            {
                if (ShowWindowAsync(h, SW_HIDE))
                    hiddenHwnds.Add(h);
            }
        }
    }

    public void Restore()
    {
        if (!active && hiddenHwnds.Count == 0 && !savedAutoHideValid) return;
        active = false;
        try
        {
            IntPtr primary;
            List<IntPtr> wins = FindTaskbarWindows(out primary);
            for (int i = 0; i < wins.Count; i++)
                ShowWindowAsync(wins[i], SW_SHOW);
            foreach (IntPtr h in hiddenHwnds)
            {
                if (Native.IsWindow(h)) ShowWindowAsync(h, SW_SHOW);
            }
            hiddenHwnds.Clear();
            if (savedAutoHideValid)
            {
                if (primary != IntPtr.Zero && !origAutoHide)
                    ApplyAutoHide(primary, false);
                savedAutoHideValid = false;
            }
        }
        catch { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        Restore();
    }
}

sealed class WinSuperKeyHook : IDisposable
{
    [DllImport("user32.dll")]
    static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    const byte VK_LWIN = 0x5B;
    const byte VK_RWIN = 0x5C;
    const byte VK_DUMMY = 0xE8;
    const int VK_SHIFT = 0x10;
    const int VK_CONTROL = 0x11;
    const int VK_MENU = 0x12;
    const uint LLKHF_INJECTED = 0x00000010;
    const uint KEYEVENTF_KEYUP = 0x0002;

    readonly Action onSuperTap;
    readonly object sync = new object();

    Thread thread;
    uint threadId;
    IntPtr hookHandle;
    Native.LowLevelKeyboardProc hookProc;
    volatile bool paused;
    bool disposed;

    // Hook-thread only state
    bool winDown;
    uint activeWinVk;
    uint winDownTick;
    bool otherKeyPressed;

    public WinSuperKeyHook(Action onSuperTap)
    {
        this.onSuperTap = onSuperTap;
    }

    public void SetPaused(bool value)
    {
        paused = value;
    }

    public void Start()
    {
        lock (sync)
        {
            if (disposed || thread != null) return;
            var ready = new ManualResetEvent(false);
            thread = new Thread(delegate() { RunLoop(ready); });
            thread.IsBackground = true;
            thread.Name = "DiyarCaelestiaSuperHook";
            thread.Start();
            try { ready.WaitOne(1500); } catch { }
            ready.Close();
        }
    }

    public void Stop()
    {
        Thread t;
        uint tid;
        lock (sync)
        {
            t = thread;
            tid = threadId;
            thread = null;
            threadId = 0;
        }
        if (tid != 0)
        {
            try { Native.PostThreadMessage(tid, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
        if (t != null && t != Thread.CurrentThread)
        {
            try { t.Join(400); } catch { }
        }
    }

    void RunLoop(ManualResetEvent ready)
    {
        Native.MSG msg;
        Native.PeekMessage(out msg, IntPtr.Zero, 0, 0, Native.PM_NOREMOVE);
        threadId = Native.GetCurrentThreadId();
        hookProc = HookProc;
        winDown = false;
        activeWinVk = 0;
        otherKeyPressed = false;
        hookHandle = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, hookProc, Native.GetModuleHandle(null), 0);
        try { ready.Set(); } catch { }

        try
        {
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) { }
        }
        finally
        {
            if (hookHandle != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(hookHandle);
                hookHandle = IntPtr.Zero;
            }
            hookProc = null;
            threadId = 0;
        }
    }

    IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var kb = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
            if ((kb.flags & LLKHF_INJECTED) == 0)
            {
                int msg = wParam.ToInt32();
                bool isDown = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;
                bool isUp = msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP;

                if (kb.vkCode == VK_LWIN || kb.vkCode == VK_RWIN)
                {
                    if (isDown)
                    {
                        if (!winDown)
                        {
                            winDown = true;
                            activeWinVk = kb.vkCode;
                            winDownTick = kb.time;
                            otherKeyPressed =
                                (Native.GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0 ||
                                (Native.GetAsyncKeyState(VK_MENU) & 0x8000) != 0 ||
                                (Native.GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
                        }
                    }
                    else if (isUp && winDown && kb.vkCode == activeWinVk)
                    {
                        bool solo = !otherKeyPressed && !paused && unchecked(kb.time - winDownTick) <= 1000u;
                        winDown = false;
                        activeWinVk = 0;
                        otherKeyPressed = false;
                        if (solo)
                        {
                            // Mask the solo Win release with an unassigned keystroke so Start Menu stays closed
                            // while Win key-down/up passes through cleanly for normal Win+Key chords.
                            keybd_event(VK_DUMMY, 0, 0, UIntPtr.Zero);
                            keybd_event(VK_DUMMY, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                            ThreadPool.QueueUserWorkItem(delegate
                            {
                                try { if (onSuperTap != null) onSuperTap(); }
                                catch { }
                            });
                        }
                    }
                }
                else if (winDown && isDown)
                {
                    otherKeyPressed = true;
                }
            }
        }
        return Native.CallNextHookEx(hookHandle, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
    }
}
