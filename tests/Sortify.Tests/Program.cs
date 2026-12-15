using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Sortify;

// Usage: dotnet run --project tests/Sortify.Tests            (run all tests)
//        dotnet run --project tests/Sortify.Tests probe FILE... (print the date Sortify reads from files)
if (args.Length > 0 && args[0] == "probe")
{
    foreach (var f in args.Skip(1)) Console.WriteLine($"{f}: {MediaDate.Read(f)?.ToString("yyyy-MM-dd HH:mm:ss") ?? "(none)"}");
    return 0;
}

int failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) failures++; }

string root = Path.Combine(Path.GetTempPath(), "sortify-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var rnd = new Random(1);
var start = new DateTime(2024, 1, 1);

void Make(string dir, string name, int size, DateTime modified)
{
    var p = Path.Combine(dir, name);
    var bytes = new byte[size];
    rnd.NextBytes(bytes);
    File.WriteAllBytes(p, bytes);
    File.SetLastWriteTime(p, modified);
}

// ---------------------------------------------------------------- equal-size split, move, undo
for (int i = 1; i <= 300; i++)
{
    string n = $"IMG_{i:0000}";
    var t = start.AddDays(i * 2);
    Make(root, n + ".HEIC", rnd.Next(1000, 90000), t);
    if (i % 3 == 0) Make(root, n + ".MOV", rnd.Next(1000, 150000), t.AddMinutes(1));
}
File.WriteAllText(Path.Combine(root, "odd, name's (1).jpg"), "x");
File.SetLastWriteTime(Path.Combine(root, "odd, name's (1).jpg"), start.AddDays(5));
string[] before = Directory.GetFiles(root).Select(Path.GetFileName).OrderBy(x => x).ToArray();

var scan = Splitter.Scan(root);
Check(scan.Duplicates.Count == 0, "no duplicates in random files");
var plan = Splitter.MakePlan(scan, SplitMode.EqualSize, 6, DuplicateAction.Skip);
Check(plan.Parts.Count == 6 && plan.Parts.All(p => p.Groups.Count > 0), "6 non-empty parts");
Check(plan.Parts.Sum(p => p.FileCount) == before.Length, "every file planned once");
for (int k = 1; k < plan.Parts.Count; k++) Check(plan.Parts[k - 1].Last <= plan.Parts[k].First, $"part {k} ends before part {k + 1} starts");
double avg = plan.TotalSize / 6.0;
Check(plan.Parts.All(p => Math.Abs(p.Size - avg) < avg * 0.15), "parts within 15% of equal size");
foreach (var p in plan.Parts) Console.WriteLine($"  {p.FolderName}  {p.FileCount} files  {Splitter.FormatSize(p.Size)}");

var r = Splitter.Execute(plan);
Check(r.Moved == before.Length && r.Skipped == 0, "all files moved");
Check(Directory.GetFiles(root).Select(Path.GetFileName).SequenceEqual(new[] { "_move-log.csv" }), "only the log left at top level");
bool pairsTogether = Directory.GetDirectories(root).SelectMany(d => Directory.GetFiles(d, "*.MOV"))
    .All(m => File.Exists(Path.ChangeExtension(m, ".HEIC")));
Check(pairsTogether, "Live Photo pairs (HEIC+MOV) kept together");

var u = Splitter.Undo(root);
Check(u.Moved == before.Length && u.Skipped == 0, "undo moved everything back");
Check(Directory.GetDirectories(root).Length == 0, "Part folders removed after undo");
var after = Directory.GetFiles(root).Select(Path.GetFileName).Where(x => !x.StartsWith("_move-log")).OrderBy(x => x).ToArray();
Check(after.SequenceEqual(before), "folder is exactly as before");

// ---------------------------------------------------------------- year / month
var yearPlan = Splitter.MakePlan(Splitter.Scan(root), SplitMode.Year, 6, DuplicateAction.Skip);
Check(string.Join(",", yearPlan.Parts.Select(p => p.FolderName)) == "2024,2025", "by year: 2024, 2025");
var monthPlan = Splitter.MakePlan(Splitter.Scan(root), SplitMode.Month, 6, DuplicateAction.Skip);
Check(monthPlan.Parts.First().FolderName == "2024-01 January" && monthPlan.Parts.Count == 20, $"by month: starts at 2024-01 January, 20 months ({monthPlan.Parts.Count})");
Check(monthPlan.Parts.Sum(p => p.FileCount) == before.Length, "by month: every file planned once");

// ---------------------------------------------------------------- duplicates
string dupDir = Path.Combine(root, "dups"); Directory.CreateDirectory(dupDir);
Make(dupDir, "IMG_0001.JPG", 50000, start);
Make(dupDir, "IMG_0002.JPG", 50000, start.AddDays(1));               // same size, different content
File.Copy(Path.Combine(dupDir, "IMG_0001.JPG"), Path.Combine(dupDir, "IMG_0001 (1).JPG"));
File.Copy(Path.Combine(dupDir, "IMG_0001.JPG"), Path.Combine(dupDir, "Copy of IMG_0001.JPG"));
var ds = Splitter.Scan(dupDir);
Check(ds.Duplicates.Count == 2 && ds.Duplicates.All(d => d.SameAs.Name == "IMG_0001.JPG"), "2 exact copies found, original kept");
var skipPlan = Splitter.MakePlan(ds, SplitMode.EqualSize, 2, DuplicateAction.Skip);
Check(skipPlan.FilesToMove == 2, "skip duplicates: only 2 files moved");
var dupPlan = Splitter.MakePlan(ds, SplitMode.EqualSize, 2, DuplicateAction.MoveToFolder);
Check(dupPlan.FilesToMove == 4, "move duplicates: 4 files moved");
Splitter.Execute(dupPlan);
Check(Directory.GetFiles(Path.Combine(dupDir, "Duplicates")).Length == 2, "copies are in the Duplicates folder");
Splitter.Undo(dupDir);
Check(Directory.GetFiles(dupDir).Count(f => !Path.GetFileName(f).StartsWith("_move-log")) == 4 && Directory.GetDirectories(dupDir).Length == 0,
    "undo brings the duplicates back too");

// ---------------------------------------------------------------- date taken from inside files
byte[] Tiff(string date)
{
    // Big-endian TIFF: IFD0 has one entry (pointer to EXIF IFD), EXIF IFD has DateTimeOriginal.
    var b = new List<byte>();
    void U16(int v) { b.Add((byte)(v >> 8)); b.Add((byte)v); }
    void U32(int v) { b.Add((byte)(v >> 24)); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 8)); b.Add((byte)v); }
    b.AddRange(Encoding.ASCII.GetBytes("MM")); U16(42); U32(8);
    U16(1); U16(0x8769); U16(4); U32(1); U32(26); U32(0);          // IFD0 at 8, 18 bytes -> EXIF IFD at 26
    U16(1); U16(0x9003); U16(2); U32(20); U32(44); U32(0);         // EXIF IFD at 26, 18 bytes -> string at 44
    b.AddRange(Encoding.ASCII.GetBytes(date)); b.Add(0);
    return b.ToArray();
}
byte[] Box(string type, params byte[][] parts)
{
    int len = 8 + parts.Sum(p => p.Length);
    var b = new List<byte> { (byte)(len >> 24), (byte)(len >> 16), (byte)(len >> 8), (byte)len };
    b.AddRange(Encoding.ASCII.GetBytes(type));
    foreach (var p in parts) b.AddRange(p);
    return b.ToArray();
}
byte[] Be(long v, int n) { var b = new byte[n]; for (int i = 0; i < n; i++) b[n - 1 - i] = (byte)(v >> (8 * i)); return b; }

string dated = Path.Combine(root, "dated"); Directory.CreateDirectory(dated);
// JPEG
var tiff = Tiff("2019:08:15 10:20:30");
var app1 = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1 };
app1.AddRange(Be(2 + 6 + tiff.Length, 2)); app1.AddRange(Encoding.ASCII.GetBytes("Exif\0\0")); app1.AddRange(tiff);
app1.AddRange(new byte[] { 0xFF, 0xDA, 0, 2, 0xFF, 0xD9 });
File.WriteAllBytes(Path.Combine(dated, "a.jpg"), app1.ToArray());
// HEIC: ftyp + meta(iinf, iloc) + mdat holding the EXIF item
var exifItem = Be(6, 4).Concat(Encoding.ASCII.GetBytes("Exif\0\0")).Concat(Tiff("2020:12:24 18:00:00")).ToArray();
var ftyp = Box("ftyp", Encoding.ASCII.GetBytes("heic"), Be(0, 4), Encoding.ASCII.GetBytes("mif1heic"));
var infe = Box("infe", new byte[] { 2, 0, 0, 0 }, Be(1, 2), Be(0, 2), Encoding.ASCII.GetBytes("Exif"), new byte[] { 0 });
var iinf = Box("iinf", new byte[] { 0, 0, 0, 0 }, Be(1, 2), infe);
byte[] Iloc(long offset) => Box("iloc", new byte[] { 0, 0, 0, 0, 0x44, 0x00 }, Be(1, 2), Be(1, 2), Be(0, 2), Be(1, 2), Be(offset, 4), Be(exifItem.Length, 4));
int metaLen = Box("meta", new byte[4], iinf, Iloc(0)).Length;
long exifOffset = ftyp.Length + metaLen + 8;
var heic = ftyp.Concat(Box("meta", new byte[4], iinf, Iloc(exifOffset))).Concat(Box("mdat", exifItem)).ToArray();
File.WriteAllBytes(Path.Combine(dated, "b.heic"), heic);
// MOV: movie header creation time (seconds since 1904, UTC)
var created = new DateTime(2021, 3, 5, 12, 0, 0, DateTimeKind.Utc);
long secs = (long)(created - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
var mvhd = Box("mvhd", new byte[4], Be(secs, 4), Be(secs, 4), Be(600, 4), Be(0, 4), new byte[80]);
File.WriteAllBytes(Path.Combine(dated, "c.mov"), Box("ftyp", Encoding.ASCII.GetBytes("qt  "), Be(0, 4)).Concat(Box("mdat", new byte[100])).Concat(Box("moov", mvhd)).ToArray());
// A file with no date inside
File.WriteAllBytes(Path.Combine(dated, "d.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });

Check(MediaDate.Read(Path.Combine(dated, "a.jpg")) == new DateTime(2019, 8, 15, 10, 20, 30), "JPEG date taken");
Check(MediaDate.Read(Path.Combine(dated, "b.heic")) == new DateTime(2020, 12, 24, 18, 0, 0), "HEIC date taken");
Check(MediaDate.Read(Path.Combine(dated, "c.mov")) == created.ToLocalTime(), "MOV created date");
Check(MediaDate.Read(Path.Combine(dated, "d.png")) == null, "PNG without date: none");
foreach (var f in Directory.GetFiles(dated)) File.SetLastWriteTime(f, new DateTime(2025, 6, 1));
var dscan = Splitter.Scan(dated);
Check(dscan.DatesFromInside == 3, "scan used the inside date for 3 of 4 files");
var dyears = Splitter.MakePlan(dscan, SplitMode.Year, 1, DuplicateAction.Skip).Parts.Select(p => p.FolderName);
Check(string.Join(",", dyears) == "2019,2020,2021,2025", "years come from date taken, with modified date as fallback");

// ---------------------------------------------------------------- scale and edge cases
string big = Path.Combine(root, "big"); Directory.CreateDirectory(big);
for (int i = 0; i < 12000; i++) { var p = Path.Combine(big, $"f{i}.jpg"); File.WriteAllBytes(p, Array.Empty<byte>()); File.SetLastWriteTime(p, start.AddMinutes(i)); }
var sw = System.Diagnostics.Stopwatch.StartNew();
var bp = Splitter.MakePlan(big, 6);
Check(bp.Parts.All(p => p.FileCount == 2000), $"12,000 empty files split 2000 each ({sw.ElapsedMilliseconds} ms)");

string small = Path.Combine(root, "small"); Directory.CreateDirectory(small);
File.WriteAllText(Path.Combine(small, "a.jpg"), "a"); File.WriteAllText(Path.Combine(small, "b.jpg"), "b");
Check(Splitter.MakePlan(small, 6).Parts.Count == 2, "2 files, 6 parts asked -> 2 parts");

Directory.Delete(root, true);
Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
return failures == 0 ? 0 : 1;
