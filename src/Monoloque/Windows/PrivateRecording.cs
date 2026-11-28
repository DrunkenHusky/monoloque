using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using NAudio.Wave;

namespace Monoloque.Windows;

// Each completed block can be recovered after a crash. The per-capture key and WASAPI
// format are wrapped together with Windows DPAPI. Only the short final block may be partial.
internal sealed class PrivateRecording : IDisposable
{
    private const int BlockSize = 64 * 1024;
    private const int TagSize = 16;
    private const int FrameSize = sizeof(int) + BlockSize + TagSize;
    private static ReadOnlySpan<byte> Magic => "MQA1"u8;

    private readonly FileStream file;
    private readonly AesGcm cipher;
    private readonly byte[] block = new byte[BlockSize];
    private readonly byte[] encrypted = new byte[BlockSize];
    private int buffered;
    private long sequence;
    private bool disposed;

    public PrivateRecording(string path, WaveFormat format)
    {
        using var header = new MemoryStream();
        var key = RandomNumberGenerator.GetBytes(32);
        byte[] wrapped;
        try
        {
            header.Write(key);
            using var writer = new BinaryWriter(header, Encoding.UTF8, leaveOpen: true);
            format.Serialize(writer);
            var clear = header.ToArray();
            try { wrapped = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser); }
            finally { CryptographicOperations.ZeroMemory(clear); }
            cipher = new AesGcm(key, TagSize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(header.GetBuffer());
        }
        try
        {
            file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            try
            {
                file.Write(Magic);
                using var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
                writer.Write(wrapped.Length);
                writer.Write(wrapped);
                writer.Flush();
            }
            catch { file.Dispose(); throw; }
        }
        catch { cipher.Dispose(); throw; }
    }

    public void Write(byte[] source, int offset, int count)
    {
        var remaining = source.AsSpan(offset, count);
        while (!remaining.IsEmpty)
        {
            int take = Math.Min(BlockSize - buffered, remaining.Length);
            remaining[..take].CopyTo(block.AsSpan(buffered));
            buffered += take;
            remaining = remaining[take..];
            if (buffered == BlockSize)
                WriteFrame();
        }
    }

    private void WriteFrame()
    {
        Span<byte> nonce = stackalloc byte[12];
        GetNonce(sequence++, nonce);
        Span<byte> tag = stackalloc byte[TagSize];
        cipher.Encrypt(nonce, block.AsSpan(0, buffered), encrypted.AsSpan(0, buffered), tag);
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, buffered);
        // A failed write leaves only an incomplete tail. Do not retry it on Dispose.
        int count = buffered;
        buffered = 0;
        file.Write(length);
        file.Write(encrypted, 0, count);
        file.Write(tag);
    }

    private static void GetNonce(long sequence, Span<byte> nonce)
    {
        nonce.Clear();
        BinaryPrimitives.WriteInt64LittleEndian(nonce, sequence);
    }

    public void Flush() => file.Flush();

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try { if (buffered > 0) WriteFrame(); }
        finally
        {
            CryptographicOperations.ZeroMemory(block);
            cipher.Dispose();
            file.Dispose();
        }
    }

    public static WaveStream Open(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
            if (!reader.ReadBytes(4).AsSpan().SequenceEqual(Magic))
                throw new InvalidDataException("Invalid recording header.");
            var headerSize = reader.ReadInt32();
            if (headerSize is < 1 or > 8192)
                throw new InvalidDataException("Invalid recording header size.");
            var header = ProtectedData.Unprotect(reader.ReadBytes(headerSize), null, DataProtectionScope.CurrentUser);
            try
            {
                using var stream = new MemoryStream(header, writable: false);
                using var formatReader = new BinaryReader(stream);
                stream.Position = 32;
                int formatSize = formatReader.ReadInt32();
                if (formatSize is < 16 or > 4096 || formatSize != stream.Length - stream.Position)
                    throw new InvalidDataException("Invalid recording format.");
                var format = WaveFormat.FromFormatChunk(formatReader, formatSize);
                // Preserve the concrete WaveFormatExtensible type expected by Media Foundation.
                var pointer = WaveFormat.MarshalToPtr(format);
                try { format = WaveFormat.MarshalFromPtr(pointer); }
                finally { Marshal.FreeHGlobal(pointer); }
                return new RecordingReader(file, header.AsSpan(0, 32), format);
            }
            finally { CryptographicOperations.ZeroMemory(header); }
        }
        catch { file.Dispose(); throw; }
    }

    private sealed class RecordingReader : WaveStream
    {
        private readonly FileStream source;
        private readonly AesGcm cipher;
        private readonly byte[] plaintext = new byte[BlockSize];
        private readonly byte[] ciphertext = new byte[BlockSize];
        private int used;
        private int available;
        private long sequence;
        private long position;
        private readonly long authenticatedLength;
        public override WaveFormat WaveFormat { get; }
        private readonly long framesStart;
        public override bool CanSeek => true;
        public override long Position
        {
            get => position;
            set
            {
                if (value < 0 || value > Length || value % WaveFormat.BlockAlign != 0)
                    throw new ArgumentOutOfRangeException(nameof(value));
                sequence = value / BlockSize;
                source.Position = framesStart + sequence * FrameSize;
                position = sequence * BlockSize;
                used = available = 0;
                if (value != position)
                {
                    ReadFrame();
                    used = (int)(value - position);
                    position = value;
                }
            }
        }
        public override long Length { get; }

        public RecordingReader(FileStream file, ReadOnlySpan<byte> key, WaveFormat format)
        {
            source = file;
            WaveFormat = format;
            long start = framesStart = file.Position;
            long bytes = file.Length - start;
            long complete = bytes / FrameSize;
            authenticatedLength = complete * BlockSize;
            long tail = bytes % FrameSize;
            if (tail >= sizeof(int))
            {
                file.Position = start + complete * FrameSize;
                Span<byte> size = stackalloc byte[sizeof(int)];
                file.ReadExactly(size);
                int count = BinaryPrimitives.ReadInt32LittleEndian(size);
                if (count <= 0 || count > BlockSize)
                    throw new InvalidDataException("Invalid recording block.");
                if (tail == sizeof(int) + count + TagSize)
                    authenticatedLength += count;
            }
            if (format.BlockAlign <= 0)
                throw new InvalidDataException("Invalid audio block alignment.");
            // An interrupted capture may end between samples, e.g. six-byte stereo
            // frames in 24-bit PCM. Authenticate the entire block, expose whole frames.
            Length = authenticatedLength - authenticatedLength % format.BlockAlign;
            file.Position = start;
            cipher = new AesGcm(key, TagSize);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = buffer.AsSpan(offset, count);
            while (!remaining.IsEmpty && position < Length)
            {
                if (used == available)
                    ReadFrame();
                int take = (int)Math.Min(Length - position, Math.Min(available - used, remaining.Length));
                plaintext.AsSpan(used, take).CopyTo(remaining);
                remaining = remaining[take..];
                used += take;
                position += take;
            }
            return count - remaining.Length;
        }

        private void ReadFrame()
        {
            Span<byte> size = stackalloc byte[sizeof(int)];
            source.ReadExactly(size);
            available = BinaryPrimitives.ReadInt32LittleEndian(size);
            if (available != Math.Min(BlockSize, authenticatedLength - position))
                throw new InvalidDataException("Invalid recording block.");
            var ciphertextBlock = ciphertext.AsSpan(0, available);
            source.ReadExactly(ciphertextBlock);
            Span<byte> tag = stackalloc byte[TagSize];
            source.ReadExactly(tag);
            Span<byte> nonce = stackalloc byte[12];
            GetNonce(sequence++, nonce);
            cipher.Decrypt(nonce, ciphertextBlock, tag, plaintext.AsSpan(0, available));
            used = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CryptographicOperations.ZeroMemory(plaintext);
                cipher.Dispose();
                source.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
