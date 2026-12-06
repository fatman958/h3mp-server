using System;

namespace H3MP.LaserSync
{
    internal static class LaserState
    {
        internal const int Offset = 17;
        internal const int Size = 16;

        internal static bool Write(byte[] data, int setting, int color, int zero)
        {
            if (data == null || data.Length < Offset + Size)
                throw new ArgumentException("Laser state buffer is too short.", "data");

            bool changed = false;
            changed |= WriteByte(data, Offset, (byte)'H');
            changed |= WriteByte(data, Offset + 1, (byte)'L');
            changed |= WriteByte(data, Offset + 2, (byte)'S');
            changed |= WriteByte(data, Offset + 3, 1);
            changed |= WriteInt(data, Offset + 4, setting);
            changed |= WriteInt(data, Offset + 8, color);
            changed |= WriteInt(data, Offset + 12, zero);
            return changed;
        }

        internal static bool TryRead(byte[] data, out int setting, out int color, out int zero)
        {
            setting = color = zero = 0;
            if (data == null || data.Length < Offset + Size ||
                data[Offset] != 'H' || data[Offset + 1] != 'L' ||
                data[Offset + 2] != 'S' || data[Offset + 3] != 1)
                return false;
            setting = ReadInt(data, Offset + 4);
            color = ReadInt(data, Offset + 8);
            zero = ReadInt(data, Offset + 12);
            return true;
        }

        internal static bool ValidIndex(int index, int count)
        {
            return index >= 0 && (count == 0 ? index == 0 : index < count);
        }

        private static bool WriteByte(byte[] data, int offset, byte value)
        {
            if (data[offset] == value) return false;
            data[offset] = value;
            return true;
        }

        private static bool WriteInt(byte[] data, int offset, int value)
        {
            unchecked
            {
                bool changed = WriteByte(data, offset, (byte)value);
                changed |= WriteByte(data, offset + 1, (byte)(value >> 8));
                changed |= WriteByte(data, offset + 2, (byte)(value >> 16));
                changed |= WriteByte(data, offset + 3, (byte)(value >> 24));
                return changed;
            }
        }

        private static int ReadInt(byte[] data, int offset)
        {
            return data[offset] | (data[offset + 1] << 8) |
                   (data[offset + 2] << 16) | (data[offset + 3] << 24);
        }
    }
}
