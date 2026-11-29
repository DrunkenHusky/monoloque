using System.Runtime.InteropServices;
using Monoloque.Core;
using NAudio.Wave;

namespace Monoloque.Windows;

// Foundry can return English phonetics for other languages when its language argument is absent.
// Identify the language from the audio before decoding. The AMD native recognizer does this itself.
internal static class SpeechLanguage
{
    private static string Folder => Path.Combine(AppContext.BaseDirectory, "engines", "language");
    private static string Model => Path.Combine(Folder, "ggml-tiny-q5_1.bin");
    private static readonly string[] Libraries = ["whisper.dll", "ggml-whisper.dll", "ggml-base-whisper.dll", "ggml-cpu-whisper.dll"];
    internal static bool Installed => LocalPath.IsLocal(Model) && new FileInfo(Model) is { Exists: true, Length: 32152673 } &&
        Libraries.Select(name => Path.Combine(Folder, name))
            .All(file => LocalPath.IsLocal(file) && new FileInfo(file) is { Exists: true, Length: > 0 });

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Open(byte[] model, nuint bytes);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Mel(IntPtr context, float[] samples, int count, int threads);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Identify(IntPtr context, int offset, int threads, IntPtr probabilities);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Code(int id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Close(IntPtr context);

    internal static string Detect(string wav, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Installed) throw new InvalidOperationException(T.Get("LanguageDetectorMissing"));
        using var input = new WaveFileReader(wav);
        if (input.WaveFormat is not { SampleRate: 16000, Channels: 1, BitsPerSample: 16 })
            throw new InvalidDataException(T.Get("InvalidMedia"));
        var pcm = new byte[Math.Min(input.Length, 30 * 16000 * 2)];
        input.ReadExactly(pcm);
        var samples = new float[pcm.Length / 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(2 * i)) / 32768f;
        var weights = File.ReadAllBytes(Model);
        var threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        var folders = RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? new[] { Path.Combine(AppContext.BaseDirectory, "engines", "vulkan"), Folder } : [Folder];
        foreach (var folder in folders)
        {
            token.ThrowIfCancellationRequested();
            var dll = Path.Combine(folder, "whisper.dll");
            if (!LocalPath.IsLocal(dll) || !NativeLibrary.TryLoad(dll, typeof(SpeechLanguage).Assembly,
                DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32, out var library))
                continue;
            try
            {
                TFunction Export<TFunction>(string name) where TFunction : Delegate =>
                    Marshal.GetDelegateForFunctionPointer<TFunction>(NativeLibrary.GetExport(library, name));
                var release = Export<Close>("whisper_free");
                var context = Export<Open>("whisper_init_from_buffer")(weights, (nuint)weights.Length);
                if (context == IntPtr.Zero) continue;
                try
                {
                    if (Export<Mel>("whisper_pcm_to_mel")(context, samples, samples.Length, threads) != 0) continue;
                    token.ThrowIfCancellationRequested();
                    int id = Export<Identify>("whisper_lang_auto_detect")(context, 0, threads, IntPtr.Zero);
                    if (id >= 0 && Marshal.PtrToStringUTF8(Export<Code>("whisper_lang_str")(id)) is { Length: > 0 } code)
                        return code;
                }
                finally { release(context); }
            }
            finally { NativeLibrary.Free(library); }
        }
        throw new InvalidOperationException(T.Get("LanguageDetectorMissing"));
    }
}
