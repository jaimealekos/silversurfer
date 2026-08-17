using System;
using System.Collections.Generic;
using SilverSurfer.Core;

namespace SilverSurfer.Formats
{
    /// <summary>Un JPEG localizado dentro de un fichero, ya validado.</summary>
    internal sealed class PreviewLocation
    {
        public long Offset { get; set; }
        public int Length { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }

        public long Pixels => (long)Width * Height;
    }

    /// <summary>Resultado de extraer la vista previa de un negativo digital.</summary>
    internal sealed class RawPreviewResult
    {
        public byte[] Data { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int Orientation { get; set; } = 1;
    }

    /// <summary>
    /// Extrae la vista previa JPEG que la camara ya escribio dentro del RAW.
    ///
    /// Es la decision de diseno que hace que este programa vuele. Revelar un RAW
    /// (interpolar la matriz de Bayer, balance de blancos, curva) cuesta del orden
    /// de 800 ms por foto; extraer el JPEG que la camara genero al disparar cuesta
    /// unos 15 ms. Bridge, Lightroom y el propio Explorador de Windows hacen esto
    /// mismo para navegar, y por eso no hace falta LibRaw ni dcraw.
    ///
    /// Cuando hay varios candidatos se elige <b>el de mayor area</b>. No es un
    /// detalle: un NEF trae una miniatura de 160x120 en el IFD0 y la previa buena
    /// escondida en un SubIFD, asi que quedarse con la primera que aparece daria
    /// una rejilla borrosa.
    /// </summary>
    internal static class RawPreview
    {
        // --- Etiquetas TIFF que apuntan a datos JPEG ---------------------------
        private const ushort TagCompression = 0x0103;
        private const ushort TagStripOffsets = 0x0111;
        private const ushort TagStripByteCounts = 0x0117;
        private const ushort TagSubIfds = 0x014A;
        private const ushort TagJpegOffset = 0x0201;
        private const ushort TagJpegLength = 0x0202;
        private const ushort TagExifIfd = 0x8769;
        private const ushort TagPanasonicJpeg = 0x002E;   // JpgFromRaw, en RW2

        private const uint CompressionJpegOld = 6;
        private const uint CompressionJpeg = 7;
        private const uint CompressionJpegLossy = 34892;

        private const int MinimumPreviewBytes = 2048;
        private const int MaxSubIfds = 16;
        private const int MaxIfdDepth = 4;

        // --- Barrido de reserva -----------------------------------------------
        private const long MaxBruteForceBytes = 64L * 1024 * 1024;
        private const int MaxBruteForceCandidates = 16;
        private const int BruteForceChunk = 1024 * 1024;

        private static readonly HashSet<string> Cr3PreviewBoxes =
            new HashSet<string>(StringComparer.Ordinal) { "PRVW", "THMB", "stbl" };

        private static readonly HashSet<string> SampleTableBoxes =
            new HashSet<string>(StringComparer.Ordinal) { "stco", "co64", "stsz" };

        // ============================================================== API

        /// <summary>
        /// Devuelve el JPEG embebido de mayor resolucion junto con la orientacion
        /// que le corresponde, o null si el fichero no tiene ninguno utilizable.
        /// </summary>
        public static RawPreviewResult Extract(string path)
        {
            try
            {
                using (var source = new FileDataSource(path))
                {
                    PreviewLocation location = Find(source);
                    if (location == null) return null;

                    byte[] data = source.ReadExact(location.Offset, location.Length);
                    if (data == null) return null;

                    return new RawPreviewResult
                    {
                        Data = data,
                        Width = location.Width,
                        Height = location.Height,
                        // Una sola lectura del fichero para las dos cosas: el blob
                        // embebido casi nunca lleva EXIF propio, manda el contenedor.
                        Orientation = ExifParser.ReadOrientation(source)
                    };
                }
            }
            catch (Exception ex)
            {
                Log.Error("RawPreview.Extract", ex);
                return null;
            }
        }

        /// <summary>Localiza la mejor vista previa sin leer sus bytes.</summary>
        public static PreviewLocation Find(DataSource source)
        {
            if (source == null || source.Length < 64) return null;

            var candidates = new List<PreviewLocation>(8);

            if (Bmff.IsCanonCr3(source))
            {
                CollectFromCr3(source, candidates);
            }
            else if (IsFujifilmRaf(source))
            {
                CollectFromRaf(source, candidates);
            }
            else
            {
                TiffReader tiff = TiffReader.TryOpen(source, 0);
                if (tiff != null) CollectFromTiff(source, tiff, candidates);
            }

            PreviewLocation best = PickLargest(candidates);
            if (best != null) return best;

            // Red de seguridad: ningun contenedor conocido ha dado resultado.
            CollectByBruteForce(source, candidates);
            return PickLargest(candidates);
        }

        // ============================================================== TIFF

        private static void CollectFromTiff(DataSource source, TiffReader tiff, List<PreviewLocation> found)
        {
            var visited = new HashSet<long>();

            foreach (List<TiffEntry> entries in tiff.EnumerateIfds())
                ScanIfd(source, tiff, entries, found, visited, depth: 0);
        }

        private static void ScanIfd(DataSource source, TiffReader tiff, List<TiffEntry> entries,
                                    List<PreviewLocation> found, HashSet<long> visited, int depth)
        {
            if (entries == null || entries.Count == 0 || depth > MaxIfdDepth) return;

            // 1. JPEGInterchangeFormat: la via de Sony (ARW) y de las miniaturas EXIF.
            if (TiffReader.TryFind(entries, TagJpegOffset, out TiffEntry jpegOffset) &&
                TiffReader.TryFind(entries, TagJpegLength, out TiffEntry jpegLength))
            {
                AddCandidate(source, found,
                    tiff.BaseOffset + tiff.GetUInt(jpegOffset),
                    tiff.GetUInt(jpegLength));
            }

            // 2. Tira unica comprimida en JPEG: la via de Canon (CR2) y Nikon (NEF).
            if (TiffReader.TryFind(entries, TagStripOffsets, out TiffEntry stripOffsets) &&
                TiffReader.TryFind(entries, TagStripByteCounts, out TiffEntry stripCounts) &&
                TiffReader.TryFind(entries, TagCompression, out TiffEntry compression))
            {
                uint method = tiff.GetUInt(compression);
                if (method == CompressionJpegOld || method == CompressionJpeg || method == CompressionJpegLossy)
                {
                    uint[] offsets = tiff.GetUIntArray(stripOffsets, 1);
                    uint[] counts = tiff.GetUIntArray(stripCounts, 1);
                    if (offsets.Length == 1 && counts.Length == 1)
                        AddCandidate(source, found, tiff.BaseOffset + offsets[0], counts[0]);
                }
            }

            // 3. Panasonic guarda el JPEG completo en una etiqueta propia.
            if (TiffReader.TryFind(entries, TagPanasonicJpeg, out TiffEntry panasonic) &&
                panasonic.Count > MinimumPreviewBytes)
            {
                AddCandidate(source, found, tiff.ValueOffset(panasonic), panasonic.Count);
            }

            // 4. Descender: en NEF y DNG la previa buena vive en un SubIFD.
            if (TiffReader.TryFind(entries, TagSubIfds, out TiffEntry subIfds))
            {
                foreach (uint offset in tiff.GetUIntArray(subIfds, MaxSubIfds))
                {
                    if (offset == 0) continue;
                    long at = tiff.BaseOffset + offset;
                    if (!visited.Add(at)) continue;
                    ScanIfd(source, tiff, tiff.ReadIfd(at, out _), found, visited, depth + 1);
                }
            }

            if (TiffReader.TryFind(entries, TagExifIfd, out TiffEntry exifIfd))
            {
                long at = tiff.BaseOffset + tiff.GetUInt(exifIfd);
                if (at > 0 && visited.Add(at))
                    ScanIfd(source, tiff, tiff.ReadIfd(at, out _), found, visited, depth + 1);
            }
        }

        // ============================================================== CR3

        private static void CollectFromCr3(DataSource source, List<PreviewLocation> found)
        {
            foreach (Bmff.Box box in Bmff.Collect(source, Cr3PreviewBoxes))
            {
                if (box.Type == "stbl")
                {
                    // La pista de video numero uno de un CR3 es un JPEG a resolucion
                    // completa dentro del 'mdat'. Vale mucho mas que el PRVW de 1620 px.
                    CollectFromSampleTable(source, box, found);
                    continue;
                }

                // PRVW y THMB llevan una cabecera propia corta antes del JPEG; en vez
                // de fijar su tamano exacto por fabricante, se busca el SOI.
                long start = FindSoi(source, box.PayloadOffset, Math.Min(box.PayloadSize, 128));
                if (start >= 0)
                    AddCandidate(source, found, start, box.PayloadOffset + box.PayloadSize - start);
            }
        }

        private static void CollectFromSampleTable(DataSource source, Bmff.Box sampleTable, List<PreviewLocation> found)
        {
            long chunkOffset = -1;
            long sampleSize = -1;

            foreach (Bmff.Box box in Bmff.Collect(source, sampleTable.PayloadOffset, sampleTable.End,
                                                  SampleTableBoxes, maxDepth: 1))
            {
                switch (box.Type)
                {
                    case "stco":    // tabla de desplazamientos de 32 bits
                        if (source.ReadUInt32(box.PayloadOffset + 4, true) >= 1)
                            chunkOffset = source.ReadUInt32(box.PayloadOffset + 8, true);
                        break;

                    case "co64":    // tabla de desplazamientos de 64 bits
                        if (source.ReadUInt32(box.PayloadOffset + 4, true) >= 1 &&
                            source.TryReadUInt64(box.PayloadOffset + 8, true, out ulong large))
                            chunkOffset = unchecked((long)large);
                        break;

                    case "stsz":    // tamano uniforme, o tabla si es cero
                    {
                        uint uniform = source.ReadUInt32(box.PayloadOffset + 4, true);
                        sampleSize = uniform != 0
                            ? uniform
                            : source.ReadUInt32(box.PayloadOffset + 12, true);
                        break;
                    }
                }
            }

            if (chunkOffset > 0 && sampleSize > MinimumPreviewBytes)
                AddCandidate(source, found, chunkOffset, sampleSize);
        }

        // ============================================================== RAF

        private static bool IsFujifilmRaf(DataSource source) => source.MatchesAscii(0, "FUJIFILMCCD-RAW");

        private static void CollectFromRaf(DataSource source, List<PreviewLocation> found)
        {
            // La cabecera RAF es de tamano fijo y anuncia el JPEG en claro.
            long offset = source.ReadUInt32(84, bigEndian: true);
            long length = source.ReadUInt32(88, bigEndian: true);
            AddCandidate(source, found, offset, length);
        }

        // ============================================================== reserva

        /// <summary>
        /// Barrido en bruto buscando pares SOI/EOI. Solo se ejecuta cuando ningun
        /// contenedor conocido ha dado resultado, asi que su coste no esta en el
        /// camino habitual. Cubre formatos raros sin escribir codigo para ellos.
        /// </summary>
        private static void CollectByBruteForce(DataSource source, List<PreviewLocation> found)
        {
            long limit = Math.Min(source.Length, MaxBruteForceBytes);
            byte[] buffer = new byte[BruteForceChunk];
            long position = 0;

            while (position < limit && found.Count < MaxBruteForceCandidates)
            {
                int want = (int)Math.Min(BruteForceChunk, limit - position);
                int got = source.Read(position, buffer, 0, want);
                if (got < 3) break;

                for (int i = 0; i + 2 < got && found.Count < MaxBruteForceCandidates; i++)
                {
                    if (buffer[i] != 0xFF || buffer[i + 1] != 0xD8 || buffer[i + 2] != 0xFF) continue;

                    long start = position + i;
                    long end = Jpeg.FindEndOfImage(source, start + 2, source.Length);
                    if (end > start) AddCandidate(source, found, start, end - start);
                }

                // Dos bytes de solapamiento: la firma puede quedar partida.
                position += Math.Max(1, got - 2);
            }
        }

        private static long FindSoi(DataSource source, long start, long searchLength)
        {
            for (long at = start; at < start + searchLength; at++)
                if (Jpeg.HasSoi(source, at)) return at;
            return -1;
        }

        // ============================================================== seleccion

        /// <summary>
        /// Registra un candidato solo si es un JPEG real con dimensiones legibles.
        /// Validar aqui es lo que permite confiar despues en la comparacion por area.
        /// </summary>
        private static void AddCandidate(DataSource source, List<PreviewLocation> found, long offset, long length)
        {
            if (offset <= 0 || offset >= source.Length) return;

            if (length <= 0 || length > source.Length - offset)
                length = source.Length - offset;
            if (length < MinimumPreviewBytes) return;

            if (!Jpeg.HasSoi(source, offset)) return;
            if (!Jpeg.TryGetDimensions(source, offset, length, out int width, out int height)) return;

            found.Add(new PreviewLocation
            {
                Offset = offset,
                Length = (int)Math.Min(length, int.MaxValue),
                Width = width,
                Height = height
            });
        }

        private static PreviewLocation PickLargest(List<PreviewLocation> candidates)
        {
            PreviewLocation best = null;
            foreach (PreviewLocation candidate in candidates)
            {
                if (best == null ||
                    candidate.Pixels > best.Pixels ||
                    (candidate.Pixels == best.Pixels && candidate.Length > best.Length))
                    best = candidate;
            }
            return best;
        }
    }
}
