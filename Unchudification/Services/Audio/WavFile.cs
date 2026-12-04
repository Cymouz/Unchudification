using System.IO;

namespace Unchudification.Services.Audio;

/// <summary>Reads uncompressed WAV files (16-bit PCM or 32-bit float) into mono 16 kHz.</summary>
public static class WavFile
{
    public static float[] ReadMono16k(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (new string(reader.ReadChars(4)) != "RIFF")
        {
            throw new InvalidDataException("Not a WAV file.");
        }

        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE")
        {
            throw new InvalidDataException("Not a WAV file.");
        }

        int format = 0, channels = 0, sampleRate = 0, bits = 0;
        while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
        {
            var id = new string(reader.ReadChars(4));
            var size = reader.ReadInt32();
            var next = reader.BaseStream.Position + size + (size & 1);
            if (id == "fmt ")
            {
                format = reader.ReadUInt16();
                channels = reader.ReadUInt16();
                sampleRate = reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadUInt16();
                bits = reader.ReadUInt16();
                if (format == 0xFFFE && size >= 40)
                {
                    // WAVE_FORMAT_EXTENSIBLE: the real format is the first 2 bytes of the sub-format GUID.
                    reader.ReadUInt16();
                    reader.ReadUInt16();
                    reader.ReadUInt32();
                    format = reader.ReadUInt16();
                }
            }
            else if (id == "data")
            {
                if (channels == 0)
                {
                    throw new InvalidDataException("WAV data before format.");
                }

                var bytes = reader.ReadBytes(size);
                float[] samples;
                if (format == 1 && bits == 16)
                {
                    samples = new float[bytes.Length / 2];
                    for (var index = 0; index < samples.Length; index++)
                    {
                        samples[index] = BitConverter.ToInt16(bytes, index * 2) / 32768f;
                    }
                }
                else if (format == 3 && bits == 32)
                {
                    samples = new float[bytes.Length / 4];
                    Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 4);
                }
                else
                {
                    throw new InvalidDataException("Only 16-bit PCM and 32-bit float WAV files are supported.");
                }

                return AudioCueMatcher.ToMono16k(samples, channels, sampleRate);
            }

            reader.BaseStream.Position = next;
        }

        throw new InvalidDataException("The WAV file has no audio data.");
    }
}
