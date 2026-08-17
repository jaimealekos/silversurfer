using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace SilverSurfer.Core
{
    /// <summary>
    /// Ajustes de la aplicacion, respaldados por un <c>.ini</c> de texto plano en
    /// <c>%APPDATA%\SilverSurfer</c>. Sin registro de Windows y sin serializadores:
    /// el fichero se puede leer, editar y borrar a mano.
    ///
    /// Nota de capa: aqui no entra <c>System.Drawing</c>. La geometria de la ventana
    /// se guarda como enteros sueltos para que <c>Core</c> siga sin saber que existe
    /// una interfaz grafica.
    /// </summary>
    internal sealed class Settings
    {
        public const int MinThumbnailSize = 96;
        public const int MaxThumbnailSize = 512;

        /// <summary>
        /// Versión del formato de ajustes.
        ///
        /// Sirve para que un cambio de valor por omisión llegue a quien ya tiene un
        /// fichero guardado. Sin esto habría que adivinar si un 340 es una medida
        /// deliberada del usuario o el antiguo valor por defecto — y adivinar en los
        /// ajustes de otro es cómo se pierden sus preferencias.
        /// </summary>
        private const int CurrentVersion = 3;

        private const string SectionGeneral = "General";
        private const string SectionWindow = "Window";
        private const string SectionLayout = "Layout";
        private const string SectionView = "View";
        private const string SectionCache = "Cache";
        private const string EditorPrefix = "Editor";

        // ---------------------------------------------------------------- estado

        public string LastFolder { get; set; } = string.Empty;

        public int WindowX { get; set; } = -1;
        public int WindowY { get; set; } = -1;
        public int WindowWidth { get; set; } = 1600;
        public int WindowHeight { get; set; } = 920;
        public bool WindowMaximized { get; set; }

        public int TreeWidth { get; set; } = 230;

        /// <summary>
        /// Ancho del panel de vista previa, en píxeles físicos.
        ///
        /// Cero significa <b>la mitad</b>: la vista previa ocupa lo mismo que la
        /// rejilla y lo sigue haciendo al cambiar el tamaño de la ventana. En cuanto
        /// el usuario arrastra el divisor se guarda su medida y el reparto deja de
        /// ser automático.
        /// </summary>
        public int SidePanelWidth { get; set; }
        public bool ShowSidePanel { get; set; } = true;
        public bool ShowFolderTree { get; set; } = true;
        public bool ShowFileNames { get; set; } = true;

        /// <summary>
        /// El panel de metadatos completo empieza plegado: para el vistazo habitual
        /// está el globo emergente, y desplegarlo es la excepción, no la norma.
        /// </summary>
        public bool ShowMetadataPanel { get; set; }

        /// <summary>Reparto vertical de la columna izquierda: porcentaje que ocupan los metadatos.</summary>
        public int MetadataSplitPercent { get; set; } = 42;

        /// <summary>Dialecto con el que se escribe <c>xmp:Label</c>.</summary>
        public LabelNaming LabelNaming { get; set; } = LabelNaming.BridgeSpanish;

        public int ThumbnailSize { get; set; } = 180;
        public SortField SortField { get; set; } = SortField.Name;
        public bool SortAscending { get; set; } = true;

        /// <summary>Techo de la cache de miniaturas en RAM.</summary>
        public int MemoryBudgetMB { get; set; } = 160;
        /// <summary>Techo orientativo de la cache en disco; 0 = sin limite.</summary>
        public int DiskCacheLimitMB { get; set; } = 2048;
        /// <summary>
        /// Gestionar color en la previa grande. Cuesta unos milisegundos y evita que
        /// un JPEG en Adobe RGB se vea sobresaturado. Las miniaturas nunca lo hacen.
        /// </summary>
        public bool ColorManagePreview { get; set; } = true;

        /// <summary>
        /// Aplicar los ajustes de revelado del sidecar <c>.xmp</c> a miniaturas y
        /// vista previa. Ver <c>Formats.DevelopSettings</c> para lo que se reproduce
        /// y lo que no.
        /// </summary>
        public bool ApplyDevelopSettings { get; set; } = true;

        /// <summary>
        /// Revelar el negativo con el descodificador RAW de Windows para poder
        /// aplicarle el balance de blancos del sidecar. Es lo único que reproduce la
        /// temperatura de color fielmente, y cuesta entre medio segundo y dos por
        /// foto; sólo afecta a la vista grande, nunca a las miniaturas.
        /// </summary>
        public bool DevelopRawWithCodec { get; set; } = true;

        /// <summary>
        /// Diseño gráfico en vigor, por índice en la lista de presets. Se lee antes de
        /// crear ninguna ventana: el aspecto de las barras nativas se decide al nacer.
        /// </summary>
        public int ThemeIndex { get; set; }

        public List<ExternalEditor> Editors { get; } = new List<ExternalEditor>();
        public int DefaultEditorIndex { get; set; }

        /// <summary>Editor activo, o null si no hay ninguno configurado.</summary>
        public ExternalEditor DefaultEditor
        {
            get
            {
                if (Editors.Count == 0) return null;
                int i = DefaultEditorIndex;
                if (i < 0 || i >= Editors.Count) i = 0;
                return Editors[i];
            }
        }

        // ---------------------------------------------------------------- carga

        public static Settings Load()
        {
            var settings = new Settings();
            try
            {
                IniFile ini = IniFile.Load(AppPaths.SettingsFile);
                settings.ReadFrom(ini);
            }
            catch (Exception ex)
            {
                Log.Error("Settings.Load", ex);
            }

            if (settings.Editors.Count == 0) settings.SeedDefaultEditors();
            settings.Clamp();
            return settings;
        }

        private void ReadFrom(IniFile ini)
        {
            int version = ini.GetInt(SectionGeneral, "Version", 1);

            LastFolder = ini.Get(SectionGeneral, "LastFolder", LastFolder);

            WindowX = ini.GetInt(SectionWindow, "X", WindowX);
            WindowY = ini.GetInt(SectionWindow, "Y", WindowY);
            WindowWidth = ini.GetInt(SectionWindow, "Width", WindowWidth);
            WindowHeight = ini.GetInt(SectionWindow, "Height", WindowHeight);
            WindowMaximized = ini.GetBool(SectionWindow, "Maximized", WindowMaximized);

            TreeWidth = ini.GetInt(SectionLayout, "TreeWidth", TreeWidth);
            SidePanelWidth = ini.GetInt(SectionLayout, "SidePanelWidth", SidePanelWidth);
            MetadataSplitPercent = ini.GetInt(SectionLayout, "MetadataSplitPercent", MetadataSplitPercent);
            ShowSidePanel = ini.GetBool(SectionLayout, "ShowSidePanel", ShowSidePanel);
            ShowFolderTree = ini.GetBool(SectionLayout, "ShowFolderTree", ShowFolderTree);
            ShowFileNames = ini.GetBool(SectionLayout, "ShowFileNames", ShowFileNames);
            ShowMetadataPanel = ini.GetBool(SectionLayout, "ShowMetadataPanel", ShowMetadataPanel);

            ThumbnailSize = ini.GetInt(SectionView, "ThumbnailSize", ThumbnailSize);
            SortField = (SortField)ini.GetInt(SectionView, "SortField", (int)SortField);
            SortAscending = ini.GetBool(SectionView, "SortAscending", SortAscending);
            LabelNaming = (LabelNaming)ini.GetInt(SectionView, "LabelNaming", (int)LabelNaming);
            ThemeIndex = ini.GetInt(SectionView, "Theme", ThemeIndex);

            MemoryBudgetMB = ini.GetInt(SectionCache, "MemoryBudgetMB", MemoryBudgetMB);
            DiskCacheLimitMB = ini.GetInt(SectionCache, "DiskLimitMB", DiskCacheLimitMB);
            ColorManagePreview = ini.GetBool(SectionCache, "ColorManagePreview", ColorManagePreview);
            ApplyDevelopSettings = ini.GetBool(SectionView, "ApplyDevelopSettings", ApplyDevelopSettings);
            DevelopRawWithCodec = ini.GetBool(SectionView, "DevelopRawWithCodec", DevelopRawWithCodec);

            DefaultEditorIndex = ini.GetInt(SectionGeneral, "DefaultEditor", 0);

            for (int i = 1; ; i++)
            {
                string section = EditorPrefix + i.ToString(CultureInfo.InvariantCulture);
                if (!ini.HasSection(section)) break;

                string path = ini.Get(section, "Path", string.Empty);
                if (string.IsNullOrEmpty(path)) continue;

                Editors.Add(new ExternalEditor(
                    ini.Get(section, "Name", string.Empty),
                    path,
                    ini.Get(section, "Args", string.Empty)));
            }

            Migrate(version);
        }

        /// <summary>
        /// Ajustes que deben recalcularse al actualizar. Sólo se tocan los que el
        /// cambio afecta; el resto de preferencias del usuario se respetan.
        /// </summary>
        private void Migrate(int version)
        {
            if (version < 3)
            {
                // La vista previa pasa a ocupar lo mismo que la rejilla: se anula el
                // ancho guardado para que el reparto vuelva a ser automático.
                SidePanelWidth = 0;

                // Con la previa a la mitad, una ventana pequeña dejaría la rejilla en
                // dos columnas. Se agranda sólo si se queda corta: quien la tuviera
                // más grande la conserva.
                WindowWidth = Math.Max(WindowWidth, 1600);
                WindowHeight = Math.Max(WindowHeight, 920);
            }
        }

        /// <summary>Primera ejecucion: si hay Photoshop instalado, se configura solo.</summary>
        private void SeedDefaultEditors()
        {
            try
            {
                ExternalEditor photoshop = EditorDiscovery.FindPhotoshop();
                if (photoshop != null) Editors.Add(photoshop);
            }
            catch (Exception ex)
            {
                Log.Error("Settings.SeedDefaultEditors", ex);
            }
        }

        // ---------------------------------------------------------------- guardado

        public void Save()
        {
            try
            {
                Clamp();
                var ini = new IniFile();

                ini.Set(SectionGeneral, "Version", CurrentVersion);
                ini.Set(SectionGeneral, "LastFolder", LastFolder ?? string.Empty);
                ini.Set(SectionGeneral, "DefaultEditor", DefaultEditorIndex);

                ini.Set(SectionWindow, "X", WindowX);
                ini.Set(SectionWindow, "Y", WindowY);
                ini.Set(SectionWindow, "Width", WindowWidth);
                ini.Set(SectionWindow, "Height", WindowHeight);
                ini.Set(SectionWindow, "Maximized", WindowMaximized);

                ini.Set(SectionLayout, "TreeWidth", TreeWidth);
                ini.Set(SectionLayout, "SidePanelWidth", SidePanelWidth);
                ini.Set(SectionLayout, "MetadataSplitPercent", MetadataSplitPercent);
                ini.Set(SectionLayout, "ShowSidePanel", ShowSidePanel);
                ini.Set(SectionLayout, "ShowFolderTree", ShowFolderTree);
                ini.Set(SectionLayout, "ShowFileNames", ShowFileNames);
                ini.Set(SectionLayout, "ShowMetadataPanel", ShowMetadataPanel);

                ini.Set(SectionView, "ThumbnailSize", ThumbnailSize);
                ini.Set(SectionView, "SortField", (int)SortField);
                ini.Set(SectionView, "SortAscending", SortAscending);
                ini.Set(SectionView, "LabelNaming", (int)LabelNaming);
                ini.Set(SectionView, "Theme", ThemeIndex);

                ini.Set(SectionCache, "MemoryBudgetMB", MemoryBudgetMB);
                ini.Set(SectionCache, "DiskLimitMB", DiskCacheLimitMB);
                ini.Set(SectionCache, "ColorManagePreview", ColorManagePreview);
                ini.Set(SectionView, "ApplyDevelopSettings", ApplyDevelopSettings);
                ini.Set(SectionView, "DevelopRawWithCodec", DevelopRawWithCodec);

                for (int i = 0; i < Editors.Count; i++)
                {
                    string section = EditorPrefix + (i + 1).ToString(CultureInfo.InvariantCulture);
                    ini.Set(section, "Name", Editors[i].Name);
                    ini.Set(section, "Path", Editors[i].ExecutablePath);
                    ini.Set(section, "Args", Editors[i].ArgumentTemplate);
                }

                ini.Save(AppPaths.SettingsFile);
            }
            catch (Exception ex)
            {
                Log.Error("Settings.Save", ex);
            }
        }

        /// <summary>Encierra los valores en rangos sensatos: un .ini editado a mano puede traer cualquier cosa.</summary>
        private void Clamp()
        {
            ThumbnailSize = Clamp(ThumbnailSize, MinThumbnailSize, MaxThumbnailSize);
            TreeWidth = Clamp(TreeWidth, 140, 700);
            // El cero es la señal de «aún sin calcular»; no se toca.
            if (SidePanelWidth > 0) SidePanelWidth = Clamp(SidePanelWidth, 240, 1600);
            MetadataSplitPercent = Clamp(MetadataSplitPercent, 20, 80);
            WindowWidth = Clamp(WindowWidth, 900, 20000);
            WindowHeight = Clamp(WindowHeight, 560, 20000);
            MemoryBudgetMB = Clamp(MemoryBudgetMB, 48, 2048);
            DiskCacheLimitMB = Clamp(DiskCacheLimitMB, 0, 262144);

            // El límite superior lo pone la capa de interfaz, que es quien conoce los
            // diseños; aquí basta con que no llegue un negativo.
            if (ThemeIndex < 0) ThemeIndex = 0;

            if (!Enum.IsDefined(typeof(SortField), SortField)) SortField = SortField.Name;
            if (!Enum.IsDefined(typeof(LabelNaming), LabelNaming)) LabelNaming = LabelNaming.BridgeSpanish;
            if (DefaultEditorIndex < 0 || DefaultEditorIndex >= Editors.Count) DefaultEditorIndex = 0;

            if (!string.IsNullOrEmpty(LastFolder))
            {
                try { if (!Directory.Exists(LastFolder)) LastFolder = string.Empty; }
                catch (Exception) { LastFolder = string.Empty; }
            }
        }

        private static int Clamp(int value, int min, int max)
            => value < min ? min : (value > max ? max : value);
    }
}
