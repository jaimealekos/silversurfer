using System;
using System.Collections.Generic;
using System.Threading;

namespace SilverSurfer.Core
{
    /// <summary>
    /// Pool de hilos con cola <b>LIFO</b> y control por generaciones.
    ///
    /// LIFO y no FIFO porque lo ultimo que ha pedido el usuario es lo que tiene
    /// delante de los ojos: si baja cuarenta filas de golpe, una cola FIFO le
    /// obligaria a esperar cuatrocientas miniaturas que ya no mira.
    ///
    /// Las generaciones sustituyen a la cancelacion: al cambiar de carpeta se
    /// incrementa el contador, la cola pendiente se vacia y los trabajos que ya
    /// estaban en vuelo se descartan al terminar en vez de intentar abortarlos.
    /// </summary>
    internal sealed class WorkQueue : IDisposable
    {
        private struct Job
        {
            public object Key;
            public int Generation;
            public Action Body;
        }

        private readonly object _sync = new object();
        private readonly List<Job> _stack = new List<Job>(256);
        private readonly HashSet<object> _queued = new HashSet<object>();
        private readonly Thread[] _threads;
        private readonly bool _lastInFirstOut;

        private int _generation = 1;
        private volatile bool _disposed;

        /// <param name="lastInFirstOut">
        /// <c>true</c> para trabajo especulativo —miniaturas, vistas previas—, donde
        /// lo último que se pide es lo que el usuario está mirando.
        /// <c>false</c> cuando el <b>orden importa</b>: si se guardan calificaciones,
        /// atender primero lo último dejaría escrito en disco el valor antiguo.
        /// </param>
        public WorkQueue(string name, int threadCount, bool lastInFirstOut = true)
        {
            if (threadCount < 1) threadCount = 1;
            _lastInFirstOut = lastInFirstOut;
            _threads = new Thread[threadCount];

            for (int i = 0; i < threadCount; i++)
            {
                var t = new Thread(WorkerLoop)
                {
                    Name = $"{name}#{i + 1}",
                    IsBackground = true,
                    // Por debajo de lo normal: decodificar nunca debe robarle ciclos al pintado.
                    Priority = ThreadPriority.BelowNormal
                };
                _threads[i] = t;
                t.Start();
            }
        }

        /// <summary>Numero de hilos recomendado dejando siempre un nucleo para la interfaz.</summary>
        public static int RecommendedThreadCount()
        {
            int n = Environment.ProcessorCount - 1;
            if (n < 2) n = 2;
            if (n > 8) n = 8;
            return n;
        }

        public int Generation
        {
            get { lock (_sync) { return _generation; } }
        }

        /// <summary>Invalida todo lo pendiente y devuelve la nueva generacion.</summary>
        public int BumpGeneration()
        {
            lock (_sync)
            {
                _stack.Clear();
                _queued.Clear();
                return ++_generation;
            }
        }

        /// <summary>
        /// Encola un trabajo. Devuelve false si ya habia uno pendiente con la misma
        /// clave o si la generacion indicada esta obsoleta.
        /// </summary>
        public bool Submit(object key, int generation, Action body)
        {
            if (body == null) throw new ArgumentNullException("body");

            lock (_sync)
            {
                if (_disposed || generation != _generation) return false;
                if (key != null && !_queued.Add(key)) return false;

                _stack.Add(new Job { Key = key, Generation = generation, Body = body });

                Monitor.Pulse(_sync);
                return true;
            }
        }

        private void WorkerLoop()
        {
            while (true)
            {
                Job job;
                lock (_sync)
                {
                    while (_stack.Count == 0)
                    {
                        if (_disposed) return;
                        Monitor.Wait(_sync);
                    }

                    int position = _lastInFirstOut ? _stack.Count - 1 : 0;
                    job = _stack[position];
                    _stack.RemoveAt(position);
                    if (job.Key != null) _queued.Remove(job.Key);

                    if (job.Generation != _generation) continue;
                }

                try
                {
                    job.Body();
                }
                catch (Exception ex)
                {
                    // Un trabajo que falla no puede tumbar al trabajador.
                    Log.Error("WorkQueue.Job", ex);
                }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _stack.Clear();
                _queued.Clear();
                Monitor.PulseAll(_sync);
            }
            // Los hilos son de fondo: no se espera por ellos al cerrar.
        }
    }
}
