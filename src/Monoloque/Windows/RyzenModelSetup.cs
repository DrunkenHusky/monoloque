using System.Net.Http;
using System.Security.Cryptography;
using Monoloque.Core;

namespace Monoloque.Windows;

internal static class RyzenModelSetup
{
    internal static async Task PrepareAsync(string root, bool medium, bool translation, Action<string> progress, CancellationToken token)
    {
        if (!ModelSetup.IsHelperProcess) throw new InvalidOperationException();
        var folder = RyzenSpeech.Cache(root);
        if (!LocalPath.IsLocal(folder)) throw new IOException(T.Get("LocalDataRequired"));
        Directory.CreateDirectory(folder);
        using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        await DownloadAsync(RyzenSpeech.Model,
            "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-small-q5_1.bin",
            RyzenSpeech.ModelBytes, "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb");
        await DownloadAsync(RyzenSpeech.Encoder,
            "https://huggingface.co/amd/whisper-small-onnx-npu/resolve/066b086723c5da7f18d4838e88448ec81321fd81/ggml-small-encoder-vitisai.rai",
            RyzenSpeech.EncoderBytes, "03ee01732e2b6c46ebf3f5913703368b91eb3aef838b95babdc5a3ac98e1f161");

        if (medium)
        {
            await DownloadAsync(RyzenSpeech.MediumModel,
                "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-medium-q5_0.bin",
                RyzenSpeech.MediumModelBytes, "19fea4b380c3a618ec4723c3eef2eb785ffba0d0538cf43f8f235e7b3b34220f");
            await DownloadAsync(RyzenSpeech.MediumEncoder,
                "https://huggingface.co/amd/whisper-medium-onnx-npu/resolve/8d3f2be23b32c4082edeca14322de112f1f0d709/ggml-medium-encoder-vitisai.rai",
                RyzenSpeech.MediumEncoderBytes, "62d40c5d0de4ad0f87f1c90eddabd46dd50e51f738b407fb55cdb68a85344e8f");
        }
        if (translation)
        {
            await DownloadAsync(VulkanTranslation.Model,
                "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/91cad51170dc346986eccefdc2dd33a9da36ead9/qwen2.5-1.5b-instruct-q4_k_m.gguf",
                VulkanTranslation.ModelBytes, "6a1a2eb6d15622bf3c96857206351ba97e1af16c30d7a74ee38970e434e9407e");
        }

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
                // A headers-only request must still time out while reading the response body.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(30));
                var download = timeout.Token;
                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, download);
                response.EnsureSuccessStatusCode();
                using var source = await response.Content.ReadAsStreamAsync(download);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var output = File.Create(temporary))
                {
                    var buffer = new byte[131072];
                    long total = 0;
                    int read;
                    while ((read = await source.ReadAsync(buffer, download)) > 0)
                    {
                        total += read;
                        if (total > size) throw new InvalidDataException();
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), download);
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
