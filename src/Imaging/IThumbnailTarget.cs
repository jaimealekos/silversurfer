using System;
using System.Drawing;
using SilverSurfer.Formats;

namespace SilverSurfer.Imaging
{
    internal enum ThumbnailState
    {
        /// <summary>Aun no se ha pedido, o se ha desalojado de la cache.</summary>
        None = 0,
        /// <summary>Encolada o en proceso.</summary>
        Pending = 1,
        /// <summary><see cref="IThumbnailTarget.Thumbnail"/> es valido.</summary>
        Ready = 2,
        /// <summary>No se pudo decodificar. No se reintenta.</summary>
        Failed = 3
    }

    /// <summary>
    /// Lo que <see cref="ThumbnailProvider"/> necesita saber de un elemento.
    ///
    /// La interfaz se declara <b>aqui</b>, en la capa que la consume, y la
    /// implementa <c>Model.MediaItem</c>, que esta por encima. Asi la dependencia
    /// apunta hacia abajo — <c>Model</c> conoce a <c>Imaging</c>, nunca al reves —
    /// y la cache puede escribir el resultado directamente en el elemento sin
    /// diccionarios intermedios ni busquedas por ruta en cada repintado.
    ///
    /// Contrato de hilos: <see cref="Thumbnail"/> y <see cref="State"/> los toca
    /// <b>solo el hilo de interfaz</b>. El trabajador produce el mapa de bits y lo
    /// entrega; instalarlo y liberarlo ocurre siempre en el hilo de interfaz, que es
    /// lo que hace imposible liberar un mapa de bits mientras se esta pintando.
    /// </summary>
    internal interface IThumbnailTarget
    {
        string FilePath { get; }
        FileKind Kind { get; }
        long FileLength { get; }
        DateTime ModifiedUtc { get; }

        Bitmap Thumbnail { get; set; }
        ThumbnailState State { get; set; }
        /// <summary>Tamano de celda para el que se genero <see cref="Thumbnail"/>.</summary>
        int ThumbnailSize { get; set; }
    }
}
