using System.Runtime.InteropServices;

namespace Glar;

/// <summary>Windows' own colour dialog.</summary>
internal static class ColorPicker
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CHOOSECOLOR
    {
        public uint lStructSize;
        public nint hwndOwner, hInstance;
        public uint rgbResult;
        public nint lpCustColors;
        public uint Flags;
        public nint lCustData, lpfnHook, lpTemplateName;
    }

    [DllImport("comdlg32.dll", EntryPoint = "ChooseColorW")] private static extern bool ChooseColor(ref CHOOSECOLOR cc);

    private static int _open;

    /// <summary>Asks for a colour ("#RRGGBB") on a thread of its own, so the dock goes on meanwhile. Null if it was called off.</summary>
    public static void Ask(string from, Action<string?> done)
    {
        if (Interlocked.Exchange(ref _open, 1) == 1) return;
        var t = new Thread(() =>
        {
            string? picked = null;
            nint custom = Marshal.AllocHGlobal(64);
            try
            {
                for (int i = 0; i < 16; i++) Marshal.WriteInt32(custom, i * 4, 0xFFFFFF);
                uint.TryParse(from.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, null, out uint c);
                uint Swap(uint v) => (v & 0xFF) << 16 | v & 0xFF00 | v >> 16 & 0xFF; // Windows counts from blue
                Marshal.WriteInt32(custom, 0, (int)Swap(c));
                var cc = new CHOOSECOLOR { lStructSize = (uint)Marshal.SizeOf<CHOOSECOLOR>(), rgbResult = Swap(c), lpCustColors = custom, Flags = 1 | 2 /* RGBINIT | FULLOPEN */ };
                if (ChooseColor(ref cc)) picked = $"#{Swap(cc.rgbResult):X6}";
            }
            catch (Exception ex)
            {
                Log.Write($"Colour dialog: {ex.Message}");
            }
            finally
            {
                Marshal.FreeHGlobal(custom);
                _open = 0;
            }
            done(picked);
        })
        { IsBackground = true, Name = "Colour" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }
}
