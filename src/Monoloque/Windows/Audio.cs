using System.Buffers.Binary;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Monoloque.Windows;

internal sealed record Microphone(string Id, string Name)
{
    public static Microphone[] List()
    {
        using var enumerator = new MMDeviceEnumerator();
        var result = new List<Microphone> { new("", Core.T.Get("DefaultMic")) };
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (device)
                result.Add(new(device.ID, device.FriendlyName));
        }

        return result.ToArray();
    }
}

internal sealed class MicrophoneCapture : IDisposable
{
    private readonly MMDevice device;
    private readonly WasapiCapture capture;
    private readonly PrivateRecording writer;
    private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object writeLock = new();
    private Exception? writeFailure;
    private float level;
    private readonly WaveFormat meterFormat;
    private long lastFlush = Environment.TickCount64;
    private bool disposed;

    private long bytesWritten;
    public long BytesWritten => Interlocked.Read(ref bytesWritten);
    public int BytesPerSecond => meterFormat.AverageBytesPerSecond;
    public float Level => Volatile.Read(ref level);
    public Task Completion => stopped.Task;

    public MicrophoneCapture(string id, string path)
    {
        using var enumerator = new MMDeviceEnumerator();
        device = string.IsNullOrEmpty(id) ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console) :
            enumerator.GetDevice(id);
        try
        {
            capture = new WasapiCapture(device);
            meterFormat = capture.WaveFormat is WaveFormatExtensible extended
                ? extended.ToStandardWaveFormat() : capture.WaveFormat;
            try { writer = new PrivateRecording(path, capture.WaveFormat); }
            catch
            {
                capture.Dispose();
                throw;
            }
        }
        catch
        {
            device.Dispose();
            throw;
        }

        capture.DataAvailable += DataAvailable;
        capture.RecordingStopped += RecordingStopped;
    }

    public void Start() => capture.StartRecording();

    public async Task StopAsync()
    {
        capture.StopRecording();
        await stopped.Task;
    }

    private void DataAvailable(object? sender, WaveInEventArgs args)
    {
        lock (writeLock)
        {
            if (disposed || writeFailure is not null)
                return;
            try
            {
                writer.Write(args.Buffer, 0, args.BytesRecorded);
                Interlocked.Add(ref bytesWritten, args.BytesRecorded);
                if (Environment.TickCount64 - lastFlush > 1000)
                {
                    writer.Flush();
                    lastFlush = Environment.TickCount64;
                }

                var format = meterFormat;
                var peak = 0f;
                var sampleSize = format.BitsPerSample / 8;
                if (sampleSize is not (2 or 3 or 4))
                    return;
                // WASAPI generally supplies IEEE float or signed 16-bit PCM in shared mode.
                for (var offset = 0; offset + sampleSize <= args.BytesRecorded; offset += sampleSize)
                {
                    if (format.BitsPerSample == 32)
                    {
                        var sample = BinaryPrimitives.ReadInt32LittleEndian(args.Buffer.AsSpan(offset, 4));
                        var value = format.Encoding == WaveFormatEncoding.IeeeFloat
                            ? BitConverter.Int32BitsToSingle(sample) : sample / 2147483648f;
                        peak = Math.Max(peak, Math.Abs(value));
                    }
                    else if (format.BitsPerSample == 16)
                    {
                        var sample = BinaryPrimitives.ReadInt16LittleEndian(args.Buffer.AsSpan(offset, 2));
                        peak = Math.Max(peak, Math.Abs(sample / 32768f));
                    }
                    else if (format.BitsPerSample == 24)
                    {
                        var span = args.Buffer.AsSpan(offset, 3);
                        var sample = span[0] << 8 | span[1] << 16 | span[2] << 24;
                        peak = Math.Max(peak, Math.Abs(sample / 2147483648f));
                    }
                }
                Volatile.Write(ref level, float.IsFinite(peak) ? Math.Min(peak, 1) : 0);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                writeFailure = error;
                capture.StopRecording();
            }
        }
    }

    private void RecordingStopped(object? sender, StoppedEventArgs args)
    {
        lock (writeLock)
        {
            Exception? failure = args.Exception ?? writeFailure;
            try { writer.Dispose(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            { failure ??= error; }

            if (failure is null)
                stopped.TrySetResult();
            else
                stopped.TrySetException(failure);
        }
    }

    public void Dispose()
    {
        // WasapiCapture joins its worker thread when it is disposed.
        try { capture.Dispose(); }
        finally
        {
            lock (writeLock)
            {
                disposed = true;
                try { writer.Dispose(); }
                finally { device.Dispose(); }
            }
        }
    }
}

internal static class AudioFiles
{
    public static IEnumerable<string> Segment(string path, string work, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(work);
        var privateRecording = Path.GetExtension(path).Equals(".mqa", StringComparison.OrdinalIgnoreCase);
        using var source = privateRecording ? null : File.OpenRead(path);
        using var reader = source is null ? PrivateRecording.Open(path) : OpenMedia(source, path);
        var format = new WaveFormat(16000, 16, 1);
        using var resampled = reader.WaveFormat.Equals(format) ? null :
            new MediaFoundationResampler(reader, format) { ResamplerQuality = 60 };
        IWaveProvider audio = resampled is null ? reader : resampled;
        var buffer = new byte[28 * format.AverageBytesPerSecond];
        var used = 0;
        var file = Path.Combine(work, $"segment-{Guid.NewGuid():N}.wav");

        while (true)
        {
            token.ThrowIfCancellationRequested();
            var read = audio.Read(buffer, used, buffer.Length - used);
            used += read;
            if (read != 0 && used < buffer.Length)
                continue;
            if (used == 0)
                yield break;

            var end = read == 0 ? used : QuietBoundary(buffer, format);
            if (HasSound(buffer.AsSpan(0, end)))
            {
                // Only this segment exists while Whisper is reading it. Iterator disposal also
                // removes it when inference fails, the user cancels, or enumeration ends early.
                try
                {
                    using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var writer = new WaveFileWriter(output, format))
                        writer.Write(buffer, 0, end);
                    yield return file;
                }
                finally { Core.DraftStore.TryDelete(file); }
            }
            if (read == 0)
                yield break;
            used -= end;
            Buffer.BlockCopy(buffer, end, buffer, 0, used);
        }
    }

    // Return null until the last encrypted WASAPI block has been flushed.
    internal static bool? WriteLiveWindow(string recording, long start, ref long end, bool closed, string destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var reader = PrivateRecording.Open(recording);
        if (reader.Length < end)
        {
            if (closed || reader.Length <= start) return null;
            end = reader.Length;
        }
        reader.Position = start;
        var window = new AudioWindow(reader, end - start);
        var format = new WaveFormat(16000, 16, 1);
        using var converted = reader.WaveFormat.Equals(format) ? null :
            new MediaFoundationResampler(window, format) { ResamplerQuality = 60 };
        IWaveProvider audio = converted is null ? window : converted;
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new WaveFileWriter(output, format);
        var buffer = new byte[16384];
        var heard = false;
        int read;
        while ((read = audio.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            heard |= HasSound(buffer.AsSpan(0, read));
            writer.Write(buffer, 0, read);
        }
        return heard;
    }

    private sealed class AudioWindow(WaveStream reader, long remaining) : IWaveProvider
    {
        public WaveFormat WaveFormat => reader.WaveFormat;

        public int Read(byte[] buffer, int offset, int count)
        {
            int read = reader.Read(buffer, offset, (int)Math.Min(count, remaining));
            remaining -= read;
            return read;
        }
    }

    private static WaveStream OpenMedia(FileStream source, string path)
    {
        try { return new StreamMediaFoundationReader(source, new MediaFoundationReader.MediaFoundationReaderSettings { SingleReaderObject = true }); }
        catch (Exception error) when ((error is System.Runtime.InteropServices.COMException or FormatException) &&
            Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            source.Position = 0;
            return new WaveFileReader(source);
        }
    }

    private static bool HasSound(ReadOnlySpan<byte> samples)
    {
        for (var offset = 0; offset + 1 < samples.Length; offset += 2)
        {
            var value = BinaryPrimitives.ReadInt16LittleEndian(samples[offset..]);
            if (value is < -90 or > 90)
                return true;
        }
        return false;
    }

    private static int QuietBoundary(byte[] buffer, WaveFormat format)
    {
        var step = format.AverageBytesPerSecond / 20;
        var bestEnergy = long.MaxValue;
        var boundary = buffer.Length;
        for (var pos = buffer.Length - step; pos >= buffer.Length - 3 * format.AverageBytesPerSecond; pos -= step)
        {
            long energy = 0;
            for (var sample = pos; sample < pos + step; sample += 2)
            {
                var value = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(sample, 2));
                energy += Math.Abs((int)value);
            }
            if (energy >= bestEnergy)
                continue;
            bestEnergy = energy;
            boundary = pos + step / 2;
        }
        return boundary;
    }
}
