using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using WinRT;
using Hisingen.Persistence.Export;

namespace Hisingen.App.Platform;

/// <summary>
/// Desktop WinUI has no current view, so the share sheet is opened against a window handle instead.
/// </summary>
[ComImport]
[Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDataTransferManagerInterop
{
    void GetForWindow([In] IntPtr appWindow, [In] ref Guid riid, out IntPtr result);

    void ShowShareUIForWindow(IntPtr appWindow);
}

/// <summary>
/// The only place the app opens the OS share sheet. A call happens in response to a confirmed click;
/// nothing is shared by a timer, a tray action or a background refresh. Reports go as text, so no
/// temporary file is created and no file needs cleanup.
/// </summary>
internal static class ShareService
{
    public static (bool Done, string? Error) Share(SharePayload payload, nint windowHandle)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (windowHandle == 0)
        {
            return (false, AppStrings.Get("Log.Share.NoWindow", "A window is needed before sharing."));
        }

        try
        {
            var interop = DataTransferManager.As<IDataTransferManagerInterop>();

            // IID_IDataTransferManager from the interop contract, not the COM class GUID above.
            var identifier = Guid.Parse("a5caee9b-8708-49d1-8d36-67d25a8da00c");
            interop.GetForWindow(windowHandle, ref identifier, out var abi);
            var manager = DataTransferManager.FromAbi(abi);
            if (manager is null)
            {
                return (false, AppStrings.Get("Log.Share.Failed", "The share sheet could not be opened."));
            }

            TypedEventHandler<DataTransferManager, DataRequestedEventArgs>? requested = null;
            requested = (sender, args) =>
            {
                sender.DataRequested -= requested;
                args.Request.Data.Properties.Title = payload.Title;
                args.Request.Data.Properties.Description = Description(payload);
                args.Request.Data.SetText(payload.Text);
            };
            manager.DataRequested += requested;
            interop.ShowShareUIForWindow(windowHandle);
            GC.KeepAlive(manager);
            return (true, null);
        }
        catch (Exception exception)
        {
            StartupLog.Write("log-share", exception);
            return (false, AppStrings.Get("Log.Share.Failed", "The share sheet could not be opened."));
        }
    }

    private static string Description(SharePayload payload) =>
        payload.IncludesPreciseLocation
            ? AppStrings.Get("Log.Share.DescriptionLocation",
                "Period report and precise location. The VIN is withheld.")
            : AppStrings.Get("Log.Share.Description",
                "Period report without precise location. The VIN is withheld.");
}
