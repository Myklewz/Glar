using System.Runtime.InteropServices;

namespace GlassDock;

/// <summary>Shell COM interfaces used to list installed apps and get their icons.</summary>
internal static class ShellInterop
{
    public static Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    public static Guid IID_IShellItem2 = new("7e9fb0d3-919f-4307-ab2e-9b1860310c93");
    public static Guid IID_IEnumShellItems = new("70629033-e363-4a28-a567-0db78006e6d7");
    public static Guid BHID_EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
    public static Guid IID_IPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

    public static Native.PROPERTYKEY PKEY_Link_TargetParsingPath = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);
    public static Native.PROPERTYKEY PKEY_AppUserModel_ID = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

    public const uint SIGDN_NORMALDISPLAY = 0;
    public const uint SIGDN_PARENTRELATIVEPARSING = 0x80018001;
    public const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

    public const int SIIGBF_RESIZETOFIT = 0x0;
    public const int SIIGBF_BIGGERSIZEOK = 0x1;
    public const int SIIGBF_ICONONLY = 0x4;

    public static IShellItem CreateItem(string parsingName)
    {
        Native.SHCreateItemFromParsingName(parsingName, 0, ref IID_IShellItem, out object o);
        return (IShellItem)o;
    }

    public static string? DisplayName(IShellItem item, uint sigdn)
    {
        try
        {
            item.GetDisplayName(sigdn, out nint p);
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        catch
        {
            return null;
        }
    }

    public static string? GetString(IShellItem item, Native.PROPERTYKEY key)
    {
        if (item is not IShellItem2 item2) return null;
        try
        {
            if (item2.GetString(ref key, out nint p) != 0 || p == 0) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The AppUserModelID a window belongs to (how the taskbar groups windows), if it has one.</summary>
    public static string? WindowAppId(nint hwnd)
    {
        try
        {
            var iid = IID_IPropertyStore;
            if (Native.SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0 || store is null) return null;
            try
            {
                var key = PKEY_AppUserModel_ID;
                if (store.GetValue(ref key, out var pv) != 0) return null;
                try
                {
                    return pv.vt == 31 /* VT_LPWSTR */ && pv.pointerValue != 0 ? Marshal.PtrToStringUni(pv.pointerValue) : null;
                }
                finally
                {
                    Native.PropVariantClear(ref pv);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }
        catch
        {
            return null;
        }
    }
}

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
    void BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
    void GetParent(out IShellItem parent);
    void GetDisplayName(uint sigdnName, out nint name);
    void GetAttributes(uint mask, out uint attributes);
    void Compare(IShellItem other, uint hint, out int order);
}

[ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem2 : IShellItem
{
    // IShellItem
    new void BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
    new void GetParent(out IShellItem parent);
    new void GetDisplayName(uint sigdnName, out nint name);
    new void GetAttributes(uint mask, out uint attributes);
    new void Compare(IShellItem other, uint hint, out int order);
    // IShellItem2
    [PreserveSig] int GetPropertyStore(int flags, ref Guid riid, out nint store);
    [PreserveSig] int GetPropertyStoreWithCreateObject(int flags, nint punk, ref Guid riid, out nint store);
    [PreserveSig] int GetPropertyStoreForKeys(nint keys, uint count, int flags, ref Guid riid, out nint store);
    [PreserveSig] int GetPropertyDescriptionList(ref Native.PROPERTYKEY key, ref Guid riid, out nint list);
    [PreserveSig] int Update(nint pbc);
    [PreserveSig] int GetProperty(ref Native.PROPERTYKEY key, out Native.PROPVARIANT value);
    [PreserveSig] int GetCLSID(ref Native.PROPERTYKEY key, out Guid clsid);
    [PreserveSig] int GetFileTime(ref Native.PROPERTYKEY key, out long time);
    [PreserveSig] int GetInt32(ref Native.PROPERTYKEY key, out int value);
    [PreserveSig] int GetString(ref Native.PROPERTYKEY key, out nint value);
}

[ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEnumShellItems
{
    [PreserveSig] int Next(uint count, [MarshalAs(UnmanagedType.Interface)] out IShellItem item, out uint fetched);
    void Skip(uint count);
    void Reset();
    void Clone(out IEnumShellItems clone);
}

[ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItemImageFactory
{
    [PreserveSig] int GetImage(Native.SIZE size, int flags, out nint hbitmap);
}
