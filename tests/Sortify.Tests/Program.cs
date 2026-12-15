using System;
using System.IO;
using System.Linq;
using Sortify;

int failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) failures++; }

string root = Path.Combine(Path.GetTempPath(), "sortify-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var rnd = new Random(1);
var start = new DateTime(2024, 1, 1);
for (int i = 1; i <= 300; i++)
{
    string n = $"IMG_{i:0000}";
    void Make(string name, int size, DateTime t) { var p = Path.Combine(root, name); File.WriteAllBytes(p, new byte[size]); File.SetLastWriteTime(p, t); }
    var t = start.AddDays(i * 2);
    Make(n + ".HEIC", rnd.Next(1000, 90000), t);
    if (i % 3 == 0) Make(n + ".MOV", rnd.Next(1000, 150000), t.AddMinutes(1));
}
File.WriteAllText(Path.Combine(root, "odd, name's (1).jpg"), "x");
string[] before = Directory.GetFiles(root).Select(Path.GetFileName).OrderBy(x => x).ToArray();

var plan = Splitter.MakePlan(root, 6);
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

// Many empty files: still split evenly, and quickly
string big = Path.Combine(root, "big"); Directory.CreateDirectory(big);
for (int i = 0; i < 12000; i++) { var p = Path.Combine(big, $"f{i}.jpg"); File.WriteAllBytes(p, Array.Empty<byte>()); File.SetLastWriteTime(p, start.AddMinutes(i)); }
var sw = System.Diagnostics.Stopwatch.StartNew();
var bp = Splitter.MakePlan(big, 6);
Check(bp.Parts.All(p => p.FileCount == 2000), $"12,000 empty files split 2000 each ({sw.ElapsedMilliseconds} ms)");

// Fewer files than parts
string small = Path.Combine(root, "small"); Directory.CreateDirectory(small);
File.WriteAllText(Path.Combine(small, "a.jpg"), "a"); File.WriteAllText(Path.Combine(small, "b.jpg"), "b");
Check(Splitter.MakePlan(small, 6).Parts.Count == 2, "2 files, 6 parts asked -> 2 parts");

Directory.Delete(root, true);
Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
return failures == 0 ? 0 : 1;
