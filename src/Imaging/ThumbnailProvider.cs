using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using SilverSurfer.Core;

namespace SilverSurfer.Imaging
{
    /// <summary>Miniatura terminada, a la espera de instalarse en el hilo de interfaz.</summary>
    internal sealed class ThumbnailCompletion
    {
        public IThumbnailTarget Target { get; set; }
        public Bitmap Bitmap { get; set; }
        public int DisplaySize { get; set; }
        public int Generation { get; set; }
    }

    /// <summary>
    /// Orquesta la generacion de miniaturas: cache en memoria (primer nivel), cache
    /// en disco (segundo nivel) y un pool de hilos con cola LIFO.
    ///
    /// <b>Contrato de hilos</b>, que es lo que sostiene todo lo demas:
    /// <list type="bullet">
    /// <item><see cref="Request"/> e <see cref="Install"/> se llaman <b>solo</b> desde
    /// el hilo de interfaz.</item>
    /// <item><see cref="Completed"/> se dispara desde un hilo trabajador; el
    /// suscriptor debe reenviarlo al hilo de interfaz y llamar a <see cref="Install"/>.</item>
    /// <item>Toda mutacion de la LRU —y por tanto toda liberacion de mapas de bits—
    /// ocurre en el hilo de interfaz.</item>
    /// </list>
    /// Esa ultima linea es la que evita el fallo clasico de los visores: liberar por
    /// desalojo un <c>Bitmap</c> que otro hilo esta pintando.
    /// </summary>
    internal sealed class ThumbnailProvider : IDisposable
    {
        private const int MaxResidentCount = 4096;

        private readonly ThumbnailStore _store;
        private readonly WorkQueue _queue;
        private readonly LruCache<IThumbnailTarget, Bitmap> _resident;

        public ThumbnailProvider(ThumbnailStore store, int memoryBudgetMegabytes)
        {
            _store = store;
            _queue = new WorkQueue("thumb", WorkQueue.RecommendedThreadCount());
            _resident = new LruCache<IThumbnailTarget, Bitmap>(
                MaxResidentCount,
                (long)Math.Max(16, memoryBudgetMegabytes) * 1024 * 1024,
                Weigh,
                Evict);
        }

        /// <summary>Se dispara en un hilo trabajador. Ver el contrato de hilos de la clase.</summary>
        public event Action<ThumbnailCompletion> Completed;

        /// <summary>Aplicar los ajustes de revelado del sidecar a las miniaturas.</summary>
        public bool ApplyDevelop { get; set; } = true;

        public int Generation => _queue.Generation;

        public long ResidentBytes => _resident.Weight;
        public int ResidentCount => _resident.Count;

        // ---------------------------------------------------------------- interfaz

        /// <summary>Pide la miniatura de un elemento al tamano de celda actual. Hilo de interfaz.</summary>
        public void Request(IThumbnailTarget target, int displaySize)
        {
            if (target == null || displaySize <= 0) return;

            // Un fichero que no se pudo decodificar no mejora reintentandolo en cada
            // repintado; y uno en curso no se encola dos veces.
            if (target.State == ThumbnailState.Pending || target.State == ThumbnailState.Failed) return;

            if (target.Thumbnail != null && target.ThumbnailSize == displaySize)
            {
                _resident.TryGet(target, out _);        // refresca el orden de uso
                return;
            }

            target.State = ThumbnailState.Pending;

            int generation = _queue.Generation;
            if (!_queue.Submit(target, generation, () => Produce(target, displaySize, generation)))
                target.State = ThumbnailState.None;
        }

        /// <summary>
        /// Instala una miniatura terminada. Hilo de interfaz. Devuelve true si el
        /// elemento debe repintarse.
        /// </summary>
        public bool Install(ThumbnailCompletion completion)
        {
            if (completion?.Target == null) return false;

            IThumbnailTarget target = completion.Target;
            bool current = completion.Generation == _queue.Generation;

            if (!current || completion.Bitmap == null)
            {
                completion.Bitmap?.Dispose();
                if (current) target.State = ThumbnailState.Failed;
                return current;
            }

            // Quitar primero: el desalojo libera el mapa de bits anterior del elemento.
            _resident.Remove(target);

            target.Thumbnail = completion.Bitmap;
            target.ThumbnailSize = completion.DisplaySize;
            target.State = ThumbnailState.Ready;
            _resident.Put(target, completion.Bitmap);
            return true;
        }

        /// <summary>Cambio de carpeta: invalida lo pendiente y suelta la memoria. Hilo de interfaz.</summary>
        public int Reset()
        {
            _resident.Clear();
            return _queue.BumpGeneration();
        }

        public void SetMemoryBudget(int megabytes)
            => _resident.SetMaxWeight((long)Math.Max(16, megabytes) * 1024 * 1024);

        // ---------------------------------------------------------------- trabajador

        private void Produce(IThumbnailTarget target, int displaySize, int generation)
        {
            Bitmap bitmap = null;
            try
            {
                bitmap = Render(target, displaySize);
            }
            catch (Exception ex)
            {
                Log.Error("ThumbnailProvider.Produce", ex);
            }

            // Si mientras tanto se ha cambiado de carpeta, el trabajo ya no sirve.
            if (generation != _queue.Generation)
            {
                bitmap?.Dispose();
                return;
            }

            Completed?.Invoke(new ThumbnailCompletion
            {
                Target = target,
                Bitmap = bitmap,
                DisplaySize = displaySize,
                Generation = generation
            });
        }

        private Bitmap Render(IThumbnailTarget target, int displaySize)
        {
            Bitmap source = _store.LoadOrCreate(
                target.FilePath, target.Kind, target.FileLength, target.ModifiedUtc, ApplyDevelop);

            return ScaleToDisplay(source, displaySize);
        }

        /// <summary>
        /// Reduce al tamano exacto de celda. Que la miniatura residente tenga ya el
        /// tamano final significa que pintar una celda es una copia sin filtrado, y
        /// eso es lo que sostiene el desplazamiento a sesenta fotogramas.
        /// Libera <paramref name="source"/> si genera un mapa de bits nuevo.
        /// </summary>
        private static Bitmap ScaleToDisplay(Bitmap source, int displaySize)
        {
            if (source == null) return null;

            int width = source.Width, height = source.Height;
            if (width <= 0 || height <= 0) { source.Dispose(); return null; }

            int longest = Math.Max(width, height);
            if (longest <= displaySize) return source;      // ya cabe: se usa tal cual

            double scale = (double)displaySize / longest;
            int targetWidth = Math.Max(1, (int)Math.Round(width * scale));
            int targetHeight = Math.Max(1, (int)Math.Round(height * scale));

            var scaled = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppPArgb);
            try
            {
                using (Graphics graphics = Graphics.FromImage(scaled))
                using (var attributes = new ImageAttributes())
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.SmoothingMode = SmoothingMode.None;

                    // Sin esto, el remuestreo bicubico toma muestras de fuera del
                    // mapa de bits y deja un borde translucido de un pixel.
                    attributes.SetWrapMode(WrapMode.TileFlipXY);

                    graphics.DrawImage(source, new Rectangle(0, 0, targetWidth, targetHeight),
                                       0, 0, width, height, GraphicsUnit.Pixel, attributes);
                }
            }
            finally
            {
                source.Dispose();
            }
            return scaled;
        }

        // ---------------------------------------------------------------- cache

        private static long Weigh(Bitmap bitmap)
            => bitmap == null ? 1 : (long)bitmap.Width * bitmap.Height * 4;

        private static void Evict(IThumbnailTarget target, Bitmap bitmap)
        {
            if (target != null && ReferenceEquals(target.Thumbnail, bitmap))
            {
                target.Thumbnail = null;
                target.State = ThumbnailState.None;
                target.ThumbnailSize = 0;
            }
            bitmap?.Dispose();
        }

        public void Dispose()
        {
            _queue.Dispose();
            _resident.Clear();
        }
    }
}
