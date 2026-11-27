using System;
using System.Runtime.InteropServices;

namespace SOUNDAXA;

internal static class AudioPolicyConfig
{
    const string DEVINTERFACE_AUDIO_RENDER = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    const string MMDEVAPI_TOKEN = @"\\?\SWD#MMDEVAPI#";
    const int E_INVALIDARG = unchecked((int)0x80070057);

    public static bool SetDefaultEndpoint(uint processId, string deviceId)
    {
        var packaged = GenerateDeviceId(deviceId);
        var hr = TrySet(processId, packaged, clear: false);
        Dbg.Log("audiopolicy", $"SetDefaultEndpoint pid={processId} packaged={packaged} hr=0x{hr:X8}");
        if (hr == E_INVALIDARG)
        {
            var hr2 = TrySet(processId, deviceId, clear: false);
            Dbg.Log("audiopolicy", $"SetDefaultEndpoint raw-fallback pid={processId} raw={deviceId} hr=0x{hr2:X8}");
            if (hr2 == 0) return true;
            if (hr2 == E_INVALIDARG) return false; // PROCESS_NO_AUDIO / no session yet
            Marshal.ThrowExceptionForHR(hr2);
        }
        if (hr == 0) return true;
        if (hr == E_INVALIDARG) return false;
        Marshal.ThrowExceptionForHR(hr);
        return false;
    }

    public static void ClearDefaultEndpoint(uint processId)
    {
        var hr = TrySet(processId, "", clear: true);
        Dbg.Log("audiopolicy", $"ClearDefaultEndpoint pid={processId} hr=0x{hr:X8}");
    }

    static string GenerateDeviceId(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return "";
        if (deviceId.StartsWith(MMDEVAPI_TOKEN, StringComparison.OrdinalIgnoreCase)) return deviceId;
        return MMDEVAPI_TOKEN + deviceId + DEVINTERFACE_AUDIO_RENDER;
    }

    static int TrySet(uint processId, string deviceId, bool clear)
    {
        var hr = TrySet21H2(processId, deviceId, clear);
        if (hr == unchecked((int)0x80040155) || hr == unchecked((int)0x80004002))
            hr = TrySetDownlevel(processId, deviceId, clear);
        return hr;
    }

    static int TrySet21H2(uint processId, string deviceId, bool clear)
    {
        try
        {
            var iid = typeof(IAudioPolicyConfigFactoryVariantFor21H2).GUID;
            var hr = RoGetActivationFactory("Windows.Media.Internal.AudioPolicyConfig", ref iid, out var obj);
            if (hr < 0) { Dbg.Log("audiopolicy", $"RoGetActivationFactory 21H2 hr=0x{hr:X8}"); return hr; }
            var factory = (IAudioPolicyConfigFactoryVariantFor21H2)obj;
            return SetAll(factory, processId, deviceId, clear);
        }
        catch (Exception ex) { Dbg.Log("audiopolicy", $"21H2 ex: {ex.Message}"); return unchecked((int)0x80004005); }
    }

    static int TrySetDownlevel(uint processId, string deviceId, bool clear)
    {
        try
        {
            var iid = typeof(IAudioPolicyConfigFactoryVariantForDownlevel).GUID;
            var hr = RoGetActivationFactory("Windows.Media.Internal.AudioPolicyConfig", ref iid, out var obj);
            if (hr < 0) { Dbg.Log("audiopolicy", $"RoGetActivationFactory Downlevel hr=0x{hr:X8}"); return hr; }
            var factory = (IAudioPolicyConfigFactoryVariantForDownlevel)obj;
            return SetAll(factory, processId, deviceId, clear);
        }
        catch (Exception ex) { Dbg.Log("audiopolicy", $"Downlevel ex: {ex.Message}"); return unchecked((int)0x80004005); }
    }

    static int SetAll(IAudioPolicyConfigFactoryVariantFor21H2 factory, uint processId, string deviceId, bool clear)
    {
        var h = clear ? IntPtr.Zero : CreateHString(deviceId);
        try
        {
            int hr1 = factory.SetPersistedDefaultAudioEndpoint(processId, 0, 0, h);
            int hr2 = factory.SetPersistedDefaultAudioEndpoint(processId, 0, 1, h);
            int hr3 = factory.SetPersistedDefaultAudioEndpoint(processId, 0, 2, h);
            Dbg.Log("audiopolicy", $"21H2 set pid={processId} clear={clear} console=0x{hr1:X8} mm=0x{hr2:X8} comm=0x{hr3:X8}");
            return hr1 < 0 ? hr1 : hr2 < 0 ? hr2 : hr3;
        }
        finally { if (h != IntPtr.Zero) WindowsDeleteString(h); }
    }

    static int SetAll(IAudioPolicyConfigFactoryVariantForDownlevel factory, uint processId, string deviceId, bool clear)
    {
        var h = clear ? IntPtr.Zero : CreateHString(deviceId);
        try
        {
            int hr1 = factory.SetPersistedDefaultAudioEndpoint(processId, 0, 0, h);
            int hr2 = factory.SetPersistedDefaultAudioEndpoint(processId, 0, 1, h);
            int hr3 = factory.SetPersistedDefaultAudioEndpoint(processId, 0, 2, h);
            Dbg.Log("audiopolicy", $"Downlevel set pid={processId} clear={clear} console=0x{hr1:X8} mm=0x{hr2:X8} comm=0x{hr3:X8}");
            return hr1 < 0 ? hr1 : hr2 < 0 ? hr2 : hr3;
        }
        finally { if (h != IntPtr.Zero) WindowsDeleteString(h); }
    }

    static IntPtr CreateHString(string s)
    {
        if (string.IsNullOrEmpty(s)) return IntPtr.Zero;
        var hr = WindowsCreateString(s, s.Length, out var h);
        Marshal.ThrowExceptionForHR(hr);
        return h;
    }

    [DllImport("combase.dll", PreserveSig = true)]
    static extern int RoGetActivationFactory(
        [MarshalAs(UnmanagedType.HString)] string activatableClassId,
        ref Guid iid,
        [MarshalAs(UnmanagedType.IInspectable)] out object factory);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern int WindowsDeleteString(IntPtr hstring);

    [ComImport, Guid("ab3d4648-e242-459f-b02f-541c70306324"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    interface IAudioPolicyConfigFactoryVariantFor21H2
    {
        int __incomplete__add_CtxVolumeChange();
        int __incomplete__remove_CtxVolumeChanged();
        int __incomplete__add_RingerVibrateStateChanged();
        int __incomplete__remove_RingerVibrateStateChange();
        int __incomplete__SetVolumeGroupGainForId();
        int __incomplete__GetVolumeGroupGainForId();
        int __incomplete__GetActiveVolumeGroupForEndpointId();
        int __incomplete__GetVolumeGroupsForEndpoint();
        int __incomplete__GetCurrentVolumeContext();
        int __incomplete__SetVolumeGroupMuteForId();
        int __incomplete__GetVolumeGroupMuteForId();
        int __incomplete__SetRingerVibrateState();
        int __incomplete__GetRingerVibrateState();
        int __incomplete__SetPreferredChatApplication();
        int __incomplete__ResetPreferredChatApplication();
        int __incomplete__GetPreferredChatApplication();
        int __incomplete__GetCurrentChatApplications();
        int __incomplete__add_ChatContextChanged();
        int __incomplete__remove_ChatContextChanged();
        [PreserveSig] int SetPersistedDefaultAudioEndpoint(uint processId, uint flow, uint role, IntPtr deviceId);
        [PreserveSig] int GetPersistedDefaultAudioEndpoint(uint processId, uint flow, uint role, [MarshalAs(UnmanagedType.HString)] out string deviceId);
        [PreserveSig] int ClearAllPersistedApplicationDefaultEndpoints();
    }

    [ComImport, Guid("2a59116d-6c4f-45e0-a74f-707e3fef9258"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    interface IAudioPolicyConfigFactoryVariantForDownlevel
    {
        int __incomplete__add_CtxVolumeChange();
        int __incomplete__remove_CtxVolumeChanged();
        int __incomplete__add_RingerVibrateStateChanged();
        int __incomplete__remove_RingerVibrateStateChange();
        int __incomplete__SetVolumeGroupGainForId();
        int __incomplete__GetVolumeGroupGainForId();
        int __incomplete__GetActiveVolumeGroupForEndpointId();
        int __incomplete__GetVolumeGroupsForEndpoint();
        int __incomplete__GetCurrentVolumeContext();
        int __incomplete__SetVolumeGroupMuteForId();
        int __incomplete__GetVolumeGroupMuteForId();
        int __incomplete__SetRingerVibrateState();
        int __incomplete__GetRingerVibrateState();
        int __incomplete__SetPreferredChatApplication();
        int __incomplete__ResetPreferredChatApplication();
        int __incomplete__GetPreferredChatApplication();
        int __incomplete__GetCurrentChatApplications();
        int __incomplete__add_ChatContextChanged();
        int __incomplete__remove_ChatContextChanged();
        [PreserveSig] int SetPersistedDefaultAudioEndpoint(uint processId, uint flow, uint role, IntPtr deviceId);
        [PreserveSig] int GetPersistedDefaultAudioEndpoint(uint processId, uint flow, uint role, [MarshalAs(UnmanagedType.HString)] out string deviceId);
        [PreserveSig] int ClearAllPersistedApplicationDefaultEndpoints();
    }
}
