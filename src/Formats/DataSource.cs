using System;
using System.IO;
using System.Text;

namespace SilverSurfer.Formats
{
    /// <summary>
    /// Acceso aleatorio de solo lectura a un origen de bytes, con lecturas
    /// escalares en el orden de bytes que se pida.
    ///
    /// Existe porque un RAW pesa entre 30 y 120 MB y leerlo entero en memoria para
    /// mirarle cuatro etiquetas seria absurdo. La implementacion sobre fichero usa
    /// una ventana deslizante, de modo que localizar la vista previa de un ARW
    /// cuesta tres o cuatro lecturas de disco reales.
    ///
    /// Todos los accesores validan rango y devuelven <c>false</c> o cero en vez de
    /// lanzar: los ficheros truncados o corruptos son parte del trabajo, no una
    /// excepcion al mismo.
    /// </summary>
    internal abstract class DataSource : IDisposable
    {
        public abstract long Length { get; }

        /// <summary>Lee hasta <paramref name="count"/> bytes; devuelve cuantos ha podido leer.</summary>
        public abstract int Read(long offset, byte[] buffer, int index, int count);

        public abstract void Dispose();

        // ------------------------------------------------------------- escalares

        private readonly byte[] _scratch = new byte[8];

        public bool TryReadByte(long offset, out byte value)
        {
            value = 0;
            if (Read(offset, _scratch, 0, 1) != 1) return false;
            value = _scratch[0];
            return true;
        }

        public byte ReadByte(long offset) => TryReadByte(offset, out byte v) ? v : (byte)0;

        public bool TryReadUInt16(long offset, bool bigEndian, out ushort value)
        {
            value = 0;
            if (Read(offset, _scratch, 0, 2) != 2) return false;
            value = bigEndian
                ? (ushort)((_scratch[0] << 8) | _scratch[1])
                : (ushort)((_scratch[1] << 8) | _scratch[0]);
            return true;
        }

        public ushort ReadUInt16(long offset, bool bigEndian)
            => TryReadUInt16(offset, bigEndian, out ushort v) ? v : (ushort)0;

        public bool TryReadUInt32(long offset, bool bigEndian, out uint value)
        {
            value = 0;
            if (Read(offset, _scratch, 0, 4) != 4) return false;
            value = bigEndian
                ? ((uint)_scratch[0] << 24) | ((uint)_scratch[1] << 16) | ((uint)_scratch[2] << 8) | _scratch[3]
                : ((uint)_scratch[3] << 24) | ((uint)_scratch[2] << 16) | ((uint)_scratch[1] << 8) | _scratch[0];
            return true;
        }

        public uint ReadUInt32(long offset, bool bigEndian)
            => TryReadUInt32(offset, bigEndian, out uint v) ? v : 0u;

        public bool TryReadUInt64(long offset, bool bigEndian, out ulong value)
        {
            value = 0;
            if (Read(offset, _scratch, 0, 8) != 8) return false;
            ulong acc = 0;
            if (bigEndian) for (int i = 0; i < 8; i++) acc = (acc << 8) | _scratch[i];
            else for (int i = 7; i >= 0; i--) acc = (acc << 8) | _scratch[i];
            value = acc;
            return true;
        }

        // ------------------------------------------------------------- bloques

        /// <summary>Devuelve exactamente <paramref name="count"/> bytes, o null si no los hay.</summary>
        public byte[] ReadExact(long offset, int count)
        {
            if (count <= 0 || offset < 0 || offset > Length - count) return null;
            byte[] buffer = new byte[count];
            return Read(offset, buffer, 0, count) == count ? buffer : null;
        }

        /// <summary>Compara una firma literal en una posicion.</summary>
        public bool Matches(long offset, params byte[] signature)
        {
            if (signature == null || signature.Length == 0) return false;
            byte[] actual = ReadExact(offset, signature.Length);
            if (actual == null) return false;
            for (int i = 0; i < signature.Length; i++)
                if (actual[i] != signature[i]) return false;
            return true;
        }

        public bool MatchesAscii(long offset, string signature)
        {
            byte[] bytes = new byte[signature.Length];
            for (int i = 0; i < signature.Length; i++) bytes[i] = (byte)signature[i];
            return Matches(offset, bytes);
        }

        /// <summary>Lee una etiqueta de cuatro caracteres (tipo de caja ISO-BMFF).</summary>
        public string ReadFourCc(long offset)
        {
            byte[] b = ReadExact(offset, 4);
            if (b == null) return null;
            var sb = new StringBuilder(4);
            for (int i = 0; i < 4; i++)
                sb.Append(b[i] >= 32 && b[i] < 127 ? (char)b[i] : '?');
            return sb.ToString();
        }

        /// <summary>Lee una cadena ASCII terminada en cero, recortada y limpia.</summary>
        public string ReadAscii(long offset, int maxBytes)
        {
            if (maxBytes <= 0) return string.Empty;
            if (maxBytes > 4096) maxBytes = 4096;

            byte[] raw = new byte[maxBytes];
            int got = Read(offset, raw, 0, maxBytes);
            if (got <= 0) return string.Empty;

            int end = 0;
            while (end < got && raw[end] != 0) end++;

            var sb = new StringBuilder(end);
            for (int i = 0; i < end; i++)
                if (raw[i] >= 32 || raw[i] == '\t') sb.Append((char)raw[i]);

            return sb.ToString().Trim();
        }
    }

    /// <summary>
    /// Origen respaldado por fichero, con ventana deslizante de 64 KB. Las lecturas
    /// pequenas (etiquetas, cabeceras de caja) salen de la ventana sin tocar disco;
    /// las grandes (el blob JPEG) van directas y no ensucian la ventana.
    /// </summary>
    internal sealed class FileDataSource : DataSource
    {
        private const int WindowSize = 64 * 1024;

        private readonly FileStream _stream;
        private readonly byte[] _window = new byte[WindowSize];
        private readonly long _length;

        private long _windowStart = -1;
        private int _windowLength;

        public FileDataSource(string path)
        {
            _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                                     bufferSize: 1, useAsync: false);
            _length = _stream.Length;
        }

        public override long Length => _length;

        public override int Read(long offset, byte[] buffer, int index, int count)
        {
            if (buffer == null || offset < 0 || count <= 0 || offset >= _length) return 0;
            if (count > _length - offset) count = (int)(_length - offset);

            // Lo que no cabe en la ventana no merece pasar por ella.
            if (count >= WindowSize) return ReadDirect(offset, buffer, index, count);

            if (!EnsureWindow(offset)) return 0;

            long availableLong = _windowStart + _windowLength - offset;
            int available = (int)Math.Min(count, Math.Max(0, availableLong));
            if (available <= 0) return 0;

            Buffer.BlockCopy(_window, (int)(offset - _windowStart), buffer, index, available);
            return available;
        }

        /// <summary>Recoloca la ventana si la posicion pedida cae fuera de ella.</summary>
        private bool EnsureWindow(long offset)
        {
            if (_windowStart >= 0 && offset >= _windowStart && offset < _windowStart + _windowLength)
                return true;

            int wanted = (int)Math.Min(WindowSize, _length - offset);
            if (wanted <= 0) return false;

            _windowLength = ReadDirect(offset, _window, 0, wanted);
            _windowStart = _windowLength > 0 ? offset : -1;
            return _windowLength > 0;
        }

        private int ReadDirect(long offset, byte[] buffer, int index, int count)
        {
            try
            {
                _stream.Seek(offset, SeekOrigin.Begin);
                int total = 0;
                while (total < count)
                {
                    int n = _stream.Read(buffer, index + total, count - total);
                    if (n <= 0) break;
                    total += n;
                }
                return total;
            }
            catch (IOException)
            {
                return 0;
            }
        }

        public override void Dispose() => _stream.Dispose();
    }

    /// <summary>Origen sobre un array ya en memoria. Para blobs pequenos ya extraidos.</summary>
    internal sealed class MemoryDataSource : DataSource
    {
        private readonly byte[] _data;
        private readonly int _origin;
        private readonly int _length;

        public MemoryDataSource(byte[] data) : this(data, 0, data?.Length ?? 0) { }

        public MemoryDataSource(byte[] data, int origin, int length)
        {
            _data = data ?? Array.Empty<byte>();
            _origin = Math.Max(0, origin);
            _length = Math.Max(0, Math.Min(length, _data.Length - _origin));
        }

        public override long Length => _length;

        public override int Read(long offset, byte[] buffer, int index, int count)
        {
            if (buffer == null || offset < 0 || count <= 0 || offset >= _length) return 0;
            if (count > _length - offset) count = (int)(_length - offset);
            Buffer.BlockCopy(_data, _origin + (int)offset, buffer, index, count);
            return count;
        }

        public override void Dispose() { }
    }
}
