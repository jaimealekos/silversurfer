using System;
using System.Collections.Generic;
using System.IO;
using SilverSurfer.Core;
using SilverSurfer.Formats;

namespace SilverSurfer.Model
{
    /// <summary>
    /// Contenido de una carpeta, ya filtrado y ordenado.
    ///
    /// Es inmutable salvo por el orden: se construye entero en un hilo de fondo y se
    /// entrega al hilo de interfaz de una pieza. Nunca se muta a medias mientras la
    /// rejilla lo esta pintando, que es la forma habitual de que un explorador
    /// parpadee o se caiga al cambiar de carpeta.
    /// </summary>
    internal sealed class FolderModel
    {
        public static readonly FolderModel Empty = new FolderModel(string.Empty, new List<MediaItem>());

        private FolderModel(string directory, List<MediaItem> items)
        {
            Directory = directory;
            Items = items;

            long total = 0;
            int raw = 0;
            foreach (MediaItem item in items)
            {
                total += item.FileLength;
                if (item.IsRaw) raw++;
            }
            TotalBytes = total;
            RawCount = raw;
        }

        public string Directory { get; }
        public List<MediaItem> Items { get; }
        public long TotalBytes { get; }
        public int RawCount { get; }

        public int Count => Items.Count;
        public bool IsEmpty => Items.Count == 0;

        public MediaItem this[int index]
            => index >= 0 && index < Items.Count ? Items[index] : null;

        // ---------------------------------------------------------------- lectura

        /// <summary>
        /// Enumera la carpeta. Pensado para llamarse desde un hilo de fondo: en una
        /// unidad de red esto puede tardar segundos y la ventana no debe enterarse.
        /// </summary>
        public static FolderModel Scan(string directory, SortField field, bool ascending)
        {
            var items = new List<MediaItem>(256);

            try
            {
                var info = new DirectoryInfo(directory);

                // EnumerateFiles rellena tamano y fechas desde la misma consulta al
                // sistema de ficheros; GetFiles + FileInfo volveria a preguntar por
                // cada elemento.
                foreach (FileInfo file in info.EnumerateFiles())
                {
                    if ((file.Attributes & FileAttributes.Hidden) != 0) continue;
                    if (!FileTypes.IsSupported(file.Name)) continue;
                    items.Add(new MediaItem(file));
                }
            }
            catch (UnauthorizedAccessException)
            {
                // Carpeta sin permisos: se muestra vacia, no es un error del programa.
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (IOException ex)
            {
                Log.Error("FolderModel.Scan " + directory, ex);
            }

            var model = new FolderModel(directory, items);
            model.Sort(field, ascending);
            return model;
        }

        // ---------------------------------------------------------------- calificaciones

        /// <summary>Calificación leída de un sidecar, lista para aplicarse al modelo.</summary>
        public readonly struct RatingEntry
        {
            public readonly int Index;
            public readonly int Rating;
            public readonly int Label;

            public RatingEntry(int index, int rating, int label)
            {
                Index = index;
                Rating = rating;
                Label = label;
            }
        }

        /// <summary>
        /// Lee las estrellas y etiquetas de los sidecars <c>.xmp</c> de la carpeta.
        ///
        /// Va aparte del listado a propósito: abrir la carpeta debe pintar la rejilla
        /// de inmediato, y leer seiscientos sidecars en una unidad de red puede
        /// costar un segundo. Se llama desde un hilo de fondo y el resultado se
        /// aplica de una vez en el hilo de interfaz.
        ///
        /// El directorio se enumera <b>una sola vez</b> buscando <c>*.xmp</c>; sin
        /// eso habría que preguntar dos veces por la existencia de un fichero por
        /// cada foto, que es justo lo que hace lento a un explorador en red.
        /// </summary>
        public List<RatingEntry> ReadRatings()
        {
            var found = new List<RatingEntry>();
            if (Items.Count == 0 || string.IsNullOrEmpty(Directory)) return found;

            Dictionary<string, string> sidecars;
            try
            {
                sidecars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (FileInfo file in new DirectoryInfo(Directory).EnumerateFiles("*.xmp"))
                    sidecars[file.Name] = file.FullName;
            }
            catch (Exception)
            {
                return found;
            }
            if (sidecars.Count == 0) return found;

            for (int i = 0; i < Items.Count; i++)
            {
                MediaItem item = Items[i];

                // Las dos convenciones: extensión sustituida (Adobe) y añadida.
                string replaced = Path.GetFileNameWithoutExtension(item.FileName) + ".xmp";
                if (!sidecars.TryGetValue(replaced, out string path) &&
                    !sidecars.TryGetValue(item.FileName + ".xmp", out path))
                    continue;

                if (XmpSidecar.TryReadFile(path, out int rating, out int label) &&
                    (rating > 0 || label > 0))
                    found.Add(new RatingEntry(i, rating, label));
            }
            return found;
        }

        /// <summary>Subcarpetas visibles, para el arbol. Tolera carpetas sin permisos.</summary>
        public static List<string> ListSubdirectories(string directory)
        {
            var folders = new List<string>();
            try
            {
                foreach (DirectoryInfo child in new DirectoryInfo(directory).EnumerateDirectories())
                {
                    try
                    {
                        FileAttributes attributes = child.Attributes;
                        if ((attributes & FileAttributes.Hidden) != 0) continue;
                        if ((attributes & FileAttributes.System) != 0) continue;
                        folders.Add(child.FullName);
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception)
            {
                // Unidad no lista, ruta larga, sin permisos: lista vacia.
            }

            folders.Sort(NaturalComparer.Instance);
            return folders;
        }

        // ---------------------------------------------------------------- orden

        public void Sort(SortField field, bool ascending)
        {
            Comparison<MediaItem> comparison = GetComparison(field);
            Items.Sort(ascending
                ? comparison
                : (a, b) => comparison(b, a));
        }

        private static Comparison<MediaItem> GetComparison(SortField field)
        {
            switch (field)
            {
                case SortField.DateModified:
                    return (a, b) =>
                    {
                        int result = a.ModifiedUtc.CompareTo(b.ModifiedUtc);
                        return result != 0 ? result : NaturalComparer.Instance.Compare(a.FileName, b.FileName);
                    };

                case SortField.Size:
                    return (a, b) =>
                    {
                        int result = a.FileLength.CompareTo(b.FileLength);
                        return result != 0 ? result : NaturalComparer.Instance.Compare(a.FileName, b.FileName);
                    };

                case SortField.Type:
                    return (a, b) =>
                    {
                        int result = string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase);
                        return result != 0 ? result : NaturalComparer.Instance.Compare(a.FileName, b.FileName);
                    };

                case SortField.Rating:
                    return (a, b) =>
                    {
                        int result = a.Rating.CompareTo(b.Rating);
                        return result != 0 ? result : NaturalComparer.Instance.Compare(a.FileName, b.FileName);
                    };

                case SortField.ColorLabel:
                    // Las fotos sin etiquetar van siempre detrás de las etiquetadas:
                    // ordenar por color es querer ver primero lo clasificado.
                    return (a, b) =>
                    {
                        int result = LabelOrder(a.ColorLabel).CompareTo(LabelOrder(b.ColorLabel));
                        return result != 0 ? result : NaturalComparer.Instance.Compare(a.FileName, b.FileName);
                    };

                default:
                    return (a, b) => NaturalComparer.Instance.Compare(a.FileName, b.FileName);
            }
        }

        private static int LabelOrder(int label) => label == ColorLabels.None ? ColorLabels.Count + 1 : label;

        /// <summary>Indice de un fichero por ruta, o -1. Sirve para reseleccionar tras refrescar.</summary>
        public int IndexOf(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return -1;
            for (int i = 0; i < Items.Count; i++)
                if (string.Equals(Items[i].FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                    return i;
            return -1;
        }
    }
}
