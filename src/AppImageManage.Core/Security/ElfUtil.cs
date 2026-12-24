using System.Buffers.Binary;
using System.Text;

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

    private static ulong ReadUInt(ReadOnlySpan<byte> data, int offset, int size, bool little)
    {
        ulong value = 0;
        if (little)
        {
            for (var i = size - 1; i >= 0; i--)
                value = (value << 8) | data[offset + i];
        }
        else
        {
            for (var i = 0; i < size; i++)
                value = (value << 8) | data[offset + i];
        }
        return value;
    }

    /// <summary>
    /// Reads printable strings from an ELF section without invoking readelf(1).
    /// Returns an empty list if the file is not a valid ELF or the section does not exist.
    /// </summary>
    public static List<string> ReadSectionStrings(string path, string sectionName)
    {
        var result = new List<string>();
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> header = stackalloc byte[64];
            if (fs.Read(header) < 52) return result;
            if (header[0] != 0x7f || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F')
                return result;

            var is64 = header[4] == 2;
            var little = header[5] == 1;
            ulong shoff, shentsize, shnum, shstrndx;
            if (is64)
            {
                shoff = ReadUInt(header, 0x28, 8, little);
                shentsize = ReadUInt(header, 0x3A, 2, little);
                shnum = ReadUInt(header, 0x3C, 2, little);
                shstrndx = ReadUInt(header, 0x3E, 2, little);
            }
            else
            {
                shoff = ReadUInt(header, 0x20, 4, little);
                shentsize = ReadUInt(header, 0x2E, 2, little);
                shnum = ReadUInt(header, 0x30, 2, little);
                shstrndx = ReadUInt(header, 0x32, 2, little);
            }

            if (shentsize < (ulong)(is64 ? 64 : 40) || shnum == 0 || shnum > 65535) return result;

            ulong shTableSize = shentsize * shnum;
            if (shTableSize > 64UL * 1024 * 1024 || shoff + shTableSize > (ulong)fs.Length) return result;
            var shTable = new byte[shTableSize];
            fs.Position = (long)shoff;
            if (fs.Read(shTable, 0, shTable.Length) < shTable.Length) return result;

            ulong SectionOffset(int index)
            {
                var off = (int)((ulong)index * shentsize);
                return is64 ? ReadUInt(shTable, off + 0x18, 8, little) : ReadUInt(shTable, off + 0x10, 4, little);
            }
            ulong SectionSize(int index)
            {
                var off = (int)((ulong)index * shentsize);
                return is64 ? ReadUInt(shTable, off + 0x20, 8, little) : ReadUInt(shTable, off + 0x14, 4, little);
            }
            uint SectionNameOffset(int index)
            {
                var off = (int)((ulong)index * shentsize);
                return (uint)ReadUInt(shTable, off, 4, little);
            }

            var strIndex = (int)shstrndx;
            if (strIndex < 0 || strIndex >= (int)shnum) return result;
            var strOff = SectionOffset(strIndex);
            var strSize = SectionSize(strIndex);
            if (strSize == 0 || strSize > 16UL * 1024 * 1024 || strOff + strSize > (ulong)fs.Length) return result;
            var strTab = new byte[strSize];
            fs.Position = (long)strOff;
            if (fs.Read(strTab, 0, strTab.Length) < strTab.Length) return result;

            string? ReadName(uint nameOff)
            {
                if (nameOff >= strTab.Length) return null;
                var end = (int)nameOff;
                while (end < strTab.Length && strTab[end] != 0) end++;
                return Encoding.UTF8.GetString(strTab, (int)nameOff, end - (int)nameOff);
            }

            for (var i = 0; i < (int)shnum; i++)
            {
                if (ReadName(SectionNameOffset(i)) != sectionName) continue;
                var secOff = SectionOffset(i);
                var secSize = SectionSize(i);
                if (secSize == 0 || secSize > 1024 * 1024 || secOff + secSize > (ulong)fs.Length) return result;
                var data = new byte[secSize];
                fs.Position = (long)secOff;
                if (fs.Read(data, 0, data.Length) < data.Length) return result;

                var sb = new StringBuilder();
                foreach (var b in data)
                {
                    if (b >= 0x20 && b < 0x7f)
                    {
                        sb.Append((char)b);
                    }
                    else
                    {
                        if (sb.Length >= 4) result.Add(sb.ToString());
                        sb.Clear();
                    }
                }
                if (sb.Length >= 4) result.Add(sb.ToString());
                break;
            }
        }
        catch
        {
            // fall back to empty; callers may use readelf as a secondary path
        }
        return result;
    }

}
