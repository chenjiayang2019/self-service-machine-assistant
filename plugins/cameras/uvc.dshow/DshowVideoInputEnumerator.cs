using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace ThisDLL.Camera.Plugins.UvcDshow
{
    /// <summary>DirectShow 视频输入类别枚举出的单个设备。</summary>
    internal sealed class DshowVideoDevice
    {
        /// <summary>枚举序号：与 VideoCapture.Open(index, VideoCaptureAPIs.DSHOW) 的索引一致。</summary>
        public int Index { get; set; }

        /// <summary>设备友好名（IPropertyBag 的 FriendlyName）。</summary>
        public string Name { get; set; }

        /// <summary>设备 PnP 路径（IPropertyBag 的 DevicePath，形如 \\?\usb#vid_...），供按硬件路由使用。</summary>
        public string PnpId { get; set; }
    }

    /// <summary>
    /// DirectShow 视频输入设备枚举器（CLSID_VideoInputDeviceCategory）。
    /// 按 IEnumMoniker 的遍历顺序返回设备，该顺序即 OpenCV cap_dshow 的索引顺序，
    /// 用于修正 WMI 枚举顺序与 DSHOW 索引错位导致的「打开到错误的相机」。
    /// 约定：任何内部异常（COM 不可用、被安全软件拦截等）均不外抛，返回已枚举到的部分或空列表，
    /// 由调用方决定是否回退 WMI 枚举。
    /// </summary>
    internal static class DshowVideoInputEnumerator
    {
        private const int CLSCTX_INPROC_SERVER = 0x1;
        private const int S_OK = 0;
        private const int V_OK = 0;

        /// <summary>CLSID_SystemDeviceEnum</summary>
        private static readonly Guid ClsidSystemDeviceEnum =
            new Guid("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");

        /// <summary>CLSID_VideoInputDeviceCategory</summary>
        private static readonly Guid ClsidVideoInputDeviceCategory =
            new Guid("860BB310-5D01-11D0-BD3B-00A0C911CE86");

        [DllImport("ole32.dll", ExactSpelling = true, PreserveSig = false)]
        private static extern void CoCreateInstance(
            ref Guid rclsid,
            IntPtr pUnkOuter,
            int dwClsContext,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);

        [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICreateDevEnum
        {
            [PreserveSig]
            int CreateClassEnumerator([In] ref Guid pType, out IEnumMoniker ppEnumMoniker, int dwFlags);
        }

        [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyBag
        {
            [PreserveSig]
            int Read(
                [MarshalAs(UnmanagedType.LPWStr)] string pszPropName,
                [MarshalAs(UnmanagedType.Struct)] ref object pVar,
                IntPtr pErrorLog);

            [PreserveSig]
            int Write(
                [MarshalAs(UnmanagedType.LPWStr)] string pszPropName,
                [MarshalAs(UnmanagedType.Struct)] ref object pVar);
        }

        /// <summary>
        /// 枚举视频输入设备。失败或无设备时返回空列表（不抛异常）。
        /// </summary>
        public static IReadOnlyList<DshowVideoDevice> Enumerate()
        {
            var devices = new List<DshowVideoDevice>();
            object devEnumObj = null;
            IEnumMoniker enumMoniker = null;

            try
            {
                var clsid = ClsidSystemDeviceEnum;
                var iid = typeof(ICreateDevEnum).GUID;
                CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out devEnumObj);
                var createDevEnum = (ICreateDevEnum)devEnumObj;

                var category = ClsidVideoInputDeviceCategory;
                // 返回 S_FALSE(1) 表示该类别下没有任何设备
                var hr = createDevEnum.CreateClassEnumerator(ref category, out enumMoniker, 0);
                if (hr != S_OK || enumMoniker == null)
                {
                    return devices;
                }

                var monikers = new IMoniker[1];
                while (true)
                {
                    monikers[0] = null;
                    var fetched = enumMoniker.Next(1, monikers, IntPtr.Zero);
                    if (fetched != S_OK || monikers[0] == null)
                    {
                        break;
                    }

                    var moniker = monikers[0];
                    try
                    {
                        var device = new DshowVideoDevice { Index = devices.Count };
                        ReadProperties(moniker, device);
                        devices.Add(device);
                    }
                    catch
                    {
                        // 单个设备读取失败（属性包异常等）不阻断整体枚举，仅记录占位避免索引错位
                        devices.Add(new DshowVideoDevice { Index = devices.Count, Name = null, PnpId = null });
                    }
                    finally
                    {
                        try { Marshal.ReleaseComObject(moniker); } catch { }
                    }
                }
            }
            catch
            {
                // COM 不可用（例如安全软件拦截 IEnumMoniker）时静默返回，交由调用方回退 WMI
                return devices;
            }
            finally
            {
                if (enumMoniker != null)
                {
                    try { Marshal.ReleaseComObject(enumMoniker); } catch { }
                }
                if (devEnumObj != null)
                {
                    try { Marshal.ReleaseComObject(devEnumObj); } catch { }
                }
            }

            return devices;
        }

        private static void ReadProperties(IMoniker moniker, DshowVideoDevice device)
        {
            object bagObj = null;
            try
            {
                var iidPropertyBag = typeof(IPropertyBag).GUID;
                moniker.BindToStorage(null, null, ref iidPropertyBag, out bagObj);
                if (bagObj == null)
                {
                    return;
                }

                var bag = (IPropertyBag)bagObj;
                device.Name = ReadString(bag, "FriendlyName");
                device.PnpId = ReadString(bag, "DevicePath");
            }
            finally
            {
                if (bagObj != null)
                {
                    try { Marshal.ReleaseComObject(bagObj); } catch { }
                }
            }
        }

        private static string ReadString(IPropertyBag bag, string propertyName)
        {
            object value = null;
            try
            {
                return bag.Read(propertyName, ref value, IntPtr.Zero) == V_OK
                    ? value as string
                    : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
