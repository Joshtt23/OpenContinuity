// "Fold Camera" for every PC app: a Windows 11 virtual camera (MFCreateVirtualCamera, no kernel driver) backed by our
// media source DLL (desktop/foldlink/VirtualCamera, CLSID below, registered by install-virtual-camera.ps1). The source
// gets its frames from CameraFeature's webcam pipe. Everything here runs on one dedicated MTA thread; failures are
// logged and never reach the tray.
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FoldLink;

static class VirtualCamera
{
    public const string Clsid = "{50E90EC3-0E31-4D67-A26F-EACA7E70CE67}";
    public const string FriendlyName = "Fold Camera";
    /// Registry value the media source reads (IMFVirtualCamera::AddRegistryEntry, before Start): the user SID whose pipe
    /// \\.\pipe\CustomGalaxy.FoldLink.VCam.<SID> it connects to and whose server process it trusts.
    public const string SidEntryName = "FoldLinkUserSid";
    /// AddRegistryEntry's SubkeyPath (null for now). The one place to change once the media source confirms it.
    public const string? SidEntrySubkey = null;
    const uint REG_SZ = 1;
    /// IMFAttributes string on the virtual camera: the user SID. The media source's primary way to find the pipe.
    public static readonly Guid SidAttribute = new("AC454080-D706-4551-AD52-99A40CF95A9B");

    // mfvirtualcamera.h
    const int MFVirtualCameraType_SoftwareCameraSource = 0, MFVirtualCameraLifetime_Session = 0, MFVirtualCameraAccess_CurrentUser = 0;
    const int MF_VERSION = 0x00020070, MFSTARTUP_FULL = 0;

    [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFShutdown();
    [DllImport("mfsensorgroup.dll", ExactSpelling = true)]
    static extern int MFCreateVirtualCamera(int type, int lifetime, int access,
        [MarshalAs(UnmanagedType.LPWStr)] string friendlyName, [MarshalAs(UnmanagedType.LPWStr)] string sourceId,
        IntPtr categories, uint categoryCount, out IMFVirtualCamera virtualCamera);

    /// The media source DLL is registered (read-only check; install-virtual-camera.ps1 registers it).
    public static bool Installed
    {
        get
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\CLSID\{Clsid}\InprocServer32");
                return k?.GetValue(null) is string path && File.Exists(Environment.ExpandEnvironmentVariables(path));
            }
            catch { return false; }
        }
    }

    static readonly BlockingCollection<Action> _work = new();
    static Thread? _thread;
    static IMFVirtualCamera? _cam;
    static bool _mfStarted;

    /// Create and start the camera (no-op if it exists), telling the source which user's pipe to use.
    public static void Enable(string userSid) => Post(() =>
    {
        if (_cam != null) return;
        if (!_mfStarted) { Check(MFStartup(MF_VERSION, MFSTARTUP_FULL), "MFStartup"); _mfStarted = true; }
        Check(MFCreateVirtualCamera(MFVirtualCameraType_SoftwareCameraSource, MFVirtualCameraLifetime_Session,
                                    MFVirtualCameraAccess_CurrentUser, FriendlyName, Clsid, IntPtr.Zero, 0, out var cam), "MFCreateVirtualCamera");
        try
        {
            // primary: an attribute on the camera (IMFAttributes::SetString); failure = no camera
            var key = SidAttribute;
            Check(cam.SetString(ref key, userSid), "IMFAttributes.SetString(SID)");
            // secondary: the device-interface registry value (REG_SZ, UTF-16 incl. the terminating NUL); failure is logged
            byte[] sz = System.Text.Encoding.Unicode.GetBytes(userSid + "\0");
            var pin = GCHandle.Alloc(sz, GCHandleType.Pinned);
            try { Check(cam.AddRegistryEntry(SidEntryName, SidEntrySubkey, REG_SZ, pin.AddrOfPinnedObject(), (uint)sz.Length), "IMFVirtualCamera.AddRegistryEntry"); }
            catch (Exception e) { Paths.Log("virtual camera: " + e.Message); }
            finally { pin.Free(); }
            Check(cam.Start(IntPtr.Zero), "IMFVirtualCamera.Start");
        }
        catch { try { cam.Shutdown(); } catch { } Marshal.ReleaseComObject(cam); throw; }
        _cam = cam;
        Paths.Log("virtual camera started");
    });

    /// Remove the camera (it disappears from every app).
    public static void Disable() => Post(RemoveNow);

    /// At exit: remove the camera and stop the thread, waiting at most timeoutMs.
    public static void Exit(int timeoutMs = 3000)
    {
        if (_thread == null) return;
        Post(() => { RemoveNow(); if (_mfStarted) { MFShutdown(); _mfStarted = false; } });
        _work.CompleteAdding();
        _thread.Join(timeoutMs);
    }

    static void RemoveNow()
    {
        var cam = _cam; _cam = null;
        if (cam == null) return;
        try { Check(cam.Remove(), "IMFVirtualCamera.Remove"); } catch (Exception e) { Paths.Log("virtual camera: " + e.Message); }
        try { cam.Shutdown(); } catch { }
        Marshal.ReleaseComObject(cam);
        Paths.Log("virtual camera removed");
    }

    static void Post(Action a)
    {
        lock (_work)
        {
            if (_thread == null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "FoldLink virtual camera" };
                _thread.SetApartmentState(ApartmentState.MTA);
                _thread.Start();
            }
        }
        try { _work.Add(a); } catch (InvalidOperationException) { }   // exiting
    }

    static void Run()
    {
        foreach (var a in _work.GetConsumingEnumerable())
        {
            try { a(); } catch (Exception e) { Paths.Log("virtual camera: " + e.Message); }
        }
    }

    static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException($"{what} failed 0x{hr:X8}", hr);
    }
}

/// IMFVirtualCamera (mfvirtualcamera.h, Windows SDK 10.0.26100). It derives from IMFAttributes, so its vtable starts
/// with IUnknown (3 slots, implicit here) and all 30 IMFAttributes methods in header order; only then come
/// AddDeviceSourceInfo (slot 33) ... Shutdown (slot 43). Signatures use IntPtr for what FoldLink never calls.
[ComImport, Guid("1C08A864-EF6C-4C75-AF59-5F2D68DA9563"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMFVirtualCamera
{
    // ---- IMFAttributes ----
    [PreserveSig] int GetItem(ref Guid key, IntPtr pValue);
    [PreserveSig] int GetItemType(ref Guid key, out int type);
    [PreserveSig] int CompareItem(ref Guid key, IntPtr value, out int result);
    [PreserveSig] int Compare(IntPtr theirs, int matchType, out int result);
    [PreserveSig] int GetUINT32(ref Guid key, out uint value);
    [PreserveSig] int GetUINT64(ref Guid key, out ulong value);
    [PreserveSig] int GetDouble(ref Guid key, out double value);
    [PreserveSig] int GetGUID(ref Guid key, out Guid value);
    [PreserveSig] int GetStringLength(ref Guid key, out uint length);
    [PreserveSig] int GetString(ref Guid key, IntPtr buffer, uint bufferChars, out uint length);
    [PreserveSig] int GetAllocatedString(ref Guid key, out IntPtr value, out uint length);
    [PreserveSig] int GetBlobSize(ref Guid key, out uint size);
    [PreserveSig] int GetBlob(ref Guid key, IntPtr buffer, uint bufferSize, out uint size);
    [PreserveSig] int GetAllocatedBlob(ref Guid key, out IntPtr buffer, out uint size);
    [PreserveSig] int GetUnknown(ref Guid key, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int SetItem(ref Guid key, IntPtr value);
    [PreserveSig] int DeleteItem(ref Guid key);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32(ref Guid key, uint value);
    [PreserveSig] int SetUINT64(ref Guid key, ulong value);
    [PreserveSig] int SetDouble(ref Guid key, double value);
    [PreserveSig] int SetGUID(ref Guid key, ref Guid value);
    [PreserveSig] int SetString(ref Guid key, [MarshalAs(UnmanagedType.LPWStr)] string value);
    [PreserveSig] int SetBlob(ref Guid key, IntPtr buffer, uint size);
    [PreserveSig] int SetUnknown(ref Guid key, IntPtr unknown);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(out uint items);
    [PreserveSig] int GetItemByIndex(uint index, out Guid key, IntPtr pValue);
    [PreserveSig] int CopyAllItems(IntPtr dest);
    // ---- IMFVirtualCamera ----
    [PreserveSig] int AddDeviceSourceInfo([MarshalAs(UnmanagedType.LPWStr)] string deviceSourceInfo);
    [PreserveSig] int AddProperty(IntPtr devPropKey, uint type, IntPtr data, uint cbData);
    [PreserveSig] int AddRegistryEntry([MarshalAs(UnmanagedType.LPWStr)] string entryName, [MarshalAs(UnmanagedType.LPWStr)] string? subkeyPath, uint regType, IntPtr data, uint cbData);
    [PreserveSig] int Start(IntPtr callback);
    [PreserveSig] int Stop();
    [PreserveSig] int Remove();
    [PreserveSig] int GetMediaSource(out IntPtr mediaSource);
    [PreserveSig] int SendCameraProperty(ref Guid propertySet, uint propertyId, uint propertyFlags, IntPtr payload, uint payloadLength, IntPtr data, uint dataLength, out uint dataWritten);
    [PreserveSig] int CreateSyncEvent(ref Guid kseventSet, uint kseventId, uint kseventFlags, IntPtr eventHandle, out IntPtr syncObject);
    [PreserveSig] int CreateSyncSemaphore(ref Guid kseventSet, uint kseventId, uint kseventFlags, IntPtr semaphoreHandle, int semaphoreAdjustment, out IntPtr syncObject);
    [PreserveSig] int Shutdown();
}
