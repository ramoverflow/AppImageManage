using System.Buffers.Binary;

namespace AppImageManage.Core.Security;

/// <summary>
/// Pure managed ELF helpers so metadata extraction does not depend on external file/od/awk tools.
/// </summary>
public static class ElfUtil
{
    public static bool HasAppImageMagic(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> header = stackalloc byte[11];
            if (fs.Read(header) < 11) return false;
            if (header[0] != 0x7f || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F')
                return false;
            return header[8] == 0x41 && header[9] == 0x49 && (header[10] == 0x01 || header[10] == 0x02);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Returns null when the file is not a valid ELF binary.</summary>
    public static ushort? ReadMachine(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> header = stackalloc byte[20];
            if (fs.Read(header) < 20) return null;
            if (header[0] != 0x7f || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F')
                return null;
            var little = header[5] == 1;
            return little
                ? BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(18, 2))
                : BinaryPrimitives.ReadUInt16BigEndian(header.Slice(18, 2));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Equivalent of build-aux/get_appimage_offset.sh: ELF section header table offset +
    /// e_shentsize * e_shnum. That is the byte offset where the SquashFS payload starts.
    /// </summary>
    public static ulong ComputeAppImageOffset(string path)
    {
        using var fs = File.OpenRead(path);
        Span<byte> header = stackalloc byte[64];
        var read = fs.Read(header);
        if (read < 52) throw new InvalidDataException("File is too small to be an ELF image");
        if (header[0] != 0x7f || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F')
            throw new InvalidDataException("Not an ELF file");

        var is64 = header[4] == 2;
        var little = header[5] == 1;

        ulong shoff, shentsize, shnum;
        if (is64)
        {
            shoff = ReadInt(header, 0x28, 8, little);
            shentsize = ReadInt(header, 0x3A, 2, little);
            shnum = ReadInt(header, 0x3C, 2, little);
        }
        else
        {
            shoff = ReadInt(header, 0x20, 4, little);
            shentsize = ReadInt(header, 0x2E, 2, little);
            shnum = ReadInt(header, 0x30, 2, little);
        }

        var offset = shoff + shentsize * shnum;
        if (offset >= (ulong)fs.Length)
            throw new InvalidDataException("Invalid ELF section header table");
        return offset;
    }

    private static ulong ReadInt(ReadOnlySpan<byte> header, int offset, int size, bool little)
    {
        ulong value = 0;
        if (little)
        {
            for (var i = size - 1; i >= 0; i--)
                value = (value << 8) | header[offset + i];
        }
        else
        {
            for (var i = 0; i < size; i++)
                value = (value << 8) | header[offset + i];
        }
        return value;
    }

    public static string AppImageType(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> header = stackalloc byte[11];
            if (fs.Read(header) < 11) return "0";
            if (header[8] == 0x41 && header[9] == 0x49)
            {
                if (header[10] == 0x01) return "1";
                if (header[10] == 0x02) return "2";
            }
            return "0";
        }
        catch
        {
            return "0";
        }
    }
}
