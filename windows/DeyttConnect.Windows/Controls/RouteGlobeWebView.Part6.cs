using System.Text;
using System.Text.Json;
using System.Threading;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DeyttConnect.Protocol;
using DeyttConnect.Windows.Services;
using DeyttConnect.Windows.UI;
using Microsoft.Web.WebView2.Core;
namespace DeyttConnect.Windows.Controls;

public sealed partial class RouteGlobeWebView : ContentControl
{
    [SupportedOSPlatform("linux")]
    private static int ApplyLinuxWebKitSettingsOnGlibThread(IntPtr webKitWebView)
    {
        try
        {
            if (webKitWebView == IntPtr.Zero)
                return 0;

            if (_linuxWebKitLib == IntPtr.Zero &&
                !NativeLibrary.TryLoad("libwebkit2gtk-4.1.so.0", out _linuxWebKitLib))
            {
                return 0;
            }

            if (!NativeLibrary.TryGetExport(_linuxWebKitLib, "webkit_web_view_get_settings", out var getSettingsPtr))
                return 0;

            var getSettings = Marshal.GetDelegateForFunctionPointer<WebKitGetSettingsFn>(getSettingsPtr);
            var settings = getSettings(webKitWebView);
            if (settings == IntPtr.Zero)
                return 0;

            // WEBKIT_HARDWARE_ACCELERATION_POLICY_ALWAYS = 2
            if (NativeLibrary.TryGetExport(_linuxWebKitLib, "webkit_settings_set_hardware_acceleration_policy", out var setHwPtr))
                Marshal.GetDelegateForFunctionPointer<WebKitSetIntSettingFn>(setHwPtr)(settings, 2);

            if (NativeLibrary.TryGetExport(_linuxWebKitLib, "webkit_settings_set_enable_2d_canvas_acceleration", out var setCanvasPtr))
                Marshal.GetDelegateForFunctionPointer<WebKitSetIntSettingFn>(setCanvasPtr)(settings, 1);

            if (NativeLibrary.TryGetExport(_linuxWebKitLib, "webkit_settings_get_all_features", out var getFeaturesPtr) &&
                NativeLibrary.TryGetExport(_linuxWebKitLib, "webkit_feature_list_find", out var findFeaturePtr) &&
                NativeLibrary.TryGetExport(_linuxWebKitLib, "webkit_settings_set_feature_enabled", out var setFeaturePtr) &&
                NativeLibrary.TryGetExport(_linuxWebKitLib, "webkit_feature_list_unref", out var unrefFeaturesPtr))
            {
                var featureList = Marshal.GetDelegateForFunctionPointer<WebKitGetAllFeaturesFn>(getFeaturesPtr)();
                if (featureList != IntPtr.Zero)
                {
                    var namePtr = Marshal.StringToCoTaskMemUTF8("PreferPageRenderingUpdatesNear60FPS");
                    try
                    {
                        var feature = Marshal.GetDelegateForFunctionPointer<WebKitFeatureListFindFn>(findFeaturePtr)(featureList, namePtr);
                        if (feature != IntPtr.Zero)
                            Marshal.GetDelegateForFunctionPointer<WebKitSetFeatureEnabledFn>(setFeaturePtr)(settings, feature, 0);
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(namePtr);
                        Marshal.GetDelegateForFunctionPointer<WebKitFeatureListUnrefFn>(unrefFeaturesPtr)(featureList);
                    }
                }
            }
        }
        catch
        {
            // Ignore missing symbols on older WebKitGTK releases.
        }

        return 0;
    }

    [SupportedOSPlatform("linux")]
    private static void StartLinuxWindowDrag(IntPtr windowXid)
    {
        if (windowXid == IntPtr.Zero)
            return;

        try
        {
            if (_linuxGlibLib == IntPtr.Zero &&
                !NativeLibrary.TryLoad("libglib-2.0.so.0", out _linuxGlibLib))
            {
                return;
            }

            if (NativeLibrary.TryGetExport(_linuxGlibLib, "g_main_context_invoke", out var invokePtr))
            {
                var invoke = Marshal.GetDelegateForFunctionPointer<GMainContextInvokeFn>(invokePtr);
                invoke(IntPtr.Zero, Marshal.GetFunctionPointerForDelegate(LinuxStartDragDelegate), windowXid);
            }
        }
        catch
        {
            // Window drag via WM shortcuts remains available if X11 helper is unavailable.
        }
    }

    [SupportedOSPlatform("linux")]
    private static int StartLinuxWindowDragOnGlibThread(IntPtr windowXid)
    {
        try
        {
            if (windowXid == IntPtr.Zero)
                return 0;

            if (_linuxGdkLib == IntPtr.Zero)
                NativeLibrary.TryLoad("libgdk-3.so.0", out _linuxGdkLib);
            if (_linuxX11Lib == IntPtr.Zero)
                NativeLibrary.TryLoad("libX11.so.6", out _linuxX11Lib);

            if (_linuxX11Lib == IntPtr.Zero)
                return 0;

            IntPtr display = IntPtr.Zero;
            var openedOwnDisplay = false;
            if (_linuxGdkLib != IntPtr.Zero &&
                NativeLibrary.TryGetExport(_linuxGdkLib, "gdk_display_get_default", out var getGdkDisplayPtr) &&
                NativeLibrary.TryGetExport(_linuxGdkLib, "gdk_x11_display_get_xdisplay", out var getXDisplayPtr))
            {
                var gdkDisplay = Marshal.GetDelegateForFunctionPointer<GdkDisplayGetDefaultFn>(getGdkDisplayPtr)();
                if (gdkDisplay != IntPtr.Zero)
                    display = Marshal.GetDelegateForFunctionPointer<GdkX11DisplayGetXDisplayFn>(getXDisplayPtr)(gdkDisplay);
            }

            if (display == IntPtr.Zero &&
                NativeLibrary.TryGetExport(_linuxX11Lib, "XOpenDisplay", out var openDisplayPtr))
            {
                display = Marshal.GetDelegateForFunctionPointer<XOpenDisplayFn>(openDisplayPtr)(IntPtr.Zero);
                openedOwnDisplay = display != IntPtr.Zero;
            }

            if (display == IntPtr.Zero)
                return 0;

            try
            {
                if (!NativeLibrary.TryGetExport(_linuxX11Lib, "XDefaultRootWindow", out var rootWinPtr) ||
                    !NativeLibrary.TryGetExport(_linuxX11Lib, "XInternAtom", out var internAtomPtr) ||
                    !NativeLibrary.TryGetExport(_linuxX11Lib, "XQueryPointer", out var queryPointerPtr) ||
                    !NativeLibrary.TryGetExport(_linuxX11Lib, "XSendEvent", out var sendEventPtr) ||
                    !NativeLibrary.TryGetExport(_linuxX11Lib, "XFlush", out var flushPtr))
                {
                    return 0;
                }

                var root = Marshal.GetDelegateForFunctionPointer<XDefaultRootWindowFn>(rootWinPtr)(display);
                var atomNamePtr = Marshal.StringToCoTaskMemAnsi("_NET_WM_MOVERESIZE");
                IntPtr moveResizeAtom;
                try
                {
                    moveResizeAtom = Marshal.GetDelegateForFunctionPointer<XInternAtomFn>(internAtomPtr)(display, atomNamePtr, 0);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(atomNamePtr);
                }

                if (moveResizeAtom == IntPtr.Zero)
                    return 0;

                if (NativeLibrary.TryGetExport(_linuxX11Lib, "XUngrabPointer", out var ungrabPtr))
                    Marshal.GetDelegateForFunctionPointer<XUngrabPointerFn>(ungrabPtr)(display, IntPtr.Zero);

                Marshal.GetDelegateForFunctionPointer<XQueryPointerFn>(queryPointerPtr)(
                    display, root, out _, out _, out var rootX, out var rootY, out _, out _, out _);

                var xev = new XClientMessageEvent
                {
                    Type = 33, // ClientMessage
                    SendEvent = 1,
                    Display = display,
                    Window = windowXid,
                    MessageType = moveResizeAtom,
                    Format = 32,
                    L0 = rootX,
                    L1 = rootY,
                    L2 = 8, // _NET_WM_MOVERESIZE_MOVE
                    L3 = 1, // Button1
                    L4 = 1, // Source indication: normal application
                };
                Marshal.GetDelegateForFunctionPointer<XSendEventFn>(sendEventPtr)(
                    display, root, 0, (IntPtr)0x00180000L, ref xev);
                Marshal.GetDelegateForFunctionPointer<XFlushFn>(flushPtr)(display);
            }
            finally
            {
                if (openedOwnDisplay &&
                    NativeLibrary.TryGetExport(_linuxX11Lib, "XCloseDisplay", out var closeDisplayPtr))
                {
                    Marshal.GetDelegateForFunctionPointer<XCloseDisplayFn>(closeDisplayPtr)(display);
                }
            }
        }
        catch
        {
            // Ignore X11 drag failure cleanly.
        }

        return 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void GMainContextInvokeFn(IntPtr context, IntPtr function, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitGetSettingsFn(IntPtr webView);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WebKitSetIntSettingFn(IntPtr settings, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitGetAllFeaturesFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebKitFeatureListFindFn(IntPtr featureList, IntPtr identifierUtf8);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WebKitSetFeatureEnabledFn(IntPtr settings, IntPtr feature, int enabled);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void WebKitFeatureListUnrefFn(IntPtr featureList);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GdkDisplayGetDefaultFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GdkX11DisplayGetXDisplayFn(IntPtr gdkDisplay);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr XOpenDisplayFn(IntPtr displayName);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XCloseDisplayFn(IntPtr display);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr XDefaultRootWindowFn(IntPtr display);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr XInternAtomFn(IntPtr display, IntPtr atomName, int onlyIfExists);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XUngrabPointerFn(IntPtr display, IntPtr time);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XQueryPointerFn(
        IntPtr display, IntPtr w, out IntPtr rootReturn, out IntPtr childReturn,
        out int rootX, out int rootY, out int winX, out int winY, out uint maskReturn);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XSendEventFn(IntPtr display, IntPtr w, int propagate, IntPtr eventMask, ref XClientMessageEvent eventSend);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XFlushFn(IntPtr display);

    [StructLayout(LayoutKind.Explicit, Size = 192)]
    private struct XClientMessageEvent
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(8)] public IntPtr Serial;
        [FieldOffset(16)] public int SendEvent;
        [FieldOffset(24)] public IntPtr Display;
        [FieldOffset(32)] public IntPtr Window;
        [FieldOffset(40)] public IntPtr MessageType;
        [FieldOffset(48)] public int Format;
        [FieldOffset(56)] public IntPtr L0;
        [FieldOffset(64)] public IntPtr L1;
        [FieldOffset(72)] public IntPtr L2;
        [FieldOffset(80)] public IntPtr L3;
        [FieldOffset(88)] public IntPtr L4;
    }

    private static bool IsValidLocation(WindowsNetworkLocation? location) =>
        location is not null &&
        double.IsFinite(location.Latitude) && location.Latitude is >= -85 and <= 85 &&
        double.IsFinite(location.Longitude) && location.Longitude is >= -180 and <= 180;

    private static string? NormalizeCountryCode(string? countryCode)
    {
        var normalized = countryCode?.Trim().ToUpperInvariant();
        return DeyttConnect.Protocol.RouteRegion.IsCountryCode(normalized) ? normalized : null;
    }
}
