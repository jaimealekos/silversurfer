using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using SilverSurfer.Core;

namespace SilverSurfer.Formats
{
    /// <summary>
    /// Calificación por estrellas y etiqueta de color, guardadas en un fichero
    /// acompañante <c>.xmp</c> — el mismo mecanismo que usan Bridge, Camera Raw y
    /// Lightroom, de modo que lo que se puntúa aquí se ve allí y al revés.
    ///
    /// <b>Este es el único punto del programa que escribe algo en las carpetas del
    /// usuario</b>, y nunca dentro de una foto. Un sidecar de Camera Raw contiene
    /// todo el revelado (recortes, curvas, máscaras): estropearlo sería mucho peor
    /// que no tener estrellas. De ahí las cuatro precauciones:
    ///
    /// <list type="number">
    /// <item><b>Leer es rápido y no toca XML.</b> Al listar una carpeta hay que mirar
    /// cientos de sidecars; se buscan los dos atributos por texto sobre los primeros
    /// kilobytes y punto.</item>
    /// <item><b>Escribir es quirúrgico.</b> Se carga el XML conservando espacios, se
    /// cambian sólo <c>xmp:Rating</c> y <c>xmp:Label</c>, y el resto del documento se
    /// vuelve a serializar tal cual.</item>
    /// <item><b>Se verifica antes de sustituir.</b> El resultado se vuelve a analizar
    /// y se cuentan elementos y atributos ajenos: si no cuadran exactamente con los
    /// del original, se aborta y no se toca nada.</item>
    /// <item><b>La sustitución es atómica.</b> Se escribe un temporal en la misma
    /// carpeta y se reemplaza; un corte de luz a mitad no deja un sidecar truncado.</item>
    /// </list>
    /// </summary>
    internal static class XmpSidecar
    {
        private const string XmpNamespace = "http://ns.adobe.com/xap/1.0/";
        private const string TiffNamespace = "http://ns.adobe.com/tiff/1.0/";
        private const string RdfNamespace = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";

        /// <summary>Los atributos que buscamos están en la cabecera del documento.</summary>
        private const int FastReadBytes = 16 * 1024;

        private const string RatingName = "Rating";
        private const string LabelName = "Label";
        private const string OrientationName = "Orientation";

        /// <summary>Orientación guardada en el sidecar, o 0 si no hay ninguna.</summary>
        public static int ReadOrientation(string imagePath)
        {
            try
            {
                string sidecar = FindExisting(imagePath);
                if (sidecar == null) return 0;

                string head = ReadHead(sidecar, FastReadBytes);
                if (head == null) return 0;

                int at = head.IndexOf("tiff:Orientation=\"", StringComparison.Ordinal);
                if (at < 0) return 0;

                int start = at + "tiff:Orientation=\"".Length;
                int end = head.IndexOf('"', start);
                if (end <= start) return 0;

                return int.TryParse(head.Substring(start, end - start), NumberStyles.Integer,
                                    CultureInfo.InvariantCulture, out int value) && value >= 1 && value <= 8
                    ? value : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>
        /// Identifica la versión del sidecar sin leerlo. Entra en la clave de la
        /// caché de miniaturas: si el sidecar cambia —por girar, calificar o revelar—
        /// la miniatura se regenera sola.
        /// </summary>
        public static string GetSignature(string imagePath)
        {
            try
            {
                string sidecar = FindExisting(imagePath);
                if (sidecar == null) return string.Empty;

                var info = new FileInfo(sidecar);
                return string.Format(CultureInfo.InvariantCulture, "{0}:{1}",
                                     info.Length, info.LastWriteTimeUtc.Ticks);
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        // ================================================================ rutas

        /// <summary>
        /// Sidecar existente, o null.
        ///
        /// Se prueban las dos convenciones: la de Adobe para negativos
        /// (<c>IMG_0001.xmp</c>, sustituyendo la extensión) y la de extensión añadida
        /// (<c>IMG_0001.jpg.xmp</c>), que evita que un JPEG y un RAW con el mismo
        /// nombre se pisen el sidecar.
        /// </summary>
        public static string FindExisting(string imagePath)
        {
            try
            {
                string replaced = Path.ChangeExtension(imagePath, ".xmp");
                if (File.Exists(replaced)) return replaced;

                string appended = imagePath + ".xmp";
                if (File.Exists(appended)) return appended;
            }
            catch (ArgumentException) { }
            return null;
        }

        /// <summary>Dónde escribir si aún no hay sidecar.</summary>
        public static string ResolveWritePath(string imagePath, bool isRaw)
        {
            string existing = FindExisting(imagePath);
            if (existing != null) return existing;

            // Para los RAW se respeta la convención de Adobe, que es la que leerán
            // Bridge y Camera Raw. Para el resto se añade la extensión y así no hay
            // colisión posible dentro de una misma carpeta.
            return isRaw ? Path.ChangeExtension(imagePath, ".xmp") : imagePath + ".xmp";
        }

        // ================================================================ lectura

        public static bool TryRead(string imagePath, out int rating, out int label)
        {
            rating = Ratings.None;
            label = ColorLabels.None;

            string sidecar = FindExisting(imagePath);
            return sidecar != null && TryReadFile(sidecar, out rating, out label);
        }

        public static bool TryReadFile(string sidecarPath, out int rating, out int label)
        {
            rating = Ratings.None;
            label = ColorLabels.None;

            try
            {
                string head = ReadHead(sidecarPath, FastReadBytes);
                if (head == null) return false;

                rating = Ratings.Clamp(ParseInteger(FindProperty(head, RatingName)));
                label = ColorLabels.FromXmp(FindProperty(head, LabelName));
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (Exception ex)
            {
                Log.Error("XmpSidecar.TryReadFile", ex);
                return false;
            }
        }

        /// <summary>Lee un XMP ya extraído de dentro de un fichero de imagen.</summary>
        public static void ReadFromPacket(string packet, out int rating, out int label)
        {
            rating = Ratings.None;
            label = ColorLabels.None;
            if (string.IsNullOrEmpty(packet)) return;

            rating = Ratings.Clamp(ParseInteger(FindProperty(packet, RatingName)));
            label = ColorLabels.FromXmp(FindProperty(packet, LabelName));
        }

        private static string ReadHead(string path, int maxBytes)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int count = (int)Math.Min(maxBytes, stream.Length);
                if (count <= 0) return null;

                byte[] buffer = new byte[count];
                int read = 0;
                while (read < count)
                {
                    int step = stream.Read(buffer, read, count - read);
                    if (step <= 0) break;
                    read += step;
                }
                return Encoding.UTF8.GetString(buffer, 0, read);
            }
        }

        /// <summary>
        /// Busca la propiedad en sus dos formas posibles: como atributo
        /// <c>xmp:Rating="4"</c> —lo que escribe Adobe— o como elemento
        /// <c>&lt;xmp:Rating&gt;4&lt;/xmp:Rating&gt;</c>, que el estándar también admite.
        /// </summary>
        private static string FindProperty(string text, string name)
        {
            string attribute = "xmp:" + name + "=\"";
            int at = text.IndexOf(attribute, StringComparison.Ordinal);
            if (at >= 0)
            {
                int start = at + attribute.Length;
                int end = text.IndexOf('"', start);
                if (end > start) return text.Substring(start, end - start);
                if (end == start) return string.Empty;
            }

            string open = "<xmp:" + name + ">";
            at = text.IndexOf(open, StringComparison.Ordinal);
            if (at >= 0)
            {
                int start = at + open.Length;
                int end = text.IndexOf("</xmp:" + name + ">", start, StringComparison.Ordinal);
                if (end > start) return text.Substring(start, end - start).Trim();
            }

            return null;
        }

        private static int ParseInteger(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                ? value : 0;
        }

        // ================================================================ escritura

        /// <summary>
        /// Guarda calificación y etiqueta. Devuelve false y deja el fichero intacto
        /// ante cualquier duda.
        /// </summary>
        /// <summary>Una propiedad del sidecar, con su espacio de nombres.</summary>
        internal readonly struct XmpProperty
        {
            public readonly string NamespaceUri;
            public readonly string Prefix;
            public readonly string Name;
            /// <summary>Nulo borra la propiedad.</summary>
            public readonly string Value;

            public XmpProperty(string namespaceUri, string prefix, string name, string value)
            {
                NamespaceUri = namespaceUri;
                Prefix = prefix;
                Name = name;
                Value = value;
            }

            public static XmpProperty Xmp(string name, string value)
                => new XmpProperty(XmpNamespace, "xmp", name, value);

            public static XmpProperty Tiff(string name, string value)
                => new XmpProperty(TiffNamespace, "tiff", name, value);
        }

        /// <summary>
        /// Guarda calificación y etiqueta. Devuelve false y deja el fichero intacto
        /// ante cualquier duda.
        /// </summary>
        public static bool Write(string imagePath, bool isRaw, int rating, int label,
                                 LabelNaming naming, out string error)
        {
            rating = Ratings.Clamp(rating);

            return Write(imagePath, isRaw, out error,
                XmpProperty.Xmp(RatingName, rating.ToString(CultureInfo.InvariantCulture)),
                XmpProperty.Xmp(LabelName, ColorLabels.IsValid(label) ? ColorLabels.ToXmp(label, naming) : null));
        }

        /// <summary>
        /// Guarda la orientación en el sidecar, que es donde la esperan Camera Raw y
        /// Bridge para los negativos: el RAW no se toca nunca.
        /// </summary>
        public static bool WriteOrientation(string imagePath, bool isRaw, int orientation, out string error)
        {
            return Write(imagePath, isRaw, out error,
                XmpProperty.Tiff(OrientationName, orientation.ToString(CultureInfo.InvariantCulture)));
        }

        /// <summary>
        /// Escribe las propiedades indicadas y no toca ninguna otra. Si el sidecar no
        /// existe, lo crea; si existe pero no se puede interpretar, se rinde.
        /// </summary>
        public static bool Write(string imagePath, bool isRaw, out string error, params XmpProperty[] properties)
        {
            error = null;

            try
            {
                string target = ResolveWritePath(imagePath, isRaw);
                return File.Exists(target)
                    ? UpdateExisting(target, properties, out error)
                    : CreateNew(target, properties, out error);
            }
            catch (Exception ex)
            {
                Log.Error("XmpSidecar.Write", ex);
                error = ex.Message;
                return false;
            }
        }

        private static bool CreateNew(string path, XmpProperty[] properties, out string error)
        {
            var text = new StringBuilder(512);
            text.AppendLine("<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>");
            text.AppendLine("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\" x:xmptk=\"SilverSurfer 1.0\">");
            text.AppendLine(" <rdf:RDF xmlns:rdf=\"" + RdfNamespace + "\">");
            text.Append("  <rdf:Description rdf:about=\"\"");
            text.Append(" xmlns:xmp=\"").Append(XmpNamespace).Append('"');
            text.Append(" xmlns:tiff=\"").Append(TiffNamespace).Append('"');

            foreach (XmpProperty property in properties)
            {
                if (property.Value == null) continue;
                text.Append(' ').Append(property.Prefix).Append(':').Append(property.Name)
                    .Append("=\"").Append(property.Value).Append('"');
            }

            text.AppendLine("/>");
            text.AppendLine(" </rdf:RDF>");
            text.AppendLine("</x:xmpmeta>");
            text.AppendLine("<?xpacket end=\"w\"?>");

            return WriteAtomically(path, text.ToString(), new UTF8Encoding(false), out error);
        }

        private static bool UpdateExisting(string path, XmpProperty[] properties, out string error)
        {
            error = null;

            string original = File.ReadAllText(path, Encoding.UTF8);

            var document = new XmlDocument { PreserveWhitespace = true };
            try
            {
                document.LoadXml(original);
            }
            catch (XmlException ex)
            {
                // Sidecar ilegible: antes no tener estrellas que romper un revelado.
                error = $"El archivo .xmp no se puede interpretar y no se ha tocado:\n{ex.Message}";
                Log.Warn("XmpSidecar: XML no válido en " + path);
                return false;
            }

            Fingerprint before = Fingerprint.Of(document, properties);

            XmlElement description = FindDescription(document);
            if (description == null)
            {
                error = "El archivo .xmp no contiene un bloque rdf:Description.";
                return false;
            }

            foreach (XmpProperty property in properties)
                SetProperty(document, description, property);

            string updated = Serialize(document, original);

            // Última comprobación: lo que se va a escribir debe conservar todo lo
            // ajeno a las propiedades tocadas. Si no cuadra, no se escribe.
            var verification = new XmlDocument { PreserveWhitespace = true };
            try
            {
                verification.LoadXml(updated);
            }
            catch (XmlException)
            {
                error = "La comprobación posterior falló; no se ha modificado el archivo.";
                return false;
            }

            Fingerprint after = Fingerprint.Of(verification, properties);
            if (!before.Equals(after))
            {
                error = $"La comprobación de integridad no cuadra ({before} → {after}); " +
                        "no se ha modificado el archivo.";
                Log.Warn("XmpSidecar: integridad no verificada en " + path);
                return false;
            }

            return WriteAtomically(path, updated, DetectEncoding(original), out error);
        }

        /// <summary>
        /// Recuento de todo lo que <b>no</b> somos nosotros. Es la red que protege
        /// los ajustes de revelado: si al reescribir se hubiera perdido un solo
        /// atributo <c>crs:</c>, este número cambia y la escritura se cancela.
        /// </summary>
        private readonly struct Fingerprint : IEquatable<Fingerprint>
        {
            private readonly int _elements;
            private readonly int _attributes;

            private Fingerprint(int elements, int attributes)
            {
                _elements = elements;
                _attributes = attributes;
            }

            public static Fingerprint Of(XmlDocument document, XmpProperty[] properties)
            {
                int elements = 0, attributes = 0;
                Walk(document.DocumentElement, properties, ref elements, ref attributes);
                return new Fingerprint(elements, attributes);
            }

            private static void Walk(XmlNode node, XmpProperty[] properties,
                                     ref int elements, ref int attributes)
            {
                if (!(node is XmlElement element)) return;

                if (!IsOurs(properties, element.NamespaceURI, element.LocalName)) elements++;

                foreach (XmlAttribute attribute in element.Attributes)
                {
                    if (attribute.Prefix == "xmlns" || attribute.Name == "xmlns") continue;
                    if (IsOurs(properties, attribute.NamespaceURI, attribute.LocalName)) continue;
                    attributes++;
                }

                foreach (XmlNode child in element.ChildNodes)
                    Walk(child, properties, ref elements, ref attributes);
            }

            /// <summary>Sólo se excluyen del recuento las propiedades que se van a tocar.</summary>
            private static bool IsOurs(XmpProperty[] properties, string namespaceUri, string localName)
            {
                foreach (XmpProperty property in properties)
                    if (property.NamespaceUri == namespaceUri && property.Name == localName) return true;
                return false;
            }

            public bool Equals(Fingerprint other)
                => _elements == other._elements && _attributes == other._attributes;

            public override bool Equals(object obj) => obj is Fingerprint other && Equals(other);
            public override int GetHashCode() => _elements * 397 ^ _attributes;
            public override string ToString() => $"{_elements} elementos / {_attributes} atributos";
        }

        /// <summary>El bloque que ya lleva nuestras propiedades; si no, el primero.</summary>
        private static XmlElement FindDescription(XmlDocument document)
        {
            XmlNodeList descriptions = document.GetElementsByTagName("Description", RdfNamespace);
            if (descriptions.Count == 0) return null;

            foreach (XmlNode node in descriptions)
            {
                if (!(node is XmlElement element)) continue;
                if (element.HasAttribute(RatingName, XmpNamespace) ||
                    element.HasAttribute(LabelName, XmpNamespace))
                    return element;
            }
            return descriptions[0] as XmlElement;
        }

        /// <summary>
        /// Fija la propiedad como atributo y elimina la variante en forma de
        /// elemento, para que no queden dos verdades en el mismo fichero.
        /// Un <paramref name="value"/> nulo borra la propiedad.
        /// </summary>
        private static void SetProperty(XmlDocument document, XmlElement description, XmpProperty property)
        {
            string name = property.Name;
            string value = property.Value;

            foreach (XmlNode node in document.GetElementsByTagName(name, property.NamespaceUri))
            {
                if (node is XmlElement element && element.ParentNode != null)
                    element.ParentNode.RemoveChild(element);
            }

            if (value == null)
            {
                description.RemoveAttribute(name, property.NamespaceUri);
                return;
            }

            // Se crea con prefijo explícito: si no, el serializador inventa uno
            // (d1p1:Rating) y Adobe deja de reconocerlo.
            XmlAttribute attribute = document.CreateAttribute(property.Prefix, name, property.NamespaceUri);
            attribute.Value = value;
            description.Attributes.SetNamedItem(attribute);
        }

        private static string Serialize(XmlDocument document, string original)
        {
            var settings = new XmlWriterSettings
            {
                Indent = false,
                OmitXmlDeclaration = !original.TrimStart().StartsWith("<?xml", StringComparison.OrdinalIgnoreCase),
                Encoding = new UTF8Encoding(false),
                NewLineHandling = NewLineHandling.None
            };

            var buffer = new StringBuilder(original.Length + 128);
            using (XmlWriter writer = XmlWriter.Create(buffer, settings))
                document.Save(writer);

            return buffer.ToString();
        }

        private static Encoding DetectEncoding(string original)
            => new UTF8Encoding(original.Length > 0 && original[0] == '﻿');

        /// <summary>
        /// Temporal en la misma carpeta y sustitución atómica. Escribir directamente
        /// sobre el destino dejaría el sidecar a medias si algo falla, y con él el
        /// revelado entero.
        /// </summary>
        private static bool WriteAtomically(string path, string contents, Encoding encoding, out string error)
        {
            error = null;
            string temporary = path + ".SilverSurfer.tmp";

            try
            {
                string folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder)) Directory.CreateDirectory(folder);

                File.WriteAllText(temporary, contents, encoding);

                if (File.Exists(path)) File.Replace(temporary, path, null, ignoreMetadataErrors: true);
                else File.Move(temporary, path);

                return true;
            }
            catch (Exception ex)
            {
                Log.Error("XmpSidecar.WriteAtomically", ex);
                error = ex.Message;

                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception) { }

                return false;
            }
        }
    }
}
