using System;
using System.Collections.Generic;

namespace SilverSurfer.Formats
{
    /// <summary>
    /// Recorrido de cajas ISO base media file format (el contenedor de MP4, HEIF y,
    /// desde la serie R, de los RAW de Canon en formato CR3).
    ///
    /// Canon abandono TIFF en el CR3, asi que hace falta este segundo recorredor
    /// para llegar a la vista previa. Son ciento cincuenta lineas, que siguen siendo
    /// mucho menos que enlazar una biblioteca de terceros.
    /// </summary>
    internal static class Bmff
    {
        /// <summary>Cajas que contienen otras cajas y en las que, por tanto, hay que descender.</summary>
        private static readonly HashSet<string> Containers = new HashSet<string>(StringComparer.Ordinal)
        {
            "moov", "trak", "mdia", "minf", "stbl", "udta", "uuid",
            "edts", "dinf", "moof", "traf", "mvex", "CCTP", "CRAW"
        };

        /// <summary>Una caja localizada. Los desplazamientos son absolutos.</summary>
        internal readonly struct Box
        {
            public readonly string Type;
            public readonly long Offset;
            public readonly long Size;
            /// <summary>Inicio del contenido. En las cajas <c>uuid</c>, ya despues del UUID.</summary>
            public readonly long PayloadOffset;
            public readonly long PayloadSize;

            public Box(string type, long offset, long size, long payloadOffset, long payloadSize)
            {
                Type = type;
                Offset = offset;
                Size = size;
                PayloadOffset = payloadOffset;
                PayloadSize = payloadSize;
            }

            public long End => Offset + Size;
            public bool IsValid => Size >= 8 && PayloadSize >= 0;
        }

        // ------------------------------------------------------------- deteccion

        public static bool IsIsoBmff(DataSource source)
            => source != null && source.Length >= 12 && source.MatchesAscii(4, "ftyp");

        /// <summary>Canon CR3: caja <c>ftyp</c> con marca principal <c>crx&#32;</c>.</summary>
        public static bool IsCanonCr3(DataSource source)
            => IsIsoBmff(source) && source.MatchesAscii(8, "crx ");

        // ------------------------------------------------------------- recorrido

        /// <summary>
        /// Recorre las cajas de un rango. El visitante devuelve <c>true</c> para
        /// descender en el contenido de la caja.
        /// </summary>
        public static void Walk(DataSource source, long start, long end, int maxDepth,
                                Func<Box, int, bool> visit)
        {
            WalkCore(source, start, Math.Min(end, source.Length), 0, maxDepth, visit);
        }

        private static void WalkCore(DataSource source, long start, long end, int depth, int maxDepth,
                                     Func<Box, int, bool> visit)
        {
            if (depth > maxDepth) return;

            long position = start;
            int guard = 0;

            while (position + 8 <= end && guard++ < 1024)
            {
                if (!TryParseBox(source, position, end, out Box box))
                {
                    // Algunas cajas 'uuid' de Canon intercalan ocho bytes propios
                    // antes de sus hijas. Un unico reintento desplazado los salva.
                    if (guard > 1 || !TryParseBox(source, position + 8, end, out box)) return;
                }

                bool descend = visit(box, depth);
                if (descend && Containers.Contains(box.Type))
                    WalkCore(source, box.PayloadOffset, box.End, depth + 1, maxDepth, visit);

                if (box.Size < 8) return;
                position = box.End;
            }
        }

        /// <summary>Recolecta todas las cajas de los tipos pedidos dentro de un rango.</summary>
        public static List<Box> Collect(DataSource source, long start, long end,
                                        HashSet<string> wanted, int maxDepth = 8)
        {
            var found = new List<Box>();
            Walk(source, start, end, maxDepth, (box, depth) =>
            {
                if (wanted.Contains(box.Type)) found.Add(box);
                return true;
            });
            return found;
        }

        /// <summary>Recolecta en todo el fichero.</summary>
        public static List<Box> Collect(DataSource source, HashSet<string> wanted, int maxDepth = 8)
            => Collect(source, 0, source.Length, wanted, maxDepth);

        // ------------------------------------------------------------- cabecera

        private static bool TryParseBox(DataSource source, long offset, long limit, out Box box)
        {
            box = default;
            if (offset < 0 || offset + 8 > limit) return false;

            long size = source.ReadUInt32(offset, bigEndian: true);
            string type = source.ReadFourCc(offset + 4);
            if (type == null || type.IndexOf('?') >= 0) return false;

            long payload = offset + 8;

            if (size == 1)
            {
                // Caja extendida: el tamano real viene en 64 bits tras el tipo.
                if (offset + 16 > limit) return false;
                if (!source.TryReadUInt64(offset + 8, bigEndian: true, out ulong large)) return false;
                size = unchecked((long)large);
                payload = offset + 16;
            }
            else if (size == 0)
            {
                // Se extiende hasta el final del contenedor.
                size = limit - offset;
            }

            if (size < payload - offset || offset + size > limit) return false;

            // El contenido de una caja 'uuid' empieza tras el identificador de 16 bytes.
            if (type == "uuid")
            {
                payload += 16;
                if (payload > offset + size) return false;
            }

            box = new Box(type, offset, size, payload, offset + size - payload);
            return true;
        }
    }
}
