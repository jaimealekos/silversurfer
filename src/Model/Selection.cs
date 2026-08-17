using System;
using System.Collections.Generic;

namespace SilverSurfer.Model
{
    /// <summary>
    /// Seleccion de la rejilla, con la semantica de ancla y foco que espera
    /// cualquiera que haya usado el Explorador: clic fija ancla, Mayus extiende
    /// desde el ancla, Control alterna sin perder lo demas.
    ///
    /// Se guardan indices y no referencias porque la seleccion se recorre en cada
    /// repintado; un <c>HashSet&lt;int&gt;</c> responde en tiempo constante y no
    /// obliga a comparar cadenas.
    /// </summary>
    internal sealed class Selection
    {
        private readonly HashSet<int> _indices = new HashSet<int>();

        /// <summary>Punto de partida de las extensiones con Mayus.</summary>
        public int Anchor { get; private set; } = -1;

        /// <summary>Elemento con el foco de teclado. Es el que se previsualiza.</summary>
        public int Focus { get; private set; } = -1;

        public int Count => _indices.Count;
        public bool IsEmpty => _indices.Count == 0;

        public event EventHandler Changed;

        public bool Contains(int index) => _indices.Contains(index);

        public IEnumerable<int> Indices => _indices;

        /// <summary>Indices en orden ascendente. Para enviar ficheros a un editor.</summary>
        public List<int> OrderedIndices()
        {
            var ordered = new List<int>(_indices);
            ordered.Sort();
            return ordered;
        }

        // ---------------------------------------------------------------- ordenes

        public void Reset()
        {
            bool had = _indices.Count > 0 || Focus >= 0;
            _indices.Clear();
            Anchor = -1;
            Focus = -1;
            if (had) Raise();
        }

        public void SelectSingle(int index)
        {
            if (_indices.Count == 1 && _indices.Contains(index) && Focus == index) return;

            _indices.Clear();
            if (index >= 0) _indices.Add(index);
            Anchor = index;
            Focus = index;
            Raise();
        }

        public void Toggle(int index)
        {
            if (index < 0) return;

            if (!_indices.Remove(index)) _indices.Add(index);
            Anchor = index;
            Focus = index;
            Raise();
        }

        /// <summary>Selecciona desde el ancla hasta <paramref name="index"/>, descartando lo anterior.</summary>
        public void ExtendTo(int index, int itemCount)
        {
            if (index < 0 || itemCount <= 0) return;
            if (Anchor < 0) { SelectSingle(index); return; }

            _indices.Clear();
            int from = Math.Min(Anchor, index);
            int to = Math.Max(Anchor, index);

            for (int i = from; i <= to; i++)
                if (i >= 0 && i < itemCount) _indices.Add(i);

            Focus = index;
            Raise();
        }

        /// <summary>Como <see cref="ExtendTo"/> pero sumando a lo ya seleccionado (Control+Mayus).</summary>
        public void ExtendAdditive(int index, int itemCount)
        {
            if (index < 0 || itemCount <= 0) return;
            if (Anchor < 0) { Toggle(index); return; }

            int from = Math.Min(Anchor, index);
            int to = Math.Max(Anchor, index);

            for (int i = from; i <= to; i++)
                if (i >= 0 && i < itemCount) _indices.Add(i);

            Focus = index;
            Raise();
        }

        /// <summary>
        /// Sustituye la seleccion entera de una vez.
        ///
        /// Existe para no disparar un evento por elemento: al arrastrar el marco de
        /// seleccion sobre una carpeta de tres mil fotos, hacerlo de uno en uno
        /// significaria miles de notificaciones por cada movimiento del raton, con
        /// su correspondiente recalculo de la barra de estado y de la vista previa.
        /// </summary>
        public void Replace(ICollection<int> indices, int anchor, int focus)
        {
            _indices.Clear();
            if (indices != null)
                foreach (int index in indices)
                    if (index >= 0) _indices.Add(index);

            Anchor = anchor;
            Focus = focus;
            Raise();
        }

        public void SelectAll(int itemCount)
        {
            if (itemCount <= 0) return;

            _indices.Clear();
            for (int i = 0; i < itemCount; i++) _indices.Add(i);

            if (Anchor < 0) Anchor = 0;
            if (Focus < 0) Focus = 0;
            Raise();
        }

        /// <summary>Mueve el foco sin tocar la seleccion (Control+flechas).</summary>
        public void MoveFocus(int index)
        {
            if (index < 0 || Focus == index) return;
            Focus = index;
            Raise();
        }

        /// <summary>
        /// Reajusta tras un cambio de contenido: descarta indices fuera de rango.
        /// </summary>
        public void Clamp(int itemCount)
        {
            _indices.RemoveWhere(i => i < 0 || i >= itemCount);
            if (Anchor >= itemCount) Anchor = itemCount - 1;
            if (Focus >= itemCount) Focus = itemCount - 1;
            Raise();
        }

        private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
    }
}
