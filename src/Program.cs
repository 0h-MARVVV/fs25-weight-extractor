// FS25 Weight Extractor, by MARVVV
//
// Farming Simulator 25 keeps the terrain paint of a savegame in terrain.lod.type.cache, not in weight PNGs.
// This turns that file back into the map's *_weight.png files (8-bit greyscale, one per terrain layer).
//
// File format (little-endian): magic 66 AC DC 10, uint32 version (1), uint32 size, then size x size texels of
// 2 bytes each, rows from the top. Byte 0 is the painted layer: its index, from 0, in <Layer> order inside the
// map i3d's <Layers>. Byte 1 is not paint and is ignored: it names the ground overlay drawn on top (255 = none;
// for field ground such as cultivated or sown it is an index into the i3d's <OverlayLayer> list). The same format
// is used by the map's own <map>.i3d.terrain.lod.type.cache.
//
// Builds with the C# compiler that ships with Windows (.NET Framework 4.5 or later), see build.bat.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("FS25 Weight Extractor")]
[assembly: System.Reflection.AssemblyDescription("Turns the terrain paint of a Farming Simulator 25 savegame back into weight files")]
[assembly: System.Reflection.AssemblyProduct("FS25 Weight Extractor")]
[assembly: System.Reflection.AssemblyCompany("MARVVV")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]

namespace WeightExtractor
{
    public class Layer
    {
        public string Name;
        public string FileName;     // output file name, e.g. asphalt01_weight.png
        public string SourceRef;    // the weight file as the i3d names it (may be null)
        public long Texels;
    }

    public class Options
    {
        public string Source;       // a savegame folder or a *.lod.type.cache file
        public string I3dPath;      // the map i3d (optional); "zip|entry" for a zipped mod
        public string OutDir;
        public bool CopyHeightMap;
        public bool MatchMapSize = true;
    }

    public class ExtractError : Exception
    {
        public ExtractError(string message) : base(message) { }
    }

    public static class Core
    {
        public const string Version = "1.0";
        public const uint Magic = 0x10DCAC66;

        // ------------------------------------------------------------------------------------------ small helpers

        static readonly uint[] CrcTable = MakeCrcTable();

        static uint[] MakeCrcTable()
        {
            uint[] t = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[n] = c;
            }
            return t;
        }

        static uint Crc(uint crc, byte[] data, int offset, int count)
        {
            for (int i = offset; i < offset + count; i++) crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return crc;
        }

        static void WriteBE(Stream s, uint v)
        {
            s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v);
        }

        static void WriteChunk(Stream s, string type, byte[] data, int count)
        {
            byte[] t = Encoding.ASCII.GetBytes(type);
            WriteBE(s, (uint)count);
            s.Write(t, 0, 4);
            s.Write(data, 0, count);
            uint crc = Crc(0xFFFFFFFFu, t, 0, 4);
            crc = Crc(crc, data, 0, count);
            WriteBE(s, crc ^ 0xFFFFFFFFu);
        }

        static string Attr(string tag, string name)
        {
            Match m = Regex.Match(tag, "\\s" + name + "\\s*=\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        // ------------------------------------------------------------------------------------------------ the cache

        /// <summary>Reads a terrain.lod.type.cache. Returns the layer index of every texel.</summary>
        public static byte[] ReadCache(string path, out int size)
        {
            byte[] raw;
            try { raw = File.ReadAllBytes(path); }
            catch (Exception e) { throw new ExtractError("Cannot read " + path + ": " + e.Message); }
            if (raw.Length < 12 || BitConverter.ToUInt32(raw, 0) != Magic)
                throw new ExtractError(Path.GetFileName(path) + " is not a terrain.lod.type.cache (wrong first bytes).");
            uint version = BitConverter.ToUInt32(raw, 4);
            long n = BitConverter.ToUInt32(raw, 8);
            if (version != 1 || n < 1 || n > 16384 || raw.Length != 12 + n * n * 2)
                throw new ExtractError(Path.GetFileName(path) + " has a layout this tool does not know (version " + version +
                    ", size " + n + ", " + raw.Length + " bytes). Nothing was written.");
            size = (int)n;
            byte[] idx = new byte[size * size];
            for (int i = 0, p = 12; i < idx.Length; i++, p += 2) idx[i] = raw[p];
            return idx;
        }

        // ------------------------------------------------------------------------------------------------- the map

        /// <summary>Opens a file of the map: a normal path, or "zipfile|entry" for a mod that is still zipped.</summary>
        public static Stream OpenRef(string reference)
        {
            int bar = reference.IndexOf('|');
            if (bar < 0) return File.OpenRead(reference);
            ZipArchive zip = ZipFile.OpenRead(reference.Substring(0, bar));
            string want = reference.Substring(bar + 1).Replace('\\', '/');
            foreach (ZipArchiveEntry e in zip.Entries)
            {
                if (string.Equals(e.FullName.Replace('\\', '/'), want, StringComparison.OrdinalIgnoreCase))
                {
                    MemoryStream ms = new MemoryStream();
                    using (Stream s = e.Open()) s.CopyTo(ms);
                    zip.Dispose();
                    ms.Position = 0;
                    return ms;
                }
            }
            zip.Dispose();
            throw new FileNotFoundException(want + " is not in " + reference.Substring(0, bar));
        }

        static string Sibling(string reference, string relative)
        {
            relative = relative.Replace('\\', '/');
            int bar = reference.IndexOf('|');
            if (bar < 0) return Path.Combine(Path.GetDirectoryName(reference), relative);
            string entry = reference.Substring(bar + 1).Replace('\\', '/');
            int slash = entry.LastIndexOf('/');
            return reference.Substring(0, bar) + "|" + (slash < 0 ? relative : entry.Substring(0, slash + 1) + relative);
        }

        /// <summary>The terrain layers of a map i3d, in the order the paint file counts them.</summary>
        public static List<Layer> ReadLayers(string i3dRef)
        {
            string text;
            try
            {
                using (Stream s = OpenRef(i3dRef))
                using (StreamReader r = new StreamReader(s, Encoding.GetEncoding(28591)))
                    text = r.ReadToEnd();
            }
            catch (Exception e) { throw new ExtractError("Cannot read the map i3d: " + e.Message); }
            int a = text.IndexOf("<Layers", StringComparison.Ordinal);
            int b = text.IndexOf("</Layers>", StringComparison.Ordinal);
            if (a < 0 || b < a)
                throw new ExtractError("No terrain <Layers> in " + i3dRef + ". Pick the map's own i3d (the one with the terrain).");
            Dictionary<string, string> files = new Dictionary<string, string>();
            foreach (Match m in Regex.Matches(text, "<File\\s[^>]*>"))
            {
                string id = Attr(m.Value, "fileId"), fn = Attr(m.Value, "filename");
                if (id != null && fn != null) files[id] = fn;
            }
            List<Layer> layers = new List<Layer>();
            HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(text.Substring(a, b - a), "<Layer\\s[^>]*>"))
            {
                Layer l = new Layer();
                l.Name = Attr(m.Value, "name") ?? ("layer" + layers.Count.ToString("000"));
                string wid = Attr(m.Value, "weightMapId");
                if (wid != null && files.ContainsKey(wid)) l.SourceRef = files[wid];
                string fn = l.SourceRef != null ? Path.GetFileName(l.SourceRef.Replace('\\', '/')) : l.Name + "_weight.png";
                if (!fn.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) fn = Path.GetFileNameWithoutExtension(fn) + ".png";
                if (!used.Add(fn)) fn = Path.GetFileNameWithoutExtension(fn) + "_" + layers.Count.ToString("000") + ".png";
                used.Add(fn);
                l.FileName = fn;
                layers.Add(l);
            }
            if (layers.Count == 0) throw new ExtractError("The map i3d lists no terrain layers.");
            return layers;
        }

        /// <summary>Width of a PNG, or 0 when it cannot be read.</summary>
        static int PngWidth(string reference)
        {
            try
            {
                using (Stream s = OpenRef(reference))
                {
                    byte[] h = new byte[24];
                    if (s.Read(h, 0, 24) < 24 || h[1] != 'P' || h[2] != 'N' || h[3] != 'G') return 0;
                    int w = (h[16] << 24) | (h[17] << 16) | (h[18] << 8) | h[19];
                    int hh = (h[20] << 24) | (h[21] << 16) | (h[22] << 8) | h[23];
                    return w == hh ? w : 0;
                }
            }
            catch (Exception) { return 0; }
        }

        /// <summary>Finds the map i3d of a savegame of a mod map (mod folder or zip). Null when it cannot.</summary>
        public static string FindMapI3d(string saveDir, out string why)
        {
            why = null;
            try
            {
                string career = Path.Combine(saveDir, "careerSavegame.xml");
                if (!File.Exists(career)) { why = "no careerSavegame.xml in the folder"; return null; }
                Match m = Regex.Match(File.ReadAllText(career), "<mapId>([^<]*)</mapId>");
                if (!m.Success) { why = "no mapId in careerSavegame.xml"; return null; }
                string mapId = m.Groups[1].Value.Trim();
                int dot = mapId.IndexOf('.');
                if (dot < 0) { why = "'" + mapId + "' is a base game map: pick its i3d in the game's data/maps folder"; return null; }
                string modName = mapId.Substring(0, dot), mapName = mapId.Substring(dot + 1);
                List<string> modDirs = new List<string>();
                DirectoryInfo d = new DirectoryInfo(saveDir);
                for (int up = 0; up < 3 && d != null; up++, d = d.Parent)
                {
                    string settings = Path.Combine(d.FullName, "gameSettings.xml");
                    if (File.Exists(settings))
                    {
                        Match o = Regex.Match(File.ReadAllText(settings), "<modsDirectoryOverride\\s[^>]*>");
                        if (o.Success && Attr(o.Value, "active") == "true" && !string.IsNullOrEmpty(Attr(o.Value, "directory")))
                            modDirs.Add(Attr(o.Value, "directory"));
                    }
                    if (Directory.Exists(Path.Combine(d.FullName, "mods"))) modDirs.Add(Path.Combine(d.FullName, "mods"));
                }
                foreach (string mods in modDirs)
                {
                    string folder = Path.Combine(mods, modName), zip = Path.Combine(mods, modName + ".zip");
                    string root = Directory.Exists(folder) ? Path.Combine(folder, "x") : (File.Exists(zip) ? zip + "|x" : null);
                    if (root == null) continue;
                    string modDesc;
                    using (StreamReader r = new StreamReader(OpenRef(Sibling(root, "modDesc.xml")))) modDesc = r.ReadToEnd();
                    string config = null;
                    foreach (Match mm in Regex.Matches(modDesc, "<map\\s[^>]*>"))
                    {
                        string cfg = Attr(mm.Value, "configFilename");
                        if (cfg == null) continue;
                        if (config == null || string.Equals(Attr(mm.Value, "id"), mapName, StringComparison.OrdinalIgnoreCase)) config = cfg;
                    }
                    if (config == null) { why = "modDesc.xml of " + modName + " names no map"; return null; }
                    string mapXml;
                    using (StreamReader r = new StreamReader(OpenRef(Sibling(root, config)))) mapXml = r.ReadToEnd();
                    Match f = Regex.Match(mapXml, "<filename>\\s*([^<]+?)\\s*</filename>");
                    if (!f.Success) { why = config + " names no i3d"; return null; }
                    return Sibling(root, f.Groups[1].Value);
                }
                why = "the mod " + modName + " was not found in the mods folder";
                return null;
            }
            catch (Exception e) { why = e.Message; return null; }
        }

        // ------------------------------------------------------------------------------------------------- the PNG

        /// <summary>An 8-bit greyscale PNG: 255 where the texel holds this layer, else 0.</summary>
        static byte[] EncodePng(byte[] idx, int size, int outSize, byte layer)
        {
            MemoryStream png = new MemoryStream();
            png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);
            byte[] ihdr = new byte[13];
            ihdr[0] = (byte)(outSize >> 24); ihdr[1] = (byte)(outSize >> 16); ihdr[2] = (byte)(outSize >> 8); ihdr[3] = (byte)outSize;
            Array.Copy(ihdr, 0, ihdr, 4, 4);
            ihdr[8] = 8;        // bit depth; colour type 0 (greyscale), deflate, no filter method, no interlace follow as zeros
            WriteChunk(png, "IHDR", ihdr, 13);

            MemoryStream z = new MemoryStream();
            z.WriteByte(0x78); z.WriteByte(0x9C);
            uint s1 = 1, s2 = 0;
            byte[] cur = new byte[outSize], prev = new byte[outSize], row = new byte[outSize + 1];
            int[] srcX = null;
            if (outSize != size)
            {
                srcX = new int[outSize];
                for (int x = 0; x < outSize; x++) srcX[x] = (int)((long)x * size / outSize);
            }
            using (DeflateStream deflate = new DeflateStream(z, CompressionLevel.Optimal, true))
            {
                for (int y = 0; y < outSize; y++)
                {
                    int o = (srcX == null ? y : (int)((long)y * size / outSize)) * size;
                    if (srcX == null)
                        for (int x = 0; x < outSize; x++) cur[x] = idx[o + x] == layer ? (byte)255 : (byte)0;
                    else
                        for (int x = 0; x < outSize; x++) cur[x] = idx[o + srcX[x]] == layer ? (byte)255 : (byte)0;
                    row[0] = (byte)(y == 0 ? 0 : 2);                      // PNG filter: none on the first row, then "up"
                    if (y == 0) Array.Copy(cur, 0, row, 1, outSize);
                    else for (int x = 0; x < outSize; x++) row[x + 1] = (byte)(cur[x] - prev[x]);
                    for (int i = 0; i < row.Length; )                       // Adler-32 of the unpacked data
                    {
                        int end = Math.Min(row.Length, i + 5000);
                        for (; i < end; i++) { s1 += row[i]; s2 += s1; }
                        s1 %= 65521; s2 %= 65521;
                    }
                    deflate.Write(row, 0, row.Length);
                    byte[] t = prev; prev = cur; cur = t;
                }
            }
            WriteBE(z, (s2 << 16) | s1);
            WriteChunk(png, "IDAT", z.GetBuffer(), (int)z.Length);
            WriteChunk(png, "IEND", new byte[0], 0);
            return png.ToArray();
        }

        // ---------------------------------------------------------------------------------------------- the whole job

        public static string CachePathOf(string source)
        {
            if (Directory.Exists(source)) return Path.Combine(source, "terrain.lod.type.cache");
            return source;
        }

        public static int Run(Options o, Action<string> log, Action<int, int> progress)
        {
            Stopwatch watch = Stopwatch.StartNew();
            string cachePath = CachePathOf(o.Source);
            if (!File.Exists(cachePath))
                throw new ExtractError(Directory.Exists(o.Source)
                    ? "There is no terrain.lod.type.cache in that folder. Pick a savegame folder (savegame1, savegame2, ...) that has been saved at least once."
                    : "File not found: " + o.Source);
            int size;
            byte[] idx = ReadCache(cachePath, out size);
            long[] count = new long[256];
            for (int i = 0; i < idx.Length; i++) count[idx[i]]++;
            int highest = 255;
            while (highest > 0 && count[highest] == 0) highest--;
            log("Paint file: " + Path.GetFileName(cachePath) + ", " + size + " x " + size + " texels, layers 0 to " + highest + " in use");

            List<Layer> layers;
            if (!string.IsNullOrEmpty(o.I3dPath))
            {
                layers = ReadLayers(o.I3dPath);
                log("Map: " + Path.GetFileName(o.I3dPath.Replace('|', '/')) + ", " + layers.Count + " terrain layers");
                if (highest >= layers.Count)
                    throw new ExtractError("The save paints layer number " + highest + ", but this map has only " + layers.Count +
                        " layers (0 to " + (layers.Count - 1) + "). That is not the map this save was played on. Nothing was written.");
            }
            else
            {
                layers = new List<Layer>();
                for (int i = 0; i <= highest; i++)
                {
                    Layer l = new Layer();
                    l.Name = "layer" + i.ToString("000");
                    l.FileName = l.Name + "_weight.png";
                    layers.Add(l);
                }
                log("No map i3d given: the files are numbered (layer000_weight.png = the first <Layer> of the map's i3d, and so on).");
            }
            if (layers.Count > 256) throw new ExtractError("This map has " + layers.Count + " layers; the paint file can only name 256.");

            int outSize = size;
            if (o.MatchMapSize && !string.IsNullOrEmpty(o.I3dPath))
            {
                foreach (Layer l in layers)
                {
                    if (l.SourceRef == null || l.SourceRef.StartsWith("$")) continue;
                    int w = PngWidth(Sibling(o.I3dPath, l.SourceRef));
                    if (w > 0 && w != size)
                    {
                        outSize = w;
                        log("NOTE: the map's weight files are " + w + " px, the save's paint is " + size + " px. The output is scaled to " + w +
                            " px (nearest texel), so it drops into the map as it is.");
                    }
                    if (w > 0) break;
                }
            }

            Directory.CreateDirectory(o.OutDir);
            for (int i = 0; i < layers.Count; i++) layers[i].Texels = count[i];
            int done = 0;
            object gate = new object();
            string failed = null;
            ParallelOptions po = new ParallelOptions();
            po.MaxDegreeOfParallelism = Math.Max(1, Math.Min(8, Environment.ProcessorCount - 1));
            Parallel.For(0, layers.Count, po, delegate(int i)
            {
                try
                {
                    byte[] png = EncodePng(idx, size, outSize, (byte)i);
                    File.WriteAllBytes(Path.Combine(o.OutDir, layers[i].FileName), png);
                }
                catch (Exception e) { lock (gate) { if (failed == null) failed = layers[i].FileName + ": " + e.Message; } }
                lock (gate) { done++; if (progress != null) progress(done, layers.Count); }
            });
            if (failed != null) throw new ExtractError("Could not write " + failed);

            bool copiedHeight = false;
            if (o.CopyHeightMap)
            {
                string hm = Directory.Exists(o.Source) ? Path.Combine(o.Source, "terrain.heightmap.png") : Path.Combine(Path.GetDirectoryName(cachePath), "terrain.heightmap.png");
                if (File.Exists(hm)) { File.Copy(hm, Path.Combine(o.OutDir, "dem.png"), true); copiedHeight = true; }
                else log("No terrain.heightmap.png next to the paint file: height map not copied.");
            }

            int painted = 0;
            StringBuilder rep = new StringBuilder();
            rep.AppendLine("FS25 Weight Extractor " + Version + " - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            rep.AppendLine("Paint file: " + Path.GetFileName(cachePath) + " (" + size + " x " + size + ")");
            rep.AppendLine("Map i3d:    " + (string.IsNullOrEmpty(o.I3dPath) ? "(none given)" : Path.GetFileName(o.I3dPath.Replace('|', '/'))));
            rep.AppendLine("Output:     " + layers.Count + " weight files, " + outSize + " x " + outSize + " px, 8-bit greyscale" + (copiedHeight ? ", plus dem.png" : ""));
            rep.AppendLine();
            rep.AppendLine("index  texels      share   file");
            for (int i = 0; i < layers.Count; i++)
            {
                if (layers[i].Texels > 0) painted++;
                rep.AppendLine(i.ToString().PadLeft(5) + "  " + layers[i].Texels.ToString().PadLeft(10) + "  " +
                    (100.0 * layers[i].Texels / idx.Length).ToString("0.00").PadLeft(6) + " %  " + layers[i].FileName);
            }
            File.WriteAllText(Path.Combine(o.OutDir, "extraction_report.txt"), rep.ToString());
            log("Wrote " + layers.Count + " weight files (" + painted + " of the layers are painted somewhere), " + outSize + " x " + outSize +
                " px" + (copiedHeight ? ", and dem.png" : "") + " in " + watch.Elapsed.TotalSeconds.ToString("0.0") + " s.");
            log("Folder: " + o.OutDir);
            return layers.Count;
        }
    }

    // ================================================================================================= the window

    /// <summary>Light and dark colours. Dark is the default when Windows is set to dark apps; the choice made in
    /// the window is remembered in %APPDATA%\FS25 Weight Extractor\theme.txt.</summary>
    static class Theme
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        public static Color Back, Text, Field, FieldText, Button, ButtonHover, Border, Track, Fill, Dim;

        public static void Set(bool dark)
        {
            if (dark)
            {
                Back = Color.FromArgb(32, 32, 32); Text = Color.FromArgb(232, 232, 232);
                Field = Color.FromArgb(45, 45, 48); FieldText = Color.FromArgb(238, 238, 238);
                Button = Color.FromArgb(58, 58, 62); ButtonHover = Color.FromArgb(74, 74, 80);
                Border = Color.FromArgb(96, 96, 102); Track = Color.FromArgb(45, 45, 48);
                Fill = Color.FromArgb(76, 175, 80); Dim = Color.FromArgb(140, 140, 146);
            }
            else
            {
                Back = SystemColors.Control; Text = SystemColors.ControlText;
                Field = SystemColors.Window; FieldText = SystemColors.WindowText;
                Button = SystemColors.Control; ButtonHover = SystemColors.ControlLight;
                Border = Color.FromArgb(160, 160, 160); Track = Color.FromArgb(225, 225, 225);
                Fill = Color.FromArgb(6, 176, 37); Dim = SystemColors.GrayText;
            }
        }

        static string SettingsFile
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FS25 Weight Extractor", "theme.txt"); }
        }

        public static bool LoadDark()
        {
            try
            {
                if (File.Exists(SettingsFile))
                {
                    string t = File.ReadAllText(SettingsFile).Trim().ToLowerInvariant();
                    if (t == "dark") return true;
                    if (t == "light") return false;
                }
                object v = Microsoft.Win32.Registry.GetValue("HKEY_CURRENT_USER\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize", "AppsUseLightTheme", 1);
                return v is int && (int)v == 0;
            }
            catch (Exception) { return false; }
        }

        public static void SaveDark(bool dark)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile));
                File.WriteAllText(SettingsFile, dark ? "dark" : "light");
            }
            catch (Exception) { }
        }

        /// <summary>Dark or light title bar (Windows 10 1809 and later; older versions keep theirs).</summary>
        public static void TitleBar(Form form, bool dark)
        {
            try
            {
                int v = dark ? 1 : 0;
                if (DwmSetWindowAttribute(form.Handle, 20, ref v, 4) != 0) DwmSetWindowAttribute(form.Handle, 19, ref v, 4);
                SetWindowPos(form.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0020);   // redraw the frame
            }
            catch (Exception) { }
        }

        /// <summary>Dark or light scroll bars of a control.</summary>
        public static void ScrollBars(Control c, bool dark)
        {
            try { SetWindowTheme(c.Handle, dark ? "DarkMode_Explorer" : "Explorer", null); }
            catch (Exception) { }
        }
    }

    /// <summary>A progress bar drawn in the theme's colours.</summary>
    class Bar : Control
    {
        int val, max = 1;

        public Bar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void Set(int value, int maximum)
        {
            max = Math.Max(1, maximum);
            val = Math.Max(0, Math.Min(value, max));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (SolidBrush track = new SolidBrush(Theme.Track)) e.Graphics.FillRectangle(track, ClientRectangle);
            int w = (int)((long)ClientSize.Width * val / max);
            if (w > 0) using (SolidBrush fill = new SolidBrush(Theme.Fill)) e.Graphics.FillRectangle(fill, 0, 0, w, ClientSize.Height);
            using (Pen border = new Pen(Theme.Border)) e.Graphics.DrawRectangle(border, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }
    }

    /// <summary>A check box drawn in the theme's colours (the system one stays light in a dark window).</summary>
    class Check : CheckBox
    {
        public Check()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (SolidBrush back = new SolidBrush(Theme.Back)) g.FillRectangle(back, ClientRectangle);
            int s = 14, top = (ClientSize.Height - s) / 2;
            Rectangle box = new Rectangle(0, top, s, s);
            using (SolidBrush field = new SolidBrush(Checked ? Theme.Fill : Theme.Field)) g.FillRectangle(field, box);
            using (Pen border = new Pen(Checked ? Theme.Fill : Theme.Border)) g.DrawRectangle(border, box);
            if (Checked)
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (Pen tick = new Pen(Color.White, 2f))
                    g.DrawLines(tick, new Point[] { new Point(3, top + 7), new Point(6, top + 10), new Point(11, top + 4) });
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(s + 6, 0, ClientSize.Width - s - 6, ClientSize.Height),
                Enabled ? Theme.Text : Theme.Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, new Rectangle(s + 4, 2, ClientSize.Width - s - 6, ClientSize.Height - 4));
        }
    }

    public class MainForm : Form
    {
        TextBox saveBox, mapBox, outBox, logBox;
        Check heightBox, darkBox;
        Button goButton, openButton;
        Bar bar;
        string mapRef;                  // what mapBox stands for ("zip|entry" for zipped mods)
        bool outEdited, themeReady;

        public MainForm(string[] args)
        {
            Text = "FS25 Weight Extractor " + Core.Version + "  -  by MARVVV";
            ClientSize = new Size(720, 520);
            MinimumSize = new Size(600, 440);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9f);
            AllowDrop = true;
            DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += delegate(object s, DragEventArgs e) { foreach (string p in (string[])e.Data.GetData(DataFormats.FileDrop)) Take(p); };

            int y = 12;
            Label intro = new Label();
            intro.Text = "Turns the terrain paint of a Farming Simulator 25 savegame back into the map's weight files.\r\nDrop a savegame folder on this window, or pick it below.";
            intro.SetBounds(12, y, 580, 36);
            intro.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(intro);
            darkBox = new Check();
            darkBox.Text = "Dark mode";
            darkBox.SetBounds(612, y, 96, 22);
            darkBox.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            darkBox.CheckedChanged += delegate { if (themeReady) { ApplyTheme(darkBox.Checked); Theme.SaveDark(darkBox.Checked); } };
            Controls.Add(darkBox);
            y += 44;
            saveBox = Row("Savegame folder  (or a terrain.lod.type.cache file)", ref y, delegate { PickFolder(saveBox, "Pick the savegame folder (savegame1, savegame2, ...)", true); });
            mapBox = Row("Map i3d  (found by itself for mod maps; base game maps are in the game's data\\maps folder)", ref y, delegate { PickI3d(); });
            outBox = Row("Output folder", ref y, delegate { PickFolder(outBox, "Pick the folder for the weight files", false); });
            saveBox.Leave += delegate { SaveChanged(); };
            mapBox.TextChanged += delegate { if (mapBox.Focused) mapRef = mapBox.Text.Trim(); };
            outBox.TextChanged += delegate { if (outBox.Focused) outEdited = true; };

            heightBox = new Check();
            heightBox.Text = "Also copy the save's height map (as dem.png), for ground that was sculpted in game";
            heightBox.SetBounds(12, y, 600, 22);
            heightBox.CheckedChanged += delegate { heightBox.Invalidate(); };
            Controls.Add(heightBox);
            y += 30;

            goButton = new Button();
            goButton.Text = "Extract weight files";
            goButton.SetBounds(12, y, 170, 30);
            goButton.Click += delegate { Go(); };
            Controls.Add(goButton);
            openButton = new Button();
            openButton.Text = "Open output folder";
            openButton.SetBounds(190, y, 150, 30);
            openButton.Click += delegate
            {
                string folder = outBox.Text.Trim().Trim('"');
                if (!Directory.Exists(folder)) { Say("That folder is not there yet: extract first."); return; }
                try { Process.Start("explorer.exe", "\"" + folder + "\""); } catch (Exception) { }
            };
            Controls.Add(openButton);
            bar = new Bar();
            bar.SetBounds(352, y + 4, 356, 22);
            bar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(bar);
            y += 40;

            logBox = new TextBox();
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.BackColor = SystemColors.Window;
            logBox.SetBounds(12, y, 696, ClientSize.Height - y - 12);
            logBox.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(logBox);
            Say("The savegame is only read. The weight files go into the output folder; copy them into your map's data folder yourself (keep a backup of the old ones).");

            darkBox.Checked = Theme.LoadDark();
            ApplyTheme(darkBox.Checked);
            themeReady = true;

            foreach (string a in args) Take(a);
        }

        void ApplyTheme(bool dark)
        {
            Theme.Set(dark);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            foreach (Control c in Controls)
            {
                TextBox box = c as TextBox;
                Button button = c as Button;
                if (box != null)
                {
                    box.BorderStyle = dark ? BorderStyle.FixedSingle : BorderStyle.Fixed3D;
                    box.BackColor = Theme.Field;
                    box.ForeColor = Theme.FieldText;
                    Theme.ScrollBars(box, dark);
                }
                else if (button != null)
                {
                    if (dark)
                    {
                        button.FlatStyle = FlatStyle.Flat;
                        button.UseVisualStyleBackColor = false;
                        button.BackColor = Theme.Button;
                        button.ForeColor = Theme.Text;
                        button.FlatAppearance.BorderColor = Theme.Border;
                        button.FlatAppearance.MouseOverBackColor = Theme.ButtonHover;
                        button.FlatAppearance.MouseDownBackColor = Theme.Border;
                    }
                    else
                    {
                        button.FlatStyle = FlatStyle.Standard;
                        button.ForeColor = Theme.Text;
                        button.UseVisualStyleBackColor = true;
                    }
                }
                else
                {
                    c.BackColor = Theme.Back;
                    c.ForeColor = Theme.Text;
                }
                c.Invalidate();
            }
            Theme.TitleBar(this, dark);
            Invalidate(true);
        }

        TextBox Row(string label, ref int y, EventHandler browse)
        {
            Label l = new Label();
            l.Text = label;
            l.SetBounds(12, y, 696, 18);
            l.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(l);
            TextBox t = new TextBox();
            t.SetBounds(12, y + 20, 606, 24);
            t.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(t);
            Button b = new Button();
            b.Text = "Browse...";
            b.SetBounds(626, y + 19, 82, 26);
            b.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            b.Click += browse;
            Controls.Add(b);
            y += 54;
            return t;
        }

        void Say(string text)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(Say), text); return; }
            logBox.AppendText(text + "\r\n");
        }

        void Take(string path)
        {
            if (path.EndsWith(".i3d", StringComparison.OrdinalIgnoreCase)) { mapBox.Text = path; mapRef = path; }
            else if (Directory.Exists(path) || path.EndsWith(".cache", StringComparison.OrdinalIgnoreCase)) { saveBox.Text = path; SaveChanged(); }
            else Say("Not a savegame folder, a .cache file or an .i3d: " + path);
        }

        void PickFolder(TextBox box, string title, bool isSave)
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = title;
                d.ShowNewFolderButton = !isSave;
                string start = box.Text.Trim();
                if (isSave && start.Length == 0)
                    start = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games\\FarmingSimulator2025");
                if (Directory.Exists(start)) d.SelectedPath = start;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                box.Text = d.SelectedPath;
                if (isSave) SaveChanged(); else outEdited = true;
            }
        }

        void PickI3d()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Pick the map's i3d (the one that holds the terrain)";
                d.Filter = "GIANTS i3d (*.i3d)|*.i3d|All files|*.*";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                mapBox.Text = d.FileName;
                mapRef = d.FileName;
            }
        }

        string lastSave;

        void SaveChanged()
        {
            string save = saveBox.Text.Trim().Trim('"');
            if (save.Length == 0 || save == lastSave) return;
            lastSave = save;
            string dir = Directory.Exists(save) ? save : Path.GetDirectoryName(save);
            if (Directory.Exists(save) && string.IsNullOrEmpty(mapRef))
            {
                string why;
                string found = Core.FindMapI3d(save, out why);
                if (found != null) { mapRef = found; mapBox.Text = found.Replace("|", "  >  "); Say("Map found: " + mapBox.Text); }
                else Say("Map not found by itself (" + why + "). Pick the map's i3d, or leave it empty for numbered files.");
            }
            if (!outEdited && !string.IsNullOrEmpty(dir))
            {
                string name = new DirectoryInfo(dir).Name;
                outBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FS25 Weight Extractor", name);
            }
        }

        void Go()
        {
            SaveChanged();
            Options o = new Options();
            o.Source = saveBox.Text.Trim().Trim('"');
            o.I3dPath = string.IsNullOrEmpty(mapBox.Text.Trim()) ? null : mapRef;
            o.OutDir = outBox.Text.Trim().Trim('"');
            o.CopyHeightMap = heightBox.Checked;
            if (o.Source.Length == 0) { Say("Pick a savegame folder first."); return; }
            if (o.OutDir.Length == 0) { Say("Pick an output folder first."); return; }
            goButton.Enabled = false;
            bar.Set(0, 1);
            Say("");
            Task.Factory.StartNew(delegate
            {
                bool ok = false;
                try
                {
                    Core.Run(o, Say, delegate(int done, int total)
                    {
                        BeginInvoke(new Action(delegate { bar.Set(done, total); }));
                    });
                    ok = true;
                }
                catch (ExtractError e) { Say("STOPPED: " + e.Message); }
                catch (Exception e) { Say("ERROR: " + e.Message); }
                BeginInvoke(new Action(delegate { goButton.Enabled = true; if (!ok) bar.Set(0, 1); }));
            });
        }
    }

    static class Program
    {
        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(int processId);

        const string Usage =
            "FS25 Weight Extractor " + Core.Version + " by MARVVV\r\n\r\n" +
            "  FS25WeightExtractor.exe                          open the window\r\n" +
            "  FS25WeightExtractor.exe <savegame folder>        open the window with that savegame\r\n" +
            "  FS25WeightExtractor.exe --cli <savegame folder or .cache file> --out <folder>\r\n" +
            "                          [--i3d <map.i3d>] [--heightmap] [--keep-size]\r\n\r\n" +
            "  --i3d        the map's i3d, for the layer names (found by itself for mod maps)\r\n" +
            "  --heightmap  also copy terrain.heightmap.png as dem.png\r\n" +
            "  --keep-size  do not scale the output to the size of the map's own weight files\r\n";

        [STAThread]
        static int Main(string[] args)
        {
            bool cli = false;
            foreach (string a in args) if (a == "--cli" || a == "--help" || a == "-h" || a == "/?") cli = true;
            if (!cli)
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(args));
                return 0;
            }
            AttachConsole(-1);
            Options o = new Options();
            bool help = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--cli") continue;
                else if (a == "--help" || a == "-h" || a == "/?") help = true;
                else if (a == "--heightmap") o.CopyHeightMap = true;
                else if (a == "--keep-size") o.MatchMapSize = false;
                else if (a == "--out" && i + 1 < args.Length) o.OutDir = args[++i];
                else if (a == "--i3d" && i + 1 < args.Length) o.I3dPath = args[++i];
                else if (!a.StartsWith("--") && o.Source == null) o.Source = a;
                else { Console.WriteLine("Unknown option: " + a); help = true; }
            }
            if (help || o.Source == null || o.OutDir == null)
            {
                Console.WriteLine();
                Console.WriteLine(Usage);
                return help ? 0 : 2;
            }
            List<string> lines = new List<string>();
            Action<string> log = delegate(string s) { lock (lines) { lines.Add(s); } Console.WriteLine(s); };
            int code = 0;
            try
            {
                if (o.I3dPath == null && Directory.Exists(o.Source))
                {
                    string why;
                    o.I3dPath = Core.FindMapI3d(o.Source, out why);
                    log(o.I3dPath != null ? "Map found: " + o.I3dPath : "Map not found by itself (" + why + ").");
                }
                Core.Run(o, log, null);
            }
            catch (ExtractError e) { log("STOPPED: " + e.Message); code = 1; }
            catch (Exception e) { log("ERROR: " + e.Message); code = 1; }
            try
            {
                Directory.CreateDirectory(o.OutDir);
                File.WriteAllLines(Path.Combine(o.OutDir, "extraction_log.txt"), lines.ToArray());
            }
            catch (Exception) { }
            return code;
        }
    }
}
