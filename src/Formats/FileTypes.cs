using System;
using System.Collections.Generic;
using System.IO;

namespace SilverSurfer.Formats
{
    /// <summary>Como hay que tratar un fichero.</summary>
    internal enum FileKind
    {
        /// <summary>No es una imagen que sepamos mostrar.</summary>
        Unknown = 0,
        /// <summary>Mapa de bits que el decodificador del sistema abre directamente.</summary>
        Bitmap = 1,
        /// <summary>Negativo digital: hay que extraerle la vista previa embebida.</summary>
        Raw = 2
    }

    /// <summary>
    /// Clasificacion por extension. Deliberadamente no se olfatea la cabecera aqui:
    /// al listar una carpeta de cinco mil ficheros hay que decidir el tipo sin
    /// abrir ninguno. La verdad la dira despues el parseador, y si la extension
    /// mentia, el fichero degrada a marcador sin drama.
    /// </summary>
    internal static class FileTypes
    {
        private static readonly Dictionary<string, string> BitmapTypes =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { ".jpg",  "JPEG"          }, { ".jpeg", "JPEG"          },
                { ".jpe",  "JPEG"          }, { ".jfif", "JPEG"          },
                { ".png",  "PNG"           }, { ".bmp",  "Mapa de bits"  },
                { ".dib",  "Mapa de bits"  }, { ".tif",  "TIFF"          },
                { ".tiff", "TIFF"          }, { ".gif",  "GIF"           },
                { ".webp", "WebP"          }, { ".heic", "HEIC"          },
                { ".heif", "HEIF"          }, { ".ico",  "Icono"         },
            };

        private static readonly Dictionary<string, string> RawTypes =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // Los tres fabricantes pedidos.
                { ".arw",  "Sony RAW"      }, { ".sr2",  "Sony RAW"      },
                { ".srf",  "Sony RAW"      },
                { ".cr2",  "Canon RAW"     }, { ".cr3",  "Canon RAW"     },
                { ".crw",  "Canon RAW"     },
                { ".nef",  "Nikon RAW"     }, { ".nrw",  "Nikon RAW"     },
                // De propina: salen casi gratis con el mismo parseador.
                { ".dng",  "Adobe DNG"     }, { ".raf",  "Fujifilm RAW"  },
                { ".orf",  "Olympus RAW"   }, { ".rw2",  "Panasonic RAW" },
                { ".pef",  "Pentax RAW"    }, { ".srw",  "Samsung RAW"   },
                { ".3fr",  "Hasselblad RAW"}, { ".fff",  "Hasselblad RAW"},
                { ".iiq",  "Phase One RAW" }, { ".rwl",  "Leica RAW"     },
                { ".mrw",  "Minolta RAW"   }, { ".dcr",  "Kodak RAW"     },
                { ".x3f",  "Sigma RAW"     }, { ".gpr",  "GoPro RAW"     },
            };

        /// <summary>Extensiones aceptadas en el dialogo de apertura, ya ordenadas.</summary>
        public static IEnumerable<string> AllExtensions
        {
            get
            {
                foreach (string e in BitmapTypes.Keys) yield return e;
                foreach (string e in RawTypes.Keys) yield return e;
            }
        }

        public static FileKind Classify(string path)
        {
            string ext = SafeExtension(path);
            if (ext.Length == 0) return FileKind.Unknown;
            if (RawTypes.ContainsKey(ext)) return FileKind.Raw;
            if (BitmapTypes.ContainsKey(ext)) return FileKind.Bitmap;
            return FileKind.Unknown;
        }

        public static bool IsSupported(string path) => Classify(path) != FileKind.Unknown;

        public static bool IsRaw(string path) => Classify(path) == FileKind.Raw;

        /// <summary>Nombre legible del formato, para el panel de metadatos.</summary>
        public static string Describe(string path)
        {
            string ext = SafeExtension(path);
            if (ext.Length == 0) return "Archivo";

            if (RawTypes.TryGetValue(ext, out string raw))
                return $"{raw} ({ext.Substring(1).ToUpperInvariant()})";
            if (BitmapTypes.TryGetValue(ext, out string bmp))
                return bmp;
            return ext.Substring(1).ToUpperInvariant();
        }

        private static string SafeExtension(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            try { return Path.GetExtension(path) ?? string.Empty; }
            catch (ArgumentException) { return string.Empty; }
        }
    }
}
