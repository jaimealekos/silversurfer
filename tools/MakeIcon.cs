using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using SilverSurfer.Ui;

namespace SilverSurfer.Tools
{
    /// <summary>
    /// Genera el <c>.ico</c> multitamano que se incrusta en el ejecutable.
    ///
    /// Existe para que el dibujo del icono viva en un unico sitio
    /// (<see cref="AppIcon.Render"/>) en lugar de estar duplicado entre el codigo de
    /// la aplicacion y el guion de compilacion. Se compila y se ejecuta durante la
    /// construccion; no forma parte del producto.
    ///
    /// Las entradas se guardan como PNG, admitido en ficheros ICO desde Windows
    /// Vista: pesa una decima parte que el formato BMP clasico y conserva el alfa.
    /// </summary>
    internal static class MakeIcon
    {
        private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

        private static int Main(string[] args)
        {
            if (args.Length < 1)
            {
                Console.Error.WriteLine("uso: MakeIcon.exe <salida.ico>");
                return 2;
            }

            try
            {
                Write(args[0]);
                Console.WriteLine($"icono generado: {args[0]}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("error: " + ex.Message);
                return 1;
            }
        }

        private static void Write(string path)
        {
            var images = new byte[Sizes.Length][];
            for (int i = 0; i < Sizes.Length; i++)
            {
                using (Bitmap bitmap = AppIcon.Render(Sizes[i]))
                using (var buffer = new MemoryStream())
                {
                    bitmap.Save(buffer, ImageFormat.Png);
                    images[i] = buffer.ToArray();
                }
            }

            string folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder)) Directory.CreateDirectory(folder);

            using (var file = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var writer = new BinaryWriter(file))
            {
                // ICONDIR
                writer.Write((ushort)0);            // reservado
                writer.Write((ushort)1);            // tipo: icono
                writer.Write((ushort)Sizes.Length);

                int offset = 6 + 16 * Sizes.Length;
                for (int i = 0; i < Sizes.Length; i++)
                {
                    // ICONDIRENTRY. El 256 se codifica como 0.
                    writer.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i]));
                    writer.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i]));
                    writer.Write((byte)0);          // colores de la paleta
                    writer.Write((byte)0);          // reservado
                    writer.Write((ushort)1);        // planos
                    writer.Write((ushort)32);       // bits por pixel
                    writer.Write(images[i].Length);
                    writer.Write(offset);
                    offset += images[i].Length;
                }

                foreach (byte[] image in images) writer.Write(image);
            }
        }
    }
}
