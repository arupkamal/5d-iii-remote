using System.Buffers.Binary;

namespace FiveDIIIRemote.Core;

/// <summary>Finds the finished, full-size JPEG that the camera puts into every RAW file.</summary>
public static class Cr2
{
    /// <param name="orientation">The EXIF number: 1 upright, 3 upside down, 6 and 8 on its side.</param>
    public static ReadOnlyMemory<byte> Jpeg(ReadOnlyMemory<byte> file, out int orientation)
    {
        orientation = 1;
        try
        {
            var data = file.Span;
            if (data[..4] is not [(byte)'I', (byte)'I', 42, 0]) throw Unreadable();
            var table = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data[4..]));
            int offset = 0, length = 0;
            for (int i = 0, count = BinaryPrimitives.ReadUInt16LittleEndian(data[table..]); i < count; i++)
            {
                var entry = data.Slice(table + 2 + i * 12, 12);
                var value = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
                switch (BinaryPrimitives.ReadUInt16LittleEndian(entry))
                {
                    case 0x111: offset = checked((int)value); break;
                    case 0x117: length = checked((int)value); break;
                    case 0x112: orientation = (ushort)value; break;
                }
            }
            var jpeg = file.Slice(offset, length);
            return jpeg.Span is [0xFF, 0xD8, ..] ? jpeg : throw Unreadable();
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or OverflowException) { throw Unreadable(); }
    }

    static InvalidDataException Unreadable() => new("the RAW file has no readable picture in it");
}
