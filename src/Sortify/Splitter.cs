using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Sortify
{
    public class FileGroup
    {
        public readonly List<FileInfo> Files = new List<FileInfo>();
        public long Size;
        public DateTime Date = DateTime.MaxValue;
    }

    public class Part
    {
        public int Number;
        public readonly List<FileGroup> Groups = new List<FileGroup>();
        public int FileCount;
        public long Size;
        public DateTime First;
        public DateTime Last;
        public string FolderName =>
            string.Format("Part {0} ({1:yyyy-MM-dd} to {2:yyyy-MM-dd})", Number, First, Last);
    }

    public class Plan
    {
        public string SourceFolder;
        public List<Part> Parts = new List<Part>();
        public int TotalFiles;
        public long TotalSize;
    }

    public class MoveResult
    {
        public int Moved;
        public int Skipped;
        public List<string> Problems = new List<string>();
    }

    /// <summary>
    /// Splits the files directly inside a folder into N date-ordered parts of about equal size.
    /// Files with the same name but a different extension (e.g. Live Photo HEIC + MOV) stay together.
    /// </summary>
    public static class Splitter
    {
        public const string LogName = "_move-log.csv";

        static readonly HashSet<string> Ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "desktop.ini", "Thumbs.db", ".DS_Store"
        };

        public static Plan MakePlan(string folder, int parts, IProgress<string> progress = null)
        {
            progress?.Report("Scanning folder...");
            var files = new DirectoryInfo(folder).GetFiles()
                .Where(f => !Ignored.Contains(f.Name)
                            && !f.Name.StartsWith("_move-log", StringComparison.OrdinalIgnoreCase))
                .ToList();

            // Group by name without extension using a dictionary (fast, even for 100k files).
            var groups = new Dictionary<string, FileGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                string key = Path.GetFileNameWithoutExtension(f.Name);
                if (!groups.TryGetValue(key, out var g))
                {
                    g = new FileGroup();
                    groups.Add(key, g);
                }
                g.Files.Add(f);
                g.Size += f.Length;
                if (f.LastWriteTime < g.Date) g.Date = f.LastWriteTime;
            }

            var ordered = groups.Values.OrderBy(g => g.Date).ToList();
            var plan = new Plan { SourceFolder = folder, TotalFiles = files.Count };
            foreach (var g in ordered) plan.TotalSize += g.Size;
            if (ordered.Count == 0) return plan;

            if (parts < 1) parts = 1;
            if (parts > ordered.Count) parts = ordered.Count;
            for (int p = 0; p < parts; p++) plan.Parts.Add(new Part { Number = p + 1 });

            // Each group also counts as 1 byte so a folder of tiny files still spreads out evenly.
            double target = ((double)plan.TotalSize + ordered.Count) / parts;
            double running = 0;
            int current = 0;
            for (int k = 0; k < ordered.Count; k++)
            {
                var g = ordered[k];
                double weight = g.Size + 1;
                // Put the group in the part where its middle falls on the size timeline.
                int want = (int)Math.Floor((running + weight / 2) / target);
                if (want < current) want = current;
                if (plan.Parts[current].Groups.Count == 0) want = current;   // never leave a part empty
                if (want > current + 1) want = current + 1;                   // move on one part at a time
                if (want > parts - 1) want = parts - 1;
                int minPart = parts - (ordered.Count - k);                     // later parts still need a group each
                if (want < minPart) want = minPart;
                current = want;

                var part = plan.Parts[current];
                if (part.Groups.Count == 0) part.First = g.Date;
                part.Groups.Add(g);
                part.FileCount += g.Files.Count;
                part.Size += g.Size;
                part.Last = g.Date;
                running += weight;
            }
            return plan;
        }

        static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

        public static MoveResult Execute(Plan plan, IProgress<int> progress = null)
        {
            var result = new MoveResult();
            string logPath = Path.Combine(plan.SourceFolder, LogName);
            if (File.Exists(logPath))
            {
                string old = Path.Combine(plan.SourceFolder,
                    string.Format("_move-log.{0:yyyyMMdd-HHmmss}.csv", DateTime.Now));
                File.Move(logPath, old);
            }

            int done = 0;
            using (var log = new StreamWriter(logPath, false, new UTF8Encoding(true)))
            {
                log.WriteLine("OriginalPath,NewPath");
                foreach (var part in plan.Parts)
                {
                    if (part.Groups.Count == 0) continue;
                    string dir = Path.Combine(plan.SourceFolder, part.FolderName);
                    Directory.CreateDirectory(dir);
                    foreach (var g in part.Groups)
                    {
                        foreach (var f in g.Files)
                        {
                            done++;
                            string to = Path.Combine(dir, f.Name);
                            try
                            {
                                if (File.Exists(to)) throw new IOException("a file with that name is already there");
                                File.Move(f.FullName, to);
                                log.WriteLine(Csv(f.FullName) + "," + Csv(to));
                                log.Flush();
                                result.Moved++;
                            }
                            catch (Exception ex)
                            {
                                result.Skipped++;
                                result.Problems.Add(f.Name + ": " + ex.Message);
                            }
                            if (done % 50 == 0) progress?.Report(done);
                        }
                    }
                }
            }
            progress?.Report(done);
            return result;
        }

        public static bool CanUndo(string folder) =>
            !string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder, LogName));

        static List<string> ParseCsvLine(string line)
        {
            var fields = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                        else quoted = false;
                    }
                    else sb.Append(c);
                }
                else if (c == '"') quoted = true;
                else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(c);
            }
            fields.Add(sb.ToString());
            return fields;
        }

        public static MoveResult Undo(string folder, IProgress<int> progress = null)
        {
            var result = new MoveResult();
            string logPath = Path.Combine(folder, LogName);
            var lines = File.ReadAllLines(logPath).Skip(1).Where(l => l.Length > 0).ToList();
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int done = 0;
            foreach (var line in lines)
            {
                done++;
                var f = ParseCsvLine(line);
                if (f.Count < 2) continue;
                string from = f[1], to = f[0];
                try
                {
                    if (!File.Exists(from)) throw new IOException("file is no longer there");
                    if (File.Exists(to)) throw new IOException("a file with that name is already back in place");
                    File.Move(from, to);
                    dirs.Add(Path.GetDirectoryName(from));
                    result.Moved++;
                }
                catch (Exception ex)
                {
                    result.Skipped++;
                    result.Problems.Add(Path.GetFileName(from) + ": " + ex.Message);
                }
                if (done % 50 == 0) progress?.Report(done);
            }
            progress?.Report(done);
            foreach (var d in dirs)
            {
                try
                {
                    if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any())
                        Directory.Delete(d);
                }
                catch { /* leave it */ }
            }
            if (result.Skipped == 0)
            {
                File.Move(logPath, Path.Combine(folder,
                    string.Format("_move-log.undone-{0:yyyyMMdd-HHmmss}.csv", DateTime.Now)));
            }
            return result;
        }

        public static int UndoCount(string folder)
        {
            string logPath = Path.Combine(folder, LogName);
            return File.ReadAllLines(logPath).Skip(1).Count(l => l.Length > 0);
        }

        public static string FormatSize(double bytes)
        {
            if (bytes >= 1L << 30) return (bytes / (1L << 30)).ToString("N2") + " GB";
            if (bytes >= 1L << 20) return (bytes / (1L << 20)).ToString("N1") + " MB";
            return (bytes / 1024).ToString("N0") + " KB";
        }
    }
}
