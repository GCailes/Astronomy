using System.IO;
using SkyCam.App.Services;

namespace SkyCam.App.Tests;

public sealed class CrashLogTests
{
    [Fact]
    public void Write_appends_the_exception_to_todays_log()
    {
        var folder = Path.Combine(Path.GetTempPath(), "SkyCam.App.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var first = CrashLog.Write("Unhandled exception on the UI thread", new InvalidOperationException("first"), folder);
            var second = CrashLog.Write("Unobserved task exception", new IOException("second"), folder);

            Assert.NotNull(first);
            Assert.Equal(first, second);
            Assert.Matches(@"skycam-app_\d{8}\.log$", first);
            var text = File.ReadAllText(first);
            Assert.Contains("InvalidOperationException: first", text, StringComparison.Ordinal);
            Assert.Contains("Unobserved task exception", text, StringComparison.Ordinal);
            Assert.Contains("IOException: second", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
