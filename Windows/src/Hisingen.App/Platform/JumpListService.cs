using System.Globalization;
using System.Runtime.InteropServices;
using Hisingen.Domain;
using Windows.ApplicationModel;

namespace Hisingen.App.Platform;

/// <summary>
/// Tasks in a Win32 jump list. The development build has no package identity, so WinRT
/// JumpList cannot be used; this writes an ICustomDestinationList through hand-declared COM.
/// Every argument is one of the fixed navigation tokens below. A provider, account or VIN is
/// never passed to the shell: the token carries only an index into the in-memory car list.
/// COM failures are logged and reported, never thrown into startup.
/// </summary>
public static class JumpListService
{
    /// <summary>Stable unpackaged AppUserModelID. Set before any window is shown.</summary>
    public const string AppId = JumpListIdentity.UnpackagedAppId;

    private const int MaxTasks = 12;
    private const int MaxLabelLength = 64;
    private const string FallbackLabel = "Hisingen";

    /// <summary>One task. IconPath is optional; the app's own icon is used when it is absent.</summary>
    public readonly record struct JumpListTask(string Label, string Token, string? IconPath = null);

    /// <summary>
    /// Assigns the AppUserModelID to this process. Call before the first window so the taskbar
    /// groups the window and the jump list under the same identity.
    /// </summary>
    public static void SetAppId()
    {
        try
        {
            // A packaged launch already has the package's AUMID; overriding it would split the
            // window and its jump list across two identities.
            if (OAuthProtocolRegistration.HasPackagedIdentity())
            {
                return;
            }

            var hr = Native.SetCurrentProcessExplicitAppUserModelID(AppId);
            if (hr < 0)
            {
                throw Marshal.GetExceptionForHR(hr) ?? new COMException("The app id was refused.", hr);
            }
        }
        catch (Exception exception)
        {
            StartupLog.Write("jump-list-app-id", exception);
        }
    }

    /// <summary>
    /// Replaces the Tasks category. Unknown tokens and tasks that fail to build are skipped so a
    /// shell failure cannot stop the rest of startup. Returns whether the list was committed.
    /// </summary>
    public static bool Refresh(IReadOnlyList<JumpListTask> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        if (tasks.Count > MaxTasks)
        {
            throw new ArgumentException("A jump list holds at most " + MaxTasks + " tasks.", nameof(tasks));
        }

        var initializedHere = false;
        Native.ICustomDestinationList? list = null;
        Native.IObjectCollection? collection = null;
        try
        {
            var init = Native.CoInitializeEx(nint.Zero, Native.CoinitApartmentThreaded);
            if (init >= 0)
            {
                initializedHere = true;
            }
            else if (init < 0 && init != Native.RpcChangedMode)
            {
                return Failed("jump-list-com-init", init);
            }

            var hr = Native.CreateDestinationList(
                in Native.ClsidDestinationList, nint.Zero, Native.ClsctxInprocServer,
                in Native.IidCustomDestinationList, out list);
            if (hr < 0 || list is null)
            {
                return Failed("jump-list-create", hr);
            }

            // A packaged launch already owns the package AUMID. Setting the unpackaged id would
            // split the window, its taskbar button and this list across two shell identities.
            // Only ask AppInfo for an identity when the process actually has one; on unpackaged
            // launches AppInfo.Current throws 0x80073D57 before the fallback is even considered.
            var packaged = OAuthProtocolRegistration.HasPackagedIdentity();
            var appId = JumpListIdentity.AppUserModelId(
                packaged, packaged ? PackagedAppUserModelId() : null);
            if (appId is not null)
            {
                hr = list.SetAppID(appId);
                if (hr < 0)
                {
                    return Failed("jump-list-set-app-id", hr);
                }
            }

            hr = list.BeginList(out _, in Native.IidObjectArray, out Native.IObjectArray? removed);
            if (hr < 0)
            {
                return Failed("jump-list-begin", hr);
            }

            if (removed is not null)
            {
                Marshal.ReleaseComObject(removed);
            }

            hr = Native.CreateCollection(
                in Native.ClsidEnumerableObjectCollection, nint.Zero, Native.ClsctxInprocServer,
                in Native.IidObjectCollection, out collection);
            if (hr < 0 || collection is null)
            {
                list.AbortList();
                return Failed("jump-list-collection", hr);
            }

            foreach (var task in tasks)
            {
                if (!JumpListTokens.TryParseToken(task.Token, out _))
                {
                    StartupLog.Write("jump-list-token",
                        new ArgumentException("A jump list task carried an unknown token."));
                    continue;
                }

                CreateTask(task, collection);
            }

            hr = list.AddUserTasks(collection);
            if (hr < 0)
            {
                list.AbortList();
                return Failed("jump-list-tasks", hr);
            }

            hr = list.CommitList();
            if (hr < 0)
            {
                return Failed("jump-list-commit", hr);
            }

            return true;
        }
        catch (Exception exception)
        {
            StartupLog.Write("jump-list-refresh", exception);
            return false;
        }
        finally
        {
            if (collection is not null)
            {
                Marshal.ReleaseComObject(collection);
            }

            if (list is not null)
            {
                Marshal.ReleaseComObject(list);
            }

            if (initializedHere)
            {
                Native.CoUninitialize();
            }
        }
    }

    /// <summary>The package AUMID as the shell registered it, or null when it cannot be read.</summary>
    private static string? PackagedAppUserModelId()
    {
        try
        {
            return AppInfo.Current.AppUserModelId;
        }
        catch (Exception exception)
        {
            // A packaged process without a readable AppInfo keeps the shell's own identity rather
            // than receiving the unpackaged id.
            StartupLog.Write("jump-list-packaged-id", exception);
            return null;
        }
    }

    private static bool CreateTask(JumpListTask task, Native.IObjectCollection collection)
    {
        Native.IShellLinkW? link = null;
        Native.IPropertyStore? store = null;
        var title = nint.Zero;
        try
        {
            var executable = Environment.ProcessPath ?? string.Empty;
            if (executable.Length == 0)
            {
                StartupLog.Write("jump-list-path",
                    new InvalidOperationException("The executable path is unavailable."));
                return false;
            }

            var hr = Native.CreateShellLink(
                in Native.ClsidShellLink, nint.Zero, Native.ClsctxInprocServer,
                in Native.IidShellLinkW, out link);
            if (hr < 0 || link is null)
            {
                return Failed("jump-list-link", hr);
            }

            if ((hr = link.SetPath(executable)) < 0
                || (hr = link.SetArguments(task.Token)) < 0)
            {
                return Failed("jump-list-link-fields", hr);
            }

            var label = JumpListTokens.SafeLabel(task.Label, MaxLabelLength, FallbackLabel);
            if ((hr = link.SetDescription(label)) < 0)
            {
                return Failed("jump-list-description", hr);
            }

            var icon = task.IconPath is { Length: > 0 } supplied ? supplied : executable;
            if ((hr = link.SetIconLocation(icon, 0)) < 0)
            {
                Failed("jump-list-icon", hr);
            }

            store = (Native.IPropertyStore)link;
            title = Marshal.StringToHGlobalUni(label);
            var value = new Native.PropVariant { Type = Native.VariantLpwstr, Pointer = title };
            if ((hr = store.SetValue(in Native.PkeyTitle, in value)) < 0
                || (hr = store.Commit()) < 0)
            {
                return Failed("jump-list-title", hr);
            }

            if ((hr = collection.AddObject(link)) < 0)
            {
                return Failed("jump-list-add", hr);
            }

            return true;
        }
        catch (Exception exception)
        {
            StartupLog.Write("jump-list-task", exception);
            return false;
        }
        finally
        {
            if (title != nint.Zero)
            {
                Marshal.FreeHGlobal(title);
            }

            if (store is not null && !ReferenceEquals(store, link))
            {
                Marshal.ReleaseComObject(store);
            }

            if (link is not null)
            {
                Marshal.ReleaseComObject(link);
            }
        }
    }

    private static bool Failed(string stage, int hr)
    {
        StartupLog.Write(stage, new COMException("A Windows shell call failed.", hr));
        return false;
    }

    private static class Native
    {
        internal const int RpcChangedMode = unchecked((int)0x80010106);
        internal const uint CoinitApartmentThreaded = 0x0002;
        internal const uint ClsctxInprocServer = 0x0001;
        internal const ushort VariantLpwstr = 31;

        internal static readonly Guid ClsidDestinationList = new("77f10cf0-3db5-4966-b520-b7c54fd35ed6");
        internal static readonly Guid ClsidEnumerableObjectCollection = new("2d3468c1-36a7-43b6-ac24-d3f02fd9607a");
        internal static readonly Guid ClsidShellLink = new("00021401-0000-0000-c000-000000000046");
        internal static readonly Guid IidCustomDestinationList = new("6332debf-87b5-4670-90c0-5e57b408a49e");
        internal static readonly Guid IidObjectArray = new("92ca9dcd-5622-4bba-a805-5e9f541bd8c9");
        internal static readonly Guid IidObjectCollection = new("5632b1a4-e38a-400a-928a-d4cd63230295");
        internal static readonly Guid IidShellLinkW = new("000214f9-0000-0000-c000-000000000046");
        internal static readonly Guid IidPropertyStore = new("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99");

        internal static readonly PropertyKey PkeyTitle =
            new(new Guid("f29f85e0-4ff9-1068-ab91-08002b27b3d9"), 2);

        [StructLayout(LayoutKind.Sequential)]
        internal readonly struct PropertyKey(Guid formatId, uint propertyId)
        {
            internal readonly Guid FormatId = formatId;
            internal readonly uint PropertyId = propertyId;
        }

        // Only VT_LPWSTR is used; x64/ARM64 put the union at offset 8. The extra tail keeps the
        // buffer at least as large as PROPVARIANT while the callee reads just vt and the pointer.
        [StructLayout(LayoutKind.Explicit, Size = 32)]
        internal struct PropVariant
        {
            [FieldOffset(0)] internal ushort Type;
            [FieldOffset(8)] internal nint Pointer;
        }

        [ComImport, Guid("6332debf-87b5-4670-90c0-5e57b408a49e"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICustomDestinationList
        {
            [PreserveSig] int SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
            [PreserveSig] int BeginList(out uint maxSlots, in Guid riid, out IObjectArray removed);
            [PreserveSig] int AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string category, IObjectArray items);
            [PreserveSig] int AppendKnownCategory(uint category);
            [PreserveSig] int AddUserTasks(IObjectCollection tasks);
            [PreserveSig] int CommitList();
            [PreserveSig] int GetRemovedDestinations(in Guid riid, out IObjectArray removed);
            [PreserveSig] int DeleteList([MarshalAs(UnmanagedType.LPWStr)] string? appId);
            [PreserveSig] int AbortList();
        }

        [ComImport, Guid("92ca9dcd-5622-4bba-a805-5e9f541bd8c9"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IObjectArray
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, in Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object item);
        }

        // The vtable is declared flat: inheriting IObjectArray here makes the CLR build a vtable
        // that does not match shobjidl, so AddObject dispatches to the wrong native slot and the
        // process dies with an access violation before the first window is presented.
        [ComImport, Guid("5632b1a4-e38a-400a-928a-d4cd63230295"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IObjectCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, in Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object item);
            [PreserveSig] int AddObject([MarshalAs(UnmanagedType.IUnknown)] object item);
            [PreserveSig] int AddFromArray(IObjectArray source);
            [PreserveSig] int RemoveObjectAt(uint index);
            [PreserveSig] int Clear();
        }

        [ComImport, Guid("000214f9-0000-0000-c000-000000000046"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IShellLinkW
        {
            [PreserveSig] int GetPath(nint path, int maximum, nint findData, uint flags);
            [PreserveSig] int GetIDList(out nint idList);
            [PreserveSig] int SetIDList(nint idList);
            [PreserveSig] int GetDescription(nint description, int maximum);
            [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
            [PreserveSig] int GetWorkingDirectory(nint directory, int maximum);
            [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
            [PreserveSig] int GetArguments(nint arguments, int maximum);
            [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
            [PreserveSig] int GetHotkey(out ushort hotkey);
            [PreserveSig] int SetHotkey(ushort hotkey);
            [PreserveSig] int GetShowCmd(out int showCommand);
            [PreserveSig] int SetShowCmd(int showCommand);
            [PreserveSig] int GetIconLocation(nint path, int maximum, out int index);
            [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            [PreserveSig] int Resolve(nint owner, uint flags);
            [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(in PropertyKey key, nint value);
            [PreserveSig] int SetValue(in PropertyKey key, in PropVariant value);
            [PreserveSig] int Commit();
        }

        [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        internal static extern int SetCurrentProcessExplicitAppUserModelID(
            [MarshalAs(UnmanagedType.LPWStr)] string appId);

        [DllImport("ole32.dll", ExactSpelling = true)]
        internal static extern int CoInitializeEx(nint reserved, uint coInit);

        [DllImport("ole32.dll", ExactSpelling = true)]
        internal static extern void CoUninitialize();

        [DllImport("ole32.dll", EntryPoint = "CoCreateInstance", ExactSpelling = true)]
        internal static extern int CreateDestinationList(
            in Guid clsid, nint outer, uint context, in Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out ICustomDestinationList result);

        [DllImport("ole32.dll", EntryPoint = "CoCreateInstance", ExactSpelling = true)]
        internal static extern int CreateCollection(
            in Guid clsid, nint outer, uint context, in Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IObjectCollection result);

        [DllImport("ole32.dll", EntryPoint = "CoCreateInstance", ExactSpelling = true)]
        internal static extern int CreateShellLink(
            in Guid clsid, nint outer, uint context, in Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IShellLinkW result);
    }
}
