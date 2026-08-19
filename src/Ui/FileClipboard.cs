using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Windows.Forms;
using SilverSurfer.Core;
using SilverSurfer.Formats;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// El portapapeles de archivos, el mismo que usa el Explorador de Windows.
    ///
    /// Son dos formatos, no uno. <c>CF_HDROP</c> lleva la lista de rutas; el formato
    /// con nombre <b>«Preferred DropEffect»</b> lleva un número que dice si aquello
    /// fue un copiar o un cortar. Sin el segundo, el Explorador pega siempre copias:
    /// las rutas por sí solas no distinguen Ctrl+C de Ctrl+X.
    ///
    /// Poner los dos es lo que hace que copiar aquí y pegar allí funcione, y que
    /// cortar aquí y pegar allí <i>mueva</i>. Y como es el formato de todos, también
    /// vale al revés: lo que se copie en el Explorador se pega aquí.
    /// </summary>
    internal static class FileClipboard
    {
        /// <summary>Nombre registrado del formato; lo lee y lo escribe todo Windows.</summary>
        private const string DropEffectFormat = "Preferred DropEffect";

        private const int DropEffectCopy = 1;   // DROPEFFECT_COPY
        private const int DropEffectMove = 2;   // DROPEFFECT_MOVE

        /// <summary>¿Hay archivos que pegar? Sirve para activar o no la orden del menú.</summary>
        public static bool HasFiles
        {
            get
            {
                try { return Clipboard.ContainsFileDropList(); }
                catch (Exception) { return false; }   // otro programa lo tiene abierto
            }
        }

        /// <summary>
        /// Deja la lista en el portapapeles marcada como copia o como corte.
        ///
        /// Se pide copia persistente para que lo copiado siga estando después de
        /// cerrar SilverSurfer: si no, cerrar el programa antes de pegar vaciaría el
        /// portapapeles y no habría forma de saber por qué.
        /// </summary>
        public static bool Put(IList<string> paths, bool cut)
        {
            if (paths == null || paths.Count == 0) return false;

            try
            {
                var list = new StringCollection();
                foreach (string path in paths) list.Add(path);

                var data = new DataObject();
                data.SetFileDropList(list);
                data.SetData(DropEffectFormat,
                             new MemoryStream(BitConverter.GetBytes(cut ? DropEffectMove : DropEffectCopy)));

                // Los reintentos evitan la excepción clásica del portapapeles: otro
                // programa lo tiene abierto un instante y la primera llamada falla.
                Clipboard.SetDataObject(data, true, 10, 100);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("FileClipboard.Put", ex);
                return false;
            }
        }

        /// <summary>
        /// Lee las rutas del portapapeles y si venían de un cortar.
        ///
        /// Todo en una sola consulta al portapapeles: abrirlo dos veces —una para las
        /// rutas y otra para la marca— es la forma habitual de que la segunda falle
        /// porque otro programa se ha colado en medio.
        /// </summary>
        public static bool TryGetFiles(out List<string> paths, out bool move)
        {
            paths = null;
            move = false;

            try
            {
                IDataObject data = Clipboard.GetDataObject();
                if (data == null || !data.GetDataPresent(DataFormats.FileDrop)) return false;

                if (!(data.GetData(DataFormats.FileDrop) is string[] dropped) || dropped.Length == 0)
                    return false;

                paths = new List<string>(dropped);
                move = ReadDropEffect(data) == DropEffectMove;
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("FileClipboard.TryGetFiles", ex);
                return false;
            }
        }

        /// <summary>Vacía el portapapeles. Se hace tras pegar un corte, ya movido.</summary>
        public static void Clear()
        {
            try { Clipboard.Clear(); }
            catch (Exception) { }
        }

        /// <summary>
        /// Añade a la lista el sidecar de cada foto que lo tenga.
        ///
        /// Es la misma regla que al renombrar: <b>el <c>.xmp</c> viaja con su foto</b>.
        /// Copiar una carpeta de negativos y descubrir semanas después que las
        /// estrellas, las etiquetas y el revelado entero se quedaron en el disco de
        /// origen es de las pocas pérdidas que no tienen arreglo.
        /// </summary>
        public static List<string> WithSidecars(IList<string> paths)
        {
            var all = new List<string>(paths.Count * 2);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string path in paths)
            {
                if (string.IsNullOrEmpty(path) || !seen.Add(path)) continue;
                all.Add(path);

                string sidecar = XmpSidecar.FindExisting(path);
                if (sidecar != null && seen.Add(sidecar)) all.Add(sidecar);
            }
            return all;
        }

        /// <summary>
        /// El número que distingue copiar de cortar. Puede venir combinado con otros
        /// efectos —hay programas que ponen copiar y enlazar a la vez—, así que se
        /// mira el bit y no el valor entero.
        /// </summary>
        private static int ReadDropEffect(IDataObject data)
        {
            try
            {
                if (!data.GetDataPresent(DropEffectFormat)) return DropEffectCopy;
                if (!(data.GetData(DropEffectFormat) is MemoryStream stream)) return DropEffectCopy;

                byte[] bytes = stream.ToArray();
                if (bytes.Length < 4) return DropEffectCopy;

                int effect = BitConverter.ToInt32(bytes, 0);
                return (effect & DropEffectMove) != 0 ? DropEffectMove : DropEffectCopy;
            }
            catch (Exception)
            {
                // Sin marca legible se asume copiar: equivocarse copiando deja los
                // archivos donde estaban; equivocarse moviendo, no.
                return DropEffectCopy;
            }
        }
    }
}
