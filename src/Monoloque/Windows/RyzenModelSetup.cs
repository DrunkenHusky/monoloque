using System.Net.Http;
using System.Security.Cryptography;
using Monoloque.Core;

namespace Monoloque.Windows;

internal static class RyzenModelSetup
{
    internal static async Task PrepareAsync(string root, Action<string> progress, CancellationToken token)
    {
        if (!ModelSetup.IsHelperProcess) throw new InvalidOperationException();
        var folder = RyzenSpeech.Cache(root);
        if (!LocalPath.IsLocal(folder)) throw new IOException(T.Get("LocalDataRequired"));
        Directory.CreateDirectory(folder);
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        await DownloadAsync(RyzenSpeech.Model,
            "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-small-q5_1.bin",
            190085487, "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb");
        await DownloadAsync(RyzenSpeech.Encoder,
            "https://huggingface.co/amd/whisper-small-onnx-npu/resolve/066b086723c5da7f18d4838e88448ec81321fd81/ggml-small-encoder-vitisai.rai",
            123362428, "03ee01732e2b6c46ebf3f5913703368b91eb3aef838b95babdc5a3ac98e1f161");

        async Task DownloadAsync(string name, string uri, long size, string digest)
        {
            var path = Path.Combine(folder, name);
            var temporary = path + ".download";
            if (!LocalPath.IsLocal(path) || !LocalPath.IsLocal(temporary)) throw new IOException(T.Get("LocalDataRequired"));
            if (File.Exists(path) && new FileInfo(path).Length == size)
            {
                using var existing = File.OpenRead(path);
                if (Convert.ToHexStringLower(await SHA256.HashDataAsync(existing, token)) == digest) return;
            }
            try
            {
                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                using var source = await response.Content.ReadAsStreamAsync(token);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var output = File.Create(temporary))
                {
                    var buffer = new byte[131072];
                    long total = 0;
                    int read;
                    while ((read = await source.ReadAsync(buffer, token)) > 0)
                    {
                        total += read;
                        if (total > size) throw new InvalidDataException();
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), token);
                        progress(T.Format("ProgressDownload", name, total * 100.0 / size));
                    }
                    if (total != size || Convert.ToHexStringLower(hash.GetHashAndReset()) != digest)
                        throw new InvalidDataException();
                }
                File.Move(temporary, path, overwrite: true);
            }
            finally { DraftStore.TryDelete(temporary); }
        }
    }
}
