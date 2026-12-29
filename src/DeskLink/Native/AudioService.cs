using System.Runtime.InteropServices;

namespace DeskLink.Native;

public sealed record AudioState(int Volume, bool Muted, bool Available = true);

public sealed class AudioService
{
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    private const int ERender = 0;
    private const int ERoleMultimedia = 1;
    private const int ClsCtxAll = 23;

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(
            [MarshalAs(UnmanagedType.LPStruct)] Guid iid,
            int dwClsCtx,
            IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object? interfacePointer);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint channelCount);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, IntPtr eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, IntPtr eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channelNumber, float levelDb, IntPtr eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channelNumber, float level, IntPtr eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channelNumber, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channelNumber, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool isMuted, IntPtr eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool isMuted);
    }

    public AudioState GetState() => ExecuteWithVolume(ReadState);

    public AudioState SetVolume(int percent)
    {
        float scalar = Math.Clamp(percent, 0, 100) / 100.0f;
        return ExecuteWithVolume(vol =>
        {
            vol.SetMasterVolumeLevelScalar(scalar, IntPtr.Zero);
            if (percent > 0)
            {
                vol.GetMute(out bool muted);
                if (muted)
                    vol.SetMute(false, IntPtr.Zero);
            }
            return ReadState(vol);
        });
    }

    public AudioState SetMute(bool muted) =>
        ExecuteWithVolume(vol =>
        {
            vol.SetMute(muted, IntPtr.Zero);
            return ReadState(vol);
        });

    public AudioState ToggleMute() =>
        ExecuteWithVolume(vol =>
        {
            vol.GetMute(out bool muted);
            vol.SetMute(!muted, IntPtr.Zero);
            return ReadState(vol);
        });

    private static AudioState ReadState(IAudioEndpointVolume vol)
    {
        int hrVol = vol.GetMasterVolumeLevelScalar(out float level);
        int hrMute = vol.GetMute(out bool muted);
        if (hrVol != 0 || hrMute != 0)
            return new AudioState(0, true, Available: false);

        int pct = Math.Clamp((int)Math.Round(level * 100.0f), 0, 100);
        return new AudioState(pct, muted, Available: true);
    }

    private static AudioState ExecuteWithVolume(Func<IAudioEndpointVolume, AudioState> action)
    {
        object? enumeratorObj = null;
        IMMDevice? device = null;
        object? volumeObj = null;

        try
        {
            Type? enumeratorType = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (enumeratorType is null)
                return new AudioState(0, true, Available: false);

            enumeratorObj = Activator.CreateInstance(enumeratorType);
            if (enumeratorObj is not IMMDeviceEnumerator enumerator)
                return new AudioState(0, true, Available: false);

            int hr = enumerator.GetDefaultAudioEndpoint(ERender, ERoleMultimedia, out device);
            if (hr != 0 || device is null)
                return new AudioState(0, true, Available: false);

            hr = device.Activate(IidAudioEndpointVolume, ClsCtxAll, IntPtr.Zero, out volumeObj);
            if (hr != 0 || volumeObj is not IAudioEndpointVolume endpointVolume)
                return new AudioState(0, true, Available: false);

            return action(endpointVolume);
        }
        catch
        {
            return new AudioState(0, true, Available: false);
        }
        finally
        {
            if (volumeObj is not null && Marshal.IsComObject(volumeObj))
                Marshal.ReleaseComObject(volumeObj);
            if (device is not null && Marshal.IsComObject(device))
                Marshal.ReleaseComObject(device);
            if (enumeratorObj is not null && Marshal.IsComObject(enumeratorObj))
                Marshal.ReleaseComObject(enumeratorObj);
        }
    }
}
