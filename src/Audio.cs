using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace LocalWatch {
    // Only called from the MTA sampling thread. One pass per tick across render endpoints.
    static class Audio {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class Enumerator { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevices {
            void EnumAudioEndpoints(int flow,uint mask,out IntPtr collection);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevice {
            void Activate(ref Guid iid,uint context,IntPtr args,[MarshalAs(UnmanagedType.IUnknown)] out object result);
        }
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IManager {
            void GetAudioSessionControl();
            void GetSimpleAudioVolume();
            void GetSessionEnumerator(out ISessions sessions);
        }
        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISessions {
            void GetCount(out int n);
            void GetSession(int index,[MarshalAs(UnmanagedType.IUnknown)] out object session);
        }
        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IControl2 {
            void GetState(out int state);
            void GetDisplayName();
            void SetDisplayName();
            void GetIconPath();
            void SetIconPath();
            void GetGroupingParam();
            void SetGroupingParam();
            void RegisterAudioSessionNotification();
            void UnregisterAudioSessionNotification();
            void GetSessionIdentifier();
            void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetProcessId(out uint pid);
        }
        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioMeterInformation {
            void GetPeakValue(out float peak);
        }
        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISimpleAudioVolume {
            void SetMasterVolume(float level,IntPtr context);
            void GetMasterVolume(out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted,IntPtr context);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
        }

        // Retain one COM reference for each changed session, on the same MTA thread.
        internal sealed class Quiet {
            readonly Dictionary<string,object> changed=new Dictionary<string,object>();
            internal int Seen;
            internal bool Apply(string id,object session) {
                Seen++;
                var volume=(ISimpleAudioVolume)session;
                bool muted;
                volume.GetMute(out muted);
                if(muted) return false;
                volume.SetMute(true,IntPtr.Zero);
                if(changed.ContainsKey(id)) return false;
                changed.Add(id,session);
                return true;
            }
            public bool Restore() {
                bool ok=true;
                foreach(var session in changed.Values) {
                    try { ((ISimpleAudioVolume)session).SetMute(false,IntPtr.Zero); }
                    catch(Exception) { ok=false; }
                    finally { Release(session); }
                }
                changed.Clear();
                return ok;
            }
        }

        // IMMDeviceCollection directly owns the two methods after IUnknown.
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetCount(IntPtr self,out uint count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int Item(IntPtr self,uint index,out IDevice device);
        static Delegate Slot(IntPtr obj,int index,Type t) {
            return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj),index*IntPtr.Size),t);
        }

        public sealed class Reading {
            public int Active;
            public double Peak;
            public readonly List<string> Sessions=new List<string>();
            public string Identity {
                get { Sessions.Sort(StringComparer.Ordinal); return String.Join("\n",Sessions); }
            }
        }
        static void Release(object o) { if(o!=null) Marshal.ReleaseComObject(o); }
        static void Scan(IDevice d,Dictionary<uint,Reading> targets,Quiet quiet) {
            object manager=null;
            ISessions sessions=null;
            try {
                Guid id=typeof(IManager).GUID;
                d.Activate(ref id,23,IntPtr.Zero,out manager);
                ((IManager)manager).GetSessionEnumerator(out sessions);
                int n;
                sessions.GetCount(out n);
                for(int i=0;i<n;i++) {
                    object session=null;
                    try {
                        sessions.GetSession(i,out session);
                        var control=(IControl2)session;
                        uint pid;
                        int hr=control.GetProcessId(out pid);
                        Marshal.ThrowExceptionForHR(hr);
                        Reading reading;
                        if(hr!=0 || pid==0 || !targets.TryGetValue(pid,out reading)) continue;
                        int state;
                        control.GetState(out state);
                        if(state==2) continue; // expired
                        string instance;
                        control.GetSessionInstanceIdentifier(out instance);
                        if(quiet!=null) {
                            if(quiet.Apply(instance,session)) session=null;
                            continue;
                        }
                        float peak;
                        ((IAudioMeterInformation)session).GetPeakValue(out peak);
                        if(!(peak>=0 && peak<=1)) throw new InvalidOperationException();
                        if(state==1) reading.Active++;
                        reading.Peak=Math.Max(reading.Peak,peak);
                        reading.Sessions.Add(pid+"|"+instance);
                    } finally { Release(session); }
                }
            } finally { Release(sessions); Release(manager); }
        }
        public static int Sample(Dictionary<uint,Reading> targets,Quiet quiet=null) {
            if(quiet!=null) quiet.Seen=0;
            var devices=(IDevices)new Enumerator();
            IntPtr collection=IntPtr.Zero;
            try {
                devices.EnumAudioEndpoints(0,1,out collection);
                uint count;
                Marshal.ThrowExceptionForHR(((GetCount)Slot(collection,3,typeof(GetCount)))(collection,out count));
                var item=(Item)Slot(collection,4,typeof(Item));
                for(uint i=0;i<count;i++) {
                    IDevice d=null;
                    try {
                        Marshal.ThrowExceptionForHR(item(collection,i,out d));
                        Scan(d,targets,quiet);
                    } finally { Release(d); }
                }
                return (int)count;
            } finally {
                if(collection!=IntPtr.Zero) Marshal.Release(collection);
                Release(devices);
            }
        }
    }
}
