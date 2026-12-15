using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Sortify
{
    public enum SplitMode { EqualSize, Year, Month }
    public enum DuplicateAction { Skip, MoveToFolder }

    public class FileGroup
    {
        public readonly List<FileInfo> Files = new List<FileInfo>();
        public long Size;
        public DateTime Date = DateTime.MaxValue;
    }

    public class Duplicate
    {
        public FileInfo File;
        public FileInfo SameAs;
    }

    /// <summary>What is in the folder: files grouped by name, with their dates, and the duplicates found.</summary>
    public class ScanResult
    {
        public string Folder;
        public List<FileGroup> Groups = new List<FileGroup>();   // sorted by date, duplicates left out
        public List<Duplicate> Duplicates = new List<Duplicate>();
        public int TotalFiles;
        public int DatesFromInside;    // files whose date came from the photo/video itself
        public long DuplicateSize => Duplicates.Sum(d => d.File.Length);
    }

    public class ScanProgress
    {
        public string Message;
        public double Fraction;   // 0..1
    }

    public class Part
    {
        public int Number;
        public string Title;
        public string FolderName;
        public readonly List<FileGroup> Groups = new List<FileGroup>();
        public int FileCount;
        public long Size;
        public DateTime First;
        public DateTime Last;
    }

    public class Plan
    {
        public string SourceFolder;
        public List<Part> Parts = new List<Part>();
        public List<Duplicate> Duplicates = new List<Duplicate>();
        public DuplicateAction DuplicateAction;
        public int FilesToMove => Parts.Sum(p => p.FileCount) + (DuplicateAction == DuplicateAction.MoveToFolder ? Duplicates.Count : 0);
        public long TotalSize => Parts.Sum(p => p.Size);
    }

    public class MoveResult
    {
        public int Moved;
        public int Skipped;
        public List<string> Problems = new List<string>();
    }

    /// <summary>
    /// Splits the files directly inside a folder into date-ordered folders: either N parts of about
    /// equal size, or one folder per year or month. Files with the same name but a different
    /// extension (e.g. Live Photo HEIC + MOV) stay together.
    /// </summary>
    public static class Splitter
    {
        public const string LogName = "_move-log.csv";
        public const string DuplicatesFolder = "Duplicates";

        static readonly HashSet<string> Ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "desktop.ini", "Thumbs.db", ".DS_Store"
        };

        // ------------------------------------------------------------------ Scan

        public static ScanResult Scan(string folder, IProgress<ScanProgress> progress = null)
        {
            progress?.Report(new ScanProgress { Message = "Looking at your files..." });
            var files = new DirectoryInfo(folder).GetFiles()
                .Where(f => !Ignored.Contains(f.Name)
                            && !f.Name.StartsWith("_move-log", StringComparison.OrdinalIgnoreCase)
                            && (f.Attributes & FileAttributes.Hidden) == 0)
                .ToList();
            var result = new ScanResult { Folder = folder, TotalFiles = files.Count };

            // 1. Duplicates: same size first (cheap), then the same content (SHA-256).
            var dupSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var candidates = files.Where(f => f.Length > 0).GroupBy(f => f.Length).Where(g => g.Count() > 1).ToList();
            long hashTotal = candidates.Sum(g => g.Key * g.Count()), hashDone = 0;
            foreach (var sameSize in candidates)
            {
                var byHash = new Dictionary<string, List<FileInfo>>();
                foreach (var f in sameSize)
                {
                    string h;
                    try { h = Hash(f.FullName); }
                    catch { h = null; }
                    hashDone += f.Length;
                    progress?.Report(new ScanProgress
                    {
                        Message = "Checking for duplicates...",
                        Fraction = hashTotal == 0 ? 0 : 0.5 * hashDone / hashTotal
                    });
                    if (h == null) continue;
                    if (!byHash.TryGetValue(h, out var list)) byHash[h] = list = new List<FileInfo>();
                    list.Add(f);
                }
                foreach (var same in byHash.Values.Where(l => l.Count > 1))
                {
                    // Keep the "original": the shortest name, e.g. IMG_1234.HEIC over IMG_1234 (1).HEIC.
                    var ordered = same.OrderBy(f => f.Name.Length).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
                    foreach (var d in ordered.Skip(1))
                    {
                        result.Duplicates.Add(new Duplicate { File = d, SameAs = ordered[0] });
                        dupSet.Add(d.FullName);
                    }
                }
            }

            // 2. Dates from inside each photo/video, grouped by name without extension.
            var groups = new Dictionary<string, FileGroup>(StringComparer.OrdinalIgnoreCase);
            int i = 0;
            foreach (var f in files)
            {
                i++;
                if (i % 25 == 0)
                    progress?.Report(new ScanProgress
                    {
                        Message = string.Format("Reading photo dates... {0:N0} of {1:N0}", i, files.Count),
                        Fraction = 0.5 + 0.5 * i / files.Count
                    });
                if (dupSet.Contains(f.FullName)) continue;
                var taken = MediaDate.Read(f.FullName);
                if (taken != null) result.DatesFromInside++;
                var date = taken ?? f.LastWriteTime;

                string key = Path.GetFileNameWithoutExtension(f.Name);
                if (!groups.TryGetValue(key, out var g)) groups.Add(key, g = new FileGroup());
                g.Files.Add(f);
                g.Size += f.Length;
                if (date < g.Date) g.Date = date;
            }
            result.Groups = groups.Values.OrderBy(g => g.Date).ToList();
            return result;
        }

        static string Hash(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                return Convert.ToBase64String(sha.ComputeHash(fs));
        }

        // ------------------------------------------------------------------ Plan

        public static Plan MakePlan(ScanResult scan, SplitMode mode, int parts, DuplicateAction dupAction)
        {
            var plan = new Plan { SourceFolder = scan.Folder, Duplicates = scan.Duplicates, DuplicateAction = dupAction };
            var ordered = scan.Groups;
            if (ordered.Count == 0) return plan;

            if (mode == SplitMode.EqualSize) SplitEqual(plan, ordered, parts);
            else SplitByCalendar(plan, ordered, mode);

            foreach (var p in plan.Parts.Where(p => p.FolderName == null))
                p.FolderName = string.Format("Part {0} ({1:yyyy-MM-dd} to {2:yyyy-MM-dd})", p.Number, p.First, p.Last);
            return plan;
        }

        /// <summary>Convenience for tests and scripts: scan and plan an equal-size split.</summary>
        public static Plan MakePlan(string folder, int parts) =>
            MakePlan(Scan(folder), SplitMode.EqualSize, parts, DuplicateAction.Skip);

        static void Add(Part part, FileGroup g)
        {
            if (part.Groups.Count == 0) part.First = g.Date;
            part.Groups.Add(g);
            part.FileCount += g.Files.Count;
            part.Size += g.Size;
            part.Last = g.Date;
        }

        static void SplitEqual(Plan plan, List<FileGroup> ordered, int parts)
        {
            if (parts < 1) parts = 1;
            if (parts > ordered.Count) parts = ordered.Count;
            for (int p = 0; p < parts; p++) plan.Parts.Add(new Part { Number = p + 1 });

            long total = ordered.Sum(g => g.Size);
            // Each group also counts as 1 byte so a folder of tiny files still spreads out evenly.
            double target = ((double)total + ordered.Count) / parts;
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
                Add(plan.Parts[current], g);
                running += weight;
            }
            foreach (var p in plan.Parts)
                p.Title = string.Format("{0:d MMM yyyy}  –  {1:d MMM yyyy}", p.First, p.Last);
        }

        static void SplitByCalendar(Plan plan, List<FileGroup> ordered, SplitMode mode)
        {
            var en = CultureInfo.InvariantCulture;
            Part current = null;
            string currentKey = null;
            foreach (var g in ordered)
            {
                string key = mode == SplitMode.Year ? g.Date.ToString("yyyy", en) : g.Date.ToString("yyyy-MM", en);
                if (key != currentKey)
                {
                    currentKey = key;
                    current = new Part
                    {
                        Number = plan.Parts.Count + 1,
                        FolderName = mode == SplitMode.Year ? key : g.Date.ToString("yyyy-MM MMMM", en),
                        Title = mode == SplitMode.Year ? key : g.Date.ToString("MMMM yyyy", en),
                    };
                    plan.Parts.Add(current);
                }
                Add(current, g);
            }
        }

        // ------------------------------------------------------------------ Move and undo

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

            var jobs = new List<KeyValuePair<FileInfo, string>>();
            foreach (var part in plan.Parts)
                foreach (var g in part.Groups)
                    foreach (var f in g.Files)
                        jobs.Add(new KeyValuePair<FileInfo, string>(f, part.FolderName));
            if (plan.DuplicateAction == DuplicateAction.MoveToFolder)
                foreach (var d in plan.Duplicates)
                    jobs.Add(new KeyValuePair<FileInfo, string>(d.File, DuplicatesFolder));

            int done = 0;
            using (var log = new StreamWriter(logPath, false, new UTF8Encoding(true)))
            {
                log.WriteLine("OriginalPath,NewPath");
                foreach (var job in jobs)
                {
                    done++;
                    var f = job.Key;
                    string dir = Path.Combine(plan.SourceFolder, job.Value);
                    string to = Path.Combine(dir, f.Name);
                    try
                    {
                        Directory.CreateDirectory(dir);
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
                    if (done % 20 == 0) progress?.Report(done);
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
                if (done % 20 == 0) progress?.Report(done);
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
