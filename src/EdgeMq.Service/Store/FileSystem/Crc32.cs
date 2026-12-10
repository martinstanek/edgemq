using System;

namespace EdgeMq.Service.Store.FileSystem;

public static class Crc32
{
    private const uint Polynomial = 0xEDB88320;

    private static readonly uint[] Table = CreateTable();

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;

        foreach (var b in data)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] CreateTable()
    {
        var table = new uint[256];

        for (uint i = 0; i < table.Length; i++)
        {
            var entry = i;

            for (var bit = 0; bit < 8; bit++)
            {
                entry = (entry & 1) != 0
                    ? Polynomial ^ (entry >> 1)
                    : entry >> 1;
            }

            table[i] = entry;
        }

        return table;
    }
}
