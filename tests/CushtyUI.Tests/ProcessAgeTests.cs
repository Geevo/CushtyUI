using System.Diagnostics;
using CushtyUI.Hosting;

namespace CushtyUI.Tests;

// The summary's launch times count from the process's start, read from the system without Process.
public class ProcessAgeTests
{
    [Test]
    public async Task TheAgeIsWhatProcessSaysWithinASecond()
    {
        double expected = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds;
        double age = ProcessAge.Seconds();
        await Assert.That(age).IsGreaterThan(0);
        await Assert.That(Math.Abs(age - expected)).IsLessThan(1);
    }
}
