using System;
using System.Collections.Generic;

namespace SilverSurfer.Formats
{
    /// <summary>
    /// Recorrido de marcadores JPEG. Lo justo para tres preguntas:
    /// si un bloque de bytes es realmente un JPEG, que tamano tiene, y donde
    /// empieza su bloque EXIF.
    ///
    /// No decodifica nada: de eso se encarga WIC. Esto solo mira la cabecera, que
    /// es lo que permite elegir <i>la mejor</i> vista previa de un RAW antes de
    /// pagar el coste de decodificar ninguna.
    /// </summary>
    internal static class Jpeg
    {
        /// <summary>Los marcadores de cabecera nunca estan a mas de esto del inicio.</summary>
        private const long HeaderSearchLimit = 1024 * 1024;

        private const byte MarkerPrefix = 0xFF;
        private const byte MarkerSoi = 0xD8;
        private const byte MarkerEoi = 0xD9;
        private const byte MarkerSos = 0xDA;
        private const byte MarkerApp1 = 0xE1;

        /// <summary>Firma de inicio de imagen: <c>FF D8 FF</c>.</summary>
        public static bool HasSoi(DataSource source, long offset)
            => source.ReadByte(offset) == MarkerPrefix
            && source.ReadByte(offset + 1) == MarkerSoi
            && source.ReadByte(offset + 2) == MarkerPrefix;

        /// <summary>
        /// Tamano en pixeles leido del marcador SOF. Devuelve false si el bloque no
        /// es un JPEG coherente, que es justo el filtro que necesitamos para
        /// descartar candidatos basura.
        /// </summary>
        public static bool TryGetDimensions(DataSource source, long start, long maxLength,
                                            out int width, out int height)
        {
            width = 0;
            height = 0;
            if (!HasSoi(source, start)) return false;

            long limit = start + Math.Min(maxLength, HeaderSearchLimit);

            foreach (Segment segment in Segments(source, start, limit))
            {
                if (!IsDecodableFrame(segment.Marker)) continue;
                if (segment.PayloadLength < 5) return false;

                height = source.ReadUInt16(segment.PayloadOffset + 1, bigEndian: true);
                width = source.ReadUInt16(segment.PayloadOffset + 3, bigEndian: true);
                return width > 0 && height > 0;
            }
            return false;
        }

        /// <summary>
        /// Posicion de la cabecera TIFF dentro del segmento APP1 "Exif", o -1.
        /// A partir de ahi, EXIF <i>es</i> un TIFF y lo lee el mismo parseador.
        /// </summary>
        public static long FindExifTiffHeader(DataSource source, long start, long maxLength)
        {
            if (!HasSoi(source, start)) return -1;
            long limit = start + Math.Min(maxLength, HeaderSearchLimit);

            foreach (Segment segment in Segments(source, start, limit))
            {
                if (segment.Marker != MarkerApp1) continue;
                if (segment.PayloadLength < 8) continue;
                if (!source.MatchesAscii(segment.PayloadOffset, "Exif")) continue;
                if (source.ReadByte(segment.PayloadOffset + 4) != 0) continue;

                return segment.PayloadOffset + 6;   // "Exif\0\0"
            }
            return -1;
        }

        /// <summary>
        /// Final de la imagen (posicion tras el marcador EOI), o -1.
        ///
        /// Se busca por bloques porque esto solo se usa en el barrido de reserva,
        /// sobre ficheros de decenas de megas. Los datos entropicos no contienen
        /// <c>FF D9</c>: el codificador rellena con <c>FF 00</c>.
        /// </summary>
        public static long FindEndOfImage(DataSource source, long start, long limit)
        {
            const int ChunkSize = 256 * 1024;

            if (limit > source.Length) limit = source.Length;
            byte[] buffer = new byte[ChunkSize];
            long position = start;
            byte carry = 0;
            bool hasCarry = false;

            while (position < limit)
            {
                int want = (int)Math.Min(ChunkSize, limit - position);
                int got = source.Read(position, buffer, 0, want);
                if (got <= 0) break;

                // El par FF D9 puede quedar partido entre dos bloques.
                if (hasCarry && carry == MarkerPrefix && buffer[0] == MarkerEoi)
                    return position + 1;

                for (int i = 0; i + 1 < got; i++)
                    if (buffer[i] == MarkerPrefix && buffer[i + 1] == MarkerEoi)
                        return position + i + 2;

                carry = buffer[got - 1];
                hasCarry = true;
                position += got;
            }
            return -1;
        }

        // ------------------------------------------------------------- interno

        private readonly struct Segment
        {
            public readonly byte Marker;
            public readonly long PayloadOffset;
            public readonly int PayloadLength;

            public Segment(byte marker, long payloadOffset, int payloadLength)
            {
                Marker = marker;
                PayloadOffset = payloadOffset;
                PayloadLength = payloadLength;
            }
        }

        /// <summary>
        /// Recorre los segmentos con cabecera. Se detiene en SOS o EOI: a partir de
        /// SOS vienen datos entropicos, y todo lo que nos interesa esta antes.
        /// </summary>
        private static IEnumerable<Segment> Segments(DataSource source, long start, long limit)
        {
            long position = start + 2;      // tras el SOI
            int guard = 0;

            while (position + 4 <= limit && guard++ < 4096)
            {
                if (source.ReadByte(position) != MarkerPrefix) yield break;

                byte marker = source.ReadByte(position + 1);

                if (marker == MarkerPrefix) { position++; continue; }             // relleno
                if (marker == MarkerSoi || marker == 0x01 ||
                    (marker >= 0xD0 && marker <= 0xD7)) { position += 2; continue; }  // sin carga util
                if (marker == MarkerEoi || marker == MarkerSos) yield break;

                int length = source.ReadUInt16(position + 2, bigEndian: true);
                if (length < 2) yield break;

                yield return new Segment(marker, position + 4, length - 2);
                position += 2 + length;
            }
        }

        /// <summary>
        /// Sólo los marcos que un descodificador corriente sabe pintar: SOF0 (línea
        /// base), SOF1 (secuencial extendido) y SOF2 (progresivo).
        ///
        /// El resto de la familia SOF existe, pero uno en particular hace daño. Los
        /// CR2 de Canon guardan <b>el propio negativo como JPEG sin pérdida</b>
        /// (SOF3): tiene su SOI, su SOF y sus dimensiones, así que pasa por JPEG
        /// válido en cualquier comprobación superficial. Y como suele ser el bloque
        /// más grande del fichero, un buscador de «la imagen más grande» se queda con
        /// él y le entrega al descodificador algo que no puede pintar.
        ///
        /// Medido sobre un Canon 350D: la previa buena son 1536×1024, el negativo en
        /// SOF3 declara 1758×2328, y ganaba el negativo. WIC contestaba «Unsupported
        /// color conversion request» y la celda se quedaba en blanco. Con un 5D
        /// Mark II no se notaba, porque ahí la previa incrustada tiene 21 MP y gana
        /// ella — de ahí que el fallo sobreviviera a las pruebas contra ficheros
        /// reales de una sola cámara.
        /// </summary>
        private static bool IsDecodableFrame(byte marker)
            => marker == 0xC0 || marker == 0xC1 || marker == 0xC2;
    }
}
