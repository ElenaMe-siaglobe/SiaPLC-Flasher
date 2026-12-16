/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Text;
using SiaFlasher.Models;

namespace SiaFlasher.Services;

/// <summary>
/// Генератор бинарного образа раздела NVS (ESP-IDF NVS v2, страница 4096 байт).
/// Формат повторяет штатный nvs_partition_gen: заголовок страницы с CRC, битовая карта
/// занятых записей, записи по 32 байта, namespace + строковые ключи ssid / pass / origin.
/// </summary>
public sealed class NvsImageBuilder : INvsImageBuilder
{
    private const int PageSize = 4096;
    private const int HeaderSize = 32;
    private const int BitmapOffset = 32;
    private const int BitmapSize = 32;
    private const int FirstEntryOffset = 64;
    private const int EntrySize = 32;
    private const int MaxEntries = 126;

    private const uint PageActive = 0xFFFFFFFE;
    private const uint PageFull = 0xFFFFFFFC;
    private const byte Version2 = 0xFE;
    private const byte TypeU8 = 0x01;
    private const byte TypeSz = 0x21;
    private const byte ChunkAny = 0xFF;

    private static readonly uint[] CrcTable = BuildCrcTable();

    public byte[] BuildWifiImage(int partitionSizeBytes, WifiNsSettings settings, string ssid, string password)
    {
        if (partitionSizeBytes <= 0 || partitionSizeBytes % PageSize != 0 || partitionSizeBytes < 0x3000)
        {
            throw new ArgumentException(Localization.T("nvs.invalid_size"), nameof(partitionSizeBytes));
        }

        var nsName = settings.Namespace;
        ValidateKey(nsName);
        ValidateKey(settings.SsidKey);
        ValidateKey(settings.PassKey);
        ValidateKey(settings.OriginKey);

        var writer = new Writer(partitionSizeBytes);
        writer.WriteNamespace(nsName);
        writer.WriteString(settings.SsidKey, ssid ?? "");
        writer.WriteString(settings.PassKey, password ?? "");
        writer.WriteString(settings.OriginKey, settings.OriginValue ?? "user");
        return writer.Finish();
    }

    private static void ValidateKey(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 15)
        {
            throw new ArgumentException(Localization.F("nvs.invalid_key_fmt", key));
        }
    }

    private sealed class Writer
    {
        private readonly List<byte[]> _pages = new();
        private readonly int _partitionSize;
        private int _remaining;
        private int _pageNum = -1;
        private int _entryNum;
        private byte[] _cur = Array.Empty<byte>();
        private byte[] _bitmap = new byte[BitmapSize];
        private int _namespaceIndex;

        public Writer(int partitionSize)
        {
            _partitionSize = partitionSize;
            // Как в nvs_partition_gen: последняя страница раздела — резервная (всегда пустая FF),
            // поэтому рабочих страниц на одну меньше; иначе NVS теряет записи при первой же записи платы.
            _remaining = partitionSize - PageSize;
            CreateNewPage();
        }

        private void CreateNewPage(bool reserved = false)
        {
            if (_cur.Length > 0 && ReadU32(_cur, 0) == PageActive)
            {
                WriteU32(_cur, 0, PageFull);
            }

            if (!reserved)
            {
                if (_remaining < PageSize)
                {
                    throw new InvalidOperationException(Localization.T("nvs.not_enough_space"));
                }

                _remaining -= PageSize;
            }

            _pageNum++;
            var page = new byte[PageSize];
            Array.Fill(page, (byte)0xFF);
            if (!reserved)
            {
                WriteU32(page, 0, PageActive);
                WriteU32(page, 4, (uint)_pageNum);
                page[8] = Version2;
                var crcData = new ReadOnlySpan<byte>(page, 4, 24);
                var crc = Crc32(crcData, 0xFFFFFFFF);
                WriteU32(page, 28, crc);
                Array.Fill(page, (byte)0xFF, BitmapOffset, BitmapSize);
            }

            _pages.Add(page);
            _cur = page;
            _entryNum = 0;
            _bitmap = new byte[BitmapSize];
            Array.Fill(_bitmap, (byte)0xFF);
        }

        public void WriteNamespace(string name)
        {
            var entry = NewEntry();
            _namespaceIndex++;
            entry[0] = 0;
            entry[1] = TypeU8;
            entry[2] = 1;
            entry[3] = ChunkAny;
            PutKey(entry, name);
            entry[24] = (byte)_namespaceIndex;
            SealHeaderCrc(entry);
            WriteHeaderAndData(entry, Array.Empty<byte>());
        }

        public void WriteString(string key, string value)
        {
            var text = Encoding.UTF8.GetBytes(value);
            var data = new byte[text.Length + 1];
            Array.Copy(text, data, text.Length);
            data[text.Length] = 0;

            var dataEntryCount = (data.Length + 31) & ~31;
            dataEntryCount /= 32;
            var total = dataEntryCount + 1;

            if (_entryNum >= MaxEntries || _entryNum + total >= MaxEntries)
            {
                CreateNewPage();
            }

            var entry = NewEntry();
            entry[0] = (byte)_namespaceIndex;
            entry[1] = TypeSz;
            entry[2] = (byte)total;
            entry[3] = ChunkAny;
            PutKey(entry, key);
            WriteU16(entry, 24, (ushort)data.Length);
            WriteU32(entry, 28, Crc32(data, 0xFFFFFFFF));
            SealHeaderCrc(entry);
            WriteHeaderAndData(entry, data);
        }

        private static byte[] NewEntry()
        {
            var entry = new byte[EntrySize];
            Array.Fill(entry, (byte)0xFF);
            return entry;
        }

        private static void PutKey(byte[] entry, string key)
        {
            for (var i = 8; i < 24; i++)
            {
                entry[i] = 0;
            }

            var bytes = Encoding.ASCII.GetBytes(key);
            Array.Copy(bytes, 0, entry, 8, Math.Min(bytes.Length, 15));
        }

        private static void SealHeaderCrc(byte[] entry)
        {
            var crcData = new byte[28];
            Array.Copy(entry, 0, crcData, 0, 4);
            Array.Copy(entry, 8, crcData, 4, 24);
            WriteU32(entry, 4, Crc32(crcData, 0xFFFFFFFF));
        }

        private void WriteHeaderAndData(byte[] header, byte[] data)
        {
            WriteRawEntry(header);
            if (data.Length == 0)
            {
                return;
            }

            var chunks = (data.Length + 31) / 32;
            for (var i = 0; i < chunks; i++)
            {
                var chunk = new byte[32];
                Array.Fill(chunk, (byte)0xFF);
                var offset = i * 32;
                var len = Math.Min(32, data.Length - offset);
                Array.Copy(data, offset, chunk, 0, len);
                WriteRawEntry(chunk);
            }
        }

        private void WriteRawEntry(byte[] entry)
        {
            if (_entryNum >= MaxEntries)
            {
                throw new InvalidOperationException(Localization.T("nvs.page_overflow"));
            }

            var offset = FirstEntryOffset + _entryNum * EntrySize;
            Array.Copy(entry, 0, _cur, offset, EntrySize);

            var bitNum = _entryNum * 2;
            var byteIndex = bitNum / 8;
            var bitOffset = bitNum & 7;
            _bitmap[byteIndex] &= (byte)~(1 << bitOffset);
            Array.Copy(_bitmap, 0, _cur, BitmapOffset, BitmapSize);
            _entryNum++;
        }

        public byte[] Finish()
        {
            while (true)
            {
                if (_remaining < PageSize)
                {
                    CreateNewPage(reserved: true);
                    break;
                }

                CreateNewPage();
            }

            var result = new byte[_partitionSize];
            var offset = 0;
            foreach (var page in _pages)
            {
                Array.Copy(page, 0, result, offset, Math.Min(page.Length, result.Length - offset));
                offset += page.Length;
            }

            return result;
        }

        private static uint ReadU32(byte[] buffer, int offset) =>
            BitConverter.ToUInt32(buffer, offset);

        private static void WriteU16(byte[] buffer, int offset, ushort value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
        }

        private static void WriteU32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
        }
    }

    /// <summary>CRC-32 IEEE, совместимый с zlib.crc32(data, 0xFFFFFFFF).</summary>
    public static uint Crc32(ReadOnlySpan<byte> data, uint initial)
    {
        var crc = initial ^ 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }
}
