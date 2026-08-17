using System;
using System.Collections.Generic;

namespace SilverSurfer.Formats
{
    /// <summary>Una entrada de IFD, sin resolver: doce bytes localizados en el origen.</summary>
    internal readonly struct TiffEntry
    {
        public readonly ushort Tag;
        public readonly ushort Type;
        public readonly uint Count;
        /// <summary>Posicion absoluta de los doce bytes de la entrada.</summary>
        public readonly long EntryOffset;

        public TiffEntry(ushort tag, ushort type, uint count, long entryOffset)
        {
            Tag = tag;
            Type = type;
            Count = count;
            EntryOffset = entryOffset;
        }

        public bool IsEmpty => Count == 0 && Type == 0;
    }

    /// <summary>
    /// Recorrido de directorios TIFF (IFD).
    ///
    /// Esta clase es la palanca de todo el proyecto: TIFF, EXIF y los RAW de Sony,
    /// Canon (CR2), Nikon, Adobe y compania son <b>el mismo formato</b>. Un unico
    /// parseador de 200 lineas sirve para leer los metadatos y para localizar la
    /// vista previa embebida de todos ellos.
    ///
    /// Todo acceso valida rango: los ficheros truncados devuelven ceros, no
    /// excepciones. Los recorridos estan acotados (<see cref="MaxEntriesPerIfd"/>,
    /// <see cref="MaxIfdChain"/>) porque un fichero corrupto puede describir una
    /// cadena de IFDs circular, y colgarse leyendo una foto no es aceptable.
    /// </summary>
    internal sealed class TiffReader
    {
        private const int MaxEntriesPerIfd = 2048;
        public const int MaxIfdChain = 32;

        private static readonly int[] ComponentSizes =
        {
            0, // 0  (no valido)
            1, // 1  BYTE
            1, // 2  ASCII
            2, // 3  SHORT
            4, // 4  LONG
            8, // 5  RATIONAL
            1, // 6  SBYTE
            1, // 7  UNDEFINED
            2, // 8  SSHORT
            4, // 9  SLONG
            8, // 10 SRATIONAL
            4, // 11 FLOAT
            8, // 12 DOUBLE
            4, // 13 IFD
        };

        private readonly DataSource _source;

        private TiffReader(DataSource source, long baseOffset, bool bigEndian, long firstIfdOffset)
        {
            _source = source;
            BaseOffset = baseOffset;
            BigEndian = bigEndian;
            FirstIfdOffset = firstIfdOffset;
        }

        /// <summary>Origen de coordenadas: los desplazamientos del TIFF son relativos a el.</summary>
        public long BaseOffset { get; }
        public bool BigEndian { get; }
        /// <summary>Posicion absoluta del primer IFD.</summary>
        public long FirstIfdOffset { get; }

        // ------------------------------------------------------------- apertura

        /// <summary>Valida la cabecera TIFF y devuelve un lector, o null.</summary>
        public static TiffReader TryOpen(DataSource source, long baseOffset)
        {
            if (source == null || baseOffset < 0 || baseOffset + 8 > source.Length) return null;

            ushort byteOrder = source.ReadUInt16(baseOffset, bigEndian: false);
            bool bigEndian;
            if (byteOrder == 0x4949) bigEndian = false;         // "II"
            else if (byteOrder == 0x4D4D) bigEndian = true;     // "MM"
            else return null;

            ushort magic = source.ReadUInt16(baseOffset + 2, bigEndian);
            if (!IsKnownMagic(magic)) return null;

            uint firstIfd = source.ReadUInt32(baseOffset + 4, bigEndian);
            if (firstIfd < 8 || baseOffset + firstIfd + 2 > source.Length) return null;

            return new TiffReader(source, baseOffset, bigEndian, baseOffset + firstIfd);
        }

        /// <summary>
        /// Lector sobre un IFD sin cabecera TIFF delante. Lo necesitan las cajas
        /// <c>CMT</c> de los CR3 cuando vienen sin preambulo.
        /// </summary>
        public static TiffReader OpenBare(DataSource source, long baseOffset, bool bigEndian, long ifdOffset)
            => new TiffReader(source, baseOffset, bigEndian, ifdOffset);

        /// <summary>42 es el TIFF canonico; el resto son variantes de fabricante.</summary>
        private static bool IsKnownMagic(ushort magic)
            => magic == 42        // TIFF
            || magic == 0x55      // Panasonic RW2
            || magic == 0x4F52    // Olympus ORF
            || magic == 0x5352;   // Olympus ORF (variante)

        // ------------------------------------------------------------- recorrido

        /// <summary>Lee un IFD completo y deja en <paramref name="nextIfdOffset"/> el siguiente (0 = fin).</summary>
        public List<TiffEntry> ReadIfd(long ifdOffset, out long nextIfdOffset)
        {
            nextIfdOffset = 0;
            var entries = new List<TiffEntry>();

            if (ifdOffset < 0 || ifdOffset + 2 > _source.Length) return entries;

            int count = _source.ReadUInt16(ifdOffset, BigEndian);
            if (count <= 0) return entries;
            if (count > MaxEntriesPerIfd) count = MaxEntriesPerIfd;

            long entriesStart = ifdOffset + 2;
            long available = _source.Length - entriesStart;
            if (available < 12) return entries;

            int fits = (int)Math.Min(count, available / 12);
            entries.Capacity = fits;

            for (int i = 0; i < fits; i++)
            {
                long at = entriesStart + i * 12L;
                entries.Add(new TiffEntry(
                    _source.ReadUInt16(at, BigEndian),
                    _source.ReadUInt16(at + 2, BigEndian),
                    _source.ReadUInt32(at + 4, BigEndian),
                    at));
            }

            long nextField = entriesStart + fits * 12L;
            if (nextField + 4 <= _source.Length)
            {
                uint next = _source.ReadUInt32(nextField, BigEndian);
                if (next != 0) nextIfdOffset = BaseOffset + next;
            }
            return entries;
        }

        /// <summary>Cadena completa de IFDs de primer nivel, acotada.</summary>
        public IEnumerable<List<TiffEntry>> EnumerateIfds()
        {
            long offset = FirstIfdOffset;
            var visited = new HashSet<long>();

            for (int i = 0; i < MaxIfdChain && offset > 0; i++)
            {
                if (!visited.Add(offset)) yield break;    // cadena circular

                List<TiffEntry> entries = ReadIfd(offset, out long next);
                if (entries.Count == 0) yield break;

                yield return entries;
                offset = next;
            }
        }

        public static bool TryFind(List<TiffEntry> entries, ushort tag, out TiffEntry entry)
        {
            if (entries != null)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].Tag != tag) continue;
                    entry = entries[i];
                    return true;
                }
            }
            entry = default;
            return false;
        }

        // ------------------------------------------------------------- valores

        public static int ComponentSize(ushort type)
            => type < ComponentSizes.Length ? ComponentSizes[type] : 0;

        /// <summary>
        /// Posicion absoluta del valor. Si cabe en cuatro bytes va incrustado en la
        /// propia entrada; si no, los cuatro bytes son un desplazamiento.
        /// </summary>
        public long ValueOffset(TiffEntry entry)
        {
            long size = (long)entry.Count * ComponentSize(entry.Type);
            if (size <= 4) return entry.EntryOffset + 8;
            return BaseOffset + _source.ReadUInt32(entry.EntryOffset + 8, BigEndian);
        }

        public bool TryGetUInt(TiffEntry entry, int index, out uint value)
        {
            value = 0;
            if (index < 0 || index >= entry.Count) return false;

            int size = ComponentSize(entry.Type);
            if (size == 0) return false;
            long at = ValueOffset(entry) + (long)index * size;

            switch (entry.Type)
            {
                case 1: case 6: case 7:
                    value = _source.ReadByte(at);
                    return true;
                case 3: case 8:
                    value = _source.ReadUInt16(at, BigEndian);
                    return true;
                case 4: case 9: case 13:
                    value = _source.ReadUInt32(at, BigEndian);
                    return true;
                default:
                    return false;
            }
        }

        public uint GetUInt(TiffEntry entry, uint fallback = 0)
            => TryGetUInt(entry, 0, out uint value) ? value : fallback;

        /// <summary>Valor numerico con signo y racionales resueltos.</summary>
        public bool TryGetDouble(TiffEntry entry, int index, out double value)
        {
            value = 0;
            if (index < 0 || index >= entry.Count) return false;

            int size = ComponentSize(entry.Type);
            if (size == 0) return false;
            long at = ValueOffset(entry) + (long)index * size;

            switch (entry.Type)
            {
                case 5:     // RATIONAL
                {
                    uint numerator = _source.ReadUInt32(at, BigEndian);
                    uint denominator = _source.ReadUInt32(at + 4, BigEndian);
                    if (denominator == 0) return false;
                    value = (double)numerator / denominator;
                    return true;
                }
                case 10:    // SRATIONAL
                {
                    int numerator = unchecked((int)_source.ReadUInt32(at, BigEndian));
                    int denominator = unchecked((int)_source.ReadUInt32(at + 4, BigEndian));
                    if (denominator == 0) return false;
                    value = (double)numerator / denominator;
                    return true;
                }
                case 8:     // SSHORT
                    value = unchecked((short)_source.ReadUInt16(at, BigEndian));
                    return true;
                case 9:     // SLONG
                    value = unchecked((int)_source.ReadUInt32(at, BigEndian));
                    return true;
                case 11:    // FLOAT
                    value = BitConverter.ToSingle(BitConverter.GetBytes(_source.ReadUInt32(at, BigEndian)), 0);
                    return true;
                case 12:    // DOUBLE
                    if (!_source.TryReadUInt64(at, BigEndian, out ulong bits)) return false;
                    value = BitConverter.Int64BitsToDouble(unchecked((long)bits));
                    return true;
                default:
                    if (!TryGetUInt(entry, index, out uint raw)) return false;
                    value = raw;
                    return true;
            }
        }

        public bool TryGetDouble(TiffEntry entry, out double value) => TryGetDouble(entry, 0, out value);

        public string GetAscii(TiffEntry entry)
        {
            if (entry.Type != 2 && entry.Type != 1 && entry.Type != 7) return string.Empty;
            int length = (int)Math.Min(entry.Count, 1024);
            if (length <= 0) return string.Empty;
            return _source.ReadAscii(ValueOffset(entry), length);
        }

        /// <summary>Lee un vector de enteros (desplazamientos de tira, sub-IFDs...).</summary>
        public uint[] GetUIntArray(TiffEntry entry, int maxCount)
        {
            int count = (int)Math.Min(entry.Count, (uint)Math.Max(0, maxCount));
            if (count <= 0) return Array.Empty<uint>();

            var values = new uint[count];
            for (int i = 0; i < count; i++)
                values[i] = TryGetUInt(entry, i, out uint v) ? v : 0;
            return values;
        }
    }
}
