using System;
using System.Collections.Generic;

namespace SilverSurfer.Model
{
    /// <summary>
    /// Ordena nombres como los ordenaria una persona: <c>IMG_2</c> antes que
    /// <c>IMG_10</c>, no despues.
    ///
    /// Comparar cadenas caracter a caracter pone <c>IMG_10</c> delante de
    /// <c>IMG_2</c> porque '1' &lt; '2', y eso desordena cualquier carpeta de fotos
    /// numeradas. Aqui las rachas de digitos se comparan por valor.
    /// </summary>
    internal sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new NaturalComparer();

        private NaturalComparer() { }

        public int Compare(string left, string right)
        {
            if (ReferenceEquals(left, right)) return 0;
            if (left == null) return -1;
            if (right == null) return 1;

            int i = 0, j = 0;

            while (i < left.Length && j < right.Length)
            {
                if (char.IsDigit(left[i]) && char.IsDigit(right[j]))
                {
                    int result = CompareDigitRuns(left, ref i, right, ref j);
                    if (result != 0) return result;
                    continue;
                }

                int character = char.ToUpperInvariant(left[i]).CompareTo(char.ToUpperInvariant(right[j]));
                if (character != 0) return character;

                i++;
                j++;
            }

            return (left.Length - i) - (right.Length - j);
        }

        /// <summary>
        /// Compara dos rachas de digitos por valor numerico, sin convertirlas a
        /// entero: un nombre puede traer treinta cifras y no tiene por que caber.
        /// </summary>
        private static int CompareDigitRuns(string left, ref int i, string right, ref int j)
        {
            int leftStart = i, rightStart = j;
            while (i < left.Length && char.IsDigit(left[i])) i++;
            while (j < right.Length && char.IsDigit(right[j])) j++;

            int leftRunLength = i - leftStart;
            int rightRunLength = j - rightStart;

            int leftDigits = leftStart;
            while (leftDigits < i - 1 && left[leftDigits] == '0') leftDigits++;
            int rightDigits = rightStart;
            while (rightDigits < j - 1 && right[rightDigits] == '0') rightDigits++;

            int leftLength = i - leftDigits;
            int rightLength = j - rightDigits;

            // Mas digitos significativos, numero mayor.
            if (leftLength != rightLength) return leftLength - rightLength;

            for (int k = 0; k < leftLength; k++)
            {
                int digit = left[leftDigits + k] - right[rightDigits + k];
                if (digit != 0) return digit;
            }

            // Mismo valor: desempata quien tenga menos ceros a la izquierda.
            return leftRunLength - rightRunLength;
        }
    }
}
