using System.Runtime.InteropServices;

namespace Monoloque.Windows;

// Windows Extended Linguistic Services, restricted to the built-in offline language detector.
internal static class OfflineLanguage
{
    internal static string Detect(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var guid = Marshal.AllocHGlobal(16);
        try
        {
            Marshal.StructureToPtr(new Guid("cf7e00b1-909b-4d95-a8f4-611f7c377702"), guid, false);
            var options = new EnumOptions { Size = (nuint)Marshal.SizeOf<EnumOptions>(), Guid = guid, Flags = 2 };
            if (MappingGetServices(ref options, out var services, out var count) < 0) return "";
            try
            {
                if (count == 0) return "";
                var bag = new PropertyBag { Size = (nuint)Marshal.SizeOf<PropertyBag>() };
                if (MappingRecognizeText(services, text, Math.Min(text.Length, 4096), 0, IntPtr.Zero, ref bag) < 0) return "";
                try
                {
                    if (bag.Count == 0) return "";
                    var range = Marshal.PtrToStructure<DataRange>(bag.Ranges);
                    if (range.Data == IntPtr.Zero || range.Bytes is < 2 or > 65536) return "";
                    return Marshal.PtrToStringUni(range.Data, (int)range.Bytes / 2)?.Split('\0')[0] ?? "";
                }
                finally { MappingFreePropertyBag(ref bag); }
            }
            finally { MappingFreeServices(services); }
        }
        finally { Marshal.FreeHGlobal(guid); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumOptions
    {
        public nuint Size;
        public IntPtr Category, InputLanguage, OutputLanguage, InputScript, OutputScript, InputType, OutputType, Guid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataRange
    {
        public uint Start, End;
        public IntPtr Description;
        public uint DescriptionLength;
        public IntPtr Data;
        public uint Bytes;
        public IntPtr Type, Actions;
        public uint ActionCount;
        public IntPtr ActionNames;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyBag
    {
        public nuint Size;
        public IntPtr Ranges;
        public uint Count;
        public IntPtr ServiceData;
        public uint ServiceSize;
        public IntPtr CallerData;
        public uint CallerSize;
        public IntPtr Context;
    }

    [DllImport("elscore.dll")] private static extern int MappingGetServices(ref EnumOptions options, out IntPtr services, out uint count);
    [DllImport("elscore.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MappingRecognizeText(IntPtr service, string text, int length, int start, IntPtr options, ref PropertyBag bag);
    [DllImport("elscore.dll")] private static extern int MappingFreePropertyBag(ref PropertyBag bag);
    [DllImport("elscore.dll")] private static extern int MappingFreeServices(IntPtr services);
}
