using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SilverSurfer.Core
{
    /// <summary>
    /// Lector/escritor de .ini que conserva el orden de secciones y claves.
    /// Noventa lineas en vez de una dependencia de serializacion: el fichero de
    /// ajustes es legible y editable a mano, que es exactamente lo que se quiere.
    /// </summary>
    internal sealed class IniFile
    {
        private readonly List<string> _sectionOrder = new List<string>();
        private readonly Dictionary<string, Section> _sections =
            new Dictionary<string, Section>(StringComparer.OrdinalIgnoreCase);

        private sealed class Section
        {
            public readonly List<string> Order = new List<string>();
            public readonly Dictionary<string, string> Values =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        // ---------------------------------------------------------------- lectura

        public static IniFile Load(string path)
        {
            IniFile ini = new IniFile();
            if (!File.Exists(path)) return ini;

            try
            {
                string current = string.Empty;
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;

                    if (line[0] == '[' && line[line.Length - 1] == ']')
                    {
                        current = line.Substring(1, line.Length - 2).Trim();
                        ini.EnsureSection(current);
                        continue;
                    }

                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    ini.Set(current, line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim());
                }
            }
            catch (Exception ex)
            {
                Log.Error("IniFile.Load", ex);
            }
            return ini;
        }

        public bool TryGet(string section, string key, out string value)
        {
            value = null;
            return _sections.TryGetValue(section ?? string.Empty, out Section s)
                && s.Values.TryGetValue(key, out value);
        }

        public string Get(string section, string key, string fallback)
            => TryGet(section, key, out string v) ? v : fallback;

        public int GetInt(string section, string key, int fallback)
        {
            return TryGet(section, key, out string v)
                && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
                ? n : fallback;
        }

        public bool GetBool(string section, string key, bool fallback)
            => GetInt(section, key, fallback ? 1 : 0) != 0;

        public bool HasSection(string section)
            => _sections.ContainsKey(section ?? string.Empty);

        public IList<string> SectionNames => _sectionOrder;

        // ---------------------------------------------------------------- escritura

        public void Set(string section, string key, string value)
        {
            Section s = EnsureSection(section ?? string.Empty);
            if (!s.Values.ContainsKey(key)) s.Order.Add(key);
            s.Values[key] = value ?? string.Empty;
        }

        public void Set(string section, string key, int value)
            => Set(section, key, value.ToString(CultureInfo.InvariantCulture));

        public void Set(string section, string key, bool value)
            => Set(section, key, value ? "1" : "0");

        public void Save(string path)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                StringBuilder sb = new StringBuilder(1024);
                foreach (string name in _sectionOrder)
                {
                    Section s = _sections[name];
                    if (name.Length > 0) sb.Append('[').Append(name).Append(']').AppendLine();
                    foreach (string key in s.Order)
                        sb.Append(key).Append('=').Append(s.Values[key]).AppendLine();
                    sb.AppendLine();
                }
                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Log.Error("IniFile.Save", ex);
            }
        }

        private Section EnsureSection(string name)
        {
            if (!_sections.TryGetValue(name, out Section s))
            {
                s = new Section();
                _sections.Add(name, s);
                _sectionOrder.Add(name);
            }
            return s;
        }
    }
}
