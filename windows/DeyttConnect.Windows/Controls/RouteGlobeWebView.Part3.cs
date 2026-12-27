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
    private void QueueRoundedMapRegionUpdate()
    {
        if (!OperatingSystem.IsWindows() || _nativeMapWindowHandle == IntPtr.Zero || _mapRegionUpdateQueued)
            return;

        var expectedHandle = _nativeMapWindowHandle;
        _mapRegionUpdateQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _mapRegionUpdateQueued = false;
            if (expectedHandle != _nativeMapWindowHandle)
                return;

            if (OperatingSystem.IsWindows())
                ApplyRoundedMapWindowRegion(expectedHandle);
        }, DispatcherPriority.Render);
    }

    [SupportedOSPlatform("windows")]
    private void ApplyRoundedMapWindowRegion(IntPtr windowHandle)
    {
        const uint RootAncestor = 2;
        if (windowHandle == IntPtr.Zero)
            return;

        // The WebView's platform handle must be its own child HWND. Never round
        // the top-level app window, even if the adapter returns an unexpected handle.
        var rootWindow = GetAncestor(windowHandle, RootAncestor);
        if (rootWindow == IntPtr.Zero || rootWindow == windowHandle)
        {
            System.Diagnostics.Trace.TraceError("Map corner clip skipped: WebView handle is not a child window.");
            return;
        }

        if (!GetWindowRect(windowHandle, out var bounds))
            return;

        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0)
            return;

        var dpi = GetDpiForWindow(windowHandle);
        if (dpi == 0)
            dpi = 96;
        if (width == _appliedMapRegionWidth && height == _appliedMapRegionHeight && dpi == _appliedMapRegionDpi)
            return;

        var radius = Math.Max(1, (int)Math.Round(24d * dpi / 96d));
        var diameter = Math.Min(radius * 2, Math.Min(width, height));
        var region = CreateRoundRectRgn(0, 0, width, height, diameter, diameter);
        if (region == IntPtr.Zero)
            return;

        if (SetWindowRgn(windowHandle, region, true) == 0)
        {
            DeleteObject(region);
            System.Diagnostics.Trace.TraceError("Map corner clip failed: SetWindowRgn returned zero.");
            return;
        }
        // On success, Windows owns the region handle and deletes it when replaced.
        _appliedMapRegionWidth = width;
        _appliedMapRegionHeight = height;
        _appliedMapRegionDpi = dpi;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetAncestor(IntPtr windowHandle, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr windowHandle, out NativeRect bounds);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetDpiForWindow(IntPtr windowHandle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowRgn(IntPtr windowHandle, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr objectHandle);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [SupportedOSPlatform("windows")]
    private static void SetTransparentWebViewBackground(IntPtr controllerHandle)
    {
        if (controllerHandle == IntPtr.Zero)
            throw new InvalidOperationException("WebView2 controller handle is unavailable.");

        var controllerObject = Marshal.GetObjectForIUnknown(controllerHandle);
        var controllerType = typeof(CoreWebView2).Assembly.GetType(
            "Microsoft.Web.WebView2.Core.Raw.ICoreWebView2Controller2",
            throwOnError: true)!;
        if (!controllerType.IsInstanceOfType(controllerObject))
            throw new InvalidOperationException("WebView2 controller does not support transparent backgrounds.");

        var colorType = controllerType.Assembly.GetType(
            "Microsoft.Web.WebView2.Core.Raw.COREWEBVIEW2_COLOR",
            throwOnError: true)!;
        var transparentColor = Activator.CreateInstance(colorType)!;
        colorType.GetField("A")!.SetValue(transparentColor, (byte)0);
        colorType.GetField("R")!.SetValue(transparentColor, (byte)0);
        colorType.GetField("G")!.SetValue(transparentColor, (byte)0);
        colorType.GetField("B")!.SetValue(transparentColor, (byte)0);
        controllerType.GetProperty("DefaultBackgroundColor")!.SetValue(controllerObject, transparentColor);
    }

    private void OnAdapterDestroyed(object? sender, WebViewAdapterEventArgs args)
    {
        if (ReferenceEquals(sender, _webView))
        {
            CancelPendingStatePush();
            _nativeMapWindowHandle = IntPtr.Zero;
            _mapRegionUpdateQueued = false;
            _appliedMapRegionWidth = 0;
            _appliedMapRegionHeight = 0;
            _appliedMapRegionDpi = 0;
            SetPageReady(false);
            StopAtlasReadyTimeout();
            if (_attachedToVisualTree && !_atlasFailed)
                HandleAtlasFailure("load");
            else if (!_attachedToVisualTree)
                DetachCurrentWebView();
        }
    }

    private void OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs args)
    {
        var request = args.Request;
        if (request is null)
        {
            args.Cancel = true;
            return;
        }

        var isBlank = request.IsAbsoluteUri &&
                      string.Equals(request.AbsoluteUri, "about:blank", StringComparison.OrdinalIgnoreCase);
        if (!isBlank && request != _atlasUri)
            args.Cancel = true;
        else if (request == _atlasUri)
        {
            CancelPendingStatePush();
            _appliedHomeResumeRevision = -1;
            SetPageReady(false);
            StopAtlasReadyTimeout();
        }
    }

    private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs args)
    {
        if (_atlasFailed || !ReferenceEquals(sender, _webView))
            return;

        if (!args.IsSuccess)
        {
            HandleAtlasFailure("load");
            return;
        }

        if (args.IsSuccess && args.Request == _atlasUri)
        {
            // Navigation completion only means the HTML loaded. Wait for the
            // atlas-ready bridge after topology parsing and the first frame.
            StartAtlasReadyTimeout(_webView!);
        }
    }

    private static void OnNewWindowRequested(object? sender, WebViewNewWindowRequestedEventArgs args) =>
        args.Handled = true;

}
