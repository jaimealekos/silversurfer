using System;
using System.Collections.Generic;

namespace SilverSurfer.Core
{
    /// <summary>
    /// Cache LRU acotada simultaneamente por numero de entradas y por peso
    /// (bytes, en la practica). No es thread-safe a proposito: en esta aplicacion
    /// solo la toca el hilo de interfaz, y esa garantia es justo lo que permite
    /// liberar los <c>Bitmap</c> desalojados sin arriesgar una carrera con el pintado.
    /// </summary>
    internal sealed class LruCache<TKey, TValue> where TValue : class
    {
        private sealed class Entry
        {
            public TKey Key;
            public TValue Value;
            public long Weight;
        }

        private readonly LinkedList<Entry> _order = new LinkedList<Entry>();
        private readonly Dictionary<TKey, LinkedListNode<Entry>> _index;
        private readonly Func<TValue, long> _weigher;
        private readonly Action<TKey, TValue> _onEvicted;

        private long _weight;

        public LruCache(int maxCount, long maxWeight, Func<TValue, long> weigher, Action<TKey, TValue> onEvicted)
        {
            if (maxCount <= 0) throw new ArgumentOutOfRangeException("maxCount");
            if (maxWeight <= 0) throw new ArgumentOutOfRangeException("maxWeight");

            MaxCount = maxCount;
            MaxWeight = maxWeight;
            _weigher = weigher;
            _onEvicted = onEvicted;
            _index = new Dictionary<TKey, LinkedListNode<Entry>>(Math.Min(maxCount, 1024));
        }

        public int MaxCount { get; }
        public long MaxWeight { get; private set; }
        public int Count => _index.Count;
        public long Weight => _weight;

        /// <summary>Devuelve el valor y lo marca como recien usado.</summary>
        public bool TryGet(TKey key, out TValue value)
        {
            if (_index.TryGetValue(key, out LinkedListNode<Entry> node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
            value = null;
            return false;
        }

        /// <summary>Comprueba la presencia sin alterar el orden de uso.</summary>
        public bool Contains(TKey key) => _index.ContainsKey(key);

        public void Put(TKey key, TValue value)
        {
            if (value == null) { Remove(key); return; }

            Remove(key);

            var entry = new Entry
            {
                Key = key,
                Value = value,
                Weight = _weigher != null ? Math.Max(1, _weigher(value)) : 1
            };

            _index.Add(key, _order.AddFirst(entry));
            _weight += entry.Weight;

            Trim();
        }

        public bool Remove(TKey key)
        {
            if (!_index.TryGetValue(key, out LinkedListNode<Entry> node)) return false;

            _index.Remove(key);
            _order.Remove(node);
            _weight -= node.Value.Weight;
            Evict(node.Value);
            return true;
        }

        public void Clear()
        {
            for (var node = _order.First; node != null; node = node.Next)
                Evict(node.Value);
            _order.Clear();
            _index.Clear();
            _weight = 0;
        }

        /// <summary>Cambia el techo de memoria y desaloja de inmediato lo que sobre.</summary>
        public void SetMaxWeight(long maxWeight)
        {
            if (maxWeight <= 0) return;
            MaxWeight = maxWeight;
            Trim();
        }

        private void Trim()
        {
            while ((_index.Count > MaxCount || _weight > MaxWeight) && _order.Count > 1)
            {
                LinkedListNode<Entry> last = _order.Last;
                _order.RemoveLast();
                _index.Remove(last.Value.Key);
                _weight -= last.Value.Weight;
                Evict(last.Value);
            }
        }

        private void Evict(Entry entry)
        {
            if (_onEvicted == null) return;
            try { _onEvicted(entry.Key, entry.Value); }
            catch (Exception ex) { Log.Error("LruCache.Evict", ex); }
        }
    }
}
