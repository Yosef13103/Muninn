using Muninn.Library;
using Xunit.Abstractions;

namespace Muninn.Tests;

/// <summary>
/// Physical-volume probe (opt-in): MUNINN_TEST_PHYSICAL_DIRS lists isolated, owned directories on real volumes
/// (for example an HDD and an SSD). Creates fresh library roots and claims the Muninn folder the way the first
/// remux/trash/replacement does, recording every failure type. Never touches anything outside those directories.
/// </summary>
public sealed class PhysicalManagedAreaTests(ITestOutputHelper output)
{
    [Fact]
    public void First_managed_area_claim_succeeds_on_each_physical_volume()
    {
        var dirs = Environment.GetEnvironmentVariable("MUNINN_TEST_PHYSICAL_DIRS")?.Split(';', StringSplitOptions.RemoveEmptyEntries) ?? [];
        foreach (string dir in dirs)
        {
            var failures = new List<string>();
            for (int i = 0; i < 25; i++)
            {
                string root = Directory.CreateDirectory(Path.Combine(dir, "area-probe-" + Guid.NewGuid().ToString("N")[..8])).FullName;
                try
                {
                    var started = System.Diagnostics.Stopwatch.StartNew();
                    var area = ManagedLibraryArea.Ensure(root);
                    string prepared = area.PrepareDirectory("Replacements");
                    Assert.True(Directory.Exists(prepared));
                    if (started.ElapsedMilliseconds > 500) failures.Add($"slow {started.ElapsedMilliseconds} ms");
                }
                catch (Exception ex) { failures.Add($"{ex.GetType().Name} 0x{ex.HResult:X8}"); }
                finally { Directory.Delete(root, true); }
            }
            output.WriteLine($"{dir}: 25 claims, failures: {(failures.Count == 0 ? "none" : string.Join(", ", failures))}");
            Assert.Empty(failures.Where(f => !f.StartsWith("slow")));
        }
    }
}
