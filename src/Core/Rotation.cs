namespace SilverSurfer.Core
{
    /// <summary>
    /// Aritmética de la etiqueta EXIF de orientación al girar.
    ///
    /// Los ocho valores de esa etiqueta no son un ángulo: codifican giro <b>y</b>
    /// reflejo a la vez, y no están en un orden que permita sumar noventa grados. Un
    /// 6 girado a la derecha es un 3, no un 7. De ahí las dos tablas: se escriben una
    /// vez, se comprueban con pruebas, y ya nadie tiene que volver a razonarlo.
    ///
    /// Las cuatro orientaciones sin reflejo son 1 → 6 → 3 → 8 → 1 en sentido horario;
    /// las cuatro reflejadas, 2 → 7 → 4 → 5 → 2.
    /// </summary>
    internal static class Rotation
    {
        /// <summary>Giro de noventa grados a la derecha, indexado por la orientación actual.</summary>
        private static readonly int[] Clockwise = { 1, 6, 7, 8, 5, 2, 3, 4, 1 };

        /// <summary>Giro de noventa grados a la izquierda.</summary>
        private static readonly int[] CounterClockwise = { 1, 8, 5, 6, 7, 4, 1, 2, 3 };

        public static int RotateRight(int orientation) => Apply(Clockwise, orientation);

        public static int RotateLeft(int orientation) => Apply(CounterClockwise, orientation);

        private static int Apply(int[] table, int orientation)
        {
            if (orientation < 1 || orientation > 8) orientation = 1;
            return table[orientation];
        }
    }
}
