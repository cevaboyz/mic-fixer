// Core Audio interop. No capture stream is opened by this application.
// COM objects belong to the controller's MTA worker, never to callbacks.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MicFixer.V6
{
    public static class Diagnostics
    {
        public static void Ignore() { }
        public static Action IgnoreCallback { get { return Ignore; } }
    }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct PropertyKey { public Guid Format; public uint Id; }

    // PROPVARIANT is 16 bytes on x86 and 24 on x64.
    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public IntPtr Pointer, Extra;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient callback);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient callback);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(uint mode, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("1BE09788-6894-4089-8586-9A2A6C265AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMEndpoint
    {
        [PreserveSig] int GetDataFlow(out int flow);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback callback);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback callback);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float level, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float level, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        [PreserveSig] int GetVolumeStepInfo(out uint step, out uint count);
        [PreserveSig] int VolumeStepUp(ref Guid context);
        [PreserveSig] int VolumeStepDown(ref Guid context);
        [PreserveSig] int QueryHardwareSupport(out uint mask);
        [PreserveSig] int GetVolumeRange(out float min, out float max, out float increment);
    }

    [ComVisible(true), Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, uint state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
    }

    [ComVisible(true), Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolumeCallback { [PreserveSig] int OnNotify(IntPtr data); }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class DeviceCallback : IMMNotificationClient
    {
        private readonly Action signal;
        public DeviceCallback(Action signal) { this.signal = signal; }
        private int Notify() { try { signal(); } catch (ObjectDisposedException) { } return 0; }
        public int OnDeviceStateChanged(string id, uint state) { return Notify(); }
        public int OnDeviceAdded(string id) { return Notify(); }
        public int OnDeviceRemoved(string id) { return Notify(); }
        public int OnDefaultDeviceChanged(int flow, int role, string id) { return flow == 1 ? Notify() : 0; }
        // Volume changes can also trigger property changes. The watchdog refreshes names.
        public int OnPropertyValueChanged(string id, PropertyKey key) { return 0; }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class VolumeCallback : IAudioEndpointVolumeCallback
    {
        private readonly Action signal;
        private readonly Guid ownContext;
        public VolumeCallback(Action signal, Guid ownContext) { this.signal = signal; this.ownContext = ownContext; }
        public int OnNotify(IntPtr data)
        {
            // The first field is guidEventContext. The pointer is valid only in this call.
            if (data != IntPtr.Zero && (Guid)Marshal.PtrToStructure(data, typeof(Guid)) != ownContext)
                try { signal(); } catch (ObjectDisposedException) { }
            return 0;
        }
    }

    internal static class Com
    {
        internal static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
        internal static void Release(object value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }
        [DllImport("ole32.dll")] internal static extern int PropVariantClear(ref PropVariant value);
    }

    public sealed class DeviceInfo
    {
        public string Id { get; private set; }
        public string Name { get; private set; }
        public DeviceInfo(string id, string name) { Id = id; Name = name; }
    }

    public sealed partial class CoreAudioBackend : IAudioBackend
    {
        private IMMDeviceEnumerator enumerator;
        private DeviceCallback callback;
        public bool NotificationsActive { get; private set; }

        public CoreAudioBackend(Action topologyChanged)
        {
            // No global typed RCW registration: compatible with other Core Audio wrappers.
            object instance = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
            try
            {
                enumerator = (IMMDeviceEnumerator)instance;
                callback = new DeviceCallback(topologyChanged);
                NotificationsActive = enumerator.RegisterEndpointNotificationCallback(callback) >= 0;
            }
            catch { Com.Release(instance); enumerator = null; throw; }
        }

        private static DeviceInfo Describe(IMMDevice device)
        {
            string id;
            Com.Check(device.GetId(out id));
            string name = id;
            IPropertyStore store = null;
            PropVariant value = new PropVariant();
            try
            {
                Com.Check(device.OpenPropertyStore(0, out store));
                PropertyKey key = new PropertyKey { Format = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
                Com.Check(store.GetValue(ref key, out value));
                if (value.Type == 31 && value.Pointer != IntPtr.Zero) name = Marshal.PtrToStringUni(value.Pointer);
            }
            catch (COMException) { /* A missing friendly name must not disable volume control. */ }
            finally { Com.PropVariantClear(ref value); Com.Release(store); }
            return new DeviceInfo(id, name);
        }

        public DeviceInfo[] ListDevices()
        {
            IMMDeviceCollection devices = null;
            var result = new List<DeviceInfo>();
            try
            {
                Com.Check(enumerator.EnumAudioEndpoints(1, 1, out devices)); // capture, active
                uint count;
                Com.Check(devices.GetCount(out count));
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    try { Com.Check(devices.Item(i, out device)); result.Add(Describe(device)); }
                    finally { Com.Release(device); }
                }
            }
            finally { Com.Release(devices); }
            return result.ToArray();
        }

        public DeviceInfo[] Resolve(Options options)
        {
            if (!String.IsNullOrEmpty(options.DeviceId))
            {
                // Enumeration also ensures an explicit ID can never target a speaker.
                foreach (DeviceInfo device in ListDevices())
                    if (String.Equals(device.Id, options.DeviceId, StringComparison.Ordinal)) return new[] { device };
                return new DeviceInfo[0];
            }
            var result = new Dictionary<string, DeviceInfo>(StringComparer.Ordinal);
            int[] roles = options.Role == "All" ? new[] { 0, 1, 2 } :
                new[] { options.Role == "Console" ? 0 : options.Role == "Multimedia" ? 1 : 2 };
            foreach (int role in roles)
            {
                IMMDevice device = null;
                try
                {
                    int hr = enumerator.GetDefaultAudioEndpoint(1, role, out device);
                    if (hr == unchecked((int)0x80070490)) continue; // no default for this role
                    Com.Check(hr);
                    DeviceInfo info = Describe(device);
                    result[info.Id] = info;
                }
                finally { Com.Release(device); }
            }
            return new List<DeviceInfo>(result.Values).ToArray();
        }

        public IAudioEndpoint Open(DeviceInfo info, Guid context, Action volumeChanged)
        {
            IMMDevice device = null;
            object volume = null;
            try
            {
                Com.Check(enumerator.GetDevice(info.Id, out device));
                uint state; int flow;
                Com.Check(device.GetState(out state));
                Com.Check(((IMMEndpoint)device).GetDataFlow(out flow));
                if (state != 1 || flow != 1) throw new InvalidOperationException("Microfono non attivo: " + info.Name);
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                Com.Check(device.Activate(ref iid, 23, IntPtr.Zero, out volume));
                var endpoint = new CoreAudioEndpoint((IAudioEndpointVolume)volume, context, volumeChanged);
                volume = null; // ownership transferred
                return endpoint;
            }
            finally { Com.Release(volume); Com.Release(device); }
        }

        public void Dispose()
        {
            if (enumerator == null) return;
            try { if (NotificationsActive) enumerator.UnregisterEndpointNotificationCallback(callback); }
            finally { Com.Release(enumerator); enumerator = null; callback = null; NotificationsActive = false; }
        }
    }

    internal sealed class CoreAudioEndpoint : IAudioEndpoint
    {
        private IAudioEndpointVolume volume;
        private VolumeCallback callback;
        public bool NotificationsActive { get; private set; }
        internal CoreAudioEndpoint(IAudioEndpointVolume volume, Guid context, Action signal)
        {
            this.volume = volume;
            callback = new VolumeCallback(signal, context);
            NotificationsActive = volume.RegisterControlChangeNotify(callback) >= 0;
        }
        public float ReadVolume() { float value; Com.Check(volume.GetMasterVolumeLevelScalar(out value)); return value; }
        public bool ReadMute() { bool value; Com.Check(volume.GetMute(out value)); return value; }
        public void WriteVolume(float value, Guid context) { Com.Check(volume.SetMasterVolumeLevelScalar(value, ref context)); }
        public void Dispose()
        {
            if (volume == null) return;
            try { if (NotificationsActive) volume.UnregisterControlChangeNotify(callback); }
            finally { Com.Release(volume); volume = null; callback = null; NotificationsActive = false; }
        }
    }
}
