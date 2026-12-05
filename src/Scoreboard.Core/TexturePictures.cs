using System.IO.Compression;
using System.Text;

namespace Scoreboard.Core;

/// <summary>One decoded texture picture: 8-bit BGRA, top row first.</summary>
public sealed class TexturePicture
{
    public int Width { get; init; }
    public int Height { get; init; }
    public byte[] Pixels { get; init; } = [];
}

/// <summary>
/// Reads the picture formats an artist actually exports a texture in. PNG, JPEG, BMP, GIF and
/// TIFF are handed to the operating system's imaging stack by the app; TGA and EXR are decoded
/// here, because those are the two a surface is usually authored in (Substance, Blender, Photoshop)
/// and the imaging stack does not read them. Everything decoded here comes out as BGRA, straight
/// alpha, top row first, ready to become a texture over a plate or text.
/// </summary>
public static class TexturePictures
{
    /// <summary>Every extension a texture may be imported from.</summary>
    public static readonly string[] Extensions =
        [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".tga", ".exr"];

    /// <summary>The dialog filter the paint window offers.</summary>
    public const string FileFilter =
        "Texture pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.tga;*.exr|" +
        "Portable network graphic (*.png)|*.png|" +
        "JPEG (*.jpg;*.jpeg)|*.jpg;*.jpeg|" +
        "Targa (*.tga)|*.tga|" +
        "OpenEXR (*.exr)|*.exr|" +
        "Tagged image (*.tif;*.tiff)|*.tif;*.tiff|" +
        "Bitmap and GIF (*.bmp;*.gif)|*.bmp;*.gif|" +
        "All files|*.*";

    public static bool IsSupported(string? path)
    {
        var extension = Path.GetExtension((path ?? "").Trim()).ToLowerInvariant();
        return extension.Length > 0 && Extensions.Contains(extension);
    }

    /// <summary>True when this file is decoded here rather than by the operating system.</summary>
    public static bool NeedsOwnReader(string? path)
    {
        var extension = Path.GetExtension((path ?? "").Trim()).ToLowerInvariant();
        return extension is ".tga" or ".exr";
    }

    /// <summary>
    /// Decodes a TGA or EXR file. Anything else returns null so the caller keeps using the
    /// platform decoder; a file that cannot be read also returns null rather than throwing in the
    /// middle of drawing a board.
    /// </summary>
    public static TexturePicture? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".tga" => DecodeTga(bytes),
                ".exr" => DecodeExr(bytes),
                _ => null
            };
        }
        catch { return null; }
    }

    // ---------- TGA ----------

    /// <summary>
    /// Targa: uncompressed and run-length true-colour and grayscale images at 8, 15, 16, 24 and
    /// 32 bits, honouring the origin flags so a texture painted bottom-up still arrives the right
    /// way up. Colour-mapped files are refused rather than decoded into the wrong colours.
    /// </summary>
    public static TexturePicture? DecodeTga(byte[] data)
    {
        if (data.Length < 18) return null;
        var idLength = data[0];
        var colorMapType = data[1];
        var imageType = data[2];
        var width = ReadUInt16(data, 12);
        var height = ReadUInt16(data, 14);
        var depth = data[16];
        var descriptor = data[17];
        if (width <= 0 || height <= 0 || colorMapType != 0) return null;
        var runLength = imageType is 10 or 11;
        var grayscale = imageType is 3 or 11;
        if (imageType is not (2 or 3 or 10 or 11)) return null;
        var bytesPerPixel = depth switch
        {
            8 => 1, 15 or 16 => 2, 24 => 3, 32 => 4, _ => 0
        };
        if (bytesPerPixel == 0) return null;
        if (!grayscale && depth == 8) return null;

        var topDown = (descriptor & 0x20) != 0;
        var rightToLeft = (descriptor & 0x10) != 0;
        var total = (long)width * height;
        if (total <= 0 || total > 64L * 1024 * 1024) return null;
        var pixels = new byte[total * 4];
        for (var index = 0; index < total; index++) pixels[index * 4 + 3] = 255;

        var source = 18 + idLength;
        if (source > data.Length) return null;
        var position = 0;

        void Put(ReadOnlySpan<byte> sample)
        {
            if (position >= total) return;
            var column = (int)(position % width);
            var row = (int)(position / width);
            position++;
            var x = rightToLeft ? width - 1 - column : column;
            var y = topDown ? row : height - 1 - row;
            var offset = (y * width + x) * 4;
            if (grayscale || depth == 8)
            {
                pixels[offset] = sample[0];
                pixels[offset + 1] = sample[0];
                pixels[offset + 2] = sample[0];
                return;
            }
            if (depth is 15 or 16)
            {
                // A1R5G5B5: blue in the low bits, then green, then red.
                var value = (ushort)(sample[0] | (sample[1] << 8));
                pixels[offset] = (byte)((value & 0x1F) * 255 / 31);
                pixels[offset + 1] = (byte)(((value >> 5) & 0x1F) * 255 / 31);
                pixels[offset + 2] = (byte)(((value >> 10) & 0x1F) * 255 / 31);
                // A 16-bit Targa's top bit is an attribute bit, not a real alpha, so the plate
                // stays opaque and the finish decides the surface's own transparency.
                return;
            }
            // Targa stores blue, green, red (and alpha) in that order.
            pixels[offset] = sample[0];
            pixels[offset + 1] = sample[1];
            pixels[offset + 2] = sample[2];
            if (depth == 32) pixels[offset + 3] = sample[3];
        }

        if (!runLength)
        {
            var bytes = (long)total * bytesPerPixel;
            if (source + bytes > data.Length) return null;
            for (var index = 0; index < total; index++)
                Put(data.AsSpan(source + index * bytesPerPixel, bytesPerPixel));
            return new TexturePicture { Width = width, Height = height, Pixels = pixels };
        }

        while (position < total)
        {
            if (source >= data.Length) return null;
            var header = data[source++];
            var count = (header & 0x7F) + 1;
            if (count > total - position) return null;
            if ((header & 0x80) != 0)
            {
                if (source + bytesPerPixel > data.Length) return null;
                var sample = data.AsSpan(source, bytesPerPixel);
                source += bytesPerPixel;
                for (var index = 0; index < count; index++) Put(sample);
            }
            else
            {
                if (source + (long)count * bytesPerPixel > data.Length) return null;
                for (var index = 0; index < count; index++)
                {
                    Put(data.AsSpan(source, bytesPerPixel));
                    source += bytesPerPixel;
                }
            }
        }
        return new TexturePicture { Width = width, Height = height, Pixels = pixels };
    }

    // ---------- OpenEXR ----------

    sealed record Channel(string Name, int PixelType, int Size);

    /// <summary>
    /// OpenEXR: single-part, scan-line files with none, RLE, ZIPS or ZIP compression and half or
    /// float samples. The first R, G, B, A or Y channels are used, in alphabetical order, which is
    /// how the format itself stores them. Values are linear, so RGB is converted to sRGB for a
    /// surface a viewer expects. Tiled, deep, multi-part and the lossy codecs return null with the
    /// file left untouched — a texture import that silently painted garbage would be worse.
    /// </summary>
    public static TexturePicture? DecodeExr(byte[] data)
    {
        if (data.Length < 8 || BitConverter.ToInt32(data, 0) != 0x01312F76) return null;
        var version = BitConverter.ToInt32(data, 4);
        // Bit 9 tiles, bit 11 deep data, bit 12 multi-part.
        if ((version & 0x200) != 0 || (version & 0x800) != 0 || (version & 0x1000) != 0) return null;

        var attributes = new Dictionary<string, (string Type, int Start, int Length)>(StringComparer.Ordinal);
        var offset = 8;
        while (offset < data.Length)
        {
            var nameEnd = Array.IndexOf(data, (byte)0, offset);
            if (nameEnd < 0) return null;
            if (nameEnd == offset) { offset = nameEnd + 1; break; }
            var name = Encoding.ASCII.GetString(data, offset, nameEnd - offset);
            var typeStart = nameEnd + 1;
            var typeEnd = Array.IndexOf(data, (byte)0, typeStart);
            if (typeEnd < 0 || typeEnd + 5 > data.Length) return null;
            var type = Encoding.ASCII.GetString(data, typeStart, typeEnd - typeStart);
            var size = BitConverter.ToInt32(data, typeEnd + 1);
            var valueStart = typeEnd + 5;
            if (size < 0 || size > data.Length || valueStart + size > data.Length) return null;
            attributes[name] = (type, valueStart, size);
            offset = valueStart + size;
        }

        if (!attributes.TryGetValue("dataWindow", out var window) || window.Length < 16) return null;
        var xMin = BitConverter.ToInt32(data, window.Start);
        var yMin = BitConverter.ToInt32(data, window.Start + 4);
        var xMax = BitConverter.ToInt32(data, window.Start + 8);
        var yMax = BitConverter.ToInt32(data, window.Start + 12);
        var width = xMax - xMin + 1;
        var height = yMax - yMin + 1;
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384) return null;

        if (!attributes.TryGetValue("channels", out var channelList)) return null;
        var channels = new List<Channel>();
        var position = channelList.Start;
        var channelEnd = channelList.Start + channelList.Length;
        while (position < channelEnd)
        {
            if (data[position] == 0) break;
            var nameEnd = Array.IndexOf(data, (byte)0, position);
            if (nameEnd < 0 || nameEnd >= channelEnd) return null;
            var name = Encoding.ASCII.GetString(data, position, nameEnd - position);
            position = nameEnd + 1;
            if (position + 16 > channelEnd) return null;
            var pixelType = BitConverter.ToInt32(data, position);
            var xSampling = BitConverter.ToInt32(data, position + 8);
            var ySampling = BitConverter.ToInt32(data, position + 12);
            position += 16;
            if (xSampling != 1 || ySampling != 1) return null;
            var sampleSize = pixelType switch { 0 => 4, 1 => 2, 2 => 4, _ => 0 };
            if (sampleSize == 0) return null;
            channels.Add(new Channel(name, pixelType, sampleSize));
        }
        if (channels.Count == 0) return null;
        channels.Sort((left, right) => string.CompareOrdinal(left.Name, right.Name));
        var known = channels.Where(channel => channel.Name is "R" or "G" or "B" or "A" or "Y").Take(4).ToList();
        if (known.Count == 0) return null;

        var compression = attributes.TryGetValue("compression", out var compressionValue) && compressionValue.Length >= 1
            ? data[compressionValue.Start]
            : (byte)0;
        var linesPerChunk = compression switch
        {
            0 => 1, 1 => 1, 2 => 1, 3 => 16, _ => 0
        };
        if (linesPerChunk == 0) return null;

        var chunkCount = (height + linesPerChunk - 1) / linesPerChunk;
        var tableStart = offset;
        if (tableStart + (long)chunkCount * 8 > data.Length) return null;
        var bytesPerLine = (long)width * channels.Sum(channel => channel.Size);
        var pixels = new byte[(long)width * height * 4];
        for (var index = 3; index < pixels.Length; index += 4) pixels[index] = 255;

        for (var chunk = 0; chunk < chunkCount; chunk++)
        {
            var chunkOffset = BitConverter.ToInt64(data, tableStart + chunk * 8);
            if (chunkOffset < 0 || chunkOffset + 8 > data.Length) return null;
            var y = BitConverter.ToInt32(data, (int)chunkOffset);
            var packedSize = BitConverter.ToInt32(data, (int)chunkOffset + 4);
            if (packedSize < 0 || chunkOffset + 8 + packedSize > data.Length) return null;
            var rows = (int)Math.Min(linesPerChunk, yMax - y + 1L);
            if (rows <= 0) continue;
            var expected = (int)(bytesPerLine * rows);
            if (expected <= 0 || expected > 256 * 1024 * 1024) return null;
            var packed = data.AsSpan((int)chunkOffset + 8, packedSize);
            byte[]? samples;
            if (packedSize == expected) samples = packed.ToArray();
            else if (compression == 1) samples = RleDecompress(packed, expected);
            else samples = ZipDecompress(packed, expected);
            if (samples is null) return null;

            var lineStart = 0;
            for (var line = 0; line < rows; line++)
            {
                var targetY = y + line - yMin;
                var channelStart = lineStart;
                foreach (var channel in channels)
                {
                    var sampleOffset = channelStart;
                    if (targetY >= 0 && targetY < height && known.Contains(channel))
                    {
                        for (var x = 0; x < width; x++)
                        {
                            var value = channel.Size == 2
                                ? HalfToFloat(BitConverter.ToUInt16(samples, sampleOffset))
                                : BitConverter.ToSingle(samples, sampleOffset);
                            var index = (targetY * width + x) * 4;
                            switch (channel.Name)
                            {
                                case "R": pixels[index + 2] = Encode(value); break;
                                case "G": pixels[index + 1] = Encode(value); break;
                                case "B": pixels[index] = Encode(value); break;
                                case "A": pixels[index + 3] = Encode(value); break;
                                case "Y":
                                    var grey = Encode(value);
                                    pixels[index] = grey;
                                    pixels[index + 1] = grey;
                                    pixels[index + 2] = grey;
                                    break;
                            }
                            sampleOffset += channel.Size;
                        }
                    }
                    channelStart += width * channel.Size;
                }
                lineStart += (int)bytesPerLine;
            }
        }
        return new TexturePicture { Width = width, Height = height, Pixels = pixels };
    }

    /// <summary>One byte per channel: the predictors and the interleave OpenEXR wraps around zlib or RLE.</summary>
    static void UnpredictAndReorder(Span<byte> buffer)
    {
        for (var index = 1; index < buffer.Length; index++)
            buffer[index] = (byte)(buffer[index - 1] + buffer[index] - 128);
        var half = (buffer.Length + 1) / 2;
        var reordered = new byte[buffer.Length];
        int first = 0, second = half, target = 0;
        while (target < reordered.Length)
        {
            reordered[target++] = buffer[first++];
            if (target >= reordered.Length) break;
            if (second < buffer.Length) reordered[target++] = buffer[second++];
        }
        reordered.CopyTo(buffer);
    }

    static byte[]? ZipDecompress(ReadOnlySpan<byte> packed, int expected)
    {
        try
        {
            using var input = new MemoryStream(packed.ToArray());
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            var output = new byte[expected];
            var read = 0;
            while (read < expected)
            {
                var count = zlib.Read(output, read, expected - read);
                if (count <= 0) break;
                read += count;
            }
            if (read != expected) return null;
            UnpredictAndReorder(output);
            return output;
        }
        catch { return null; }
    }

    static byte[]? RleDecompress(ReadOnlySpan<byte> packed, int expected)
    {
        var output = new byte[expected];
        var source = 0;
        var written = 0;
        while (source < packed.Length && written < expected)
        {
            var control = (sbyte)packed[source++];
            if (control < 0)
            {
                var count = -control;
                if (count > expected - written || source + count > packed.Length) return null;
                for (var index = 0; index < count; index++) output[written++] = packed[source + index];
                source += count;
            }
            else
            {
                var count = control + 1;
                if (count > expected - written || source >= packed.Length) return null;
                var value = packed[source++];
                for (var index = 0; index < count; index++) output[written++] = value;
            }
        }
        if (written != expected) return null;
        UnpredictAndReorder(output);
        return output;
    }

    /// <summary>EXR samples are scene-linear, and a surface is read as sRGB.</summary>
    static byte Encode(float value)
    {
        if (!float.IsFinite(value)) value = 0;
        var clamped = Math.Clamp(value, 0, 1);
        var encoded = clamped <= 0.0031308f ? clamped * 12.92f : 1.055f * MathF.Pow(clamped, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)MathF.Round(encoded * 255f), 0, 255);
    }

    static float HalfToFloat(ushort bits)
    {
        var sign = (bits & 0x8000) != 0 ? -1f : 1f;
        var exponent = (bits >> 10) & 0x1F;
        var mantissa = bits & 0x3FF;
        if (exponent == 0) return sign * mantissa / 16777216f;
        if (exponent == 31) return mantissa == 0 ? sign * float.PositiveInfinity : float.NaN;
        return sign * (1f + mantissa / 1024f) * MathF.Pow(2f, exponent - 15);
    }

    static ushort ReadUInt16(byte[] data, int offset) =>
        (ushort)(data[offset] | (data[offset + 1] << 8));
}
