using System.Reflection;

// The media test runner: every public static class that exposes a
// `Cases` property of `IEnumerable<(string Name, Action Body)>` contributes
// its checks. Adding a test file never means editing this one.
var passed = 0;
var failed = 0;
var failures = new List<string>();

var cases = Assembly.GetExecutingAssembly()
    .GetExportedTypes()
    .SelectMany(type => type
        .GetProperty("Cases", BindingFlags.Public | BindingFlags.Static)
        ?.GetValue(null) as IEnumerable<(string Name, Action Body)> ?? Array.Empty<(string, Action)>())
    .ToArray();

foreach (var (name, body) in cases)
{
    try
    {
        body();
        passed++;
        Console.WriteLine("PASS: " + name);
    }
    catch (Exception ex)
    {
        failed++;
        failures.Add(name + " -> " + ex.Message);
        Console.WriteLine("FAIL: " + name + " -> " + ex.Message);
    }
}

Console.WriteLine();
Console.WriteLine($"{passed} passed, {failed} failed");
if (failed > 0)
{
    foreach (var failure in failures) Console.WriteLine("  " + failure);
    return 1;
}
return 0;
