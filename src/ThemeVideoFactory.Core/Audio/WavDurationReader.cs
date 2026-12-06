using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace ThemeVideoFactory.Core.Audio;

public static class WavDurationReader
{
    public static double ReadDurationSeconds(string wavPath)
    {
        using var fs = new FileStream(wavPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> riffHeader = stackalloc byte[12];
        if (fs.Read(riffHeader) < 12 ||
            !riffHeader[..4].SequenceEqual("RIFF"u8) ||
            !riffHeader[8..12].SequenceEqual("WAVE"u8))
        {
            throw new InvalidDataException($"'{wavPath}' is not a valid RIFF/WAVE file.");
        }

        var byteRate = 0;
        var dataSize = 0;
        Span<byte> chunkHeader = stackalloc byte[8];
        Span<byte> fmtBuffer = stackalloc byte[16];

        while (fs.Read(chunkHeader) == 8)
        {
            var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(chunkHeader[4..8]);
            if (chunkHeader[..4].SequenceEqual("fmt "u8))
            {
                var fmtSlice = fmtBuffer[..Math.Min(chunkSize, fmtBuffer.Length)];
                if (fs.Read(fmtSlice) >= 12)
                {
                    byteRate = BinaryPrimitives.ReadInt32LittleEndian(fmtSlice[8..12]);
                }

                var remaining = chunkSize - fmtSlice.Length;
                if (remaining > 0)
                {
                    fs.Seek(remaining, SeekOrigin.Current);
                }
            }
            else if (chunkHeader[..4].SequenceEqual("data"u8))
            {
                dataSize = chunkSize;
                break;
            }
            else
            {
                fs.Seek(chunkSize, SeekOrigin.Current);
            }

            if ((chunkSize & 1) == 1)
            {
                fs.Seek(1, SeekOrigin.Current);
            }
        }

        if (byteRate <= 0)
        {
            throw new InvalidDataException($"WAV file '{wavPath}' is missing a valid fmt chunk.");
        }

        return (double)dataSize / byteRate;
    }

    public static async Task<long> WriteFallbackPcmWavAsync(
        Stream destination,
        double durationSec,
        int sampleRate = 16_000,
        CancellationToken cancellationToken = default)
    {
        const short channels = 1;
        const short bitsPerSample = 16;
        var safeDuration = Math.Clamp(durationSec, 0.25, 180.0);
        var totalSamples = (int)Math.Round(safeDuration * sampleRate);
        var bytesPerSample = channels * (bitsPerSample / 8);
        var dataBytes = totalSamples * bytesPerSample;
        var byteRate = sampleRate * bytesPerSample;
        short blockAlign = (short)bytesPerSample;

        var header = new byte[44];
        Encoding.ASCII.GetBytes("RIFF", header.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4, 4), 36 + dataBytes);
        Encoding.ASCII.GetBytes("WAVE", header.AsSpan(8, 4));
        Encoding.ASCII.GetBytes("fmt ", header.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(22, 2), channels);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28, 4), byteRate);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(32, 2), blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34, 2), bitsPerSample);
        Encoding.ASCII.GetBytes("data", header.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(40, 4), dataBytes);

        await destination.WriteAsync(header, cancellationToken);

        const int chunkSize = 4096;
        var buffer = ArrayPool<byte>.Shared.Rent(chunkSize);
        try
        {
            Array.Clear(buffer, 0, chunkSize);
            var remaining = dataBytes;
            while (remaining > 0)
            {
                var toWrite = Math.Min(remaining, chunkSize);
                await destination.WriteAsync(buffer.AsMemory(0, toWrite), cancellationToken);
                remaining -= toWrite;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return 44L + dataBytes;
    }
}
