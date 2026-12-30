namespace AgniWeb.Front;

internal sealed class BusyException(string reason) : Exception(reason);
