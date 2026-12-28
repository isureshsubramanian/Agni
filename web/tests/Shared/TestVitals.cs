using AgniWatch;
using AgniWatch.Live;
using AgniWeb.Front;

namespace AgniWeb.Tests;

internal static class TestVitals
{
    public static Vitals Of(AddressBook book, IEventLog log, MemoryWatch? memory = null, int targetMilliseconds = 1000) =>
        new(new LiveMeter(book.Names, new LiveTarget(targetMilliseconds, 99), "test", TimeProvider.System), memory ?? MemoryWatch.OfThisProgram(new Settings()), log, TimeSpan.FromSeconds(40), TimeProvider.System);
}
